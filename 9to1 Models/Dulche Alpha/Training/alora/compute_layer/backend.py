"""Extensible backend interface for the dedicated compute layer.

A backend is a thin policy object: it names the hardware, declares what it can
execute, and exposes a prefetch loader factory. It intentionally does not load
models or allocate memory. That keeps the layer usable from CPU tests and lets
the trainer keep its existing single-owner compute permit.
"""
from __future__ import annotations

from dataclasses import dataclass
from typing import Callable, Protocol, runtime_checkable

from .capabilities import Admission, RTX_UUID, VOLTA_UUID


@runtime_checkable
class ComputeBackend(Protocol):
    name: str
    device_uuid: str | None

    def supports(self) -> set[str]: ...
    def prefetch_factory(self, load: Callable[[object], bytes]) -> Callable[..., object]: ...


@dataclass(frozen=True, slots=True)
class _Base:
    device_uuid: str | None = None
    vram_mib: int = 0

    def supports(self) -> set[str]:
        return {"load", "prefetch"}


@dataclass(frozen=True, slots=True)
class Sm120Backend(_Base):
    name: str = "sm120"

    def prefetch_factory(self, load):
        from .prefetch import DoubleBufferedPrefetcher
        return lambda **kwargs: DoubleBufferedPrefetcher(load, **kwargs)


@dataclass(frozen=True, slots=True)
class VoltaBackend(_Base):
    name: str = "volta"

    def prefetch_factory(self, load):
        from .prefetch import DoubleBufferedPrefetcher
        # Volta is a separate VM route. It gets its own bounded cache; the
        # caller must still supply the remote head/client.
        return lambda **kwargs: DoubleBufferedPrefetcher(load, **kwargs)


@dataclass(frozen=True, slots=True)
class CpuBackend(_Base):
    name: str = "cpu"

    def prefetch_factory(self, load):
        from .prefetch import DoubleBufferedPrefetcher
        return lambda **kwargs: DoubleBufferedPrefetcher(load, **kwargs)


def backend_for(admission: Admission) -> ComputeBackend:
    """Select the admitted backend; CPU is the explicit safe fallback."""
    if not admission.allowed:
        return CpuBackend()
    if admission.backend == "sm120" and admission.device_uuid == RTX_UUID:
        return Sm120Backend(device_uuid=admission.device_uuid, vram_mib=admission.vram_mib)
    if admission.backend == "volta" and admission.device_uuid == VOLTA_UUID:
        return VoltaBackend(device_uuid=admission.device_uuid, vram_mib=admission.vram_mib)
    return CpuBackend()
