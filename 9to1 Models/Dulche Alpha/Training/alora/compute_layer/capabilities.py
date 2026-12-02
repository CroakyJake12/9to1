"""Read-only hardware capability discovery and safe pool admission.

This module deliberately does not import Torch and never allocates GPU memory.
It turns already-authorised, observable hardware state into a backend choice and
an explicit budget. The caller still owns the actual compute permit.
"""
from __future__ import annotations

from dataclasses import dataclass
import json
import os
from pathlib import Path
import shutil
import subprocess

RTX_UUID = "GPU-6cc11d2c-f0b1-4c95-d8f6-bfc3832655c2"
VOLTA_UUID = "GPU-b15521a1-14ac-96c1-7166-44abeb5db769"
MIB = 1024 * 1024


@dataclass(frozen=True, slots=True)
class Gpu:
    uuid: str
    name: str
    total_mib: int
    used_mib: int
    temp_c: float
    utilization_pct: float
    power_w: float
    power_limit_w: float | None
    visible: bool

    @property
    def free_mib(self) -> int:
        return max(0, self.total_mib - self.used_mib)


@dataclass(frozen=True, slots=True)
class Cpu:
    threads: int
    available_ram_mib: int
    total_ram_mib: int


@dataclass(frozen=True, slots=True)
class Storage:
    free_bytes: int
    read_bytes: int
    write_bytes: int


@dataclass(frozen=True, slots=True)
class Pool:
    gpus: tuple[Gpu, ...]
    cpu: Cpu
    storage: Storage
    thermal_halted: bool
    source: str = "live"


@dataclass(frozen=True, slots=True)
class Admission:
    allowed: bool
    backend: str
    device_uuid: str | None
    vram_mib: int
    threads: int
    reasons: tuple[str, ...]
    pool: Pool


def _int(value: str, default: int = 0) -> int:
    try:
        return int(float(value.strip()))
    except (TypeError, ValueError):
        return default


def _float(value: str, default: float = 0.0) -> float:
    try:
        return float(value.strip())
    except (TypeError, ValueError):
        return default


def parse_nvidia_smi(text: str, visible_uuids: set[str] | None = None) -> tuple[Gpu, ...]:
    """Parse the five-field CSV query used by the existing thermal guard.

    Fields: uuid, name, temperature.gpu, memory.used, memory.total,
    utilization.gpu, power.draw, power.limit.
    """
    gpus = []
    for line in text.splitlines():
        line = line.strip()
        if not line or line.lower().startswith("uuid"):
            continue
        parts = [p.strip() for p in line.split(",")]
        if len(parts) < 8:
            continue
        uuid, name = parts[0], parts[1]
        if visible_uuids is not None and uuid not in visible_uuids:
            continue
        gpus.append(Gpu(
            uuid=uuid,
            name=name,
            total_mib=_int(parts[3 + 1]),
            used_mib=_int(parts[2 + 1]),
            temp_c=_float(parts[2]),
            utilization_pct=_float(parts[4 + 1]),
            power_w=_float(parts[5 + 1]),
            power_limit_w=_float(parts[6 + 1]) or None,
            visible=True,
        ))
    return tuple(gpus)


def read_meminfo(path: Path = Path("/proc/meminfo")) -> tuple[int, int]:
    values = {}
    for line in path.read_text().splitlines():
        key, _, rest = line.partition(":")
        values[key] = _int(rest.split()[0]) if rest.split() else 0
    return values.get("MemAvailable", 0), values.get("MemTotal", 0)


def read_self_io(path: Path = Path("/proc/self/io")) -> tuple[int, int]:
    read = write = 0
    if path.exists():
        for line in path.read_text().splitlines():
            key, _, value = line.partition(":")
            if key == "read_bytes":
                read = _int(value)
            elif key == "write_bytes":
                write = _int(value)
    return read, write


def read_thermal_guard(path: Path | None = None) -> tuple[bool, dict]:
    path = path or Path.home() / "strata-run" / "thermal_guard_status.json"
    if not path.exists():
        return False, {}
    try:
        data = json.loads(path.read_text())
    except (OSError, ValueError):
        return False, {}
    v100 = (data.get("devices") or {}).get("v100") or {}
    return bool(data.get("halted") or v100.get("halted")), data


def discover(*, nvidia_smi: str | None = None, disk_root: Path = Path(".")) -> Pool:
    """Read live state. `nvidia_smi` can be injected for tests."""
    if nvidia_smi is None:
        try:
            nvidia_smi = subprocess.check_output([
                "nvidia-smi",
                "--query-gpu=uuid,name,temperature.gpu,memory.used,memory.total,"
                "utilization.gpu,power.draw,power.limit",
                "--format=csv,noheader,nounits"], text=True, timeout=5)
        except (OSError, subprocess.SubprocessError):
            nvidia_smi = ""
    gpus = parse_nvidia_smi(nvidia_smi)
    available, total = read_meminfo()
    read_bytes, write_bytes = read_self_io()
    usage = shutil.disk_usage(disk_root)
    halted, _ = read_thermal_guard()
    return Pool(
        gpus=gpus,
        cpu=Cpu(threads=os.cpu_count() or 1, available_ram_mib=available, total_ram_mib=total),
        storage=Storage(free_bytes=usage.free, read_bytes=read_bytes, write_bytes=write_bytes),
        thermal_halted=halted,
        source="live" if gpus else "cpu_only",
    )


def admit(
    pool: Pool,
    *,
    vram_request_mib: int = 8192,
    min_ram_mib: int = 16_384,
    min_disk_free_bytes: int = 1 << 30,
    max_temp_c: float = 68.0,
    stop_temp_c: float = 80.0,
    allow_volta: bool = False,
    threads: int = 2,
) -> Admission:
    """Choose the safest backend and bound; never evict or reset a device."""
    reasons: list[str] = []
    if pool.thermal_halted:
        reasons.append("thermal guard reports halted")
    if pool.cpu.available_ram_mib < min_ram_mib:
        reasons.append(f"RAM {pool.cpu.available_ram_mib} MiB < {min_ram_mib} MiB")
    if pool.storage.free_bytes < min_disk_free_bytes:
        reasons.append(f"disk {pool.storage.free_bytes} < {min_disk_free_bytes}")
    if reasons:
        return Admission(False, "cpu", None, 0, max(1, min(threads, pool.cpu.threads)), tuple(reasons), pool)

    rtx = next((g for g in pool.gpus if g.uuid == RTX_UUID and g.visible), None)
    if rtx is not None and rtx.temp_c < max_temp_c and rtx.free_mib >= vram_request_mib:
        return Admission(True, "sm120", rtx.uuid, vram_request_mib,
                         max(1, min(threads, pool.cpu.threads)), (), pool)

    volta = next((g for g in pool.gpus if g.uuid == VOLTA_UUID and g.visible), None)
    if allow_volta and volta is not None and volta.temp_c < stop_temp_c and volta.free_mib >= vram_request_mib:
        return Admission(True, "volta", volta.uuid, vram_request_mib,
                         max(1, min(threads, pool.cpu.threads)), (), pool)

    reasons.append("no admitted GPU budget; CPU fallback")
    return Admission(True, "cpu", None, 0, max(1, min(threads, pool.cpu.threads)), tuple(reasons), pool)
