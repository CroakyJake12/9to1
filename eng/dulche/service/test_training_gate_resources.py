"""Mocked CPU gate lifecycles; no native evaluator, model, GPU or systemd launch."""
import os
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from engine_profiles import atomic_json
from state import State
import training_jobs as jobs
import training_cycle as cycles
import training_gate_resources as resources
import test_training_cycle as fixtures


class Window:
    def __init__(self):
        self.current = {"phase": "idle", "owner": None, "models": []}
        self.history = {}
        self.calls = []
        self.mentor = {"state": "loaded"}
    def __call__(self, path, body=None):
        self.calls.append((path, body))
        if path == "models/mentor":
            return dict(self.mentor)
        if path == "models/mentor/load":
            self.mentor = {"state": "loading"}
            return self.mentor
        if path.startswith("resources/training-window?owner="):
            return self.history.get(path.split("=", 1)[1], {"phase": "idle", "owner": None, "models": []})
        if path == "resources/training-window/acquire":
            prior = self.history.get(body["owner"])
            if prior:
                return prior
            self.current = {"phase": "held", "owner": body["owner"], "release_valid": True,
                            "models": [{"id": mid, "prior_state": "loaded",
                                        "release": {"release_verified": True}} for mid in body["models"]]}
            self.history[body["owner"]] = self.current
        elif path == "resources/training-window/release":
            self.current = {**self.history[body["owner"]], "phase": "restored"}
            self.history[body["owner"]] = self.current
        elif path != "resources/training-window":
            raise AssertionError(path)
        return dict(self.current)


