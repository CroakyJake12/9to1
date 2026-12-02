"""Bounded CUDA runtime query. No model, kernels, optimizer or training success."""
from __future__ import annotations

import ast
import ctypes
import hashlib
import importlib.metadata
import json
import os
from pathlib import Path
import platform
import re
import select
import stat
import subprocess
import sys
import time
from types import SimpleNamespace

SCHEMA = "dulche-cuda-runtime-query-v1"
TRACE = "%file,ioctl,mmap,mprotect,mremap,munmap,memfd_create,shmget,shmat,shmdt,shmctl,fcntl,flock,clone,clone3"


def require(value, message):
    if not value:
        raise ValueError(message)


def read_pin(reference, maximum=64*1024*1024):
    path = Path(reference["path"])
    require(path.is_absolute() and ".." not in path.parts, "Invalid pinned diagnostic path")
    parent = os.open("/", os.O_PATH | os.O_DIRECTORY | os.O_CLOEXEC)
    try:
        for part in path.parts[1:-1]:
            child = os.open(part, os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=parent)
            os.close(parent)
            parent = child
        fd = os.open(path.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=parent)
    finally:
        os.close(parent)
    with os.fdopen(fd, "rb") as stream:
        before = os.fstat(stream.fileno())
        require(stat.S_ISREG(before.st_mode) and before.st_size <= maximum,
                "Diagnostic input is not a bounded regular file")
        raw = stream.read(maximum+1)
        after = os.fstat(stream.fileno())
    require(len(raw) <= maximum and
            all(getattr(before, k) == getattr(after, k)
                for k in ("st_dev", "st_ino", "st_size", "st_mtime_ns", "st_ctime_ns")),
            "Diagnostic input changed while reading")
    require(hashlib.sha256(raw).hexdigest() == reference["sha256"], "Diagnostic input pin changed")
    return raw


