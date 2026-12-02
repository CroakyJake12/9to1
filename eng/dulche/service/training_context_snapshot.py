"""Owner-bound compressed broker checkpoints using a fresh fixed child process.

The child uses the maintained maintenance backup implementation. It never
restores a database, loads a model, or forks another worker. The resource-window
owner must still check its Stop/lifecycle fence before parking the mentor.
"""
from __future__ import annotations

import base64
import contextlib
import ctypes
import fcntl
import hashlib
import json
import math
import os
from pathlib import Path
import re
import signal
import stat
import subprocess
import sys
import time
import types
import uuid

FORMAT = "sqlite-gzip-v1"
SCHEMA = "dulche-cpu-context-capture-v1"
MAX_JSON = 128 * 1024
MAX_SOURCE = 4 * 1024**2
MAX_ARCHIVE = 512 * 1024**2
CAPTURE_SECONDS = 120
OWNER = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}\Z")


class CaptureRefused(RuntimeError):
    pass


def require(value, message):
    if not value:
        raise CaptureRefused(message)


def canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"), allow_nan=False).encode()


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def _directory(path):
    path = Path(path)
    require(path.is_absolute() and ".." not in path.parts, "Context path must be absolute")
    fd = os.open("/", os.O_PATH | os.O_DIRECTORY | os.O_CLOEXEC)
    try:
        for i, part in enumerate(path.parts[1:]):
            flags = os.O_RDONLY if i == len(path.parts)-2 else os.O_PATH
            child = os.open(part, flags | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=fd)
            os.close(fd); fd = child
        return fd
    except BaseException:
        os.close(fd)
        raise


def _private(parent, name):
    try:
        os.mkdir(name, 0o700, dir_fd=parent)
        os.fsync(parent)
    except FileExistsError:
        pass
    fd = os.open(name, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=parent)
    info = os.fstat(fd)
    if info.st_uid != os.getuid() or info.st_mode & 0o077:
        os.close(fd)
        raise CaptureRefused("Context directory must be private and owned")
    return fd


def _read(fd, name, maximum=MAX_JSON):
    item = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=fd)
    try:
        before = os.fstat(item)
        require(stat.S_ISREG(before.st_mode) and before.st_size <= maximum,
                "Context input is not a bounded regular file")
        chunks, size = [], 0
        while part := os.read(item, min(1024**2, maximum+1-size)):
            chunks.append(part); size += len(part)
            require(size <= maximum, "Context input exceeds its bound")
        after = os.fstat(item)
        require((before.st_dev, before.st_ino, before.st_size, before.st_mtime_ns, before.st_ctime_ns) ==
                (after.st_dev, after.st_ino, after.st_size, after.st_mtime_ns, after.st_ctime_ns),
                "Context input changed while read")
        return b"".join(chunks)
    finally:
        os.close(item)


def _read_path(path, maximum=MAX_SOURCE):
    with contextlib.ExitStack() as stack:
        fd = _directory(Path(path).parent); stack.callback(os.close, fd)
        return _read(fd, Path(path).name, maximum)


def _document(fd, name, *, optional=False):
    try:
        return json.loads(_read(fd, name), parse_constant=lambda value: require(False, "Nonfinite context JSON"))
    except FileNotFoundError:
        if optional:
            return None
        raise


def _rename_new(fd, source, destination):
    libc = ctypes.CDLL(None, use_errno=True)
    rename = getattr(libc, "renameat2", None)
    require(rename is not None, "Atomic no-replace context publication is unavailable")
    rename.argtypes = [ctypes.c_int, ctypes.c_char_p, ctypes.c_int,
                       ctypes.c_char_p, ctypes.c_uint]
    rename.restype = ctypes.c_int
    if rename(fd, os.fsencode(source), fd, os.fsencode(destination), 1) != 0:
        error = ctypes.get_errno()
        raise OSError(error, "No-replace context publication refused: " + os.strerror(error))


