"""CPU handoff through the reviewed llama.cpp native sleep boundary.

A slots snapshot is not an idle barrier. This adapter never kills a live model:
it waits for native queue-owned destruction, freezes the exact cgroup, and
independently verifies absent weight mappings and bounded retained RAM.
"""
from __future__ import annotations

import contextlib
import fcntl
import hashlib
import http.client
import json
import os
from pathlib import Path
import re
import shutil
import signal
import sqlite3
import stat
import tempfile
import time

from engine_profiles import atomic_json, dense_files
from engine_readiness import private_bytes
from state import Fault
import training_gate_resources as custody

BACKEND = "llama-cpu-native-sleep-v1"
SCHEMA = "dulche-cpu-sleep-profile-v1"
REVISION = "3cf03257f219afbe7334045ff7c6a06ac68c627d"
BUILD = "b11062-3cf03257f"
SOURCE_HASHES = {
    "common/arg.cpp": "6e71ad4f63c79fee81fe218ab6755ed97813ba84d179e38ae02924be1556d46e",
    "common/common.cpp": "e6eccdf376a80a3f534fc71ad7775fcac52eb6089367f1592ce1d293b147db66",
    "tools/server/server-queue.cpp": "0e196113d16f130230d2cc0b232915e1f5b4f1dda184790afbfdc4986dd1fd58",
    "tools/server/server-queue.h": "03589a5d4feaec7910f2d11a87cf86edb932cf04ff97b1bb26a2c6b8593156b3",
    "tools/server/server-context.cpp": "2f5d65ce6ef0504b5c8cf55a74c68d3959c49784ba380ef836566b7a7d5fa12b",
    "tools/server/server-http.cpp": "fc9d307525d7db13fcee3d32e0d4587cbd2f3d93bcc70a86b2cedc16b336ce11",
    "tools/server/server.cpp": "26bb1e20b5316ecbd23a02d729ded4d0299b96c6e9b3a0ee55a6cf97e8d644cc",
}
MiB = 1024**2
WRAPPER_LIMIT = 1024*MiB
MAX_PROFILE = 65536
MAX_CONTEXT_BYTES = 2*1024**3
CONTEXT_FORMAT = "sqlite-gzip-v1"


def require(value, message):
    if not value:
        raise Fault(409, message)


def stamp(info):
    return {"device": info.st_dev, "inode": info.st_ino, "size_bytes": info.st_size,
            "mtime_ns": info.st_mtime_ns, "ctime_ns": info.st_ctime_ns}


def file_identity(path, *, digest=False):
    path = Path(path)
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC)
    try:
        before = os.fstat(fd)
        require(stat.S_ISREG(before.st_mode), "CPU handoff input is not a regular file")
        result = {"path": str(path), "stat": stamp(before)}
        if digest:
            require(before.st_size <= 2*1024**3, "CPU runtime hash input exceeds its bound")
            with os.fdopen(os.dup(fd), "rb") as stream:
                result["sha256"] = hashlib.file_digest(stream, "sha256").hexdigest()
        require(stamp(before) == stamp(os.fstat(fd)) == stamp(path.stat(follow_symlinks=False)),
                "CPU handoff input changed while reading")
        return result
    finally:
        os.close(fd)


def profile_path(manager, model):
    return manager.root / (manager._name(model) + ".cpu-sleep.json")


@contextlib.contextmanager
def policy_fence(manager, *, wait=True):
    # The daemon policy writer and CPU launcher share this small lock. It is
    # deliberately separate from engine lifecycle locks: those may call back
    # into the controller while a resource window waits for native sleep.
    path = manager.root / "cpu-sleep-policy.lock"
    fd = os.open(path, os.O_CREAT | os.O_RDWR | os.O_NOFOLLOW | os.O_CLOEXEC, 0o600)
    try:
        info = os.fstat(fd)
        require(stat.S_ISREG(info.st_mode) and info.st_uid == os.getuid() and not info.st_mode & 0o077,
                "CPU residency policy lock must be private")
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | (0 if wait else fcntl.LOCK_NB))
        except BlockingIOError as exc:
            raise Fault(409, "CPU launch or policy admission is active; retry the policy update") from exc
        yield
    finally:
        os.close(fd)


