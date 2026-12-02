"""Actual SQLite ownership and sealed fixture converter; synthetic model outputs.

No real corpus tokenization, model arithmetic, GPU, source licence or unseen
held-out provenance is qualified by these software fixtures.
"""
import copy
import json
from pathlib import Path
import unittest
from unittest import mock

import alora_backend as backend
import alora_objective
from jobs import Scheduler
from state import Fault
import training_api
from training_data_review import validate_policy
from test_task_schedules import SimulatedCrash
import test_training_conversion as fixtures


class DataReviewTests(unittest.TestCase):
    for name in ("setUp", "create", "start", "complete", "valid_strategy", "_prepared",
                 "_import_request", "_pin_import", "patch", "document", "selected_setup",
                 "fixture", "factory", "register", "post", "observe", "conversion_fixture",
                 "fake_prepare", "advance", "real_scheduler", "wait_run"):
        locals()[name] = getattr(fixtures.ConversionTests, name)
    del name

    def local_policy(self):
        sources = []
        for split in ("validation", "final_held_out"):
            pin = self.document(self.folder/(split+"-approved.json"), {
                "schema": "train-reviewed-text-v1", "split": split,
                "rows": [{"prompt": "Independent fixture "+split, "response": "Fixture answer"}]})
            sources.append({"family": split+"-family", "permission": "permitted", "temporary": False,
                "source": {"split": split, "document": pin, "author": "fixture-owner", "categories": ["coding"],
                    "lineage": [{"role": role, "origin": "user_provided", "producer": "fixture-owner",
                                 "evidence": "Explicit synthetic test input, no real provenance claim"}
                                for role in ("examples", "labels")]}})
        return {"schema": "train-local-data-policy-v1", "mentor": {"model_id": "mentor",
            "license_ref": "synthetic model fixture permission", "permission": "permitted"},
            "reviewer": {"model_id": "reviewer", "license_ref": "synthetic reviewer fixture permission",
                         "permission": "permitted"},
            "training_family": "local-objective-fixture", "tokenizer": self.document(self.folder/"tokenizer.json", {}),
            "tokenizers_version": "fixture", "render": {"before_user": "", "before_assistant": "Answer: ", "after_assistant": ""},
            "vocab_size": 248320, "max_tokens": 512, "categories": ["coding"], "evaluation_sources": sources}

    def flow(self):
        self.conversion_fixture(prepare=False, evaluation={"heldout_pending": True})
        # Replace only this temporary test template and its manually fabricated
        # handoff; registration below follows the actual policy validator.
        self.api.conversion._template_path(self.selection["workflow_id"]).unlink()
        record = self.prep._read(self.objective_id)
        record.pop("reviewed_import")
        self.prep._save(record)
        self.local = self.local_policy()
        body = {**self.selection, "evaluation": self.binding["evaluation"],
                "automatic_conversion": True, "local_data_policy": self.local}
        template = self.api.conversion.register_template(body)
        self.owner = self.api.data_review
        self.owner.ensure(self.objective_id, template)
        return template

    def owner_step(self):
        with self.api._locked():
            return self.api.data_review.advance(self.objective_id)

    def review(self, *, decision="accept", reason="Correct fixture behavior"):
        record = self.owner_step()
        if not record.get("run"):
            record = self.owner_step()
        request = self.state.status(record["run"], full=True)["request"]
        context = json.loads(request["steps"][0]["payload"]["messages"][1]["content"])
        self.assertNotIn("Independent fixture", json.dumps(context))
        self.complete(record["run"], {"rows": [{"index": row["index"], "decision": decision,
                       "category": "coding", "reason": reason} for row in context["rows"]]})
        return self.owner_step()

    def accepted(self):
        for _ in range(12):
            record = self.api.data_review._read(self.objective_id)
            if record["state"] == "accepted":
                return record
            if record["offset"] == self.prep._read(self.objective_id)["candidate"]["splits"]["train"]["rows"]:
                self.owner_step()
            else:
                self.review()
        self.fail(self.api.data_review.observe(self.objective_id))

    def repair(self, revision):
        self.prep.tick()
        record = self.prep._read(self.objective_id)
        run = record["run"]
        self.assertIn("quality-"+str(revision), self.state.db.execute("SELECT key FROM runs WHERE id=?", (run,)).fetchone()[0])
        self.complete(run, {"rows": [{"prompt": f"Repaired {revision} prompt {i}", "response": f"Answer {i}"} for i in range(12)]})
        self.prep.tick()
        self.owner_step()
        return run

    def restart(self):
        self.api = training_api.TrainingApi(self.state, scheduler=self.scheduler, cycle_factory=self.factory)
        self.prep, self.owner = self.api.preparation, self.api.data_review

    def test_actual_reviewer_receipts_make_import_without_claiming_unseen_provenance(self):
        template = self.flow()
        record = self.accepted()
        self.owner.verify_ready(self.objective_id, template)
        request = backend.document(backend.pin(record["import_request"]))
        self.assertEqual("reviewer", request["reviewer"])
        self.assertEqual(record["categories"], request["sources"][0]["categories"])
        self.assertEqual("local_model", request["sources"][0]["lineage"][0]["origin"])
        self.assertEqual("reviewer", next(v["model_id"] for v in request["sources"][0]["lineage"]
                                          if v["role"] == "filtering_signals"))
        self.assertFalse(record["heldout_previously_unseen"])
        self.assertFalse(record["eligibility_verified"])
        self.assertTrue(backend.document(backend.pin(record["receipt"]))["quality_review_performed"])
        code, response = self.api.handle("GET", ["training", "objectives", self.objective_id, "data-review"])
        self.assertEqual(200, code)
        self.assertNotIn("intent", response["data_review"])
        self.assertNotIn("Independent fixture", json.dumps(response))

    def test_permissions_family_and_temporary_material_are_not_inferred(self):
        self.flow()
        for change in (
            lambda v: v["mentor"].update(permission="revoked"),
            lambda v: v["evaluation_sources"][0].update(temporary=True),
            lambda v: v["evaluation_sources"][0].update(family=v["training_family"]),
            lambda v: v["evaluation_sources"][1].update(family=v["evaluation_sources"][0]["family"]),
            lambda v: v["reviewer"].update(model_id="chatgpt"),
        ):
            candidate = copy.deepcopy(self.local)
            change(candidate)
            with self.assertRaises((Fault, ValueError)):
                validate_policy(candidate, self.base_spec)

    def test_existing_admission_view_reports_real_quality_progress_without_false_block(self):
        self.flow()
        before = self.scheduler.calls
        self.api.admission._advance_one()
        result = self.api.admission.observe(self.objective_id)
        self.assertFalse(result["ready"])
        self.assertEqual("queued", result["data_review"]["state"])
        self.assertEqual("waiting-for-preparation", result["automatic_intent"]["state"])
        self.assertIn("quality review is queued", result["blockers"][0])
        self.assertNotIn("Independent fixture", json.dumps(result))
        self.api.admission.observe(self.objective_id)
        self.assertEqual(before+1, self.scheduler.calls)

    def test_seed_and_wrong_generation_key_cannot_gain_local_source_authority(self):
        template = self.flow()
        objective = self.prep._read(self.objective_id)
        objective["seed_selected"] = True
        self.prep._save(objective)
        with self.assertRaisesRegex(Fault, "generated-only"):
            self.owner._context(self.objective_id, template)
        objective["seed_selected"] = False
        self.prep._save(objective)
        source = objective["history"][-1]["run"]
        with self.state.transaction() as db:
            db.execute("UPDATE runs SET key=key||':foreign' WHERE id=?", (source,))
        with self.assertRaisesRegex(Fault, "objective or revision"):
            self.owner._context(self.objective_id, template)

    def test_retained_owner_cannot_substitute_model_checkpoint_deadline_or_stop(self):
        self.flow()
        original = self.owner._read(self.objective_id)
        before = self.scheduler.calls
        changes = {"reviewer": "mentor", "source_run": "f"*32, "train": {"path": "/foreign", "sha256": "f"*64},
                   "revision": 1, "cutoff": original["cutoff"]+60, "source_sha256": "f"*64}
        for key, value in changes.items():
            record = copy.deepcopy(original)
            record[key] = value
            self.owner._save(record)
            with self.subTest(field=key):
                self.assertEqual("blocked", self.owner_step()["state"])
                self.assertEqual(before, self.scheduler.calls)
        self.state.set("stop_generation", 1)
        record = copy.deepcopy(original)
        record["stop_generation"] = 1
        self.owner._save(record)
        self.assertEqual("blocked", self.owner_step()["state"])
        self.assertEqual(before, self.scheduler.calls)

    def test_saved_intent_is_reconstructed_before_create_or_lost_ack_link(self):
        self.flow()
        self.scheduler.crash = "before"
        with self.assertRaises(SimulatedCrash):
            self.owner_step()
        original = self.owner._read(self.objective_id)
        before = self.scheduler.calls
        for change in (
            lambda req: req.update(model="mentor"),
            lambda req: req.update(recovery={"resume_on_restart": True, "max_retries": 8, "backoff_seconds": 2}),
            lambda req: req["steps"][0]["payload"].update(max_tokens=32000),
            lambda req: req["steps"][0]["payload"]["messages"][0].update(content="Foreign instructions"),
            lambda req: req["steps"].append(copy.deepcopy(req["steps"][0])),
        ):
            record = copy.deepcopy(original)
            change(record["intent"])
            self.owner._save(record)
            self.restart()
            self.assertEqual("blocked", self.owner_step()["state"])
            self.assertEqual(before, self.scheduler.calls)
        # A matching SQLite row for a substituted intent is still not authority.
        record = copy.deepcopy(original)
        record["intent"]["model"] = "mentor"
        run = Scheduler.create(self.scheduler, record["intent"], self.owner._key(record))
        record["run"] = run
        self.owner._save(record)
        self.assertEqual("blocked", self.owner_step()["state"])
        self.assertEqual(before, self.scheduler.calls)

    def test_captured_adapter_snapshot_survives_link_and_future_selection_change(self):
        from test_task_schedules import Bindings
        template = self.flow()
        binding = Bindings()
        self.scheduler.engines.inference_management = binding
        self.scheduler.crash = "after"
        with self.assertRaises(SimulatedCrash):
            self.owner_step()
        self.restart()
        record = self.owner_step()
        request = self.state.status(record["run"], full=True)["request"]
        self.assertEqual("adapter-revision-one", request["steps"][0]["payload"]["adapter_binding_id"])
        self.accepted()
        binding.value = "later-adapter-revision"
        self.owner.verify_ready(self.objective_id, template)

    def test_lost_enqueue_ack_restart_reuses_one_exact_reviewer(self):
        self.flow()
        self.scheduler.crash = "after"
        with self.assertRaises(SimulatedCrash):
            self.owner_step()
        calls = self.scheduler.calls
        self.restart()
        record = self.owner_step()
        self.assertEqual(calls, self.scheduler.calls)
        self.assertEqual(1, self.state.db.execute("SELECT count(*) FROM runs WHERE key=?", (self.owner._key(record),)).fetchone()[0])

    def test_cleared_stop_during_preflight_does_not_create_reviewer(self):
        self.flow()
        original = self.owner._context
        def interrupted(*args):
            result = original(*args)
            Scheduler.stop(self.scheduler)
            self.state.set("stop_all", False)
            return result
        before = self.scheduler.calls
        with mock.patch.object(self.owner, "_context", side_effect=interrupted):
            record = self.owner_step()
        self.assertEqual(before, self.scheduler.calls)
        self.assertNotIn("run", record)

    def test_transient_admission_backoff_survives_restart_and_creates_once(self):
        self.flow()
        before = self.scheduler.calls
        self.scheduler.failure = Fault(503, "Reviewer is temporarily busy")
        record = self.owner_step()
        self.assertEqual("queued", record["state"])
        self.assertEqual(1, record["admission_failures"])
        self.restart()
        self.owner_step()
        self.assertEqual(before+1, self.scheduler.calls)
        self.api.clock = lambda: record["retry_at"]+0.1
        result = self.owner_step()
        self.assertEqual("queued", result["state"])
        self.assertNotIn("reason", result)
        self.owner_step()
        self.assertEqual(before+2, self.scheduler.calls)

    def test_malformed_reviewer_output_retries_are_bounded(self):
        self.flow()
        for attempt in range(3):
            record = self.owner_step()
            if attempt:
                request = self.state.status(record["run"], full=True)["request"]
                context = json.loads(request["steps"][0]["payload"]["messages"][1]["content"])
                self.assertTrue(context["previous_validation_error"])
            self.complete(record["run"], {"wrong": attempt})
            record = self.owner_step()
        self.assertEqual("blocked", record["state"])
        self.assertEqual(2, record["attempt"])

    def test_unicode_rejection_preserves_bytes_and_starts_new_mentor_generation(self):
        self.flow()
        original = self.prep._read(self.objective_id)["candidate"]["splits"]
        record = self.review(decision="reject", reason="修正"*80)
        self.assertEqual("awaiting-repair", record["state"])
        self.assertLessEqual(len(record["repair_feedback"].encode()), 2048)
        changed = self.prep._read(self.objective_id)
        self.assertEqual(1, changed["review_revision"])
        for split, ref in changed["quality_rejections"][0]["splits"].items():
            self.assertEqual(original[split]["sha256"], ref["sha256"])
            backend.pin({k: ref[k] for k in ("path", "sha256")})
        self.repair(1)
        accepted = self.accepted()
        self.assertEqual(1, accepted["revision"])
        self.assertEqual(1, len(accepted["prior_reviews"]))

    def test_two_repairs_are_a_hard_bound_and_rejected_generations_remain(self):
        self.flow()
        for revision in range(3):
            record = self.review(decision="reject")
            if revision < 2:
                self.assertEqual("awaiting-repair", record["state"])
                self.repair(revision+1)
        self.assertEqual("blocked", record["state"])
        self.assertIn("repair bound", record["reason"])
        for revision in range(3):
            self.assertTrue((self.owner.root/self.objective_id/("rejected-"+str(revision)+".json")).exists())

    def test_refusal_and_cancelled_start_do_not_authorize_an_import(self):
        self.flow()
        record = self.owner_step()
        self.complete(record["run"], {}, refusal=True)
        self.assertEqual("blocked", self.owner_step()["state"])
        self.api.admission.cancel_intent(self.objective_id)
        self.assertEqual("cancelled", self.owner._read(self.objective_id)["state"])
        self.assertNotIn("reviewed_import", self.prep._read(self.objective_id))

    def test_queued_cancellation_settles_only_the_exact_model_owner(self):
        self.flow()
        record = self.owner_step()
        self.api.admission.cancel_intent(self.objective_id)
        self.assertEqual("stopped", self.state.status(record["run"])["state"])
        self.assertEqual("cancelled", self.owner._read(self.objective_id)["state"])
        self.assertFalse((self.owner.root/self.objective_id/"accepted-0.json").exists())

    def test_repair_keeps_original_resource_deadline_and_stop_generation(self):
        self.flow()
        review = self.review(decision="reject")
        objective = self.prep._read(self.objective_id)
        self.assertEqual(review["cutoff"], objective["cutoff"])
        self.assertEqual(review["stop_generation"], objective["stop_generation"])
        before = self.scheduler.calls
        self.prep.clock = self.api.clock = lambda: objective["cutoff"]+1
        self.prep.tick()
        self.assertEqual("cancelled", self.prep._read(self.objective_id)["state"])
        self.assertEqual("cancelled", self.owner_step()["state"])
        self.assertEqual(before, self.scheduler.calls)

    def test_unknown_old_reviewer_does_not_prevent_current_mentor_repair_stop(self):
        self.flow()
        review = self.review(decision="reject")
        self.prep.tick()
        mentor = self.prep._read(self.objective_id)["run"]
        with self.state.transaction() as db:
            db.execute("DELETE FROM steps WHERE run=?", (review["run"],))
            db.execute("DELETE FROM events WHERE run=?", (review["run"],))
            db.execute("DELETE FROM runs WHERE id=?", (review["run"],))
        with self.assertRaisesRegex(Fault, "settlement unknown"):
            self.api.admission.cancel_intent(self.objective_id)
        self.assertEqual("stopped", self.state.status(mentor)["state"])
        self.assertEqual("cancelling", self.owner._read(self.objective_id)["state"])

    def test_reviewer_uncertainty_does_not_skip_conversion_or_cycle_cancellation(self):
        self.flow()
        prior = self.api.admission._stored(self.objective_id)
        cid = "train-"+self.objective_id+"-"+self.selection["workflow_sha256"][:12]
        prior.update(state="cycle-started", cycle_id=cid, plan_sha256="a"*64)
        self.api._save(self.api.admission._path(self.objective_id), prior)
        cycle = mock.Mock()
        with mock.patch.object(self.owner, "cancel", side_effect=Fault(409, "reviewer settlement unknown")), \
             mock.patch.object(self.api.conversion, "cancel", side_effect=Fault(409, "converter settlement unknown")) as converter, \
             mock.patch.object(self.prep, "cancel", wraps=self.prep.cancel) as preparation, \
             mock.patch.object(self.api, "_cycle", return_value=(cycle, {})), \
             mock.patch.object(self.api, "_set_cancel") as fence:
            with self.assertRaisesRegex(Fault, "reviewer settlement unknown.*converter settlement unknown"):
                self.api.admission.cancel_intent(self.objective_id)
        preparation.assert_called_once_with(self.objective_id)
        converter.assert_called_once_with(self.objective_id)
        fence.assert_called_once_with("cycles", cid)
        cycle.control.assert_called_once_with("pause")
        saved = self.api.admission._stored(self.objective_id)
        self.assertEqual("cancelled", saved["state"])
        self.assertEqual(["data-review", "conversion"], [row["owner"] for row in saved["cancellation_errors"]])

    def test_missing_recorded_sqlite_row_stays_unknown_without_second_admission(self):
        self.flow()
        record = self.owner_step()
        with self.state.transaction() as db:
            db.execute("DELETE FROM events WHERE run=?", (record["run"],))
            db.execute("DELETE FROM runs WHERE id=?", (record["run"],))
        before = self.scheduler.calls
        with self.assertRaisesRegex(Fault, "settlement unknown"):
            self.api.admission.cancel_intent(self.objective_id)
        self.restart()
        self.assertEqual("cancelling", self.owner_step()["state"])
        self.assertEqual(before, self.scheduler.calls)

    def test_completed_reviewer_receipt_tamper_invalidates_import_readiness(self):
        template = self.flow()
        record = self.accepted()
        run = next(v["run"] for v in record["history"] if v["result"] == "accepted")
        with self.state.transaction() as db:
            db.execute("UPDATE steps SET result=? WHERE run=?", (json.dumps({"choices": []}), run))
        with self.assertRaises(Fault):
            self.owner.verify_ready(self.objective_id, template)

    def test_permission_asset_revocation_prevents_ready_import_revalidation(self):
        template = self.flow()
        self.accepted()
        path = Path(self.local["evaluation_sources"][0]["source"]["document"]["path"])
        path.write_bytes(path.read_bytes()+b" ")
        with self.assertRaises(ValueError):
            self.owner.verify_ready(self.objective_id, template)

    def test_publication_crash_after_handoff_recovers_without_new_review(self):
        self.flow()
        self.review()
        self.review()
        before = self.scheduler.calls
        original = self.owner._save
        def crash(record):
            if record["state"] == "accepted":
                raise SimulatedCrash()
            return original(record)
        with mock.patch.object(self.owner, "_save", side_effect=crash), self.assertRaises(SimulatedCrash):
            self.owner_step()
        self.restart()
        self.assertEqual("accepted", self.owner_step()["state"])
        self.assertEqual(before, self.scheduler.calls)

    def test_quality_to_sealed_fixture_converter_and_cycle_without_registry_mutation(self):
        self.flow()
        accepted = self.accepted()
        self.imported.update(request_sha256=accepted["handoff"]["request_sha256"],
                             candidate_train_sha256=accepted["train"]["sha256"])
        frozen = {}
        original = self.fake_prepare
        def prepare(request, root):
            result = original(request, root)
            frozen[str(root)] = copy.deepcopy(result)
            return result
        def verify(request, root, sources):
            expected = frozen[str(root)]
            actual = backend.document(backend.read_regular(Path(root)/"command.json"))
            self.assertEqual(expected, actual)
            for pin in (expected["executable"], *expected["inputs"]):
                backend.pin(pin)
            return actual
        self.patch(mock.patch.object(alora_objective, "prepare_converter", side_effect=prepare))
        self.patch(mock.patch.object(alora_objective, "verify_converter", side_effect=verify))
        self.advance()
        self.assertEqual("ready", self.api.conversion._record(self.objective_id)["state"])
        engine = self.real_scheduler()
        self.advance()
        status = self.wait_run()
        self.assertEqual("completed", status["state"], status)
        self.assertEqual("sealed-memfd-script-v1", status["completed_steps"][0]["execution"])
        self.advance()
        self.api.admission._advance_one()
        intent = self.api.admission._stored(self.objective_id)
        self.assertEqual("cycle-started", intent["state"], intent)
        plan = json.loads(self.factory(intent["cycle_id"]).file.read_text())["plan"]
        self.assertIs(plan["heldout_pending"], True)
        self.assertFalse((Path(self.state.directory)/"approved-recipes.json").exists())
        engine.generate.assert_not_called()


if __name__ == "__main__":
    unittest.main()
