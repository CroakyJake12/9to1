"""Opt-in runner reload: pin inputs and seal evidence, never self-authorize reuse."""
from __future__ import annotations
import hashlib
import os
from pathlib import Path
from custody.artifacts import _open_regular, create_directory
from .workflow import canonical, read_json, reload_policy, _write


def _startup_guard(job, limits):
    # Preparation precedes compute permits. Respect existing supervisor control.
    command = read_json(job.control_path, limit=65536)
    if command.get("job") != job.job_id or command.get("action") not in {"wait", "run"}:
        return False
    with Path("/proc/meminfo").open() as stream:
        available = next((int(line.split()[1]) * 1024 for line in stream
                          if line.startswith("MemAvailable:")), None)
    fs = os.statvfs(job.output)
    return (available is not None
            and available >= limits["min_free_ram_mib"] * 1024**2
            and fs.f_bavail * fs.f_frsize >= limits["checkpoint_reserve_bytes"])


def reload_options(spec, job):
    policy = reload_policy(spec["settings"], spec["shards"])
    if policy is None:
        return {}
    receipts = {}
    for name, pin in policy["receipts"].items():
        with _open_regular(Path(pin["path"])) as stream:
            raw = stream.read(65537)
        if len(raw) > 65536 or hashlib.sha256(raw).hexdigest() != pin["sha256"]:
            raise ValueError("Reload input receipt changed after deployment verification")
        receipts[name] = (raw, pin["sha256"])
    return {"reload_guard": lambda: _startup_guard(job, spec["limits"]),
            "reload_receipts": receipts, "trusted_local_reload": policy["trusted_local"]}


def seal_reload_evidence(weights, output, shards):
    reports = weights.reload_reports
    summary = {"schema": 1, "enabled": bool(reports),
               "fresh_full_file_hash_verified": False, "shards": {}}
    if not reports:
        return summary
    expected = {Path(pin["path"]).name for pin in shards}
    if set(reports) != expected:
        raise ValueError("Incomplete verified reload evidence")
    directory = Path(output) / "verified-reload"
    create_directory(directory, exclusive=True)
    for index, name in enumerate(sorted(reports)):
        report = reports[name]
        raw, digest = report["receipt"], report["receipt_sha256"]
        if hashlib.sha256(raw).hexdigest() != digest:
            raise ValueError("Reload evidence changed before publication")
        pin = _write(directory / f"shard-{index}.json", raw)
        if pin["sha256"] != digest:
            raise ValueError("Published reload evidence differs from loader receipt")
        summary["shards"][name] = {**{k: report[k] for k in
            ("mode", "bytes_hashed", "elapsed_seconds", "fresh_full_file_hash_verified")},
            "receipt": pin}
    summary["fresh_full_file_hash_verified"] = all(
        value["fresh_full_file_hash_verified"] for value in summary["shards"].values())
    _write(directory / "manifest.json", canonical(summary) + b"\n")
    return summary