def _publish(fd, name, value, *, executable=False):
    raw = value if isinstance(value, bytes) else canonical(value)+b"\n"
    temporary = ".context-"+uuid.uuid4().hex
    item = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW | os.O_CLOEXEC,
                   0o500 if executable else 0o400, dir_fd=fd)
    try:
        pending = memoryview(raw)
        while pending:
            size = os.write(item, pending)
            require(size > 0, "Context publication made no progress")
            pending = pending[size:]
        os.fsync(item)
    finally:
        os.close(item)
    try:
        try:
            _rename_new(fd, temporary, name)
        except FileExistsError:
            require(_read(fd, name, max(MAX_JSON, len(raw))) == raw,
                    "Existing context artifact differs; preserve it")
        os.fsync(fd)
    finally:
        try:
            os.unlink(temporary, dir_fd=fd)
        except FileNotFoundError:
            pass
    return digest(raw)


def _lock(fd, name, *, acquire=True):
    item = os.open(name, os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC,
                   0o600, dir_fd=fd)
    try:
        info = os.fstat(item)
        current = os.stat(name, dir_fd=fd, follow_symlinks=False)
        require(stat.S_ISREG(info.st_mode) and info.st_uid == os.getuid() and info.st_nlink == 1
                and not info.st_mode & 0o077 and info.st_size == 0
                and (info.st_dev, info.st_ino) == (current.st_dev, current.st_ino),
                "Context lock identity differs")
        if acquire:
            fcntl.flock(item, fcntl.LOCK_EX | fcntl.LOCK_NB)
        return item
    except BaseException:
        os.close(item)
        raise


def _identity(pid):
    try:
        value = Path("/proc", str(pid), "stat").read_text()
    except FileNotFoundError:
        return None
    fields = value.rpartition(")")[2].split()
    require(len(fields) > 19 and int(fields[19]) > 0, "Context process identity is unavailable")
    return {"pid": pid, "starttime_ticks": int(fields[19]), "state": fields[0]}


def _boot():
    return Path("/proc/sys/kernel/random/boot_id").read_text().strip()


def _same_process(witness):
    if witness["boot_id"] != _boot():
        return False
    actual = _identity(witness["pid"])
    return actual is not None and actual["starttime_ticks"] == witness["starttime_ticks"] and actual["state"] != "Z"


def _witness(fd, request, checksum):
    value = _document(fd, "ready.json", optional=True)
    if value is None:
        return None
    require(set(value) == {"schema", "owner", "request_sha256", "pid", "starttime_ticks", "boot_id"}
            and value["schema"] == SCHEMA and value["owner"] == request["owner"]
            and value["request_sha256"] == checksum and type(value["pid"]) is int and value["pid"] > 0
            and type(value["starttime_ticks"]) is int and value["starttime_ticks"] > 0
            and value["boot_id"] == request["parent"]["boot_id"], "Context child receipt differs")
    return value


def _settled(fd, witness):
    require(witness is not None, "Context child exit has no exact process witness")
    if _same_process(witness):
        return False
    try:
        lock = _lock(fd, "worker.lock")
    except BlockingIOError:
        return False
    else:
        os.close(lock)
    # Reap only this exact witnessed child when this process is its parent.
    actual = _identity(witness["pid"])
    if (witness["boot_id"] == _boot() and actual and
            actual["starttime_ticks"] == witness["starttime_ticks"] and actual["state"] == "Z"):
        try:
            os.waitpid(witness["pid"], os.WNOHANG)
        except ChildProcessError:
            pass
    return True


def _signal(witness, number):
    if not _same_process(witness):
        return
    pidfd = os.pidfd_open(witness["pid"])
    try:
        require(_same_process(witness), "Context PID changed before its signal")
        signal.pidfd_send_signal(pidfd, number)
    except ProcessLookupError:
        pass
    finally:
        os.close(pidfd)


