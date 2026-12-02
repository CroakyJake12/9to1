"""Retained setup-to-Cycle constraints; real SQLite/files/recipe subprocesses.

Model, dataset eligibility, backend arithmetic and systemd dispatch are fixtures.
The conversion test executes a synthetic pinned CPU recipe, not ALORA training.
"""
import copy
import json
from pathlib import Path
import unittest
from unittest import mock

import alora_backend as artifacts
import training_admission as admission
import training_api
import training_budget as budget
import training_cycle as cycles
from state import Fault
import test_training_admission as admission_fixtures
import test_training_conversion as conversion_fixtures


POLICY = {"schema": budget.EXECUTION_CONSTRAINTS_SCHEMA, "min_free_disk_gib": 70}


class SetupConstraintTests(unittest.TestCase):
    def test_exact_integer_resource_selection_is_copied_without_a_new_default(self):
        value = admission_fixtures.AdmissionTests.selected_setup(self)
        self.assertNotIn("min_free_disk_gib", admission.setup(value)["resources"])
        self.assertIsNone(admission.setup_execution_constraints(value["resources"]))
        for selected in (50, 70, 1_048_576):
            with self.subTest(selected=selected):
                value["resources"]["min_free_disk_gib"] = selected
                result = admission.setup(value)
                self.assertEqual(result["resources"]["min_free_disk_gib"], selected)
                value["resources"]["min_free_disk_gib"] = 90
                self.assertEqual(result["resources"]["min_free_disk_gib"], selected)

    def test_unknown_or_unenforceable_resource_policies_refuse(self):
        for selected in (None, True, False, 49, 0, -1, 70.0, "70", {}, [],
                         float("nan"), float("inf"), 1_048_577, 10**400):
            with self.subTest(selected=repr(selected)):
                value = admission_fixtures.AdmissionTests.selected_setup(self)
                value["resources"]["min_free_disk_gib"] = selected
                with self.assertRaises(Fault) as caught:
                    admission.setup(value)
                self.assertEqual(caught.exception.status, 422)
        value = admission_fixtures.AdmissionTests.selected_setup(self)
        value["resources"]["execution_constraints"] = POLICY
        with self.assertRaisesRegex(Fault, "Unexpected"):
            admission.setup(value)


