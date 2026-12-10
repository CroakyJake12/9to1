"""Live-admission consumption of the agent-concurrency planner: confirmed slots are derived
from the persisted profile policy at load time (change()), stored on the model prefs, and
consumed by capacity() — the callable the jobs scheduler checks before dispatch. Real
Controller/SQLite with a fake engine; no model or GPU is used.
"""

import tempfile
import threading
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

    def __init__(self):
        super().__init__()
        # The controller monitor polls engines.resources() and overwrites ctx.resources;
        # serve the same observation observe_gpu() installs so re-deriving a plan after
        # a load is deterministic instead of racing the monitor's first poll.
        self.observed_free_mib = 32 * 1024

    def resources(self):
        return {"gpus": [{
            "name": GPU_RTX, "uuid": "gpu0",
            "free_mib": self.observed_free_mib, "total_mib": 32 * 1024,
        }]}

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
        self.eng.observed_free_mib = free_gib * 1024
        self.ctx.resources = {"gpus": [{
            "name": GPU_RTX, "uuid": "gpu0",
            "free_mib": free_gib * 1024, "total_mib": 32 * 1024,
        }]}

    def save_profile(self, settings, name="dyn"):
        return self.ctx.edit_profile("q", {"name": name, "settings": settings})["id"]

    def save_feasible_profile(self, name="feasible"):
        # kv 4096 B/tok at a 4096 floor = 16MiB/slot; requests-per-endpoint cap 3 binds.
        return self.save_profile(dynamic_settings(
            agent_maximum_workers=4, agent_minimum_workers=2,
            agent_minimum_context_tokens=4096, agent_kv_bytes_per_token=4096,
            requests_per_endpoint=3), name=name)

    def load_feasible(self):
        self.observe_gpu(32)
        profile = self.save_feasible_profile()
        self.ctx.change("q", "load", profile=profile)
        wait(lambda: self.ctx.model("q")["state"] == "loaded")
        return profile

    def seed_sessions(self, *run_ids):
        for run in run_ids:
            self.ctx.jobs.active[run] = {
                "model": "q", "cancel": threading.Event(), "process": None,
                "phase": "running", "finished": threading.Event(), "admitted": True,
            }

    def apply_draining(self, fn, *session_ids):
        """Run an apply on a thread; once its drain marker is visible (admission blocked),
        finish the seeded sessions naturally and return the recorded attempt."""
        result = {}

        def run():
            try:
                result["attempt"] = fn()
            except BaseException as exc:  # surfaced on the test thread below
                result["error"] = exc

        thread = threading.Thread(target=run)
        thread.start()
        wait(lambda: "agent_draining" in self.ctx._prefs("q") or not thread.is_alive())
        for run_id in session_ids:
            self.ctx.jobs.active.pop(run_id, None)
        thread.join(15)
        self.assertFalse(thread.is_alive())
        if "error" in result:
            raise result["error"]
        return result["attempt"]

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

    def test_apply_feasible_confirms_sessions_prefs_and_status(self):
        profile = self.load_feasible()
        self.seed_sessions("run-1", "run-2")
        attempt = self.ctx.apply_agent_concurrency("q", profile)
        self.assertEqual("succeeded", attempt["state"])
        self.assertFalse(attempt["partial_result"])
        self.assertTrue(attempt["admitted"])
        self.assertEqual(3, attempt["confirmed_slots"])
        self.assertEqual(4096, attempt["guaranteed_context_tokens_per_worker"])
        self.assertEqual("requests-per-endpoint", attempt["limiting_factor"])
        self.assertEqual("dynamic", attempt["requested"]["mode"])
        self.assertEqual(3, attempt["previous"]["confirmed"]["confirmed_slots"])
        self.assertEqual(
            [("run-1", "confirmed", 3, 4096), ("run-2", "confirmed", 3, 4096)],
            [(s["run_id"], s["outcome"], s["confirmed_slots"],
              s["guaranteed_context_tokens_per_worker"]) for s in attempt["sessions"]])
        confirmed = self.ctx._prefs("q")["agent_concurrency_confirmed"]
        self.assertEqual(3, confirmed["confirmed_slots"])
        self.assertEqual(profile, confirmed["profile_id"])
        self.assertEqual(3, self.ctx.capacity("q"))

        status = self.ctx.agent_apply_status("q")
        self.assertEqual(attempt["id"], status["latest"]["id"])
        self.assertEqual(1, len(status["attempts"]))
        self.assertEqual(3, status["confirmed"]["confirmed_slots"])
        self.assertEqual(3, status["capacity"])
        self.assertEqual(["run-1", "run-2"], [s["run_id"] for s in status["sessions"]])

        # Retrying the latest succeeded attempt is idempotent: same attempt, no duplicate.
        retried = self.ctx.retry_agent_apply("q", attempt["id"])
        self.assertEqual(attempt["id"], retried["id"])
        self.assertEqual(1, len(self.ctx.agent_apply_status("q")["attempts"]))

    def test_apply_impossible_floor_refused_and_previous_allocation_retained(self):
        feasible = self.load_feasible()
        self.seed_sessions("run-1", "run-2")
        impossible = self.save_profile(dynamic_settings(), name="apply-impossible")
        # 8GiB free - 1GiB weights - 512MiB reserve admits 3 at the 8192-token floor,
        # below this profile's minimum of 4 workers: the floor must not be shrunk.
        self.observe_gpu(8)
        attempt = self.ctx.apply_agent_concurrency("q", impossible)
        self.assertEqual("refused", attempt["state"])
        self.assertFalse(attempt["partial_result"])
        self.assertFalse(attempt["admitted"])
        self.assertEqual(0, attempt["confirmed_slots"])
        self.assertEqual("minimum-workers", attempt["limiting_factor"])
        self.assertIn("refusing instead of shrinking", attempt["reason"])
        self.assertEqual(
            [("run-1", "refused_retained", 3, 4096), ("run-2", "refused_retained", 3, 4096)],
            [(s["run_id"], s["outcome"], s["confirmed_slots"],
              s["guaranteed_context_tokens_per_worker"]) for s in attempt["sessions"]])
        # Previous confirmed allocation and active profile are untouched by the refusal.
        confirmed = self.ctx._prefs("q")["agent_concurrency_confirmed"]
        self.assertEqual(feasible, confirmed["profile_id"])
        self.assertEqual(3, confirmed["confirmed_slots"])
        self.assertEqual(feasible, self.ctx.model("q")["active_profile_id"])
        self.assertEqual(3, self.ctx.capacity("q"))

    def test_apply_beyond_confirmed_slots_is_partial_result_not_blanket_success(self):
        # s4.C.b.i.5: mixed per-session acknowledgements must not read as one universal
        # success. The feasible profile confirms 3 slots; sessions past the third retain
        # their previous allocation while the first three confirm under the new one.
        profile = self.load_feasible()
        self.seed_sessions("run-1", "run-2", "run-3", "run-4", "run-5")
        attempt = self.ctx.apply_agent_concurrency("q", profile)
        self.assertEqual("succeeded", attempt["state"])
        self.assertTrue(attempt["admitted"])
        self.assertTrue(attempt["partial_result"])
        self.assertEqual(
            ["confirmed", "confirmed", "confirmed", "refused_retained", "refused_retained"],
            [s["outcome"] for s in attempt["sessions"]])
        # Retained sessions keep their previous confirmed allocation, never the new one.
        for session in attempt["sessions"][3:]:
            self.assertEqual(3, session["confirmed_slots"])
            self.assertEqual(4096, session["guaranteed_context_tokens_per_worker"])

    def test_retry_after_resources_improve_confirms_with_retry_of(self):
        self.load_feasible()
        self.seed_sessions("run-1")
        impossible = self.save_profile(dynamic_settings(), name="retry-impossible")
        self.observe_gpu(8)
        refused = self.ctx.apply_agent_concurrency("q", impossible)
        self.assertEqual("refused", refused["state"])

        # Still impossible under current observations: retry refuses again, linked.
        refused_again = self.ctx.retry_agent_apply("q")
        self.assertEqual("refused", refused_again["state"])
        self.assertEqual(refused["id"], refused_again["retry_of"])

        self.observe_gpu(32)
        # Switching profiles with run-1 active drains it under the previous allocation first.
        retried = self.apply_draining(
            lambda: self.ctx.retry_agent_apply(
                "q", refused_again["id"], drain_timeout_seconds=10),
            "run-1")
        self.assertEqual(refused_again["id"], retried["retry_of"])
        self.assertEqual("succeeded", retried["state"])
        # 32GiB - 1GiB weights - 512MiB reserve at 260_000*8192 ~= 2.13GB/slot admits
        # 15 by KV; the requested maximum of 8 binds.
        self.assertEqual(8, retried["confirmed_slots"])
        self.assertEqual(8192, retried["guaranteed_context_tokens_per_worker"])
        self.assertEqual(
            [("run-1", "drained")],
            [(s["run_id"], s["outcome"]) for s in retried["sessions"]])
        confirmed = self.ctx._prefs("q")["agent_concurrency_confirmed"]
        self.assertEqual(impossible, confirmed["profile_id"])
        wait(lambda: self.ctx.model("q")["state"] == "loaded")
        self.assertEqual(8, self.ctx.capacity("q"))

    def test_restore_returns_to_previous_profile_and_clears_confirmed(self):
        self.observe_gpu(32)
        self.ctx.change("q", "load", profile="current")
        wait(lambda: self.ctx.model("q")["state"] == "loaded")
        self.assertEqual(8, self.ctx.capacity("q"))
        self.seed_sessions("run-1", "run-2")

        feasible = self.save_feasible_profile(name="restore-feasible")
        attempt = self.apply_draining(
            lambda: self.ctx.apply_agent_concurrency(
                "q", feasible, drain_timeout_seconds=10),
            "run-1", "run-2")
        self.assertEqual("succeeded", attempt["state"])
        self.assertEqual("current", attempt["previous"]["profile_id"])
        self.assertIsNone(attempt["previous"]["confirmed"])
        self.assertEqual(
            [("run-1", "drained"), ("run-2", "drained")],
            [(s["run_id"], s["outcome"]) for s in attempt["sessions"]])
        wait(lambda: self.ctx.model("q")["state"] == "loaded")
        self.assertEqual(3, self.ctx.capacity("q"))

        restored = self.ctx.restore_agent_apply("q")
        self.assertEqual("restored", restored["state"])
        self.assertEqual(attempt["id"], restored["restore_of"])
        self.assertEqual("current", restored["profile_id"])
        self.assertIsNone(restored["requested"])
        self.assertEqual([], restored["sessions"])  # sessions already drained in the apply above
        wait(lambda: self.ctx.model("q")["state"] == "loaded")
        self.assertNotIn("agent_concurrency_confirmed", self.ctx._prefs("q"))
        self.assertEqual(8, self.ctx.capacity("q"))
        status = self.ctx.agent_apply_status("q")
        self.assertEqual(2, len(status["attempts"]))
        self.assertEqual("restored", status["latest"]["state"])

    def test_apply_legacy_profile_clears_confirmed_allocation(self):
        self.load_feasible()
        self.seed_sessions("run-1")
        attempt = self.apply_draining(
            lambda: self.ctx.apply_agent_concurrency(
                "q", "current", drain_timeout_seconds=10),
            "run-1")
        self.assertEqual("succeeded-legacy", attempt["state"])
        self.assertIsNone(attempt["requested"])
        self.assertIsNone(attempt["confirmed_slots"])
        self.assertEqual(
            [("run-1", "drained", 3)],
            [(s["run_id"], s["outcome"], s["confirmed_slots"]) for s in attempt["sessions"]])
        self.assertNotIn("agent_concurrency_confirmed", self.ctx._prefs("q"))
        wait(lambda: self.ctx.model("q")["state"] == "loaded")
        self.assertEqual(8, self.ctx.capacity("q"))

    def test_apply_drain_blocks_admission_then_swaps_after_sessions_finish(self):
        feasible = self.load_feasible()
        self.seed_sessions("run-1", "run-2")
        target = self.save_profile(dynamic_settings(
            agent_maximum_workers=4, agent_minimum_workers=2,
            agent_minimum_context_tokens=4096, agent_kv_bytes_per_token=4096,
            requests_per_endpoint=2), name="drain-target")

        result = {}

        def run():
            result["attempt"] = self.ctx.apply_agent_concurrency(
                "q", target, drain_timeout_seconds=10)

        thread = threading.Thread(target=run)
        thread.start()
        wait(lambda: "agent_draining" in self.ctx._prefs("q"))
        # Mid-drain: admission blocked, previous allocation/profile still authoritative.
        self.assertEqual(0, self.ctx.capacity("q"))
        self.assertEqual(feasible, self.ctx._prefs("q")["agent_concurrency_confirmed"]["profile_id"])
        self.assertEqual(feasible, self.ctx.model("q")["active_profile_id"])
        status = self.ctx.agent_apply_status("q")
        self.assertEqual(target, status["draining"]["profile_id"])
        self.assertEqual(0, status["capacity"])
        self.assertTrue(self.eng.loaded)

        # Sessions finish naturally one by one; the swap waits for the last.
        self.ctx.jobs.active.pop("run-1", None)
        self.assertTrue(thread.is_alive())
        self.ctx.jobs.active.pop("run-2", None)
        thread.join(15)
        self.assertFalse(thread.is_alive())

        attempt = result["attempt"]
        self.assertEqual("succeeded", attempt["state"])
        self.assertTrue(attempt["drain"]["required"])
        self.assertTrue(attempt["drain"]["drained"])
        self.assertEqual(
            [("run-1", "drained", 3), ("run-2", "drained", 3)],
            [(s["run_id"], s["outcome"], s["confirmed_slots"]) for s in attempt["sessions"]])
        wait(lambda: self.ctx.model("q")["state"] == "loaded")
        self.assertEqual(target, self.ctx.model("q")["active_profile_id"])
        self.assertEqual(2, self.ctx._prefs("q")["agent_concurrency_confirmed"]["confirmed_slots"])
        self.assertNotIn("agent_draining", self.ctx._prefs("q"))
        self.assertEqual(2, self.ctx.capacity("q"))

    def test_apply_drain_timeout_refuses_and_retains_previous_allocation(self):
        feasible = self.load_feasible()
        self.seed_sessions("run-1")
        target = self.save_profile(dynamic_settings(
            agent_maximum_workers=4, agent_minimum_workers=2,
            agent_minimum_context_tokens=4096, agent_kv_bytes_per_token=4096,
            requests_per_endpoint=2), name="drain-timeout-target")

        with self.assertRaises(Fault) as caught:
            self.ctx.apply_agent_concurrency("q", target, drain_timeout_seconds=-1)
        self.assertEqual(400, caught.exception.status)

        attempt = self.ctx.apply_agent_concurrency(
            "q", target, drain_timeout_seconds=0.3)
        self.assertEqual("refused", attempt["state"])
        self.assertFalse(attempt["admitted"])
        self.assertEqual("drain-timeout", attempt["limiting_factor"])
        self.assertIn("Drain timed out", attempt["reason"])
        self.assertTrue(attempt["drain"]["required"])
        self.assertFalse(attempt["drain"]["drained"])
        self.assertEqual(
            [("run-1", "refused_retained", 3)],
            [(s["run_id"], s["outcome"], s["confirmed_slots"]) for s in attempt["sessions"]])
        # Previous allocation and active profile retained; marker cleared; admission restored.
        confirmed = self.ctx._prefs("q")["agent_concurrency_confirmed"]
        self.assertEqual(feasible, confirmed["profile_id"])
        self.assertEqual(feasible, self.ctx.model("q")["active_profile_id"])
        self.assertNotIn("agent_draining", self.ctx._prefs("q"))
        self.assertEqual(3, self.ctx.capacity("q"))

    def test_apply_attempts_are_bounded_and_unknown_profile_refuses(self):
        impossible = self.save_profile(dynamic_settings(), name="bounded-impossible")
        self.observe_gpu(8)
        with self.assertRaises(Fault) as caught:
            self.ctx.apply_agent_concurrency("q", "no-such-profile")
        self.assertEqual(404, caught.exception.status)
        with self.assertRaises(Fault) as caught:
            self.ctx.retry_agent_apply("q")
        self.assertEqual(404, caught.exception.status)
        with self.assertRaises(Fault) as caught:
            self.ctx.restore_agent_apply("q")
        self.assertEqual(404, caught.exception.status)

        last = None
        for _ in range(25):
            last = self.ctx.apply_agent_concurrency("q", impossible)
            self.assertEqual("refused", last["state"])
        status = self.ctx.agent_apply_status("q")
        self.assertEqual(20, len(status["attempts"]))
        self.assertEqual(last["id"], status["latest"]["id"])
        self.assertFalse(self.eng.loaded)


if __name__ == "__main__":
    unittest.main()
