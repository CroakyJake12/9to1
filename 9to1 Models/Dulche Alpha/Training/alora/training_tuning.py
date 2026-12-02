"""Persistent evidence-bound Train tuning; never grants a resource lease.

Only physically qualified observations with a separately pinned receipt may
be selected. The live device budget and admission gate remain authoritative.
Changing any identity field invalidates prior tuning. No GPU import.
"""
from __future__ import annotations

import hashlib
import json
import math
import os
from pathlib import Path
import re
import stat
import tempfile

_SHA = re.compile(r"[0-9a-f]{64}")
_KEYS = {"model", "adapter", "tokenizer", "runtime", "driver", "device",
         "training_contract", "workload"}

def _digest(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True, separators=(",", ":"),
                                     allow_nan=False).encode()).hexdigest()

def _identity(value):
    if type(value) is not dict or set(value) != _KEYS:
        raise ValueError("Exact tuning identity required")
    if any(type(v) is not str or not v or any(ord(c) < 32 for c in v)
           for v in value.values()):
        raise ValueError("Invalid identity")
    for k in _KEYS - {"driver", "device"}:
        if not _SHA.fullmatch(value[k]):
            raise ValueError("Expected immutable identity digest")
    return dict(value)

def _candidate(value):
    fields = {"cache_bytes", "prefetch_depth", "convolution", "gated_delta",
              "supervised_tokens", "seconds", "receipt_sha256"}
    if type(value) is not dict or set(value) != fields:
        raise ValueError("Exact measurement required")
    for k in ("cache_bytes", "prefetch_depth"):
        if type(value[k]) is not int or value[k] < 0:
            raise ValueError("Invalid nonnegative setting")
    if type(value["supervised_tokens"]) is not int or value["supervised_tokens"] <= 0:
        raise ValueError("Invalid measured tokens")
    if type(value["seconds"]) not in (int, float) or not math.isfinite(value["seconds"]) or value["seconds"] <= 0:
        raise ValueError("Invalid measured duration")
    for k in ("convolution", "gated_delta"):
        if type(value[k]) is not str or not value[k]:
            raise ValueError("Missing capability identity")
    if type(value["receipt_sha256"]) is not str or not _SHA.fullmatch(value["receipt_sha256"]):
        raise ValueError("Missing evidence digest")
    return dict(value)

def make_record(identity, observations):
    """Build an immutable observation record; recording does not qualify it."""
    data = {"schema": 1, "identity": _identity(identity),
            "observations": [_candidate(v) for v in observations]}
    return {**data, "sha256": _digest(data)}

def _read_record_bytes(path):
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, "rb") as stream:
        if not stat.S_ISREG(os.fstat(stream.fileno()).st_mode):
            raise ValueError("Tuning record must be a regular file")
        return stream.read()

def save_record(directory, record):
    """Create by content digest, never overwrite another observation."""
    checked = make_record(record["identity"], record["observations"])
    if checked != record or _digest({k:v for k,v in record.items() if k != "sha256"}) != checked["sha256"]:
        raise ValueError("Invalid tuning record")
    root = Path(directory)
    root.mkdir(mode=0o700, parents=True, exist_ok=True)
    path = root / (record["sha256"] + ".json")
    data = json.dumps(record, sort_keys=True, allow_nan=False).encode() + b"\n"
    fd, temporary = tempfile.mkstemp(prefix=".tuning-", dir=root)
    try:
        with os.fdopen(fd, "wb") as stream:
            stream.write(data)
            stream.flush()
            os.fsync(stream.fileno())
        try:
            os.link(temporary, path)
        except FileExistsError:
            if _read_record_bytes(path) != data:
                raise ValueError("Conflicting immutable tuning record")
        dirfd = os.open(root, os.O_RDONLY | os.O_DIRECTORY)
        try:
            os.fsync(dirfd)
        finally:
            os.close(dirfd)
    finally:
        os.unlink(temporary)
    return path

def choose_record(path, *, expected_digest, identity, live_cache_allowance,
                  qualified_receipts, supported_convolution, supported_gated_delta,
                  allowed_prefetch_depth):
    """Return an exact previously qualified setting or None (reference fallback).

    Caller supplies independently validated receipt digests for this exact
    workload and live capabilities/allowances. Never extrapolate a measured
    setting to a different budget, device, depth, or kernel.
    """
    try:
        if type(expected_digest) is not str or not _SHA.fullmatch(expected_digest):
            return None
        if any(type(v) is not int or v < 0 for v in (live_cache_allowance, allowed_prefetch_depth)):
            return None
        p = Path(path)
        if p.is_symlink() or p.name != expected_digest + ".json":
            return None
        record = json.loads(_read_record_bytes(p))
        checked = make_record(record["identity"], record["observations"])
        if (record != checked or record["sha256"] != expected_digest
                or _digest({k:v for k,v in record.items() if k != "sha256"}) != expected_digest
                or record["identity"] != _identity(identity)):
            return None
        usable = [v for v in checked["observations"]
                  if v["receipt_sha256"] in qualified_receipts
                  and v["cache_bytes"] <= live_cache_allowance
                  and v["prefetch_depth"] <= allowed_prefetch_depth
                  and v["convolution"] in supported_convolution
                  and v["gated_delta"] in supported_gated_delta]
        if not usable:
            return None
        return dict(max(usable, key=lambda v: (v["supervised_tokens"] / v["seconds"],
                                              -v["cache_bytes"], -v["prefetch_depth"])))
    except (OSError, ValueError, TypeError, KeyError, OverflowError, RecursionError):
        return None
