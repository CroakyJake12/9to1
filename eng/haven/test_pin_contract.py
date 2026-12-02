import unittest
from dataclasses import replace
from types import SimpleNamespace
from opportunistic_guard import Deadline, Budget, Observation, GIB, SPRINT_STOP_MS, assess
from active_handoff_guard import assess_active


class Foreign:
    def __getattr__(self, name):
        raise AssertionError("foreign attribute executed")


class PinContractTests(unittest.TestCase):
    def setUp(self):
        self.deadline = Deadline(SPRINT_STOP_MS - 10000, 100)
        self.budget = Budget(150, 150, 150, 150, 100, GIB, GIB)
        self.obs = Observation(100, 32 * GIB, 100 * GIB, *([True] * 8))
        self.clock = dict(wall_ms=SPRINT_STOP_MS - 10000, monotonic_ms=100)

    def decisions(self, deadline, budget):
        return (assess(deadline, budget, self.obs, **self.clock),
                assess_active(deadline, budget, self.obs, **self.clock,
                              next_boundary_ms=100, yield_latched=False,
                              checkpoint_reserve_verified=True))

    def assert_blocked(self, deadline, budget, reason):
        initial, active = self.decisions(deadline, budget)
        self.assertFalse(initial.eligible)
        self.assertFalse(active.may_begin_boundary)
        self.assertTrue(active.request_cooperative_yield)
        self.assertIn(reason, initial.blockers)
        self.assertIn(reason, active.reasons)

    def test_valid_unchanged(self):
        initial, active = self.decisions(self.deadline, self.budget)
        self.assertTrue(initial.eligible)
        self.assertTrue(active.may_begin_boundary)
        self.assertEqual(initial.latest_seal_start_wall_ms, SPRINT_STOP_MS - 550)
        self.assertEqual(active.latest_seal_start_wall_ms, initial.latest_seal_start_wall_ms)

    def test_missing_or_foreign_deadline(self):
        for d in (None, {}, Foreign(), SimpleNamespace(**vars(self.deadline),
                         remaining=lambda *_: 10000), object.__new__(Deadline)):
            with self.subTest(kind=type(d).__name__):
                self.assert_blocked(d, self.budget, "clock_or_deadline_invalid")

    def test_deleted_explicit_deadline_stop_does_not_fall_back(self):
        d = replace(self.deadline, stop_wall_ms=SPRINT_STOP_MS - 100)
        object.__delattr__(d, "stop_wall_ms")
        self.assert_blocked(d, self.budget, "clock_or_deadline_invalid")

    def test_missing_or_foreign_budget(self):
        for b in (None, {}, Foreign(), SimpleNamespace(**vars(self.budget)),
                  object.__new__(Budget)):
            with self.subTest(kind=type(b).__name__):
                self.assert_blocked(self.deadline, b, "handoff_budget_missing")

    def test_active_requires_original_reserve_pins(self):
        for b in (replace(self.budget, ram_reserve_bytes=True),
                  replace(self.budget, disk_reserve_bytes=0)):
            initial, active = self.decisions(self.deadline, b)
            self.assertFalse(initial.eligible)
            self.assertTrue(active.request_cooperative_yield)
            self.assertIn("handoff_budget_missing", active.reasons)

    def test_invalid_pin_preserves_independent_stop(self):
        self.obs = replace(self.obs, owner_stop_clear=False)
        initial, active = self.decisions(None, None)
        self.assertIn("owner_stop_clear_unverified", initial.blockers)
        self.assertIn("owner_stop_clear_unverified", active.reasons)


if __name__ == "__main__":
    unittest.main()
