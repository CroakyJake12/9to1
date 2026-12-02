"""CPU-only mocked CUDA telemetry contract; no GPU initialization."""
import unittest
import sys
from types import SimpleNamespace
from unittest.mock import patch, Mock

from . import cuda_cache_budget as m
from .device_budget import AdaptiveCacheAllowance


class CudaCacheBudgetTests(unittest.TestCase):
    def setUp(self):
        self.receipt = dict(job="job", workflow_sha256="workflow", physical_gpu_uuid="GPU-a",
                            logical_device="cuda:0", gpu_minor=0)
        self.scope = self.enterContext(patch.object(m.compute, "current_compute_callback", return_value=lambda: None))
        self.admit = self.enterContext(patch.object(m.compute, "validate_cuda_admission", return_value=self.receipt))
        self.cuda = self.enterContext(patch.object(m.torch, "cuda"))
        self.cuda.is_initialized.return_value = True
        self.cuda.mem_get_info.return_value = (100, 160)
        self.cuda.memory_reserved.return_value = 40
        self.payload = Mock(return_value=10)
        self.growth = Mock(return_value=20)

    def source(self, **kwargs):
        return m.CudaBudgetSource(**(dict(device="cuda:0", resident_payload=self.payload,
                    process_ceiling_bytes=120, future_noncache_reserve=self.growth, clock=lambda: 10) | kwargs))

    def allowance(self, source):
        return AdaptiveCacheAllowance(device="GPU-a", sample=source, max_age_seconds=2, clock=lambda: 11)

    def test_real_telemetry_binding(self):
        source = self.source()
        self.assertEqual(self.allowance(source)(), 70)
        self.cuda.mem_get_info.assert_called_once_with("cuda:0")
        self.cuda.memory_reserved.assert_called_once_with("cuda:0")
        self.assertEqual(self.admit.call_count, 3)
        self.cuda.synchronize.assert_not_called()
        self.growth.return_value = 50
        self.assertEqual(self.allowance(source)(), 40)

    def test_factory_binds_current_cache_payload(self):
        class Cache:
            def __init__(self, store, *, device, dtype, allowance):
                self.allowance = allowance
                self.stats = {"resident_payload_bytes": 10}
        with patch.dict(sys.modules, {"alora.frozen_cache": SimpleNamespace(FrozenMatrixCache=Cache)}):
            cache = m.make_admitted_cuda_cache(object(), device="cuda:0", dtype=m.torch.float32,
                process_ceiling_bytes=120, future_noncache_reserve=self.growth, max_age_seconds=2)
        self.assertEqual(cache.allowance(), 70)
        cache.stats["resident_payload_bytes"] = 0
        self.assertEqual(cache.allowance(), 60)

    def test_no_scope_no_probe(self):
        self.scope.return_value = None
        with self.assertRaises(m.compute.ComputeAdmissionError):
            self.source()
        self.admit.assert_not_called()
        self.cuda.is_initialized.assert_not_called()

    def test_no_context_creation(self):
        source = self.source()
        self.cuda.is_initialized.return_value = False
        self.assertEqual(self.allowance(source)(), 0)
        self.cuda.mem_get_info.assert_not_called()

    def test_admission_revocation_before_read(self):
        source = self.source()
        self.admit.side_effect = m.compute.ComputeAdmissionError("revoked")
        self.assertEqual(self.allowance(source)(), 0)
        self.cuda.mem_get_info.assert_not_called()

    def test_changed_attempt_after_read(self):
        source = self.source()
        self.admit.side_effect = [self.receipt, self.receipt | {"job": "other"}]
        self.assertEqual(self.allowance(source)(), 0)
        self.cuda.mem_get_info.assert_called_once()

    def test_device_and_reserve_validation(self):
        for change in ({"device": "cuda:1"}, {"process_ceiling_bytes": True},
                       {"future_noncache_reserve": None}):
            with self.assertRaises(ValueError):
                self.source(**change)
        self.growth.return_value = -1
        self.assertEqual(self.allowance(self.source())(), 0)

    def test_stale_observation_and_failed_driver(self):
        source = self.source(clock=lambda: 8)
        self.assertEqual(self.allowance(source)(), 0)
        self.cuda.mem_get_info.side_effect = RuntimeError("driver failed")
        self.assertEqual(self.allowance(source)(), 0)


if __name__ == "__main__":
    unittest.main()
