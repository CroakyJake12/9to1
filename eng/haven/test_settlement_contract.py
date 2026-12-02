import unittest
from dataclasses import fields, replace
from types import SimpleNamespace
from opportunistic_guard import Deadline, Budget, SPRINT_STOP_MS, GIB
from handoff_settlement import Window, Receipt, assess_settlement


class SettlementContractTests(unittest.TestCase):
    def setUp(self):
        self.d = Deadline(SPRINT_STOP_MS - 10000, 100)
        self.b = Budget(150, 150, 150, 150, 100, GIB, GIB)
        self.w = Window("attempt", "boot", "lease", ("gpu",), "a" * 64,
                        100, self.d, self.b)
        self.r = Receipt("attempt", "boot", "lease", ("gpu",), "a" * 64,
                         "b" * 64, 200, 300, 400, 500, 600, 700,
                         True, True, True, True, True, True, True, True)

    def assess(self, w, r, d=None, b=None):
        return assess_settlement(w, r, self.d if d is None else d,
                                 self.b if b is None else b,
                                 current_boot="boot", wall_ms=SPRINT_STOP_MS-9300,
                                 monotonic_ms=800)

    def assert_refused(self, result):
        self.assertFalse(result.foreground_ready)
        self.assertFalse(result.deadline_met)

    def test_foreign_records_not_authority(self):
        for bad in (None, {}, SimpleNamespace(**vars(self.w))):
            with self.subTest(window=type(bad)):
                self.assert_refused(self.assess(bad, self.r))
        for bad in (None, {}, SimpleNamespace(**vars(self.r))):
            with self.subTest(receipt=type(bad)):
                self.assert_refused(self.assess(self.w, bad))

    def test_missing_required_window_or_receipt_field(self):
        for record in (self.w, self.r):
            for field in fields(record):
                if field.name in ("deadline", "budget"):
                    continue
                with self.subTest(record=type(record), field=field.name):
                    bad = replace(record)
                    object.__delattr__(bad, field.name)
                    self.assert_refused(self.assess(bad, self.r) if record is self.w
                                        else self.assess(self.w, bad))

    def test_foreign_identity_equality_not_invoked(self):
        class Foreign:
            def __eq__(self, other):
                raise AssertionError("foreign equality invoked")
        for name in ("attempt", "boot", "allocation", "serving_identity"):
            with self.subTest(field=name):
                self.assert_refused(self.assess(self.w, replace(self.r, **{name: Foreign()})))

    def test_string_subclass_not_authority(self):
        class Foreign(str):
            def strip(self):
                raise AssertionError("foreign strip invoked")
        self.assert_refused(self.assess(replace(self.w, attempt=Foreign("attempt")), self.r))
        self.assert_refused(self.assess(self.w, replace(self.r, devices=(Foreign("gpu"),))))

    def test_deleted_deadline_fields_cannot_qualify(self):
        for name in ("wall_anchor_ms", "monotonic_anchor_ms", "stop_wall_ms"):
            with self.subTest(field=name):
                bad = replace(self.d)
                object.__delattr__(bad, name)
                result = self.assess(replace(self.w, deadline=bad), self.r, d=bad)
                self.assertTrue(result.foreground_ready)
                self.assertFalse(result.deadline_met)
                self.assertIn("deadline_pin_missing_or_changed", result.qualification_reasons)

    def test_deleted_budget_fields_cannot_qualify(self):
        for field in fields(self.b):
            with self.subTest(field=field.name):
                bad = replace(self.b)
                object.__delattr__(bad, field.name)
                result = self.assess(replace(self.w, budget=bad), self.r, b=bad)
                self.assertTrue(result.foreground_ready)
                self.assertFalse(result.deadline_met)
                self.assertIn("budget_pin_missing_or_changed", result.qualification_reasons)

    def test_legacy_pins_and_owner_stop(self):
        legacy = replace(self.w, deadline=None, budget=None)
        self.assertTrue(self.assess(legacy, self.r).foreground_ready)
        self.assertFalse(self.assess(legacy, self.r).deadline_met)
        self.assert_refused(self.assess(legacy, replace(self.r, owner_stop_clear=False)))
