"""Opt-in, device-local immutable matrix cache for the existing ALORA pager.

A caller must supply an additional cache allowance (excluding transient decode,
activation, optimizer and other approved reserves). This is not a GPU permit.
No model, driver or hardware tuning is persisted or automatically enabled.
"""
from collections import OrderedDict
from contextlib import contextmanager
from contextvars import ContextVar
from dataclasses import dataclass, field
import threading
import re

import torch

_ACTIVE = ContextVar("alora_frozen_matrix_cache", default=None)


@dataclass
class _Entry:
    tensor: torch.Tensor
    size: int
    version: int
    users: int = 0
    events: list = field(default_factory=list)
    invalid: bool = False
    poisoned: bool = False


class FrozenMatrixCache:
    """Scope to one verified store and one exact device/dtype.

    `allowance` returns the current additional cache payload budget in bytes.
    It must come from an admitted resource controller, not total VRAM. Callers
    separately reserve the legacy transient materialization and allocator slack.
    CUDA use is unqualified and must not be enabled by default in a live worker.
    """
    def __init__(self, store, *, device, dtype, allowance):
        self.store = store
        self.identity = store.source_identity
        if not isinstance(self.identity, str) or not re.fullmatch(r"[0-9a-f]{64}", self.identity):
            raise ValueError("Cache requires an admitted source digest")
        self.device = torch.device(device)
        if self.device.type not in ("cpu", "cuda") or (self.device.type == "cuda" and self.device.index is None):
            raise ValueError("Cache requires an explicit materialized device")
        if not callable(allowance) or not callable(getattr(store, "verify_matrix", None)):
            raise ValueError("Cache requires a verified store and a live allowance")
        self.dtype = dtype
        self.allowance = allowance
        self._entries = OrderedDict()
        self._lock = threading.RLock()
        self._bytes = 0
        self._closed = False
        self._counts = dict(hits=0, misses=0, evictions=0, bypasses=0)

    def _ready(self, entry):
        if entry.poisoned:
            return False
        try:
            entry.events = [event for event in entry.events if not event.query()]
        except BaseException:
            entry.poisoned = True
            raise
        return not entry.users and not entry.events

    def _drop(self, key):
        self._bytes -= self._entries.pop(key).size
        self._counts["evictions"] += 1

    def _trim(self, target):
        for key, entry in list(self._entries.items()):
            ready = self._ready(entry)
            if ready and (entry.invalid or self._bytes > target):
                self._drop(key)

    def _budget(self):
        value = self.allowance()
        if type(value) is not int or value < 0:
            raise ValueError("Missing valid admitted cache byte allowance")
        return value

    @property
    def stats(self):
        with self._lock:
            return {**self._counts, "resident_payload_bytes": self._bytes,
                    "entries": len(self._entries),
                    "leased_entries": sum(bool(e.users) for e in self._entries.values()),
                    "pending_event_entries": sum(bool(e.events) or e.poisoned for e in self._entries.values())}

    def close(self):
        """Disable new cache use; refuse to release in-flight or uncertain memory."""
        with self._lock:
            self._closed = True
            self._trim(0)
            if self._entries:
                raise RuntimeError("Frozen cache still has live or unsettled device work")

    @contextmanager
    def borrow(self, store, ref, *, device, dtype, load):
        if (store is not self.store or store.source_identity != self.identity
                or getattr(ref, "source_identity", None) != self.identity
                or torch.device(device) != self.device or dtype != self.dtype):
            raise ValueError("Frozen cache source, reference, device or dtype changed")
        size = ref.shape[0] * ref.shape[1] * (torch.finfo(dtype).bits // 8)
        key = ref
        entry = None
        with self._lock:
            if self._closed:
                if self._entries:
                    raise RuntimeError("Closed cache has unsettled device work")
                value = load()
            else:
                budget = self._budget()
                self._trim(budget)
                if any(e.poisoned for e in self._entries.values()):
                    raise RuntimeError("Frozen cache has uncertain device completion")
                if self._bytes > budget:
                    raise MemoryError("Live frozen cache exceeds current admitted allowance")
                entry = self._entries.get(key)
                if entry is not None:
                    try:
                        if entry.invalid or entry.poisoned or entry.tensor._version != entry.version:
                            raise ValueError("Cached frozen matrix was modified or invalidated")
                        store.verify_matrix(ref)
                    except BaseException:
                        entry.invalid = True
                        self._trim(budget)
                        raise
                    self._counts["hits"] += 1
                    self._entries.move_to_end(key)
                else:
                    self._counts["misses"] += 1
                    if size <= budget:
                        self._trim(budget - size)
                    value = load()
                    budget = self._budget()
                    self._trim(budget)
                    if self._bytes > budget:
                        raise MemoryError("Live frozen cache exceeds current admitted allowance")
                    if size <= budget - self._bytes:
                        if (value.device != self.device or value.dtype != dtype
                                or tuple(value.shape) != ref.shape or value.requires_grad
                                or not value.is_contiguous() or value.storage_offset() != 0
                                or value.untyped_storage().nbytes() != size):
                            raise ValueError("Materialized matrix does not match its frozen cache identity")
                        entry = _Entry(value, size, value._version)
                        self._entries[key] = entry
                        self._bytes += size
                    else:
                        # Existing separately reserved transient path, not another cache allocation.
                        self._counts["bypasses"] += 1
                if entry is not None:
                    entry.users += 1
                    value = entry.tensor
        try:
            yield value
        finally:
            if entry is not None:
                with self._lock:
                    try:
                        if self.device.type == "cuda":
                            try:
                                stream = torch.cuda.current_stream(self.device)
                                entry.tensor.record_stream(stream)
                                event = torch.cuda.Event()
                                event.record(stream)
                                entry.events.append(event)
                            except BaseException:
                                entry.poisoned = True
                                raise
                        if entry.tensor._version != entry.version:
                            entry.invalid = True
                            raise ValueError("Frozen cache borrower modified its matrix")
                    finally:
                        entry.users -= 1
                        self._trim(0 if self._closed else self._bytes)


def current_cache():
    return _ACTIVE.get()


@contextmanager
def frozen_cache_scope(cache):
    if not isinstance(cache, FrozenMatrixCache):
        raise ValueError("Explicit frozen matrix cache required")
    token = _ACTIVE.set(cache)
    try:
        yield cache
    finally:
        _ACTIVE.reset(token)


@contextmanager
def borrow_matrix(cache, store, ref, *, device, dtype, load):
    if cache is None:
        yield load()
    else:
        with cache.borrow(store, ref, device=device, dtype=dtype, load=load) as value:
            yield value
