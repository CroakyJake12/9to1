"""Read-only provenance for explicitly requested managed-native benchmarks.

File instances are captured before launch. Content hashes are computed lazily for
benchmarks, never for model-list polling. An unsupported inventory remains an
incomplete diagnostic; it must not acquire launch evidence by hashing new files.
"""
from __future__ import annotations

from collections import OrderedDict
import hashlib
import json
import os
from pathlib import Path
import stat
import threading
import time

from engine_profiles import EngineError

PROC_ROOT = Path("/proc")
CHUNK = 1024 * 1024
ASSET_OPTIONS = {
    "--native": "base", "--alora-merged": "adapter", "--pack": "auxiliary",
    "--expert-profile": "auxiliary", "--mtp": "auxiliary",
    "--tokenizer": "auxiliary", "--mmproj": "auxiliary",
    "--vision-projector": "auxiliary", "--vocab": "auxiliary",
}
# These values affect endpoint routing/logging rather than model execution.
PRIVATE_TRANSPORT = {"model_name", "api_key", "host", "port", "log"}
SCALAR_OPTIONS = {
    "--max-context", "--threads", "--pool-workers", "--gpu", "--kv-type",
    "--kv-resident", "--resident-budget", "--gpu-reserve", "--gpu-reserve-mib",
    "--keep-ram", "--dflash-spec", "--seed", "--temperature", "--top-p",
}
BOOLEAN_OPTIONS = {"--no-mmap", "--no-kv-offload", "--flash-attn"}


def _canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"), allow_nan=False)


def _instance(info):
    if not stat.S_ISREG(info.st_mode):
        raise EngineError("A benchmark artifact is not a regular file")
    return {"device": info.st_dev, "inode": info.st_ino, "bytes": info.st_size,
            "mtime_ns": info.st_mtime_ns, "ctime_ns": info.st_ctime_ns,
            "uid": info.st_uid, "mode": info.st_mode}


def file_identity(path, kind):
    path = Path(path)
    if not path.is_absolute():
        raise EngineError("A benchmark artifact has no absolute path")
    resolved = path.resolve(strict=True)
    instance = _instance(resolved.stat())
    if instance["uid"] not in (0, os.getuid()) or instance["mode"] & 0o022:
        raise EngineError("A benchmark artifact is not privately or system owned")
    return {"kind": kind, "path": str(path), "resolved_path": str(resolved), "instance": instance}


def validate_files(inventory):
    if not isinstance(inventory, dict) or not isinstance(inventory.get("files"), list):
        raise EngineError("The managed launch has no artifact inventory")
    for saved in inventory["files"]:
        if (not isinstance(saved, dict) or not isinstance(saved.get("path"), str)
                or not isinstance(saved.get("kind"), str)
                or file_identity(saved["path"], saved["kind"]) != saved):
            raise EngineError("A managed artifact changed after its launch was admitted")


