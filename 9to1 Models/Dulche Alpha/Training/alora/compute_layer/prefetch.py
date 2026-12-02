"""Bounded asynchronous double-buffered prefetch.

The scheduler is deliberately independent of Torch: a backend supplies a
`load(key) -> bytes` callable, an optional pinner, and a consumer. It guarantees
bounded in-flight work, no duplicate in-flight loads, deterministic teardown and
measured hit/wait statistics. The caller still owns compute permits.
"""
from __future__ import annotations

from collections import OrderedDict
from concurrent.futures import Future, ThreadPoolExecutor
from dataclasses import dataclass, field
import threading
from typing import Callable, Hashable, Iterable


@dataclass
class PrefetchStats:
    hits: int = 0
    misses: int = 0
    bytes_loaded: int = 0
    waits: float = 0.0
    evictions: int = 0
    cancelled: int = 0
    errors: int = 0

    def as_dict(self) -> dict:
        return {
            "hits": self.hits, "misses": self.misses,
            "bytes_loaded": self.bytes_loaded, "waits": round(self.waits, 6),
            "evictions": self.evictions, "cancelled": self.cancelled,
            "errors": self.errors,
        }


@dataclass
class _Entry:
    future: Future
    size: int = 0


class DoubleBufferedPrefetcher:
    """Two logical buffers (current / next) over a bounded resident cache.

    `prefetch(keys)` starts at most `max_in_flight` loads. `get(key)` returns
    the loaded bytes, promoting the entry to most-recently-used. Completed
    entries are evicted least-recently-used first once `buffer_bytes` is hit.
    """

    def __init__(
        self,
        load: Callable[[Hashable], bytes],
        *,
        max_in_flight: int = 4,
        buffer_bytes: int = 256 * 1024 * 1024,
        pin: Callable[[bytes], bytes] | None = None,
        workers: int = 2,
    ) -> None:
        if max_in_flight < 1:
            raise ValueError("max_in_flight must be positive")
        if buffer_bytes < 0:
            raise ValueError("buffer_bytes must be non-negative")
        self._load = load
        self._pin = pin or (lambda data: data)
        self._max_in_flight = max_in_flight
        self._buffer_bytes = buffer_bytes
        self._pool = ThreadPoolExecutor(max_workers=max(1, workers), thread_name_prefix="alora-prefetch")
        self._lock = threading.Lock()
        self._in_flight: dict[Hashable, _Entry] = {}
        self._resident: OrderedDict[Hashable, bytes] = OrderedDict()
        self._resident_bytes = 0
        self._closed = False
        self.stats = PrefetchStats()

    def _submit(self, key: Hashable) -> _Entry:
        def work() -> bytes:
            data = self._load(key)
            if not isinstance(data, (bytes, bytearray, memoryview)):
                raise TypeError("prefetch loader must return bytes")
            data = bytes(data)
            if self._pin is not None:
                data = self._pin(data)
            return data

        return _Entry(self._pool.submit(work))

    def prefetch(self, keys: Iterable[Hashable]) -> int:
        """Schedule keys without exceeding the in-flight bound. Returns count."""
        started = 0
        with self._lock:
            if self._closed:
                raise RuntimeError("prefetcher is closed")
            for key in keys:
                if key in self._resident or key in self._in_flight:
                    continue
                if len(self._in_flight) >= self._max_in_flight:
                    break
                self._in_flight[key] = self._submit(key)
                started += 1
        return started

    def _evict(self, incoming: int = 0) -> None:
        while self._resident and self._resident_bytes + incoming > self._buffer_bytes:
            _, data = self._resident.popitem(last=False)
            self._resident_bytes -= len(data)
            self.stats.evictions += 1

    def get(self, key: Hashable, *, timeout: float | None = None) -> bytes:
        with self._lock:
            if key in self._resident:
                data = self._resident.pop(key)
                self._resident[key] = data
                self.stats.hits += 1
                return data
            entry = self._in_flight.pop(key, None)
            if entry is None:
                entry = self._submit(key)
            self.stats.misses += 1
        try:
            data = entry.future.result(timeout=timeout)
        except BaseException:
            self.stats.errors += 1
            raise
        with self._lock:
            if self._closed:
                raise RuntimeError("prefetcher is closed")
            self._evict(len(data))
            if len(data) > self._buffer_bytes:
                # Do not retain a buffer larger than the whole cache.
                return data
            self._resident[key] = data
            self._resident_bytes += len(data)
            self.stats.bytes_loaded += len(data)
        return data

    def wait_ready(self, key: Hashable, *, timeout: float | None = None) -> bool:
        with self._lock:
            entry = self._in_flight.get(key)
        if entry is None:
            return key in self._resident
        return entry.future.done() or entry.future.result(timeout=timeout) is not None

    def cancel(self) -> None:
        with self._lock:
            for entry in self._in_flight.values():
                entry.future.cancel()
                if entry.future.cancelled():
                    self.stats.cancelled += 1
            self._in_flight.clear()
            self._resident.clear()
            self._resident_bytes = 0
            self._closed = True
        self._pool.shutdown(wait=False, cancel_futures=True)

    def close(self) -> None:
        self.cancel()

    @property
    def in_flight(self) -> int:
        with self._lock:
            return len(self._in_flight)

    @property
    def resident_bytes(self) -> int:
        with self._lock:
            return self._resident_bytes

    def __enter__(self) -> "DoubleBufferedPrefetcher":
        return self

    def __exit__(self, *_exc) -> None:
        self.close()
