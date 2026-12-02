"""Actual file protocol fixtures; no weights, CUDA, services or private corpus."""
import hashlib
from pathlib import Path
from types import SimpleNamespace
import tempfile
import unittest
from unittest.mock import patch

from alora import workflow, runner_reload, verified_reload
from alora.test_workflow import fixture_bundle


class RunnerReloadTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="w9-runner-reload-")
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name).resolve()
        self.request, _, _, self.source = fixture_bundle(self.root)
        self.shard = self.request["shards"][0]
        self.file = Path(self.shard["path"])
        self.output = self.root / "job-output"
        self.output.mkdir()
        self.control = self.root / "control.json"
        self.job = SimpleNamespace(control_path=self.control, job_id="fixture",
                                   output=self.output)
        self.command("wait")

    def command(self, action, job="fixture"):
        self.control.write_bytes(workflow.canonical({"job": job, "action": action}))

    def verified(self, **kw):
        with self.file.open("rb") as stream:
            return verified_reload.verify_open_shard(self.file, stream,
                expected_sha256=self.shard["sha256"], expected_size=self.shard["size_bytes"],
                guard=lambda: True, trusted_local=True, **kw)

    def policy(self):
        report = self.verified()
        receipt = self.root / "approved-receipt.json"
        receipt.write_bytes(report["receipt"])
        self.request["settings"]["verified_reload"] = {
            "trusted_local": True, "receipts": {self.file.name: workflow.artifact(receipt)}}
        return receipt, report

    def test_legacy_no_policy_retains_reference(self):
        self.assertEqual(runner_reload.reload_options(self.request, self.job), {})
        evidence = runner_reload.seal_reload_evidence(SimpleNamespace(reload_reports={}),
                                                     self.output, self.request["shards"])
        self.assertFalse(evidence["enabled"])
        self.assertFalse(evidence["fresh_full_file_hash_verified"])
        self.assertFalse((self.output / "verified-reload").exists())

    def test_pin_copied_and_bound_to_workflow(self):
        receipt, report = self.policy()
        result = workflow._emit_bundle(self.request, self.root / "new-deployment",
                    request_sha256="d"*64, source_root=self.source)
        spec = workflow.read_json(result["deployment"]["path"])
        pin = spec["settings"]["verified_reload"]["receipts"][self.file.name]
        self.assertNotEqual(pin["path"], str(receipt))
        self.assertEqual(pin["sha256"], report["receipt_sha256"])
        registered = workflow.read_json(result["workflow"]["path"])
        self.assertIn(pin, registered["inputs"])
        receipt.unlink()
        options = runner_reload.reload_options(spec, self.job)
        self.assertEqual(options["reload_receipts"][self.file.name],
                         (report["receipt"], report["receipt_sha256"]))

    def test_unapproved_or_changed_pin_refused(self):
        receipt, _ = self.policy()
        receipt.write_bytes(b"tampered")
        with self.assertRaises(ValueError):
            runner_reload.reload_options(self.request, self.job)

    def test_invalid_policy_refused(self):
        self.policy()
        p = self.request["settings"]["verified_reload"]
        p["trusted_local"] = False
        with self.assertRaises(ValueError):
            runner_reload.reload_options(self.request, self.job)
        p["trusted_local"] = True
        p["receipts"]["unadmitted.gguf"] = p["receipts"][self.file.name]
        with self.assertRaises(ValueError):
            runner_reload.reload_options(self.request, self.job)
        self.request["settings"]["verified_reload"] = None
        with self.assertRaises(ValueError):
            runner_reload.reload_options(self.request, self.job)

    def test_guard_cancellation_and_wrong_identity(self):
        self.policy()
        guard = runner_reload.reload_options(self.request, self.job)["reload_guard"]
        self.command("stop")
        self.assertFalse(guard())
        self.command("wait", "other")
        self.assertFalse(guard())
        self.command("wait")
        self.request["limits"]["min_free_ram_mib"] = 2**50
        self.assertFalse(guard())
        self.request["limits"]["min_free_ram_mib"] = 1
        self.request["limits"]["checkpoint_reserve_bytes"] = 2**60
        self.assertFalse(guard())

    def test_seal_full_and_reuse_distinction(self):
        report = self.verified()
        evidence = runner_reload.seal_reload_evidence(
            SimpleNamespace(reload_reports={self.file.name: report}), self.output,
            self.request["shards"])
        self.assertTrue(evidence["fresh_full_file_hash_verified"])
        pin = evidence["shards"][self.file.name]["receipt"]
        self.assertEqual(workflow.artifact(pin["path"]), pin)
        self.assertEqual(Path(pin["path"]).read_bytes(), report["receipt"])
        with self.assertRaises(FileExistsError):
            runner_reload.seal_reload_evidence(
                SimpleNamespace(reload_reports={self.file.name: report}), self.output,
                self.request["shards"])
        # A real tiny-file reuse is tested when this mount supports it.
        result = self.verified(prior_receipt=report["receipt"],
                               prior_sha256=report["receipt_sha256"])
        second = self.root / "second-output"
        second.mkdir()
        sealed = runner_reload.seal_reload_evidence(
            SimpleNamespace(reload_reports={self.file.name: result}), second,
            self.request["shards"])
        self.assertEqual(sealed["fresh_full_file_hash_verified"],
                         result["mode"] == "full_sha256")
        if result["mode"] == "pinned_unchanged_local_receipt":
            self.assertEqual(sealed["shards"][self.file.name]["bytes_hashed"], 0)

    def test_partial_and_tampered_evidence_refused(self):
        report = self.verified()
        with self.assertRaises(ValueError):
            runner_reload.seal_reload_evidence(
                SimpleNamespace(reload_reports={"unknown": report}), self.output,
                self.request["shards"])
        report["receipt"] += b"tamper"
        with self.assertRaises(ValueError):
            runner_reload.seal_reload_evidence(
                SimpleNamespace(reload_reports={self.file.name: report}), self.output,
                self.request["shards"])


if __name__ == "__main__":
    unittest.main()