def _verify_live(fd, request, checksum, witness, dispatch):
    require(_same_process(witness), "Context child exited before its permit")
    pid = witness["pid"]
    cmdline = Path("/proc", str(pid), "cmdline").read_bytes().rstrip(b"\0").decode().split("\0")
    require(cmdline == [request["python"], "-IB", dispatch["executable"], request["request_path"],
                        checksum, str(dispatch["worker_lock_fd"])], "Context child command differs")
    code = Path("/proc", str(pid), "fd", dispatch["executable"].rsplit("/", 1)[1])
    item = os.open(code, os.O_RDONLY | os.O_CLOEXEC)
    try:
        seals = fcntl.F_SEAL_WRITE | fcntl.F_SEAL_GROW | fcntl.F_SEAL_SHRINK | fcntl.F_SEAL_SEAL
        require(fcntl.fcntl(item, fcntl.F_GET_SEALS) & seals == seals,
                "Context child source is not immutable")
        require(digest(os.read(item, MAX_SOURCE+1)) == request["launcher"]["sha256"],
                "Context child is not executing the sealed fixed source")
    finally:
        os.close(item)
    lock_info = os.stat("worker.lock", dir_fd=fd, follow_symlinks=False)
    inherited = os.stat(Path("/proc", str(pid), "fd", str(dispatch["worker_lock_fd"])))
    require((lock_info.st_dev, lock_info.st_ino) == (inherited.st_dev, inherited.st_ino)
            and _same_process(witness), "Context child inherited another lease")


def _stop(fd, request, checksum):
    _publish(fd, "cancel.json", {"request_sha256": checksum})
    end = time.monotonic()+5
    signalled = None
    verification_error = None
    while time.monotonic() < end:
        witness = _witness(fd, request, checksum)
        if witness is None:
            ack = _document(fd, "dispatch-ack.json", optional=True)
            if ack is not None:
                require(ack.get("request_sha256") == checksum and type(ack.get("pid")) is int
                        and ack["pid"] > 0 and type(ack.get("starttime_ticks")) is int
                        and ack["starttime_ticks"] > 0, "Context launch acknowledgement differs")
                witness = {"schema": SCHEMA, "owner": request["owner"], "request_sha256": checksum,
                           "pid": ack["pid"], "starttime_ticks": ack["starttime_ticks"],
                           "boot_id": request["parent"]["boot_id"]}
        if witness is not None:
            if _settled(fd, witness):
                return True
            if signalled is None or time.monotonic()-signalled > 2:
                # Journal validation is not a transient live-process check.
                dispatch = _document(fd, "dispatch.json")
                try:
                    _verify_live(fd, request, checksum, witness, dispatch)
                except (PermissionError, CaptureRefused) as error:
                    # Exit can change /proc command/descriptor observations
                    # before exact exit and lease release become visible. Wait
                    # only within the original Stop bound; a failed verification
                    # never authorizes a signal or proves settlement by itself.
                    verification_error = error
                    if _settled(fd, witness):
                        return True
                except (FileNotFoundError, ProcessLookupError):
                    pass
                else:
                    try:
                        _signal(witness, signal.SIGTERM if signalled is None else signal.SIGKILL)
                    except (FileNotFoundError, ProcessLookupError):
                        pass  # The exact child can exit before pidfd_open.
                    else:
                        if signalled is None:
                            signalled = time.monotonic()
                        verification_error = None
        time.sleep(0.02)
    if verification_error is not None:
        raise verification_error
    return False  # Durable dispatch remains uncertain; it is never replayed.


def _launcher(context, helper, python):
    return ("#!"+python+" -IB\nimport base64, hashlib, sys, types\n"+
            "source=base64.b64decode("+repr(base64.b64encode(context).decode())+")\n"+
            "helper=base64.b64decode("+repr(base64.b64encode(helper).decode())+")\n"+
            "module=types.ModuleType('_dulche_context_worker')\n"+
            "module.__file__='<sealed-context-worker>'\n"+
            "exec(compile(source,module.__file__,'exec'),module.__dict__)\n"+
            "raise SystemExit(module._worker(sys.argv[1],sys.argv[2],int(sys.argv[3]),source,helper))\n").encode()


