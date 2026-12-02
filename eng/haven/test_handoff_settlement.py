import unittest
from dataclasses import replace
from opportunistic_guard import Deadline, Budget, SPRINT_STOP_MS, GIB
from handoff_settlement import Window, Receipt, assess_settlement

class SettlementTests(unittest.TestCase):
    def setUp(self):
        self.w = Window("attempt-1","boot-1","lease-1",("gpu-a",),"a"*64,100)
        self.r = Receipt("attempt-1","boot-1","lease-1",("gpu-a",),"a"*64,"b"*64,
                         200,300,400,500,600,700,True,True,True,True,True,True,True,True)
        self.deadline = Deadline(SPRINT_STOP_MS-10000,100)
        self.budget = Budget(150,150,150,150,100,GIB,GIB)
        self.w = replace(self.w,deadline=self.deadline,budget=self.budget)
    def check(self, r=None, w=None, boot="boot-1", now=800, wall=None, budget=None):
        return assess_settlement(w or self.w,r or self.r,self.deadline,budget or self.budget,
                                 current_boot=boot,wall_ms=wall if wall is not None else SPRINT_STOP_MS-10100+now,
                                 monotonic_ms=now)
    def test_clean(self):
        d=self.check()
        self.assertTrue(d.foreground_ready)
        self.assertTrue(d.deadline_met)
        self.assertEqual(d.durations_ms,(100,100,100,100))
    def test_wrong_attempt_boot_or_lease(self):
        for field in ("attempt","boot","allocation"):
            with self.subTest(field=field):
                self.assertFalse(self.check(replace(self.r,**{field:"other"})).foreground_ready)
        self.assertFalse(self.check(boot="new-boot").foreground_ready)
    def test_wrong_device_set(self):
        for devices in ((),("gpu-b",),("gpu-a","gpu-a"),["gpu-a"]):
            self.assertFalse(self.check(replace(self.r,devices=devices)).foreground_ready)
    def test_exact_serving_identity(self):
        self.assertFalse(self.check(replace(self.r,serving_identity="c"*64)).foreground_ready)
        self.assertFalse(self.check(replace(self.r,checkpoint_digest="")).foreground_ready)
    def test_every_witness_literal(self):
        for name in ("checkpoint_verified","training_tree_empty","training_vram_released",
                     "training_lock_released","allocation_still_owned","restored_healthy",
                     "unique_serving_instance","owner_stop_clear"):
            for bad in (False,None,1):
                with self.subTest(name=name,bad=bad):
                    self.assertFalse(self.check(replace(self.r,**{name:bad})).foreground_ready)
    def test_reordered_and_future_times(self):
        self.assertFalse(self.check(replace(self.r,sealed_ms=199)).foreground_ready)
        self.assertFalse(self.check(replace(self.r,observed_ms=801)).foreground_ready)
        self.assertFalse(self.check(replace(self.r,restored_ms=True)).foreground_ready)
    def test_stale(self):
        self.assertFalse(self.check(now=5701).foreground_ready)
    def test_late_restore_does_not_block_healthy_foreground(self):
        d=self.check(replace(self.r,observed_ms=10101),now=10101)
        self.assertTrue(d.foreground_ready)
        self.assertFalse(d.deadline_met)
    def test_overrun_does_not_qualify(self):
        b=replace(self.budget,release_ms=99)
        d=self.check(w=replace(self.w,budget=b),budget=b)
        self.assertTrue(d.foreground_ready)
        self.assertFalse(d.deadline_met)
    def test_invalid_clock_does_not_qualify(self):
        d=self.check(wall=SPRINT_STOP_MS+10000)
        self.assertTrue(d.foreground_ready)
        self.assertFalse(d.deadline_met)
    def test_margin_missing(self):
        self.assertFalse(self.check(budget=replace(self.budget,safety_margin_ms=0)).deadline_met)
    def test_stop_preserved_even_late(self):
        d=self.check(replace(self.r,observed_ms=10101,owner_stop_clear=False),now=10101)
        self.assertFalse(d.foreground_ready)
        self.assertFalse(d.deadline_met)

    def test_checkpoint_digest_cannot_stand_in_for_serving_identity(self):
        d=self.check(replace(self.r,checkpoint_digest=self.w.serving_identity))
        self.assertFalse(d.foreground_ready)
        self.assertFalse(d.deadline_met)

    def test_later_deadline_anchor_cannot_qualify_old_window(self):
        # A late healthy restore can still serve foreground, but the new
        # clock anchor is not the window's original admitted deadline.
        self.deadline=Deadline(SPRINT_STOP_MS-9900,200)
        d=self.check()
        self.assertTrue(d.foreground_ready)
        self.assertFalse(d.deadline_met)

    def test_missing_original_pins_only_allows_foreground_recovery(self):
        d=self.check(w=Window("attempt-1","boot-1","lease-1",("gpu-a",),"a"*64,100))
        self.assertTrue(d.foreground_ready)
        self.assertFalse(d.deadline_met)
        self.assertIn("deadline_pin_missing_or_changed",d.qualification_reasons)
        self.assertIn("budget_pin_missing_or_changed",d.qualification_reasons)

    def test_widened_budget_cannot_requalify_overrun(self):
        original=replace(self.budget,release_ms=99)
        d=self.check(w=replace(self.w,budget=original),budget=self.budget)
        self.assertTrue(d.foreground_ready)
        self.assertFalse(d.deadline_met)
        self.assertIn("budget_pin_missing_or_changed",d.qualification_reasons)

    def test_replaced_deadline_even_with_same_anchor_is_not_original(self):
        self.deadline=replace(self.deadline,stop_wall_ms=SPRINT_STOP_MS-1)
        d=self.check()
        self.assertTrue(d.foreground_ready)
        self.assertFalse(d.deadline_met)
        self.assertIn("deadline_pin_missing_or_changed",d.qualification_reasons)

    def test_bool_or_missing_reserve_not_qualified(self):
        for b in (replace(self.budget,ram_reserve_bytes=True),
                  replace(self.budget,disk_reserve_bytes=0)):
            d=self.check(w=replace(self.w,budget=b),budget=b)
            self.assertTrue(d.foreground_ready)
            self.assertFalse(d.deadline_met)
            self.assertIn("budget_pin_missing_or_changed",d.qualification_reasons)
