"""Tiny GGUF fixture proving the real store binds reload verification."""
import hashlib
import tempfile
from pathlib import Path
import unittest
from unittest.mock import patch
import numpy as np
from gguf import GGUFWriter
from alora.gguf_store import GGUFWeightStore


class StoreReloadTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.path = Path(tmp.name) / "fixture.gguf"
        w = GGUFWriter(self.path, "qwen4exp")
        self.values = np.arange(32, dtype=np.float32).reshape(1, 32)
        try:
            w.add_tensor("matrix", self.values)
            w.write_header_to_file()
            w.write_kv_data_to_file()
            w.write_tensors_to_file()
        finally:
            w.close()
        self.pins = {self.path.name: {"size_bytes": self.path.stat().st_size,
                                     "sha256": hashlib.sha256(self.path.read_bytes()).hexdigest()}}

    def open_store(self, **kw):
        return GGUFWeightStore([self.path], expected_shards=self.pins, **kw)

    def test_opt_in_full_and_reuse_preserve_historical_identity(self):
        with patch("alora.verified_reload._local_scope", return_value={"test_scope": True}):
            with self.open_store() as original:
                self.assertEqual(original.reload_reports, {})
                identity = original.identity
            with self.open_store(reload_guard=lambda: None, trusted_local_reload=True) as fresh:
                self.assertEqual(fresh.identity, identity)
                report = fresh.reload_reports[self.path.name]
                self.assertEqual(report["bytes_hashed"], self.path.stat().st_size)
                np.testing.assert_array_equal(fresh.read_tensor("matrix"), self.values)
            prior = {self.path.name: (report["receipt"], report["receipt_sha256"])}
            with self.open_store(reload_guard=lambda: None, trusted_local_reload=True,
                                 reload_receipts=prior) as fast:
                self.assertEqual(fast.identity, identity)
                self.assertEqual(fast.reload_reports[self.path.name]["bytes_hashed"], 0)
                np.testing.assert_array_equal(fast.read_tensor("matrix"), self.values)

    def test_wrong_hash_refused_before_parser(self):
        self.pins[self.path.name]["sha256"] = "0" * 64
        with patch("alora.gguf_store.GGUFReader") as reader:
            with self.assertRaisesRegex(ValueError, "SHA-256"):
                self.open_store(reload_guard=lambda: None)
            reader.assert_not_called()

    def test_no_receipt_without_guard(self):
        with self.assertRaisesRegex(ValueError, "guarded"):
            self.open_store(reload_receipts={})
