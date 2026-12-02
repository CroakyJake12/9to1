"""Bounded read-only NVML process samples; absence never means measured zero.

The legacy API has no process-generation field or global completion watermark.
Only returned, fresh rows with stable Linux process custody may replace an
unknown pmon row. This module changes no hardware configuration or limits.
"""
from __future__ import annotations

import argparse
import ctypes as C
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import time

SCHEMA = "dulche-nvml-process-utilization-v1"
UUID = re.compile(r"GPU-[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\Z")
WINDOW_US = 2_000_000
TIMEOUT_SECONDS = 2.0
MAX_PROCESSES = 1024
MAX_OUTPUT_BYTES = 512 * 1024
LIBRARY = "libnvidia-ml.so.1"


def require(condition, message):
    if not condition:
        raise ValueError(message)


class Sample(C.Structure):
    _fields_ = [("pid", C.c_uint), ("timeStamp", C.c_ulonglong),
                ("smUtil", C.c_uint), ("memUtil", C.c_uint),
                ("encUtil", C.c_uint), ("decUtil", C.c_uint)]


def _integer(value, low, high):
    return type(value) is int and low <= value <= high


def _uuid(value):
    require(type(value) is str and UUID.fullmatch(value), "Exact physical GPU UUID required")
    return value


def _bind(lib, name, args):
    fn = getattr(lib, name)
    fn.argtypes, fn.restype = args, C.c_int
    return fn


def probe(uuid, *, library=None, wall=time.time_ns, monotonic=time.monotonic_ns):
    """One size query and one fill query, in a separately timeout-bounded process."""
    _uuid(uuid)
    require(sys.platform == "linux" and C.sizeof(C.c_void_p) == 8
            and C.sizeof(Sample) == 32
            and [getattr(Sample, name).offset for name, _ in Sample._fields_] == [0, 8, 16, 20, 24, 28],
            "Unsupported NVML sample ABI")
    lib = library if library is not None else C.CDLL(LIBRARY)
    init = _bind(lib, "nvmlInit_v2", [])
    shutdown = _bind(lib, "nvmlShutdown", [])
    handle_for = _bind(lib, "nvmlDeviceGetHandleByUUID", [C.c_char_p, C.POINTER(C.c_void_p)])
    get_uuid = _bind(lib, "nvmlDeviceGetUUID", [C.c_void_p, C.c_void_p, C.c_uint])
    get_driver = _bind(lib, "nvmlSystemGetDriverVersion", [C.c_void_p, C.c_uint])
    query = _bind(lib, "nvmlDeviceGetProcessUtilization",
                  [C.c_void_p, C.POINTER(Sample), C.POINTER(C.c_uint), C.c_ulonglong])
    started, mono = wall() // 1000, monotonic()
    since = started - WINDOW_US
    code = init()
    require(code == 0, "NVML initialization status " + str(code))
    result = None
    try:
        handle = C.c_void_p()
        code = handle_for(uuid.encode("ascii"), C.byref(handle))
        require(code == 0 and handle.value, "NVML handle status " + str(code))

        def observed_uuid():
            buffer = C.create_string_buffer(96)
            code = get_uuid(handle, buffer, len(buffer))
            require(code == 0, "NVML UUID status " + str(code))
            value = buffer.value.decode("ascii")
            require(value == uuid, "NVML returned a different physical GPU UUID")
            return value

        observed_uuid()
        driver = C.create_string_buffer(96)
        code = get_driver(driver, len(driver))
        require(code == 0, "NVML driver metadata status " + str(code))
        driver_text = driver.value.decode("ascii")
        require(driver_text and len(driver_text) < 96 and
                all(c.isdigit() or c == "." for c in driver_text), "Invalid driver metadata")
        count = C.c_uint()
        size_code = query(handle, None, C.byref(count), since)
        capacity = count.value
        require(size_code in (0, 7), "NVML size-query status " + str(size_code))
        require(0 < capacity <= MAX_PROCESSES, "NVML process sample capacity is unavailable or unbounded")
        buffer = (Sample * capacity)()
        read_code = query(handle, buffer, C.byref(count), since)
        require(read_code == 0, "NVML process-read status " + str(read_code))
        require(0 < count.value <= capacity, "NVML returned an invalid or empty sample count")
        rows = [{name: getattr(buffer[index], name) for name, _ in Sample._fields_}
                for index in range(count.value)]
        observed_uuid()
        result = {"schema": SCHEMA, "uuid": uuid, "library": LIBRARY, "driver_version": driver_text,
                  "sample_struct_bytes": C.sizeof(Sample), "started_epoch_us": started,
                  "since_epoch_us": since, "finished_epoch_us": wall() // 1000,
                  "duration_ns": monotonic() - mono, "size_status": size_code,
                  "read_status": read_code, "capacity": capacity, "count": count.value,
                  "samples": rows}
    finally:
        code = shutdown()
        require(code == 0, "NVML shutdown status " + str(code))
    return result


