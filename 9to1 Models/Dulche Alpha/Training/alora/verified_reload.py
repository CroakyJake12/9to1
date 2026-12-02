"""Guarded full shard verification with explicit, pinned reload receipts.

A previous digest is reusable only for the same trusted local Linux file,
same boot/mount namespace and unchanged descriptor/path metadata. This is an
owner-controlled filesystem optimization, not protection against privileged
filesystem manipulation. Untrusted or unsupported storage always rehashes.
The historical model identity and checkpoint schema are not changed.
"""
from __future__ import annotations

import hashlib
import hmac
import json
import os
from pathlib import Path
import re
import stat
import sys
import time

from custody.artifacts import checked_path

_SHA = re.compile(r"[0-9a-f]{64}")
_CHUNK = 1024 * 1024
# Only local filesystems with normal Linux inode/ctime semantics.
_LOCAL_FILESYSTEMS = {"ext4", "xfs", "btrfs"}


def _encode(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"),
                      ensure_ascii=True, allow_nan=False).encode("ascii")


def _fingerprint(info):
    if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
        raise ValueError("Reload verification requires an unaliased regular file")
    return {name: getattr(info, name) for name in (
        "st_dev", "st_ino", "st_size", "st_mtime_ns", "st_ctime_ns",
        "st_mode", "st_uid", "st_gid", "st_nlink")}


def _stable(path, stream, expected=None):
    first = _fingerprint(os.fstat(stream.fileno()))
    named = _fingerprint(checked_path(path, directory=False))
    second = _fingerprint(os.fstat(stream.fileno()))
    if first != named or first != second or (expected is not None and first != expected):
        raise ValueError("Shard identity changed during reload verification")
    return first


def _local_scope(stream, identity):
    # Unsupported platforms, writable shared files and unrecognized mounts
    # never get a fast path. A caller must additionally trust this local store.
    if (sys.platform != "linux" or identity["st_uid"] not in (0, os.geteuid())
            or identity["st_mode"] & (stat.S_IWGRP | stat.S_IWOTH)):
        return None
    try:
        boot = Path("/proc/sys/kernel/random/boot_id").read_text().strip()
        ns = os.stat("/proc/self/ns/mnt")
        info = Path(f"/proc/self/fdinfo/{stream.fileno()}").read_text()
        mount_id = next(line.split()[1] for line in info.splitlines()
                        if line.startswith("mnt_id:"))
        row = next(line for line in Path("/proc/self/mountinfo").read_text().splitlines()
                   if line.split()[0] == mount_id)
        left, right = row.split(" - ", 1)
        fs = right.split()[0]
        major_minor = f'{os.major(identity["st_dev"])}:{os.minor(identity["st_dev"])}'
        if not boot or fs not in _LOCAL_FILESYSTEMS or left.split()[2] != major_minor:
            return None
        return {"boot": boot, "namespace": [ns.st_dev, ns.st_ino],
                "mount_id": mount_id, "filesystem": fs, "device": major_minor}
    except (OSError, ValueError, IndexError, StopIteration):
        return None


def _guard(guard):
    if guard() is False:
        raise RuntimeError("Reload resource admission withdrawn")


def verify_open_shard(path, stream, *, expected_sha256, expected_size, guard,
                      prior_receipt=None, prior_sha256=None, trusted_local=False):
    """Verify the same descriptor that will be mapped, never a reopened path.

    A trusted caller supplies a separately pinned raw receipt from a prior
    full verification. Invalid, missing, stale or untrusted proof forces a
    guarded full SHA-256; a content mismatch refuses the model. Returned
    receipt bytes can be sealed using the existing artifact custody service.
    No implicit trust in a cache file, no file mutation, no GPU work.
    """
    path = Path(path)
    if (type(expected_sha256) is not str or not _SHA.fullmatch(expected_sha256)
            or type(expected_size) is not int or expected_size <= 0
            or not callable(guard) or type(trusted_local) is not bool):
        raise ValueError("Exact shard size, SHA-256, and resource guard required")
    started = time.monotonic()
    _guard(guard)
    identity = _stable(path, stream)
    if identity["st_size"] != expected_size:
        raise ValueError("Shard size differs from its pinned identity")
    scope = _local_scope(stream, identity) if trusted_local else None
    record = {"schema": 1, "kind": "alora-full-shard-verification",
              "path": str(path), "sha256": expected_sha256,
              "size_bytes": expected_size, "stat": identity, "scope": scope}
    canonical = _encode(record)
    proof = hashlib.sha256(canonical).hexdigest()
    # Exact canonical comparison avoids trusting a receipt's self-described
    # identity, accepting duplicate JSON fields, or parsing unbounded data.
    reuse = (scope is not None and type(prior_receipt) is bytes
             and type(prior_sha256) is str and _SHA.fullmatch(prior_sha256)
             and hmac.compare_digest(prior_sha256, proof)
             and hmac.compare_digest(prior_receipt, canonical))
    count = 0
    if not reuse:
        digest = hashlib.sha256()
        original = stream.tell()
        try:
            stream.seek(0)
            while count < expected_size:
                _guard(guard)
                chunk = stream.read(min(_CHUNK, expected_size - count))
                if not chunk:
                    raise ValueError("Shard ended before its pinned size")
                digest.update(chunk)
                count += len(chunk)
            if stream.read(1):
                raise ValueError("Shard grew during full verification")
        finally:
            stream.seek(original)
        if not hmac.compare_digest(digest.hexdigest(), expected_sha256):
            raise ValueError("Full shard SHA-256 differs from its pinned identity")
    _guard(guard)
    _stable(path, stream, identity)
    if scope != (_local_scope(stream, identity) if trusted_local else None):
        raise ValueError("Shard mount identity changed during verification")
    return {"receipt": canonical, "receipt_sha256": proof,
            "mode": "pinned_unchanged_local_receipt" if reuse else "full_sha256",
            "fresh_full_file_hash_verified": not reuse,
            "bytes_hashed": count, "elapsed_seconds": time.monotonic() - started}
