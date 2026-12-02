import unittest
from dataclasses import replace
from .device_budget import DeviceBudgetSample, cache_allowance, AdaptiveCacheAllowance


class DeviceBudgetTests(unittest.TestCase):
    def setUp(self):
        self.sample = DeviceBudgetSample("GPU-a", 160, 100, 40, 10, 120, 20, 10.0, True)

    def budget(self, sample=None, **kwargs):
        return cache_allowance(self.sample if sample is None else sample,
                               **({"device": "GPU-a", "now": 11.0, "max_age_seconds": 2.0} | kwargs))

    def test_process_ceiling(self):
        self.assertEqual(self.budget(), 70)

    def test_physical_pressure(self):
        self.assertEqual(self.budget(replace(self.sample, free_bytes=30)), 20)
        self.assertEqual(self.budget(replace(self.sample, free_bytes=0)), 0)

    def test_no_double_count(self):
        self.assertEqual(self.budget(replace(self.sample, cache_payload_bytes=0)), 60)

    def test_stale_future_wrong_device(self):
        self.assertEqual(self.budget(now=13), 0)
        self.assertEqual(self.budget(now=9), 0)
        self.assertEqual(self.budget(device="GPU-b"), 0)

    def test_lease_denied(self):
        self.assertEqual(self.budget(replace(self.sample, lease_valid=False)), 0)

    def test_invalid_measurement(self):
        for change in ({"free_bytes": -1}, {"total_bytes": True}, {"cache_payload_bytes": 41},
                       {"free_bytes": 150}, {"admitted_process_ceiling_bytes": 161},
                       {"observed_monotonic": float("nan")}):
            self.assertEqual(self.budget(replace(self.sample, **change)), 0)

    def test_live_callback(self):
        samples = iter([self.sample, replace(self.sample, lease_valid=False)])
        callback = AdaptiveCacheAllowance(device="GPU-a", sample=lambda: next(samples),
                                          max_age_seconds=2, clock=lambda: 11)
        self.assertEqual(callback(), 70)
        self.assertEqual(callback(), 0)
        self.assertEqual(callback(), 0)
