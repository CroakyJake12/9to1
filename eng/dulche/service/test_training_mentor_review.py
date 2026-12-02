"""Real SQLite/Cycle/Scheduler admission; generation and evaluator processes are fixtures."""
import datetime as dt
import hashlib
import json
from pathlib import Path
import tempfile
import threading
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from state import State, Fault
from jobs import Scheduler
from engine_profiles import atomic_json
import training_cycle as cycles
import training_jobs as jobs
import training_mentor_review as review
from training_api import TrainingApi
from test_task_schedules import MockExecutor, SimulatedCrash, Bindings
from test_training_cycle import Trainer, Resources, artifact
from alora_evaluation import receipt, CHECKS


class MentorReviewTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.state = State(self.root)
        self.addCleanup(self.state.db.close)
        self.now = 100.0
        for target, value in (
                ("jobs.shutil.disk_usage", SimpleNamespace(free=100 * 2**30)),
                ("training_jobs.host_sample", {"available_disk_bytes": 100 * 2**30})):
            item = patch(target, return_value=value)
            item.start()
            self.addCleanup(item.stop)
        self.scheduler = MockExecutor(self.state)
        self.scheduler.stop = lambda **kw: Scheduler.stop(self.scheduler, **kw)
        self.scheduler.engines.status = lambda _: {"id": "mentor", "state": "loaded"}
        self.resources = Resources()
        dataset = artifact(self.root / "dataset-metadata.json", json.dumps({"files": [
            {"split": name, "sha256": str(n) * 64}
            for n, name in enumerate(("train", "validation", "final_held_out"), 1)]}).encode())
        self.trainer = Trainer(self.root, {"dataset_manifest": dataset,
                    "limits": {"checkpoint_grace_seconds": 8, "progress_timeout_seconds": 60}})
        self.trainer.advance_admissions = lambda: None
        self.owner = cycles.Cycle(self.root, "fixture", trainer=self.trainer,
                                 api=self.route, clock=lambda: self.now, unit=lambda _: "inactive")
        self.api = TrainingApi(self.state, trainer=self.trainer, scheduler=self.scheduler,
                               cycle_factory=lambda _: self.owner, clock=lambda: self.now)
        self.service = self.api.mentor_review
        executable = artifact(self.root / "evaluator", b"#!/bin/sh\nexit 0\n")
        Path(executable["path"]).chmod(0o700)
        plan = {"schema": cycles.SCHEMA, "id": "fixture", "objective": "Improve safe development",
                "mentor": "mentor", "workflow": "w", "models": ["mentor"],
                "required_checks": list(CHECKS), "validation_id": "dev", "heldout_id": "final",
                "target_cycles": 2, "max_cycles": 3,
                "deadline": dt.datetime.fromtimestamp(3700, dt.UTC).isoformat(),
                "gate_executable": executable, "gate_resource_mode": "exclusive-cpu-v1",
                "heldout_pending": True, "mentor_review": dict(review.DEFAULT_POLICY)}
        path = self.root / "plan.json"
        atomic_json(path, plan)
        with patch.object(cycles.time, "time", return_value=self.now):
            self.owner.create(path, jobs.digest(path))
        # Native execution/resource settlement are explicit test fixtures. The
        # actual Cycle receipt validation, publication and local queue are used.
        self.owner.receipt = lambda d, g: jobs.json_file(self.owner.stage_dir(d) / "receipt.json")
        self.build_gate("baseline", -2.0)

    def route(self, path, body=None):
        if path == "training/cycles/fixture/mentor-review":
            return self.api.handle("GET", ["training", "cycles", "fixture", "mentor-review"])[1]
        return self.resources(path, body)

    def read(self):
        return jobs.json_file(self.owner.file)

    def build_gate(self, phase, score, *, regresses=False):
        d = self.read()
        d["phase"] = phase
        if phase == "review":
            attempt = "b" * 32
            checkpoint = artifact(self.root / ("checkpoint-" + str(len(d["rounds"]))),
                                  ("new-weights-" + str(len(d["rounds"]))).encode())
            checkpoint.update(steps=len(d["rounds"]) + 1, attempt=attempt)
            d["active"] = {"attempt": attempt, "checkpoint": checkpoint,
                           "optimizer_updates": 1, "prior_steps": len(d["rounds"]),
                           "update_seconds": 1, "startup_seconds": 1}
        self.owner.save(d)
        gate = self.owner.request(d)
        evidence = artifact(self.root / ("evidence-" + gate["request_id"]),
                            b'{"private_example":"DO_NOT_PASS_EXAMPLE","scores":[123]}')
        context = artifact(self.root / ("context-" + gate["request_id"]),
                           b'{"raw_context":"DO_NOT_PASS_CONTEXT"}')
        proof = {"updates": 1, "optimizer_state_sha256": "a" * 64,
                 "parameter_before_sha256": "b" * 64, "parameter_after_sha256": "c" * 64}
        measured = receipt(gate, {"loss": -score}, proof, evidence, context,
                           execution={"pid": 999, "starttime_ticks": 1, "process_stop_verified": False})
        # Even an irrelevant extra report field must not enter the model prompt.
        measured["untrusted_extra"] = "DO_NOT_PASS_EXTRA"
        if regresses:
            measured["checks"]["source_specific_no_regression"] = False
            measured["decision"] = "rollback"
        folder = self.owner.stage_dir(d)
        atomic_json(folder / "receipt.json", measured)
        from training_gate_resources import SCHEMA
        atomic_json(folder / "resources.json", {
            "schema": SCHEMA, "unit": "dulche-gate-" + gate["request_id"] + ".service",
            "request_id": gate["request_id"], "request_sha256": jobs.canonical_digest(gate),
            "owner": "gate-" + gate["request_id"], "phase": "restored",
            "process_stop_verified": True, "receipt_verified": True,
            "receipt_sha256": jobs.digest(folder / "receipt.json")})
        return gate, measured

    def publish(self):
        d = self.owner.tick()
        self.assertIn("mentor_review", d, d.get("last_error"))
        return d["mentor_review"]

    def dispatch(self):
        self.publish()
        self.service.tick()
        observed = self.service.get("fixture")
        self.assertIn("run", observed, observed)
        return observed["run"]

    def output(self, decision="continue"):
        return {"decision": decision, "rationale": "Measured evidence supports the bounded choice",
                "observations": ["Scope is limited to the declared validation loss"],
                "recommendations": ["Retain the independent final gate"]}

    def complete(self, run, value=None, *, finish="stop", tool=None):
        message = {"role": "assistant", "content": json.dumps(value or self.output())}
        if tool:
            message["tool_calls"] = tool
        output = {"choices": [{"finish_reason": finish, "message": message}]}
        with self.state.transaction() as db:
            db.execute("INSERT INTO steps VALUES(?,?,?)", (run, 0, json.dumps(output)))
            db.execute("UPDATE runs SET state='completed',step=1 WHERE id=?", (run,))
        return output

    def finish_baseline(self):
        run = self.dispatch()
        self.complete(run)
        self.service.tick()
        d = self.owner.tick()
        self.assertEqual("plan", d["phase"], d.get("last_error"))
        return d

    def test_baseline_uses_real_queue_and_separate_review_receipt(self):
        run = self.dispatch()
        request = self.state.status(run, full=True)["request"]
        self.assertEqual("agent", request["kind"])
        self.assertEqual("mentor", request["model"])
        self.assertEqual(["generate"], [x["type"] for x in request["steps"]])
        self.assertTrue(request["recovery"]["resume_on_restart"])
        text = json.dumps(request)
        for hidden in ("DO_NOT_PASS_EXAMPLE", "DO_NOT_PASS_CONTEXT", "DO_NOT_PASS_EXTRA"):
            self.assertNotIn(hidden, text)
        self.assertEqual("baseline", self.owner.tick()["phase"])
        self.complete(run)
        self.service.tick()
        d = self.owner.tick()
        self.assertEqual("plan", d["phase"], d.get("last_error"))
        self.assertFalse(d["baseline"]["mentor_review_performed"])
        actual = jobs.json_file(d["baseline"]["local_mentor_review"]["path"])
        self.assertTrue(actual["mentor_review_performed"])
        self.assertEqual(run, actual["run"])
        self.assertEqual("manual", actual["promotion_policy"])
        self.assertFalse(actual["recommendations_applied"])
        self.assertEqual(actual["review"], d["mentor_summary"])
        self.assertEqual(d["context"], d["baseline"]["local_mentor_review"])
        self.assertEqual(0, len(self.trainer.starts))

    def test_completed_review_survives_cycle_and_api_restart_without_duplicate(self):
        run = self.dispatch()
        self.complete(run)
        self.service.tick()
        self.api = TrainingApi(self.state, trainer=self.trainer, scheduler=self.scheduler,
                               cycle_factory=lambda _: self.owner, clock=lambda: self.now)
        self.service = self.api.mentor_review
        self.service.tick()
        self.assertEqual("plan", self.owner.tick()["phase"])
        self.assertEqual(1, self.scheduler.calls)

    def test_lost_ack_after_durable_enqueue_relinks_same_request(self):
        self.publish()
        self.scheduler.crash = "after"
        with self.assertRaises(SimulatedCrash):
            self.service.tick()
        self.service = review.TrainingMentorReview(self.api, self.scheduler)
        self.api.mentor_review = self.service
        self.service.tick()
        row = self.state.db.execute("SELECT id FROM runs").fetchall()
        self.assertEqual(1, len(row))
        self.assertEqual(row[0]["id"], self.service.get("fixture")["run"])
        self.assertEqual(1, self.scheduler.calls)

    def test_pre_enqueue_crash_is_resumable_from_exact_saved_intent(self):
        self.publish()
        self.scheduler.crash = "before"
        with self.assertRaises(SimulatedCrash):
            self.service.tick()
        before = self.service._read(self.read()["mentor_review"]["request_id"])["intent"]
        self.service.tick()
        run = self.service.get("fixture")["run"]
        self.assertEqual(before, self.state.status(run, full=True)["request"])
        self.assertEqual(1, self.state.db.execute("SELECT COUNT(*) FROM runs").fetchone()[0])

    def test_changed_inference_binding_blocks_saved_intent_before_enqueue(self):
        self.scheduler.engines.inference_management = Bindings()
        self.publish()
        self.scheduler.crash = "before"
        with self.assertRaises(SimulatedCrash):
            self.service.tick()
        self.scheduler.engines.inference_management.value = "different-adapter"
        self.service.tick()
        self.assertEqual("cancelled", self.service.get("fixture")["state"])
        self.assertEqual(0, self.state.db.execute("SELECT COUNT(*) FROM runs").fetchone()[0])

    def test_stop_then_clear_before_discovery_still_cancels_old_request(self):
        self.publish()
        self.state.set("stop_all", True)
        self.state.set("stop_generation", 1)
        self.state.set("stop_all", False)
        self.service.tick()
        self.assertEqual("cancelled", self.service.get("fixture")["state"])
        self.assertEqual(0, self.scheduler.calls)
        self.assertEqual("paused", self.owner.tick()["phase"])

    def test_stop_during_final_revalidation_prevents_queue_effect(self):
        self.publish()
        original = self.service._source
        calls = []
        def changed(record):
            result = original(record)
            calls.append(1)
            if len(calls) == 2:  # source validation, final dispatch fence
                self.state.set("stop_all", True)
                self.state.set("stop_generation", 1)
                self.state.set("stop_all", False)
            return result
        with patch.object(self.service, "_source", side_effect=changed):
            self.service.tick()
        self.assertEqual(0, self.scheduler.calls)
        self.assertEqual("cancelled", self.service.get("fixture")["state"])

    def test_pause_waits_for_exact_active_generation_settlement(self):
        run = self.dispatch()
        self.scheduler.active[run] = {"cancel": threading.Event(), "phase": "generate"}
        self.owner.control("pause")
        self.assertEqual("baseline", self.owner.tick()["phase"])
        self.service.tick()
        self.assertEqual("cancelling", self.service.get("fixture")["state"])
        self.assertEqual("baseline", self.owner.tick()["phase"])
        self.scheduler.active.pop(run)
        self.service.tick()
        self.assertEqual("cancelled", self.service.get("fixture")["state"])
        self.assertEqual("paused", self.owner.tick()["phase"])

    def test_resume_requires_new_explicit_control_revision_after_cancel(self):
        first = self.dispatch()
        self.owner.control("pause")
        self.service.tick()
        self.assertEqual("paused", self.owner.tick()["phase"])
        old_id = self.read()["mentor_review"]["request_id"]
        self.owner.control("resume")
        self.owner.tick()
        self.publish()
        self.service.tick()
        observed = self.service.get("fixture")
        self.assertNotEqual(old_id, observed["id"])
        self.assertNotEqual(first, observed["run"])
        self.assertEqual("stopped", self.state.status(first)["state"])

    def test_completed_status_alone_cannot_outpace_live_scheduler_control(self):
        run = self.dispatch()
        self.complete(run)
        self.scheduler.active[run] = {"cancel": threading.Event(), "phase": "generate"}
        self.service.tick()
        self.assertEqual("generating", self.service.get("fixture")["state"])
        self.assertEqual("baseline", self.owner.tick()["phase"])
        self.scheduler.active.pop(run)
        self.service.tick()
        self.assertEqual("plan", self.owner.tick()["phase"])

    def test_invalid_output_retries_are_bounded_and_preserve_prior_runs(self):
        run = self.dispatch()
        for attempt in range(3):
            self.complete(run, {"decision": "execute_arbitrary_code"})
            self.service.tick()
            observed = self.service.get("fixture")
            if attempt < 2:
                self.assertEqual("queued", observed["state"])
                self.now += 5
                self.service.tick()
                run = self.service.get("fixture")["run"]
            else:
                self.assertEqual("blocked", observed["state"])
                self.assertTrue(observed["settled"])
        self.assertEqual(3, len(observed["history"]))
        self.assertEqual("paused", self.owner.tick()["phase"])
        self.assertEqual(0, len(self.trainer.starts))

    def test_partial_or_tool_output_never_proves_review(self):
        for reason, tool in (("length", None), ("stop", [{"name": "launch"}])):
            with self.subTest(reason=reason, tool=tool):
                # Independent per-case fixture prevents reusing a completed generation.
                self.setUp()
                run = self.dispatch()
                self.complete(run, finish=reason, tool=tool)
                self.service.tick()
                self.assertNotEqual("completed", self.service.get("fixture")["state"])
                self.assertEqual("baseline", self.read()["phase"])

    def test_unloaded_or_manually_suspended_mentor_waits_without_dispatch(self):
        for status in ({"state": "unloaded"}, {"state": "loaded", "manual_suspended": True}):
            with self.subTest(status=status):
                self.scheduler.engines.status = lambda _, status=status: status
                self.publish()
                self.service.tick()
                self.assertEqual("queued", self.service.get("fixture")["state"])
                self.assertEqual(0, self.scheduler.calls)
        self.scheduler.engines.status = lambda _: {"state": "loaded"}
        self.service.tick()
        self.assertEqual(1, self.scheduler.calls)

    def test_native_idle_sleep_uses_normal_scheduler_wake_without_manual_override(self):
        original = self.owner.api
        self.owner.api = lambda path, body=None: (
            {"state": "unloaded", "native_sleeping": True}
            if path == "models/mentor" else original(path, body))
        self.scheduler.engines.status = lambda _: {"state": "unloaded", "native_sleeping": True}
        run = self.dispatch()
        self.complete(run)
        self.service.tick()
        self.assertEqual("plan", self.owner.tick()["phase"])
        self.assertEqual(1, self.scheduler.calls)

    def test_native_sleep_never_bypasses_manual_suspend(self):
        self.publish()
        self.scheduler.engines.status = lambda _: {
            "state": "unloaded", "native_sleeping": True, "manual_suspended": True}
        self.service.tick()
        self.assertEqual("queued", self.service.get("fixture")["state"])
        self.assertEqual(0, self.scheduler.calls)

    def test_queue_pressure_recovers_without_inventing_a_safety_refusal(self):
        self.publish()
        self.scheduler.failure = Fault(503, "fixture temporary capacity")
        self.service.tick()
        self.assertEqual("queued", self.service.get("fixture")["state"])
        self.now += 6
        self.service.tick()
        self.assertEqual("generating", self.service.get("fixture")["state"])

    def test_stopped_or_failed_generation_gets_bounded_fresh_attempt(self):
        run = self.dispatch()
        with self.state.transaction() as db:
            db.execute("UPDATE runs SET state='failed',reason='lost model' WHERE id=?", (run,))
        self.service.tick()
        self.now += 5
        self.service.tick()
        self.assertNotEqual(run, self.service.get("fixture")["run"])

    def test_changed_pinned_receipt_cancels_queued_review(self):
        self.publish()
        d = self.read()
        path = self.owner.stage_dir(d) / "receipt.json"
        path.write_bytes(path.read_bytes() + b" ")
        self.service.tick()
        self.assertEqual(0, self.scheduler.calls)
        # The exact no-admission owner can acknowledge cancellation even when
        # source bytes are invalid, so a user pause is still recoverable.
        self.assertEqual("cancelled", self.service.get("fixture")["state"])
        self.assertTrue(self.service.get("fixture")["settled"])

    def test_changed_parent_policy_cancels_existing_generation(self):
        run = self.dispatch()
        d = self.read()
        d["plan"]["mentor_review"]["timeout_seconds"] += 1
        self.owner.save(d)
        self.service.tick()
        self.assertEqual("cancelled", self.service.get("fixture")["state"])
        self.assertEqual("stopped", self.state.status(run)["state"])

    def test_symlinked_request_is_never_followed(self):
        pending = self.publish()
        path = Path(pending["request"]["path"])
        saved = path.with_suffix(".saved")
        path.rename(saved)
        path.symlink_to(saved)
        self.service.tick()
        self.assertEqual(0, self.scheduler.calls)
        self.assertEqual("cancelled", self.service.get("fixture")["state"])

    def test_baseline_pause_and_finish_are_real_cycle_controls(self):
        run = self.dispatch()
        self.complete(run, self.output("pause"))
        self.service.tick()
        d = self.owner.tick()
        self.assertEqual("paused", d["phase"])
        self.assertEqual("plan", d["resume_phase"])
        self.assertEqual("pause", d["mentor_summary"]["decision"])
        self.assertEqual(0, len(self.trainer.starts))

    def test_finish_before_training_does_not_claim_a_trained_model(self):
        run = self.dispatch()
        self.complete(run, self.output("finish"))
        self.service.tick()
        d = self.owner.tick()
        self.assertEqual("no_training", d["phase"])
        self.assertIsNone(d["best"])
        self.assertEqual([], d["rounds"])

    def test_actual_review_hands_off_same_workflow_and_checkpoint_next_iteration(self):
        self.finish_baseline()
        gate, _ = self.build_gate("review", -1.0)
        run = self.dispatch()
        self.complete(run)
        self.service.tick()
        d = self.owner.tick()
        self.assertEqual("plan", d["phase"], d.get("last_error"))
        self.assertEqual(gate["checkpoint"], d["best"])
        self.assertTrue(d["rounds"][0]["accepted"])
        self.assertFalse(d["rounds"][0]["review"]["mentor_review_performed"])
        next_d = self.owner.tick()
        self.assertEqual("acquire", next_d["phase"])
        self.assertEqual(gate["checkpoint"]["attempt"], next_d["active"]["parent"])
        self.assertEqual(d["context"], next_d["active"]["context"])
        self.assertEqual("w", next_d["plan"]["workflow"])

    def test_mentor_continue_cannot_override_failed_measured_check(self):
        self.finish_baseline()
        self.build_gate("review", -1.0, regresses=True)
        run = self.dispatch()
        self.complete(run)
        self.service.tick()
        d = self.owner.tick()
        self.assertEqual("plan", d["phase"], d.get("last_error"))
        self.assertFalse(d["rounds"][0]["accepted"])
        self.assertIsNone(d["best"])
        self.assertEqual(-2.0, d["best_score"])

    def test_mentor_rollback_retains_prior_best_even_with_improved_measurement(self):
        self.finish_baseline()
        self.build_gate("review", -1.0)
        run = self.dispatch()
        self.complete(run, self.output("rollback"))
        self.service.tick()
        d = self.owner.tick()
        self.assertFalse(d["rounds"][0]["accepted"])
        self.assertIsNone(d["best"])
        self.assertEqual(-2.0, d["best_score"])

    def test_finish_still_requires_separate_final_heldout_custody(self):
        self.finish_baseline()
        self.build_gate("review", -1.0)
        run = self.dispatch()
        self.complete(run, self.output("finish"))
        self.service.tick()
        d = self.owner.tick()
        self.assertEqual("final", d["phase"])
        d = self.owner.tick()
        self.assertEqual("final", d["phase"])
        self.assertIn("held-out", d.get("last_error", d["reason"]).lower())
        self.assertNotIn("final", d)
        self.assertEqual(2, self.scheduler.calls)

    def test_deadline_cancels_generation_and_preserves_unadopted_checkpoint(self):
        self.finish_baseline()
        self.build_gate("review", -1.0)
        run = self.dispatch()
        self.now = 4000
        self.service.tick()
        self.assertEqual("cancelled", self.service.get("fixture")["state"])
        d = self.owner.tick()
        self.assertEqual("no_training", d["phase"])
        self.assertIsNone(d["best"])
        self.assertEqual("stopped", self.state.status(run)["state"])
        self.assertIn("not adopted", d["incomplete_attempts"][-1]["reason"])

    def test_failed_baseline_check_cannot_be_overridden_by_continue(self):
        d = self.read()
        p = self.owner.stage_dir(d) / "receipt.json"
        r = jobs.json_file(p)
        r["checks"]["finite_loss"] = False
        atomic_json(p, r)
        resource_path = p.with_name("resources.json")
        resources = jobs.json_file(resource_path)
        resources["receipt_sha256"] = jobs.digest(p)
        atomic_json(resource_path, resources)
        run = self.dispatch()
        self.complete(run)
        self.service.tick()
        self.assertEqual("no_training", self.owner.tick()["phase"])
        self.owner.control("resume")
        self.assertEqual("no_training", self.owner.tick()["phase"])
        self.assertEqual(0, len(self.trainer.starts))

    def test_review_policy_is_explicit_and_rejects_undeclared_controls(self):
        from training_admission import evaluation_settings
        with self.assertRaises((Fault, ValueError)):
            review.validate_policy({**review.DEFAULT_POLICY, "allow_promotion": True},
                                   mode="exclusive-cpu-v1")
        with self.assertRaises(ValueError):
            review.validate_policy(review.DEFAULT_POLICY, mode=None)
        with self.assertRaises(ValueError):
            review.validate_policy({**review.DEFAULT_POLICY, "max_repairs": 99},
                                   mode="exclusive-cpu-v1")
        value = {"validation_id": "dev", "heldout_id": "final", "required_checks": list(CHECKS),
                 "target_cycles": 2, "max_cycles": 3, "gate_executable": {"path": "/fixture", "sha256": "a"*64},
                 "gate_resource_mode": "exclusive-cpu-v1", "heldout_pending": True,
                 "mentor_review": dict(review.DEFAULT_POLICY)}
        self.assertEqual(value, evaluation_settings(value))
        capabilities = self.api.capabilities()["mentor_continuation"]
        self.assertTrue(capabilities["opt_in_required"])
        self.assertEqual("manual", capabilities["promotion_policy"])

    def test_reopened_sqlite_owner_relinks_without_new_admission(self):
        run = self.dispatch()
        self.complete(run)
        reopened = State(self.root)
        self.addCleanup(reopened.db.close)
        scheduler = MockExecutor(reopened)
        scheduler.stop = lambda **kw: Scheduler.stop(scheduler, **kw)
        scheduler.engines.status = lambda _: {"state": "loaded"}
        self.api = TrainingApi(reopened, trainer=self.trainer, scheduler=scheduler,
                               cycle_factory=lambda _: self.owner, clock=lambda: self.now)
        self.service = self.api.mentor_review
        self.service.tick()
        self.assertEqual("completed", self.service.get("fixture")["state"])
        self.assertEqual(run, self.service.get("fixture")["run"])
        self.assertEqual(0, scheduler.calls)
        self.assertEqual("plan", self.owner.tick()["phase"])

    def test_cross_process_owner_lock_skips_without_duplicate_or_blocking(self):
        import fcntl
        self.publish()
        self.service.root.mkdir(parents=True)
        with (self.service.root / "owner.lock").open("w") as lock:
            Path(lock.name).chmod(0o600)
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            self.service.tick()
            self.assertEqual(0, self.scheduler.calls)
        self.service.tick()
        self.assertEqual(1, self.scheduler.calls)

    def test_missing_intent_never_claims_an_existing_enqueued_run_is_absent(self):
        run = self.dispatch()
        record = self.service._read(self.read()["mentor_review"]["request_id"])
        record.pop("intent")
        record.pop("run")
        record["state"] = "cancelling"
        self.service._save(record)
        with self.assertRaisesRegex(ValueError, "durable admission exists"):
            self.service._cancel(record)
        self.assertFalse(self.service.get("fixture")["settled"])
        self.assertEqual("queued", self.state.status(run)["state"])

    def test_lost_recorded_queue_row_cannot_claim_a_live_control_is_settled(self):
        run = self.dispatch()
        self.scheduler.active[run] = {"cancel": threading.Event(), "phase": "generate"}
        with self.state.transaction() as db:
            # Simulate an older consistent SQLite snapshot losing both records;
            # keep foreign-key enforcement enabled throughout the fixture.
            db.execute("DELETE FROM events WHERE run=?", (run,))
            db.execute("DELETE FROM runs WHERE id=?", (run,))
        self.owner.control("pause")
        with patch.object(self.api.preparation, "tick") as preparation, \
             patch.object(self.api.admission, "tick") as admission, \
             self.assertLogs("dulche", level="WARNING") as logs:
            self.api.tick()
            self.api.tick()
        self.assertEqual(2, preparation.call_count)
        self.assertEqual(2, admission.call_count)
        self.assertTrue(any("cancellation remains unresolved" in line for line in logs.output))
        observed = self.service.get("fixture")
        self.assertIn("settlement remains unknown", observed["cancellation_error"])
        self.assertEqual("cancelling", observed["state"])
        self.assertFalse(observed["settled"])
        self.assertEqual("baseline", self.owner.tick()["phase"])
        self.assertEqual(1, self.scheduler.calls)
        self.scheduler.active.pop(run)

    def test_api_monitor_discovers_the_cycle_without_ui_polling(self):
        self.publish()
        self.api.tick()
        self.assertEqual("generating", self.service.get("fixture")["state"])
        self.assertEqual(1, self.scheduler.calls)

    def test_final_stage_cannot_be_used_as_training_feedback(self):
        d = self.read()
        gate = self.owner.request(d)
        gate["stage"] = "final"
        r = jobs.json_file(self.owner.stage_dir(d) / "receipt.json")
        with self.assertRaises(ValueError):
            review.summary(d, gate, r)


if __name__ == "__main__":
    unittest.main()
