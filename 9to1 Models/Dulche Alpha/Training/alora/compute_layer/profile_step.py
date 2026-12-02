"""Whole-step profiling: wall time, tokens, disk reads, VRAM, power and temp.

This is a measurement helper, not a speedup claim. It reads the real process
I/O counters and the GPU's own telemetry; Torch and CUDA events are used only
when already available. No allocation or device reset happens here.
"""
from __future__ import annotations

from dataclasses import dataclass
import json
import os
from pathlib import Path
import subprocess
import time
from typing import Callable

MIB = 1024 * 1024


@dataclass(frozen=True, slots=True)
class StepMetrics:
    wall_s: float
    tokens: int
    tokens_per_s: float
    read_bytes: int
    write_bytes: int
    peak_vram_mib: float
    gpu_util_pct: float
    power_w: float
    temp_c: float
    ram_available_mib: float


def _read_proc_io(path: Path = Path("/proc/self/io")) -> tuple[int, int]:
    read = write = 0
    try:
        for line in path.read_text().splitlines():
            key, _, value = line.partition(":")
            if key == "read_bytes":
                read = int(value)
            elif key == "write_bytes":
                write = int(value)
    except (OSError, ValueError):
        pass
    return read, write


def _read_mem(path: Path = Path("/proc/meminfo")) -> float:
    try:
        for line in path.read_text().splitlines():
            if line.startswith("MemAvailable:"):
                return int(line.split()[1]) / 1024
    except (OSError, ValueError):
        pass
    return 0.0


def _gpu_query(uuid: str, runner: Callable[..., str] | None = None) -> tuple[float, float, float, float]:
    runner = runner or (lambda *a, **k: subprocess.check_output(*a, **k, text=True, timeout=5))
    try:
        text = runner([
            "nvidia-smi", "--id=" + uuid,
            "--query-gpu=temperature.gpu,memory.used,utilization.gpu,power.draw",
            "--format=csv,noheader,nounits"])
        parts = [p.strip() for p in text.strip().split(",")]
        return float(parts[0]), float(parts[1]), float(parts[2]), float(parts[3])
    except (OSError, subprocess.SubprocessError, ValueError, IndexError):
        return 0.0, 0.0, 0.0, 0.0


class StepProfiler:
    """Measure one full step around the caller's existing compute block.

    Usage:
        with profiler.step(tokens=len(ids)) as m:
            run_forward_backward_and_optimizer()
        metrics = m.metrics
    The profiler never enters the compute scope itself; the trainer keeps its
    existing permit callback and single-owner lock.
    """

    def __init__(self, *, gpu_uuid: str | None = None, clock: Callable[[], float] = time.perf_counter,
                 io_reader: Callable[[], tuple[int, int]] = _read_proc_io,
                 mem_reader: Callable[[], float] = _read_mem,
                 gpu_reader: Callable[[], tuple[float, float, float, float]] | None = None) -> None:
        self.gpu_uuid = gpu_uuid
        self.clock = clock
        self.io_reader = io_reader
        self.mem_reader = mem_reader
        self.gpu_reader = gpu_reader or (lambda: _gpu_query(gpu_uuid) if gpu_uuid else (0.0, 0.0, 0.0, 0.0))

    def step(self, tokens: int):
        return _StepContext(self, max(0, int(tokens)))


class _StepContext:
    def __init__(self, profiler: StepProfiler, tokens: int) -> None:
        self.p = profiler
        self.tokens = tokens
        self.metrics: StepMetrics | None = None
        self._start = 0.0
        self._io0 = (0, 0)
        self._peak_vram = 0.0

    def __enter__(self) -> "_StepContext":
        self._start = self.p.clock()
        self._io0 = self.p.io_reader()
        return self

    def __exit__(self, exc_type, exc, _tb) -> None:
        wall = max(0.0, self.p.clock() - self._start)
        read, write = self.p.io_reader()
        temp, vram, util, power = self.p.gpu_reader()
        self.metrics = StepMetrics(
            wall_s=wall,
            tokens=self.tokens,
            tokens_per_s=(self.tokens / wall) if wall > 0 else 0.0,
            read_bytes=max(0, read - self._io0[0]),
            write_bytes=max(0, write - self._io0[1]),
            peak_vram_mib=self._peak_vram or vram,
            gpu_util_pct=util,
            power_w=power,
            temp_c=temp,
            ram_available_mib=self.p.mem_reader(),
        )


def read_trainer_progress(path: Path) -> dict:
    """Read the trainer's status JSON without importing the trainer."""
    try:
        return json.loads(path.read_text())
    except (OSError, ValueError):
        return {}
