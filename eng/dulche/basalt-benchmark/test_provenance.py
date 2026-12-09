import copy
import json
import tempfile
import unittest
from pathlib import Path

import check_provenance
from basalt_benchmark import compare_receipts, validate_comparable, validate_receipt

ROOT = Path(__file__).resolve().parents[3]


def valid_receipt(model="Qwen4-35B-A3B", engine="basalt"):
    return {
        "schema_version": 1,
        "engine_label": engine,
        "model": model,
        "sampling": {"temperature": "fixture (default 0.7)", "stream": True, "include_usage": True},
        "levels": [{
            "concurrency": 2,
            "wall_seconds": 4.0,
            "request_count": 2,
            "error_count": 0,
            "checker_pass_count": 2,
            "aggregate_tokens_per_second": 50.0, "p95_latency_seconds": 1.0,
            "requests": [
                {"fixture_id": "fix-a", "checker_pass": True, "completion_tokens": 100},
                {"fixture_id": "fix-b", "checker_pass": True, "completion_tokens": 100},
            ],
        }],
    }


class ReceiptValidationTests(unittest.TestCase):
    def test_valid_receipt_passes(self):
        self.assertEqual([], validate_receipt(valid_receipt()))

    def test_missing_fields_are_actionable(self):
        receipt = valid_receipt()
        del receipt["levels"][0]["aggregate_tokens_per_second"]
        receipt["levels"][0]["checker_pass_count"] = 9
        receipt["sampling"] = {}
        errors = validate_receipt(receipt)
        self.assertTrue(any("sampling" in e for e in errors))
        self.assertTrue(any("checker_pass_count" in e for e in errors))
        self.assertTrue(any("aggregate" in e for e in errors))

    def test_compare_refuses_different_models_and_fixtures(self):
        left = valid_receipt()
        different_model = valid_receipt(model="Other-Model")
        with self.assertRaises(ValueError):
            validate_comparable(left, different_model)
        with self.assertRaises(ValueError):
            compare_receipts(left, different_model)

        different_fixtures = copy.deepcopy(left)
        different_fixtures["levels"][0]["requests"] = [
            {"fixture_id": "fix-x", "checker_pass": True, "completion_tokens": 100},
            {"fixture_id": "fix-y", "checker_pass": True, "completion_tokens": 100},
        ]
        with self.assertRaises(ValueError):
            validate_comparable(left, different_fixtures)

    def test_compare_accepts_comparable_receipts(self):
        text = compare_receipts(valid_receipt(), valid_receipt(engine="strata"))
        self.assertIn("ratio B/A", text)


class ProvenanceTreeTests(unittest.TestCase):
    def test_real_tree_passes_when_submodule_initialised(self):
        donor = ROOT / check_provenance.DONOR_REL
        if not (donor / "LICENSE").is_file():
            self.skipTest("Basalt submodule not initialised in this checkout")
        self.assertEqual([], check_provenance.check_donor_tree(ROOT))
        self.assertEqual([], check_provenance.check_csharp_mirror(ROOT))

    def test_fake_tree_reports_missing_licence_and_catalogue_drift(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            donor = root / check_provenance.DONOR_REL
            (donor / "docs/models").mkdir(parents=True)
            (donor / "docs/models/models.json").write_text(json.dumps({"models": [
                {"id": "Bogus-Model", "maxContext": 1, "input": ["text"], "maxGpus": 1, "expertsInRam": True},
            ]}), encoding="utf-8")
            catalog = root / check_provenance.CATALOG_REL
            catalog.parent.mkdir(parents=True)
            catalog.write_text('Version = "0.0.0"\nCommit = "deadbeef"\n', encoding="utf-8")
            errors = check_provenance.check_donor_tree(root) + check_provenance.check_csharp_mirror(root)
            joined = "\n".join(errors)
            self.assertIn("LICENSE missing", joined)
            self.assertIn("model ids differ", joined)
            self.assertIn("does not match the pinned", joined)

    def test_git_pin_check_uses_runner_and_reports_drift(self):
        def runner(root, *args, cwd=None):
            if "ls-tree" in args:
                return f"160000 commit {check_provenance.EXPECTED_COMMIT}\t{check_provenance.DONOR_REL}"
            if "rev-parse" in args:
                return "0" * 40
            if "describe" in args:
                return "v9.9.9"
            if "status" in args:
                return " M modified.py"
            raise AssertionError(args)

        with tempfile.TemporaryDirectory() as tmp:
            (Path(tmp) / check_provenance.DONOR_REL).mkdir(parents=True)
            errors = check_provenance.check_git_pin(Path(tmp), runner)
            self.assertTrue(any("donor HEAD is" in e for e in errors), errors)
            self.assertTrue(any("donor tag is" in e for e in errors), errors)
            self.assertTrue(any("donor tree is modified" in e for e in errors), errors)


if __name__ == "__main__":
    unittest.main()