def _sources():
    # Importing defines the API but opens no SQLite connection. Only the fresh
    # child calls backup(); AST release discovery also retains this dependency.
    import maintenance_backup
    paths = {"context": Path(__file__).resolve(), "maintenance": Path(maintenance_backup.__file__).resolve()}
    raw = {key: _read_path(path) for key, path in paths.items()}
    pins = {key: {"path": str(paths[key]), "sha256": digest(value)} for key, value in raw.items()}
    return pins, raw


def _archive_hash(fd, name, maximum, check):
    item = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=fd)
    try:
        before = os.fstat(item)
        require(stat.S_ISREG(before.st_mode) and before.st_uid == os.getuid()
                and stat.S_IMODE(before.st_mode) == 0o400 and before.st_nlink == 1
                and 0 < before.st_size <= maximum,
                "Context archive is not a bounded regular file")
        value, total = hashlib.sha256(), 0
        while part := os.read(item, 1024**2):
            check(); total += len(part)
            require(total <= maximum, "Context archive exceeds its bound")
            value.update(part)
        after = os.fstat(item)
        require((before.st_dev, before.st_ino, before.st_size, before.st_mtime_ns, before.st_ctime_ns) ==
                (after.st_dev, after.st_ino, after.st_size, after.st_mtime_ns, after.st_ctime_ns),
                "Context archive changed during verification")
        check()
        return total, value.hexdigest()
    finally:
        os.close(item)


def _verify_bundle(fd, request, checksum, witness, check):
    require(_settled(fd, witness), "Context worker has not settled")
    permit = _document(fd, "permit.json")
    require(permit == {"request_sha256": checksum, "process": witness}, "Context capture was not admitted")
    outcome = _document(fd, "worker-result.json", optional=True)
    if outcome is not None:
        require(outcome.get("request_sha256") == checksum and outcome.get("process") == witness,
                "Context child outcome belongs to another invocation")
    try:
        bundle = os.open("bundle", os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=fd)
    except FileNotFoundError as error:
        reason = outcome.get("error", "no successful publication") if outcome else "outcome unknown"
        raise CaptureRefused("Context child settled without a verified archive: "+reason) from error
    try:
        info = os.fstat(bundle)
        require(info.st_uid == os.getuid() and stat.S_IMODE(info.st_mode) == 0o500,
                "Context bundle is not immutable private storage")
        info = os.stat("receipt.json", dir_fd=bundle, follow_symlinks=False)
        require(stat.S_ISREG(info.st_mode) and info.st_uid == os.getuid() and info.st_nlink == 1
                and stat.S_IMODE(info.st_mode) == 0o400, "Context receipt is not immutable private storage")
        raw = _read(bundle, "receipt.json")
        receipt = json.loads(raw)
        checks = receipt.get("checks", {})
        require(receipt.get("schema") == "dulche-compressed-maintenance-backup-v1"
                and receipt.get("verification_complete") is True and receipt.get("source") == request["source"]
                and receipt.get("source_identity") == request["source_identity"]
                and set(checks) == {"snapshot_quick_check", "roundtrip_integrity_check",
                                   "roundtrip_full_sha256", "exact_run_inventory"}
                and all(value is True for value in checks.values())
                and receipt.get("automatic_restore") is False,
                "Compressed context lacks its exact source and verified round trip")
        archive, snapshot = receipt["archive"], receipt["snapshot"]
        require(archive.get("name") == "state.sqlite3.gz" and type(archive.get("bytes")) is int
                and 0 < archive["bytes"] <= MAX_ARCHIVE and type(snapshot.get("bytes")) is int
                and 0 < snapshot["bytes"] <= 2*1024**3 and snapshot.get("journal_mode") == "delete",
                "Compressed context size or format differs")
        require(type(snapshot.get("sha256")) is str and re.fullmatch(r"[0-9a-f]{64}", snapshot["sha256"]),
                "Decoded context identity differs")
        total, checksum_actual = _archive_hash(bundle, "state.sqlite3.gz", MAX_ARCHIVE, check)
        require(total == archive["bytes"] and checksum_actual == archive["sha256"],
                "Compressed context bytes differ from their verified receipt")
        return {"format": FORMAT, "owner": request["owner"], "model": request["model"], "request_sha256": checksum,
                "handoff_sha256": request["handoff_sha256"],
                "path": str(Path(request["directory"])/"bundle/state.sqlite3.gz"),
                "sha256": archive["sha256"], "bytes": archive["bytes"],
                "decoded_sha256": snapshot["sha256"], "decoded_bytes": snapshot["bytes"],
                "maintenance_receipt": {"path": str(Path(request["directory"])/"bundle/receipt.json"),
                                        "sha256": digest(raw)},
                "source_identity": request["source_identity"], "sources": request["sources"],
                "process": witness, "process_stop_verified": True, "integrity_check": "ok",
                "publication_acknowledged": outcome is not None and outcome.get("ok") is True,
                "worker_report": ({"path": str(Path(request["directory"])/"worker-result.json"),
                                   "sha256": digest(_read(fd, "worker-result.json"))} if outcome else None),
                "kind": "durable broker objectives and execution state", "kv_preserved": False,
                "automatic_restore": False, "created_epoch": receipt["snapshot_observed_unix"]}
    finally:
        os.close(bundle)