def capture_launch_files(cfg):
    """Capture file identity only; never read model payloads or run model code."""
    captured_ns = time.time_ns()
    files, issues, seen = [], [], set()

    def add(value, kind):
        if not isinstance(value, str) or not value:
            issues.append("Missing " + kind + " artifact path")
            return
        try:
            paths = [Path(value)]
            if kind == "base":
                from model_formats import shard_paths
                paths = shard_paths(paths[0])
            for path in paths:
                key = (kind, str(path))
                if key not in seen:
                    files.append(file_identity(path, kind))
                    seen.add(key)
        except (OSError, ValueError, EngineError):
            issues.append("Unavailable or unsupported " + kind + " artifact")

    add(cfg.get("exe"), "executable")
    args = cfg.get("args")
    if not isinstance(args, list) or not all(isinstance(v, str) for v in args):
        return {"schema": "managed-artifacts/v1", "captured_ns": captured_ns,
                "complete": False, "files": files,
                "issues": [*issues, "Native arguments are unavailable"]}
    consumed = set()
    for flag, kind in ASSET_OPTIONS.items():
        if flag not in args:
            continue
        index = args.index(flag)
        if args.count(flag) != 1 or index + 1 >= len(args):
            issues.append("Ambiguous asset option " + flag)
            continue
        consumed.add(index + 1)
        add(args[index + 1], kind)
    if "--native" not in args:
        issues.append("Missing native base artifact")
    # Conservatively flag path-bearing options outside the supported inventory.
    # A new architecture/asset flag must extend this contract before comparisons.
    for i, value in enumerate(args):
        if i not in consumed and (value.startswith("/") or "=/" in value):
            issues.append("Uninventoried native argument asset")
    index = 0
    while index < len(args):
        flag = args[index]
        if flag in ASSET_OPTIONS or flag in SCALAR_OPTIONS:
            if index + 1 >= len(args) or args[index + 1].startswith("--"):
                issues.append("Missing native option value")
                break
            index += 2
        elif flag in BOOLEAN_OPTIONS:
            index += 1
        else:
            issues.append("Unsupported native option inventory")
            index += 1
    for key, value in cfg.items():
        if key in PRIVATE_TRANSPORT or key in ("args", "exe"):
            continue
        if isinstance(value, (dict, list)) or (isinstance(value, str) and value.startswith("/")):
            # Vision bundles, dynamic library roots and environment-driven assets
            # need a dedicated complete manifest; strings alone cannot pin them.
            issues.append("Uninventoried configuration asset: " + key)
    return {"schema": "managed-artifacts/v1", "captured_ns": captured_ns,
            "complete": not issues, "files": files,
            "issues": list(dict.fromkeys(issues))}


class ContentCache:
    """Bounded, instance-keyed SHA256 cache; one payload reader per identity."""
    def __init__(self, capacity=4096):
        self.capacity = capacity
        self.cache = OrderedDict()
        self.lock = threading.Lock()
        self.inflight = {}

    def _read_digest(self, saved):
        fd = os.open(saved["resolved_path"], os.O_RDONLY | os.O_CLOEXEC | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "rb") as stream:
            if _instance(os.fstat(stream.fileno())) != saved["instance"]:
                raise EngineError("A benchmark artifact changed before hashing")
            digest = hashlib.sha256()
            remaining = saved["instance"]["bytes"]
            # Read at most the admitted file length plus one byte. A growing
            # artifact must not turn benchmark admission into an endless read.
            while remaining:
                chunk = stream.read(min(CHUNK, remaining))
                if not chunk:
                    raise EngineError("A benchmark artifact was truncated while hashing")
                digest.update(chunk)
                remaining -= len(chunk)
            if stream.read(1) or _instance(os.fstat(stream.fileno())) != saved["instance"]:
                raise EngineError("A benchmark artifact changed while hashing")
        validate_files({"files": [saved]})
        return digest.hexdigest()

    def digest(self, saved):
        key = _canonical(saved)
        while True:
            validate_files({"files": [saved]})
            with self.lock:
                cached = self.cache.get(key)
                if cached is not None:
                    self.cache.move_to_end(key)
                else:
                    flight = self.inflight.get(key)
                    if flight is None:
                        flight = self.inflight[key] = threading.Event()
                        break
            if cached is not None:
                validate_files({"files": [saved]})
                return cached
            # Different identities can hash concurrently. After a successful or
            # failed owner, revalidate before consuming or retrying its result.
            flight.wait()
        try:
            value = self._read_digest(saved)
            with self.lock:
                self.cache[key] = value
                self.cache.move_to_end(key)
                while len(self.cache) > self.capacity:
                    self.cache.popitem(last=False)
            return value
        finally:
            with self.lock:
                del self.inflight[key]
                flight.set()