def _policy(manager):
    path = manager.state_dir / "service.sqlite3"
    require(path.is_file() and not path.is_symlink(), "CPU sleep needs the durable broker policy")
    db = sqlite3.connect(path.as_uri() + "?mode=ro", uri=True, timeout=5)
    try:
        row = db.execute("SELECT value FROM config WHERE k='policy'").fetchone()
        return json.loads(row[0]) if row else "never"
    finally:
        db.close()


def prepare_profile(manager, model, source_root, *, idle_seconds=30):
    """Register an explicit future-launch capability; never reload the live owner."""
    require(type(idle_seconds) is int and 5 <= idle_seconds <= 60, "Idle sleep must be 5..60 seconds")
    require(_policy(manager) == "never", "Native CPU sleep is supported only with the Never residency policy")
    spec = manager._spec(model)
    require(spec["gpu"] == "CPU" and spec["slots"] == 1,
            "This native sleep adapter supports only a single-slot CPU model")
    source_root = Path(source_root).resolve()
    sources = []
    for name, expected in SOURCE_HASHES.items():
        item = file_identity(source_root / name, digest=True)
        require(item["sha256"] == expected, "The reviewed native sleep source differs")
        sources.append(item)
    exe = Path(dense_files()[0]).resolve()
    build_info = exe.parent.parent / "common/build-info.cpp"
    build = file_identity(build_info, digest=True)
    text = build_info.read_text()
    require('LLAMA_COMMIT = "3cf03257f"' in text and "LLAMA_BUILD_NUMBER = 11062" in text,
            "The native build identity is not the reviewed source revision")
    runtime = [file_identity(exe, digest=True)]
    for path in sorted({p.resolve() for p in exe.parent.glob("*.so*") if p.is_file()}):
        runtime.append(file_identity(path, digest=True))
    require(len(runtime) <= 32, "Native CPU runtime closure exceeds its reviewed bound")
    value = {"schema": SCHEMA, "backend": BACKEND, "model": model,
             "source_revision": REVISION, "build_info": BUILD, "build_metadata": build,
             "sources": sources, "runtime": runtime, "executable": runtime[0],
             "idle_seconds": idle_seconds, "residency_policy": "never",
             "kv_preserved": False, "created_epoch": time.time()}
    target = profile_path(manager, model)
    if target.exists():
        existing = json.loads(private_bytes(target, MAX_PROFILE))
        require({k: v for k, v in existing.items() if k != "created_epoch"}
                == {k: v for k, v in value.items() if k != "created_epoch"},
                "An existing immutable CPU sleep profile differs; preserve it for review")
    else:
        atomic_json(target, value)
    return {"profile": str(profile_path(manager, model)), "sha256": hashlib.sha256(
        profile_path(manager, model).read_bytes()).hexdigest(), "requires_owner_reload": True,
        "runtime_changed": False, "residency_policy": "never", "backend": BACKEND}


def profile(manager, model, *, verify=False):
    path = profile_path(manager, model)
    if not path.exists():
        return None
    raw = private_bytes(path, MAX_PROFILE)
    value = json.loads(raw)
    require(value.get("schema") == SCHEMA and value.get("backend") == BACKEND
            and value.get("model") == model and value.get("source_revision") == REVISION
            and value.get("build_info") == BUILD and value.get("residency_policy") == "never"
            and type(value.get("idle_seconds")) is int and 5 <= value["idle_seconds"] <= 60,
            "CPU sleep profile is not the reviewed capability")
    require(type(value.get("runtime")) is list and 1 <= len(value["runtime"]) <= 32
            and value.get("executable") == value["runtime"][0],
            "CPU sleep runtime closure is unavailable")
    if verify:
        require(_policy(manager) == "never", "Residency policy does not permit native CPU sleep")
        for item in value["runtime"]:
            require(file_identity(item["path"], digest=True) == item, "CPU sleep runtime changed")
        require(Path(dense_files()[0]).resolve() == Path(value["executable"]["path"]),
                "CPU server executable differs from the admitted sleep profile")
    return {**value, "profile_sha256": hashlib.sha256(raw).hexdigest()}


def launch_options(manager, model):
    value = profile(manager, model)
    if value is None or _policy(manager) != "never":
        return {}, []
    value = profile(manager, model, verify=True)
    return {"cpu_sleep_profile": value["profile_sha256"], "native_sleep_seconds": value["idle_seconds"]}, [
        "--sleep-idle-seconds", str(value["idle_seconds"]), "--load-mode", "mmap", "--slots"]


