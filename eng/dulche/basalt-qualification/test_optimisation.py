#!/usr/bin/env python3
"""CPU-only tests for the 2026-12-09 optimisation lane.

Covers, without any GPU or server:
  * the harness owner-floor refusal (max-context < 65536 is refused, never
    silently configured) and config-key guardrails,
  * the corrected long-context expansion density (chars_per_token),
  * the candidate calibration file driving the canonical Dulche admission
    planner (eng/dulche/service/agent_concurrency.py): 8 workers admitted
    at the 65536 floor under the backend cap, refusal below the floor.

Run: python3 -m unittest discover -s . -v   (from this directory)
"""

from __future__ import annotations

import importlib.util
import json
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
SERVICE = HERE.parent / "service"


def load_module(name: str, path: Path):
    spec = importlib.util.spec_from_file_location(name, path)
    mod = importlib.util.module_from_spec(spec)
    sys.modules[name] = mod
    spec.loader.exec_module(mod)
    return mod


harness = load_module("qualification_harness", HERE / "qualification_harness.py")
bench = load_module("basalt_benchmark_opt",
                    HERE.parent / "basalt-benchmark" / "basalt_benchmark.py")
sys.path.insert(0, str(SERVICE))
import agent_concurrency as planner  # noqa: E402


class _Args:
    pack = Path("/lane/Qwen4-35B-A3B-NVFP4.basalt")
    server_bin = Path("/lane/basalt")
    cuda_lib_dir = None
    model_alias = "Qwen4-35B-A3B"


class TestOwnerFloorRefusal(unittest.TestCase):
    def _owner(self, td):
        return harness.ServerOwner(_Args(), Path(td))

    def test_below_floor_refused(self):
        with tempfile.TemporaryDirectory() as td:
            owner = self._owner(td)
            for bad in (8192, 32768, 65535):
                with self.subTest(bad=bad), self.assertRaises(ValueError):
                    owner._config(False, bad, 1)

    def test_at_floor_configures_per_worker(self):
        with tempfile.TemporaryDirectory() as td:
            owner = self._owner(td)
            path = owner._config(False, harness.MIN_PER_WORKER_CONTEXT, 8,
                                   extra_model={"ple-io": "ram"},
                                   reproducible=False)
            cfg = json.loads(path.read_text(encoding="utf-8"))
            entry = cfg["models"][0]
            self.assertEqual(entry["max-context"], 65536)
            self.assertEqual(entry["max-running"], 8)
            self.assertEqual(entry["kv"], "int8")  # precision never lowered
            self.assertEqual(entry["ple-io"], "ram")
            self.assertFalse(cfg["engine"]["reproducible"])

    def test_extra_model_cannot_override_owned_keys(self):
        with tempfile.TemporaryDirectory() as td:
            owner = self._owner(td)
            with self.assertRaises(ValueError):
                owner._config(False, 65536, 8, extra_model={"kv": "nvfp4"})

    def test_spec_and_spec_off_conflict(self):
        with tempfile.TemporaryDirectory() as td:
            owner = self._owner(td)
            with self.assertRaises(ValueError):
                owner._config(True, 65536, 8, spec=6)


class TestCorrectedExpansion(unittest.TestCase):
    def test_chars_per_token_override(self):
        fixture = {"id": "x", "kind": "long_context", "context_tokens_target": 30000,
                   "chars_per_token": 2.38, "needle": "n", "question": "q?",
                   "check": {"type": "contains", "value": "n"}}
        expanded = bench.expand_long_context(fixture)
        self.assertGreaterEqual(expanded["_estimated_prompt_chars"], 30000 * 2.38 - 200)
        self.assertLess(expanded["_estimated_prompt_chars"], 31000 * 2.38)

    def test_default_density_preserved_for_old_fixtures(self):
        fixture = {"id": "x", "kind": "long_context", "context_tokens_target": 32768,
                   "needle": "n", "question": "q?",
                   "check": {"type": "contains", "value": "n"}}
        expanded = bench.expand_long_context(fixture)
        self.assertGreaterEqual(expanded["_estimated_prompt_chars"], 32768 * 4 - 200)

    def test_corrected_fixtures_validate(self):
        fixtures = bench.load_fixtures(
            HERE.parent / "basalt-benchmark" / "fixtures-optimisation.jsonl")
        ids = {f["id"] for f in fixtures}
        self.assertIn("long-context-needle-near-floor-60k", ids)
        arith = next(f for f in fixtures if f["id"] == "reasoning-arithmetic")
        # 200 km / (13/6 h) = 92.31 km/h; the original fixture's "96" was wrong.
        self.assertEqual(arith["check"]["values"], ["ANSWER:", "92.3"])
        self.assertGreaterEqual(arith["max_tokens"], 2048)
        near = next(f for f in fixtures if f["id"] == "long-context-needle-near-floor-60k")
        self.assertEqual((near["context_tokens_target"], near["chars_per_token"]),
                         (60000, 2.38))


class TestCandidateCalibrationAdmission(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.cal = json.loads(
            (HERE / "candidate-calibration-20261209.json").read_text(encoding="utf-8"))
        cls.inputs = cls.cal["measured_admission_inputs"]
        cls.device = dict(cls.cal["planner_check"]["device"])

    def _policy(self, mode="dynamic", maximum=12):
        return {"mode": mode, "maximum_workers": maximum,
                "minimum_context_tokens_per_worker": 65536,
                "context_tokens_per_worker": 65536}

    def test_admits_eight_at_floor_under_backend_cap(self):
        plan = planner.plan_agent_concurrency(
            self._policy(), [self.device],
            self.inputs["kv_bytes_per_token"],
            backend_slot_cap=self.inputs["backend_slot_cap"])
        self.assertTrue(plan["admitted"], plan["reason"])
        self.assertEqual(plan["confirmed_slots"], 8)
        self.assertEqual(plan["guaranteed_context_tokens_per_worker"], 65536)
        self.assertEqual(plan["limiting_factor"], "backend-cap")

    def test_fixed_eight_admitted(self):
        plan = planner.plan_agent_concurrency(
            self._policy(mode="fixed", maximum=8), [self.device],
            self.inputs["kv_bytes_per_token"],
            backend_slot_cap=self.inputs["backend_slot_cap"])
        self.assertTrue(plan["admitted"], plan["reason"])
        self.assertEqual(plan["confirmed_slots"], 8)

    def test_below_floor_policy_refused_not_shrunk(self):
        policy = self._policy()
        policy["context_tokens_per_worker"] = 32768  # below the 65536 floor
        plan = planner.plan_agent_concurrency(
            policy, [self.device], self.inputs["kv_bytes_per_token"],
            backend_slot_cap=self.inputs["backend_slot_cap"])
        self.assertFalse(plan["admitted"])
        self.assertEqual(plan["confirmed_slots"], 0)

    def test_no_measured_kv_cost_refused(self):
        plan = planner.plan_agent_concurrency(
            self._policy(), [self.device], None,
            backend_slot_cap=self.inputs["backend_slot_cap"])
        self.assertFalse(plan["admitted"])
        self.assertEqual(plan["limiting_factor"], "kv-cost")

    def test_calibration_pins_floor_and_precision(self):
        self.assertEqual(self.inputs["minimum_context_tokens_per_worker"], 65536)
        cfg = self.cal["candidate_config"]["models"][0]
        self.assertEqual(cfg["max-context"], 65536)
        self.assertEqual(cfg["kv"], "int8")
        self.assertEqual(cfg["ple-io"], "ram")


if __name__ == "__main__":
    unittest.main()
