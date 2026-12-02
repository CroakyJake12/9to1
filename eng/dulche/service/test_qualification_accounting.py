"""CPU-only evidence accounting tests. No fake passing test receipt is accepted."""
from contextlib import redirect_stderr, redirect_stdout
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import qualify_independence as qualifier
from qualify_independence import suite_issues


class QualificationAccountingTests(unittest.TestCase):
    def test_empty_and_missing_discovery_are_not_success(self):
        self.assertTrue(suite_issues(0, 0, []))
        self.assertTrue(suite_issues(2, 1, [{"id": "a", "status": "passed"}]))

    def test_duplicate_or_missing_outcomes_are_not_success(self):
        row = {"id": "a", "status": "passed"}
        self.assertTrue(suite_issues(2, 2, [row, row]))
        self.assertTrue(suite_issues(2, 2, [row]))

    def test_skip_is_distinct_from_pass_and_strict_gate_refuses_it(self):
        cases = [{"id": "a", "status": "passed"}, {"id": "b", "status": "skipped"}]
        self.assertEqual([], suite_issues(2, 2, cases))
        self.assertTrue(suite_issues(2, 2, cases, require_all=True))
        self.assertEqual([], suite_issues(1, 1, cases[:1], require_all=True))

    def test_expected_failure_is_not_a_qualification_pass(self):
        for status in ("expected_failure", "unexpected_success", "error", "failed"):
            with self.subTest(status=status):
                self.assertTrue(suite_issues(1, 1, [{"id": "a", "status": status}]))

    def test_deferral_requires_exact_conserved_identity_and_count(self):
        cases = [{"id": "cpu", "status": "passed"}, {"id": "native", "status": "deferred"}]
        self.assertEqual([], suite_issues(2, 1, cases, require_all=True, deferred=1,
                                         discovered_ids=["cpu", "native"]))
        self.assertTrue(suite_issues(2, 1, cases, deferred=0))
        self.assertTrue(suite_issues(2, 2, cases, deferred=1))
        self.assertTrue(suite_issues(2, 1, cases, deferred=1, discovered_ids=["cpu", "different"]))


