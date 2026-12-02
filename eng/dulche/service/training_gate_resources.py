"""Opt-in CPU evaluation resource custody for the existing durable Cycle owner.

This module does not evaluate a model or attest quality. It binds the independent
gate process, its resource window, cancellation and restoration before a receipt
can be consumed.
"""
from __future__ import annotations

import hashlib
import json
import os
import re
import stat
from pathlib import Path
import time
from urllib.parse import quote

from engine_profiles import atomic_json
import training_jobs as jobs

MODE = "exclusive-cpu-v1"
SCHEMA = "dulche-gate-resource-owner-v1"


def unit_properties(unit):
    fields = ("LoadState", "ActiveState", "SubState", "MainPID", "ExecMainPID",
              "ExecMainStartTimestampMonotonic", "InvocationID", "ControlGroup")
    reply = jobs.run(["systemctl", "--user", "show", unit,
                      *[arg for field in fields for arg in ("-p", field)]],
                     check=False, timeout=5)
    result = dict(line.split("=", 1) for line in reply.stdout.splitlines() if "=" in line)
    jobs.require(result.get("LoadState") == "not-found" or
                 (reply.returncode == 0 and result.get("ActiveState")),
                 "Cannot confirm evaluation unit state")
    return result


def unit_identity(unit, props):
    group = props.get("ControlGroup", "")
    invocation = props.get("InvocationID", "")
    pid = int(props.get("ExecMainPID") or 0)
    started = int(props.get("ExecMainStartTimestampMonotonic") or 0)
    jobs.require(group.startswith("/user.slice/") and Path(group).name == unit
                 and all(part not in ("", ".", "..") for part in group.split("/")[1:]),
                 "Gate process has no exact owned cgroup")
    jobs.require(re.fullmatch(r"[0-9a-f]{32}", invocation) is not None
                 and invocation != "0"*32 and pid > 0 and started > 0,
                 "Gate invocation identity is unavailable")
    return {"invocation_id": invocation, "exec_main_pid": pid,
            "unit_started_monotonic": started, "cgroup": group}


def _proc_ticks(pid):
    value = (Path("/proc") / str(pid) / "stat").read_text()
    fields = value.rpartition(")")[2].split()
    jobs.require(len(fields) > 19 and int(fields[19]) > 0, "Invalid gate process identity")
    return int(fields[19])


