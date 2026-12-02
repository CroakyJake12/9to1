#!/usr/bin/env python3
"""Measure the compute layer, never claim training speedup from a microbench.

Modes:
  --micro                 synthetic serial vs double-buffered prefetch
  --process PID --seconds N   read-only profile of a real running trainer

Both write JSON with explicit `kind` so a microbenchmark cannot be mistaken for
an end-to-end training result.
"""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import subprocess
import threading
import time

from .prefetch import DoubleBufferedPrefetcher


def _io(pid: int) -> tuple[int, int]:
    try:
        text = Path(f"/proc/{pid}/io").read_text()
    except OSError:
        return 0, 0
    read = write = 0
    for line in text.splitlines():
        key, _, value = line.partition(":")
        if key == "read_bytes":
            read = int(value)
        elif key == "write_bytes":
            write = int(value)
    return read, write


def micro(*, keys: int = 64, chunk_bytes: int = 1 << 20, delay_s: float = 0.002,
          workers: int = 4, buffer_bytes: int = 8 << 20) -> dict:
    """Synthetic serial vs prefetched loader. This is not a model benchmark."""
    calls = []

    def load(key):
        calls.append(key)
        time.sleep(delay_s)
        return b"x" * chunk_bytes

    start = time.perf_counter()
    serial = bytearray()
    for i in range(keys):
        serial.extend(load(i))
    serial_s = time.perf_counter() - start

    calls.clear()
    start = time.perf_counter()
    with DoubleBufferedPrefetcher(load, max_in_flight=workers, buffer_bytes=buffer_bytes,
                                  workers=workers) as p:
        p.prefetch(range(keys))
        # Consume in order while the next keys are already in flight.
        for i in range(keys):
            p.prefetch(range(i + 1, min(keys, i + 1 + workers)))
            p.get(i)
    prefetch_s = time.perf_counter() - start
    return {
        "kind": "synthetic_io_microbenchmark",
        "note": "Not training throughput. A real end-to-end step benchmark is required before promotion.",
        "keys": keys, "chunk_bytes": chunk_bytes, "delay_s": delay_s,
        "workers": workers, "serial_s": round(serial_s, 6),
        "prefetch_s": round(prefetch_s, 6),
        "serial_mib_s": round((keys * chunk_bytes / (1 << 20)) / serial_s, 3) if serial_s else 0.0,
        "prefetch_mib_s": round((keys * chunk_bytes / (1 << 20)) / prefetch_s, 3) if prefetch_s else 0.0,
        "micro_speedup": round(serial_s / prefetch_s, 3) if prefetch_s else 0.0,
    }


def profile_process(pid: int, seconds: float, gpu_uuid: str | None = None) -> dict:
    """Read-only full-process I/O and GPU telemetry; does not attach a profiler."""
    start = time.perf_counter()
    io0 = _io(pid)
    samples = []
    while time.perf_counter() - start < seconds:
        temp = used = util = power = 0.0
        if gpu_uuid:
            try:
                text = subprocess.check_output([
                    "nvidia-smi", "--id=" + gpu_uuid,
                    "--query-gpu=temperature.gpu,memory.used,utilization.gpu,power.draw",
                    "--format=csv,noheader,nounits"], text=True, timeout=4).strip()
                temp, used, util, power = (float(x.strip()) for x in text.split(","))
            except (OSError, subprocess.SubprocessError, ValueError):
                pass
        with open(f"/proc/{pid}/status") as fh:
            rss = next((int(line.split()[1]) / 1024 for line in fh if line.startswith("VmRSS:")), 0.0)
        samples.append({"t": time.perf_counter() - start, "temp_c": temp, "vram_mib": used,
                        "util_pct": util, "power_w": power, "rss_mib": rss})
        time.sleep(0.25)
    io1 = _io(pid)
    wall = max(1e-9, time.perf_counter() - start)
    read = max(0, io1[0] - io0[0])
    write = max(0, io1[1] - io0[1])
    return {
        "kind": "external_process_profile",
        "note": "Read-only observation of an existing trainer; not a speedup claim.",
        "pid": pid, "seconds": round(wall, 3),
        "read_bytes": read, "write_bytes": write,
        "read_mib_s": round((read / (1 << 20)) / wall, 3),
        "write_mib_s": round((write / (1 << 20)) / wall, 3),
        "gpu_util_avg_pct": round(sum(s["util_pct"] for s in samples) / len(samples), 2) if samples else 0.0,
        "gpu_util_max_pct": max((s["util_pct"] for s in samples), default=0.0),
        "temp_max_c": max((s["temp_c"] for s in samples), default=0.0),
        "vram_max_mib": max((s["vram_mib"] for s in samples), default=0.0),
        "power_avg_w": round(sum(s["power_w"] for s in samples) / len(samples), 2) if samples else 0.0,
        "rss_max_mib": max((s["rss_mib"] for s in samples), default=0.0),
        "samples": len(samples),
    }


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--micro", action="store_true")
    parser.add_argument("--process", type=int)
    parser.add_argument("--seconds", type=float, default=5.0)
    parser.add_argument("--gpu-uuid", default="GPU-6cc11d2c-f0b1-4c95-d8f6-bfc3832655c2")
    parser.add_argument("--keys", type=int, default=64)
    parser.add_argument("--chunk-bytes", type=int, default=1 << 20)
    parser.add_argument("--out")
    args = parser.parse_args()
    result = {}
    if args.micro:
        result["micro"] = micro(keys=args.keys, chunk_bytes=args.chunk_bytes)
    if args.process:
        result["process"] = profile_process(args.process, args.seconds, args.gpu_uuid)
    text = json.dumps(result, indent=2, sort_keys=True)
    print(text)
    if args.out:
        Path(args.out).write_text(text + "\n")


if __name__ == "__main__":
    main()
