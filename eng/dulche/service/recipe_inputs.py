"""Bounded recipe input verification and sealed Linux script execution.

Only recipes opting into input_pins use this contract. Their executable is an
absolute-interpreter script and must tolerate a descriptor-based script name.
The original interpreter, arguments, cwd, environment and process-group policy
remain in force. The converter embeds its root and checks its dependency bytes.
"""
from __future__ import annotations

from contextlib import contextmanager
import hashlib
import os
from pathlib import Path
import re
import stat

from state import Fault

MAX_PINS = 32
MAX_FILE_BYTES = 8 * 1024 * 1024
MAX_TOTAL_BYTES = 32 * 1024 * 1024
SHA = re.compile(r"[0-9a-f]{64}\Z")


def validate_inputs(recipe):
    """Validate the opt-in contract without reading or starting an executable."""
    if "input_pins" not in recipe:
        return None
    pins = recipe["input_pins"]
    if type(pins) is not list or not 1 <= len(pins) <= MAX_PINS:
        raise Fault(400, "Pinned recipes require 1–32 exact input identities")
    paths = set()
    for pin in pins:
        if type(pin) is not dict or set(pin) != {"path", "sha256"}:
            raise Fault(400, "Recipe input pins require only path and sha256")
        path, checksum = pin["path"], pin["sha256"]
        if (type(path) is not str or not 1 <= len(path) <= 4096
                or any(c in path for c in "\0\r\n") or not Path(path).is_absolute()
                or ".." in Path(path).parts or path in paths
                or type(checksum) is not str or not SHA.fullmatch(checksum)):
            raise Fault(400, "Invalid or duplicate recipe input identity")
        paths.add(path)
    argv = recipe.get("argv")
    if type(argv) is not list or not argv or type(argv[0]) is not str or argv[0] not in paths:
        raise Fault(400, "Pinned recipes must include the exact executable identity")
    return pins


def _instance(info):
    return tuple(getattr(info, key) for key in (
        "st_dev", "st_ino", "st_size", "st_mtime_ns", "st_ctime_ns",
        "st_mode", "st_uid", "st_gid"))


def _read_pin(pin, remaining, *, executable):
    path = Path(pin["path"])
    parent = os.open("/", os.O_PATH | os.O_DIRECTORY | os.O_CLOEXEC)
    try:
        for component in path.parts[1:-1]:
            child = os.open(component, os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW |
                            os.O_CLOEXEC, dir_fd=parent)
            os.close(parent)
            parent = child
        fd = os.open(path.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK |
                     os.O_CLOEXEC, dir_fd=parent)
    finally:
        os.close(parent)
    with os.fdopen(fd, "rb") as stream:
        before = os.fstat(stream.fileno())
        maximum = min(MAX_FILE_BYTES, remaining)
        if not stat.S_ISREG(before.st_mode) or before.st_size > maximum:
            raise Fault(409, "Recipe input exceeds its bounded regular-file allowance: " + str(path))
        if executable:
            # Snapshotting must not turn a non-executable/noexec source into an
            # executable. Check the opened inode, not a subsequently replaced path.
            source = "/proc/self/fd/" + str(stream.fileno())
            if (not before.st_mode & 0o111
                    or not os.access(source, os.X_OK, effective_ids=True)
                    or os.fstatvfs(stream.fileno()).f_flag & os.ST_NOEXEC):
                raise Fault(403, "Pinned recipe source is not permitted to execute")
        raw = stream.read(maximum + 1)
        after = os.fstat(stream.fileno())
    if (len(raw) > maximum or _instance(before) != _instance(after)
            or hashlib.sha256(raw).hexdigest() != pin["sha256"]):
        raise Fault(409, "Pinned recipe input changed: " + str(path))
    return raw


def _script(raw):
    line = raw.split(b"\n", 1)[0]
    if not line.startswith(b"#!") or len(line) > 255 or b"\0" in line or b"\r" in line:
        raise Fault(400, "Pinned recipe execution requires a bounded absolute-interpreter script")
    interpreter = line[2:].strip().split(None, 1)
    if not interpreter or not interpreter[0].startswith(b"/"):
        raise Fault(400, "Pinned recipe execution requires an absolute interpreter")


@contextmanager
def sealed_execution(recipe):
    """Yield execution options for the exact verified bytes, then close our fd."""
    pins = validate_inputs(recipe)
    if pins is None:
        yield None
        return
    if (not callable(getattr(os, "memfd_create", None))
            or not hasattr(os, "O_PATH") or not hasattr(os, "MFD_ALLOW_SEALING")):
        raise Fault(503, "Sealed pinned-recipe execution is unavailable on this platform")
    import fcntl

    remaining, executable = MAX_TOTAL_BYTES, None
    try:
        for pin in pins:
            is_executable = pin["path"] == recipe["argv"][0]
            raw = _read_pin(pin, remaining, executable=is_executable)
            remaining -= len(raw)
            if is_executable:
                executable = (raw, pin["sha256"])
    except OSError as exc:
        raise Fault(409, "Pinned recipe input could not be verified: " + str(exc)) from exc
    raw, checksum = executable
    _script(raw)
    fd = None
    try:
        fd = os.memfd_create("dulche-approved-recipe", os.MFD_CLOEXEC | os.MFD_ALLOW_SEALING)
        pending = memoryview(raw)
        while pending:
            count = os.write(fd, pending)
            if count <= 0:
                raise OSError("Sealed executable made no write progress")
            pending = pending[count:]
        os.fchmod(fd, 0o500)
        os.lseek(fd, 0, os.SEEK_SET)
        seals = fcntl.F_SEAL_WRITE | fcntl.F_SEAL_GROW | fcntl.F_SEAL_SHRINK | fcntl.F_SEAL_SEAL
        fcntl.fcntl(fd, fcntl.F_ADD_SEALS, seals)
        if fcntl.fcntl(fd, fcntl.F_GET_SEALS) & seals != seals:
            raise OSError("Executable snapshot did not retain all required seals")
        if not os.access("/proc/self/fd/" + str(fd), os.X_OK, effective_ids=True):
            raise OSError("The kernel does not permit sealed executable snapshots")
    except BaseException as exc:
        if fd is not None:
            os.close(fd)
        if isinstance(exc, OSError):
            raise Fault(503, "Cannot create a sealed executable snapshot: " + str(exc)) from exc
        raise
    try:
        yield {"executable": "/proc/self/fd/" + str(fd), "pass_fds": (fd,),
               "sha256": checksum, "mode": "sealed-memfd-script-v1"}
    finally:
        os.close(fd)
