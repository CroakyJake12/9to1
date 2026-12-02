"""Dedicated ALORA compute layer: discovery, residency, prefetch, profiling.

This package is intentionally import-light. It does not import Torch, allocate
GPU memory, or start a trainer. The authoritative ALORA trainer keeps its
single-owner compute permit and checkpoint custody.
"""
from .backend import CpuBackend, Sm120Backend, VoltaBackend, backend_for
from .capabilities import Admission, Cpu, Gpu, Pool, Storage, admit, discover
from .prefetch import DoubleBufferedPrefetcher, PrefetchStats
from .profile_step import StepMetrics, StepProfiler
from .residency import ResidencyPlan, plan_from_profile, plan_residency

__all__ = [
    "Admission", "Cpu", "Gpu", "Pool", "Storage", "admit", "discover",
    "ResidencyPlan", "plan_residency", "plan_from_profile",
    "DoubleBufferedPrefetcher", "PrefetchStats",
    "StepMetrics", "StepProfiler",
    "CpuBackend", "Sm120Backend", "VoltaBackend", "backend_for",
]