def capture(state, owner, handoff, *, check=lambda: None):
    """Capture once or reconcile this exact owner's existing publication."""
    require(isinstance(owner, str) and OWNER.fullmatch(owner), "Invalid context owner")
    require(handoff.get("context_format") == FORMAT and handoff.get("resource_owner") == owner,
            "Compressed context is not bound to its original handoff")
    model = handoff.get("model")
    require(isinstance(model, str) and 0 < len(model) <= 200, "Invalid context model identity")
    require(hasattr(os, "pidfd_open") and hasattr(signal, "pidfd_send_signal"), "Context process custody unavailable")
    require(check() is not False, "Context owner was stopped")
    state = Path(state)
    pins, raw = _sources()
    python = str(Path(sys.executable).resolve())
    code = _launcher(raw["context"], raw["maintenance"], python)
    with contextlib.ExitStack() as stack:
        parent = _directory(state); stack.callback(os.close, parent)
        root = _private(parent, "training-context"); stack.callback(os.close, root)
        # A window may contain several models. Stable owner/model identity keeps
        # their captures distinct without letting profile drift start a new one.
        name = digest(canonical({"owner": owner, "model": model}))+".gzip"
        fd = _private(root, name); stack.callback(os.close, fd)
        operation = _lock(fd, "operation.lock"); stack.callback(os.close, operation)
        directory = state/"training-context"/name
        info = os.stat("service.sqlite3", dir_fd=parent, follow_symlinks=False)
        require(stat.S_ISREG(info.st_mode) and info.st_uid == os.getuid(), "Broker source identity unavailable")
        source_identity = {"device": info.st_dev, "inode": info.st_ino}
        request = _document(fd, "request.json", optional=True)
        identity = {"schema": SCHEMA, "format": FORMAT, "owner": owner, "model": model,
                    "handoff_sha256": digest(canonical(handoff)), "source": str(state/"service.sqlite3"),
                    "source_identity": source_identity, "sources": pins, "python": python,
                    "directory": str(directory), "request_path": str(directory/"request.json"),
                    "launcher": {"path": str(directory/"capture"), "sha256": digest(code)}}
        if request is None:
            current = _identity(os.getpid())
            request = {**identity, "created_epoch": time.time(), "cutoff_epoch": time.time()+CAPTURE_SECONDS,
                       "parent": {"pid": os.getpid(), "starttime_ticks": current["starttime_ticks"], "boot_id": _boot()}}
            _publish(fd, "capture", code, executable=True)
            _publish(fd, "request.json", request)
        require(all(request.get(key) == value for key, value in identity.items()),
                "Existing context request has another source, owner or handoff")
        require(all(type(request.get(key)) in (int, float) and math.isfinite(request[key])
                    for key in ("created_epoch", "cutoff_epoch"))
                and 0 < request["cutoff_epoch"]-request["created_epoch"] <= CAPTURE_SECONDS+1,
                "Original context cutoff is invalid")
        checksum = digest(_read(fd, "request.json"))
        dispatch = _document(fd, "dispatch.json", optional=True)
        process = None
        def active():
            try:
                require(check() is not False, "Context owner was stopped")
            except BaseException:
                _publish(fd, "cancel.json", {"request_sha256": checksum})
                raise
            require(_document(fd, "cancel.json", optional=True) is None, "Context capture was cancelled")
        try:
            if dispatch is None:
                require(time.time() < request["cutoff_epoch"] and _same_process(request["parent"]),
                        "Original context dispatch deadline or parent ended")
                lock = _lock(fd, "worker.lock")
                try:
                    from recipe_inputs import sealed_execution
                    recipe = {"argv": [str(directory/"capture"), request["request_path"], checksum, str(lock)],
                              "input_pins": [request["launcher"], {"path": request["request_path"], "sha256": checksum},
                                             *pins.values()]}
                    with sealed_execution(recipe) as sealed:
                        active()
                        dispatch = {"request_sha256": checksum, "executable": sealed["executable"],
                                    "worker_lock_fd": lock}
                        _publish(fd, "dispatch.json", dispatch)
                        log = os.open("worker.log", os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600, dir_fd=fd)
                        try:
                            process = subprocess.Popen(recipe["argv"], executable=sealed["executable"],
                                pass_fds=(*sealed["pass_fds"], lock), close_fds=True, start_new_session=True,
                                stdin=subprocess.DEVNULL, stdout=log, stderr=log, cwd=directory,
                                env={"PATH": "/usr/bin:/bin", "PYTHONDONTWRITEBYTECODE": "1", "CUDA_VISIBLE_DEVICES": ""})
                            current = _identity(process.pid)
                            require(current is not None, "Context child exited before launch acknowledgement")
                            _publish(fd, "dispatch-ack.json", {"request_sha256": checksum,
                                     "pid": process.pid, "starttime_ticks": current["starttime_ticks"]})
                        finally:
                            os.close(log)
                finally:
                    os.close(lock)
            require(dispatch.get("request_sha256") == checksum, "Context dispatch identity differs")
            while True:
                active()
                if process is not None:
                    process.poll()
                witness = _witness(fd, request, checksum)
                if witness is not None and _settled(fd, witness):
                    adoption_deadline = time.monotonic()+20
                    def verifying():
                        active()
                        require(time.monotonic() < adoption_deadline, "Context publication verification timed out")
                    result = _verify_bundle(fd, request, checksum, witness, verifying)
                    active()
                    _publish(fd, "checkpoint.json", result)
                    return result
                require(time.time() < request["cutoff_epoch"], "Context capture exceeded its original cutoff")
                require(_document(fd, "cancel.json", optional=True) is None, "Context capture was cancelled")
                ack = _document(fd, "dispatch-ack.json", optional=True)
                if witness is not None and _document(fd, "permit.json", optional=True) is None:
                    require(ack == {"request_sha256": checksum, "pid": witness["pid"],
                                    "starttime_ticks": witness["starttime_ticks"]},
                            "Context launch acknowledgement is unknown; no capture permit")
                    _verify_live(fd, request, checksum, witness, dispatch)
                    active()
                    _publish(fd, "permit.json", {"request_sha256": checksum, "process": witness})
                if process is not None and process.returncode is not None and witness is None:
                    raise CaptureRefused("Context child exited without its process witness")
                time.sleep(0.02)
        except BaseException:
            if dispatch is not None:
                witness = _witness(fd, request, checksum)
                if witness is None or not _settled(fd, witness):
                    _stop(fd, request, checksum)
            raise
        finally:
            if process is not None:
                process.poll()