def _process_identity(pid, group, executable, args):
    if type(pid) is not int or pid <= 1:
        raise EngineError("Invalid native process identity")
    proc = PROC_ROOT / str(pid)
    if proc.stat().st_uid != os.getuid():
        raise EngineError("The native benchmark process has another owner")
    raw = (proc / "stat").read_text()
    closing = raw.rfind(")")
    fields = raw[closing + 2:].split() if closing >= 0 else []
    if len(fields) < 20 or not fields[19].isdigit():
        raise EngineError("The native process has no exact start identity")
    memberships = (proc / "cgroup").read_text().splitlines()
    if not any(line.split(":", 2)[-1] == group for line in memberships):
        raise EngineError("The native process left its owned cgroup")
    if _instance((proc / "exe").stat()) != executable["instance"]:
        raise EngineError("The live native executable differs from its launch artifact")
    with (proc / "cmdline").open("rb") as stream:
        raw_command = stream.read(1024 * 1024 + 1)
    if len(raw_command) > 1024 * 1024:
        raise EngineError("The native process command exceeds its limit")
    command = raw_command.rstrip(b"\0").decode().split("\0")
    if command[1:] != args:
        raise EngineError("The native child arguments differ from its admitted configuration")
    return {"pid": pid, "start_ticks": fields[19], "control_group": group,
            "executable_instance": executable["instance"]}


def _engine_child(unit, executable, args):
    from engines import _members
    matching = []
    for pid in _members(unit):
        try:
            matching.append(_process_identity(pid, unit.get("ControlGroup"), executable, args))
        except (OSError, ValueError, UnicodeError, EngineError):
            continue
    if len(matching) != 1:
        raise EngineError("Benchmark needs exactly one verified native engine child")
    return matching[0]


def _bounded(path, limit):
    with path.open("rb") as stream:
        raw = stream.read(limit + 1)
    if len(raw) > limit:
        raise EngineError("Runtime provenance exceeded its bounded observation limit")
    return raw


def _mapped_files(raw):
    rows = []
    for line in raw.splitlines():
        parts = line.split(None, 5)
        if (len(parts) == 6 and parts[5].startswith("/")
                and ("x" in parts[1] or ".so" in Path(parts[5]).name)):
            rows.append(tuple(parts[1:]))
    return sorted(rows)


def _runtime_evidence(child, inventory, cache):
    """Observe actual compute environment without publishing secrets or running models."""
    from engines import _command, _gpu_allocations
    captured_ns = inventory.get("captured_ns")
    if type(captured_ns) is not int or captured_ns <= 0:
        raise EngineError("The launch has no pre-start artifact observation time")
    proc = PROC_ROOT / str(child["pid"])
    raw_maps = _bounded(proc / "maps", 16 * 1024 * 1024).decode()
    libraries = {}
    mappings = _mapped_files(raw_maps)
    for permissions, offset, device, inode, path in mappings:
        if path.endswith(" (deleted)"):
            raise EngineError("The native runtime uses a deleted executable mapping")
        saved = file_identity(path, "runtime-library")
        major, minor = device.split(":", 1)
        instance = saved["instance"]
        if (instance["inode"] != int(inode) or os.major(instance["device"]) != int(major, 16)
                or os.minor(instance["device"]) != int(minor, 16)
                or instance["ctime_ns"] > captured_ns):
            raise EngineError("A mapped runtime artifact changed after launch admission")
        libraries[path] = saved
    if not libraries:
        raise EngineError("The native executable mappings are unavailable")
    environment = {}
    for item in _bounded(proc / "environ", 1024 * 1024).split(b"\0"):
        if not item:
            continue
        key, separator, value = item.partition(b"=")
        if not separator or key in environment:
            raise EngineError("The native environment has ambiguous entries")
        environment[key] = value
    volatile = {b"INVOCATION_ID", b"JOURNAL_STREAM", b"SYSTEMD_EXEC_PID",
                b"LISTEN_PID", b"NOTIFY_SOCKET"}
    encoded = [[key.hex(), value.hex()] for key, value in sorted(environment.items()) if key not in volatile]
    used = sorted({uuid for pid, uuid, _ in _gpu_allocations() if pid == child["pid"]})
    if not used:
        raise EngineError("The native child has no observed physical GPU allocation")
    query = _command(["nvidia-smi", "--query-gpu=uuid,name,driver_version", "--format=csv,noheader,nounits"])
    devices = {}
    for line in query.stdout.splitlines():
        values = [value.strip() for value in line.split(",")]
        if len(values) == 3 and values[0] in used and all(values):
            if values[0] in devices:
                raise EngineError("Physical GPU observation has duplicate identities")
            devices[values[0]] = {"uuid": values[0], "name": values[1], "driver": values[2]}
    if sorted(devices) != used:
        raise EngineError("Physical GPU identity or driver observation is incomplete")
    cpu = _bounded(PROC_ROOT / "cpuinfo", 4 * 1024 * 1024).decode()
    cpu_keys = {"vendor_id", "cpu family", "model", "model name", "stepping", "microcode", "cpu cores", "siblings", "flags"}
    cpu_fields = sorted({line.strip() for line in cpu.splitlines()
                         if line.split(":", 1)[0].strip() in cpu_keys})
    if not cpu_fields:
        raise EngineError("Host CPU identity is unavailable")
    hashes = [{"path": path, "sha256": cache.digest(saved)} for path, saved in sorted(libraries.items())]
    validate_files({"files": list(libraries.values())})
    if _mapped_files(_bounded(proc / "maps", 16 * 1024 * 1024).decode()) != mappings:
        raise EngineError("The native executable mappings changed during observation")
    return {"gpu_devices": [devices[uuid] for uuid in used], "kernel": os.uname().release,
            "cpu_sha256": hashlib.sha256(_canonical(cpu_fields).encode()).hexdigest(),
            "environment_sha256": hashlib.sha256(_canonical(encoded).encode()).hexdigest(),
            "mapped_runtime_files": hashes}