def publish(path, value):
    temporary = path.with_name("." + path.name + "-" + str(os.getpid()))
    fd = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
    try:
        with os.fdopen(fd, "w") as stream:
            json.dump(value, stream, sort_keys=True, allow_nan=False)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, path)
        directory = os.open(path.parent, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        try:
            os.fsync(directory)
        finally:
            os.close(directory)
    finally:
        temporary.unlink(missing_ok=True)


def load_cache_configuration(references):
    """Load only exact reviewed functions, without importing the training donor."""
    require(type(references) is dict and set(references) == {"backend", "worker"},
            "Original cache source binding is required")

    def functions(reference, names, namespace):
        tree = ast.parse(read_pin(reference), filename=reference["path"])
        selected = [node for node in tree.body
                    if isinstance(node, ast.FunctionDef) and node.name in names]
        require(len(selected) == len(names) and {node.name for node in selected} == set(names)
                and all(not node.decorator_list for node in selected),
                "Original cache configuration functions are unavailable")
        # Compile the already-verified AST. No module import, top-level donor
        # action or loader reopening is needed for these four exact functions.
        exec(compile(ast.Module(body=selected, type_ignores=[]), reference["path"], "exec"), namespace)
        return namespace

    backend = functions(references["backend"], ("require", "directory", "make_directory"),
                        {"Path": Path, "os": os})
    source = functions(references["worker"], ("configure_caches",),
                       {"backend": SimpleNamespace(**backend), "os": os, "sys": sys})
    return source["configure_caches"]


def configure_caches(config, output):
    load_cache_configuration(config["cache_configuration"])(output)
    # This bounded projection records the original configurator's environment;
    # it neither prints nor captures unrelated inherited environment values.
    keys = ("USE_HUB_KERNELS", "NVIDIA_TF32_OVERRIDE", "OMP_NUM_THREADS", "MKL_NUM_THREADS",
            "TORCH_HOME", "TORCH_EXTENSIONS_DIR", "TRITON_CACHE_DIR", "CUDA_CACHE_PATH",
            "HF_HOME", "HF_HUB_OFFLINE", "TRANSFORMERS_OFFLINE", "PYTHONDONTWRITEBYTECODE")
    return {key: os.environ[key] for key in keys}


def normalized(rows):
    return {re.sub(r"[-_.]+", "-", str(name)).lower(): str(version) for name, version in rows.items()}


def context(config, config_pin):
    require(config["schema"] == SCHEMA and config["purpose"] == "cuda-init-diagnostic"
            and config["operation"] == "cudaGetDeviceCount"
            and config["execution_seconds"] == 20 and config["admission_seconds"] == 120
            and config["trace_limit_bytes"] == 64*1024*1024, "Diagnostic scope changed")
    require(platform.python_version() == "3.12.3"
            and Path(sys.prefix).resolve() == Path(config["venv_root"]),
            "Diagnostic is not using the recovered native environment")
    # The interpreter launcher may be a symlink in the existing venv. Its
    # resolved binary is separately pinned; no .pth target is newly granted.
    require(hashlib.sha256(Path(sys.executable).resolve().read_bytes()).hexdigest()
            == config["python"]["sha256"], "Native interpreter changed")
    for key in ("runtime_library", "pyvenv_cfg", "distribution_lock", "strace", "collector", "worker_source"):
        read_pin(config[key])
    load_cache_configuration(config["cache_configuration"])
    expected = normalized(json.loads(read_pin(config["distribution_lock"])))
    actual = normalized({d.metadata["Name"]: d.version for d in importlib.metadata.distributions()})
    require(actual == expected, "Native distribution metadata changed")
    job = os.environ.get("DULCHE_TRAIN_JOB", "")
    output = Path(os.environ.get("DULCHE_TRAIN_OUTPUT", ""))
    control = Path(os.environ.get("DULCHE_TRAIN_CONTROL", ""))
    require(re.fullmatch(r"[0-9a-f]{32}", job) is not None
            and output == control.parent/"output" and control.name == "control.json"
            and control.parent.name == job and os.environ.get("CUDA_VISIBLE_DEVICES") == config["device"],
            "Diagnostic worker owner or device differs")
    status = json.loads((control.parent/"status.json").read_text())
    require(status["schema"] == SCHEMA and status["purpose"] == "cuda-init-diagnostic"
            and status["configuration"] == config_pin and status["id"] == job,
            "Diagnostic supervisor does not own this request")
    isolation = json.loads((output/"isolation.json").read_text())
    require(isolation.get("pid") == os.getpid() and isolation.get("device") == config["device"]
            and type(isolation.get("landlock_abi")) is int and isolation["landlock_abi"] >= 5,
            "Original training worker isolation is required")
    group = Path("/proc/self/cgroup").read_text()
    require(any(status["worker_unit"] in line.split(":",2)[-1].split("/") for line in group.splitlines()),
            "Diagnostic is outside its exact owned worker unit")
    require(re.search(r"^NoNewPrivs:\s+1$", Path("/proc/self/status").read_text(), re.MULTILINE),
            "No-new-privileges protection is absent")
    return job, output, control


def trace(config, config_pin, launcher):
    job, output, _ = context(config, config_pin)
    read_end, write_end = os.pipe2(os.O_CLOEXEC)
    ready_read, ready_write = os.pipe2(os.O_CLOEXEC)
    collector = None
    try:
        collector = subprocess.Popen([config["python"]["path"], "-I", "-S", "-B",
                                      config["collector"]["path"], str(output),
                                      str(config["trace_limit_bytes"]), str(ready_write)],
                                     stdin=read_end, pass_fds=(ready_write,), close_fds=True)
        os.close(read_end)
        os.close(ready_write)
        require(select.select([ready_read], [], [], 5)[0] and os.read(ready_read,2) == b"R"
                and collector.poll() is None, "Bounded trace collector is unavailable")
        os.close(ready_read)
        publish(output/"trace-setup.json", {
            "schema": SCHEMA, "purpose": "cuda-init-diagnostic", "job": job, "pid": os.getpid(),
            "configuration": config_pin, "collector_pid": collector.pid, "filter": TRACE,
            "limit_bytes": config["trace_limit_bytes"], "training_started": False,
            "optimizer_updates": 0, "promotion": False, "file_size_limits_changed": False})
        argv = ["strace", "-D", "-f", "-qq", "-I", "1", "-s", "192", "-yy", "-ttt", "-T",
                "-e", "trace="+TRACE, "-o", "/proc/self/fd/"+str(write_end), launcher, "--probe"]
        os.set_inheritable(write_end, True)
        os.execve(config["strace"]["path"], argv, os.environ)
    except BaseException:
        for fd in (read_end, write_end, ready_read, ready_write):
            try:
                os.close(fd)
            except OSError:
                pass
        if collector is not None:
            collector.terminate()
            try:
                collector.wait(timeout=2)
            except subprocess.TimeoutExpired:
                collector.kill()
                collector.wait(timeout=2)
        raise


def wait_for_permit(control, job, deadline, *, clock=time.monotonic, sleep=time.sleep):
    while clock() < deadline:
        value = json.loads(control.read_text())
        require(value.get("job") == job, "Diagnostic permit belongs to another task")
        if value.get("action") in ("stop", "checkpoint-and-exit"):
            raise InterruptedError("Diagnostic owner cancelled before CUDA initialization")
        if value.get("action") == "run" and clock() < value.get("permit_until_monotonic", 0):
            return
        sleep(.02)
    raise TimeoutError("Diagnostic execution cutoff reached before a permit")


def query_runtime(path, *, loader=ctypes.CDLL):
    runtime = loader(str(path))
    count = ctypes.c_int()
    operation = runtime.cudaGetDeviceCount
    operation.argtypes = [ctypes.POINTER(ctypes.c_int)]
    operation.restype = ctypes.c_int
    code = int(operation(ctypes.byref(count)))
    return {"operation": "cudaGetDeviceCount", "cuda_error_code": code,
            "device_count": count.value if code == 0 else None,
            "cuda_query_succeeded": code == 0}


def probe(config, config_pin):
    job, output, control = context(config, config_pin)
    setup = json.loads((output/"trace-setup.json").read_text())
    require(setup.get("pid") == os.getpid() and setup.get("configuration") == config_pin
            and setup.get("purpose") == "cuda-init-diagnostic", "Exact diagnostic trace is absent")
    process = Path("/proc/self/status").read_text()
    tracer = re.search(r"^TracerPid:\s+(\d+)$", process, re.MULTILINE)
    require(tracer and int(tracer[1]) > 0, "The diagnostic query must be syscall-traced")
    cache_environment = configure_caches(config, output)
    pid = os.getpid()
    start_ticks = int(Path("/proc/self/stat").read_text().rsplit(")",1)[1].split()[19])
    binding = {"schema": SCHEMA, "purpose": "cuda-init-diagnostic", "job": job, "pid": pid,
               "starttime_ticks": start_ticks, "configuration": config_pin,
               "cache_configuration": config["cache_configuration"], "training_started": False,
               "optimizer_updates": 0, "promotion": False}
    publish(output/"progress.json", {**binding, "phase": "ready", "observed_epoch": time.time()})
    wait_for_permit(control, job, time.monotonic()+config["execution_seconds"])
    # This one runtime call has no model, data loader, allocation request or
    # kernel launch. Its real return code is evidence, including CUDA 304.
    result = query_runtime(config["runtime_library"]["path"])
    publish(output/"result.json", {**binding, **result, "runtime_library": config["runtime_library"],
                                  "cache_environment": cache_environment,
                                  "observed_epoch": time.time(), "process_stop_verified": False})
    return 0


def main(config_pin, config, launcher, argv):
    require(argv in (["--trace"], ["--probe"]), "Use the immutable diagnostic operation")
    return trace(config, config_pin, launcher) if argv == ["--trace"] else probe(config, config_pin)
