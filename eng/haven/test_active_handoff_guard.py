"""Synthetic boundary tests; no process, scheduler, or GPU switching."""
from dataclasses import replace
import unittest

from opportunistic_guard import GIB, SPRINT_STOP_MS, MAX_AGE_MS, Deadline, Budget, Observation
from active_handoff_guard import assess_active


class ActiveGuardTests(unittest.TestCase):
    def setUp(self):
        self.wall = SPRINT_STOP_MS - 120000
        self.mono = 500000
        self.deadline = Deadline(self.wall, self.mono)
        self.budget = Budget(20000, 15000, 5000, 10000, 5000, 2*GIB, 3*GIB)
        self.obs = Observation(self.mono, 10*GIB, 71*GIB,
                               True, True, True, True, True, True, True, True)

    def decide(self, elapsed=0, **changes):
        args = dict(deadline=self.deadline, budget=self.budget,
                    observation=replace(self.obs, sampled_monotonic_ms=self.mono+elapsed),
                    wall_ms=self.wall+elapsed, monotonic_ms=self.mono+elapsed,
                    next_boundary_ms=10000, yield_latched=False,
                    checkpoint_reserve_verified=True)
        args.update(changes)
        return assess_active(**args)

    def test_in_use_memory_not_double_reserved(self):
        d = self.decide()
        self.assertTrue(d.may_begin_boundary)
        self.assertFalse(d.request_cooperative_yield)
        self.assertEqual(d.latest_seal_start_wall_ms, SPRINT_STOP_MS-35000)

    def test_every_authoritative_field_fails_closed(self):
        for field in ("foreground_quiescent", "owner_stop_clear", "allocation_verified",
                      "existing_locks_held", "guards_healthy", "no_conflicting_process",
                      "sealed_inference_checkpoint_verified", "handoff_verified"):
            for value in (False, None, 1):
                with self.subTest(field=field, value=value):
                    d = self.decide(observation=replace(self.obs, **{field:value}))
                    self.assertTrue(d.request_cooperative_yield)
                    self.assertIn(field+"_unverified", d.reasons)

    def test_latched_demand_cannot_reopen_when_queue_empties(self):
        for value in (True, None, 0):
            self.assertIn("yield_latched_or_unknown", self.decide(yield_latched=value).reasons)

    def test_checkpoint_reserve_requires_independent_witness(self):
        for value in (False, None, 1):
            self.assertIn("checkpoint_reserve_unverified",
                          self.decide(checkpoint_reserve_verified=value).reasons)

    def test_exact_runway_requests_yield(self):
        self.assertTrue(self.decide(75000).request_cooperative_yield)
        self.assertTrue(self.decide(74999).may_begin_boundary)

    def test_measured_shorter_boundary_preserves_useful_work(self):
        self.assertTrue(self.decide(75000, next_boundary_ms=9000).may_begin_boundary)

    def test_unqualified_boundary_refuses(self):
        for value in (None, False, 0, -1, 20001, 2**64):
            self.assertIn("boundary_bound_unqualified", self.decide(next_boundary_ms=value).reasons)

    def test_missing_tail_budget_refuses(self):
        for field in ("slice_ms", "seal_ms", "release_ms", "reload_ms", "safety_margin_ms"):
            self.assertIn("handoff_budget_missing", self.decide(budget=replace(
                self.budget, **{field:0})).reasons)

    def test_stale_future_unknown_observation_refuses(self):
        for sample in (self.mono-MAX_AGE_MS-1, self.mono+1, None):
            self.assertIn("resource_observation_stale_or_unknown", self.decide(
                observation=replace(self.obs, sampled_monotonic_ms=sample)).reasons)

    def test_backward_clock_does_not_extend_window(self):
        d = self.decide(75000, wall_ms=self.wall+74000)
        self.assertEqual(d.remaining_ms, 45000)
        self.assertTrue(d.request_cooperative_yield)

    def test_clock_discontinuity_or_expiry_requests_yield(self):
        self.assertIn("clock_or_deadline_invalid", self.decide(wall_ms=self.wall+6000).reasons)
        self.assertIn("deadline_reached", self.decide(120000).reasons)
        self.assertIn("clock_or_deadline_invalid", self.decide(deadline=replace(
            self.deadline, stop_wall_ms=SPRINT_STOP_MS+1)).reasons)

    def test_multiple_blockers_retained(self):
        d = self.decide(120000, yield_latched=True, checkpoint_reserve_verified=False)
        self.assertTrue({"deadline_reached", "yield_latched_or_unknown",
                         "checkpoint_reserve_unverified"}.issubset(d.reasons))


if __name__ == "__main__":
    unittest.main()