class CpuGateTests(unittest.TestCase):
    def setUp(self):
        fixtures.CycleTests.setUp(self)
        self.window = Window()
        self.m.api = self.window
        self.calls = []
        self.live = "inactive"
        self.substate = "dead"
        self.stop_succeeds = True
        self.m.unit = lambda _: self.live
        self.identity = {"pid": 4242, "starttime_ticks": 500}
        self.process_live = False
        self.cgroup_populated = False
        self.cgroup_identity = {"device": 1, "inode": 2}
        self.props_override = {}
        worker = self.root / "gate-worker"
        worker.write_text("#!/bin/sh\nexit 99\n")
        worker.chmod(0o700)
        d = jobs.json_file(self.m.file)
        d["plan"].update(gate_resource_mode=resources.MODE, heldout_pending=True,
                         gate_executable={"path": str(worker), "sha256": jobs.digest(worker)})
        d["gate_timeout"] = 20
        self.m.save(d)
        self.trainer.w["limits"].update(ram_mib=16, min_free_ram_mib=16,
                                        checkpoint_reserve_bytes=1024)
        for patcher in [
            mock.patch.object(jobs, "host_sample", return_value={
                "available_disk_bytes": 100*jobs.GiB, "available_ram_bytes": 100*jobs.GiB}),
            mock.patch.object(jobs, "run", side_effect=self.fake_run),
            mock.patch.object(resources, "unit_properties", side_effect=self.props),
            mock.patch.object(resources, "process_identity", side_effect=self.process_identity),
            mock.patch.object(resources, "cgroup_state", side_effect=self.cgroup_state),
            mock.patch.object(resources, "_proc_ticks", side_effect=self.proc_ticks),
        ]:
            patcher.start()
            self.addCleanup(patcher.stop)

    tick = fixtures.CycleTests.tick

    def fake_run(self, args, **kwargs):
        self.calls.append(list(args))
        if args[0] == "systemd-run":
            self.live, self.substate = "active", "running"
            self.process_live = self.cgroup_populated = True
        elif args[:3] == ["systemctl", "--user", "stop"]:
            if self.stop_succeeds:
                self.live, self.substate = "inactive", "dead"
                self.process_live = self.cgroup_populated = False
        else:
            raise AssertionError(args)
        return None

    def props(self, unit):
        return {"MainPID": "4242" if self.process_live and self.substate != "exited" else "0",
                "ExecMainPID": "4242", "ActiveState": self.live, "SubState": self.substate,
                "ControlGroup": "/user.slice/" + unit, "LoadState": "loaded",
                "InvocationID": "a"*32, "ExecMainStartTimestampMonotonic": "100",
                **self.props_override}

    def process_identity(self, unit, props):
        return {**resources.unit_identity(unit, props), **self.identity,
                "cgroup_identity": self.cgroup_identity}

    def cgroup_state(self, group, expected=None):
        if expected is not None and expected != self.cgroup_identity:
            raise ValueError("Evaluation cgroup identity changed")
        return {"exists": True, "identity": self.cgroup_identity, "empty": not self.cgroup_populated}

    def proc_ticks(self, pid):
        if not self.process_live:
            raise FileNotFoundError()
        return self.identity["starttime_ticks"]

    def folder(self):
        return self.m.stage_dir(jobs.json_file(self.m.file))

    def receipt(self, **changes):
        gate = jobs.json_file(self.folder()/"request.json")
        evidence = fixtures.artifact(self.root/"eval-evidence", b"mocked measured CPU receipt")
        context = fixtures.artifact(self.root/"eval-context", b"mocked mentor context")
        value = {k: gate[k] for k in ("cycle", "request_id", "stage", "benchmark_id", "benchmark_sha256")}
        value.update(score=.5, checks={"behavior": None, "regression": None},
                     checkpoint_sha256=(gate.get("checkpoint") or {}).get("sha256"),
                     evidence=evidence, mentor_context=context, decision="continue",
                     mentor_review_performed=False, decision_source="declared source-specific measured policy",
                     promotion_policy="manual", execution={"pid": 4242, "starttime_ticks": 500,
                                                    "process_stop_verified": False})
        value.update(changes)
        atomic_json(self.folder()/"receipt.json", value)
        return value

    def journal(self):
        return jobs.json_file(self.folder()/"resources.json")

    def starts(self):
        return [call for call in self.calls if call[0] == "systemd-run"]

    def test_release_evaluate_settle_restore_then_consume_with_truthful_scope(self):
        self.tick("baseline")
        self.assertEqual(len(self.starts()), 1)
        self.assertFalse(any(path.endswith("/load") for path, _ in self.window.calls))
        self.receipt()
        d = self.tick("plan")
        self.assertEqual(self.live, "inactive")
        self.assertEqual(self.window.current["phase"], "restored")
        self.assertIs(d["baseline"]["mentor_review_performed"], False)
        self.assertEqual(d["baseline"]["promotion_policy"], "manual")
        self.assertIn("resource_settlement", d["baseline"])
        self.assertIn("Measured baseline", d["reason"])
        self.assertEqual(len(self.starts()), 1)

    def delayed_restoration(self, pending_polls=2):
        release_calls = []

        def api(path, body=None):
            value = self.window(path, body)
            if path.endswith("/release"):
                release_calls.append(body)
                if len(release_calls) <= pending_polls:
                    self.window.current["phase"] = "restoring"
                    self.window.history[body["owner"]] = self.window.current
                    return dict(self.window.current)
            return value

        self.m.api = api
        return release_calls

    def test_restoration_spanning_polls_is_not_an_inference_priority_failure(self):
        self.tick("baseline")
        self.receipt()
        releases = self.delayed_restoration()
        resources_path = self.folder() / "resources.json"
        for _ in range(2):
            d = self.tick("baseline")
            self.assertNotIn("baseline", d)
            self.assertEqual(self.journal()["phase"], "restoring")
            self.assertTrue(self.journal()["process_stop_verified"])
            self.assertNotIn("stop_reason", self.journal())
            self.assertNotIn("last_window_loss", self.journal())
        self.tick("plan")
        self.assertEqual(len(releases), 3)
        self.assertEqual(len(self.starts()), 1)
        self.assertEqual(jobs.json_file(resources_path)["phase"], "restored")

    def test_missing_receipt_retains_failure_after_asynchronous_restoration(self):
        self.tick("baseline")
        self.substate = "exited"
        self.delayed_restoration(pending_polls=1)
        self.tick("baseline")
        self.assertTrue(self.journal()["process_stop_verified"])
        d = self.tick("baseline")
        self.assertEqual(self.journal()["phase"], "restored")
        self.assertNotIn("stop_reason", self.journal())
        self.assertNotIn("baseline", d)
        self.assertIn("without a qualified receipt", d["last_error"])

    def test_live_window_loss_retains_bounded_observation_and_stops_worker(self):
        self.tick("baseline")
        self.window.current.update(broker_inference_waiting=True, error="x"*3000,
                                   unrelated_private_field="must not be copied")
        self.tick("baseline")
        record = self.journal()
        self.assertEqual(record["stop_reason"], "resource-window-or-inference-priority")
        self.assertEqual(record["last_window_loss"]["stage"], "running")
        self.assertEqual(record["last_window_loss"]["phase"], "held")
        self.assertTrue(record["last_window_loss"]["broker_inference_waiting"])
        self.assertEqual(record["last_window_loss"]["models"], ["mentor"])
        self.assertEqual(len(record["last_window_loss"]["error"]), 500)
        self.assertNotIn("unrelated_private_field", record["last_window_loss"])
        self.assertEqual(self.live, "inactive")
        self.assertEqual(self.window.current["phase"], "restored")

    def test_restoration_rechecks_settled_invocation_before_consuming_receipt(self):
        self.tick("baseline")
        self.receipt()
        releases = self.delayed_restoration()
        self.tick("baseline")
        self.props_override.update(InvocationID="b"*32)
        d = self.tick("baseline")
        self.assertIn("identity changed", d["last_error"])
        self.assertNotIn("baseline", d)
        self.assertEqual(len(releases), 1)
        self.assertEqual(self.journal()["phase"], "restoring")

    def test_initially_unloaded_mentor_waits_without_window_or_explicit_load(self):
        self.window.mentor = {"state": "unloaded"}
        d = self.tick("baseline")
        self.assertEqual(self.journal()["phase"], "waiting-for-mentor")
        self.assertIn("Waiting for mentor readiness", d["reason"])
        self.assertEqual(self.starts(), [])
        self.assertFalse(any(path.endswith("/acquire") or path.endswith("/load")
                             for path, _ in self.window.calls))
        request = jobs.json_file(self.folder()/"request.json")
        self.now += 2
        self.window.mentor = {"state": "loaded"}
        self.tick("baseline")
        self.assertEqual(len(self.starts()), 1)
        self.assertEqual(jobs.json_file(self.folder()/"request.json"), request)

    def test_waiting_for_initial_mentor_honors_fixed_cutoff_without_dispatch(self):
        self.window.mentor = {"state": "unloaded"}
        self.tick("baseline")
        gate = jobs.json_file(self.folder()/"request.json")
        self.now = gate["evaluation_deadline_epoch"]
        self.window.mentor = {"state": "loaded"}
        self.tick("baseline")
        self.assertEqual(self.starts(), [])
        self.assertEqual(self.journal()["phase"], "restored")
        self.assertEqual(self.journal()["stop_reason"], "evaluation-deadline")
        self.assertFalse(any(path.endswith("/acquire") or path.endswith("/load")
                             for path, _ in self.window.calls))

    def test_stop_during_restoration_prevents_load_or_receipt_consumption(self):
        self.tick("baseline")
        self.receipt()
        state = State(self.root)
        self.addCleanup(state.db.close)
        def stopped_release(path, body=None):
            value = self.window(path, body)
            if path.endswith("/release"):
                state.set("stop_generation", 1)
                self.window.mentor = {"state": "unloaded"}
            return value
        self.m.api = stopped_release
        d = self.tick("baseline")
        self.assertEqual(self.window.current["phase"], "restored")
        self.assertTrue(self.journal()["process_stop_verified"])
        self.assertNotIn("baseline", d)
        self.assertFalse(any(path.endswith("/load") for path, _ in self.window.calls))
        self.tick("paused")
        # Only explicit Cycle Resume adopts the new Stop generation. It may
        # consume the already qualified result once the mentor is truly ready.
        self.m.control("resume")
        self.window.mentor = {"state": "loaded"}
        self.m.api = self.window
        self.tick("baseline")
        self.tick("plan")
        self.assertEqual(len(self.starts()), 1)

    def test_skipped_mentor_restoration_does_not_send_explicit_load(self):
        self.tick("baseline")
        self.receipt()
        self.window.mentor = {"state": "unloaded"}
        d = self.tick("baseline")
        self.assertEqual(self.window.current["phase"], "restored")
        self.assertIn("Waiting for mentor readiness after", d["reason"])
        self.assertFalse(any(path.endswith("/load") for path, _ in self.window.calls))
        self.window.mentor = {"state": "loaded"}
        self.tick("plan")

    def test_stop_after_receipt_validation_fences_final_publication(self):
        self.tick("baseline")
        self.receipt()
        state = State(self.root)
        self.addCleanup(state.db.close)
        original = self.m.check_receipt
        def stop_after_validation(*args):
            result = original(*args)
            state.set("stop_generation", 1)
            return result
        with mock.patch.object(self.m, "check_receipt", side_effect=stop_after_validation):
            d = self.tick("baseline")
        self.assertNotIn("baseline", d)
        self.assertEqual(self.window.current["phase"], "restored")
        self.tick("paused")

    def test_cpu_sandbox_and_registered_budgets_are_present(self):
        self.tick("baseline")
        args = self.starts()[0]
        for setting in ("RemainAfterExit=yes", "MemoryMax=16M", "MemorySwapMax=0",
                        "NoNewPrivileges=yes", "ProtectSystem=strict", "ProtectControlGroups=yes", "KillMode=control-group"):
            self.assertIn(setting, args)
        self.assertIn("--setenv=CUDA_VISIBLE_DEVICES=", args)
        self.assertTrue(any(x.startswith("InaccessiblePaths=") and "/dev/kfd" in x for x in args))
        self.assertTrue(any(x.startswith("ReadWritePaths=") for x in args))

    def test_request_cutoff_and_window_identity_survive_driver_restart(self):
        self.tick("baseline")
        request = jobs.json_file(self.folder()/"request.json")
        self.now += 5
        restarted = cycles.Cycle(self.root, "fixture", trainer=self.trainer, api=self.window,
                                 clock=lambda: self.now, unit=lambda _: self.live)
        d = restarted.tick()
        self.assertEqual(d["phase"], "baseline")
        self.assertEqual(jobs.json_file(self.folder()/"request.json"), request)
        self.assertEqual(len(self.starts()), 1)

    def test_pause_stops_gate_before_window_restore_and_never_consumes(self):
        self.tick("baseline")
        self.stop_succeeds = False
        self.m.control("pause")
        self.tick("baseline")
        self.assertEqual(self.window.current["phase"], "held")
        self.stop_succeeds = True
        self.tick("paused")
        self.assertEqual(self.window.current["phase"], "restored")
        self.assertEqual(len(self.starts()), 1)

    def test_stop_generation_change_settles_gate_without_automatic_restart(self):
        self.tick("baseline")
        state = State(self.root)
        self.addCleanup(state.db.close)
        state.set("stop_generation", 1)
        self.tick("paused")
        self.assertEqual(self.live, "inactive")
        self.assertEqual(self.window.current["phase"], "restored")
        self.assertEqual(len(self.starts()), 1)

    def test_evaluation_cutoff_stops_before_training_deadline(self):
        self.tick("baseline")
        request = jobs.json_file(self.folder()/"request.json")
        self.now = request["evaluation_deadline_epoch"]
        d = self.tick("baseline")
        self.assertEqual(self.window.current["phase"], "restored")
        self.assertEqual(self.live, "inactive")
        self.assertEqual(len(self.starts()), 1)
        self.assertNotEqual(d["phase"], "plan")

    def test_expired_evaluator_remains_diagnosable_after_driver_restart(self):
        self.tick("baseline")
        request = jobs.json_file(self.folder()/"request.json")
        self.now = request["evaluation_deadline_epoch"]
        d = self.tick("baseline")
        self.assertIn("time limit", d["last_error"])
        self.assertTrue(self.journal()["process_stop_verified"])
        calls = list(self.window.calls)
        restarted = cycles.Cycle(self.root, "fixture", trainer=self.trainer, api=self.window,
                                 clock=lambda: self.now, unit=lambda _: self.live)
        repeated = restarted.tick()
        self.assertEqual(repeated["last_error"], d["last_error"])
        self.assertEqual(self.window.calls, calls)
        self.assertEqual(len(self.starts()), 1)
        self.assertNotIn("baseline", repeated)
        self.assertEqual(jobs.json_file(self.folder()/"request.json"), request)

    def test_deadline_failure_waits_for_child_drain_and_async_mentor_restore(self):
        self.tick("baseline")
        self.now = jobs.json_file(self.folder()/"request.json")["evaluation_deadline_epoch"]
        self.stop_succeeds = False
        d = self.tick("baseline")
        self.assertNotIn("last_error", d)
        self.assertEqual(self.window.current["phase"], "held")
        self.stop_succeeds = True
        self.delayed_restoration(pending_polls=1)
        d = self.tick("baseline")
        self.assertNotIn("last_error", d)
        self.assertEqual(self.journal()["phase"], "restoring")
        d = self.tick("baseline")
        self.assertEqual(self.journal()["phase"], "restored")
        self.assertIn("time limit", d["last_error"])
        self.assertTrue(self.journal()["process_stop_verified"])
        self.m.control("pause")
        self.tick("paused")
        self.assertEqual(len(self.starts()), 1)

    def test_manual_mentor_suspension_prevents_automatic_load_or_consumption(self):
        self.tick("baseline")
        self.receipt()
        self.window.mentor = {"state": "unloaded", "manual_suspended": True}
        d = self.tick("baseline")
        self.assertIn("manually suspended", d["last_error"])
        self.assertEqual(self.window.current["phase"], "restored")
        self.assertFalse(any(path.endswith("/load") for path, _ in self.window.calls))

    def test_receipt_pid_mismatch_is_not_qualified_and_retains_evidence(self):
        self.tick("baseline")
        self.receipt(execution={"pid": 999, "starttime_ticks": 500, "process_stop_verified": False})
        d = self.tick("baseline")
        self.assertIn("process identity", d["last_error"])
        self.assertFalse(self.journal()["receipt_verified"])
        self.assertEqual(self.window.current["phase"], "restored")
        self.assertTrue((self.folder()/"receipt.json").exists())

    def test_unqualified_process_receipt_can_be_archived_for_explicit_retry(self):
        self.tick("baseline")
        old_folder = self.folder()
        self.receipt(execution={"pid": 999, "starttime_ticks": 500, "process_stop_verified": False})
        self.tick("baseline")
        result = self.m.retry_gate()
        self.assertTrue(result["new_request_required"])
        self.assertFalse(old_folder.exists())
        self.tick("baseline")
        self.assertEqual(len(self.starts()), 2)

    def test_runtime_process_identity_change_does_not_stop_unknown_process(self):
        self.tick("baseline")
        self.identity["starttime_ticks"] += 1
        d = self.tick("baseline")
        self.assertIn("identity changed", d["last_error"])
        self.assertFalse(any(call[0] == "systemctl" for call in self.calls))
        self.assertEqual(self.window.current["phase"], "held")

    def test_exited_replacement_unit_is_neither_stopped_nor_consumed(self):
        self.tick("baseline")
        self.receipt()
        self.substate = "exited"
        self.props_override.update(MainPID="0", ExecMainPID="999",
                                   ExecMainStartTimestampMonotonic="999", InvocationID="b"*32)
        d = self.tick("baseline")
        self.assertIn("identity changed", d["last_error"])
        self.assertFalse(any(call[0] == "systemctl" for call in self.calls))
        self.assertFalse(self.journal().get("process_stop_verified", False))
        self.assertEqual(self.window.current["phase"], "held")

    def test_failed_unit_with_live_process_never_proves_settlement(self):
        self.tick("baseline")
        self.receipt()
        self.live = self.substate = "failed"
        self.stop_succeeds = False
        self.tick("baseline")
        self.assertTrue(self.process_live)
        self.assertFalse(self.journal().get("process_stop_verified", False))
        self.assertFalse(self.journal()["settlement_observation"]["verified"])
        self.assertEqual(self.window.current["phase"], "held")

    def test_main_exit_does_not_hide_descendants_in_failed_cgroup(self):
        self.tick("baseline")
        self.receipt()
        self.live = self.substate = "failed"
        self.process_live = False
        self.cgroup_populated = True
        self.stop_succeeds = False
        self.tick("baseline")
        self.assertTrue(self.journal()["settlement_observation"]["process_gone"])
        self.assertFalse(self.journal()["settlement_observation"]["cgroup_empty"])
        self.assertFalse(self.journal().get("process_stop_verified", False))
        self.assertEqual(self.window.current["phase"], "held")

    def test_exited_replaced_cgroup_is_not_stopped(self):
        self.tick("baseline")
        self.receipt()
        self.substate = "exited"
        self.process_live = False
        self.cgroup_identity = {"device": 1, "inode": 999}
        d = self.tick("baseline")
        self.assertIn("cgroup identity changed", d["last_error"])
        self.assertFalse(any(call[0] == "systemctl" for call in self.calls))
        self.assertEqual(self.window.current["phase"], "held")

    def test_settled_receipt_cannot_change_during_manual_mentor_wait(self):
        self.tick("baseline")
        self.receipt()
        self.window.mentor = {"state": "unloaded", "manual_suspended": True}
        self.tick("baseline")
        self.assertTrue(self.journal()["receipt_verified"])
        self.receipt(score=.9)
        self.window.mentor = {"state": "loaded"}
        d = self.tick("baseline")
        self.assertIn("Verified evaluation receipt changed", d["last_error"])
        self.assertNotIn("baseline", d)

    def test_stop_during_final_capacity_check_prevents_gate_dispatch(self):
        state = State(self.root)
        self.addCleanup(state.db.close)
        def stop_during_sample(_):
            state.set("stop_generation", 1)
            return {"available_disk_bytes": 100*jobs.GiB, "available_ram_bytes": 100*jobs.GiB}
        with mock.patch.object(jobs, "host_sample", side_effect=stop_during_sample):
            self.tick("baseline")
        self.assertEqual(self.starts(), [])
        self.tick("paused")
        self.assertEqual(self.window.current["phase"], "restored")

    def test_lost_ack_does_not_redispatch_same_gate(self):
        original = self.fake_run
        def lost(args, **kwargs):
            result = original(args, **kwargs)
            if args[0] == "systemd-run":
                raise RuntimeError("fixture acknowledgement lost")
            return result
        with mock.patch.object(jobs, "run", side_effect=lost):
            self.tick("baseline")
        self.tick("baseline")
        self.assertEqual(len(self.starts()), 1)
        self.assertEqual(self.window.current["phase"], "held")

    def test_missing_receipt_settles_and_explicit_retry_creates_new_request(self):
        self.tick("baseline")
        old_folder = self.folder()
        old = jobs.json_file(old_folder/"request.json")
        self.substate = "exited"
        self.tick("baseline")
        self.assertEqual(self.window.current["phase"], "restored")
        self.m.retry_gate()
        self.assertFalse(old_folder.exists())
        self.now += 2
        self.tick("baseline")
        new = jobs.json_file(self.folder()/"request.json")
        self.assertNotEqual(old["request_id"], new["request_id"])
        self.assertGreater(new["evaluation_deadline_epoch"], old["evaluation_deadline_epoch"])
        self.assertEqual(len(self.starts()), 2)
        self.assertTrue(old_folder.with_name(old_folder.name+"-attempt-"+old["request_id"]).exists())

    def test_final_request_binds_preserved_heldout_custody(self):
        d = jobs.json_file(self.m.file)
        d["phase"] = "final"
        custody = fixtures.artifact(self.root/"heldout-custody", b"mocked independent custody")
        benchmark = fixtures.artifact(self.root/"heldout-benchmark", b"mocked reserved split")
        d["heldout_reservation"] = {"receipt": custody, "benchmark_id": "sealed-final", "artifact": benchmark}
        self.m.save(d)
        gate = self.m.request(d)
        self.assertEqual(gate["heldout_custody"], custody)
        self.assertEqual(gate["benchmark_artifact"], benchmark)
        self.assertEqual(gate["evaluation_deadline_epoch"], self.now+d["gate_timeout"])