def validate(value, uuid, now_us):
    fields = {"schema", "uuid", "library", "driver_version", "sample_struct_bytes",
              "started_epoch_us", "since_epoch_us", "finished_epoch_us", "duration_ns",
              "size_status", "read_status", "capacity", "count", "samples"}
    require(type(value) is dict and set(value) == fields, "Malformed NVML response")
    require(value["schema"] == SCHEMA and value["uuid"] == _uuid(uuid)
            and value["library"] == LIBRARY and value["sample_struct_bytes"] == 32,
            "NVML response device, source or ABI differs")
    driver = value["driver_version"]
    require(type(driver) is str and 0 < len(driver) < 96
            and all(c.isdigit() or c == "." for c in driver), "Malformed NVML driver identity")
    started, finished, since = [value[k] for k in
                                ("started_epoch_us", "finished_epoch_us", "since_epoch_us")]
    require(all(_integer(x, 1, 2**63 - 1) for x in (started, finished, since, now_us))
            and since == started - WINDOW_US and started <= finished <= now_us
            and now_us - started <= WINDOW_US, "Stale or invalid NVML query interval")
    duration = value["duration_ns"]
    require(_integer(duration, 0, int(TIMEOUT_SECONDS * 1e9))
            and abs((finished - started) * 1000 - duration) <= 250_000_000,
            "NVML clock discontinuity or excessive query duration")
    require(type(value["size_status"]) is int and value["size_status"] in (0, 7)
            and type(value["read_status"]) is int and value["read_status"] == 0
            and _integer(value["capacity"], 1, MAX_PROCESSES)
            and _integer(value["count"], 1, value["capacity"])
            and type(value["samples"]) is list and len(value["samples"]) == value["count"],
            "Incomplete or unsupported NVML process read")
    rows = {}
    row_fields = {name for name, _ in Sample._fields_}
    for item in value["samples"]:
        require(type(item) is dict and set(item) == row_fields, "Malformed NVML process sample")
        pid, stamp = item["pid"], item["timeStamp"]
        require(_integer(pid, 1, 2**31 - 1) and pid not in rows, "Duplicate or invalid NVML PID")
        require(_integer(stamp, since + 1, finished) and now_us - stamp <= WINDOW_US,
                "Stale, future or wrong-cursor NVML process sample")
        require(all(_integer(item[k], 0, 100) for k in ("smUtil", "memUtil", "encUtil", "decUtil")),
                "Unavailable or invalid NVML utilization")
        require(any(item[k] for k in ("smUtil", "memUtil", "encUtil", "decUtil")),
                "NVML returned an unexplained zero-only process sample")
        rows[pid] = item
    return rows


def _json(raw):
    def pairs(items):
        result = {}
        for key, value in items:
            require(key not in result, "Duplicate NVML JSON field")
            result[key] = value
        return result
    def invalid(value):
        raise ValueError("Nonfinite NVML JSON value")
    return json.loads(raw, object_pairs_hook=pairs, parse_constant=invalid)


def read(uuid):
    """The timeout also bounds native-driver hangs; no driver import in the owner."""
    _uuid(uuid)
    completed = subprocess.run(
        [sys.executable, "-I", "-B", str(Path(__file__).resolve()), "--uuid", uuid],
        stdin=subprocess.DEVNULL, capture_output=True, timeout=TIMEOUT_SECONDS, check=False)
    require(len(completed.stdout) <= MAX_OUTPUT_BYTES and
            len(completed.stderr) <= MAX_OUTPUT_BYTES, "Unbounded NVML probe response")
    require(completed.returncode == 0, "NVML probe failed: " +
            completed.stderr.decode("utf-8", errors="replace")[:240].strip())
    require(completed.stdout, "Empty NVML probe response")
    value = _json(completed.stdout)
    validate(value, uuid, time.time_ns() // 1000)
    return value


def _proc_read(directory, name):
    fd = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_CLOEXEC | os.O_NONBLOCK,
                 dir_fd=directory)
    try:
        require(stat.S_ISREG(os.fstat(fd).st_mode), "Nonregular process custody")
        raw = os.read(fd, 16385)
        require(len(raw) <= 16384, "Unbounded process custody")
        return raw.decode("utf-8", errors="strict")
    finally:
        os.close(fd)


