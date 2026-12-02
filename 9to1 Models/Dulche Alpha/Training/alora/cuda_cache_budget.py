"""Opt-in live CUDA cache allowance for the admitted ALORA worker.

No CUDA context creation, lease issuance, or change to compute fencing. The
runner must supply its approved process ceiling and measured noncache reserve.
"""
import time
import weakref

import torch

from . import compute
from .device_budget import AdaptiveCacheAllowance, DeviceBudgetSample


def _identity(device):
    if compute.current_compute_callback() is None:
        raise compute.ComputeAdmissionError("Cache telemetry requires an active compute scope")
    receipt = compute.validate_cuda_admission(device)
    return (receipt["job"], receipt["workflow_sha256"], receipt["physical_gpu_uuid"],
            receipt["logical_device"], receipt["gpu_minor"])


class CudaBudgetSource:
    """Measure an already initialized device, pinned to its admitted attempt."""
    def __init__(self, *, device, resident_payload, process_ceiling_bytes,
                 future_noncache_reserve, clock=time.monotonic):
        self.device = str(device)
        if self.device != "cuda:0":
            raise ValueError("Only the existing supervised logical device is admitted")
        if (type(process_ceiling_bytes) is not int or process_ceiling_bytes <= 0
                or not callable(resident_payload) or not callable(future_noncache_reserve)
                or not callable(clock)):
            raise ValueError("Approved ceiling, live reserve, payload and clock required")
        self.identity = _identity(self.device)
        self.resident_payload = resident_payload
        self.ceiling = process_ceiling_bytes
        self.reserve = future_noncache_reserve
        self.clock = clock

    def __call__(self):
        started = self.clock()
        if _identity(self.device) != self.identity:
            raise compute.ComputeAdmissionError("Cache telemetry attempt changed")
        if not torch.cuda.is_initialized():
            raise compute.ComputeAdmissionError("Cache telemetry cannot initialize CUDA")
        # No synchronize or new computation: existing compute checks still fence
        # every actual kernel/copy. Use the oldest observation timestamp.
        free, total = torch.cuda.mem_get_info(self.device)
        reserved = torch.cuda.memory_reserved(self.device)
        payload, growth = self.resident_payload(), self.reserve()
        if _identity(self.device) != self.identity:
            raise compute.ComputeAdmissionError("Cache telemetry attempt changed during sampling")
        return DeviceBudgetSample(self.identity[2], total, free, reserved, payload,
                                  self.ceiling, growth, started, True)


def make_admitted_cuda_cache(store, *, device, dtype, process_ceiling_bytes,
                             future_noncache_reserve, max_age_seconds):
    """Bind the existing cache to real telemetry; runner retains lifecycle custody.

    Call only inside the already admitted compute scope. The explicit caller
    reserve must cover transient materialization and all noncache growth; this
    helper never chooses a reserve from total VRAM or enables the cache itself.
    """
    from .frozen_cache import FrozenMatrixCache

    def resident():
        current = cache_ref()
        if current is None:
            raise RuntimeError("Frozen cache has been released")
        return current.stats["resident_payload_bytes"]

    source = CudaBudgetSource(device=device, resident_payload=resident,
                              process_ceiling_bytes=process_ceiling_bytes,
                              future_noncache_reserve=future_noncache_reserve)
    allowance = AdaptiveCacheAllowance(device=source.identity[2], sample=source,
                                        max_age_seconds=max_age_seconds)
    cache = FrozenMatrixCache(store, device=device, dtype=dtype, allowance=allowance)
    cache_ref = weakref.ref(cache)
    return cache
