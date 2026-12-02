"""CPU-only durable admission/resource recovery witnesses; all systemd and GPU calls are fixtures."""
import contextlib
import json
import threading
import unittest
from pathlib import Path
from unittest import mock

import training_jobs as jobs
import training_cycle as cycles
import test_training_api as api_fixtures
import test_training_cycle as cycle_fixtures
from engine_profiles import atomic_json
from state import State

_real_inference_busy = jobs.inference_busy


class AdmissionTests(unittest.TestCase):
    def setUp(self):
        self.f = api_fixtures.TrainingApiTests(methodName="runTest")
        self.f.setUp()
        self.addCleanup(self.f.doCleanups)
        self.state = State(self.f.state)
        self.addCleanup(self.state.db.close)
        self.now = self.f.now
        clock = mock.patch.object(jobs.time, "time", side_effect=lambda: self.now)
        clock.start()
        self.addCleanup(clock.stop)
        self.live = set()
        self.f.units.side_effect = lambda unit: {"ActiveState": "active" if unit in self.live else "inactive"}
        self.f.on_run = self.accept
        self.f.register()
        busy_patch = mock.patch.object(jobs, "inference_busy", return_value=True)
        self.busy = busy_patch.start()
        self.addCleanup(busy_patch.stop)

    def accept(self, args):
        self.live.add(next(a.split("=", 1)[1] for a in args if a.startswith("--unit=")))

    def launch(self):
        return self.f.launch()

    def quiet(self):
        self.busy.return_value = False
        self.now += 40

    def read(self, s):
        return jobs.json_file(self.f.trainer.job(s["id"]) / "status.json")

    def test_busy_api_returns_durable_202_without_any_process_effect(self):
        s = self.launch()
        self.assertEqual(s["phase"], "admission-wait")
        self.assertEqual(s["reason"], "inference-priority")
        self.assertEqual(self.f.commands, [])
        self.assertIsNone(s["worker_pid"])
        self.assertEqual(s["admission"]["dispatches"], 0)
        self.assertFalse((self.f.trainer.job(s["id"]) / "launch.json").exists())
        self.assertEqual(self.f.get("jobs/" + s["id"])["id"], s["id"])

    def test_restart_waits_then_dispatches_same_identity_once(self):
        s = self.launch()
        restarted = jobs.TrainingJobs(self.f.state)
        restarted.advance_admissions()
        self.assertEqual(self.f.commands, [])
        self.quiet()
        restarted.advance_admissions()
        restarted.advance_admissions()
        current = self.read(s)
        self.assertEqual(current["id"], s["id"])
        self.assertEqual(current["api_intent"], s["api_intent"])
        self.assertEqual(len(self.f.commands), 1)

    def test_gpu_pressure_reports_separate_real_causes_without_lowering_threshold(self):
        s = self.launch()
        w = {**self.f.workflow, "device": "GPU-fixture",
             "limits": {**self.f.workflow["limits"], "vram_mib": 8192, "max_gpu_temperature_c": 68}}
        sample = {"other_sm_pct": 6, "free_vram_mib": 8191, "temperature_c": 68,
                  "other_measurement": "total-gpu-upper-bound"}
        self.busy.return_value = False
        with mock.patch.object(jobs, "gpu_sample", return_value=sample):
            observed = self.f.trainer._resource_sample(w, s)
        self.assertEqual(observed["causes"],
                         ["gpu-competing-work", "gpu-allocation-pressure", "gpu-temperature-limit"])
        self.assertEqual(observed["gpu"]["other_measurement"], "total-gpu-upper-bound")
        self.assertEqual(jobs.resource_reason("gpu-temperature-or-competing-work",
                                             {"temperature_limit_reached": False}), "gpu-competing-work")

    def test_cancelled_queue_cannot_start_after_restart(self):
        s = self.launch()
        self.f.post("jobs/" + s["id"] + "/cancel")
        self.assertEqual(self.read(s)["phase"], "paused")
        self.assertIsNone(self.read(s)["worker_pid"])
        self.quiet()
        jobs.TrainingJobs(self.f.state).advance_admissions()
        self.assertEqual(self.read(s)["phase"], "paused")
        self.assertEqual(self.read(s)["pause_kind"], "operator")
        self.assertEqual(self.f.commands, [])

    def test_stop_then_clear_preserves_old_generation_fence(self):
        s = self.launch()
        self.state.set("stop_all", True)
        self.state.set("stop_generation", 1)
        self.state.set("stop_all", False)
        self.quiet()
        jobs.TrainingJobs(self.f.state).advance_admissions()
        self.assertEqual(self.read(s)["reason"], "operator-stop")
        self.assertEqual(self.f.commands, [])

    def test_deadline_expires_without_starting_a_worker(self):
        s = self.launch()
        self.now = s["admission"]["deadline_epoch"]
        self.busy.return_value = False
        jobs.TrainingJobs(self.f.state).advance_admissions()
        self.assertEqual(self.read(s)["reason"], "admission-deadline")
        self.assertEqual(self.f.commands, [])

    def test_stop_during_expensive_validation_is_checked_before_dispatch(self):
        s = self.launch()
        self.quiet()
        original = self.f.trainer._resource_sample
        def stop_after_observation(w, s):
            result = original(w, s)
            self.state.set("stop_generation", 1)
            return result
        with mock.patch.object(self.f.trainer, "_resource_sample", side_effect=stop_after_observation):
            self.f.trainer.advance_admission(s["id"])
        self.assertEqual(self.f.commands, [])

    def cold_window(self):
        self.state.set("training-resource-window", {"phase": "held", "owner": "cycle:fixture"})
        self.busy.side_effect = _real_inference_busy
        return Path(self.f.state) / "training-window-demand-cycle:fixture.json"

    def test_cold_demand_after_resource_sample_defers_same_supervisor_attempt(self):
        s = self.launch()
        self.quiet()
        marker = self.cold_window()
        original = self.f.trainer._resource_sample
        def demand_after_observation(w, status):
            result = original(w, status)
            self.assertEqual(result["causes"], [])
            marker.touch()
            return result
        with mock.patch.object(self.f.trainer, "_resource_sample", side_effect=demand_after_observation):
            current = self.f.trainer.advance_admission(s["id"])
        self.assertEqual(current["phase"], "admission-wait")
        self.assertEqual(current["reason"], "inference-priority")
        self.assertEqual(current["admission"]["dispatches"], 0)
        self.assertEqual(self.f.commands, [])
        marker.unlink()
        self.now = current["admission"]["retry_at"] + 0.01
        current = self.f.trainer.advance_admission(s["id"])
        self.assertEqual(current["id"], s["id"])
        self.assertEqual(current["admission"]["dispatches"], 1)
        self.assertEqual(len(self.f.commands), 1)

    def test_cold_demand_after_supervisor_admission_blocks_worker_dispatch(self):
        s = self.launch()
        self.quiet()
        marker = self.cold_window()
        s = self.f.trainer.advance_admission(s["id"])
        self.assertEqual(s["phase"], "requested")
        marker.touch()
        job = self.f.trainer.job(s["id"])
        with self.f.trainer._worker_fence(s, job) as admitted:
            self.assertFalse(admitted)
        current = self.read(s)
        self.assertEqual(current["phase"], "admission-wait")
        self.assertEqual(current["reason"], "inference-priority")
        self.assertIsNone(current["worker_pid"])
        self.assertFalse((job / "launch.json").exists())

    def test_queue_revalidates_executable_after_restart(self):
        s = self.launch()
        Path(self.f.workflow["executable"]["path"]).write_bytes(b"changed fixture")
        self.quiet()
        jobs.TrainingJobs(self.f.state).advance_admissions()
        self.assertEqual(self.read(s)["phase"], "failed")
        self.assertIn("artifact bytes differ", self.read(s)["reason"])
        self.assertEqual(self.f.commands, [])

    def test_queued_resume_revalidates_exact_checkpoint(self):
        self.busy.return_value = False
        original = self.f.checkpoint(self.launch())
        self.live.clear()
        self.busy.return_value = True
        code, reply = self.f.post("jobs/" + original["id"] + "/resume",
                                {"checkpoint_sha256": original["checkpoint"]["sha256"]})
        self.assertEqual(code, 202, reply)
        s = reply["request"]["result"]
        Path(original["checkpoint"]["path"]).write_bytes(b"altered checkpoint")
        self.quiet()
        jobs.TrainingJobs(self.f.state).advance_admissions()
        self.assertEqual(self.read(s)["phase"], "failed")
        self.assertIn("checkpoint changed", self.read(s)["reason"])
        self.assertEqual(len(self.f.commands), 1)

    def test_lost_systemd_ack_does_not_duplicate_accepted_owner(self):
        s = self.launch()
        self.quiet()
        def accepted_no_ack(args):
            self.accept(args)
            raise RuntimeError("CPU fixture lost acknowledgement")
        self.f.on_run = accepted_no_ack
        current = self.f.trainer.advance_admission(s["id"])
        self.assertTrue(current["admission"]["acknowledgement_unknown"])
        self.now += 10
        jobs.TrainingJobs(self.f.state).advance_admissions()
        self.assertEqual(len(self.f.commands), 1)

    def test_lost_ack_never_resets_an_already_started_phase(self):
        s = self.launch()
        self.quiet()
        def started_no_ack(args):
            self.accept(args)
            record = self.read(s)
            record.update(phase="starting")
            atomic_json(self.f.trainer.job(s["id"]) / "status.json", record)
            raise RuntimeError("CPU fixture after supervisor advanced")
        self.f.on_run = started_no_ack
        self.f.trainer.advance_admission(s["id"])
        self.now += 10
        jobs.TrainingJobs(self.f.state).advance_admissions()
        self.assertEqual(self.read(s)["phase"], "starting")
        self.assertEqual(len(self.f.commands), 1)

    def test_concurrent_dispatchers_admit_only_one_owner(self):
        s = self.launch()
        self.quiet()
        errors = []
        def advance():
            try:
                jobs.TrainingJobs(self.f.state).advance_admission(s["id"])
            except Exception as exc:
                errors.append(exc)
        threads = [threading.Thread(target=advance) for _ in range(2)]
        for t in threads: t.start()
        for t in threads: t.join(3)
        self.assertFalse(any(t.is_alive() for t in threads))
        self.assertEqual(errors, [])
        self.assertEqual(len(self.f.commands), 1)

    def test_failed_prior_worker_without_release_proof_blocks_new_admission(self):
        prior = self.launch()
        old = self.read(prior)
        old.update(phase="failed", worker_pid=123, worker_stop_verified=False)
        atomic_json(self.f.trainer.job(prior["id"])/"status.json", old)
        self.busy.return_value = False
        s = self.launch()
        self.assertEqual(s["phase"], "admission-wait")
        self.assertIn("device-release-unverified", s["reason"])
        self.assertEqual(self.f.commands, [])

    def test_malformed_retry_policy_fails_without_process_effect(self):
        s = self.launch()
        current = self.read(s)
        current["admission"]["retry_at"] = None
        atomic_json(self.f.trainer.job(s["id"]) / "status.json", current)
        jobs.TrainingJobs(self.f.state).advance_admissions()
        self.assertEqual(self.read(s)["phase"], "failed")
        self.assertEqual(self.f.commands, [])

    def test_requested_queue_status_does_not_invent_interruption(self):
        s = self.launch()
        s.update(phase="requested")
        atomic_json(self.f.trainer.job(s["id"])/"status.json", s)
        observed = jobs.training_status(self.f.state)["jobs"][0]
        self.assertEqual(observed["phase"], "requested")
        atomic_json(self.f.trainer.job(s["id"])/"launch.json", {"fixture": True})
        self.assertEqual(jobs.training_status(self.f.state)["jobs"][0]["phase"], "interrupted")

    def test_api_queue_tick_cannot_advance_a_cycle_owned_attempt(self):
        s = self.launch()
        s["cycle"] = "separate-owner"
        atomic_json(self.f.trainer.job(s["id"])/"status.json", s)
        self.quiet()
        jobs.TrainingJobs(self.f.state).advance_admissions()
        self.assertEqual(self.f.commands, [])

    def test_checkpoint_changes_after_supervisor_handoff_block_worker(self):
        self.busy.return_value = False
        original = self.f.checkpoint(self.launch())
        self.live.clear()
        code, reply = self.f.post("jobs/" + original["id"] + "/resume",
                                {"checkpoint_sha256": original["checkpoint"]["sha256"]})
        self.assertEqual(code, 202, reply)
        s = reply["request"]["result"]
        Path(original["checkpoint"]["path"]).write_bytes(b"modified after handoff")
        with mock.patch.object(self.f.trainer, "_start_worker") as worker:
            result = self.f.trainer._supervise_claimed(s["id"])
        worker.assert_not_called()
        self.assertIn("checkpoint changed", result["reason"])

    def test_stop_during_workflow_hashing_keeps_the_original_generation(self):
        self.busy.return_value = False
        original = self.f.trainer.workflow
        def stop_during_validation(identity):
            result = original(identity)
            self.state.set("stop_generation", 1)
            return result
        with mock.patch.object(self.f.trainer, "workflow", side_effect=stop_during_validation):
            s = self.launch()
        self.assertEqual(s["admission"]["stop_generation"], 0)
        self.assertEqual(s["reason"], "operator-stop")
        self.assertEqual(self.f.commands, [])

    def test_supervisor_resource_change_returns_to_wait_without_worker_effect(self):
        self.busy.return_value = False
        s = self.launch()
        self.busy.return_value = True
        with mock.patch.object(self.f.trainer, "_start_worker") as worker:
            current = self.f.trainer._supervise(s["id"])
        worker.assert_not_called()
        self.assertEqual(current["phase"], "admission-wait")
        self.assertEqual(current["reason"], "inference-priority")

    def test_worker_dispatch_rechecks_stop_after_supervisor_handoff(self):
        self.busy.return_value = False
        s = self.launch()
        self.state.set("stop_generation", 1)
        with mock.patch.object(self.f.trainer, "_start_worker") as worker:
            result = self.f.trainer._supervise_claimed(s["id"])
        worker.assert_not_called()
        self.assertEqual(result["phase"], "failed")
        self.assertIsNone(result["worker_pid"])

    def test_existing_worker_launch_evidence_is_never_replayed(self):
        s = self.launch()
        atomic_json(self.f.trainer.job(s["id"]) / "launch.json", {"diagnostic": "fixture"})
        self.quiet()
        jobs.TrainingJobs(self.f.state).advance_admissions()
        self.assertEqual(self.read(s)["phase"], "failed")
        self.assertIn("prevents admission replay", self.read(s)["reason"])
        self.assertEqual(self.f.commands, [])