def capabilities(manager, model):
    try:
        value = profile(manager, model)
        if value is None:
            return {"backend": BACKEND, "supported": False,
                    "reason": "An explicitly reviewed CPU sleep profile and normal owner reload are required"}
        rec = json.loads(private_bytes(manager._record(model), MAX_PROFILE))
        ready = (_policy(manager) == "never" and rec.get("cpu_sleep_profile") == value["profile_sha256"]
                 and rec.get("native_sleep_seconds") == value["idle_seconds"])
        return {"backend": BACKEND, "supported": ready, "profile_sha256": value["profile_sha256"],
                "idle_seconds": value["idle_seconds"], "residency_policy": "never", "kv_preserved": False,
                "context_format": CONTEXT_FORMAT, "context_archive_max_bytes": 512*MiB,
                "reason": None if ready else "Never policy and a normal owner reload of the reviewed sleep profile are required"}
    except (OSError, ValueError, KeyError, Fault) as exc:
        return {"backend": BACKEND, "supported": False, "reason": str(exc)[:400]}


def _request(port, key, path, *, timeout=3):
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=timeout)
    try:
        conn.request("GET", path, headers={"Authorization": "Bearer " + key, "Connection": "close"})
        reply = conn.getresponse()
        raw = reply.read(2*MiB + 1)
        require(reply.status == 200 and len(raw) <= 2*MiB, "CPU native control response is unavailable")
        return json.loads(raw)
    finally:
        conn.close()


def _proc_bytes(pid, name, limit=2*MiB):
    with open(Path("/proc") / str(pid) / name, "rb") as stream:
        value = stream.read(limit + 1)
    require(len(value) <= limit, "CPU process evidence exceeds its bound")
    return value


def _argv(rec, exe, keyfile):
    args = [exe, "-m", rec["path"], "-ngl", "0", "-c", str(rec["context"]),
            "-np", "1", "-t", str(rec["threads"]), "-tb", str(rec["threads"]),
            "-b", "128", "-ub", "64", "--poll", "0", "--cache-ram", "0",
            "--no-webui", "--jinja", "--host", "127.0.0.1", "--port", str(rec["port"]),
            "--alias", rec["alias"], "--api-key-file", str(keyfile),
            "--sleep-idle-seconds", str(rec["native_sleep_seconds"]), "--load-mode", "mmap", "--slots"]
    for path in rec.get("adapter_paths", []):
        args += ["--lora", path]
    if rec.get("adapter_paths"):
        args.append("--lora-init-without-apply")
    return args


def _owned(manager, model, prior=None, *, verify_profile=False):
    from engines import _listener
    spec = manager._spec(model)
    raw = private_bytes(manager._record(model), MAX_PROFILE)
    rec = json.loads(raw)
    cfg = profile(manager, model, verify=verify_profile)
    require(cfg is not None and spec["gpu"] == rec.get("gpu") == "CPU"
            and rec.get("alias") == model and rec.get("path") == spec["path"]
            and rec.get("cpu_sleep_profile") == cfg["profile_sha256"]
            and rec.get("native_sleep_seconds") == cfg["idle_seconds"],
            "The live CPU owner has no admitted native sleep capability")
    name = manager._name(model)
    props = custody.unit_properties(name)
    process = custody.process_identity(name, props)
    require(props.get("ActiveState") == "active", "CPU owner is not active")
    pid = process["pid"]
    exe = Path("/proc") / str(pid) / "exe"
    require(exe.resolve() == Path(cfg["executable"]["path"])
            and stamp(exe.stat()) == cfg["executable"]["stat"], "CPU executable identity changed")
    keyfile = manager.root / (name + ".key")
    expected = _argv(rec, cfg["executable"]["path"], keyfile)
    argv = _proc_bytes(pid, "cmdline").rstrip(b"\0").decode().split("\0")
    require(argv == expected, "CPU native launch arguments differ from the admitted profile")
    environment = dict(v.split(b"=", 1) for v in _proc_bytes(pid, "environ").split(b"\0") if b"=" in v)
    require(not environment.get(b"LD_PRELOAD") and not environment.get(b"LD_AUDIT")
            and not any(key.startswith(b"LLAMA_ARG_") for key in environment),
            "Unregistered native argument or loader environment prevents CPU handoff")
    require(environment.get(b"CUDA_VISIBLE_DEVICES") == b""
            and environment.get(b"LD_LIBRARY_PATH") == os.pathsep.join([
                str(Path(cfg["executable"]["path"]).parent),
                str(Path.home() / ".cache/strata-cuda-12.9/lib")]).encode(),
            "CPU runtime device/library environment changed")
    require(private_bytes(keyfile, 256).decode().strip() == rec["key"]
            and _listener(pid, rec["port"]), "CPU authenticated listener ownership changed")
    digest = hashlib.sha256(raw).hexdigest()
    if prior:
        require(process == prior["process"] and digest == prior["record_sha256"]
                and cfg["profile_sha256"] == prior["profile_sha256"],
                "Original CPU invocation, process, cgroup or profile changed")
        for item in prior["weights"]:
            require(file_identity(item["path"]) == item, "CPU weight or adapter identity changed")
    require(custody.process_identity(name, custody.unit_properties(name)) == process,
            "CPU owner changed while validating")
    return rec, cfg, process, digest