class QualificationProfileTests(unittest.TestCase):
    """Run real unittest bodies through main; only discovery/host files are fixtures."""
    def execute(self, modules, *, profile="cloud", inventory=None, require_all=False,
                after=None, missing_root=False):
        events = []

        def make_case(identity, outcome):
            class Witness(unittest.TestCase):
                def id(self):
                    return identity

                def runTest(self):
                    events.append(identity)
                    if outcome == "fail":
                        self.fail("Real failing fixture body")
                    elif outcome == "skip":
                        self.skipTest("New unlisted host capability")
                    elif outcome == "error":
                        raise RuntimeError("Real fixture exception")
            return Witness()

        def discover(name):
            if modules[name] is None:
                return unittest.TestLoader().loadTestsFromName("absent_qualification_import_fixture")
            return unittest.TestSuite(make_case(*value) for value in modules[name])

        before = {"source.py": "a" * 64}
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            report = root / "report.json"
            roots = (root / "absent",) if missing_root else (root,)
            argv = ["--report", str(report)]
            if profile is not None:
                argv += ["--profile", profile]
            if require_all:
                argv.append("--require-all")
            with patch.object(qualifier, "SUITES", {name: "Fixture scope" for name in modules}), \
                    patch.object(qualifier, "CLOUD_DEFERRED", inventory or {}), \
                    patch.object(qualifier, "SOURCE_ROOTS", roots), patch.object(qualifier, "REPO", root), \
                    patch.object(qualifier, "snapshot", side_effect=[before, before if after is None else after]), \
                    patch.object(unittest.defaultTestLoader, "loadTestsFromName", side_effect=discover), \
                    redirect_stderr(io.StringIO()), redirect_stdout(io.StringIO()):
                code = qualifier.main(argv)
            value = json.loads(report.read_text())
        return code, value, events

    def native(self, identity="native"):
        return {identity: {"capability": "fixture-native-only", "reason": "Exact fixture needs native custody."}}

    def test_cloud_does_not_execute_deferred_body_or_certify_full_gate(self):
        code, value, events = self.execute({"fixture": [("cpu", "pass"), ("native", "fail")]},
                                           inventory=self.native())
        self.assertEqual(code, 0)
        self.assertEqual(events, ["cpu"])
        self.assertEqual(value["profile"], "cloud")
        self.assertTrue(value["profile_successful"])
        self.assertTrue(value["all_executed_tests_passed"])
        self.assertFalse(value["selected_software_tests_successful"])
        self.assertFalse(value["all_selected_software_tests_passed"])
        self.assertFalse(value["modules"][0]["successful"])
        self.assertFalse(value["complete_independence_qualified"])
        self.assertFalse(value["real_hardware_qualified"])
        self.assertEqual(value["counts"], {"tests_discovered": 2, "tests_run": 1, "deferred": 1,
            "passed": 1, "failed": 0, "error": 0, "skipped": 0, "expected_failure": 0, "unexpected_success": 0})
        self.assertEqual(value["deferred_cases"], [{"id": "native", "status": "deferred", **self.native()["native"]}])

    def test_default_full_profile_runs_every_body_and_preserves_failure(self):
        code, value, events = self.execute({"fixture": [("cpu", "pass"), ("native", "fail")]},
                                           profile=None, inventory=self.native())
        self.assertEqual(code, 1)
        self.assertEqual(events, ["cpu", "native"])
        self.assertEqual(value["profile"], "full")
        self.assertEqual(value["counts"]["deferred"], 0)
        self.assertEqual(value["counts"]["failed"], 1)
        self.assertFalse(value["selected_software_tests_successful"])
        self.assertEqual(value["deferred_inventory"], [])

    def test_default_full_skip_semantics_and_require_all_remain_unchanged(self):
        modules = {"fixture": [("cpu", "pass"), ("native", "skip")]}
        for require_all, expected in ((False, 0), (True, 1)):
            with self.subTest(require_all=require_all):
                code, value, events = self.execute(modules, profile=None, require_all=require_all)
                self.assertEqual(code, expected)
                self.assertEqual(events, ["cpu", "native"])
                self.assertEqual(value["selected_software_tests_successful"], not require_all)
                self.assertFalse(value["all_selected_software_tests_passed"])
                self.assertFalse(value["all_executed_tests_passed"])

    def test_full_positive_gate_keeps_both_legacy_booleans_true(self):
        code, value, events = self.execute({"fixture": [("cpu", "pass")]}, profile="full", require_all=True)
        self.assertEqual((code, events), (0, ["cpu"]))
        for field in ("profile_successful", "all_executed_tests_passed", "selected_software_tests_successful",
                      "all_selected_software_tests_passed"):
            self.assertIs(value[field], True, field)

    def test_new_unlisted_failures_errors_and_skips_fail_cloud(self):
        for outcome, key in (("fail", "failed"), ("error", "error"), ("skip", "skipped")):
            with self.subTest(outcome=outcome):
                code, value, events = self.execute({"fixture": [("cpu", "pass"), ("native", "fail"),
                                                               ("new", outcome)]}, inventory=self.native())
                self.assertEqual(code, 1)
                self.assertEqual(events, ["cpu", "new"])
                self.assertEqual(value["counts"][key], 1)
                self.assertFalse(value["profile_successful"])
                self.assertTrue(value["effective_require_all"])

    def test_unmatched_inventory_is_a_visible_failure(self):
        code, value, events = self.execute({"fixture": [("cpu", "pass")]}, inventory=self.native("renamed"))
        self.assertEqual((code, events), (1, ["cpu"]))
        self.assertEqual(value["undiscovered_inventory_ids"], ["renamed"])
        self.assertFalse(value["profile_successful"])

    def test_import_error_is_executed_and_cannot_be_hidden_by_inventory(self):
        code, value, events = self.execute({"fixture": [("cpu", "pass")], "missing": None},
                                           inventory=self.native())
        self.assertEqual((code, events), (1, ["cpu"]))
        self.assertEqual(value["counts"]["error"], 1)
        self.assertEqual(value["counts"]["deferred"], 0)
        self.assertEqual(value["undiscovered_inventory_ids"], ["native"])
        self.assertIn("ImportError", value["modules"][1]["cases"][0]["diagnostics"][0])

    def test_duplicate_ids_including_deferred_cases_are_not_hidden(self):
        for deferred in (False, True):
            with self.subTest(deferred=deferred):
                code, value, events = self.execute({"first": [("cpu", "pass"), ("duplicate", "pass")],
                                                   "second": [("duplicate", "pass")]},
                                                  inventory=self.native("duplicate") if deferred else {})
                self.assertEqual(code, 1)
                self.assertEqual(value["duplicate_test_ids"], ["duplicate"])
                self.assertFalse(value["profile_successful"])
                self.assertEqual(events.count("duplicate"), 0 if deferred else 2)

    def test_no_passing_execution_cannot_qualify_a_profile(self):
        code, value, events = self.execute({"fixture": [("native", "fail")]}, inventory=self.native())
        self.assertEqual((code, events), (1, []))
        self.assertEqual(value["counts"]["tests_run"], 0)
        self.assertEqual(value["counts"]["deferred"], 1)
        self.assertFalse(value["all_executed_tests_passed"])

    def test_empty_module_discovery_cannot_qualify(self):
        code, value, _ = self.execute({"fixture": [("cpu", "pass")], "empty": []})
        self.assertEqual(code, 1)
        self.assertIn("empty discovery", value["modules"][1]["accounting_issues"])

    def test_source_drift_still_invalidates_otherwise_passing_cloud_profile(self):
        code, value, events = self.execute({"fixture": [("cpu", "pass")]}, after={"source.py": "b" * 64})
        self.assertEqual((code, events), (1, ["cpu"]))
        self.assertEqual(value["changed_during_run"], ["source.py"])
        self.assertFalse(value["all_executed_tests_passed"])

    def test_missing_source_root_still_invalidates_profile(self):
        code, value, events = self.execute({"fixture": [("cpu", "pass")]}, missing_root=True)
        self.assertEqual((code, events), (1, ["cpu"]))
        self.assertEqual(value["missing_source_roots"], ["absent"])
        self.assertFalse(value["selected_software_tests_successful"])