class CycleResourceTests(unittest.TestCase):
    setUp = cycle_fixtures.CycleTests.setUp
    tick = cycle_fixtures.CycleTests.tick
    gate = cycle_fixtures.CycleTests.gate
    submit = cycle_fixtures.CycleTests.submit
    start_worker = cycle_fixtures.CycleTests.start_worker
    complete_worker = cycle_fixtures.CycleTests.complete_worker

    def yielded(self):
        _, receipt = self.gate("baseline", .5)
        self.submit(receipt)
        self.tick("plan")
        attempt = self.start_worker()
        self.complete_worker(attempt, 0)
        path = self.trainer.job(attempt) / "status.json"
        s = jobs.json_file(path)
        s.update(pause_kind="resource-yield", reason="gpu-competing-work",
                 resource_resume_eligible=True, workflow_digest="8"*64)
        atomic_json(path, s)
        return s

    def test_pending_foreign_job_is_not_advanced_before_owner_validation(self):
        prior = self.yielded()
        path = self.trainer.job(prior["id"])/"status.json"
        prior.update(cycle="foreign", phase="admission-wait", admission={"schema": jobs.ADMISSION_SCHEMA})
        atomic_json(path, prior)
        with mock.patch.object(self.trainer, "advance_admission", create=True) as advance:
            d = self.tick("training")
        advance.assert_not_called()
        self.assertIn("ownership mismatch", d["last_error"])

    def test_pending_cycle_job_does_not_advance_when_resource_window_is_lost(self):
        prior = self.yielded()
        path = self.trainer.job(prior["id"])/"status.json"
        prior.update(phase="admission-wait", admission={"schema": jobs.ADMISSION_SCHEMA})
        atomic_json(path, prior)
        self.res.demand = True
        with mock.patch.object(self.trainer, "advance_admission", create=True) as advance:
            self.tick("training")
        advance.assert_not_called()
        self.assertIn(prior["id"], self.trainer.pauses)

    def test_paused_queue_settles_without_supervisor_and_cycle_restores(self):
        prior = self.yielded()
        path = self.trainer.job(prior["id"])/"status.json"
        prior.update(phase="admission-wait", worker_pid=None, checkpoint=None,
                     admission={"schema": jobs.ADMISSION_SCHEMA})
        atomic_json(path, prior)
        actual_owner = jobs.TrainingJobs(self.root)
        # Keep the normal Cycle state machine but use the actual no-dispatch
        # pause operation. Its test job has no process/launch evidence.
        with mock.patch.object(self.trainer, "pause", side_effect=actual_owner.pause), mock.patch.object(jobs, "run") as dispatch:
            self.m.control("pause")
            self.assertEqual(jobs.json_file(path)["phase"], "paused")
            self.tick("restore")
            self.tick("paused")
        dispatch.assert_not_called()
        self.assertEqual(self.res.restores, 1)

    def test_resource_yield_restores_then_retries_exact_seed_without_claiming_updates(self):
        prior = self.yielded()
        self.tick("restore")
        d = self.tick("resource-wait")
        self.assertEqual(self.res.restores, 1)
        self.assertEqual(d["rounds"], [])
        self.assertIsNone(d["best"])
        self.assertEqual(d["resource_retry"]["checkpoint"], prior["checkpoint"])
        restarted = cycles.Cycle(self.root, "fixture", trainer=self.trainer, api=self.res,
                                 clock=lambda: self.now, unit=lambda _: self.units)
        self.assertEqual(restarted.tick()["phase"], "resource-wait")
        self.now = d["resource_retry"]["retry_at"]
        self.assertEqual(restarted.tick()["phase"], "plan")
        self.assertEqual(restarted.tick()["phase"], "acquire")
        self.assertEqual(restarted.tick()["active"]["parent"], prior["id"])
        restarted.tick()
        self.assertEqual(len(self.trainer.starts), 2)
        self.assertNotEqual(self.trainer.starts[1][0], prior["id"])
        self.assertEqual(self.trainer.starts[1][1], prior["id"])

    def test_operator_pause_wins_during_resource_restore(self):
        self.yielded()
        self.tick("restore")
        self.m.control("pause")
        self.tick("paused")
        self.assertEqual(len(self.trainer.starts), 1)

    def test_global_stop_then_clear_prevents_cycle_retry(self):
        self.yielded()
        self.tick("restore")
        d = self.tick("resource-wait")
        state = State(self.root)
        self.addCleanup(state.db.close)
        state.set("stop_generation", 1)
        self.now = d["resource_retry"]["retry_at"]
        self.tick("paused")
        self.assertEqual(len(self.trainer.starts), 1)

    def test_explicit_cycle_resume_rebinds_stop_generation_without_clearing_budget(self):
        self.yielded()
        self.tick("restore")
        d = self.tick("resource-wait")
        state = State(self.root)
        self.addCleanup(state.db.close)
        state.set("stop_generation", 1)
        self.now = d["resource_retry"]["retry_at"]
        self.tick("paused")
        self.m.control("resume")
        d = self.tick("resource-wait")
        self.assertEqual(d["stop_generation"], 1)
        self.assertEqual(d["resource_retries"], 1)
        self.tick("plan")

    def test_checkpoint_drift_blocks_resource_retry(self):
        prior = self.yielded()
        self.tick("restore")
        d = self.tick("resource-wait")
        Path(prior["checkpoint"]["path"]).write_bytes(b"changed fixture")
        self.now = d["resource_retry"]["retry_at"]
        d = self.tick("resource-wait")
        self.assertIn("artifact bytes differ", d["last_error"])
        self.assertEqual(len(self.trainer.starts), 1)

    def test_malformed_persisted_retry_budget_cannot_grant_additional_attempts(self):
        self.yielded()
        d = jobs.json_file(self.m.file)
        d["resource_retries"] = -1
        self.m.save(d)
        observed = self.tick("training")
        self.assertIn("retry budget is malformed", observed["last_error"])
        self.assertEqual(len(self.trainer.starts), 1)

    def test_retry_budget_does_not_reset_or_bypass_explicit_pause(self):
        self.yielded()
        d = jobs.json_file(self.m.file)
        d["resource_retries"] = len(cycles.RESOURCE_RETRY_DELAYS)
        self.m.save(d)
        self.tick("restore")
        self.tick("paused")
        self.assertEqual(len(self.trainer.starts), 1)

    def test_deadline_while_waiting_preserves_seed_and_stops_retry(self):
        self.yielded()
        self.tick("restore")
        d = self.tick("resource-wait")
        self.now = d["deadline_epoch"]
        d = self.tick("no_training")
        self.assertIsNotNone(d["resource_retry"]["checkpoint"])
        self.assertEqual(len(self.trainer.starts), 1)
