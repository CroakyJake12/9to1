import json
import tempfile
import unittest
from pathlib import Path
from alora.training_tuning import make_record, save_record, choose_record

class TrainingTuningTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.identity = {k: "a"*64 for k in ("model","adapter","tokenizer","runtime","training_contract","workload")}
        self.identity.update(driver="driver1", device="GPU-1")
        self.slow = dict(cache_bytes=0,prefetch_depth=0,convolution="reference",gated_delta="reference",
                         supervised_tokens=100,seconds=10.,receipt_sha256="b"*64)
        self.fast = dict(self.slow,cache_bytes=100,prefetch_depth=1,seconds=5.,receipt_sha256="c"*64)
        self.record = make_record(self.identity,[self.slow,self.fast])
        self.path = save_record(self.tmp.name,self.record)
    def choose(self, **kwargs):
        args = dict(expected_digest=self.record["sha256"],identity=self.identity,live_cache_allowance=100,
                    qualified_receipts={"b"*64,"c"*64},supported_convolution={"reference"},
                    supported_gated_delta={"reference"},allowed_prefetch_depth=1)
        args.update(kwargs)
        return choose_record(self.path,**args)
    def test_select_measured_fastest(self):
        self.assertEqual(self.choose(), self.fast)
    def test_live_budget(self):
        self.assertEqual(self.choose(live_cache_allowance=99),self.slow)
    def test_depth(self):
        self.assertEqual(self.choose(allowed_prefetch_depth=0),self.slow)
    def test_unqualified(self):
        self.assertIsNone(self.choose(qualified_receipts=set()))
    def test_identity_changes(self):
        for key in self.identity:
            self.assertIsNone(self.choose(identity=dict(self.identity,**{key:"d"*64})))
    def test_missing_capability(self):
        self.assertIsNone(self.choose(supported_gated_delta=set()))
    def test_mutation_rejected(self):
        self.path.write_text("{}")
        self.assertIsNone(self.choose())
        with self.assertRaises(ValueError):
            save_record(self.tmp.name,self.record)
    def test_idempotent(self):
        self.assertEqual(save_record(self.tmp.name,self.record),self.path)
    def test_invalid_measurement(self):
        for v in (float("nan"),float("inf"),0,-1,True):
            with self.assertRaises(ValueError):
                make_record(self.identity,[dict(self.fast,seconds=v)])
    def test_negative_budget_rejected(self):
        self.assertIsNone(self.choose(live_cache_allowance=-1))
    def test_noncanonical_schema_rejected(self):
        record = dict(self.record, schema=True)
        self.path.write_text(json.dumps(record))
        self.assertIsNone(self.choose())
        with self.assertRaises(ValueError):
            save_record(self.tmp.name,record)
    def test_symlink_rejected(self):
        target = self.path.with_name("target.json")
        self.path.rename(target)
        self.path.symlink_to(target)
        self.assertIsNone(self.choose())
    def test_missing_record(self):
        self.path.unlink()
        self.assertIsNone(self.choose())
    def test_different_pin_rejected(self):
        self.assertIsNone(self.choose(expected_digest="d"*64))

if __name__ == "__main__":
    unittest.main()
