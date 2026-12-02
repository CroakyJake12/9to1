"""Isolated safety budget tests; no real allocation or process switching."""
from dataclasses import replace
import unittest

from opportunistic_guard import (
    GIB, SPRINT_STOP_MS, MAX_AGE_MS, Deadline, Budget, Observation, assess,
)


class GuardTests(unittest.TestCase):
    def setUp(self):
        self.wall = SPRINT_STOP_MS - 120000
        self.mono = 500000
        self.deadline = Deadline(self.wall, self.mono)
        self.budget = Budget(20000, 15000, 5000, 10000, 5000, 2*GIB, 3*GIB)
        self.obs = Observation(self.mono, 24*GIB, 80*GIB,
                               True, True, True, True, True, True, True, True)

    def decide(self, *, deadline=None, budget=None, obs=None, wall=None, mono=None):
        return assess(deadline or self.deadline, budget or self.budget,
                      obs or self.obs, wall_ms=self.wall if wall is None else wall,
                      monotonic_ms=self.mono if mono is None else mono)

    def test_qualified_fixture_has_explicit_seal_boundary(self):
        d = self.decide()
        self.assertTrue(d.eligible)
        self.assertEqual(120000, d.remaining_ms)
        self.assertEqual(SPRINT_STOP_MS - 35000, d.latest_seal_start_wall_ms)

    def test_each_authoritative_flag_requires_literal_true(self):
        for name in ("foreground_quiescent", "owner_stop_clear", "allocation_verified",
                     "existing_locks_held", "guards_healthy", "no_conflicting_process",
                     "sealed_inference_checkpoint_verified", "handoff_verified"):
            for v in (False, None, 1):
                with self.subTest(field=name, value=v):
                    d = self.decide(obs=replace(self.obs, **{name:v}))
                    self.assertFalse(d.eligible)
                    self.assertIn(name+"_unverified", d.blockers)

    def test_ram_floor_with_reserve_exact_boundary(self):
        d = self.decide(obs=replace(self.obs, available_ram_bytes=18*GIB))
        self.assertIn("ram_floor_or_reserve", d.blockers)
        self.assertTrue(self.decide(obs=replace(self.obs, available_ram_bytes=18*GIB+1)).eligible)

    def test_disk_floor_with_reserve_exact_boundary(self):
        d = self.decide(obs=replace(self.obs, available_disk_bytes=73*GIB))
        self.assertIn("disk_floor_or_reserve", d.blockers)
        self.assertTrue(self.decide(obs=replace(self.obs, available_disk_bytes=73*GIB+1)).eligible)

    def test_missing_reserve_and_unknown_memory_refuse(self):
        for v in (None, False, 0, -1, float("nan")):
            self.assertFalse(self.decide(budget=replace(self.budget, disk_reserve_bytes=v)).eligible)
        self.assertFalse(self.decide(obs=replace(self.obs, available_ram_bytes=None)).eligible)

    def test_each_missing_or_unbounded_duration_refuses(self):
        for field in ("slice_ms","seal_ms","release_ms","reload_ms","safety_margin_ms"):
            for v in (None, 0, -1, True, 2**64):
                with self.subTest(field=field,value=v):
                    self.assertIn("handoff_budget_missing",
                                  self.decide(budget=replace(self.budget, **{field:v})).blockers)

    def test_exact_deadline_runway_refuses(self):
        elapsed = 65000
        d = self.decide(wall=self.wall+elapsed, mono=self.mono+elapsed,
                        obs=replace(self.obs,sampled_monotonic_ms=self.mono+elapsed))
        self.assertIn("insufficient_deadline_runway", d.blockers)
        self.assertEqual(55000,d.remaining_ms)

    def test_one_ms_extra_runway_allows_fixture(self):
        elapsed=64999
        self.assertTrue(self.decide(wall=self.wall+elapsed,mono=self.mono+elapsed,
            obs=replace(self.obs,sampled_monotonic_ms=self.mono+elapsed)).eligible)

    def test_stop_reached_cannot_admit(self):
        elapsed=120000
        self.assertIn("deadline_reached", self.decide(wall=SPRINT_STOP_MS,
            mono=self.mono+elapsed,obs=replace(self.obs,sampled_monotonic_ms=self.mono+elapsed)).blockers)

    def test_future_or_stale_sample_refuses(self):
        for delta in (1, -MAX_AGE_MS-1):
            self.assertIn("resource_observation_stale_or_unknown", self.decide(
                obs=replace(self.obs,sampled_monotonic_ms=self.mono+delta)).blockers)

    def test_backward_wall_adjustment_never_extends_deadline(self):
        d=self.decide(wall=self.wall-1000)
        self.assertEqual(120000,d.remaining_ms)
        self.assertEqual(SPRINT_STOP_MS-36000,d.latest_seal_start_wall_ms)

    def test_large_clock_jump_or_monotonic_reset_refuses(self):
        for wall, mono in ((self.wall-6000,self.mono),(self.wall+6000,self.mono),
                           (self.wall,self.mono-1)):
            self.assertIn("clock_or_deadline_invalid", self.decide(wall=wall,mono=mono).blockers)

    def test_cannot_extend_sprint_stop(self):
        self.assertIn("clock_or_deadline_invalid", self.decide(
            deadline=replace(self.deadline,stop_wall_ms=SPRINT_STOP_MS+1)).blockers)

    def test_earlier_deadline_is_respected(self):
        self.assertIn("insufficient_deadline_runway",self.decide(
            deadline=replace(self.deadline,stop_wall_ms=self.wall+10000)).blockers)

    def test_no_false_idle_from_recent_request_sample(self):
        self.assertFalse(self.decide(obs=replace(self.obs,foreground_quiescent=None)).eligible)


if __name__ == "__main__":
    unittest.main()