def cgroup_state(group, expected=None):
    """Inspect the exact cgroup without following symlinks or trusting unit state."""
    jobs.require(group.startswith("/user.slice/") and
                 all(part not in ("", ".", "..") for part in group.split("/")[1:]),
                 "Invalid evaluation cgroup")
    fd = os.open("/sys/fs/cgroup", os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        try:
            for part in group.split("/")[1:]:
                child = os.open(part, os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=fd)
                os.close(fd)
                fd = child
        except FileNotFoundError:
            return {"exists": False, "identity": None, "empty": True}
        st = os.fstat(fd)
        identity = {"device": st.st_dev, "inode": st.st_ino}
        jobs.require(expected is None or identity == expected, "Evaluation cgroup identity changed")
        def read(name):
            item = os.open(name, os.O_RDONLY | os.O_NOFOLLOW, dir_fd=fd)
            try:
                data = os.read(item, 4097)
                jobs.require(len(data) <= 4096, "Evaluation cgroup report exceeds its bound")
                return data.decode("ascii")
            finally:
                os.close(item)
        events = dict(line.split() for line in read("cgroup.events").splitlines())
        jobs.require(events.get("populated") in ("0", "1"), "Evaluation cgroup population is unavailable")
        procs = read("cgroup.procs").split()
        jobs.require(all(value.isdigit() for value in procs), "Invalid cgroup process report")
        return {"exists": True, "identity": identity,
                "empty": events["populated"] == "0" and not procs}
    finally:
        os.close(fd)


def process_identity(unit, props):
    witness = unit_identity(unit, props)
    pid = int(props.get("MainPID") or 0)
    jobs.require(pid == witness["exec_main_pid"], "Gate process identity changed")
    ticks = _proc_ticks(pid)
    groups = (Path("/proc") / str(pid) / "cgroup").read_text().splitlines()
    group = cgroup_state(witness["cgroup"])
    jobs.require(group["exists"] and "0::" + witness["cgroup"] in groups
                 and _proc_ticks(pid) == ticks, "Gate process/cgroup identity differs")
    return {**witness, "pid": pid, "starttime_ticks": ticks,
            "cgroup_identity": group["identity"]}


def same_invocation(props, witness):
    """Return whether a loaded unit may be stopped; cleared metadata grants no custody."""
    terminal = (props.get("LoadState") == "not-found" or
                props.get("ActiveState") in ("inactive", "failed"))
    main = int(props.get("MainPID") or 0)
    jobs.require(main in (0, witness["exec_main_pid"]), "Evaluation process identity changed")
    pairs = (("InvocationID", "invocation_id"),
             ("ExecMainPID", "exec_main_pid"),
             ("ExecMainStartTimestampMonotonic", "unit_started_monotonic"),
             ("ControlGroup", "cgroup"))
    complete = True
    for source, target in pairs:
        actual = props.get(source) or ""
        if source in ("ExecMainPID", "ExecMainStartTimestampMonotonic"):
            actual = int(actual or 0)
            absent = actual == 0
        else:
            absent = actual in ("", "0"*32)
        if absent and terminal and main == 0:
            complete = False
            continue
        jobs.require(actual == witness[target], "Evaluation invocation identity changed")
    jobs.require(complete or terminal, "Evaluation invocation identity is unavailable")
    return complete and props.get("LoadState") != "not-found"


def process_drained(witness, process):
    try:
        ticks = _proc_ticks(witness["exec_main_pid"])
        gone = bool(process and ticks != process["starttime_ticks"])
    except FileNotFoundError:
        gone = True
    group = cgroup_state(witness["cgroup"], witness.get("cgroup_identity"))
    return {"process_gone": gone, "cgroup_empty": group["empty"],
            "cgroup": group, "verified": gone and group["empty"]}


def read_receipt(path, expected=None):
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW)
    try:
        before = os.fstat(fd)
        jobs.require(stat.S_ISREG(before.st_mode) and before.st_size <= 1024**2,
                     "Invalid evaluation receipt file")
        with os.fdopen(os.dup(fd), "rb") as stream:
            raw = stream.read(1024**2 + 1)
        after = os.fstat(fd)
        stamp = lambda value: (value.st_dev, value.st_ino, value.st_size,
                               value.st_mtime_ns, value.st_ctime_ns)
        jobs.require(len(raw) <= 1024**2 and stamp(before) == stamp(after),
                     "Evaluation receipt changed while reading")
    finally:
        os.close(fd)
    digest = hashlib.sha256(raw).hexdigest()
    jobs.require(expected is None or digest == expected, "Verified evaluation receipt changed")
    value = json.loads(raw)
    jobs.require(isinstance(value, dict), "Expected an evaluation receipt object")
    return value, digest


def _record(owner, gate):
    jobs.require(type(gate.get("round")) is int and 0 <= gate["round"] <= 128
                 and gate.get("stage") in ("baseline", "review", "final"),
                 "Invalid evaluation stage identity")
    folder = owner.root / "gates" / f"{gate['round']:04d}-{gate['stage']}"
    path = folder / "resources.json"
    binding = {"schema": SCHEMA, "request_id": gate["request_id"],
               "request_sha256": jobs.canonical_digest(gate),
               "owner": gate["resource_window_owner"],
               "unit": "dulche-gate-" + gate["request_id"] + ".service"}
    if path.exists():
        record = jobs.json_file(path)
        jobs.require(all(record.get(k) == v for k, v in binding.items()),
                     "Evaluation resource journal identity differs")
    else:
        record = {**binding, "phase": "new"}
        atomic_json(path, record)
    return folder, path, record


def _save(path, record):
    record["updated_epoch"] = time.time()
    atomic_json(path, record)


def _window(owner, gate, *, historical=False):
    path = "resources/training-window"
    if historical:
        path += "?owner=" + quote(gate["resource_window_owner"], safe="")
    return owner.api(path)


def _interruption(owner, d, gate):
    if (owner.root / "pause.json").exists():
        return "operator-pause"
    stopped, generation = jobs.stop_state(owner.state)
    if stopped or generation != gate["stop_generation"]:
        return "operator-stop"
    if owner.clock() >= gate["evaluation_deadline_epoch"]:
        return "evaluation-deadline"
    return None


