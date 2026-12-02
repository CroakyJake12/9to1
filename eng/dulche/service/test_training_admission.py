"""Real local admission/state/Cycle fixtures; inference, corpus and OS dispatch mocked.

The fixture corpus explicitly remains software_test_only. These tests qualify
identity/restart/control plumbing, not real evaluation, model training or GPUs.
"""
import copy
import json
import os
from pathlib import Path
import subprocess
import unittest
from unittest import mock

import alora_backend as artifacts
import training_admission as admission
import training_api
import training_cycle as cycles
import training_jobs as jobs
import test_training_preparation as preparation_fixtures
from state import Fault


class AdmissionTests(unittest.TestCase):
    setUp = preparation_fixtures.PreparationTests.setUp
    create = preparation_fixtures.PreparationTests.create
    start = preparation_fixtures.PreparationTests.start
    complete = preparation_fixtures.PreparationTests.complete
    valid_strategy = preparation_fixtures.PreparationTests.valid_strategy
    _prepared = preparation_fixtures.PreparationTests._prepared
    _import_request = preparation_fixtures.PreparationTests._import_request
    _pin_import = preparation_fixtures.PreparationTests._pin_import

    def patch(self, patcher):
        result = patcher.start()
        self.addCleanup(patcher.stop)
        return result

    def document(self, path, value, executable=False):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(value if isinstance(value, bytes) else artifacts.canonical(value))
        if executable:
            path.chmod(0o700)
        return {"path": str(path), "sha256": artifacts.digest(path.read_bytes())}

    def selected_setup(self):
        return {"schema": "train-setup-v1", "instructions": "Preserve regression behavior",
                "backend_id": "independent-workflow-v1", "reviewer_model": "reviewer",
                "starting_artifact": {"kind": "base", "sha256": None},
                "resources": {"ram_mib": 1024, "vram_mib": 0,
                              "max_gpu_temperature_c": 68, "max_wall_seconds": 3600,
                              "power_watts": None, "inactivity_seconds": None}}

    def fixture(self, *, change_setup=None):
        self.body["device_ids"] = ["cpu"]
        self.body["training_setup"] = self.selected_setup()
        if change_setup:
            change_setup(self.body["training_setup"])
        record = self._prepared()
        self.prep.review_import(self.objective_id, self._pin_import(self._import_request(record)))
        record = self.prep._read(self.objective_id)
        self.record_sha = artifacts.digest(self.prep._path(self.objective_id).read_bytes())
        self.folder = Path(self.state.directory) / "fixture"
        dataset = self.document(self.folder / "dataset.json", {
            "schema": 1, "purpose": "software_test_only",
            "files": [{"split": name, "sha256": str(i)*64}
                      for i, name in enumerate(("train", "validation", "final_held_out"), 1)]})
        handoff = record["reviewed_import"]
        self.imported = {"schema": "alora-reviewed-import-receipt-v1", "purpose": "real_training",
                         "objective_id": self.objective_id, "objective_record_sha256": self.record_sha,
                         "request_sha256": handoff["request_sha256"],
                         "candidate_train_sha256": handoff["candidate_train_sha256"],
                         "manifest_sha256": dataset["sha256"], "reviewer": "reviewer",
                         "target_model": "target", "custody_bytes_verified": True,
                         "independent_authorship_proven": False, "training_started": False}
        receipt = self.document(self.folder / "import-receipt.json", self.imported)
        executable = self.document(self.folder / "never-executed", b"#!/bin/sh\nexit 99\n", True)
        evaluator = self.document(self.folder / "never-evaluated", b"#!/bin/sh\nexit 98\n", True)
        self.binding = {"schema": admission.BINDING_SCHEMA, "objective_id": self.objective_id,
                        "objective_record_sha256": self.record_sha, "backend_id": "independent-workflow-v1",
                        "import_receipt": receipt, "reviewer_model": "reviewer",
                        "starting_artifact": {"kind": "base", "sha256": None},
                        "deployment": None, "profile_provenance": {"kind": "not-applicable", "receipt": None},
                        "evaluation": {"validation_id": "independent-validation",
                                       "heldout_id": "reserved-final", "required_checks": ["behavior", "regression"],
                                       "target_cycles": 2, "max_cycles": 3, "gate_executable": evaluator}}
        binding = self.document(self.folder / "train-binding.json", self.binding)
        self.workflow = {"schema": jobs.SCHEMA, "purpose": "real_training",
                         "id": "bound-fixture", "model": "target", "worker_protocol": "checkpoint-yield-v1",
                         "executable": executable, "arguments": [], "cwd": str(self.folder),
                         "inputs": [binding, receipt, evaluator], "dataset_manifest": dataset,
                         "dataset_root": str(self.folder), "device": "cpu",
                         "limits": {"ram_mib": 16, "min_free_ram_mib": 16, "vram_mib": 0,
                                    "checkpoint_reserve_bytes": 1024, "max_checkpoint_bytes": 4096,
                                    "wall_seconds": 60, "progress_timeout_seconds": 10,
                                    "checkpoint_grace_seconds": 5}}
        jobs.custody_path()
        from custody import provenance
        self.patch(mock.patch.object(provenance, "validate_dataset_manifest", side_effect=lambda x, **_: x))
        self.patch(mock.patch.object(provenance, "verify_dataset_files"))
        self.patch(mock.patch.object(jobs, "host_sample", return_value={"available_disk_bytes": 100*jobs.GiB}))
        self.commands = self.patch(mock.patch.object(jobs, "run", return_value=subprocess.CompletedProcess([], 0, "", "")))
        self.patch(mock.patch.dict(os.environ, {"XDG_CONFIG_HOME": str(self.folder / "config")}))
        self.register()
        self.api.cycle_factory = self.factory
        return record

    def factory(self, cid):
        return cycles.Cycle(self.state.directory, cid, trainer=self.api.trainer, unit=lambda _: "active")

    def register(self):
        ref = self.document(self.folder / "workflow.json", self.workflow)
        self.workflow_sha = ref["sha256"]
        # Revisions in a test get a clean test-only registration file; production
        # never replaces a registered workflow ID with changed input.
        existing = Path(self.state.directory) / "training/workflows" / (self.workflow["id"] + ".json")
        existing.unlink(missing_ok=True)
        self.api.trainer.register(ref["path"], ref["sha256"])

    def observe(self, owner=None):
        return (owner or self.api).handle("GET", ["training", "objectives", self.objective_id, "admission"],
                 query={"workflow_id": [self.workflow["id"]], "workflow_sha256": [self.workflow_sha]})[1]

    def post(self, action, body, key="action", owner=None):
        return (owner or self.api).handle("POST", ["training", "objectives", self.objective_id, action],
                                         body, idempotency_key=key)

    def change_binding(self):
        ref = self.document(self.folder / "train-binding.json", self.binding)
        self.workflow["inputs"][0] = ref
        self.register()

    def test_explicit_cpu_evaluation_mode_reaches_cycle_plan_with_heldout_pending(self):
        self.fixture()
        self.binding["evaluation"].update(gate_resource_mode="exclusive-cpu-v1",
                                           gate_timeout_seconds=600,heldout_pending=True)
        self.change_binding()
        material,_,_ = self.api.admission._resolve(self.objective_id,self.workflow["id"],self.workflow_sha)
        self.assertEqual(material["plan"]["gate_resource_mode"],"exclusive-cpu-v1")
        self.assertEqual(material["plan"]["gate_timeout_seconds"],600)
        self.assertIs(material["plan"]["heldout_pending"],True)
        self.commands.assert_not_called()
        self.binding["evaluation"]["heldout_pending"] = False
        self.change_binding()
        view = self.observe()
        self.assertFalse(view["ready"])
        self.assertIn("unseen final custody",view["blockers"][0])


    def test_typed_setup_saved_separately_and_forwarded_to_mentor(self):
        self.body["training_setup"] = self.selected_setup()
        self.body["device_ids"] = ["cpu"]
        created = self.create()
        self.assertEqual(created["training_setup"], self.body["training_setup"])
        self.assertEqual(created["state"], "saved")
        request = self.prep._request(self.prep._read(self.objective_id))
        payload = request["steps"][0]["payload"]
        context = json.loads(payload["messages"][1]["content"])
        self.assertEqual(context["training_setup"]["instructions"], "Preserve regression behavior")
        self.assertEqual(self.scheduler.calls, 0)

    def test_setup_rejects_unsafe_temperature_and_ambiguous_artifact(self):
        value = self.selected_setup()
        value["resources"]["max_gpu_temperature_c"] = 69
        with self.assertRaisesRegex(Fault, "68 C"):
            admission.setup(value)
        value = self.selected_setup()
        value["starting_artifact"] = {"kind": "adapter", "sha256": None}
        with self.assertRaisesRegex(Fault, "digest"):
            admission.setup(value)
        with self.assertRaisesRegex(Fault, "distinct"):
            admission.setup(self.selected_setup(), mentor="REVIEWER")

    def test_ticket_contains_no_rows_and_admission_uses_actual_cycle(self):
        self.fixture()
        view = self.observe()
        self.assertTrue(view["ready"], view["blockers"])
        self.assertFalse(view["hardware_qualified"])
        self.assertNotIn("rows", json.dumps(view))
        ticket = view["ticket"]
        body = {"ticket_id": ticket["id"], "ticket_sha256": ticket["sha256"]}
        code, response = self.post("admit", body)
        self.assertEqual(code, 202, response)
        saved = response["request"]["result"]["admission"]
        self.assertEqual(saved["state"], "cycle-started")
        record = self.api._cycle(saved["cycle_id"])[1]
        self.assertEqual(record["phase"], "baseline")
        self.assertIsNone(record["active"])
        self.assertEqual(record["plan"]["required_checks"], ["behavior", "regression"])
        self.assertEqual(record["plan"]["models"], ["mentor", "reviewer", "target"])
        count = self.commands.call_count
        self.assertGreater(count, 0)
        self.post("admit", body)
        self.assertEqual(self.commands.call_count, count)
        self.assertEqual(self.api.admission.observe(self.objective_id)["cycle_id"], saved["cycle_id"])

    def test_changed_corpus_receipt_is_blocked_without_process_dispatch(self):
        self.fixture()
        self.imported["manifest_sha256"] = "0"*64
        ref = self.document(self.folder / "import-receipt.json", self.imported)
        self.binding["import_receipt"] = ref
        self.workflow["inputs"][1] = ref
        self.change_binding()
        view = self.observe()
        self.assertFalse(view["ready"])
        self.assertIn("Imported corpus", view["blockers"][0])
        self.commands.assert_not_called()

    def test_historical_or_other_objective_binding_is_not_reused(self):
        self.fixture()
        self.binding["objective_record_sha256"] = "f"*64
        self.change_binding()
        view = self.observe()
        self.assertFalse(view["ready"])
        self.assertIn("different prepared objective", view["blockers"][0])

    def test_ticket_cannot_outlive_configuration_or_candidate_bytes(self):
        self.fixture()
        ticket = self.observe()["ticket"]
        path = Path(self.prep.get(self.objective_id)["candidate"]["splits"]["train"]["path"])
        path.write_bytes(path.read_bytes()+b" ")
        code, response = self.post("admit", {"ticket_id": ticket["id"], "ticket_sha256": ticket["sha256"]})
        self.assertEqual(code, 409, response)
        self.commands.assert_not_called()

    def test_unsupported_power_selection_is_an_explicit_blocker(self):
        self.fixture(change_setup=lambda v: v["resources"].update(power_watts=200))
        view = self.observe()
        self.assertFalse(view["ready"])
        self.assertIn("does not enforce a power", view["blockers"][0])
        self.commands.assert_not_called()

    def test_missing_independent_evaluator_is_never_ready(self):
        self.fixture()
        self.binding["evaluation"]["gate_executable"] = {"path": "/unregistered/gate", "sha256": "1"*64}
        self.change_binding()
        view = self.observe()
        self.assertFalse(view["ready"])
        self.assertIn("independent evaluator", view["blockers"][0])

    def test_start_intent_survives_new_api_and_advances_without_ui(self):
        self.fixture()
        selection = {"workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_sha}
        code, response = self.post("start", selection)
        self.assertEqual(code, 202, response)
        recovered = training_api.TrainingApi(self.state, scheduler=self.scheduler, cycle_factory=self.factory)
        self.assertEqual(recovered.admission.observe(self.objective_id)["automatic_intent"]["selection"], selection)
        recovered.admission._advance_one()
        current = recovered.admission.observe(self.objective_id)
        self.assertEqual(current["automatic_intent"]["state"], "cycle-started")
        self.assertIsNotNone(current["cycle_id"])
        count = self.commands.call_count
        recovered.admission._advance_one()
        self.assertEqual(self.commands.call_count, count)

    def test_cancelled_start_intent_cannot_dispatch(self):
        self.fixture()
        self.post("start", {"workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_sha})
        self.post("cancel", {}, key="cancel")
        self.api.admission._advance_one()
        view = self.observe()
        self.assertFalse(view["ready"])
        self.assertEqual(view["automatic_intent"]["state"], "cancelled")
        self.commands.assert_not_called()

    def test_lost_start_ack_retains_exact_cycle_and_does_not_redispatch(self):
        self.fixture()
        self.post("start", {"workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_sha})
        ticket = self.observe()["ticket"]
        original_save = self.api._save
        def fail_final(path, record):
            if Path(path).parent.name == "admissions" and record.get("state") == "cycle-started":
                raise OSError("fixture lost acknowledgement")
            original_save(path, record)
        with mock.patch.object(self.api, "_save", side_effect=fail_final):
            code, result = self.post("admit", {"ticket_id": ticket["id"], "ticket_sha256": ticket["sha256"]}, key="start-cycle")
        self.assertEqual(code, 503)
        self.assertTrue(result["request"]["outcome_unknown"])
        current = self.api.admission.observe(self.objective_id)
        self.assertIsNotNone(current["cycle_id"])
        self.assertEqual(current["automatic_intent"]["state"], "admitting")
        calls = self.commands.call_count
        self.api.admission._advance_one()
        self.assertEqual(self.commands.call_count, calls)

    def test_get_refuses_ambiguous_selection(self):
        self.fixture()
        with self.assertRaisesRegex(Fault, "one admission"):
            self.api.handle("GET", ["training", "objectives", self.objective_id, "admission"],
                            query={"workflow_id": ["one", "two"], "workflow_sha256": [self.workflow_sha]})

    def test_pre_dispatch_crash_resumes_only_proven_unstarted_cycle(self):
        self.fixture()
        self.post("start", {"workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_sha})
        ticket = self.observe()["ticket"]
        class Crash(BaseException):
            pass
        original_save = self.api._save
        def crash_after_save(path, record):
            original_save(path, record)
            if Path(path).parent.name == "admissions" and record.get("state") == "admitting":
                raise Crash()
        with mock.patch.object(self.api, "_save", side_effect=crash_after_save):
            with self.assertRaises(Crash):
                self.post("admit", {"ticket_id": ticket["id"], "ticket_sha256": ticket["sha256"]},
                          key="crashed-before-process")
        self.commands.assert_not_called()
        def recovered_factory(cid):
            return cycles.Cycle(self.state.directory, cid, trainer=self.api.trainer,
                                unit=lambda _: "active" if self.commands.call_count else "absent")
        recovered = training_api.TrainingApi(self.state, scheduler=self.scheduler,
                                              cycle_factory=recovered_factory)
        recovered.admission._advance_one()
        saved = recovered.admission._stored(self.objective_id)
        self.assertEqual(saved["state"], "cycle-started")
        self.assertEqual(saved["recovery_generation"], 1)
        self.assertGreater(self.commands.call_count, 0)
        self.assertEqual(len(list((Path(self.state.directory) / "training/cycles").iterdir())), 1)

    def test_unknown_owner_state_is_not_restarted(self):
        self.fixture()
        ticket = self.observe()["ticket"]
        self.post("admit", {"ticket_id": ticket["id"], "ticket_sha256": ticket["sha256"]})
        saved = self.api.admission._stored(self.objective_id)
        saved["state"] = "admitting"
        self.api._save(self.api.admission._path(self.objective_id), saved)
        self.api.cycle_factory = lambda cid: cycles.Cycle(self.state.directory, cid,
                trainer=self.api.trainer, unit=lambda _: "deactivating")
        before = self.commands.call_count
        self.api.admission._advance_one()
        current = self.api.admission._stored(self.objective_id)
        self.assertEqual(current["state"], "dispatch-uncertain")
        self.assertEqual(self.commands.call_count, before)

    def test_foreign_cycle_in_admission_cannot_be_cancelled(self):
        self.fixture()
        self.post("start", {"workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_sha})
        saved = self.api.admission._stored(self.objective_id)
        saved.update(cycle_id="foreign-cycle", plan_sha256="1"*64)
        self.api._save(self.api.admission._path(self.objective_id), saved)
        with self.assertRaisesRegex(Fault, "cycle ownership"):
            self.api.admission.cancel_intent(self.objective_id)
        self.commands.assert_not_called()

    def test_actual_owner_digest_must_match_selected_revision(self):
        self.fixture()
        ticket = self.observe()["ticket"]
        with mock.patch.object(self.api.trainer, "workflow", return_value=(self.workflow, "e"*64)):
            code, response = self.post("admit", {"ticket_id": ticket["id"], "ticket_sha256": ticket["sha256"]})
        self.assertEqual(code, 422, response)
        self.assertIn("changed during admission", response["request"]["error"])
        self.commands.assert_not_called()


    def test_manual_promotion_default_is_compatible_and_automatic_is_blocked(self):
        self.fixture(change_setup=lambda value: value.update(promotion_policy="after_gates"))
        view = self.observe()
        self.assertFalse(view["ready"])
        self.assertIn("Automatic promotion is unavailable", view["blockers"][0])
        self.commands.assert_not_called()
        value = self.selected_setup()
        value["promotion_policy"] = "manual"
        self.assertEqual(admission.setup(value)["promotion_policy"], "manual")
        value["promotion_policy"] = "undeclared"
        with self.assertRaisesRegex(Fault, "Unknown candidate promotion"):
            admission.setup(value)

    def test_alora_binding_uses_registered_acyclic_deployment_pin_and_transferred_provenance(self):
        # Metadata-only fixture: CPU device/custody remain mocked; real ALORA
        # verify_deployment would independently reject this synthetic backend.
        seed = "9"*64
        self.fixture(change_setup=lambda value: value.update(
            backend_id=artifacts.BACKEND, starting_artifact={"kind":"checkpoint","sha256":seed}))
        policy = {"id":"fixture-policy","authorization":{"path":"/fixture/authority","sha256":"7"*64}}
        self.imported.update(vocab_size=248320,max_tokens=512,corpus_policy=policy)
        receipt = self.document(self.folder/"import-receipt.json",self.imported)
        self.workflow["inputs"][1] = receipt
        deployment = self.document(self.folder/"deployment.json", {
            "schema":artifacts.DEPLOYMENT,"id":self.workflow["id"],
            "dataset":{"manifest":self.workflow["dataset_manifest"],"vocab_size":248320,"max_tokens":512},
            "recovered_backend":{"checkpoint":{"sha256":seed},"corpus_policy":policy,
                "initialization_policy":{"bootstrap":"fixture-reset-only"}},
            "profile_record_sha256":"8"*64})
        proof = self.document(self.folder/"profile-transfer.json", {
            "kind":"transferred","target_manifest_sha256":self.workflow["dataset_manifest"]["sha256"],
            "target_profile_sha256":"8"*64,"fresh_activation_observations":False})
        self.binding.update(backend_id=artifacts.BACKEND,
            starting_artifact={"kind":"checkpoint","sha256":seed},import_receipt=receipt,
            deployment=deployment["path"],profile_provenance={"kind":"transferred","receipt":proof})
        self.workflow["inputs"] += [deployment,proof]
        self.workflow["arguments"] = ["--spec",deployment["path"],"--spec-sha256",deployment["sha256"]]
        self.change_binding()
        view = self.observe()
        self.assertTrue(view["ready"],view["blockers"])
        self.assertEqual(view["profile_provenance"],"transferred")
        self.assertFalse(view["hardware_qualified"])
        self.assertEqual(view["initialization_policy"]["bootstrap"],"fixture-reset-only")
        self.workflow["arguments"][-1] = "0"*64
        self.register()
        view = self.observe()
        self.assertFalse(view["ready"])
        self.assertIn("registered executable arguments",view["blockers"][0])
        self.commands.assert_not_called()

    def test_global_stop_during_expensive_validation_prevents_cycle_dispatch(self):
        self.fixture()
        ticket = self.observe()["ticket"]
        original = self.api.trainer.workflow
        def stop_during_validation(wid):
            result = original(wid)
            self.state.set("stop_all",True)
            self.state.set("stop_generation",self.state.get("stop_generation",0)+1)
            return result
        with mock.patch.object(self.api.trainer,"workflow",side_effect=stop_during_validation):
            code,response = self.post("admit",{"ticket_id":ticket["id"],"ticket_sha256":ticket["sha256"]})
        self.assertEqual(code,422,response)
        self.assertIn("was stopped",response["request"]["error"])
        self.assertFalse(response["request"]["outcome_unknown"])
        self.commands.assert_not_called()
        self.assertFalse((Path(self.state.directory)/"training/cycles").exists())

    def test_stop_after_admitting_checkpoint_is_checked_before_owner_start(self):
        self.fixture()
        ticket = self.observe()["ticket"]
        original = self.api._save
        def stop_after_admitting(path,record):
            original(path,record)
            if Path(path).parent.name=="admissions" and record.get("state")=="admitting":
                self.state.set("stop_all",True)
                self.state.set("stop_generation",self.state.get("stop_generation",0)+1)
        with mock.patch.object(self.api,"_save",side_effect=stop_after_admitting):
            code,response = self.post("admit",{"ticket_id":ticket["id"],"ticket_sha256":ticket["sha256"]})
        self.assertEqual(code,422,response)
        self.assertFalse(response["request"]["outcome_unknown"])
        self.commands.assert_not_called()
        self.state.set("stop_all",False)
        self.assertFalse(self.observe()["ready"])
        self.assertIn("was stopped",self.observe()["blockers"][0])



if __name__ == "__main__":
    unittest.main()
