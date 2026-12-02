import copy
import json
import unittest

from session_cache_audit import audit_snapshot, require_resume_identity, _unique, _reject_constant


def snapshot():
    plan = {"entries": [dict(layer=16, pass_index=p, family="gdn_state",
                             device="CUDA0", nbytes=64) for p in (0, 1)]}
    sessions = []
    for i in range(2):
        sessions.append(dict(session_id=f"s{i}", request_id=f"r{i}", plan=copy.deepcopy(plan),
                             allocations=[dict(row, buffer="arena", offset=128*i+64*j)
                                          for j, row in enumerate(plan["entries"])]))
    return dict(process_instance="native-instance-1", sessions=sessions,
                buffers=[dict(buffer="arena", device="CUDA0", capacity=256)])


def identity():
    return dict(process_instance="p", session_id="s", request_id="r", security_scope="tenant-a",
                model_digest="a"*64, tokenizer_digest="b"*64, adapter_digest="c"*64,
                cache_layout_digest="d"*64, context_config_digest="e"*64,
                token_history_digest="f"*64, sampler_state_digest="0"*64,
                depth=2, position=17, allocation_epoch=4)


class SessionCacheTests(unittest.TestCase):
    def test_disjoint_sessions_share_arena(self):
        result = audit_snapshot(snapshot())
        self.assertEqual((result["sessions"], result["state_owners"], result["referenced_buffers"]), (2, 4, 1))

    def test_cross_request_alias_refused(self):
        s = snapshot()
        s["sessions"][1]["allocations"][0]["offset"] = 32
        with self.assertRaisesRegex(ValueError, "aliased"):
            audit_snapshot(s)

    def test_same_request_pass_alias_refused(self):
        s = snapshot()
        s["sessions"][0]["allocations"][1]["offset"] = 0
        with self.assertRaisesRegex(ValueError, "aliased"):
            audit_snapshot(s)

    def test_buffer_bounds_and_undersize(self):
        for change in (dict(offset=250), dict(nbytes=63), dict(offset=-1)):
            with self.subTest(change=change), self.assertRaises(ValueError):
                s = snapshot()
                s["sessions"][0]["allocations"][0].update(change)
                audit_snapshot(s)

    def test_wrong_device_and_unknown_buffer(self):
        for change in (dict(device="CUDA1"), dict(buffer="view-not-backing")):
            with self.subTest(change=change), self.assertRaises(ValueError):
                s = snapshot()
                s["sessions"][0]["allocations"][0].update(change)
                audit_snapshot(s)

    def test_duplicate_buffer_and_session_identity(self):
        s = snapshot()
        s["buffers"].append(dict(s["buffers"][0], device="CUDA1"))
        with self.assertRaisesRegex(ValueError, "duplicate canonical"):
            audit_snapshot(s)
        for key in ("session_id", "request_id"):
            s = snapshot()
            s["sessions"][1][key] = s["sessions"][0][key]
            with self.assertRaisesRegex(ValueError, "duplicate live"):
                audit_snapshot(s)

    def test_missing_duplicate_and_empty_plan(self):
        s = snapshot()
        s["sessions"][0]["allocations"].pop()
        with self.assertRaisesRegex(ValueError, "missing state"):
            audit_snapshot(s)
        s = snapshot()
        s["sessions"][0]["plan"]["entries"].append(s["sessions"][0]["plan"]["entries"][0])
        with self.assertRaisesRegex(ValueError, "duplicate planned"):
            audit_snapshot(s)
        s = snapshot()
        s["sessions"][0]["plan"]["entries"].clear()
        with self.assertRaisesRegex(ValueError, "empty cache"):
            audit_snapshot(s)

    def test_resume_exact_identity(self):
        self.assertIsNone(require_resume_identity(identity(), identity()))

    def test_resume_rejects_each_changed_identity(self):
        base = identity()
        for key, value in base.items():
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, "changed"):
                changed = dict(base)
                changed[key] = value + 1 if type(value) is int else ("1"*64 if key.endswith("_digest") else value+"-other")
                require_resume_identity(base, changed)

    def test_resume_rejects_malformed_digest_and_bool(self):
        for change in (dict(model_digest="display-name"), dict(position=True)):
            with self.subTest(change=change), self.assertRaises(ValueError):
                invalid = dict(identity(), **change)
                require_resume_identity(invalid, invalid)

    def test_strict_json(self):
        for raw in ('{"x":1,"x":2}', '{"x":NaN}'):
            with self.subTest(raw=raw), self.assertRaises(ValueError):
                json.loads(raw, object_pairs_hook=_unique, parse_constant=_reject_constant)


if __name__ == "__main__":
    unittest.main()
