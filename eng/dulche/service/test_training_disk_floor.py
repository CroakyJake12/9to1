"""Real SQLite/files/owners; process, capacity and GPU observations are CPU fixtures.

No model runs, weight updates, hardware admission or real disk pressure is claimed.
"""
from pathlib import Path
import os
import tempfile
import unittest
from unittest import mock

from engine_profiles import atomic_json
from state import State
import training_budget as budget
import training_cycle as cycles
import training_jobs as jobs
import test_training_api as fixtures


def policy(gib=70):
    return {"schema": budget.EXECUTION_CONSTRAINTS_SCHEMA, "min_free_disk_gib": gib}


class DiskBudgetTests(unittest.TestCase):
    def test_continuous_guard_uses_exact_floor_plus_unchanged_reserve(self):
        limits = {"checkpoint_reserve_bytes": jobs.GiB, "min_free_ram_mib": 1,
                  "ram_mib": 1024, "vram_mib": 0}
        host = {"available_disk_bytes": 71 * jobs.GiB - 1,
                "available_ram_bytes": 8 * jobs.GiB, "full_psi_10s": 0,
                "swapped_pages": 0}
        group = {"memory_bytes": 1, "cgroup_oom_kills": 0, "cpu_usec": 0}
        guard = budget.ComputeBudget()
        self.assertEqual(guard.assess(limits, host, group, None, 0, constraints=policy()),
                         (False, "storage-floor", None))
        host["available_disk_bytes"] = 71 * jobs.GiB
        self.assertEqual(guard.assess(limits, host, group, None, 1, constraints=policy())[1], "cpu-quota")
        host["available_disk_bytes"] = 70 * jobs.GiB
        self.assertEqual(guard.assess(limits, host, group, None, 2, constraints=policy())[1], "storage-floor")
        self.assertEqual(limits["checkpoint_reserve_bytes"], jobs.GiB)

    def test_legacy_continuous_guard_keeps_fifty_gib_default(self):
        limits = {"checkpoint_reserve_bytes": jobs.GiB, "min_free_ram_mib": 1,
                  "ram_mib": 1024, "vram_mib": 0}
        host = {"available_disk_bytes": 51 * jobs.GiB,
                "available_ram_bytes": 8 * jobs.GiB, "full_psi_10s": 0, "swapped_pages": 0}
        group = {"memory_bytes": 1, "cgroup_oom_kills": 0, "cpu_usec": 0}
        guard = budget.ComputeBudget()
        self.assertEqual(guard.assess(limits, host, group, None, 0)[1], "measuring")
        host["available_disk_bytes"] -= 1
        self.assertEqual(guard.assess(limits, host, group, None, 1)[1], "storage-floor")

    def test_unknown_malformed_or_weaker_constraint_is_never_a_default(self):
        for invalid in (None, {}, [], {**policy(), "schema": "unknown"},
                        {**policy(), "unenforced": True}, policy(True), policy(70.0),
                        policy(49), policy(10**400), policy("70")):
            with self.subTest(value=invalid), self.assertRaises(ValueError):
                budget.execution_constraints(invalid)