def process_identity(pid):
    """Bind PID generation and cgroup without trusting a cached numeric PID."""
    require(_integer(pid, 1, 2**31 - 1), "Invalid process identity")
    parent = os.open("/proc", os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC)
    try:
        directory = os.open(str(pid), os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC,
                            dir_fd=parent)
    finally:
        os.close(parent)
    try:
        metadata = os.fstat(directory)
        before = _proc_read(directory, "stat")
        cgroups = _proc_read(directory, "cgroup").splitlines()
        after = _proc_read(directory, "stat")
        def started(text):
            end = text.rfind(")")
            require(end > 0 and text[:text.find(" ")].isdigit()
                    and int(text[:text.find(" ")]) == pid, "Process stat identity differs")
            fields = text[end + 1:].split()
            require(len(fields) >= 20 and fields[19].isdigit(), "Process start time unavailable")
            return int(fields[19])
        ticks = started(before)
        require(ticks == started(after), "PID was replaced during observation")
        group = [line[3:] for line in cgroups if line.startswith("0::")]
        require(len(group) == 1 and group[0].startswith("/")
                and ".." not in Path(group[0]).parts, "Unified process cgroup unavailable")
        hz = os.sysconf("SC_CLK_TCK")
        require(type(hz) is int and 1 <= hz <= 1_000_000, "Invalid process clock resolution")
        wall_before = time.time_ns()
        boot = time.clock_gettime_ns(time.CLOCK_BOOTTIME)
        wall_after = time.time_ns()
        require(0 <= wall_after - wall_before <= 50_000_000, "Process clock observation was interrupted")
        # stat starttime is rounded to ticks. Use the end of that tick and the
        # later wall observation, so a retained sample cannot belong to an older PID.
        born_upper = wall_after - boot + ((ticks + 1) * 1_000_000_000 + hz - 1) // hz
        return {"pid": pid, "starttime_ticks": ticks, "cgroup": group[0],
                "uid": metadata.st_uid, "device": metadata.st_dev, "inode": metadata.st_ino,
                "born_upper_epoch_us": (born_upper + 999) // 1000}
    finally:
        os.close(directory)


def same_process(left, right):
    return all(left.get(key) == right.get(key) for key in
               ("pid", "starttime_ticks", "cgroup", "uid", "device", "inode"))


class OwnedPids(set):
    """Set-compatible cgroup snapshot; legacy callers without custody keep fallback."""
    def __init__(self, pids, group):
        super().__init__(pids)
        self.identities = None
        try:
            require(len(self) <= MAX_PROCESSES, "Too many worker processes")
            identities = {pid: process_identity(pid) for pid in self}
            require(all(item["cgroup"] == group or item["cgroup"].startswith(group + "/")
                        for item in identities.values()), "Worker moved outside its source cgroup")
            self.identities = identities
        except (OSError, ValueError):
            pass  # Existing pmon behavior stays available; new attribution is unproven.


def attribute(uuid, pids, owned_pids):
    """Return verified rows only. Missing PIDs remain unknown to the caller."""
    evidence = {"source": "nvmlDeviceGetProcessUtilization", "status": "fallback",
                "scope": "Returned recent per-process samples; no absence-as-zero inference"}
    try:
        require(len(pids) <= MAX_PROCESSES and len(owned_pids) <= MAX_PROCESSES,
                "Process set is unbounded")
        tracked = set(pids) | set(owned_pids)
        require(len(tracked) <= MAX_PROCESSES, "Combined process set is unbounded")
        before = {pid: process_identity(pid) for pid in tracked}
        if owned_pids:
            original = getattr(owned_pids, "identities", None)
            require(type(original) is dict and set(original) == set(owned_pids)
                    and all(same_process(original[pid], before[pid]) for pid in owned_pids),
                    "Original worker cgroup/PID custody is unavailable or changed")
        value = read(uuid)
        after = {pid: process_identity(pid) for pid in tracked}
        rows = validate(value, uuid, time.time_ns() // 1000)
        require(set(rows) <= set(pids), "New GPU PID appeared outside the observed process cohort")
        require(all(same_process(before[pid], after[pid]) for pid in tracked),
                "GPU process identity or cgroup changed during measurement")
        require(all(item["timeStamp"] >= max(before[pid]["born_upper_epoch_us"],
                                             after[pid]["born_upper_epoch_us"])
                    for pid, item in rows.items()), "NVML sample predates this PID generation")
        evidence.update(status="returned-samples", uuid=uuid, driver_version=value["driver_version"],
                        since_epoch_us=value["since_epoch_us"], finished_epoch_us=value["finished_epoch_us"],
                        returned_count=len(rows), omitted_pids=sorted(set(pids) - set(rows)),
                        samples=[{"pid": pid, "sm_pct": item["smUtil"], "timestamp_us": item["timeStamp"],
                                  "starttime_ticks": after[pid]["starttime_ticks"]}
                                 for pid, item in sorted(rows.items())])
        return {pid: item["smUtil"] for pid, item in rows.items()}, evidence
    except (OSError, ValueError, TypeError, KeyError, AttributeError, OverflowError,
            subprocess.SubprocessError) as exc:
        evidence["reason"] = str(exc)[:240]
        return {}, evidence


def main():
    parser = argparse.ArgumentParser(description="Read bounded NVML process telemetry without compute")
    parser.add_argument("--uuid", required=True)
    args = parser.parse_args()
    try:
        value = probe(args.uuid)
        validate(value, args.uuid, time.time_ns() // 1000)
        encoded = json.dumps(value, separators=(",", ":"), allow_nan=False).encode()
        require(len(encoded) <= MAX_OUTPUT_BYTES, "NVML response exceeds its bound")
        sys.stdout.buffer.write(encoded + b"\n")
    except (OSError, ValueError, TypeError, AttributeError, OverflowError) as exc:
        sys.stderr.write(type(exc).__name__ + ": " + str(exc)[:240] + "\n")
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
