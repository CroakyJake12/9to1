"""Actual SQLite, sealed CPU process and owner checks; synthetic converter only.

The fixed native bootstrap is verified separately in test_alora_objective. Here
only that expensive backend bridge is replaced by an exact frozen CPU fixture.
No real dataset, model, GPU, registration service or external process is used.
"""
import copy
import json
from pathlib import Path
import unittest
from unittest import mock

import alora_backend as backend
import alora_objective
from jobs import Scheduler, bound_recipe
from state import Fault
import training_api
from test_task_schedules import SimulatedCrash
import test_training_conversion as fixtures


class TemplateRecipeTests(unittest.TestCase):
    for name in ("setUp","create","start","complete","valid_strategy","_prepared",
                 "_import_request","_pin_import","patch","document","selected_setup",
                 "fixture","factory","register","post","observe","conversion_fixture",
                 "fake_prepare","advance","real_scheduler","wait_run"):
        locals()[name] = getattr(fixtures.ConversionTests,name)
    del name

    def automatic(self, *, delay=0):
        self.conversion_fixture(prepare=False, automatic=True, delay=delay)
        frozen = {}
        original = self.fake_prepare
        def prepare(request, root):
            result = original(request, root)
            frozen[str(root)] = copy.deepcopy(result)
            return result
        def verify(request, root, sources):
            expected = frozen[str(root)]
            actual = backend.document(backend.read_regular(Path(root)/"command.json"))
            if actual != expected:
                raise ValueError("Synthetic converter command changed")
            for pin in (expected["executable"],*expected["inputs"]):
                backend.pin(pin)
            return actual
        self.patch(mock.patch.object(alora_objective,"prepare_converter",side_effect=prepare))
        self.patch(mock.patch.object(alora_objective,"verify_converter",side_effect=verify))
        self.advance()
        record = self.api.conversion._record(self.objective_id)
        self.assertEqual(record["state"],"ready")
        self.assertIn(self.objective_id,record["registration"]["name"])
        return record

    def test_explicit_template_executes_fixed_recipe_without_global_registry_change(self):
        self.automatic()
        registry = Path(self.state.directory)/"approved-recipes.json"
        registry.write_text('{"preserved-operator-recipe":{"argv":["/usr/bin/true"],"cwd":"/tmp"}}')
        registry.chmod(0o600); before = registry.read_bytes()
        engine = self.real_scheduler()
        self.advance()
        status = self.wait_run()
        self.assertEqual(status["state"],"completed")
        self.assertEqual(status["completed_steps"][0]["execution"],"sealed-memfd-script-v1")
        self.assertEqual(before,registry.read_bytes())
        engine.generate.assert_not_called()
        self.advance()
        self.assertEqual(self.api.conversion._record(self.objective_id)["state"],"registered")
        self.api.admission._advance_one()
        self.assertEqual(self.api.admission._stored(self.objective_id)["state"],"cycle-started")

    def test_other_request_and_key_never_gain_the_template_grant(self):
        record = self.automatic()
        request = self.api.conversion._intent(record)
        altered = copy.deepcopy(request); altered["objective"] = "another command owner"
        with self.assertRaisesRegex(Fault,"another request"):
            self.scheduler.prepare(altered)
        with self.assertRaisesRegex(Fault,"key differs"):
            self.scheduler.create(request,"wrong-conversion-key")
        with self.assertRaisesRegex(Fault,"key differs"):
            Scheduler.create(self.scheduler,request,None)
        self.assertEqual(0,self.state.db.execute("SELECT count(*) FROM runs WHERE key=?",
                                               ("wrong-conversion-key",)).fetchone()[0])

    def test_lost_ack_relinks_exact_conversion_after_owner_restart(self):
        self.automatic()
        self.scheduler.crash = "after"
        with self.assertRaises(SimulatedCrash):
            self.advance()
        before = self.scheduler.calls
        self.api = training_api.TrainingApi(self.state,scheduler=self.scheduler,cycle_factory=self.factory)
        self.advance()
        self.assertEqual(before,self.scheduler.calls)
        record = self.api.conversion._record(self.objective_id)
        self.assertIsNotNone(record["run"])
        self.assertEqual(1,self.state.db.execute("SELECT count(*) FROM runs WHERE key=?",
                         (self.api.conversion._key(record),)).fetchone()[0])

    def test_queued_cancel_and_cleared_global_stop_refuse_dispatch(self):
        record = self.automatic()
        self.advance()
        request = self.api.conversion._intent(record)
        record = self.api.conversion._record(self.objective_id)
        with self.state.lock:
            self.state.set("stop_generation",self.state.get("stop_generation",0)+1)
            self.state.set("stop_all",False)
        with self.assertRaisesRegex(Fault,"stop"):
            bound_recipe(self.scheduler,record["registration"]["name"],request=request,run=record["run"])
        # Clearing the latch never grants an already captured objective a new generation.
        self.api.admission.cancel_intent(self.objective_id)
        with self.assertRaisesRegex(Fault,"parent|dispatchable"):
            bound_recipe(self.scheduler,record["registration"]["name"],request=request,run=record["run"])
        self.assertFalse((Path(record["root"])/"command-0/result/bundle/import.json").exists())

    def test_replaced_executable_is_rejected_even_under_unchanged_grant(self):
        record = self.automatic()
        executable = Path(record["registration"]["recipe"]["argv"][0])
        executable.write_text("#!/usr/bin/python3\nraise SystemExit(0)\n")
        self.advance()
        record = self.api.conversion._record(self.objective_id)
        self.assertEqual(record["state"],"blocked")
        self.assertIn("Pinned input",record["blockers"][0])
        self.assertIsNone(record["run"])

    def test_missing_recorded_admission_never_enqueues_a_second_owner(self):
        self.automatic()
        self.advance()
        record = self.api.conversion._record(self.objective_id)
        with self.state.transaction() as db:
            db.execute("DELETE FROM events WHERE run=?",(record["run"],))
            db.execute("DELETE FROM runs WHERE id=?",(record["run"],))
        before = self.scheduler.calls
        self.advance()
        self.assertEqual(before,self.scheduler.calls)
        current = self.api.conversion._record(self.objective_id)
        self.assertEqual(current["run"],record["run"])
        self.assertIn("settlement is unknown",current["blockers"][0])

    def test_startup_without_owner_is_transient_and_never_uses_global_namesake(self):
        record = self.automatic()
        name = record["registration"]["name"]
        registry = Path(self.state.directory)/"approved-recipes.json"
        registry.write_text(json.dumps({name:record["registration"]["recipe"]})); registry.chmod(0o600)
        del self.scheduler.training_recipe_resolver
        with self.assertRaises(Fault) as error:
            bound_recipe(self.scheduler,name,request=self.api.conversion._intent(record))
        self.assertEqual(error.exception.status,503)

    def test_old_scheduler_capability_refuses_automatic_mode(self):
        record = self.automatic()
        self.scheduler.supports_template_recipe_resolver = False
        self.advance()
        current = self.api.conversion._record(self.objective_id)
        self.assertEqual(current["state"],"blocked")
        self.assertIsNone(current["run"])


if __name__ == "__main__":
    unittest.main()