def _worker(path, checksum, lease_fd, context_source, helper_source):
    """Sealed fixed child entry. No service State connection is inherited/opened."""
    folder = Path(path).parent
    fd = _directory(folder)
    try:
        raw = _read(fd, "request.json")
        require(Path(path).name == "request.json" and digest(raw) == checksum, "Context request bytes changed")
        request = json.loads(raw)
        require(request["request_path"] == str(path) and request["directory"] == str(folder)
                and request["schema"] == SCHEMA and request["format"] == FORMAT
                and request["sources"]["context"]["sha256"] == digest(context_source)
                and request["sources"]["maintenance"]["sha256"] == digest(helper_source),
                "Context child source/request binding differs")
        inherited = os.fstat(lease_fd)
        expected = os.stat("worker.lock", dir_fd=fd, follow_symlinks=False)
        require((inherited.st_dev, inherited.st_ino) == (expected.st_dev, expected.st_ino),
                "Context child inherited another operation lock")
        me = _identity(os.getpid())
        witness = {"schema": SCHEMA, "owner": request["owner"], "request_sha256": checksum,
                   "pid": os.getpid(), "starttime_ticks": me["starttime_ticks"], "boot_id": _boot()}
        _publish(fd, "ready.json", witness)
        def interrupted(signum, frame):
            raise CaptureRefused("Context child interrupted by signal "+str(signum))
        signal.signal(signal.SIGTERM, interrupted)
        signal.signal(signal.SIGALRM, interrupted)
        remaining = request["cutoff_epoch"]-time.time()
        require(0 < remaining <= CAPTURE_SECONDS+1, "Context cutoff expired or differs")
        signal.setitimer(signal.ITIMER_REAL, remaining)
        class Cancelled:
            def is_set(self):
                return (not _same_process(request["parent"]) or time.time() >= request["cutoff_epoch"]
                        or _document(fd, "cancel.json", optional=True) is not None)
        cancel = Cancelled()
        try:
            while _document(fd, "permit.json", optional=True) is None:
                require(not cancel.is_set(), "Context parent or permit deadline ended")
                time.sleep(0.02)
            require(_document(fd, "permit.json") == {"request_sha256": checksum, "process": witness}
                    and not cancel.is_set(), "Context permit was superseded")
            helper = types.ModuleType("_dulche_context_maintenance")
            helper.__file__ = request["sources"]["maintenance"]["path"]
            exec(compile(helper_source, helper.__file__, "exec"), helper.__dict__)
            acquire_source = helper._source_connection
            def exact_source(guard):
                # Bind the caller's original broker before SQLite can read it.
                # The helper still independently attributes its actual native
                # main/WAL/SHM descriptors; this adds no pathname exemption.
                info = guard.source_identity
                require({"device": info.st_dev, "inode": info.st_ino} == request["source_identity"],
                        "Context source was replaced before capture")
                return acquire_source(guard)
            helper._source_connection = exact_source
            result = helper.backup(request["source"], folder/"bundle",
                                   timeout=min(CAPTURE_SECONDS, request["cutoff_epoch"]-time.time()), cancel=cancel)
            _publish(fd, "worker-result.json", {"request_sha256": checksum, "process": witness,
                     "ok": True, "result": result, "finished_epoch": time.time()})
            return 0
        except BaseException as error:
            _publish(fd, "worker-result.json", {"request_sha256": checksum, "process": witness,
                     "ok": False, "error": str(error)[:2000], "finished_epoch": time.time(),
                     "backup_outcome": getattr(error, "outcome", None)})
            return 1
        finally:
            signal.setitimer(signal.ITIMER_REAL, 0)
    finally:
        os.close(fd)
        os.close(lease_fd)