@contextlib.contextmanager
def _group(process):
    fd = os.open("/sys/fs/cgroup", os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC)
    try:
        for part in process["cgroup"].split("/")[1:]:
            require(part not in ("", ".", ".."), "Invalid CPU cgroup path")
            child = os.open(part, os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=fd)
            os.close(fd)
            fd = child
        info = os.fstat(fd)
        require({"device": info.st_dev, "inode": info.st_ino} == process["cgroup_identity"],
                "CPU cgroup inode changed")
        yield fd
    finally:
        os.close(fd)


def _group_read(fd, name):
    item = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=fd)
    try:
        raw = os.read(item, 65537)
        require(len(raw) <= 65536, "CPU cgroup evidence exceeds its bound")
        return raw.decode("ascii")
    finally:
        os.close(item)


def _frozen(fd):
    return dict(line.split() for line in _group_read(fd, "cgroup.events").splitlines()).get("frozen") == "1"


def _freeze(fd, value):
    item = os.open("cgroup.freeze", os.O_WRONLY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=fd)
    try:
        require(os.write(item, b"1" if value else b"0") == 1, "CPU freezer write was incomplete")
    finally:
        os.close(item)
    deadline = time.monotonic() + 5
    while _frozen(fd) is not value:
        require(time.monotonic() < deadline, "CPU freezer state is unsettled")
        time.sleep(0.02)


def frozen_unit(unit):
    """Status-only kernel observation; never wakes the native server."""
    group = unit.get("ControlGroup", "")
    if not group.startswith("/user.slice/"):
        return False
    return custody.cgroup_state(group)["exists"] and (
        Path("/sys/fs/cgroup") / group.lstrip("/") / "cgroup.freeze").read_text().strip() == "1"


def _members_only(fd, pid):
    values = _group_read(fd, "cgroup.procs").split()
    require(values == [str(pid)], "CPU cgroup has unexpected processes")
    reader = os.open(".", os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=fd)
    try:
        require(not any(stat.S_ISDIR(os.stat(n, dir_fd=reader, follow_symlinks=False).st_mode)
                        for n in os.listdir(reader)), "CPU cgroup has descendants")
    finally:
        os.close(reader)


def _socket_evidence(pid, port, *, inherited=None):
    # Accepted/disconnected sockets can retain resumable work after leaving the
    # TCP table. Every socket FD is accounted for, not only established rows.
    prefix = f"0100007F:{port:04X}"
    rows = [line.split() for line in _proc_bytes(pid, "net/tcp").decode().splitlines()[1:]]
    listeners = {int(r[9]) for r in rows if r[1] == prefix and r[3] == "0A"}
    require(len(listeners) == 1, "CPU loopback listener is ambiguous")
    pending = [r for r in rows if r[1] == prefix and r[3] not in ("0A", "06")]
    rows6 = [line.split() for line in _proc_bytes(pid, "net/tcp6").decode().splitlines()[1:]]
    require(not pending and not any(r[1].endswith(f":{port:04X}") and r[3] != "06" for r in rows6),
            "Direct CPU inference is connected or queued")
    stdio = {}
    observed = set()
    for item in (Path("/proc") / str(pid) / "fd").iterdir():
        target = os.readlink(item)
        match = re.fullmatch(r"socket:\[(\d+)\]", target)
        if not match:
            continue
        inode = int(match[1])
        if inode in listeners:
            observed.add(inode)
        elif item.name in ("1", "2"):
            stdio[item.name] = inode
        else:
            raise Fault(409, "A CPU request or unknown socket still owns work")
    require(observed == listeners and (inherited is None or stdio == inherited),
            "CPU listener or inherited output socket identity changed")
    return stdio