def _held(gate, window):
    return (window.get("owner") == gate["resource_window_owner"]
            and window.get("phase") == "held" and window.get("release_valid") is True
            and not window.get("direct_inference_waiting")
            and not window.get("broker_inference_waiting")
            and [m.get("id") for m in window.get("models", [])] == gate["resource_models"])


def _record_window_loss(owner, gate, record, window):
    """Retain bounded diagnostics at the instant custody or inference priority changes."""
    record["last_window_loss"] = {
        "observed_epoch": owner.clock(),
        "stage": record["phase"],
        "expected_owner": gate["resource_window_owner"],
        "owner": str(window.get("owner"))[:128] if window.get("owner") is not None else None,
        "phase": str(window.get("phase"))[:40],
        "release_valid": window.get("release_valid") is True,
        "direct_inference_waiting": window.get("direct_inference_waiting") is True,
        "broker_inference_waiting": window.get("broker_inference_waiting") is True,
        "models": [str(m.get("id"))[:200] for m in window.get("models", [])[:8]
                   if isinstance(m, dict)],
        "error": str(window["error"])[:500] if window.get("error") is not None else None,
    }


def _dispatch(owner, d, gate, folder, path, record):
    configured = d["plan"]["gate_executable"]
    exe = jobs.verified_artifact(configured)
    w, sha = owner.trainer.workflow(d["plan"]["workflow"])
    jobs.require(sha == d["workflow_sha256"], "Evaluation workflow changed")
    host = jobs.host_sample(folder)
    limits = w["limits"]
    jobs.require(host["available_disk_bytes"] >= 50*jobs.GiB + limits["checkpoint_reserve_bytes"],
                 "Evaluation is waiting for checkpoint storage headroom")
    jobs.require(host["available_ram_bytes"] >= (limits["ram_mib"]+limits["min_free_ram_mib"])*jobs.MiB,
                 "Evaluation is waiting for approved RAM and desktop headroom")
    remaining = int(gate["evaluation_deadline_epoch"] - owner.clock())
    jobs.require(remaining > 0, "Evaluation cutoff reached")
    marker = folder / "dispatched.json"
    args = ["systemd-run", "--user", "--unit="+record["unit"],
            "-p", "Type=exec", "-p", "RemainAfterExit=yes", "-p", "Restart=no",
            "-p", "KillMode=control-group", "-p", "TimeoutStopSec=5s",
            "-p", "OOMPolicy=stop", "-p", "NoNewPrivileges=yes", "-p", "ProtectControlGroups=yes",
            "-p", "ProtectSystem=strict", "-p", "ProtectHome=read-only",
            "-p", "ReadWritePaths="+jobs.unit_argument(folder),
            "-p", "CPUQuota="+str(10*max(os.cpu_count() or 1, 1))+"%",
            "-p", "MemoryMax="+str(limits["ram_mib"])+"M", "-p", "MemorySwapMax=0",
            "-p", "RuntimeMaxSec="+str(remaining)+"s",
            "--setenv=CUDA_VISIBLE_DEVICES="]
    devices = [*Path("/dev").glob("nvidia*"), Path("/dev/dri"), Path("/dev/kfd"),
               Path("/dev/vfio"), Path("/dev/iommu")]
    args += ["-p", "InaccessiblePaths="+" ".join("-"+str(p) for p in devices),
             str(exe), str(folder/"request.json"), str(folder/"receipt.json")]
    # The Cycle driver lock excludes explicit Cycle controls; SQLite excludes
    # a new global Stop between the final check and this exact process dispatch.
    with jobs.stop_fence(owner.state, gate["stop_generation"]):
        jobs.require(_interruption(owner, d, gate) is None, "Evaluation admission was stopped")
        atomic_json(marker, {"unit": record["unit"].removesuffix(".service"),
                             "at": owner.clock(), "accepted": False,
                             "executable": configured})
        record["phase"] = "dispatching"
        _save(path, record)
        jobs.run(args)
        atomic_json(marker, {"unit": record["unit"].removesuffix(".service"),
                             "at": owner.clock(), "accepted": True,
                             "executable": configured})
    record["phase"] = "running"
    _save(path, record)


