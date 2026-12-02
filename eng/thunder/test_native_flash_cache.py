import unittest
from native_flash_cache import native_plan
from recurrent_cache_plan import audit_allocations


class NativeFlashTests(unittest.TestCase):
    def test_exact_native_int8_paged_and_gdn(self):
        plan = native_plan(4096, 2, 16, 32, "CUDA0", "int8")
        entries = {(x["layer"], x["pass_index"], x["family"]): x["nbytes"]
                   for x in plan["entries"]}
        self.assertEqual(entries[19, 1, "k_q"], 2097152)
        self.assertEqual(entries[19, 1, "k_scale"], 65536)
        self.assertEqual(entries[19, 1, "idx_pooled"], 525312)
        self.assertEqual(entries[16, 1, "gdn_state"], 3145728)
        self.assertEqual(entries[16, 1, "gdn_conv"], 122880)
        self.assertEqual(entries[1, 0, "ple_hist"], 368640)
        self.assertEqual({x["layer"] for x in plan["entries"] if x["pass_index"] == 1}, set(range(16, 32)))
        self.assertEqual(plan["extra_payload_by_device"]["CUDA0"], 58651104)
        self.assertEqual(plan["extra_payload_by_device"]["HOST"], 464)

    def test_t1_extra_zero(self):
        p = native_plan(4096, 1, 16, 32, "CUDA0", "int8")
        self.assertEqual(p["extra_payload_by_device"], {"CUDA0": 0, "HOST": 0})

    def test_fp16_page_rounding(self):
        p = native_plan(5, 2, 16, 32, "CUDA0", "fp16")
        entries = {(x["layer"], x["pass_index"], x["family"]): x["nbytes"] for x in p["entries"]}
        self.assertEqual(entries[19, 1, "k_pool"], 8192)
        self.assertEqual(entries[19, 1, "page_table"], 8)
        self.assertEqual(entries[19, 1, "idx_pooled"], 1536)

    def test_native_receipt_alias(self):
        p = native_plan(4096, 2, 16, 32, "CUDA0", "int8")
        rows = []
        offsets = {}
        for item in p["entries"]:
            d = item["device"]
            rows.append(dict(item, buffer="canonical", offset=offsets.get(d, 0)))
            offsets[d] = offsets.get(d, 0) + item["nbytes"]
        self.assertEqual(audit_allocations(p, rows)["state_owners"], len(rows))
        a = next(x for x in rows if x["layer"] == 19 and x["family"] == "host_step" and not x["pass_index"])
        b = next(x for x in rows if x["layer"] == 19 and x["family"] == "host_step" and x["pass_index"])
        b["offset"] = a["offset"]
        with self.assertRaisesRegex(ValueError, "aliased"):
            audit_allocations(p, rows)

    def test_unsupported_mode_or_core(self):
        for start, end, kv in ((1, 32, "int8"), (16, 49, "int8"), (16, 32, "q4")):
            with self.assertRaises(ValueError):
                native_plan(4096, 2, start, end, "CUDA0", kv)


if __name__ == "__main__":
    unittest.main()