def _memory(pid, fd):
    status = _proc_bytes(pid, "status").decode()
    def kib(name):
        match = re.search(r"^" + name + r":\s+(\d+) kB$", status, re.MULTILINE)
        require(match is not None, "CPU memory accounting is unavailable")
        return int(match[1])*1024
    stats = dict(line.split() for line in _group_read(fd, "memory.stat").splitlines())
    return {"rss_bytes": kib("VmRSS"), "swap_bytes": kib("VmSwap"),
            "anonymous_bytes": int(stats["anon"]), "kernel_bytes": int(stats["kernel"]),
            "file_cache_bytes": int(stats["file"]),
            "cgroup_current_bytes": int(_group_read(fd, "memory.current"))}


def _released(pid, fd, prior):
    _members_only(fd, pid)
    maps = _proc_bytes(pid, "maps", 16*MiB).decode().splitlines()
    identities = {(f"{os.major(w['stat']['device']):02x}:{os.minor(w['stat']['device']):02x}",
                   w["stat"]["inode"]) for w in prior["weights"]}
    for line in maps:
        parts = line.split(maxsplit=5)
        require(len(parts) >= 5, "CPU memory mapping evidence is incomplete")
        require((parts[3], int(parts[4])) not in identities, "CPU model or adapter mapping remains resident")
    memory = _memory(pid, fd)
    require(memory["rss_bytes"] <= WRAPPER_LIMIT
            and memory["anonymous_bytes"] + memory["kernel_bytes"] <= WRAPPER_LIMIT
            and memory["swap_bytes"] == 0,
            "CPU native sleep has not released its model/KV memory within the wrapper bound")
    return memory


def inspect(manager, model):
    rec, cfg, process, digest = _owned(manager, model, verify_profile=True)
    with _group(process) as fd:
        require(not _frozen(fd), "CPU owner is already frozen")
        _members_only(fd, process["pid"])
        before = _memory(process["pid"], fd)
    props = _request(rec["port"], rec["key"], "/props")
    require(type(props.get("is_sleeping")) is bool and props.get("build_info") == BUILD,
            "CPU native sleep protocol/build identity is unavailable")
    weights = [file_identity(path) for path in [rec["path"], *rec.get("adapter_paths", [])]]
    return {"backend": BACKEND, "model": model, "unit": manager._name(model), "process": process,
            "record_sha256": digest, "profile_sha256": cfg["profile_sha256"], "weights": weights,
            "port": rec["port"], "idle_seconds": cfg["idle_seconds"], "before_memory": before,
            "residency_policy": "never", "kv_preserved": False, "context_format": CONTEXT_FORMAT}


def _journal_path(manager, prior):
    return manager.root / (prior["unit"] + ".cpu-handoff.json")


def _binding(prior):
    require(isinstance(prior.get("resource_owner"), str), "CPU resource owner is missing")
    return {"schema": "dulche-cpu-resource-owner-v1", "owner": prior["resource_owner"],
            "receipt_sha256": hashlib.sha256(json.dumps(prior, sort_keys=True,
                separators=(",", ":"), allow_nan=False).encode()).hexdigest()}


def _journal(manager, prior):
    value = json.loads(private_bytes(_journal_path(manager, prior), 16384))
    require(all(value.get(k) == v for k, v in _binding(prior).items()),
            "CPU frozen owner journal differs")
    require(value.get("phase") in ("sleep-observed", "frozen"), "CPU parked journal is not resumable")
    return value


def _release_receipt(prior, memory, *, recovered=False):
    return {"release_verified": True, "released_vram_mib": 0,
            "released_process_rss_bytes": max(0, prior["before_memory"]["rss_bytes"] - memory["rss_bytes"]),
            "retained_memory": memory, "model_mappings_absent": True,
            "server_retained": True, "process": prior["process"], "kv_preserved": False,
            "recovered_after_interruption": recovered}


