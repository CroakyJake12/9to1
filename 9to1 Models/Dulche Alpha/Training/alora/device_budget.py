"""Device-local automatic frozen-cache budget, not a GPU lease."""
from dataclasses import dataclass
import math
import time


@dataclass(frozen=True)
class DeviceBudgetSample:
    device: str
    total_bytes: int
    free_bytes: int
    process_reserved_bytes: int
    cache_payload_bytes: int
    admitted_process_ceiling_bytes: int
    future_noncache_reserve_bytes: int
    observed_monotonic: float
    lease_valid: bool


def cache_allowance(sample, *, device, now, max_age_seconds):
    """Absolute payload allowance; reserve future noncache growth.

    Physical free excludes existing cache payload. Reserved allocator bytes
    minus payload conservatively includes other allocations and slack.
    Eviction may not return reserved memory to the driver immediately;
    independent allocation guards remain mandatory.
    """
    if not isinstance(sample, DeviceBudgetSample) or sample.device != device:
        return 0
    if not isinstance(device, str) or not device or sample.lease_valid is not True:
        return 0
    if any(type(v) not in (int, float) or not math.isfinite(v)
           for v in (now, max_age_seconds, sample.observed_monotonic)):
        return 0
    if max_age_seconds <= 0 or not 0 <= now - sample.observed_monotonic <= max_age_seconds:
        return 0
    total, free, reserved, payload, ceiling, growth = (
        sample.total_bytes, sample.free_bytes, sample.process_reserved_bytes,
        sample.cache_payload_bytes, sample.admitted_process_ceiling_bytes,
        sample.future_noncache_reserve_bytes)
    if any(type(v) is not int or v < 0 for v in (total, free, reserved, payload, ceiling, growth)):
        return 0
    if not 0 <= payload <= reserved <= total - free <= total or ceiling > total:
        return 0
    return max(0, min(payload + free - growth, ceiling - (reserved - payload) - growth))


class AdaptiveCacheAllowance:
    """Callable for FrozenMatrixCache's allowance; never grants admission."""
    def __init__(self, *, device, sample, max_age_seconds, clock=time.monotonic):
        if not callable(sample) or not callable(clock):
            raise ValueError("Live admitted telemetry source and clock required")
        self.device = device
        self.sample = sample
        self.max_age_seconds = max_age_seconds
        self.clock = clock

    def __call__(self):
        try:
            return cache_allowance(self.sample(), device=self.device, now=self.clock(),
                                   max_age_seconds=self.max_age_seconds)
        except Exception:
            return 0
