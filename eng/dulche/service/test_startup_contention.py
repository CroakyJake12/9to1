"""Mock-engine admission/recovery tests; no real model or GPU is touched."""

import tempfile
import time
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from controller import Controller, STARTUP_BUSY_LIMIT
from engine_profiles import EngineBusy, EngineError
from state import Fault
from test_inference_lifecycle import LifecycleEngine
from test_service import Catalog, wait


class ContentionEngine(LifecycleEngine):
    def __init__(self):
        super().__init__()
        self.busy_remaining = 0

    def load(self, mid, settings):
        if self.busy_remaining:
            self.busy_remaining -= 1
            self.load_count += 1
            raise EngineBusy("Fixture device lease is occupied")
        return super().load(mid, settings)


class StartupContentionTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="dulche-contention-")
        self.addCleanup(self.temp.cleanup)
        disk = patch("jobs.shutil.disk_usage", return_value=SimpleNamespace(free=100 * 2**30))
        disk.start()
        self.addCleanup(disk.stop)
        self.eng = ContentionEngine()
        self.ctx = self.open_controller()
        self.request = {"kind": "chat", "model": "q", "steps": [{"type": "generate", "payload": {
            "messages": [{"role": "user", "content": "hello"}]}}]}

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

    def status(self, run):
        return self.ctx.state.status(run, full=True)

    def waiting(self):
        return self.ctx.model("q").get("startup_wait")

    def test_busy_cold_start_preserves_original_ticket_and_retries(self):
        self.eng.busy_remaining = 1
        run = self.ctx.jobs.create(self.request, "contention")
        wait(self.waiting)
        row = self.ctx.model("q")
        self.assertEqual("waiting_for_resources", row["state"])
        self.assertTrue(row["can_start"])
        self.assertFalse(row["pressure_suspended"])
        self.assertFalse(row["recovery"]["pending"])
        self.assertEqual("queued", self.status(run)["state"])
        self.assertFalse(self.ctx.prepare_model("q"))
        self.assertEqual(1, self.eng.load_count)
        wait(lambda: self.status(run)["state"] == "completed")
        self.assertEqual(2, self.eng.load_count)
        self.assertEqual(1, self.eng.generation_calls)
        self.assertIsNone(self.waiting())
        self.assertEqual(run, self.ctx.jobs.create(self.request, "contention"))

    def test_retry_budget_is_durable_and_explicit_load_resets_it(self):
        self.eng.busy_remaining = STARTUP_BUSY_LIMIT
        run = self.ctx.jobs.create(self.request)
        wait(lambda: self.status(run)["state"] == "failed")
        self.assertEqual(STARTUP_BUSY_LIMIT, self.eng.load_count)
        self.assertTrue(self.waiting()["exhausted"])
        self.assertFalse(self.ctx.model("q")["can_start"])
        self.assertIn("device lease", self.status(run)["reason"])
        self.close_controller()
        self.ctx = self.open_controller()
        self.assertTrue(self.waiting()["exhausted"])
        self.ctx.state.set("policy", "always")
        pref = self.ctx._prefs("q")
        pref.update(want=True, recovery_owned=True)
        self.ctx.state.set("model:q", pref)
        self.ctx.reconcile_startup = True
        self.ctx._poll()
        self.assertEqual(STARTUP_BUSY_LIMIT, self.eng.load_count)
        with self.assertRaisesRegex(Fault, "explicitly retry Load"):
            self.ctx.jobs.resume(run)
        self.ctx.change("q", "load")
        wait(lambda: self.ctx.model("q")["state"] == "loaded")
        self.assertIsNone(self.waiting())
        self.ctx.jobs.resume(run)
        wait(lambda: self.status(run)["state"] == "completed")
        self.assertEqual(STARTUP_BUSY_LIMIT + 1, self.eng.load_count)
        self.assertEqual(1, self.eng.generation_calls)

    def test_manual_suspend_cancels_pending_startup(self):
        self.eng.busy_remaining = 1
        run = self.ctx.jobs.create(self.request)
        wait(self.waiting)
        self.ctx.change("q", "suspend")
        wait(lambda: "q" not in self.ctx.transitions)
        self.assertEqual("suspended", self.ctx.model("q")["state"])
        self.assertEqual("checkpointed", self.status(run)["state"])
        self.assertFalse(self.ctx.model("q")["can_start"])
        self.assertIsNone(self.waiting())
        self.ctx._poll()
        self.assertEqual(1, self.eng.load_count)
        self.assertEqual(0, self.eng.generation_calls)

    def test_cancelled_ticket_does_not_restart_engine(self):
        self.eng.busy_remaining = 1
        run = self.ctx.jobs.create(self.request)
        wait(self.waiting)
        self.ctx.jobs.stop(run=run)
        time.sleep(0.6)
        self.ctx._poll()
        self.assertEqual("stopped", self.status(run)["state"])
        self.assertEqual(1, self.eng.load_count)
        self.assertFalse(self.eng.loaded)

    def test_admission_exception_does_not_kill_dispatcher(self):
        prepare = self.ctx.jobs.prepare_model
        calls = 0

        def once(mid):
            nonlocal calls
            calls += 1
            if calls == 1:
                raise EngineError("Fixture profile rejected")
            if calls == 2:
                raise RuntimeError("fixture internal diagnostic")
            return prepare(mid)

        with patch.object(self.ctx.jobs, "prepare_model", side_effect=once):
            a = self.ctx.jobs.create(self.request, "failed-a")
            b = self.ctx.jobs.create(self.request, "failed-b")
            c = self.ctx.jobs.create(self.request, "unaffected")
            wait(lambda: self.status(c)["state"] == "completed")
        self.assertEqual("failed", self.status(a)["state"])
        self.assertEqual("Fixture profile rejected", self.status(a)["reason"])
        self.assertEqual("failed", self.status(b)["state"])
        self.assertIn("RuntimeError", self.status(b)["reason"])
        self.assertNotIn("fixture internal diagnostic", self.status(b)["reason"])
        self.assertTrue(self.ctx.jobs.thread.is_alive())
        self.assertEqual(1, self.eng.generation_calls)


if __name__ == "__main__":
    unittest.main()