def park(manager, prior, *, check=lambda: None):
    with manager._change(physical=True):
        rec, cfg, process, _ = _owned(manager, prior["model"], prior, verify_profile=True)
        with _group(process) as fd:
            if _frozen(fd):
                _journal(manager, prior)  # Unknown freezes never grant authority.
                try:
                    check()
                    _socket_evidence(process["pid"], rec["port"])
                    return _release_receipt(prior, _released(process["pid"], fd, prior), recovered=True)
                except BaseException:
                    _freeze(fd, False)
                    raise
        deadline = time.monotonic() + cfg["idle_seconds"] + 15
        while True:
            check()
            props = _request(rec["port"], rec["key"], "/props")
            require(props.get("build_info") == BUILD and type(props.get("is_sleeping")) is bool,
                    "CPU sleep status is unobservable")
            if props["is_sleeping"]:
                break
            require(time.monotonic() < deadline, "CPU native queue has not reached its idle sleep boundary")
            time.sleep(0.2)
        with _group(process) as fd:
            require(not _frozen(fd), "CPU owner was frozen by another operation")
            check()
            stdio = _socket_evidence(process["pid"], rec["port"])
            journal = {**_binding(prior), "phase": "sleep-observed", "epoch": time.time()}
            atomic_json(_journal_path(manager, prior), journal)
            try:
                _freeze(fd, True)
                _owned(manager, prior["model"], prior)
                check()
                _socket_evidence(process["pid"], rec["port"], inherited=stdio)
                memory = _released(process["pid"], fd, prior)
                check()
                atomic_json(_journal_path(manager, prior), {**journal, "phase": "frozen", "memory": memory})
                return _release_receipt(prior, memory)
            except BaseException:
                # This descriptor still names the original cgroup even if the
                # public name was replaced. Never thaw a replacement.
                _freeze(fd, False)
                raise


def parked(manager, prior):
    try:
        _journal(manager, prior)
        rec, _, process, _ = _owned(manager, prior["model"], prior)
        with _group(process) as fd:
            require(_frozen(fd), "CPU resource owner is no longer frozen")
            _released(process["pid"], fd, prior)
        return True
    except (OSError, ValueError, KeyError, Fault):
        return False


def direct_waiting(prior):
    try:
        _socket_evidence(prior["process"]["pid"], prior["port"])
        return False
    except (OSError, ValueError, KeyError, Fault):
        return True


def wake(manager, rec, *, timeout=150):
    from engines import _memory as host_memory
    required = Path(rec["path"]).stat().st_size + 2*sum(Path(p).stat().st_size for p in rec.get("adapter_paths", [])) + 3*1024**3
    require(host_memory()["MemAvailable"]*1024 >= required, "CPU restore is waiting for model RAM and desktop headroom")
    slots = _request(rec["port"], rec["key"], "/slots", timeout=timeout)
    require(isinstance(slots, list) and len(slots) == 1 and type(slots[0].get("is_processing")) is bool,
            "CPU native restore did not return its original slot")
    props = _request(rec["port"], rec["key"], "/props")
    require(props.get("build_info") == BUILD and props.get("is_sleeping") is False,
            "CPU native model restoration is unverified")



def wake_existing(manager, model):
    rec, _, _, _ = _owned(manager, model, verify_profile=True)
    wake(manager, rec)