class DurableDiskFloorTests(unittest.TestCase):
    def setUp(self):
        self.f = fixtures.TrainingApiTests(methodName="runTest")
        self.f.setUp()
        self.addCleanup(self.f.doCleanups)
        self.db = State(self.f.state)
        self.addCleanup(self.db.db.close)
        self.clock = mock.patch.object(jobs.time, "time", side_effect=lambda: self.f.now)
        self.clock.start()
        self.addCleanup(self.clock.stop)
        self.f.workflow["limits"]["checkpoint_reserve_bytes"] = jobs.GiB
        self.f.workflow_ref = self.f.write_document(self.f.workflow)
        self.f.register()

    def launch(self, selected=70, *, key=None):
        body = {"workflow_id": self.f.workflow["id"],
                "workflow_sha256": self.f.workflow_ref["sha256"]}
        if selected is not None:
            body["execution_constraints"] = policy(selected)
        code, reply = self.f.post("jobs", body, key=key)
        self.assertEqual(code, 202, reply)
        return reply["request"]["result"]

    def read(self, status):
        return jobs.json_file(self.f.trainer.job(status["id"]) / "status.json")

    def disk(self, gib, adjustment=0):
        self.f.host.return_value["available_disk_bytes"] = gib * jobs.GiB + adjustment

    def due(self, status):
        self.f.now = max(self.f.now, status["admission"]["retry_at"] + 1)

    def test_explicit_seventy_is_persisted_before_wait_and_exact_boundary_admits(self):
        self.disk(71, -1)
        s = self.launch()
        self.assertEqual(s["phase"], "admission-wait")
        self.assertEqual(s["admission"]["schema"], jobs.CONSTRAINED_ADMISSION_SCHEMA)
        self.assertEqual(s["admission"]["execution_constraints"], policy())
        self.assertEqual(s["api_intent"]["execution_constraints"], policy())
        self.assertEqual(s["admission"]["observation"]["retained_disk_floor_bytes"], 70 * jobs.GiB)
        self.assertEqual(self.f.commands, [])
        marker = self.f.trainer.job(s["id"]) / "execution-constraints.json"
        self.assertEqual(marker.stat().st_mode & 0o777, 0o400)
        self.disk(71)
        self.due(s)
        actual = jobs.TrainingJobs(self.f.state).advance_admission(s["id"])
        self.assertEqual(actual["phase"], "requested")
        self.assertEqual(actual["admission"]["dispatches"], 1)
        self.assertEqual(len(self.f.commands), 1)
        self.assertEqual(jobs.digest(self.f.workflow_ref["path"]), self.f.workflow_ref["sha256"])

    def test_legacy_job_omission_still_admits_at_fifty_plus_reserve(self):
        self.disk(51)
        s = self.launch(None)
        self.assertEqual(s["phase"], "requested")
        self.assertEqual(s["admission"]["schema"], jobs.ADMISSION_SCHEMA)
        self.assertNotIn("execution_constraints", s["api_intent"])
        self.assertFalse((self.f.trainer.job(s["id"]) / "execution-constraints.json").exists())

    def test_actual_sqlite_and_owner_restart_keeps_same_intent_and_floor(self):
        self.disk(60)
        s = self.launch(key="retained-floor")
        self.due(s)
        self.db.db.close()
        self.db = State(self.f.state)
        self.addCleanup(self.db.db.close)
        restored = jobs.TrainingJobs(self.f.state)
        self.assertEqual(restored.advance_admission(s["id"])["phase"], "admission-wait")
        self.assertEqual(self.f.commands, [])
        repeated = self.launch(key="retained-floor")
        self.assertEqual(repeated["id"], s["id"])
        self.assertEqual(repeated["api_intent"], s["api_intent"])
        self.assertEqual(restored.execution_constraints(self.read(s)), policy())
        self.disk(71)
        self.due(self.read(s))
        restored.advance_admission(s["id"])
        restored.advance_admission(s["id"])
        self.assertEqual(len(self.f.commands), 1)

    def test_malformed_or_unknown_api_policy_refuses_before_attempt_or_dispatch(self):
        for invalid in (None, {}, {**policy(), "bogus": 1}, policy(False), policy(49), policy(10**400)):
            with self.subTest(value=invalid):
                code, reply = self.f.post("jobs", {"workflow_id": self.f.workflow["id"],
                    "workflow_sha256": self.f.workflow_ref["sha256"], "execution_constraints": invalid})
                self.assertEqual(code, 422, reply)
                self.assertEqual(reply["request"]["state"], "failed")
                self.assertFalse(reply["request"]["outcome_unknown"])
        self.assertEqual(list((self.f.trainer.root / "jobs").glob("*/status.json")), [])
        self.assertEqual(self.f.commands, [])

    def test_changed_missing_or_downgraded_persisted_policy_never_dispatches(self):
        self.disk(60)
        for mutation in ("changed", "missing-field", "missing-marker", "downgrade", "unknown"):
            with self.subTest(mutation=mutation):
                s = self.launch()
                p = self.f.trainer.job(s["id"])
                if mutation == "changed":
                    s["admission"]["execution_constraints"] = policy(50)
                elif mutation == "missing-field":
                    del s["admission"]["execution_constraints"]
                elif mutation == "missing-marker":
                    (p / "execution-constraints.json").unlink()
                elif mutation == "downgrade":
                    s["admission"]["schema"] = jobs.ADMISSION_SCHEMA
                    del s["admission"]["execution_constraints"]
                    del s["admission"]["execution_record_sha256"]
                    del s["api_intent"]["execution_constraints"]
                else:
                    s["admission"]["schema"] = "unknown"
                atomic_json(p / "status.json", s)
                self.due(s)
                self.disk(100)
                current = jobs.TrainingJobs(self.f.state).advance_admission(s["id"])
                self.assertEqual(current["phase"], "failed", current)
                self.disk(60)
        self.assertEqual(self.f.commands, [])

    def test_changed_or_symlinked_immutable_record_refuses(self):
        self.disk(60)
        for symlink in (False, True):
            with self.subTest(symlink=symlink):
                s = self.launch()
                marker = self.f.trainer.job(s["id"]) / "execution-constraints.json"
                value = jobs.json_file(marker)
                value["constraints"] = policy(50)
                marker.unlink()
                if symlink:
                    other = self.f.fixtures / (s["id"] + ".json")
                    atomic_json(other, value)
                    marker.symlink_to(other)
                else:
                    atomic_json(marker, value)
                with self.assertRaises((OSError, ValueError)):
                    self.f.trainer.execution_constraints(s)
        self.assertEqual(self.f.commands, [])

    def test_resume_inherits_explicit_floor_and_cannot_lower_it(self):
        s = self.f.checkpoint(self.launch())
        self.f.commands.clear()
        self.disk(60)
        code, reply = self.f.post("jobs/" + s["id"] + "/resume",
                                {"checkpoint_sha256": s["checkpoint"]["sha256"]})
        self.assertEqual(code, 202)
        child = reply["request"]["result"]
        self.assertEqual(child["resume_of"], s["id"])
        self.assertEqual(child["checkpoint"], s["checkpoint"])
        self.assertEqual(child["phase"], "admission-wait")
        self.assertEqual(child["api_intent"]["execution_constraints"], policy())
        for lower in (50, 69):
            with self.subTest(lower=lower):
                code, reply = self.f.post("jobs/" + s["id"] + "/resume",
                    {"checkpoint_sha256": s["checkpoint"]["sha256"], "execution_constraints": policy(lower)})
                self.assertEqual(code, 422, reply)
                self.assertFalse(reply["request"]["outcome_unknown"])
        self.assertEqual(self.f.commands, [])

    def test_missing_whole_admission_cannot_reenter_legacy_worker_path(self):
        self.disk(60)
        s = self.launch()
        del s["admission"]
        job = self.f.trainer.job(s["id"])
        atomic_json(job / "status.json", s)
        with self.assertRaisesRegex(ValueError, "Missing or downgraded"):
            with self.f.trainer._worker_fence(s, job):
                self.fail("A lost v2 policy must not reach dispatch")
        self.assertEqual(self.f.commands, [])

    def test_lost_ack_recovery_does_not_accept_changed_policy_as_matching_admission(self):
        self.disk(60)
        s = self.launch()
        intent = s["api_intent"]
        record = {"id": intent["request_id"], "dispatch_intent": intent}
        self.assertEqual(self.f.api._dispatch_receipt(record)["state"], "matched")
        s["admission"]["execution_constraints"] = policy(50)
        atomic_json(self.f.trainer.job(s["id"]) / "status.json", s)
        self.assertNotEqual(self.f.api._dispatch_receipt(record)["state"], "matched")
        self.assertEqual(self.f.commands, [])

    def test_same_cycle_attempt_cannot_reconcile_with_a_different_policy(self):
        self.disk(60)
        s = self.f.trainer.launch(self.f.workflow["id"], cycle="fixture-cycle",
            attempt="c" * 32, cutoff=self.f.now + 3600, constraints=policy())
        identical = self.f.trainer.launch(self.f.workflow["id"], cycle="fixture-cycle",
            attempt="c" * 32, cutoff=self.f.now + 3600, constraints=policy())
        self.assertEqual(identical, s)
        for changed in (None, policy(50), policy(80)):
            with self.subTest(changed=changed), self.assertRaisesRegex(ValueError, "constraints conflict"):
                self.f.trainer.launch(self.f.workflow["id"], cycle="fixture-cycle",
                    attempt="c" * 32, cutoff=self.f.now + 3600, constraints=changed)
        self.assertEqual(self.f.commands, [])

    def test_legacy_resume_can_explicitly_select_a_stricter_new_policy(self):
        s = self.f.checkpoint(self.launch(None))
        self.f.commands.clear()
        self.disk(60)
        _, reply = self.f.post("jobs/" + s["id"] + "/resume",
            {"checkpoint_sha256": s["checkpoint"]["sha256"], "execution_constraints": policy()})
        child = reply["request"]["result"]
        self.assertEqual(child["phase"], "admission-wait")
        self.assertEqual(self.f.trainer.execution_constraints(child), policy())
        self.assertIsNone(self.f.trainer.execution_constraints(s))
        self.assertEqual(self.f.commands, [])

    def test_stop_cancel_and_status_projection_preserve_v2_queue_semantics(self):
        self.disk(60)
        s = self.launch()
        actual = self.f.get("status")
        row = next(row for row in actual["jobs"] if row["id"] == s["id"])
        self.assertEqual(row["phase"], "admission-wait")
        self.f.post("jobs/" + s["id"] + "/cancel")
        self.assertEqual(self.read(s)["phase"], "paused")
        self.disk(100)
        self.due(s)
        jobs.TrainingJobs(self.f.state).advance_admissions()
        self.assertEqual(self.f.commands, [])

    def test_final_worker_admission_rechecks_floor_without_losing_queue(self):
        s = self.launch()
        self.f.commands.clear()
        self.disk(71, -1)
        with mock.patch.object(self.f.trainer, "_start_worker") as start:
            result = self.f.trainer._supervise_claimed(s["id"])
        start.assert_not_called()
        self.assertEqual(result["id"], s["id"])
        self.assertEqual(result["phase"], "admission-wait")
        self.assertEqual(result["reason"], "storage-floor")
        self.assertNotIn("ended_epoch", result)
        self.assertIsNone(result["worker_pid"])
        self.assertEqual(self.f.commands, [])

    def test_actual_supervisor_loop_revokes_permit_at_selected_storage_floor(self):
        s = self.launch()
        self.f.commands.clear()
        job = self.f.trainer.job(s["id"])
        progress = job / "output/progress.json"
        cp = self.f.checkpoint(s)["checkpoint"]
        s["checkpoint"], s["steps"] = cp, cp["steps"]
        atomic_json(job / "status.json", s)
        atomic_json(progress, {"job": s["id"], "pid": 123, "steps": cp["steps"],
                               "training_started": True, "phase": "running"})
        observations = []
        live = {"SubState": "running", "ActiveState": "active", "MainPID": "123",
                "ControlGroup": "/fixture-only", "ExecMainPID": "123"}
        dead = {**live, "SubState": "dead", "ActiveState": "inactive", "MainPID": "0",
                "ExecMainStatus": "75"}

        def asleep(_):
            observations.append(jobs.json_file(job / "control.json"))
            atomic_json(progress, {"job": s["id"], "pid": 123, "steps": cp["steps"],
                                   "training_started": True, "phase": "paused"})

        samples = [{**self.f.host.return_value, "available_disk_bytes": 71 * jobs.GiB},
                   {**self.f.host.return_value, "available_disk_bytes": 71 * jobs.GiB - 1}]
        with (mock.patch.object(self.f.trainer, "_start_worker", return_value=(123, self.f.now)),
              mock.patch.object(jobs, "unit_props", side_effect=[live, dead, dead]),
              mock.patch.object(jobs, "host_sample", side_effect=samples),
              mock.patch.object(jobs, "group_counters", return_value={"pids": {123}, "memory_bytes": 1,
                               "cgroup_oom_kills": 0, "cpu_usec": 0}),
              mock.patch.object(jobs, "register_timer", return_value={"fixture": True}),
              mock.patch.object(jobs.time, "sleep", side_effect=asleep)):
            result = self.f.trainer._supervise_claimed(s["id"])
        self.assertEqual(result["phase"], "paused", result)
        self.assertEqual(result["reason"], "storage-floor")
        self.assertEqual(result["checkpoint"], cp)
        self.assertEqual(result["resources"]["retained_disk_floor_bytes"], 70 * jobs.GiB)
        self.assertEqual(len(observations), 1)
        self.assertEqual(observations[0]["action"], "checkpoint-and-exit")
        self.assertEqual(observations[0]["permit_until_monotonic"], 0)

    def test_cycle_v2_retains_exact_plan_and_dispatches_policy_after_recreation(self):
        d, ref = self.f.create_cycle(schema=cycles.CONSTRAINED_SCHEMA, execution_constraints=policy())
        owner = self.f.cycle(d["id"])
        self.assertEqual(owner.execution_constraints(d), policy())
        self.assertEqual(d["plan_sha256"], ref["sha256"])
        d["phase"] = "launch"
        d["active"] = {"attempt": "d" * 32, "parent": None, "window_owner": "fixture-window"}
        owner.save(d)
        owner = self.f.cycle(d["id"])
        owner.api = lambda *_: {"owner": "fixture-window", "phase": "held", "release_valid": True}
        self.disk(60)
        observed = owner.tick()
        self.assertEqual(observed["phase"], "training", observed.get("last_error"))
        attempt = jobs.json_file(self.f.trainer.job("d" * 32) / "status.json")
        self.assertEqual(attempt["phase"], "admission-wait")
        self.assertEqual(self.f.trainer.execution_constraints(attempt), policy())
        self.assertEqual(self.f.commands, [])

    def test_api_reads_and_cancels_actual_v2_cycle_without_losing_policy(self):
        d, _ = self.f.create_cycle(schema=cycles.CONSTRAINED_SCHEMA, execution_constraints=policy())
        observed = self.f.get("cycles/" + d["id"])
        self.assertEqual(observed["schema"], cycles.CONSTRAINED_SCHEMA)
        self.assertEqual(observed["plan"]["execution_constraints"], policy())
        code, reply = self.f.post("cycles/" + d["id"] + "/cancel")
        self.assertEqual(code, 202, reply)
        owner = self.f.cycle(d["id"])
        paused = owner.tick()
        self.assertEqual(paused["phase"], "paused")
        self.assertEqual(owner.execution_constraints(paused), policy())
        self.assertEqual(self.f.commands, [])

    def test_cycle_unknown_missing_or_legacy_mislabelled_policy_refuses_creation(self):
        for schema, selected in ((cycles.SCHEMA, policy()), (cycles.CONSTRAINED_SCHEMA, None),
                                 (cycles.CONSTRAINED_SCHEMA, {**policy(), "new": 1})):
            with self.subTest(schema=schema, policy=selected), self.assertRaises(ValueError):
                cycles.plan_constraints({"schema": schema, "execution_constraints": selected})

    def test_changed_or_missing_cycle_policy_blocks_without_starting(self):
        for mutation in ("changed", "missing", "downgraded", "missing-marker"):
            with self.subTest(mutation=mutation):
                d, _ = self.f.create_cycle(id="fixture-" + mutation, schema=cycles.CONSTRAINED_SCHEMA,
                                           execution_constraints=policy())
                owner = self.f.cycle(d["id"])
                if mutation == "changed":
                    d["plan"]["execution_constraints"] = policy(50)
                elif mutation == "missing":
                    del d["plan"]["execution_constraints"]
                elif mutation == "downgraded":
                    d["plan"]["schema"] = cycles.SCHEMA
                    del d["plan"]["execution_constraints"]
                    del d["execution_record_sha256"]
                else:
                    (owner.root / "execution-constraints.json").unlink()
                owner.save(d)
                observed = owner.tick()
                self.assertIn("last_error", observed)
        self.assertEqual(self.f.commands, [])

    def test_cycle_cannot_adopt_legacy_lower_floor_attempt(self):
        d, _ = self.f.create_cycle(schema=cycles.CONSTRAINED_SCHEMA, execution_constraints=policy(),
                                   first_window_owner="fixture-window")
        cutoff = cycles.deadline(d["plan"]["deadline"])
        legacy = self.f.trainer.launch(self.f.workflow["id"], cutoff=cutoff)
        owner = self.f.cycle(d["id"])
        d.update(phase="plan", baseline={"verified": "fixture-only"})
        owner.save(d)
        owner.api = lambda *_: {"owner": "fixture-window", "phase": "held", "release_valid": True,
                                "models": [{"id": "fixture-mentor"}]}
        with self.assertRaisesRegex(ValueError, "retained disk floor"):
            owner.adopt(legacy["id"], "fixture-window")
        self.assertFalse((self.f.trainer.job(legacy["id"]) / "cycle-owner.json").exists())

    def test_cycle_evidence_publication_uses_retained_floor(self):
        d, _ = self.f.create_cycle(schema=cycles.CONSTRAINED_SCHEMA, execution_constraints=policy())
        owner = self.f.cycle(d["id"])
        evidence = self.f.artifact(b"retained evidence; no training")
        size = Path(evidence["path"]).stat().st_size
        self.disk(70, size - 1)
        with self.assertRaisesRegex(ValueError, "Insufficient disk"):
            owner.preserve(evidence)
        self.assertFalse((owner.root / "artifacts" / evidence["sha256"]).exists())
        self.disk(70, size)
        kept = owner.preserve(evidence)
        self.assertEqual(jobs.digest(kept["path"]), evidence["sha256"])


