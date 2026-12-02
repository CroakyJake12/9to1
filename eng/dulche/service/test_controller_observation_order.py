"""Forced controller observation ordering with CPU-only engine fixtures."""

import tempfile
import threading
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from controller import Controller
from test_service import Catalog, Engines, wait


class ObservationOrderTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="dulche-observation-order-")
        self.addCleanup(self.temp.cleanup)
        self.enterContext(patch("jobs.shutil.disk_usage",
                                return_value=SimpleNamespace(free=100 * 2**30)))
        self.eng = Engines()
        # Tests drive observation order explicitly; the real lifecycle worker
        # and scheduler still use the normal controller/SQLite contracts.
        with patch.object(Controller, "_monitor", return_value=None):
            self.ctx = Controller(self.temp.name, self.eng, Catalog(), interval=1000)
        self.threads = []
        self.releases = []
        self.failures = []

    def tearDown(self):
        for release in self.releases:
            release.set()
        for thread in self.threads:
            thread.join(2)
        self.ctx.close()
        self.ctx.state.db.close()

    def delayed_observation(self):
        captured, release = threading.Event(), threading.Event()
        self.releases.append(release)
        original = self.eng.models
        thread = None

        def models():
            rows = original()
            if threading.current_thread() is thread:
                captured.set()
                if not release.wait(2):
                    raise AssertionError("Old observation was not released")
            return rows

        def refresh():
            try:
                self.ctx.refresh()
            except BaseException as exc:
                self.failures.append(exc)

        self.enterContext(patch.object(self.eng, "models", side_effect=models))
        thread = threading.Thread(target=refresh, name="older-model-observation")
        self.threads.append(thread)
        thread.start()
        self.assertTrue(captured.wait(2), "Old model snapshot was not captured")
        return thread, release

    def assert_transition_ignores_old_snapshot(self, action, *, loaded, expected):
        self.eng.loaded = loaded
        self.ctx.refresh()
        thread, release = self.delayed_observation()
        original = self.ctx.refresh

        def refresh_before_confirmation():
            original()
            # Publish the older snapshot after the transition's fresh snapshot,
            # immediately before _apply checks its lifecycle confirmation.
            release.set()
            thread.join(2)
            if thread.is_alive():
                raise AssertionError("Old observation did not finish")

        with patch.object(self.ctx, "refresh", side_effect=refresh_before_confirmation):
            self.ctx.change("q", action, automatic=action == "suspend")
            wait(lambda: "q" not in self.ctx.transitions, seconds=2)
        self.assertEqual(self.failures, [])
        self.assertEqual(self.ctx.model("q")["state"], expected)
        self.assertNotIn("q", self.ctx.transition_workers)
        self.assertTrue(self.ctx.model("q")["last_operation"]["success"])

    def test_old_loaded_snapshot_cannot_fail_a_confirmed_resource_suspend(self):
        self.assert_transition_ignores_old_snapshot(
            "suspend", loaded=True, expected="waiting_for_resources")
        self.assertFalse(self.eng.loaded)
        self.assertEqual(self.eng.stop_count, 1)
        self.assertTrue(self.ctx.model("q")["pressure_suspended"])

    def test_old_unloaded_snapshot_cannot_fail_a_confirmed_load(self):
        self.assert_transition_ignores_old_snapshot("load", loaded=False, expected="loaded")
        self.assertTrue(self.eng.loaded)
        self.assertEqual(self.eng.load_count, 1)

    def test_newer_failed_probe_does_not_discard_an_earlier_successful_observation(self):
        self.eng.loaded = False
        thread, release = self.delayed_observation()
        with patch.object(self.eng, "models", side_effect=RuntimeError("fixture probe failure")):
            with self.assertRaisesRegex(RuntimeError, "probe failure"):
                self.ctx.refresh()
        release.set()
        thread.join(2)
        self.assertFalse(thread.is_alive())
        self.assertEqual(self.failures, [])
        self.assertEqual(self.ctx.cache["q"]["state"], "unloaded")

    def test_late_snapshot_preserves_new_runtime_catalogue_and_profile_metadata(self):
        pref = {"profile": "tuned", "active_profile": "tuned", "want": True,
                "swarm_residency": {"owner": "fixture-owner", "target": "load"}}
        self.ctx.state.set("model:q", pref)
        thread, release = self.delayed_observation()
        current = {**self.eng.models()[0], "state": "unloaded", "instance": "current-instance",
                   "settings": {"context": 65536}, "physical_devices": ["GPU-fixture"]}
        imported = {"id": "local-fixture", "format": "gguf", "backend": "fixture",
                    "path": "/fixture/model.gguf", "name": "New catalogue metadata"}
        with patch.object(self.eng, "models", return_value=[current]), \
                patch.object(self.ctx.catalog, "installed", return_value=[imported]):
            self.ctx.refresh()
        release.set()
        thread.join(2)
        self.assertFalse(thread.is_alive())
        self.assertEqual(self.failures, [])
        self.assertEqual(self.ctx.cache["q"], current)
        self.assertEqual(self.ctx.cache["local-fixture"]["path"], imported["path"])
        self.assertFalse(self.ctx.cache["local-fixture"]["serving_supported"])
        self.assertEqual(self.ctx._prefs("q"), pref)
        self.assertEqual(self.ctx.model("q")["active_profile_id"], "tuned")

    def test_slow_probe_keeps_resource_control_available(self):
        thread, release = self.delayed_observation()
        completed = threading.Event()
        receipts = []

        def control():
            try:
                receipts.append(self.ctx.resource_request({"gpu": "RTX 5080", "free_mib": 7168}))
            except BaseException as exc:
                self.failures.append(exc)
            finally:
                completed.set()

        request = threading.Thread(target=control)
        self.threads.append(request)
        request.start()
        self.assertTrue(completed.wait(1), "A slow model probe blocked resource control")
        self.assertTrue(receipts[0]["active"])
        self.assertEqual(self.failures, [])
        release.set()
        thread.join(2)

    def test_old_probe_cannot_retire_a_current_load_or_its_manual_suspend(self):
        self.eng.loaded = False
        self.ctx.refresh()
        thread, release = self.delayed_observation()
        entered, load_release = threading.Event(), threading.Event()
        self.releases.append(load_release)
        original = self.eng.load

        def load(mid, settings):
            original(mid, settings)
            entered.set()
            if not load_release.wait(2):
                raise AssertionError("Load fixture was not released")

        with patch.object(self.eng, "load", side_effect=load):
            self.ctx.change("q", "load")
            self.assertTrue(entered.wait(2))
            current = self.ctx.transition_workers["q"]
            self.ctx.change("q", "suspend")
            release.set()
            thread.join(2)
            self.assertFalse(thread.is_alive())
            self.assertIs(self.ctx.transition_workers["q"], current)
            self.assertEqual(self.ctx.transitions["q"], "suspending")
            self.assertTrue(self.ctx._prefs("q")["pending_suspend"])
            load_release.set()
            wait(lambda: self.ctx.model("q")["state"] == "suspended", seconds=2)
        self.assertEqual(self.failures, [])
        self.assertFalse(self.eng.loaded)
        self.assertEqual((self.eng.load_count, self.eng.stop_count), (1, 1))
        self.assertNotIn("q", self.ctx.transition_workers)
        self.assertTrue(self.ctx.model("q")["manual_suspended"])


if __name__ == "__main__":
    unittest.main()
