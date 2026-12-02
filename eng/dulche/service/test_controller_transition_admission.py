"""Real controller/SQLite admission with fake engines; no model or GPU is used."""

import errno
import tempfile
import threading
import time
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from controller import Controller, RECOVERY_LIMIT, STARTUP_BUSY_LIMIT
from engines import EngineManager, GPU_RTX, GPU_V100
from state import Fault
from test_inference_lifecycle import LifecycleEngine
from test_service import Catalog, wait


class PlacementEngine(LifecycleEngine):
    """Physical placement metadata is real; model execution stays a CPU fixture."""

    physical_devices = staticmethod(EngineManager.physical_devices)

    def _spec(self, mid):
        if mid not in ("q", "reserved-rtx"):
            raise KeyError(mid)
        return {"id": mid, "gpu": GPU_V100 if mid == "q" else GPU_RTX}

    def models(self):
        return [{**super().models()[0], "gpu": GPU_V100,
                 "settings": {"context": 32768, **self.config}}]

    def validate_settings(self, mid, settings):
        if set(settings) - {"context", "gpu"} or settings.get("gpu", GPU_V100) not in (GPU_RTX, GPU_V100):
            raise ValueError("Invalid fixture placement")


class TransitionAdmissionTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="dulche-transition-start-")
        self.addCleanup(self.temp.cleanup)
        disk = patch("jobs.shutil.disk_usage", return_value=SimpleNamespace(free=100 * 2**30))
        disk.start()
        self.addCleanup(disk.stop)
        self.eng = LifecycleEngine()
        self.ctx = self.open_controller()
        self.request = {"kind": "chat", "model": "q", "steps": [{"type": "generate", "payload": {
            "messages": [{"role": "user", "content": "same durable objective"}]}}]}
        self.starts = 0

    def open_controller(self):
        return Controller(self.temp.name, self.eng, Catalog(), interval=1000, cooldown=0.02)

    def close_controller(self):
        if self.ctx is not None:
            self.ctx.close()
            self.ctx.state.db.close()
            self.ctx = None

    def tearDown(self):
        self.eng.load_gate.set()
        self.eng.release.set()
        self.close_controller()

    def reject_starts(self, error=None, *, once=False):
        actual = threading.Thread.start

        def start(thread):
            if getattr(getattr(thread, "_target", None), "__func__", None) is Controller._apply:
                self.starts += 1
                if not once or self.starts == 1:
                    raise error or RuntimeError("can't start new thread")
            return actual(thread)

        return patch("controller.threading.Thread.start", start)

    def waiting(self):
        return self.ctx.model("q").get("startup_wait")

    def due(self, *, recovery=False):
        with self.ctx.lock:
            if recovery:
                saved = self.ctx.state.get("recovery:q", {})
                saved["retry_at"] = 0
                self.ctx.state.set("recovery:q", saved)
            else:
                pref = self.ctx._prefs("q")
                pref["startup_wait"]["retry_at"] = 0
                self.ctx.state.set("model:q", pref)
            self.ctx.jobs.cv.notify_all()

    def assert_no_transition(self):
        with self.ctx.lock:
            self.assertNotIn("q", self.ctx.transitions)
            self.assertNotIn("q", self.ctx.transition_workers)

    def reserve_other_physical_device(self):
        self.close_controller()
        self.eng = PlacementEngine()
        self.ctx = self.open_controller()
        with self.ctx.lock:
            self.ctx.state.set("profiles:q", {
                "reserved": {"settings": {"gpu": GPU_RTX}},
                "disjoint": {"settings": {"gpu": GPU_V100}},
            })
            self.ctx.training_windows._save({
                "owner": "placement-fixture", "phase": "held", "direction": "releasing",
                "models": [{"id": "reserved-rtx", "physical_devices": ["rtx5080"],
                            "settings": {"gpu": GPU_RTX}}],
            })
            self.assertFalse(self.ctx.training_windows.reserved("q"))

    def test_explicit_profile_cannot_launch_on_reserved_physical_peer(self):
        self.reserve_other_physical_device()
        with self.assertRaisesRegex(Fault, "requested profile") as failure:
            self.ctx.change("q", "load", profile="reserved")
        self.assertEqual(409, failure.exception.status)
        self.assertEqual(0, self.eng.load_count)
        self.assert_no_transition()
        self.assertNotEqual("reserved", self.ctx._prefs("q").get("profile"))

    def test_explicit_disjoint_profile_can_launch_without_releasing_peer_window(self):
        self.reserve_other_physical_device()
        self.ctx.change("q", "load", profile="disjoint")
        wait(lambda: self.ctx.model("q")["state"] == "loaded")
        self.assertEqual(1, self.eng.load_count)
        self.assertEqual(GPU_V100, self.eng.config["gpu"])
        current = self.ctx.training_windows.current()
        self.assertEqual(("placement-fixture", "held"), (current["owner"], current["phase"]))

    def test_only_installed_serving_requests_signal_training_demand(self):
        with patch.object(self.ctx.training_windows, "reserved", return_value=True), \
                patch.object(self.ctx.training_windows, "current", return_value={"owner": "fixture-window"}), \
                patch.object(self.ctx.training_windows, "inference_waiter") as waiter:
            for admit in (self.ctx.admit, self.ctx.permit):
                with self.assertRaises(Fault) as failure:
                    admit("unknown-fixture")
                self.assertEqual(404, failure.exception.status)
            waiter.assert_not_called()
            with patch.object(self.ctx, "model", return_value={"serving_supported": False}):
                for admit in (self.ctx.admit, self.ctx.permit):
                    with self.assertRaises(Fault) as failure:
                        admit("q")
                    self.assertEqual(422, failure.exception.status)
            waiter.assert_not_called()
            for admit in (self.ctx.admit, self.ctx.permit):
                with self.assertRaises(Fault) as failure:
                    admit("q")
                self.assertEqual(409, failure.exception.status)
            self.assertEqual(2, waiter.call_count)

    def test_cold_thread_exhaustion_retains_the_same_queued_request_then_loads_once(self):
        with self.reject_starts(once=True):
            run = self.ctx.jobs.create(self.request, "same-objective")
            wait(self.waiting)
            with self.ctx.lock:
                saved = self.ctx.state.status(run, full=True)
                row = self.ctx.model("q")
                self.assertEqual("queued", saved["state"])
                self.assertEqual("waiting_for_resources", row["state"])
                self.assertGreater(row["startup_wait"]["retry_at"], time.time())
                self.assertFalse(row["last_operation"]["execution_admitted"])
                self.assertEqual("worker_start_rejected", row["last_operation"]["stage"])
                self.assertTrue(row["last_operation"]["retry"])
                self.assertEqual(0, self.eng.load_count)
                self.assert_no_transition()
            wait(lambda: self.ctx.state.status(run)["state"] == "completed")
        self.assertEqual(2, self.starts)
        self.assertEqual(1, self.eng.load_count)
        self.assertEqual(1, self.eng.generation_calls)
        self.assertEqual(saved["request"], self.ctx.state.status(run, full=True)["request"])
        self.assertEqual(run, self.ctx.jobs.create(self.request, "same-objective"))
        self.assertTrue(self.ctx.jobs.thread.is_alive())
        self.assertIsNone(self.waiting())

    def test_admission_budget_and_due_time_survive_restart_and_exhaustion_is_finite(self):
        with self.reject_starts(OSError(errno.EAGAIN, "fixture thread capacity")):
            self.assertFalse(self.ctx.prepare_model("q"))
            saved = self.waiting()
            self.close_controller()
            self.ctx = self.open_controller()
            self.assertEqual(saved, self.waiting())
            self.assertFalse(self.ctx.prepare_model("q"))
            self.assertEqual(1, self.starts)
            for _ in range(STARTUP_BUSY_LIMIT - 2):
                self.due()
                self.assertFalse(self.ctx.prepare_model("q"))
            self.due()
            with self.assertRaisesRegex(Fault, "worker could not start"):
                self.ctx.prepare_model("q")
            self.assertEqual(STARTUP_BUSY_LIMIT, self.starts)
            self.assertTrue(self.waiting()["exhausted"])
            for _ in range(3):
                with self.assertRaisesRegex(Fault, "explicitly retry Load"):
                    self.ctx.prepare_model("q")
            self.assert_no_transition()
            self.close_controller()
            self.ctx = self.open_controller()
            with self.assertRaisesRegex(Fault, "explicitly retry Load"):
                self.ctx.prepare_model("q")
        self.assertEqual(0, self.eng.load_count)
        self.ctx.change("q", "load")
        wait(lambda: self.ctx.model("q")["state"] == "loaded")
        self.assertEqual(1, self.eng.load_count)
        self.assertIsNone(self.waiting())

    def test_queued_objective_reopens_with_the_same_admission_and_unspent_wait(self):
        request = {**self.request, "kind": "agent", "objective": "resume this original objective",
                   "recovery": {"resume_on_restart": True, "max_retries": 3, "backoff_seconds": 0.05}}
        with self.reject_starts(once=True):
            run = self.ctx.jobs.create(request, "restart-objective")
            wait(self.waiting)
            with self.ctx.lock:
                pref = self.ctx._prefs("q")
                pref["startup_wait"]["retry_at"] = time.time() + 60
                self.ctx.state.set("model:q", pref)
                saved_wait = dict(pref["startup_wait"])
                saved_request = self.ctx.state.status(run, full=True)["request"]
            self.close_controller()
            self.ctx = self.open_controller()
            with self.ctx.lock:
                self.assertEqual("queued", self.ctx.state.status(run)["state"])
                self.assertEqual(saved_wait, self.waiting())
                self.assertEqual(saved_request, self.ctx.state.status(run, full=True)["request"])
                self.assertEqual(run, self.ctx.jobs.create(request, "restart-objective"))
                self.assertEqual(1, self.starts)
                self.assertEqual(0, self.eng.load_count)
            self.due()
            wait(lambda: self.ctx.state.status(run)["state"] == "completed")
        self.assertEqual(2, self.starts)
        self.assertEqual(1, self.eng.load_count)
        self.assertEqual(1, self.eng.generation_calls)

    def test_permission_failure_is_recorded_without_retry_or_a_loading_marker(self):
        with self.reject_starts(PermissionError(errno.EPERM, "fixture thread permission")):
            with self.assertRaisesRegex(Fault, "worker could not start") as failure:
                self.ctx.prepare_model("q")
            self.assertEqual(500, failure.exception.status)
            self.assert_no_transition()
            row = self.ctx.model("q")
            self.assertEqual("failed", row["state"])
            self.assertFalse(row["last_operation"]["retry"])
            self.assertFalse(row["last_operation"]["execution_admitted"])
            for _ in range(3):
                with self.assertRaises(Fault):
                    self.ctx.prepare_model("q")
            self.assertEqual(1, self.starts)
        self.assertEqual(0, self.eng.load_count)
        self.ctx.change("q", "load")
        wait(lambda: self.ctx.model("q")["state"] == "loaded")

    def test_manual_suspend_during_retry_keeps_the_original_ticket_checkpointed(self):
        with self.reject_starts(once=True):
            run = self.ctx.jobs.create(self.request)
            wait(self.waiting)
            self.ctx.change("q", "suspend")
            wait(lambda: self.ctx.model("q")["state"] == "suspended")
            self.ctx._poll()
            self.assertEqual("checkpointed", self.ctx.state.status(run)["state"])
            self.assertTrue(self.ctx.model("q")["manual_suspended"])
            self.assertIsNone(self.waiting())
            self.assertEqual(0, self.eng.load_count)
            with self.assertRaisesRegex(Fault, "Resume"):
                self.ctx.prepare_model("q")
        self.ctx.change("q", "resume")
        wait(lambda: self.ctx.state.status(run)["state"] == "completed")
        self.assertEqual(1, self.eng.load_count)
        self.assertEqual(1, self.eng.generation_calls)

    def test_cancelled_cold_ticket_cannot_make_the_saved_retry_start_a_model(self):
        with self.reject_starts(once=True):
            run = self.ctx.jobs.create(self.request)
            wait(self.waiting)
            self.ctx.jobs.stop(run=run)
            self.due()
            self.ctx._poll()
            self.assertEqual("stopped", self.ctx.state.status(run)["state"])
            self.assert_no_transition()
            self.assertEqual(1, self.starts)
        self.assertEqual(0, self.eng.load_count)

    def test_crash_retry_claim_precedes_start_failure_and_keeps_its_pending_backoff(self):
        self.ctx.ensure_model("q")
        self.eng.loaded = False
        self.assertTrue(self.ctx.recover_engine("q", "confirmed fake engine crash"))
        with self.reject_starts(once=True):
            self.due(recovery=True)
            self.assertFalse(self.ctx.prepare_model("q"))
            row = self.ctx.model("q")
            self.assertEqual("recovering", row["state"])
            self.assertTrue(row["recovery"]["pending"])
            self.assertEqual(1, row["recovery"]["attempts"])
            self.assertGreater(row["recovery"]["retry_at"], time.time())
            self.assert_no_transition()
            self.assertEqual(0, self.eng.stop_count)
            self.due(recovery=True)
            self.assertFalse(self.ctx.prepare_model("q"))
            wait(lambda: self.ctx.model("q")["state"] == "loaded")
        self.assertEqual(2, self.eng.load_count)
        self.assertEqual(1, self.eng.stop_count)
        self.assertEqual(2, self.ctx.model("q")["recovery"]["attempts"])

    def test_repeated_crash_worker_rejection_exhausts_existing_budget_and_stop_wins(self):
        self.ctx.ensure_model("q")
        self.eng.loaded = False
        self.ctx.recover_engine("q", "confirmed fake engine crash")
        with self.reject_starts():
            for n in range(RECOVERY_LIMIT):
                self.due(recovery=True)
                if n + 1 == RECOVERY_LIMIT:
                    with self.assertRaises(Fault):
                        self.ctx.prepare_model("q")
                else:
                    self.assertFalse(self.ctx.prepare_model("q"))
            self.assertEqual(RECOVERY_LIMIT, self.starts)
            self.assertTrue(self.ctx.model("q")["recovery"]["exhausted"])
            self.assertFalse(self.ctx.model("q")["recovery"]["pending"])
            self.assert_no_transition()
            self.ctx.jobs.stop()
            self.ctx._poll()
        self.assertEqual(1, self.eng.load_count)
        self.assertEqual(0, self.eng.stop_count)

    def test_emergency_stop_refuses_a_due_crash_retry_after_rejected_start(self):
        self.ctx.ensure_model("q")
        self.eng.loaded = False
        self.ctx.recover_engine("q", "confirmed fake engine crash")
        with self.reject_starts(once=True):
            self.due(recovery=True)
            self.assertFalse(self.ctx.prepare_model("q"))
            self.ctx.jobs.stop()
            self.due(recovery=True)
            with self.assertRaisesRegex(Fault, "emergency stop"):
                self.ctx.prepare_model("q")
            self.ctx._poll()
            self.assertEqual(1, self.starts)
            self.assertEqual(1, self.ctx.model("q")["recovery"]["attempts"])
            self.assert_no_transition()
        self.assertEqual(1, self.eng.load_count)
        self.assertEqual(0, self.eng.stop_count)

    def test_late_rejected_thread_cannot_execute_or_retire_the_new_suspension(self):
        actual = threading.Thread.start
        late_gate = threading.Event()
        late_thread = None

        def start(thread):
            nonlocal late_thread
            if getattr(getattr(thread, "_target", None), "__func__", None) is Controller._apply:
                self.starts += 1
                if self.starts == 1:
                    target, args, kwargs = thread._target, thread._args, thread._kwargs

                    def delayed():
                        if not late_gate.wait(5):
                            raise AssertionError("Late worker fixture was not released")
                        target(*args, **kwargs)

                    thread._target, thread._args, thread._kwargs = delayed, (), {}
                    late_thread = thread
                    actual(thread)
                    raise RuntimeError("fixture created a thread then rejected admission")
            return actual(thread)

        try:
            with patch("controller.threading.Thread.start", start):
                self.assertFalse(self.ctx.prepare_model("q"))
                self.assert_no_transition()
                self.eng.load_gate.clear()
                self.due()
                self.assertFalse(self.ctx.prepare_model("q"))
                self.assertTrue(self.eng.load_entered.wait(2))
                self.ctx.change("q", "suspend")
                with self.ctx.lock:
                    current = self.ctx.transition_workers["q"]
                    self.assertEqual("suspending", self.ctx.transitions["q"])
                late_gate.set()
                late_thread.join(2)
                self.assertFalse(late_thread.is_alive())
                with self.ctx.lock:
                    self.assertIs(current, self.ctx.transition_workers["q"])
                    self.assertEqual("suspending", self.ctx.transitions["q"])
                    self.assertTrue(self.ctx._prefs("q")["pending_suspend"])
                self.assertEqual(1, self.eng.load_count)
                self.assertEqual(0, self.eng.stop_count)
                self.eng.load_gate.set()
                wait(lambda: self.ctx.model("q")["state"] == "suspended")
                self.assert_no_transition()
                self.assertEqual(1, self.eng.load_count)
                self.assertEqual(1, self.eng.stop_count)
                self.assertFalse(self.eng.loaded)
        finally:
            late_gate.set()
            self.eng.load_gate.set()
            if late_thread is not None:
                late_thread.join(2)

    def test_unload_rejection_does_not_claim_model_or_device_release(self):
        self.ctx.ensure_model("q")
        with self.reject_starts():
            with self.assertRaises(Fault):
                self.ctx.change("q", "unload")
            self.assert_no_transition()
            self.assertTrue(self.eng.loaded)
            self.assertEqual(0, self.eng.stop_count)
            operation = self.ctx.model("q")["last_operation"]
            self.assertEqual("unload", operation["action"])
            self.assertFalse(operation["success"])
            self.assertFalse(operation.get("release_verified", False))
        self.ctx.change("q", "unload")
        wait(lambda: self.ctx.model("q")["state"] == "unloaded")
        self.assertEqual(1, self.eng.stop_count)

    def test_old_load_cleanup_cannot_overwrite_its_rejected_suspend_handoff(self):
        self.eng.load_gate.clear()
        self.ctx.change("q", "load")
        self.assertTrue(self.eng.load_entered.wait(2))
        self.ctx.change("q", "suspend")
        with self.reject_starts():
            self.eng.load_gate.set()
            wait(lambda: (self.ctx.model("q").get("last_operation") or {}).get("stage") == "worker_start_rejected")
            self.assert_no_transition()
            row = self.ctx.model("q")
            self.assertEqual("suspend", row["last_operation"]["action"])
            self.assertFalse(row["last_operation"]["success"])
            self.assertTrue(row["manual_suspended"])
            self.assertEqual("failed", row["state"])
            self.assertTrue(self.eng.loaded)
            self.assertEqual(0, self.eng.stop_count)
        self.ctx.change("q", "suspend")
        wait(lambda: self.ctx.model("q")["state"] == "suspended")
        self.assertEqual(1, self.eng.stop_count)

    def test_queue_handback_failure_is_still_reported_after_actual_model_readiness(self):
        with patch.object(self.ctx.jobs, "recover_model", side_effect=RuntimeError("fixture queue handback failed")):
            self.ctx.change("q", "load")
            wait(lambda: self.ctx.model("q")["state"] == "failed")
        self.assert_no_transition()
        row = self.ctx.model("q")
        self.assertTrue(self.eng.loaded)
        self.assertIn("queue handback failed", row["error"])
        self.assertEqual("load", row["last_operation"]["action"])
        self.assertFalse(row["last_operation"]["success"])
        self.assertNotIn("execution_admitted", row["last_operation"])

    def test_rejected_manual_suspend_preserves_its_latch_until_explicit_retry(self):
        self.ctx.ensure_model("q")
        with self.reject_starts():
            with self.assertRaises(Fault):
                self.ctx.change("q", "suspend")
            self.assert_no_transition()
            self.assertTrue(self.ctx.model("q")["manual_suspended"])
            self.assertTrue(self.eng.loaded)
            with self.assertRaisesRegex(Fault, "Resume"):
                self.ctx.prepare_model("q")
        self.ctx.change("q", "suspend")
        wait(lambda: self.ctx.model("q")["state"] == "suspended")
        self.assertFalse(self.eng.loaded)

    def test_pressure_resume_thread_rejection_has_a_finite_admission_budget(self):
        self.ctx.state.set("model:q", {"pressure": True, "want": True})
        with self.reject_starts():
            for _ in range(STARTUP_BUSY_LIMIT - 1):
                self.ctx.change("q", "resume", automatic=True)
            with self.assertRaises(Fault):
                self.ctx.change("q", "resume", automatic=True)
            self.assertEqual(STARTUP_BUSY_LIMIT, self.starts)
            self.assert_no_transition()
            self.assertFalse(self.ctx.model("q")["last_operation"]["retry"])
            self.assertTrue(self.ctx.model("q")["pressure_suspended"])
            self.assertEqual("failed", self.ctx.model("q")["state"])
        self.assertEqual(0, self.eng.load_count)
        self.ctx.change("q", "resume")
        wait(lambda: self.ctx.model("q")["state"] == "loaded")
        self.assertFalse(self.ctx.model("q")["pressure_suspended"])


if __name__ == "__main__":
    unittest.main()
