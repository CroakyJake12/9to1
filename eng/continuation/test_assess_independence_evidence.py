"""Validator tests only: all observation receipts here are synthetic.

A complete test record deliberately exercises declared-production fields. A
passing validator result must still say independence_qualified=False. These
fixtures cannot be used as evidence for any production acceptance criterion.
"""
import contextlib
import hashlib
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import assess_independence_evidence as assessment


class EvidenceAssessmentTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="9to1-evidence-validator-test-")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name).resolve()
        self.identity = {
            "repository": "example/synthetic-validator-test",
            "source_revision": "a" * 40,
            "runtime_release_sha256": "b" * 64,
            "model_id": "synthetic-test-model",
            "model_sha256": "c" * 64,
            "adapter_id": "none",
            "adapter_sha256": None,
            "objective_id": "synthetic-validator-test-only",
        }
        result_commit = "d" * 40
        objective = self.identity["objective_id"]
        facts = {
            "production_inference": {"generation_completed": True, "runtime_observed": True,
                "model_observed": True, "request_id": "test-generation", "completion_tokens": 12},
            "autonomous_development": {"objective_completed": True, "no_chatgpt_dependency": True,
                "task_kind": "9to1-product-development", "result_commit": result_commit},
            "tool_execution": {"selected_by_local_agent": True,
                "tools": [{"name": "test-tool", "invocation_id": "test-invocation", "exit_code": 0}]},
            "recovery": {"completed_after_recovery": True, "interrupted_execution_id": "test-before",
                "resumed_execution_id": "test-after", "checkpoint_id": "test-checkpoint",
                "resumed_objective_id": objective},
            "persistent_context": {"objective_restored": True, "context_restored": True,
                "fresh_process": True, "checkpoint_id": "test-checkpoint", "restored_objective_id": objective},
            "verified_code_changes": {"commit_created_by_local_agent": True,
                "base_commit": self.identity["source_revision"], "result_commit": result_commit,
                "changed_paths": ["eng/example.py"],
                "tests": [{"command": "python3 -m unittest test_example", "exit_code": 0,
                           "tested_commit": result_commit, "passed": 2}]},
            "independent_continuation": {"chatgpt_bridge_unavailable": True,
                "continuation_after_disconnect": True, "no_chatgpt_dependency": True,
                "dependency_inventory": [{"name": "synthetic-local-supervisor", "kind": "local",
                    "required_for_continuation": True, "observed_available": True}],
                "local_supervisor": "synthetic-supervisor", "checkpoint_id": "test-checkpoint",
                "resumed_objective_id": objective, "disconnected_at": "2026-11-29T08:00:00Z",
                "continued_at": "2026-11-29T08:01:00Z"},
        }
        self.record = {"schema": assessment.SCHEMA, "independence_qualified": False,
                       "identity": self.identity, "criteria": {}}
        self.receipts = {}
        for criterion, values in facts.items():
            artifacts = []
            for role in sorted(assessment.REQUIRED_ARTIFACT_ROLES[criterion]):
                reference = self.write(criterion + "-" + role + ".txt",
                                       b"SYNTHETIC VALIDATOR TEST BYTES; NOT PRODUCTION EVIDENCE\n")
                artifacts.append({**reference, "role": role})
            self.receipts[criterion] = {
                "schema": assessment.RECEIPT_SCHEMA, "criterion": criterion,
                "evidence_kind": "observed-production", "identity": dict(self.identity),
                "observed_at": "2026-11-29T08:02:00Z", "observer": "synthetic-validator-test",
                "observation": "Synthetic declaration exercising parser behavior only.",
                "facts": values, "artifacts": artifacts,
            }
        self.refresh()

    def write(self, path, value):
        raw = value if isinstance(value, bytes) else json.dumps(value).encode()
        (self.root / path).write_bytes(raw)
        return {"path": path, "sha256": hashlib.sha256(raw).hexdigest(), "bytes": len(raw)}

    def refresh(self):
        for criterion, receipt in self.receipts.items():
            reference = self.write(criterion + ".json", receipt)
            self.record["criteria"][criterion] = {"status": "observed", "receipt": reference}
        self.write("record.json", self.record)

    def assess(self):
        return assessment.assess("record.json", self.root)

    def assertIncomplete(self, result):
        self.assertFalse(result["evidence_complete"])
        self.assertFalse(result["independence_qualified"])
        self.assertTrue(result["review_required"])
        self.assertTrue(result["errors"])

    def test_complete_synthetic_record_proves_only_validator_completeness(self):
        result = self.assess()
        self.assertTrue(result["evidence_complete"], result)
        self.assertFalse(result["independence_qualified"])
        self.assertTrue(result["review_required"])
        self.assertEqual(7, len(result["criteria"]))
        self.assertIn("declared correlation", result["scope"])

    def test_missing_and_altered_raw_artifacts_are_rejected(self):
        artifact = self.receipts["production_inference"]["artifacts"][0]
        path = self.root / artifact["path"]
        original = path.read_bytes()
        path.unlink()
        self.assertIncomplete(self.assess())
        path.write_bytes(original + b"altered")
        self.assertIncomplete(self.assess())

    def test_changed_receipt_hash_is_rejected(self):
        with (self.root / "recovery.json").open("ab") as stream:
            stream.write(b" ")
        self.assertIncomplete(self.assess())

    def test_each_identity_must_match_the_production_subject(self):
        for field in assessment.IDENTITY_FIELDS:
            with self.subTest(field=field):
                saved = self.receipts["production_inference"]["identity"][field]
                self.receipts["production_inference"]["identity"][field] = "different-identity"
                self.refresh()
                self.assertIncomplete(self.assess())
                self.receipts["production_inference"]["identity"][field] = saved

    def test_fixture_and_unit_reports_cannot_be_production_observations(self):
        for kind in ("fixture", "unit-test", "simulation", "synthetic"):
            with self.subTest(kind=kind):
                self.receipts["production_inference"]["evidence_kind"] = kind
                self.refresh()
                self.assertIncomplete(self.assess())
        self.receipts["production_inference"]["evidence_kind"] = "observed-production"
        self.receipts["production_inference"]["synthetic"] = True
        self.refresh()
        self.assertIncomplete(self.assess())

    def test_cpu_qualification_report_cannot_replace_live_raw_evidence(self):
        artifact = self.receipts["production_inference"]["artifacts"][0]
        role = artifact["role"]
        self.receipts["production_inference"]["artifacts"][0] = {
            **self.write(artifact["path"], {"schema": "dulche-independence-software-qualification-v1",
                "all_selected_software_tests_passed": True, "real_hardware_qualified": False}),
            "role": role}
        self.refresh()
        self.assertIncomplete(self.assess())

    def test_unit_test_report_is_allowed_only_as_test_result_evidence(self):
        artifacts = self.receipts["verified_code_changes"]["artifacts"]
        index = next(i for i, item in enumerate(artifacts) if item["role"] == "test_result")
        artifacts[index] = {**self.write("unit-results.json", {"evidence_kind": "unit-test", "passed": 2}),
                            "role": "test_result"}
        self.refresh()
        self.assertTrue(self.assess()["evidence_complete"])
        self.assertFalse(self.assess()["independence_qualified"])

    def test_missing_criterion_and_missing_raw_role_are_rejected(self):
        del self.record["criteria"]["recovery"]
        self.write("record.json", self.record)
        self.assertIncomplete(self.assess())
        self.receipts["recovery"]["artifacts"].pop()
        self.refresh()
        self.assertIncomplete(self.assess())

    def test_unqualified_record_reports_all_seven_criteria(self):
        self.record["identity"] = {field: None for field in assessment.IDENTITY_FIELDS}
        self.record["criteria"] = {name: {"status": "unqualified"} for name in assessment.CRITERIA}
        self.write("record.json", self.record)
        result = self.assess()
        self.assertIncomplete(result)
        self.assertEqual(7, len(result["criteria"]))

    def test_product_task_requires_changed_source_and_exact_tested_commit(self):
        facts = self.receipts["verified_code_changes"]["facts"]
        facts["changed_paths"] = ["docs/example.md", "eng/test_example.py"]
        self.refresh()
        self.assertIncomplete(self.assess())
        facts["changed_paths"] = ["eng/example.py"]
        facts["tests"][0]["tested_commit"] = "f" * 40
        self.refresh()
        self.assertIncomplete(self.assess())

    def test_cui_product_source_is_allowed_but_dotnet_test_directories_are_not(self):
        facts = self.receipts["verified_code_changes"]["facts"]
        facts["changed_paths"] = ["9to1 Workspace/CUI/Example.cui"]
        self.refresh()
        self.assertTrue(self.assess()["evidence_complete"])
        facts["changed_paths"] = ["9to1 Workspace/shared/src/Haven.SharedHeader.Tests/Example.cs"]
        self.refresh()
        self.assertIncomplete(self.assess())

    def test_autonomous_result_and_verified_commit_must_correlate(self):
        self.receipts["autonomous_development"]["facts"]["result_commit"] = "e" * 40
        self.refresh()
        self.assertIncomplete(self.assess())

    def test_recovery_context_and_continuation_must_share_checkpoint(self):
        self.receipts["independent_continuation"]["facts"]["checkpoint_id"] = "different"
        self.refresh()
        self.assertIncomplete(self.assess())

    def test_continuation_must_be_observed_after_disconnection(self):
        facts = self.receipts["independent_continuation"]["facts"]
        facts["continued_at"] = facts["disconnected_at"]
        self.refresh()
        self.assertIncomplete(self.assess())

    def test_independent_services_are_allowed_but_chatgpt_dependencies_are_not(self):
        facts = self.receipts["independent_continuation"]["facts"]
        service = {"name": "independently-owned-api", "kind": "independent-service",
                   "required_for_continuation": True, "observed_available": True}
        facts["dependency_inventory"].append(service)
        self.refresh()
        self.assertTrue(self.assess()["evidence_complete"])
        service["kind"] = "chatgpt-dependent"
        self.refresh()
        self.assertIncomplete(self.assess())
        service["kind"] = "independent-service"
        service["observed_available"] = False
        self.refresh()
        self.assertIncomplete(self.assess())

    def test_active_adapter_requires_exact_hash(self):
        self.record["identity"]["adapter_id"] = "active-adapter"
        self.refresh()
        self.assertIncomplete(self.assess())

    def test_paths_and_regular_files_are_enforced(self):
        artifact = self.receipts["production_inference"]["artifacts"][0]
        path = self.root / artifact["path"]
        target = path.with_name("target.txt")
        path.rename(target)
        path.symlink_to(target.name)
        self.assertIncomplete(self.assess())
        artifact["path"] = "../outside.txt"
        self.refresh()
        self.assertIncomplete(self.assess())
        self.assertIncomplete(assessment.assess(".", self.root))

    def test_malformed_paths_return_errors_instead_of_raising(self):
        for path in (None, 12, {}, [], "", ".", "..", "/absolute", "a/../b", "a\\b", "a\nfile"):
            with self.subTest(path=path):
                self.assertIncomplete(assessment.assess(path, self.root))

    def test_read_budgets_are_enforced(self):
        with patch.object(assessment, "MAX_ARTIFACT", 2):
            self.assertIncomplete(self.assess())
        with patch.object(assessment, "MAX_TOTAL", 1):
            self.assertIncomplete(self.assess())

    def test_duplicate_json_fields_and_automatic_qualification_are_rejected(self):
        raw = (self.root / "record.json").read_text()
        (self.root / "record.json").write_text('{"schema":"duplicate",' + raw[1:])
        self.assertIncomplete(self.assess())
        self.record["independence_qualified"] = True
        self.write("record.json", self.record)
        self.assertIncomplete(self.assess())

    def test_cli_is_read_only_unless_new_output_is_explicit(self):
        before = {path.name: path.read_bytes() for path in self.root.iterdir()}
        args = ["record.json", "--evidence-root", str(self.root)]
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(0, assessment.main(args))
        self.assertEqual(before, {path.name: path.read_bytes() for path in self.root.iterdir()})
        output = self.root / "assessment.json"
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(0, assessment.main(args + ["--output", str(output)]))
        self.assertFalse(json.loads(output.read_text())["independence_qualified"])
        with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            assessment.main(args + ["--output", str(output)])


if __name__ == "__main__":
    unittest.main()