def _settled_without_receipt(record, reason, explicit_interrupt):
    # Control callers settle their own paused/deadline transition. An expired
    # evaluator in an otherwise active Cycle is instead a completed technical
    # failure; returning None forever would conceal it after the mentor restored.
    if explicit_interrupt or reason in ("operator-pause", "operator-stop"):
        return None
    if reason == "evaluation-deadline" or record.get("stop_reason") == "evaluation-deadline":
        raise ValueError("Independent evaluation reached its time limit without a qualified receipt; "
                         "partial evidence is retained and explicit retry is required")
    raise ValueError(record.get("receipt_error",
        "Independent evaluation settled without a qualified receipt; explicit retry required"))


def advance(owner, d, gate, *, interrupt=None):
    """Return a settled receipt, or None while the exact resource owner advances."""
    jobs.require(gate.get("gate_resource_mode") == MODE and gate.get("cycle") == owner.id
                 and gate.get("resource_models") == d["plan"]["models"]
                 and gate.get("resource_window_owner") == "gate-" + gate["request_id"]
                 and type(gate.get("stop_generation")) is int and gate["stop_generation"] >= 0
                 and type(gate.get("evaluation_deadline_epoch")) in (int, float)
                 and 0 < gate["evaluation_deadline_epoch"] < 32_503_680_000,
                 "Evaluation resource request binding differs")
    folder, path, record = _record(owner, gate)
    receipt = folder / "receipt.json"
    marker_path = folder / "dispatched.json"
    if record["phase"] == "restored":
        if receipt.exists() and record.get("receipt_verified"):
            return read_receipt(receipt, record["receipt_sha256"])[0]
        return _settled_without_receipt(record, interrupt or _interruption(owner, d, gate), interrupt)
    reason = interrupt or _interruption(owner, d, gate)
    if reason:
        record.setdefault("stop_reason", reason)
        _save(path, record)
    if record["phase"] in ("new", "waiting-for-mentor", "acquiring") and not reason:
        if record["phase"] != "acquiring":
            model = owner.api("models/" + quote(d["plan"]["mentor"], safe=""))
            if model.get("state") != "loaded" or model.get("manual_suspended"):
                record.update(phase="waiting-for-mentor", mentor_state=model.get("state"),
                              waiting_reason="Mentor readiness is required before CPU evaluation")
                _save(path, record)
                message = "Waiting for mentor readiness before CPU evaluation; no worker has started"
                if d.get("reason") != message:
                    d["reason"] = message
                    owner.save(d)
                return None
        record["phase"] = "acquiring"
        _save(path, record)
        window = owner.api("resources/training-window/acquire",
                           {"owner": gate["resource_window_owner"], "models": gate["resource_models"]})
        jobs.require(window.get("owner") == gate["resource_window_owner"],
                     "Evaluation received a different resource window")
        record["window"] = window
        if window.get("phase") == "held":
            jobs.require(_held(gate, window), "Evaluation inference release is not verified")
            record["phase"] = "held"
        elif window.get("phase") == "restored":
            raise ValueError("This evaluation window is already retired; explicitly retry the gate")
        _save(path, record)
        if record["phase"] != "held":
            return None
    if record["phase"] == "held" and not reason and not marker_path.exists():
        window = _window(owner, gate)
        if not _held(gate, window):
            _record_window_loss(owner, gate, record, window)
            record.setdefault("stop_reason", "resource-window-or-inference-priority")
            reason = record["stop_reason"]
            _save(path, record)
        else:
            _dispatch(owner, d, gate, folder, path, record)
    marker = jobs.json_file(marker_path) if marker_path.exists() else None
    if marker:
        jobs.require(marker.get("unit")+".service" == record["unit"]
                     and marker.get("executable") == d["plan"]["gate_executable"],
                     "Evaluation dispatch journal identity differs")
        props = unit_properties(record["unit"])
        # Keep the invocation even after its main process exits. A unit name or
        # failed state is not custody and never proves the cgroup has drained.
        if record.get("unit_identity") is None and marker.get("accepted") is True:
            try:
                witness = unit_identity(record["unit"], props)
                group = cgroup_state(witness["cgroup"])
                witness["cgroup_identity"] = group["identity"]
                record["unit_identity"] = witness
                _save(path, record)
            except (OSError, ValueError, KeyError, IndexError) as exc:
                record["capture_error"] = str(exc)[:200]
                _save(path, record)
        witness = record.get("unit_identity")
        owned = same_invocation(props, witness) if witness else False
        if props.get("SubState") == "running" and owned:
            if record.get("process") is None:
                try:
                    record["process"] = process_identity(record["unit"], props)
                    jobs.require(all(record["process"].get(k) == v for k, v in witness.items()),
                                 "Evaluation invocation changed while capturing process")
                    _save(path, record)
                except (OSError, ValueError, KeyError, IndexError) as exc:
                    record.pop("process", None)
                    record["capture_error"] = str(exc)[:200]
                    _save(path, record)
            else:
                jobs.require(process_identity(record["unit"], props) == record["process"],
                             "Evaluation process identity changed")
        # A proved, drained evaluator no longer needs the held window. The
        # restoration worker intentionally leaves "held"; continue validating
        # the exact invocation and cgroup below without inventing a priority loss.
        if not reason and not record.get("process_stop_verified"):
            window = _window(owner, gate)
            if not _held(gate, window):
                _record_window_loss(owner, gate, record, window)
                reason = "resource-window-or-inference-priority"
                record.setdefault("stop_reason", reason)
                _save(path, record)
        should_stop = reason or receipt.exists() or props.get("SubState") in ("exited", "failed")
        if should_stop and owned and marker.get("accepted") is True:
            # Recheck immediately before the control operation, including exited
            # units whose ExecMainPID/InvocationID may now name a replacement.
            owned = same_invocation(unit_properties(record["unit"]), witness)
            if owned:
                cgroup_state(witness["cgroup"], witness.get("cgroup_identity"))
                record["phase"] = "settling"
                _save(path, record)
                jobs.run(["systemctl", "--user", "stop", record["unit"]], check=False, timeout=15)
        props = unit_properties(record["unit"])
        if witness:
            same_invocation(props, witness)
        terminal = (props.get("LoadState") == "not-found" or
                    props.get("ActiveState") in ("inactive", "failed"))
        if not terminal or owner.unit(record["unit"]) not in ("inactive", "failed", "absent"):
            return None
        if witness is None:
            record["settlement_error"] = "No independently observed evaluation invocation; custody remains uncertain"
            _save(path, record)
            return None
        drained = process_drained(witness, record.get("process"))
        record["settlement_observation"] = drained
        _save(path, record)
        if not drained["verified"]:
            return None
        # A new invocation between the drain observation and publication must
        # retain the window, even if the previous evaluator has already exited.
        same_invocation(unit_properties(record["unit"]), witness)
        record["process_stop_verified"] = True
        record["settled_epoch"] = owner.clock()
        if receipt.exists():
            value, receipt_sha = read_receipt(receipt, record.get("receipt_sha256"))
            execution = value.get("execution") or {}
            process = record.get("process") or {}
            verified = (process and execution.get("pid") == process.get("pid")
                        and execution.get("starttime_ticks") == process.get("starttime_ticks")
                        and execution.get("process_stop_verified") is False)
            record["receipt_verified"] = bool(verified)
            record["receipt_sha256"] = receipt_sha
            if not verified:
                record["receipt_error"] = "Evaluation receipt lacks the independently observed process identity"
        _save(path, record)
    # Never reload inference while the evaluator's exact unit may still hold RAM.
    window = _window(owner, gate, historical=True)
    if window.get("owner") == gate["resource_window_owner"]:
        record["phase"] = "restoring"
        _save(path, record)
        window = owner.api("resources/training-window/release", {"owner": gate["resource_window_owner"]})
        jobs.require(window.get("owner") == gate["resource_window_owner"],
                     "Evaluation restoration owner differs")
        record["restoration"] = window
        _save(path, record)
        if window.get("phase") != "restored":
            return None
    elif window.get("phase") != "idle":
        raise ValueError("Evaluation resource ownership is unavailable")
    record["phase"] = "restored"
    _save(path, record)
    if receipt.exists() and record.get("receipt_verified"):
        return read_receipt(receipt, record["receipt_sha256"])[0]
    return _settled_without_receipt(record, reason, interrupt)


def interrupt(owner, d, reason):
    folder = owner.stage_dir(d)
    if not (folder / "request.json").exists():
        return True
    gate = jobs.json_file(folder / "request.json")
    advance(owner, d, gate, interrupt=reason)
    return jobs.json_file(folder / "resources.json").get("phase") == "restored"
