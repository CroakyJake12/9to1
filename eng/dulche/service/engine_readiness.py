"""Persist readiness evidence without granting custody of an engine process.

The caller must independently prove live ownership on every observation. Receipts
only distinguish a cold start from health loss in that same systemd invocation.
"""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import re
import stat
import threading
import time

from engine_profiles import atomic_json

SCHEMA = "dulche-engine-readiness/v1"
RECEIPT_LIMIT = 4096


def private_bytes(path, limit):
    """Reject links, special files and oversized data before reading a bounded file."""
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC)
    with os.fdopen(fd, "rb") as stream:
        info = os.fstat(stream.fileno())
        if (not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid()
                or info.st_mode & 0o022 or not 0 < info.st_size <= limit):
            raise ValueError("Readiness evidence must be an owned bounded regular file")
        value = stream.read(limit + 1)
        if len(value) > limit:
            raise ValueError("Readiness evidence exceeded its size limit")
        return value


class ReadinessReceipts:
    def __init__(self, directory):
        self.directory = Path(directory)
        self.lock = threading.Lock()
        self.cached = {}
        self.persisted = {}
        self.retry_at = {}
        self.retired = {}

    def _directory(self):
        info = self.directory.lstat()
        if (not stat.S_ISDIR(info.st_mode) or info.st_uid != os.getuid()
                or info.st_mode & 0o022):
            raise ValueError("Readiness directory must be privately owned")

    def _sync_directory(self):
        fd = os.open(self.directory, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        try:
            os.fsync(fd)
        finally:
            os.close(fd)

    def _read(self, path):
        try:
            self._directory()
            value = json.loads(private_bytes(path, RECEIPT_LIMIT))
            fields = {"schema", "model", "unit", "invocation_id", "main_pid",
                      "control_group", "configuration_sha256", "listener_pid"}
            if (not isinstance(value, dict) or set(value) != fields or value.get("schema") != SCHEMA
                    or type(value.get("main_pid")) is not int or value["main_pid"] <= 1
                    or type(value.get("listener_pid")) is not int or value["listener_pid"] <= 1
                    or any(not isinstance(value.get(key), str) for key in
                           ("model", "unit", "control_group", "invocation_id", "configuration_sha256"))
                    or not re.fullmatch(r"[0-9a-f]{32}", value["invocation_id"])
                    or not re.fullmatch(r"[0-9a-f]{64}", value["configuration_sha256"])):
                return None
            return value
        except (OSError, ValueError, UnicodeError, RecursionError):
            return None

    def _forget_parked(self, name, actual):
        # A deliberately frozen runtime may have a normal readiness delay on thaw.
        # It must earn a fresh witness rather than inherit failure classification.
        path = self.directory / (name + ".ready.json")
        with self.lock:
            self.cached.pop(name, None)
            self.persisted.pop(name, None)
            self.retry_at.pop(name, None)
            # Fence the old receipt even when storage prevents its retirement.
            # This process must observe fresh health before accepting it again.
            self.retired[name] = False
            saved = self._read(path)
            if saved is not None and saved.get("unit") == name:
                try:
                    path.unlink()
                    self._sync_directory()
                except OSError:
                    self.retired[name] = True
                    actual["recovery_warning"] = "Parked readiness could not be retired; restart recovery is unverified"

    def observe(self, model, name, unit, record, actual, connection, native_config=None):
        if not actual.get("managed") or not re.fullmatch(r"[A-Za-z0-9_.@:-]+\.service", name):
            return
        if actual.get("resource_window_parked") or actual.get("native_sleeping"):
            self._forget_parked(name, actual)
            return
        if actual.get("state") not in ("loaded", "loading") or unit.get("ActiveState") != "active":
            return
        invocation, group = unit.get("InvocationID"), unit.get("ControlGroup")
        try:
            pid = int(unit.get("MainPID", 0))
        except (TypeError, ValueError):
            return
        if (pid <= 1 or not isinstance(invocation, str)
                or not re.fullmatch(r"[0-9a-f]{32}", invocation)
                or not isinstance(group, str) or not group.startswith("/user.slice/")
                or not group.endswith("/" + name)):
            return
        try:
            configuration = {"model": model["id"], "path": model["path"], "record": record}
            if native_config is not None:
                configuration["native_sha256"] = hashlib.sha256(
                    private_bytes(native_config, 1024 * 1024)).hexdigest()
            digest = hashlib.sha256(json.dumps(configuration, sort_keys=True,
                separators=(",", ":"), allow_nan=False).encode()).hexdigest()
        except (OSError, ValueError, TypeError, KeyError):
            return
        identity = {"schema": SCHEMA, "model": model["id"], "unit": name,
                    "invocation_id": invocation, "main_pid": pid,
                    "control_group": group, "configuration_sha256": digest}
        listener = connection[3] if connection is not None else None
        if listener is not None and (type(listener) is not int or listener <= 1):
            return
        path = self.directory / (name + ".ready.json")
        with self.lock:
            saved = self.cached.get(name)
            if saved is None and name not in self.retired:
                saved = self._read(path)
                if saved is not None:
                    self.cached[name] = saved
                    self.persisted[name] = True
            if actual["state"] == "loaded" and listener is not None:
                value = {**identity, "listener_pid": listener}
                encoded = json.dumps(value, indent=2).encode()
                if len(encoded) > RECEIPT_LIMIT:
                    return
                changed = saved != value
                if changed or (not self.persisted.get(name) and time.monotonic() >= self.retry_at.get(name, 0)):
                    try:
                        self._directory()
                        atomic_json(path, value)
                        self._sync_directory()
                        self.persisted[name] = True
                        self.retry_at.pop(name, None)
                        self.retired.pop(name, None)
                    except (OSError, ValueError):
                        # Storage failure must not turn a healthy engine into a failed one.
                        # Retain the live witness, report the durability gap, and retry later.
                        self.persisted[name] = False
                        self.retry_at[name] = time.monotonic() + 30
                    self.cached[name] = value
                if not self.persisted.get(name):
                    actual["recovery_warning"] = "Engine readiness could not be persisted; restart recovery is unverified"
                return
            if self.retired.get(name):
                actual["recovery_warning"] = "Parked readiness could not be retired; restart recovery is unverified"
            if (saved is not None and set(saved) == {*identity, "listener_pid"}
                    and all(saved.get(key) == value for key, value in identity.items())
                    and (listener is None or saved["listener_pid"] == listener)):
                actual.update(state="failed",
                              detail="Owned engine lost readiness after a verified healthy observation")
