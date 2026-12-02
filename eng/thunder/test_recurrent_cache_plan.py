import copy
import unittest
from recurrent_cache_plan import cache_plan, audit_allocations, require_resume_depth


def layout(depth=1):
    return {"depth": depth, "core_start": 1, "core_end": 3,
            "kv_cells": 16, "kv_streams": 2, "sequence_capacity": 2,
            "rollback_slots": 1,
            "layers": [
                {"kind": "gdn", "device": "CPU", "row_bytes": {"r": 4, "s": 8, "ple": 12}},
                {"kind": "qsa", "device": "GPU0", "row_bytes": {"k": 8, "v": 8, "indexer_k": 4}},
                {"kind": "gdn", "device": "GPU0", "row_bytes": {"r": 4, "s": 8}},
                {"kind": "qsa", "device": "GPU0", "row_bytes": {"k": 8, "v": 8, "indexer_k": 4}}]}


def trace(plan):
    rows = []
    for item in plan["entries"]:
        rows.append(dict(item, buffer="fixture", offset=sum(
            r["nbytes"] for r in rows if r["device"] == item["device"])))
    return rows


class RecurrentCacheTests(unittest.TestCase):
    def test_t1_matches_base_payload(self):
        p = cache_plan(layout())
        self.assertEqual(p["payload_by_device"], {"CPU": 96, "GPU0": 1328})
        self.assertEqual(p["extra_payload_by_device"], {"CPU": 0, "GPU0": 0})

    def test_t3_repeats_only_core(self):
        p = cache_plan(layout(3))
        self.assertEqual(p["extra_payload_by_device"], {"CPU": 0, "GPU0": 1376})
        self.assertEqual({r["layer"] for r in p["entries"] if r["pass_index"]}, {1, 2})
        self.assertEqual(audit_allocations(p, trace(p))["state_owners"], 21)

    def test_unified_streams(self):
        s = layout()
        s["kv_streams"] = 1
        self.assertEqual(cache_plan(s)["payload_by_device"]["GPU0"], 688)

    def test_ple_cannot_repeat(self):
        s = layout(2)
        s["layers"][2]["row_bytes"]["ple"] = 4
        with self.assertRaisesRegex(ValueError, "prelude"):
            cache_plan(s)

    def test_missing_indexer(self):
        s = layout()
        del s["layers"][1]["row_bytes"]["indexer_k"]
        with self.assertRaisesRegex(ValueError, "indexer_k"):
            cache_plan(s)

    def test_invalid_integer_and_stream_count(self):
        for field, value in (("depth", True), ("kv_streams", 3), ("kv_cells", 0)):
            with self.subTest(field=field):
                s = layout()
                s[field] = value
                with self.assertRaises(ValueError):
                    cache_plan(s)

    def test_cross_pass_alias_refused(self):
        p = cache_plan(layout(2))
        rows = trace(p)
        original = next(r for r in rows if r["layer"] == 1 and r["family"] == "indexer_k")
        repeated = next(r for r in rows if r["pass_index"] == 1 and r["layer"] == 1 and r["family"] == "indexer_k")
        repeated["offset"] = original["offset"]
        with self.assertRaisesRegex(ValueError, "aliased"):
            audit_allocations(p, rows)

    def test_missing_duplicate_undersized_and_misplaced_refused(self):
        p = cache_plan(layout(2))
        original = trace(p)
        cases = [original[:-1], original + original[:1]]
        for field, value in (("nbytes", 1), ("device", "wrong"), ("buffer", "")):
            rows = copy.deepcopy(original)
            rows[0][field] = value
            cases.append(rows)
        for rows in cases:
            with self.assertRaises(ValueError):
                audit_allocations(p, rows)

    def test_depth_change_requires_replay(self):
        require_resume_depth(2, 2)
        for pair in ((1, 2), (3, 1)):
            with self.assertRaisesRegex(ValueError, "replay"):
                require_resume_depth(*pair)


if __name__ == "__main__":
    unittest.main()