class ProcessIdentityTests(unittest.TestCase):
    def test_start_ticks_and_exact_unified_cgroup_are_bound(self):
        unit = "dulche-gate-" + "a"*32 + ".service"
        group = "/user.slice/app.slice/" + unit
        fields = ["S"] + ["0"]*18 + ["12345"]
        stat = "88 (fixture name) " + " ".join(fields)
        props = {"MainPID": "88", "ExecMainPID": "88", "InvocationID": "b"*32,
                 "ControlGroup": group, "ExecMainStartTimestampMonotonic": "456"}
        def read(path, *args, **kwargs):
            return stat if path.name == "stat" else "0::" + group
        cgroup = {"exists": True, "identity": {"device": 1, "inode": 2}, "empty": False}
        with mock.patch.object(Path, "read_text", autospec=True, side_effect=read), \
             mock.patch.object(resources, "cgroup_state", return_value=cgroup):
            value = resources.process_identity(unit, props)
        self.assertEqual((value["pid"], value["starttime_ticks"], value["cgroup"]), (88,12345,group))
        self.assertEqual(value["invocation_id"], "b"*32)
        self.assertEqual(value["cgroup_identity"], cgroup["identity"])
        with mock.patch.object(Path, "read_text", autospec=True,
                               side_effect=lambda p, *a, **k: stat if p.name == "stat" else "0::/user.slice/foreign.service"), \
             mock.patch.object(resources, "cgroup_state", return_value=cgroup):
            with self.assertRaisesRegex(ValueError, "identity differs"):
                resources.process_identity(unit, props)

    def test_cgroup_requires_recursive_population_and_exact_directory_identity(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            group = root / "user.slice" / "fixture.service"
            group.mkdir(parents=True)
            (group / "cgroup.events").write_text("populated 1\nfrozen 0\n")
            (group / "cgroup.procs").write_text("")
            real_open = os.open
            def redirected(path, *args, **kwargs):
                return real_open(root if path == "/sys/fs/cgroup" else path, *args, **kwargs)
            with mock.patch.object(resources.os, "open", side_effect=redirected):
                value = resources.cgroup_state("/user.slice/fixture.service")
                self.assertFalse(value["empty"])
                (group / "cgroup.events").write_text("populated 0\nfrozen 0\n")
                self.assertTrue(resources.cgroup_state("/user.slice/fixture.service", value["identity"])["empty"])
                with self.assertRaisesRegex(ValueError, "identity changed"):
                    resources.cgroup_state("/user.slice/fixture.service", {"device": 0, "inode": 0})
                (group / "cgroup.events").unlink()
                with self.assertRaises(FileNotFoundError):
                    resources.cgroup_state("/user.slice/fixture.service", value["identity"])
                (root / "user.slice" / "link.service").symlink_to(group, target_is_directory=True)
                with self.assertRaises(OSError):
                    resources.cgroup_state("/user.slice/link.service")
                self.assertFalse(resources.cgroup_state("/user.slice/absent.service")["exists"])

    def test_pid_reuse_only_proves_old_process_gone_if_owned_cgroup_is_empty(self):
        witness = {"exec_main_pid": 88, "cgroup": "/user.slice/fixture.service",
                   "cgroup_identity": {"device": 1, "inode": 2}}
        process = {"starttime_ticks": 500}
        with mock.patch.object(resources, "_proc_ticks", return_value=501), \
             mock.patch.object(resources, "cgroup_state", return_value={"empty": False}):
            self.assertFalse(resources.process_drained(witness, process)["verified"])
        with mock.patch.object(resources, "_proc_ticks", return_value=501), \
             mock.patch.object(resources, "cgroup_state", return_value={"empty": True}):
            self.assertTrue(resources.process_drained(witness, process)["verified"])