class ObjectiveConstraintTests(unittest.TestCase):
    for name in ("setUp", "create", "start", "complete", "valid_strategy", "_prepared",
                 "_import_request", "_pin_import", "patch", "document", "fixture",
                 "factory", "register", "post", "observe"):
        locals()[name] = getattr(admission_fixtures.AdmissionTests, name)
    del name

    def selected_setup(self):
        value = admission_fixtures.AdmissionTests.selected_setup(self)
        value["resources"]["min_free_disk_gib"] = 70
        return value

    def recovered(self):
        return training_api.TrainingApi(self.state, scheduler=self.scheduler,
                                        cycle_factory=self.factory)

    def admission_body(self):
        view = self.observe()
        self.assertTrue(view["ready"], view["blockers"])
        self.assertEqual(view["execution_constraints"], POLICY)
        return {"ticket_id": view["ticket"]["id"], "ticket_sha256": view["ticket"]["sha256"]}

    def assert_plan(self, cycle_id, owner=None):
        api = owner or self.api
        _, record = api._cycle(cycle_id)
        self.assertEqual(record["schema"], cycles.CONSTRAINED_SCHEMA)
        self.assertEqual(record["plan"]["schema"], cycles.CONSTRAINED_SCHEMA)
        self.assertEqual(record["plan"]["execution_constraints"], POLICY)
        self.assertEqual(record["phase"], "baseline")
        self.assertIsNone(record["active"])
        return record

    def test_saved_objective_and_mentor_context_keep_exact_selected_floor(self):
        self.body["training_setup"] = self.selected_setup()
        original = copy.deepcopy(self.body)
        created = self.create()
        self.assertEqual(created["training_setup"], original["training_setup"])
        self.body["training_setup"]["resources"]["min_free_disk_gib"] = 50
        recovered = self.recovered()
        stored = recovered.preparation._read(self.objective_id)
        self.assertEqual(stored["training_setup"], original["training_setup"])
        payload = recovered.preparation._request(stored)["steps"][0]["payload"]
        context = json.loads(payload["messages"][1]["content"])
        self.assertEqual(context["training_setup"]["resources"]["min_free_disk_gib"], 70)
        code, result = recovered.handle("POST", ["training", "objectives"], self.body,
                                         idempotency_key="changed-floor")
        self.assertEqual(code, 409, result)
        self.assertEqual(self.scheduler.calls, 0)

    def test_invalid_floor_is_refused_before_objective_or_scheduler_publication(self):
        self.body["training_setup"] = self.selected_setup()
        self.body["training_setup"]["resources"]["min_free_disk_gib"] = None
        code, result = self.api.handle("POST", ["training", "objectives"], self.body,
                                      idempotency_key="invalid-floor")
        self.assertEqual(code, 422, result)
        self.assertFalse(self.prep._path(self.objective_id).exists())
        self.assertEqual(self.scheduler.calls, 0)

    def test_ticket_and_actual_cycle_bind_policy_without_changing_workflow_bytes(self):
        self.fixture()
        workflow_path = self.folder / "workflow.json"
        before = workflow_path.read_bytes()
        body = self.admission_body()
        material, _, _ = self.api.admission._resolve(self.objective_id,
                self.workflow["id"], self.workflow_sha)
        self.assertEqual(body["ticket_sha256"], artifacts.digest(artifacts.canonical(material)))
        code, response = self.post("admit", body)
        self.assertEqual(code, 202, response)
        saved = response["request"]["result"]["admission"]
        record = self.assert_plan(saved["cycle_id"])
        self.assertEqual(record["plan_sha256"], saved["plan_sha256"])
        self.assertEqual(workflow_path.read_bytes(), before)
        calls = self.commands.call_count
        self.post("admit", body)
        self.assertEqual(self.commands.call_count, calls)

    def test_omitted_resource_selection_retains_legacy_plan_and_truthful_projection(self):
        self.fixture(change_setup=lambda value: value["resources"].pop("min_free_disk_gib"))
        view = self.observe()
        self.assertTrue(view["ready"], view["blockers"])
        self.assertIsNone(view["execution_constraints"])
        material, _, _ = self.api.admission._resolve(self.objective_id,
                self.workflow["id"], self.workflow_sha)
        self.assertEqual(material["plan"]["schema"], cycles.SCHEMA)
        self.assertNotIn("execution_constraints", material["plan"])
        self.commands.assert_not_called()

    def test_ready_ticket_does_not_claim_current_capacity_or_training(self):
        self.fixture()
        with mock.patch("training_jobs.host_sample", side_effect=AssertionError("metadata is not capacity")):
            view = self.observe()
        self.assertTrue(view["ready"], view["blockers"])
        self.assertEqual(view["execution_constraints"], POLICY)
        self.assertFalse(view["hardware_qualified"])
        self.commands.assert_not_called()

    def test_changed_or_removed_objective_floor_cannot_reuse_the_original_binding(self):
        self.fixture()
        body = self.admission_body()
        path = self.prep._path(self.objective_id)
        original = path.read_bytes()
        for selected in (None, 50, 80):
            with self.subTest(selected=selected):
                record = artifacts.document(original)
                resources = record["training_setup"]["resources"]
                if selected is None:
                    resources.pop("min_free_disk_gib")
                else:
                    resources["min_free_disk_gib"] = selected
                self.api._save(path, record)
                recovered = self.recovered()
                view = self.observe(owner=recovered)
                self.assertFalse(view["ready"])
                self.assertIn("different prepared objective", view["blockers"][0])
                code, response = self.post("admit", body, key="changed-"+str(selected), owner=recovered)
                self.assertEqual(code, 422, response)
                self.commands.assert_not_called()
        path.write_bytes(original)
        self.assertTrue(self.observe()["ready"])

    def test_saved_start_recreates_one_constrained_cycle_after_owner_restart(self):
        self.fixture()
        selection = {"workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_sha}
        code, response = self.post("start", selection)
        self.assertEqual(code, 202, response)
        recovered = self.recovered()
        recovered.admission._advance_one()
        saved = recovered.admission._stored(self.objective_id)
        self.assertEqual(saved["state"], "cycle-started")
        self.assert_plan(saved["cycle_id"], recovered)
        calls = self.commands.call_count
        again = self.recovered()
        again.admission._advance_one()
        self.assertEqual(self.commands.call_count, calls)
        self.assert_plan(saved["cycle_id"], again)

    def test_unknown_acknowledgement_preserves_same_policy_without_relaunch(self):
        self.fixture()
        body = self.admission_body()
        original_save = self.api._save
        def lose_ack(path, value):
            if Path(path).parent.name == "admissions" and value.get("state") == "cycle-started":
                raise OSError("synthetic admission acknowledgement loss")
            return original_save(path, value)
        with mock.patch.object(self.api, "_save", side_effect=lose_ack):
            code, response = self.post("admit", body, key="lost-ack")
        self.assertEqual(code, 503, response)
        self.assertTrue(response["request"]["outcome_unknown"])
        saved = self.api.admission._stored(self.objective_id)
        self.assertEqual(saved["state"], "admitting")
        calls = self.commands.call_count
        recovered = self.recovered()
        recovered.admission._advance_one()
        self.assertEqual(self.commands.call_count, calls)
        self.assert_plan(saved["cycle_id"], recovered)
        self.assertEqual(recovered.admission._stored(self.objective_id)["state"], "cycle-started")

    def test_cancelled_constrained_start_does_not_create_a_cycle_after_restart(self):
        self.fixture()
        self.post("start", {"workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_sha})
        self.post("cancel", {}, key="cancel")
        recovered = self.recovered()
        recovered.admission._advance_one()
        saved = recovered.admission._stored(self.objective_id)
        self.assertEqual(saved["state"], "cancelled")
        self.assertIsNone(saved["cycle_id"])
        self.commands.assert_not_called()


class ConvertedObjectiveConstraintTests(unittest.TestCase):
    for name in ("setUp", "create", "start", "complete", "valid_strategy", "_prepared",
                 "_import_request", "_pin_import", "patch", "document", "fixture", "factory",
                 "register", "post", "observe", "conversion_fixture", "fake_prepare", "advance",
                 "register_recipe", "real_scheduler", "wait_run"):
        locals()[name] = getattr(conversion_fixtures.ConversionTests, name)
    del name

    def selected_setup(self):
        value = admission_fixtures.AdmissionTests.selected_setup(self)
        value["resources"]["min_free_disk_gib"] = 70
        return value

    def test_real_cpu_conversion_and_saved_start_preserve_whole_objective_policy(self):
        from training_mentor_review import DEFAULT_POLICY
        evaluation = {"gate_resource_mode": "exclusive-cpu-v1", "gate_timeout_seconds": 600,
                      "heldout_pending": True, "mentor_review": dict(DEFAULT_POLICY)}
        self.conversion_fixture(evaluation=evaluation)
        original_workflow = (self.folder / "workflow.json").read_bytes()
        original_template = self.api.conversion._template(self.selection)
        converted = self.api.conversion._record(self.objective_id)
        request = artifacts.document(artifacts.pin(converted["request"]))
        objective = artifacts.document(artifacts.pin(request["objective"]))
        self.assertEqual(objective["training_setup"]["resources"]["min_free_disk_gib"], 70)
        self.register_recipe()
        engine = self.real_scheduler()
        self.advance()
        self.assertEqual(self.wait_run()["state"], "completed")
        self.api = training_api.TrainingApi(self.state, scheduler=self.scheduler, cycle_factory=self.factory)
        self.advance()
        derived = self.api.conversion._record(self.objective_id)
        self.assertEqual(derived["state"], "registered", derived)
        self.api.admission._advance_one()
        intent = self.api.admission._stored(self.objective_id)
        self.assertEqual(intent["state"], "cycle-started")
        _, record = self.api._cycle(intent["cycle_id"])
        self.assertEqual(record["plan"]["schema"], cycles.CONSTRAINED_SCHEMA)
        self.assertEqual(record["plan"]["execution_constraints"], POLICY)
        for key, value in evaluation.items():
            self.assertEqual(record["plan"][key], value)
        self.assertEqual(intent["template_selection"], self.selection)
        self.assertEqual(intent["selection"], derived["derived_selection"])
        view = self.api.admission.observe(self.objective_id, self.selection["workflow_id"],
                                          self.selection["workflow_sha256"])
        self.assertTrue(view["ready"], view["blockers"])
        self.assertEqual(view["execution_constraints"], POLICY)
        self.assertEqual((self.folder / "workflow.json").read_bytes(), original_workflow)
        self.assertEqual(self.api.conversion._template(self.selection), original_template)
        self.assertIsNone(record["active"])
        engine.generate.assert_not_called()
        code, observed = self.api.handle("GET", ["training", "cycles", intent["cycle_id"]])
        self.assertEqual(code, 200)
        self.assertEqual(observed["plan"]["execution_constraints"], POLICY)