def observe_managed(managed, mid, cache):
    """Never loads a model. Returns partial provenance when launch evidence lacks assets."""
    from managed_serving import private_json
    row = managed.status(mid)
    if row.get("state") != "loaded":
        return row
    profile, cfg = managed._profile(mid)
    receipt = private_json(managed._launch_receipt_path(mid))
    inventory = receipt.get("artifacts")
    if not isinstance(inventory, dict) or inventory.get("complete") is not True:
        row["benchmark_provenance_issues"] = (inventory or {}).get("issues", ["No complete prelaunch artifact inventory"])
        return row
    validate_files(inventory)
    unit = managed._unit(profile["unit"])
    if unit.get("InvocationID") != receipt.get("invocation_id"):
        raise EngineError("The managed benchmark invocation changed")
    executables = [f for f in inventory["files"] if f.get("kind") == "executable"]
    if len(executables) != 1:
        raise EngineError("The native executable inventory is ambiguous")
    child = _engine_child(unit, executables[0], cfg["args"])
    runtime = _runtime_evidence(child, inventory, cache)
    identities = [{"kind": f["kind"], "path": f["path"], "sha256": cache.digest(f)}
                  for f in inventory["files"]]
    validate_files(inventory)
    if _engine_child(managed._unit(profile["unit"]), executables[0], cfg["args"]) != child:
        raise EngineError("The native engine child changed during benchmark observation")
    if _runtime_evidence(child, inventory, cache) != runtime:
        raise EngineError("The native compute environment changed during benchmark observation")
    validate_files(inventory)
    managed._unchanged_profile(mid, profile, cfg)
    after = managed.status(mid)
    if (after.get("state") != "loaded" or after.get("pid") != row.get("pid")
            or private_json(managed._launch_receipt_path(mid)) != receipt):
        raise EngineError("The managed runtime changed during benchmark observation")
    normalized = {k: v for k, v in cfg.items() if k not in PRIVATE_TRANSPORT}
    args = list(cfg["args"])
    if "--alora-merged" in args:
        i = args.index("--alora-merged")
        del args[i:i + 2]
    normalized["args"] = args
    base = [f for f in identities if f["kind"] == "base"]
    adapters = [f for f in identities if f["kind"] == "adapter"]
    row.update(model_files=base,
               runtime_sha256=next(f["sha256"] for f in identities if f["kind"] == "executable"),
               benchmark_launch={"invocation_id": receipt["invocation_id"],
                                 "instance_id": receipt["instance_id"], "child": child},
               benchmark_runtime={"schema": "managed-native-benchmark/v1",
                                  "configuration_sha256": hashlib.sha256(_canonical(normalized).encode()).hexdigest(),
                                  "auxiliary_files": [f for f in identities if f["kind"] == "auxiliary"],
                                  "compute_environment": runtime})
    if len(adapters) == 1:
        row["runtime_adapter_sha256"] = adapters[0]["sha256"]
    return row
