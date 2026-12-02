"""CPU-only checks for exact recovered donor source execution."""
import hashlib
import os
from pathlib import Path
import py_compile
import sys
import tempfile
import types
import unittest

import alora_backend_worker as worker


class PinnedDonorImportTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.path = self.root / "trainer/launch_round2.py"
        self.path.parent.mkdir()
        self.name = "_dulche_recovered_alora_donor"
        previous = sys.modules.pop(self.name, None)
        def restore():
            sys.modules.pop(self.name, None)
            if previous is not None:
                sys.modules[self.name] = previous
        self.addCleanup(restore)

    def pin(self, raw):
        self.path.write_bytes(raw)
        return {"path": str(self.path), "sha256": hashlib.sha256(raw).hexdigest()}

    def load(self, pins):
        return worker.import_donor({"deployment": {"sources": pins}}, self.root)

    def test_timestamp_valid_stale_bytecode_cannot_replace_pinned_source(self):
        self.pin(b"VALUE = 'old'\n")
        before = self.path.stat()
        py_compile.compile(str(self.path), doraise=True,
                           invalidation_mode=py_compile.PycInvalidationMode.TIMESTAMP)
        pin = self.pin(b"VALUE = 'new'\n")
        os.utime(self.path, ns=(before.st_atime_ns, before.st_mtime_ns))
        self.assertEqual(self.load([pin]).VALUE, "new")

    def test_changed_source_is_refused_before_execution(self):
        pin = self.pin(b"VALUE = 'new'\n")
        self.path.write_text("raise AssertionError('must not execute')\n")
        with self.assertRaisesRegex(ValueError, "Pinned input bytes changed"):
            self.load([pin])
        self.assertNotIn(self.name, sys.modules)

    def test_missing_or_ambiguous_source_pin_is_refused(self):
        pin = self.pin(b"VALUE = 'new'\n")
        for pins in ([], [pin, pin]):
            with self.subTest(pins=pins), self.assertRaisesRegex(ValueError, "one exact source pin"):
                self.load(pins)
        self.assertNotIn(self.name, sys.modules)

    def test_failed_execution_removes_partial_module(self):
        pin = self.pin(b"raise RuntimeError('fixture failure')\n")
        with self.assertRaisesRegex(RuntimeError, "fixture failure"):
            self.load([pin])
        self.assertNotIn(self.name, sys.modules)

    def test_failed_execution_restores_previous_module(self):
        previous = types.ModuleType(self.name)
        sys.modules[self.name] = previous
        pin = self.pin(b"raise RuntimeError('fixture failure')\n")
        with self.assertRaisesRegex(RuntimeError, "fixture failure"):
            self.load([pin])
        self.assertIs(sys.modules[self.name], previous)


if __name__ == "__main__":
    unittest.main()
