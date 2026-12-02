"""CPU-only version-lock protocol tests; no recovered data or real GPU."""
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from alora.round2_audit import (RECORDED_DISTRIBUTIONS, RECORDED_PYTHON, REQUIRED_SOURCES,
                                _check_versions, _lock, audit_round2)


class Round2AuditTests(unittest.TestCase):
    def test_exact_versions_and_full_lock(self):
        lock = {**RECORDED_DISTRIBUTIONS, "tokenizers": "fixture-version"}
        self.assertEqual(len(lock), _check_versions(lock, python_version=RECORDED_PYTHON,
                                                    installed=dict(lock)))

    def test_recorded_dependency_or_interpreter_changes_rejected(self):
        with self.assertRaisesRegex(ValueError, "Python"):
            _check_versions(RECORDED_DISTRIBUTIONS, python_version="3.13.0",
                            installed=RECORDED_DISTRIBUTIONS)
        with self.assertRaisesRegex(ValueError, "torch"):
            _lock({**RECORDED_DISTRIBUTIONS, "torch": "different"})

    def test_extra_missing_and_changed_transitive_dependencies_rejected(self):
        lock = {**RECORDED_DISTRIBUTIONS, "tokenizers": "fixture-version"}
        for observed in (RECORDED_DISTRIBUTIONS,
                         {**lock, "tokenizers": "changed"},
                         {**lock, "unapproved-extra": "1"}):
            with self.assertRaisesRegex(ValueError, "metadata mismatch"):
                _check_versions(lock, python_version=RECORDED_PYTHON, installed=observed)

    def test_duplicate_normalized_package_names_refused(self):
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            _lock({**RECORDED_DISTRIBUTIONS, "Torch": RECORDED_DISTRIBUTIONS["torch"]})


    def test_recovered_byte_audit_is_read_only_and_rejects_modified_kernel(self):
        # No real donor, checkpoint or training data is opened by this test.
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp).resolve()
            def pin(relative, payload):
                path = root / relative
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(payload)
                return {"path": str(path), "sha256": hashlib.sha256(payload).hexdigest()}
            python = pin("venv/bin/python", b"fixture executable; never run")
            Path(python["path"]).chmod(0o700)
            cfg = pin("venv/pyvenv.cfg", b"fixture configuration")
            lock = pin("versions.json", json.dumps(RECORDED_DISTRIBUTIONS).encode())
            sources = {name: pin(name, name.encode())["sha256"] for name in REQUIRED_SOURCES}
            kernels = {"trainer/kernel.py": pin("trainer/kernel.py", b"fixture kernel")["sha256"]}
            payloads = {"recovery/fixture/payload": pin("recovery/fixture/payload", b"fixture payload")["sha256"]}
            req = {"schema": "alora-round2-recovered-audit-v1", "operation_root": str(root),
                   "python": python, "pyvenv_cfg": cfg, "distribution_lock": lock,
                   "source_files": sources, "kernel_files": kernels,
                   "original_recipe": pin("recipe.json", b"{}"),
                   "successful_update_receipt": pin("receipt.json", b'{"fixture":true}'),
                   "global_lock_path": str(root / "training.lock")}
            request = pin("request.json", json.dumps(req).encode())
            with (patch("alora.round2_audit.sys.executable", python["path"]),
                  patch("alora.round2_audit.sys.prefix", str(root / "venv")),
                  patch("alora.round2_audit.platform.python_version", return_value=RECORDED_PYTHON),
                  patch("alora.round2_audit.RECORDED_PAYLOADS", payloads)):
                result = audit_round2(Path(request["path"]), request_sha256=request["sha256"],
                                      _versions=lambda: dict(RECORDED_DISTRIBUTIONS))
                self.assertEqual(1, result["kernel_files_verified"])
                self.assertFalse(result["gpu_qualified"])
                self.assertFalse(result["registered"])
                self.assertFalse((root / "training.lock").exists())
                (root / "trainer/kernel.py").write_bytes(b"changed")
                with self.assertRaisesRegex(ValueError, "Pinned input bytes changed"):
                    audit_round2(Path(request["path"]), request_sha256=request["sha256"],
                                 _versions=lambda: dict(RECORDED_DISTRIBUTIONS))
