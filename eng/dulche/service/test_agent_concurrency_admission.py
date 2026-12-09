"""Live-admission consumption of the agent-concurrency planner: confirmed slots are derived
from the persisted profile policy at load time (change()), stored on the model prefs, and
consumed by capacity() — the callable the jobs scheduler checks before dispatch. Real
Controller/SQLite with a fake engine; no model or GPU is used.
"""

import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from controller import Controller
from engines import GPU_RTX
from state import Fault
from test_inference_lifecycle import LifecycleEngine
from test_service import Catalog, wait

GIB = 1024 * 1024 * 1024


class AdmissionEngine(LifecycleEngine):
    """Placement-style fixture: model 'q' on the RTX device with 8 legacy slots."""

    def _spec(self, mid):
        if mid != "q":
            raise KeyError(mid)
        return {"id": "q", "gpu": GPU_RTX, "slots": 8}

    def models(self):
        return [{**super().models()[0], "id": "q", "gpu": GPU_RTX, "slots": 8, "capacity": 8,
                 "settings": {"context": 32768}}]

    def validate_settings(self, mid, settings):
        allowed = {"context", "context_length", "gpu", "agent_concurrency_mode",
                   "agent_maximum_workers", "agent_minimum_workers",
                   "agent_minimum_context_tokens", "agent_context_tokens",
                   "requests_per_endpoint", "agent_kv_bytes_per_token",
                   "agent_weight_resident_bytes", "agent_headroom_bytes"}
        if set(settings) - allowed:
            raise ValueError("Invalid fixture setting")


def dynamic_settings(**overrides):
    settings = {
        "agent_concurrency_mode": "dynamic",
        "agent_maximum_workers": 8,
        "agent_minimum_workers": 4,
        "agent_minimum_context_tokens": 8192,
        "agent_kv_bytes_per_token": 260_000,
        "agent_weight_resident_bytes": GIB,
    }
    settings.update(overrides)
    return settings


class AgentConcurrencyAdmissionTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="dulche-agent-admission-")
        self.addCleanup(self.temp.cleanup)
        disk = patch("jobs.shutil.disk_usage", return_value=SimpleNamespace(free=100 * 2**30))
        disk.start()
        self.addCleanup(disk.stop)
        self.eng = AdmissionEngine()
        self.ctx = Controller(self.temp.name, self.eng, Catalog(), interval=1000, cooldown=0.02)

    def tearDown(self):
        self.eng.load_gate.set()
        if getattr(self, "ctx", None) is not None:
            self.ctx.close()
            self.ctx.state.db.close()
            self.ctx = None

    def observe_gpu(self, free_gib):
        self.ctx.resources = {"gpus": [{
            "name": GPU_RTX, "uuid": "gpu0",
            "free_mib": free_gib * 1024, "total_mib": 32 * 1024,
        }]}

    def save_profile(self, settings, name="dyn"):
        return self.ctx.edit_profile("q", {"name": name, "settings": settings})["id"]

    def test_impossible_floor_refuses_load_instead_of_shrinking_context(self):
        # Best (only) device: 8GiB free - 1GiB weights - 512MiB reserve = 6.5GiB admits 3
        # workers at 260_000*8192 ~= 2.13GB/slot, below the minimum of 4 -> load refused.
        self.observe_gpu(8)
        profile = self.save_profile(dynamic_settings())
        with self.assertRaises(Fault) as caught:
            self.ctx.change("q", "load", profile=profile)
        self.assertEqual(422, caught.exception.status)
        self.assertIn("Agent concurrency admission refused", str(caught.exception))
        self.assertNotIn("q", self.ctx.transitions)
        self.assertNotEqual("loaded", self.ctx.model("q")["state"])
        self.assertFalse(self.eng.loaded)

    def test_missing_measured_kv_refuses_policy_bearing_load(self):
        self.observe_gpu(32)
        settings = dynamic_settings()
        del settings["agent_kv_bytes_per_token"]
        profile = self.save_profile(settings)
        with self.assertRaises(Fault) as caught:
            self.ctx.change("q", "load", profile=profile)
        self.assertEqual(422, caught.exception.status)
        plan = self.ctx._agent_concurrency_plan("q", settings)
        self.assertEqual("kv-cost", plan["limiting_factor"])
        self.assertIn("No producer-measured KV", str(caught.exception))
        self.assertFalse(self.eng.loaded)

    def test_confirmed_slots_consumed_by_capacity_and_legacy_untouched(self):
        # 32GiB free, kv 4096 B/tok at 4096 floor = 16MiB/slot; requests cap 3 binds.
        self.observe_gpu(32)
        profile = self.save_profile(dynamic_settings(
            agent_maximum_workers=4, agent_minimum_workers=2,
            agent_minimum_context_tokens=4096, agent_kv_bytes_per_token=4096,
            requests_per_endpoint=3), name="feasible")
        self.ctx.change("q", "load", profile=profile)
        wait(lambda: self.ctx.model("q")["state"] == "loaded")
        confirmed = self.ctx._prefs("q")["agent_concurrency_confirmed"]
        self.assertEqual(3, confirmed["confirmed_slots"])
        self.assertEqual(4096, confirmed["guaranteed_context_tokens_per_worker"])
        self.assertEqual("requests-per-endpoint", confirmed["limiting_factor"])
        # Legacy capacity would be 8 slots (row slots); confirmed plan binds live admission.
        self.assertEqual(3, self.ctx.capacity("q"))

        # A legacy profile (no policy keys) loads under existing rules and clears the plan.
        self.ctx.change("q", "switch", profile="current")
        wait(lambda: self.ctx.model("q")["state"] == "loaded")
        self.assertNotIn("agent_concurrency_confirmed", self.ctx._prefs("q"))
        self.assertEqual(8, self.ctx.capacity("q"))

    def test_preview_shows_requested_vs_confirmed_without_loading(self):
        self.observe_gpu(32)
        profile = self.save_profile(dynamic_settings(
            agent_maximum_workers=4, agent_minimum_workers=2,
            agent_minimum_context_tokens=4096, agent_kv_bytes_per_token=4096,
            requests_per_endpoint=3), name="preview-feasible")
        preview = self.ctx.preview_agent_concurrency("q", profile)
        self.assertTrue(preview["admitted"])
        self.assertEqual(3, preview["confirmed_slots"])
        self.assertEqual(4096, preview["guaranteed_context_tokens_per_worker"])
        self.assertEqual("dynamic", preview["requested"]["mode"])
        self.assertEqual(4, preview["requested"]["maximum_workers"])
        self.assertFalse(self.eng.loaded)  # preview never loads

    def test_preview_reports_impossible_floor_refusal_without_loading(self):
        self.observe_gpu(8)
        profile = self.save_profile(dynamic_settings(), name="preview-impossible")
        preview = self.ctx.preview_agent_concurrency("q", profile)
        self.assertFalse(preview["admitted"])
        self.assertEqual(0, preview["confirmed_slots"])
        self.assertIn("refusing instead of shrinking", preview["reason"])
        self.assertFalse(self.eng.loaded)

    def test_preview_legacy_profile_reports_no_policy(self):
        preview = self.ctx.preview_agent_concurrency("q", "current")
        self.assertIsNone(preview["requested"])
        self.assertEqual("legacy", preview["limiting_factor"])
        self.assertIn("legacy capacity", preview["reason"])


if __name__ == "__main__":
    unittest.main()
