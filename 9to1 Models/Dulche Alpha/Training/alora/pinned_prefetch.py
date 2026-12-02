"""Opt-in single-lookahead pinned H2D staging for verified frozen matrices.

The existing compute fence and supervisor remain authoritative. This pipeline
never grants a permit, never reserves cache space, and is disabled by default.
Separate caller-approved host and device transient allowances are mandatory.
"""
from contextlib import contextmanager
from contextvars import ContextVar
from dataclasses import dataclass
import re

import torch

from .compute import check_compute

_ACTIVE = ContextVar("alora_pinned_prefetch", default=None)


@dataclass
class _Slot:
    ref: object
    size: int
    host: object = None
    device: object = None
    stream: object = None
    event: object = None


class PinnedWeightPrefetch:
    """One independently budgeted lookahead, scoped to one admitted store.

    `allowance()` returns (extra_pinned_host_bytes, extra_device_bytes), above
    the existing legacy transient allocation and all non-cache reserves.
    Only the existing FP32 cuda:0 route is supported. The caller owns the
    compute scope and must settle this object before releasing its GPU lease.
    """
    def __init__(self, store, *, device, dtype, allowance):
        self.store = store
        self.identity = store.source_identity
        self.device = torch.device(device)
        if (not isinstance(self.identity, str) or not re.fullmatch(r"[0-9a-f]{64}", self.identity)
                or self.device != torch.device("cuda:0") or dtype != torch.float32
                or not callable(allowance) or not callable(getattr(store, "verify_matrix", None))):
            raise ValueError("Prefetch requires a verified FP32 store and admitted transient allowances")
        self.allowance = allowance
        self._slot = None
        self._closed = False
        self.staged = self.hits = self.bypasses = 0

    def _fits(self, size):
        limits = self.allowance()
        if (not isinstance(limits, tuple) or len(limits) != 2
                or any(type(x) is not int or x < 0 for x in limits)):
            raise ValueError("Invalid pinned host/device transient allowance")
        return all(size <= x for x in limits)

    def _matches(self, store, ref):
        return (store is self.store and store.source_identity == self.identity
                and getattr(ref, "source_identity", None) == self.identity)

    def _settle(self):
        slot = self._slot
        if slot is None:
            return
        # Only drain already-submitted work. Never enqueue a new copy during
        # cancellation or an owner Stop. Keep references if completion fails.
        try:
            if slot.event is not None:
                slot.event.synchronize()
            elif slot.stream is not None:
                slot.stream.synchronize()
        except BaseException:
            self._closed = True
            raise
        self._slot = None

    def close(self):
        self._closed = True
        self._settle()

    def stage(self, store, ref, prepare):
        if self._closed:
            raise RuntimeError("Prefetch is closed")
        if not self._matches(store, ref):
            return False
        if self._slot is not None:
            raise RuntimeError("Previous prefetched matrix must be consumed or settled")
        shape = ref.shape
        if (not isinstance(shape, tuple) or len(shape) != 2
                or any(type(x) is not int or x <= 0 for x in shape)):
            raise ValueError("Invalid frozen matrix shape")
        size = shape[0] * shape[1] * 4
        if not self._fits(size):
            self.bypasses += 1
            return False
        # CPU decoding may overlap previously submitted work. The existing
        # supervisor callback still observes Stop before we read or submit.
        check_compute(device="cpu")
        source = prepare()
        if (not isinstance(source, torch.Tensor) or source.device.type != "cpu"
                or source.dtype != torch.float32 or tuple(source.shape) != shape
                or source.requires_grad or not source.is_contiguous()):
            raise ValueError("Prefetch requires the validated CPU FP32 matrix")
        check_compute(device=self.device)
        if not self._fits(size):
            self.bypasses += 1
            return False
        slot = _Slot(ref, size)
        self._slot = slot
        try:
            slot.host = source.pin_memory()
            check_compute(device=self.device)
            if not self._fits(size):
                self._settle()
                self.bypasses += 1
                return False
            slot.stream = torch.cuda.Stream(device=self.device)
            with torch.cuda.stream(slot.stream):
                slot.device = slot.host.to(device=self.device, non_blocking=True)
                event = torch.cuda.Event()
                event.record(slot.stream)
                slot.event = event
            self.staged += 1
            return True
        except BaseException:
            self._settle()
            raise

    def take(self, store, ref):
        slot = self._slot
        if slot is None:
            return None
        if self._closed or not self._matches(store, ref) or ref != slot.ref:
            self._settle()
            return None
        try:
            store.verify_matrix(ref)
            check_compute(device=self.device)
            if not self._fits(slot.size):
                self._settle()
                self.bypasses += 1
                return None
            # The existing compute fence settles the copy. The explicit event
            # wait records the dependency on the actual consuming stream too.
            stream = torch.cuda.current_stream(self.device)
            stream.wait_event(slot.event)
            slot.device.record_stream(stream)
            if not slot.event.query():
                raise RuntimeError("Prefetch event did not settle at the supervised fence")
            value = slot.device
            self._slot = None
            self.hits += 1
            return value
        except BaseException:
            self._settle()
            raise


def current_prefetch():
    return _ACTIVE.get()


@contextmanager
def pinned_prefetch_scope(pipeline):
    if not isinstance(pipeline, PinnedWeightPrefetch):
        raise ValueError("Explicit pinned prefetch pipeline required")
    if current_prefetch() is not None:
        raise RuntimeError("Nested prefetch scopes cannot share transient allowances")
    token = _ACTIVE.set(pipeline)
    try:
        yield pipeline
    finally:
        try:
            pipeline.close()
        finally:
            _ACTIVE.reset(token)
