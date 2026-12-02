"""Cloud CPU fixtures for missing/malformed authoritative observations."""
from dataclasses import asdict, replace
from types import SimpleNamespace
import unittest

from opportunistic_guard import GIB, SPRINT_STOP_MS, Deadline, Budget, Observation, assess
from active_handoff_guard import assess_active


class ObservationContractTests(unittest.TestCase):
    def setUp(self):
        self.wall = SPRINT_STOP_MS - 120000
        self.mono = 500000
        self.deadline = Deadline(self.wall, self.mono)
        self.budget = Budget(20000, 15000, 5000, 10000, 5000, 2*GIB, 3*GIB)
        self.obs = Observation(self.mono, 24*GIB, 80*GIB, *([True]*8))

    def initial(self, obs):
        return assess(self.deadline, self.budget, obs, wall_ms=self.wall,
                      monotonic_ms=self.mono)

    def active(self, obs, **kw):
        args = dict(wall_ms=self.wall, monotonic_ms=self.mono,
                    next_boundary_ms=10000, yield_latched=False,
                    checkpoint_reserve_verified=True)
        args.update(kw)
        return assess_active(self.deadline, self.budget, obs, **args)

    def malformed(self):
        class Untrusted:
            def __getattr__(self, name):
                raise AssertionError("unexpected property access")
        return (None, {}, [], 0, object(), Untrusted(),
                SimpleNamespace(sampled_monotonic_ms=self.mono),
                SimpleNamespace(**asdict(self.obs)), asdict(self.obs),
                object.__new__(Observation))

    def test_initial_missing_or_malformed_observation_refuses(self):
        for obs in self.malformed():
            with self.subTest(kind=type(obs).__name__):
                d = self.initial(obs)
                self.assertFalse(d.eligible)
                self.assertIn("resource_observation_stale_or_unknown", d.blockers)
                self.assertIn("ram_budget_unknown", d.blockers)
                self.assertIn("disk_budget_unknown", d.blockers)
                self.assertIn("owner_stop_clear_unverified", d.blockers)
                self.assertIn("foreground_quiescent_unverified", d.blockers)

    def test_active_missing_or_malformed_observation_requests_yield(self):
        for obs in self.malformed():
            with self.subTest(kind=type(obs).__name__):
                d = self.active(obs)
                self.assertTrue(d.request_cooperative_yield)
                self.assertIn("resource_observation_stale_or_unknown", d.reasons)
                self.assertIn("owner_stop_clear_unverified", d.reasons)
                self.assertIn("foreground_quiescent_unverified", d.reasons)
                self.assertEqual(120000, d.remaining_ms)

    def test_missing_observation_preserves_other_blockers(self):
        d = self.active(None, yield_latched=True, checkpoint_reserve_verified=False)
        self.assertTrue({"yield_latched_or_unknown", "checkpoint_reserve_unverified",
                         "resource_observation_stale_or_unknown"}.issubset(d.reasons))

    def test_valid_typed_observation_preserves_admission(self):
        self.assertTrue(self.initial(self.obs).eligible)
        self.assertTrue(self.active(self.obs).may_begin_boundary)
        self.assertFalse(self.active(replace(self.obs, owner_stop_clear=False)).may_begin_boundary)
        self.assertFalse(self.initial(replace(self.obs, available_ram_bytes=None)).eligible)


if __name__ == "__main__":
    unittest.main()