def restore(manager, prior, *, load=True, check=lambda: None):
    with manager._change(physical=True):
        load = load and check() is not False
        try:
            rec, _, process, _ = _owned(manager, prior["model"], prior, verify_profile=True)
        except (OSError, ValueError, Fault):
            props = custody.unit_properties(prior["unit"])
            custody.same_invocation(props, prior["process"])
            if not load and props.get("ActiveState") not in ("active", "activating", "deactivating"):
                require(custody.process_drained(prior["process"], prior["process"])["verified"],
                        "Original CPU process has not settled")
                return {"restored": False, "operator_suspended": True, "process_stop_verified": True}
            raise
        with _group(process) as fd:
            if not _frozen(fd):
                # A refused handoff thaws before returning. The same already-live
                # owner needs no replay or process replacement on rollback.
                require(load, "Normal CPU suspension must settle the live owner before window release")
                props = _request(rec["port"], rec["key"], "/props")
                require(props.get("build_info") == BUILD and type(props.get("is_sleeping")) is bool,
                        "CPU rollback status is unobservable")
                if props["is_sleeping"]:
                    require(check() is not False, "Suspension superseded CPU rollback")
                    wake(manager, rec)
                return {"restored": True, "not_parked": True, "process": process, "kv_preserved": False}
            _journal(manager, prior)
            _released(process["pid"], fd, prior)
            load = load and check() is not False
            if not load:
                # Explicit suspension may retire an already empty wrapper. A
                # pidfd binds this signal to the original process, not its name.
                process_fd = os.pidfd_open(process["pid"])
                try:
                    _owned(manager, prior["model"], prior)
                    signal.pidfd_send_signal(process_fd, signal.SIGTERM)
                    _freeze(fd, False)
                finally:
                    os.close(process_fd)
                deadline = time.monotonic() + 10
                while not custody.process_drained(process, process)["verified"]:
                    require(time.monotonic() < deadline, "Empty CPU wrapper termination is unverified")
                    time.sleep(0.05)
                return {"restored": False, "operator_suspended": True, "process_stop_verified": True}
            # Admission occurs while the wrapper is still frozen; no direct
            # request can start a model before the RAM check.
            from engines import _memory as host_memory
            needed = prior["weights"][0]["stat"]["size_bytes"] + 2*sum(w["stat"]["size_bytes"] for w in prior["weights"][1:]) + 3*1024**3
            require(host_memory()["MemAvailable"]*1024 >= needed, "CPU restore is waiting for RAM headroom")
            require(check() is not False, "Suspension superseded CPU restoration before thaw")
            _freeze(fd, False)
        wake(manager, rec)
        require(check() is not False, "Suspension arrived during CPU restoration; ownership remains unsettled")
        _owned(manager, prior["model"], prior)
        return {"restored": True, "process": process, "profile_sha256": prior["profile_sha256"],
                "kv_preserved": False}


def checkpoint(state, owner, *, check=lambda: None):
    """Bounded online backup of the broker's durable objectives, not inference KV."""
    root = Path(state) / "training-context"
    root.mkdir(mode=0o700, exist_ok=True)
    info = root.lstat()
    require(stat.S_ISDIR(info.st_mode) and info.st_uid == os.getuid() and not info.st_mode & 0o077,
            "CPU context checkpoint directory must be private")
    source = Path(state) / "service.sqlite3"
    require(not source.is_symlink() and source.is_file() and source.stat().st_size <= MAX_CONTEXT_BYTES,
            "CPU broker context source is unavailable or exceeds its bound")
    require(shutil.disk_usage(root).free >= source.stat().st_size*2 + 1024**3,
            "CPU context backup needs storage headroom")
    destination = root / (hashlib.sha256(owner.encode()).hexdigest() + ".sqlite3")
    fd, temporary = tempfile.mkstemp(prefix=".cpu-context-", dir=root)
    os.close(fd)
    deadline = time.monotonic() + 45
    def progress(*_):
        check()
        require(time.monotonic() < deadline, "CPU context checkpoint exceeded its deadline")
    try:
        with contextlib.closing(sqlite3.connect(source.as_uri()+"?mode=ro", uri=True, timeout=5)) as src, \
             contextlib.closing(sqlite3.connect(temporary)) as dst:
            src.backup(dst, pages=256, progress=progress, sleep=0.02)
            validation_error = []
            def validation_progress():
                try:
                    progress()
                    return 0
                except Exception as exc:
                    validation_error[:] = [exc]
                    return 1
            dst.set_progress_handler(validation_progress, 10000)
            try:
                require(dst.execute("PRAGMA integrity_check").fetchone() == ("ok",),
                        "CPU context backup failed integrity")
            except sqlite3.OperationalError:
                if validation_error:
                    raise validation_error[0]
                raise
            progress()
        item = file_identity(temporary)
        require(item["stat"]["size_bytes"] <= MAX_CONTEXT_BYTES,
                "CPU context snapshot exceeds its supported 2 GiB bound")
        digest = hashlib.sha256()
        with open(temporary, "rb") as stream:
            while chunk := stream.read(MiB):
                progress()
                digest.update(chunk)
            progress()
            os.fsync(stream.fileno())
        require(file_identity(temporary) == item, "CPU context snapshot changed during hashing")
        item["sha256"] = digest.hexdigest()
        progress()
        os.replace(temporary, destination)
        directory = os.open(root, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        try:
            os.fsync(directory)
        finally:
            os.close(directory)
        return {"path": str(destination), "sha256": item["sha256"], "bytes": item["stat"]["size_bytes"],
                "integrity_check": "ok", "kind": "durable broker objectives and execution state",
                "kv_preserved": False, "created_epoch": time.time()}
    finally:
        Path(temporary).unlink(missing_ok=True)