class CheckpointFloorTests(unittest.TestCase):
    def test_existing_exact_checkpoint_needs_no_second_allocation_but_rechecks_bytes(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            work = root / "worker"
            (work / "checkpoints").mkdir(parents=True)
            candidate = work / "checkpoints/candidate"
            candidate.write_bytes(b"software checkpoint only")
            receipt = {"path": "candidate", "sha256": jobs.digest(candidate), "steps": 3}
            store = root / "supervisor"
            store.mkdir()
            target = store / receipt["sha256"]
            target.write_bytes(candidate.read_bytes())
            with mock.patch.object(jobs, "host_sample", side_effect=AssertionError("No new bytes are copied")):
                observed = jobs.checkpoint(work, receipt, 1024, store, constraints=policy())
                self.assertEqual(observed["sha256"], receipt["sha256"])
                target.write_bytes(b"changed exact target")
                with self.assertRaises(ValueError):
                    jobs.checkpoint(work, receipt, 1024, store, constraints=policy())

    def test_existing_checkpoint_alias_is_not_a_supervisor_owned_resume_point(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            work = root / "worker"
            (work / "checkpoints").mkdir(parents=True)
            candidate = work / "checkpoints/candidate"
            candidate.write_bytes(b"software checkpoint only")
            receipt = {"path": "candidate", "sha256": jobs.digest(candidate), "steps": 3}
            store = root / "supervisor"
            store.mkdir()
            target = store / receipt["sha256"]
            for alias in ("symbolic", "hard"):
                with self.subTest(alias=alias):
                    if alias == "symbolic":
                        target.symlink_to(candidate)
                    else:
                        os.link(candidate, target)
                    with self.assertRaises((ValueError, OSError)):
                        jobs.checkpoint(work, receipt, 1024, store, constraints=policy())
                    target.unlink()

    def test_checkpoint_copy_observes_exact_selected_floor_and_bytes(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            work = root / "worker"
            (work / "checkpoints").mkdir(parents=True)
            candidate = work / "checkpoints/candidate"
            candidate.write_bytes(b"software checkpoint only")
            size = candidate.stat().st_size
            receipt = {"path": "candidate", "sha256": jobs.digest(candidate), "steps": 0}
            store = root / "supervisor"
            with mock.patch.object(jobs, "host_sample", return_value={"available_disk_bytes": 70 * jobs.GiB + size - 1}):
                with self.assertRaisesRegex(ValueError, "disk floor"):
                    jobs.checkpoint(work, receipt, 1024, store, constraints=policy())
            self.assertFalse((store / receipt["sha256"]).exists())
            with mock.patch.object(jobs, "host_sample", side_effect=[
                    {"available_disk_bytes": 70 * jobs.GiB + size}, {"available_disk_bytes": 70 * jobs.GiB}]):
                result = jobs.checkpoint(work, receipt, 1024, store, constraints=policy())
            self.assertEqual(Path(result["path"]).read_bytes(), candidate.read_bytes())
            self.assertEqual(result["steps"], 0)

    def test_post_copy_pressure_is_truthful_and_preserves_partial_evidence(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            work = root / "worker"
            (work / "checkpoints").mkdir(parents=True)
            candidate = work / "checkpoints/candidate"
            candidate.write_bytes(b"software checkpoint only")
            size = candidate.stat().st_size
            receipt = {"path": "candidate", "sha256": jobs.digest(candidate), "steps": 3}
            store = root / "supervisor"
            with mock.patch.object(jobs, "host_sample", side_effect=[
                    {"available_disk_bytes": 70 * jobs.GiB + size}, {"available_disk_bytes": 70 * jobs.GiB - 1}]):
                with self.assertRaisesRegex(ValueError, "copied but"):
                    jobs.checkpoint(work, receipt, 1024, store, constraints=policy())
            self.assertEqual(jobs.digest(store / receipt["sha256"]), receipt["sha256"])


if __name__ == "__main__":
    unittest.main()
