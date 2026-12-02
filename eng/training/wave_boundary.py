"""W9 bounded-wave custody helpers. No GPU grants, scheduler or process control.

Use under the existing owning arbiter/lock. The ALORA custody publisher must
still decode/validate optimizer, RNG, cursor, adapter and execution identity.
This module pins a fixed absolute target and disallows silent checkpoint
fallback or replay of the frozen Wave001.
"""
from __future__ import annotations
from dataclasses import dataclass
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import stat

FROZEN_MANIFEST = "45e335465673041d6aa994b17ffcf2f148beb160d529785c5d305949a394825f"
SEED_STEP = 502
SEED_SHA = "8f3c9db131d5f240b0801e46606bee6727c6a69294cff0d6be0d7b0b3485f529"
STOP_UTC = int(datetime(2026, 11, 29, 21, tzinfo=timezone.utc).timestamp())
SHA = re.compile(r"[0-9a-f]{64}")
MAX_CHECKPOINT = 64 * 1024 * 1024


def digest(data):
    return hashlib.sha256(data).hexdigest()


def is_digest(value):
    return isinstance(value, str) and SHA.fullmatch(value) is not None


def integer(value):
    return type(value) is int


def read_pinned(path, expected, limit):
    """Read one regular FD; refuse symlink, substitution or growth."""
    if not is_digest(expected):
        raise ValueError("missing exact content pin")
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, "rb") as f:
        before = os.fstat(f.fileno())
        if not stat.S_ISREG(before.st_mode) or not 0 < before.st_size <= limit:
            raise ValueError("unsupported pinned file")
        data = f.read(limit + 1)
        after = os.fstat(f.fileno())
        current = os.stat(path, follow_symlinks=False)
        identity = lambda s: (s.st_dev, s.st_ino, s.st_size, s.st_mtime_ns, s.st_ctime_ns)
        if (identity(before) != identity(after) or identity(after) != identity(current)
                or len(data) != before.st_size or digest(data) != expected):
            raise ValueError("pinned file changed or digest mismatch")
    return data


@dataclass(frozen=True)
class WavePlan:
    request_sha: str
    manifest_sha: str
    profile_sha: str
    admitted_train_rows: int
    target_step: int
    stop_utc: int

    def __post_init__(self):
        if not all(is_digest(x) for x in (self.request_sha, self.manifest_sha, self.profile_sha)):
            raise ValueError("missing request, manifest or profile identity")
        if self.manifest_sha == FROZEN_MANIFEST:
            raise ValueError("frozen Wave001 must not be replayed")
        if (not integer(self.admitted_train_rows) or self.admitted_train_rows <= 0
                or not integer(self.target_step)
                or not SEED_STEP < self.target_step <= SEED_STEP + self.admitted_train_rows):
            raise ValueError("initial new-wave target must be bounded by one pass of admitted rows")
        if not integer(self.stop_utc) or not 0 < self.stop_utc <= STOP_UTC:
            raise ValueError("training deadline exceeds owner window")

    @property
    def sha(self):
        return digest(json.dumps(self.__dict__, sort_keys=True, separators=(",", ":")).encode())

    def verify_request(self, request_path):
        req = json.loads(read_pinned(request_path, self.request_sha, 4 * 1024 * 1024))
        if (req["dataset"]["manifest"]["sha256"] != self.manifest_sha
                or req["profile_record_sha256"] != self.profile_sha
                or not integer(req["settings"]["target_updates"])
                or req["settings"]["target_updates"] != self.target_step - SEED_STEP):
            raise ValueError("request differs from captured wave target/identity")
        # This is only an identity check; existing GPU workflow must validate
        # authorization, full corpus, profile and tokenizer independently.
        read_pinned(req["dataset"]["manifest"]["path"], self.manifest_sha, 64 * 1024 * 1024)
        return req

    def next_update(self, steps):
        if not integer(steps) or not SEED_STEP <= steps <= self.target_step:
            raise ValueError("checkpoint outside captured wave")
        return steps + 1 if steps < self.target_step else None


def verified_receipt(receipt, *, allowed_root, plan=None):
    if type(receipt) is not dict:
        raise ValueError("checkpoint receipt required")
    steps, sha = receipt.get("steps"), receipt.get("sha256")
    if not integer(steps) or not is_digest(sha):
        raise ValueError("invalid checkpoint identity")
    if plan is None:
        if (steps, sha) != (SEED_STEP, SEED_SHA):
            raise ValueError("wrong preserved 502-update seed")
    else:
        plan.next_update(steps)
        if (receipt.get("wave_plan_sha256") != plan.sha
                or receipt.get("request_sha256") != plan.request_sha
                or receipt.get("dataset_manifest_sha256") != plan.manifest_sha):
            raise ValueError("checkpoint not bound to this wave")
    root = Path(allowed_root).resolve(strict=True)
    path = Path(receipt["path"])
    # Reject all path aliases, not merely the final symlink.
    if not path.is_absolute() or path.resolve(strict=True) != path or root not in path.parents:
        raise ValueError("checkpoint outside exact custody root")
    payload = read_pinned(path, sha, MAX_CHECKPOINT)
    return {"steps": steps, "sha256": sha, "size_bytes": len(payload), "path": str(path)}


def select_resume(*, plan, latest_receipt, seed_receipt, seed_root, wave_root, unstarted=False):
    """No discovery by highest step, no silent fallback on malformed latest.

    Caller must read the latest receipt under the owning lock and pass None
    ONLY if this is a provably unstarted wave. A missing latest in an existing
    attempt must be treated as recovery-required by the controller.
    """
    if latest_receipt is None:
        if unstarted is not True:
            raise ValueError("missing latest: recovery required")
        return verified_receipt(seed_receipt, allowed_root=seed_root)
    if unstarted is not False:
        raise ValueError("unstarted wave has a latest receipt")
    return verified_receipt(latest_receipt, allowed_root=wave_root, plan=plan)


def release_receipt(*, plan, latest_receipt, wave_root, terminal_status,
                    exit_code, trainer_absent, allocation_released):
    """Validate evidence before the arbiter may consider foreground recovery.

    Caller supplies fresh authoritative observed process/resource evidence.
    An exit alone or paused process cannot certify a handoff.
    """
    if (not integer(exit_code) or exit_code != 0 or trainer_absent is not True
            or allocation_released is not True):
        raise ValueError("trainer has not cleanly exited and released allocation")
    if terminal_status.get("phase") not in ("paused", "completed"):
        raise ValueError("no clean terminal boundary")
    result = verified_receipt(latest_receipt, allowed_root=wave_root, plan=plan)
    checkpoint = terminal_status.get("checkpoint")
    if (not isinstance(checkpoint, dict) or terminal_status.get("steps") != result["steps"]
            or any(checkpoint.get(k) != result[k] for k in ("steps", "sha256", "path"))):
        raise ValueError("terminal status differs from sealed checkpoint")
    return result
