"""Actual SQLite and CPU recipe dispatch; model/corpus/backend eligibility mocked.

These fixtures never tokenize real data, import the recovered GPU runtime,
compute model arithmetic, or execute evaluation/training. The existing Scheduler
runs a bounded synthetic converter process and the existing Cycle stores its plan.
"""
import copy
import json
from pathlib import Path
import sys
import time
import unittest
from unittest import mock

import alora_backend as backend
import alora_objective
from jobs import Scheduler
from state import Fault
import training_api
from training_conversion import TrainingConversion
import test_training_admission as fixtures
from test_task_schedules import SimulatedCrash


class ConversionTests(unittest.TestCase):
    for name in ("setUp","create","start","complete","valid_strategy","_prepared",
                 "_import_request","_pin_import","patch","document","selected_setup",
                 "fixture","factory","register","post","observe"):
        locals()[name] = getattr(fixtures.AdmissionTests,name)
    del name

    def conversion_fixture(self, *, delay=0, prepare=True, evaluation=None, automatic=False):
        # Metadata-only fixture admission promises the production contract;
        # real process effects below always use the actual pinned Scheduler.
        self.scheduler.supports_pinned_recipe_inputs = True
        self.scheduler.supports_template_recipe_resolver = True
        self.seed = "9"*64
        self.fixture(change_setup=lambda value: value.update(
            backend_id=backend.BACKEND,starting_artifact={"kind":"checkpoint","sha256":self.seed}))
        if evaluation is not None:
            self.binding["evaluation"].update(evaluation)
        self.policy = {"id":"software-fixture-policy","authorization":{"path":"/fixture/policy","sha256":"7"*64}}
        self.workflow["limits"]["max_gpu_temperature_c"] = 68
        pilot = self.document(self.folder/"pilot.json", {"fixture": "no real authorization"})
        self.base_spec = {"schema":backend.DEPLOYMENT,"id":self.workflow["id"],
            "model":"target","device":"cpu","limits":self.workflow["limits"],
            "pilot":pilot,
            "dataset":{"manifest":self.workflow["dataset_manifest"],"vocab_size":248320,"max_tokens":512},
            "recovered_backend":{"checkpoint":{"sha256":self.seed},"corpus_policy":self.policy},
            "profile_record_sha256":"8"*64}
        self.base_pin = self.document(self.folder/"template-deployment.json",self.base_spec)
        self.workflow["inputs"].append(self.base_pin)
        self.workflow["arguments"] = ["--spec",self.base_pin["path"],"--spec-sha256",self.base_pin["sha256"]]
        self.register()
        self.specs = {self.base_pin["path"]:self.base_spec}
        def verify(path,sha,**_):
            backend.pin({"path":str(path),"sha256":sha})
            return self.specs[str(path)]
        self.patch(mock.patch.object(backend,"verify_deployment",side_effect=verify))
        self.patch(mock.patch.object(alora_objective,"prepare_converter",side_effect=self.fake_prepare))
        self.delay = delay
        self.exit_code = 0
        self.selection = {"workflow_id":self.workflow["id"],"workflow_sha256":self.workflow_sha}
        body = {**self.selection,"evaluation":self.binding["evaluation"]}
        if automatic:
            body["automatic_conversion"] = True
        code,response = self.api.handle("POST",["training","conversion-templates","register"],body,
                                        idempotency_key="template-register")
        self.assertEqual(code,201,response)
        self.post("start",self.selection,key="start-conversion")
        if prepare:
            self.advance()
            self.assertEqual(self.api.conversion._record(self.objective_id)["state"],"awaiting-registration")

    def fake_prepare(self,request_pin,root):
        """A fixture output producer, not ALORA conversion or qualification."""
        request = backend.document(backend.pin(request_pin))
        root = Path(root)
        root.mkdir()
        output = root/"result/bundle"
        output.mkdir(parents=True)
        imported = {**self.imported,"objective_record_sha256":request["objective"]["sha256"],
                    "vocab_size":248320,"max_tokens":512,"corpus_policy":self.policy}
        receipt = self.document(output/"import-receipt.json",imported)
        proof = self.document(output/"profile-transfer.json",{
            "kind":"transferred","target_manifest_sha256":self.workflow["dataset_manifest"]["sha256"],
            "target_profile_sha256":"8"*64,"fresh_activation_observations":False})
        binding = {**self.binding,"backend_id":backend.BACKEND,"import_receipt":receipt,
            "starting_artifact":{"kind":"checkpoint","sha256":self.seed},
            "objective_record_sha256":request["objective"]["sha256"],
            "deployment":str(output/"deployment.json"),
            "profile_provenance":{"kind":"transferred","receipt":proof}}
        binding_pin = self.document(output/"train-binding.json",binding)
        spec = {**self.base_spec,"id":request["id"],"recovered_backend":{
            **self.base_spec["recovered_backend"],"template_deployment":request["template"],
            "objective_binding":binding_pin,"derivation_request":request_pin}}
        deployment = self.document(output/"deployment.json",spec)
        self.specs[deployment["path"]] = spec
        workflow = {**copy.deepcopy(self.workflow),"id":request["id"],
            "arguments":["--spec",deployment["path"],"--spec-sha256",deployment["sha256"]],
            "inputs":[binding_pin,receipt,proof,deployment,binding["evaluation"]["gate_executable"]]}
        workflow_pin = self.document(output/"workflow.json",workflow)
        result = {"schema":backend.DEPLOYMENT,"objective_id":self.objective_id,
                  "deployment":deployment,"workflow":workflow_pin,"gpu_qualified":False}
        source = "#!"+sys.executable+"\nfrom pathlib import Path\nimport time\n"
        source += "time.sleep("+repr(self.delay)+")\n"
        if self.exit_code:
            source += "raise SystemExit("+str(self.exit_code)+")\n"
        else:
            source += "Path("+repr(str(output/"import.json"))+").write_text("+repr(json.dumps(result))+")\n"
            source += "print('software conversion fixture completed')\n"
        executable = self.document(root/"convert",source.encode(),executable=True)
        command = {"schema":"dulche-alora-conversion-command-v1","executable":executable,
                   "arguments":[],"cwd":str(root),"request":request_pin,"inputs":[request_pin]}
        self.document(root/"command.json",command)
        return command

    def advance(self):
        with self.api._locked():
            return self.api.conversion.advance(self.objective_id)

    def register_recipe(self):
        registration = self.api.conversion._record(self.objective_id)["registration"]
        path = Path(self.state.directory)/"approved-recipes.json"
        path.write_text(json.dumps({registration["name"]:registration["recipe"]}))
        path.chmod(0o600)
        return path

    def real_scheduler(self):
        engine = mock.Mock()
        engine.inference_management = None
        engine.generate.side_effect = AssertionError("CPU conversion must not generate model tokens")
        scheduler = Scheduler(self.state,engine,lambda *a,**k:None,lambda _:1)
        self.addCleanup(scheduler.shutdown)
        self.scheduler = scheduler
        self.api = training_api.TrainingApi(self.state,scheduler=scheduler,cycle_factory=self.factory)
        return engine

    def wait_run(self):
        end = time.monotonic()+5
        while time.monotonic()<end:
            record = self.api.conversion._record(self.objective_id)
            if record and record.get("run"):
                with self.state.lock:
                    status = self.state.status(record["run"],full=True)
                    if status["state"] not in ("queued","running") and record["run"] not in self.scheduler.active:
                        return status
            time.sleep(0.02)
        self.fail("CPU conversion fixture did not settle")

    def test_registered_conversion_preserves_declared_cpu_evaluator_mode(self):
        fields = {"gate_resource_mode":"exclusive-cpu-v1","gate_timeout_seconds":600,"heldout_pending":True}
        self.conversion_fixture(evaluation=fields)
        stored = self.api.conversion._template(self.selection)
        for key,value in fields.items():
            self.assertEqual(stored["definition"]["evaluation"][key],value)
        self.register_recipe()
        self.real_scheduler()
        self.advance()
        self.wait_run()
        self.advance()
        self.api.admission._advance_one()
        intent = self.api.admission._stored(self.objective_id)
        self.assertEqual(intent["state"],"cycle-started")
        doc = self.factory(intent["cycle_id"])
        plan = json.loads(doc.file.read_text())["plan"]
        for key,value in fields.items():
            self.assertEqual(plan[key],value)


    def test_registered_conversion_binds_explicit_local_mentor_continuation_policy(self):
        from training_mentor_review import DEFAULT_POLICY
        fields = {"gate_resource_mode": "exclusive-cpu-v1", "gate_timeout_seconds": 600,
                  "heldout_pending": True, "mentor_review": dict(DEFAULT_POLICY)}
        self.conversion_fixture(evaluation=fields)
        self.register_recipe()
        self.real_scheduler()
        self.advance()
        self.wait_run()
        self.advance()
        self.api.admission._advance_one()
        intent = self.api.admission._stored(self.objective_id)
        self.assertEqual("cycle-started", intent["state"])
        plan = json.loads(self.factory(intent["cycle_id"]).file.read_text())["plan"]
        self.assertEqual(fields["mentor_review"], plan["mentor_review"])
        definition = self.api.conversion._template(self.selection)["definition"]
        self.assertEqual(fields["mentor_review"], definition["evaluation"]["mentor_review"])

    def test_template_registration_preserves_exact_recipe_gate(self):
        self.conversion_fixture()
        before = self.scheduler.calls
        self.advance()
        record = self.api.conversion._record(self.objective_id)
        self.assertEqual(record["state"],"blocked")
        self.assertIn("registered",record["blockers"][0])
        self.assertEqual(self.scheduler.calls,before)
        self.assertFalse((Path(self.state.directory)/"approved-recipes.json").exists())
        view = self.api.conversion.observe(self.objective_id)
        self.assertTrue(view["mentor_admission_required"])
        self.assertFalse(view["training_started"])

    def test_scheduler_without_pinned_execution_cannot_admit_conversion(self):
        self.conversion_fixture()
        self.register_recipe()
        self.scheduler.supports_pinned_recipe_inputs = False
        before = self.scheduler.calls
        self.advance()
        record = self.api.conversion._record(self.objective_id)
        self.assertEqual(record["state"],"blocked")
        self.assertIn("sealed execution",record["blockers"][0])
        self.assertEqual(self.scheduler.calls,before)
        self.assertIsNone(record.get("run"))

    def test_registered_recipe_drift_is_refused_before_enqueue(self):
        self.conversion_fixture()
        path = self.register_recipe()
        recipes = json.loads(path.read_text())
        next(iter(recipes.values()))["argv"] = ["/usr/bin/true"]
        path.write_text(json.dumps(recipes))
        before = self.scheduler.calls
        self.advance()
        self.assertEqual(self.scheduler.calls,before)
        self.assertIn("exact executable identity",self.api.conversion._record(self.objective_id)["blockers"][0])

    def test_source_drift_cannot_reach_the_approved_recipe(self):
        self.conversion_fixture()
        self.register_recipe()
        record = self.api.conversion._record(self.objective_id)
        executable = Path(record["registration"]["recipe"]["argv"][0])
        executable.write_text("#!/bin/sh\nexit 0\n")
        before = self.scheduler.calls
        self.advance()
        self.assertEqual(self.scheduler.calls,before)
        self.assertIn("Pinned input",self.api.conversion._record(self.objective_id)["blockers"][0])

    def test_lost_enqueue_ack_is_linked_by_exact_key_after_api_restart(self):
        self.conversion_fixture()
        self.register_recipe()
        self.scheduler.crash = "after"
        before = self.scheduler.calls
        with self.assertRaises(SimulatedCrash):
            self.advance()
        recovered = training_api.TrainingApi(self.state,scheduler=self.scheduler,cycle_factory=self.factory)
        self.api = recovered
        self.advance()
        record = recovered.conversion._record(self.objective_id)
        self.assertEqual(record["state"],"queued")
        self.assertEqual(self.scheduler.calls,before+1)
        self.assertEqual(self.state.status(record["run"])["state"],"queued")

    def test_interruption_before_enqueue_resumes_one_durable_request(self):
        self.conversion_fixture()
        self.register_recipe()
        self.scheduler.crash = "before"
        with self.assertRaises(SimulatedCrash):
            self.advance()
        self.api = training_api.TrainingApi(self.state,scheduler=self.scheduler,cycle_factory=self.factory)
        self.advance()
        record = self.api.conversion._record(self.objective_id)
        with self.state.lock:
            count = self.state.db.execute("SELECT count(*) FROM runs WHERE key=?",
                    (self.api.conversion._key(record),)).fetchone()[0]
        self.assertEqual(count,1)

    def test_cpu_completion_registers_derived_workflow_and_continues_start_without_ui(self):
        self.conversion_fixture()
        self.register_recipe()
        engine = self.real_scheduler()
        self.advance()
        status = self.wait_run()
        self.assertEqual(status["state"],"completed")
        self.advance()
        record = self.api.conversion._record(self.objective_id)
        self.assertEqual(record["state"],"registered",record)
        saved = self.api.admission._stored(self.objective_id)
        self.assertEqual(saved["template_selection"],self.selection)
        self.assertEqual(saved["selection"],record["derived_selection"])
        view = self.api.admission.observe(self.objective_id,**{
            "wid":self.selection["workflow_id"],"expected":self.selection["workflow_sha256"]})
        self.assertTrue(view["ready"],view["blockers"])
        self.api.admission._advance_one()
        self.assertEqual(self.api.admission._stored(self.objective_id)["state"],"cycle-started")
        engine.generate.assert_not_called()

    def test_completed_process_without_result_marker_is_blocked_not_registered(self):
        self.conversion_fixture()
        self.register_recipe()
        self.real_scheduler()
        self.advance()
        self.wait_run()
        record = self.api.conversion._record(self.objective_id)
        command = backend.document(backend.pin(record["command"]))
        (Path(command["cwd"])/"result/bundle/import.json").unlink()
        self.advance()
        current = self.api.conversion._record(self.objective_id)
        self.assertEqual(current["state"],"blocked")
        self.assertNotIn("derived_selection",current)
        self.assertEqual(self.api.admission._stored(self.objective_id)["selection"],self.selection)

    def test_changed_objective_bytes_cannot_register_a_converted_workflow(self):
        self.conversion_fixture()
        self.register_recipe()
        self.real_scheduler()
        self.advance()
        self.wait_run()
        record = self.prep._read(self.objective_id)
        record["objective"] += " changed"
        self.prep._save(record)
        self.advance()
        current = self.api.conversion._record(self.objective_id)
        self.assertEqual(current["state"],"blocked")
        self.assertIn("Objective changed",current["blockers"][0])

    def test_global_stop_generation_prevents_late_conversion(self):
        self.conversion_fixture()
        self.register_recipe()
        before = self.scheduler.calls
        self.state.set("stop_generation",self.state.get("stop_generation",0)+1)
        self.advance()
        record = self.api.conversion._record(self.objective_id)
        self.assertEqual(record["state"],"cancelled")
        self.assertEqual(self.scheduler.calls,before)

    def test_uncertain_old_process_is_not_replayed_or_reported_stopped(self):
        self.conversion_fixture()
        self.register_recipe()
        self.advance()
        record = self.api.conversion._record(self.objective_id)
        with self.state.transaction() as db:
            db.execute("UPDATE runs SET state='review',reason='recipe dispatched' WHERE id=?",(record["run"],))
        before = self.scheduler.calls
        self.advance()
        self.assertEqual(self.api.conversion._record(self.objective_id)["state"],"review")
        self.post("cancel",{},key="cancel-uncertain")
        current = self.api.conversion.observe(self.objective_id)
        self.assertEqual(current["state"],"cancelling")
        self.assertEqual(current["process_settlement"],"review-required")
        self.assertEqual(self.scheduler.calls,before)

    def test_lost_final_registration_ack_reconciles_same_derived_selection(self):
        self.conversion_fixture()
        self.register_recipe()
        self.real_scheduler()
        self.advance()
        self.wait_run()
        original = self.api.conversion._save
        failed = False
        def lose_final(record):
            nonlocal failed
            if record["state"] == "registered" and not failed:
                failed = True
                raise OSError("fixture lost final acknowledgement")
            original(record)
        with mock.patch.object(self.api.conversion,"_save",side_effect=lose_final):
            self.advance()
        self.assertEqual(self.api.conversion._record(self.objective_id)["state"],"blocked")
        linked = self.api.admission._stored(self.objective_id)["selection"]
        self.advance()
        self.assertEqual(self.api.conversion._record(self.objective_id)["state"],"registered")
        self.assertEqual(self.api.admission._stored(self.objective_id)["selection"],linked)

    def test_live_cpu_worker_cancellation_waits_for_captured_settlement(self):
        self.conversion_fixture(delay=2)
        self.register_recipe()
        self.real_scheduler()
        self.advance()
        record = self.api.conversion._record(self.objective_id)
        end = time.monotonic()+3
        while time.monotonic()<end:
            with self.state.lock:
                control = self.scheduler.active.get(record["run"])
                if control and control.get("process") is not None:
                    break
            time.sleep(0.02)
        else:
            self.fail("Synthetic converter did not become a live CPU process")
        self.post("cancel",{},key="cancel-live-conversion")
        while time.monotonic()<end:
            self.advance()
            current = self.api.conversion._record(self.objective_id)
            if current["state"] == "cancelled":
                break
            time.sleep(0.02)
        else:
            self.fail("Captured CPU converter did not acknowledge cancellation")
        self.assertEqual(current["stop_evidence"],"captured scheduler execution acknowledged settlement")
        self.assertNotIn(record["run"],self.scheduler.active)

    def test_partial_preparation_is_retained_and_new_generation_resumes(self):
        self.conversion_fixture(prepare=False)
        def interrupted(request,root):
            Path(root).mkdir()
            (Path(root)/"partial-source").write_text("retained fixture")
            raise SimulatedCrash()
        with mock.patch.object(alora_objective,"prepare_converter",side_effect=interrupted):
            with self.assertRaises(SimulatedCrash):
                self.advance()
        self.api = training_api.TrainingApi(self.state,scheduler=self.scheduler,cycle_factory=self.factory)
        self.advance()
        self.assertEqual(self.api.conversion._record(self.objective_id)["generation"],1)
        self.advance()
        current = self.api.conversion._record(self.objective_id)
        self.assertEqual(current["state"],"awaiting-registration")
        self.assertEqual((Path(current["root"])/"command-0/partial-source").read_text(),"retained fixture")
        self.assertTrue(Path(current["command"]["path"]).is_file())

    def test_persisted_intent_cannot_select_another_approved_action(self):
        self.conversion_fixture()
        self.register_recipe()
        self.scheduler.crash = "before"
        with self.assertRaises(SimulatedCrash):
            self.advance()
        record = self.api.conversion._record(self.objective_id)
        record["intent"]["steps"][0]["name"] = "another-action"
        self.api.conversion._save(record)
        before = self.scheduler.calls
        with self.assertRaisesRegex(Fault,"fixed admitted recipe"):
            self.advance()
        self.assertEqual(self.scheduler.calls,before)

    def test_conversion_template_cannot_be_silently_replaced(self):
        self.conversion_fixture()
        old = self.api.conversion._template(self.selection)
        body = {**self.selection,"evaluation":copy.deepcopy(self.binding["evaluation"])}
        body["evaluation"]["required_checks"].append("new-contract")
        with self.api._locked(), self.assertRaisesRegex(Fault,"new workflow ID"):
            self.api.conversion.register_template(body)
        self.assertEqual(self.api.conversion._template(self.selection),old)

    def test_registered_conversion_cannot_start_a_cycle_after_global_stop(self):
        self.conversion_fixture()
        self.register_recipe()
        self.real_scheduler()
        self.advance()
        self.wait_run()
        self.advance()
        self.assertEqual(self.api.conversion._record(self.objective_id)["state"],"registered")
        self.state.set("stop_all",True)
        self.state.set("stop_generation",self.state.get("stop_generation",0)+1)
        self.api.admission._advance_one()
        prior = self.api.admission._stored(self.objective_id)
        self.assertEqual(prior["state"],"blocked")
        self.assertIsNone(prior["cycle_id"])
        self.commands.assert_not_called()
        self.state.set("stop_all",False)
        view = self.api.admission.observe(self.objective_id)
        self.assertFalse(view["ready"])
        self.assertIn("was stopped",view["blockers"][0])

    def test_executable_drift_after_enqueue_is_refused_on_scheduler_restart(self):
        self.conversion_fixture()
        self.register_recipe()
        self.advance()
        record = self.api.conversion._record(self.objective_id)
        marker = Path(record["root"])/"replacement-ran"
        executable = Path(record["registration"]["recipe"]["argv"][0])
        executable.write_text("#!"+sys.executable+"\nfrom pathlib import Path\nPath("+
                              repr(str(marker))+").touch()\n")
        self.real_scheduler()
        status = self.wait_run()
        self.assertNotEqual(status["state"],"completed")
        self.assertFalse(marker.exists())

    def test_input_drift_after_enqueue_is_refused_before_cpu_worker_effect(self):
        self.conversion_fixture()
        self.register_recipe()
        self.advance()
        record = self.api.conversion._record(self.objective_id)
        command = backend.document(backend.pin(record["command"]))
        # Change a declared non-executable input after admission. Preserve the
        # conversion request itself so durable owner lookup can still recover.
        Path(record["command"]["path"]).write_text("{}")
        self.real_scheduler()
        status = self.wait_run()
        self.assertNotEqual(status["state"],"completed")
        self.assertFalse((Path(command["cwd"])/"result/bundle/import.json").exists())


if __name__ == "__main__":
    unittest.main()
