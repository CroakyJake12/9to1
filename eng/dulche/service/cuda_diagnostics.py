#!/usr/bin/python3
"""One bounded CUDA query under the existing training resource/isolation owners.

A diagnostic result is never optimizer progress, a model qualification or a
training completion. This module intentionally has no general task/plugin API.
"""
from __future__ import annotations

import argparse
import contextlib
import fcntl
import hashlib
import inspect
import json
import os
from pathlib import Path
import subprocess
import sys
import time
import uuid

from engine_profiles import atomic_json
import training_jobs as jobs
import training_gate_resources as custody
from cuda_diagnostic_worker import SCHEMA, load_cache_configuration, read_pin
from physical_admission import training_claim

HERE = Path(__file__).resolve()
TERMINAL = {"completed", "cancelled", "expired", "failed", "interrupted", "outcome-unknown"}


def pin(path):
    path = Path(path).resolve(strict=True)
    return {"path": str(path), "sha256": jobs.digest(path)}


def save_new(path, raw, mode=0o400):
    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, mode)
    with os.fdopen(fd, "wb") as stream:
        stream.write(raw)
        stream.flush()
        os.fsync(stream.fileno())
    return pin(path)


def owner_sources():
    return [pin(path) for path in sorted(HERE.parent.glob("*.py"))
            if not path.name.startswith("test_")]


def cache_sources(spec):
    root = Path(spec["deployment"]["root"])
    sources = spec["deployment"]["sources"]
    result = {}
    for key, name in (("backend", "alora_backend.py"), ("worker", "alora_backend_worker.py")):
        matches = [reference for reference in sources
                   if reference.get("path") == str(root/"bridge"/name)]
        jobs.require(len(matches) == 1, "Original cache source provenance is unavailable or ambiguous")
        result[key] = matches[0]
    return result


def prepare(state, workflow, output, collector):
    """Freeze a reviewable diagnostic artifact; never register or start it."""
    trainer = jobs.TrainingJobs(state)
    w, sha = trainer.workflow(workflow)
    jobs.require(w["device"] != "cpu" and len(w.get("arguments", [])) == 4
                 and w["arguments"][::2] == ["--spec", "--spec-sha256"],
                 "Use an exact recovered GPU workflow as diagnostic provenance")
    source = {"path": w["arguments"][1], "sha256": w["arguments"][3]}
    from alora_backend import verify_deployment
    spec = verify_deployment(source["path"], source["sha256"], runtime=False)
    venv = Path(spec["deployment"]["venv_root"])
    runtime = venv/"lib/python3.12/site-packages/nvidia/cu13/lib/libcudart.so.13"
    jobs.require(spec["device"] == w["device"] and runtime.is_file(),
                 "The original workflow CUDA runtime is unavailable")
    caches = cache_sources(spec)
    load_cache_configuration(caches)  # Verify definitions only; no environment or output mutation.
    output = Path(output)
    jobs.require(output.is_absolute() and not output.exists() and ".." not in output.parts,
                 "Use a new absolute frozen diagnostic directory")
    output.mkdir(mode=0o700)
    worker = save_new(output/"cuda_diagnostic_worker.py", HERE.with_name("cuda_diagnostic_worker.py").read_bytes())
    collector = save_new(output/"trace_collector.py", read_pin(pin(collector), 1024**2))
    config = {
        "schema": SCHEMA, "purpose": "cuda-init-diagnostic", "operation": "cudaGetDeviceCount",
        "source_workflow": {"id": workflow, "registration_sha256": sha, "record_digest": jobs.canonical_digest(w)},
        "source_deployment": source, "device": w["device"], "limits": w["limits"],
        "python": spec["python"], "venv_root": str(venv), "runtime_library": pin(runtime),
        "pyvenv_cfg": spec["recovered_backend"]["pyvenv_cfg"],
        "distribution_lock": spec["recovered_backend"]["distribution_lock"],
        "cache_configuration": caches,
        "strace": pin("/usr/bin/strace"), "collector": collector, "worker_source": worker,
        "execution_seconds": 20, "admission_seconds": 120, "trace_limit_bytes": 64*jobs.MiB,
        "training_started": False, "optimizer_updates": 0, "promotion": False}
    config_pin = save_new(output/"configuration.json", json.dumps(config, sort_keys=True).encode()+b"\n")
    # Execute verified module bytes. The launcher embeds its absolute source
    # path and configuration; it does not rely on a mutable import search path.
    bootstrap = ("#!"+config["python"]["path"]+" -I\n"
                 "import hashlib,json,os,stat,sys\nfrom pathlib import Path\n"
                 "def require(value,message):\n    if not value: raise ValueError(message)\n"+
                 inspect.getsource(read_pin)+"\nCONFIG="+repr(config_pin)+"\n"
                 "config=json.loads(read_pin(CONFIG))\n"
                 "source=config['worker_source']\n"
                 "namespace={'__file__':source['path'],'__name__':'frozen_cuda_diagnostic'}\n"
                 "exec(compile(read_pin(source),source['path'],'exec'),namespace)\n"
                 "raise SystemExit(namespace['main'](CONFIG,config,__file__,sys.argv[1:]))\n")
    executable = save_new(output/"worker", bootstrap.encode(), 0o500)
    task = {"schema": SCHEMA, "purpose": "cuda-init-diagnostic", "configuration": config_pin,
            "executable": executable, "owner": pin(HERE),
            "isolation": pin(HERE.with_name("training_worker_exec.py")), "owner_sources": owner_sources()}
    return save_new(output/"task.json", json.dumps(task, sort_keys=True).encode()+b"\n")


def verify_task(state, task_pin):
    task = json.loads(read_pin(task_pin, 1024**2))
    jobs.require(task.get("schema") == SCHEMA and task.get("purpose") == "cuda-init-diagnostic",
                 "Unsupported diagnostic contract")
    config = json.loads(read_pin(task["configuration"], 1024**2))
    jobs.require(config.get("schema") == SCHEMA and config.get("purpose") == "cuda-init-diagnostic"
                 and config.get("operation") == "cudaGetDeviceCount"
                 and config.get("execution_seconds") == 20 and config.get("admission_seconds") == 120
                 and config.get("trace_limit_bytes") == 64*jobs.MiB,
                 "Diagnostic scope or bounds changed")
    for key in ("owner", "isolation", "executable"):
        jobs.verified_artifact(task[key])
    jobs.require(task["owner"] == pin(HERE) and task["isolation"] == pin(HERE.with_name("training_worker_exec.py")),
                 "Diagnostic owner/isolation source differs from the reviewed artifact")
    jobs.require(task.get("owner_sources") == owner_sources(),
                 "Diagnostic owner import source closure changed")
    for key in ("runtime_library", "pyvenv_cfg", "distribution_lock", "strace", "collector", "worker_source", "source_deployment"):
        read_pin(config[key])
    jobs.verified_artifact(config["python"])
    w, sha = jobs.TrainingJobs(state).workflow(config["source_workflow"]["id"])
    jobs.require(sha == config["source_workflow"]["registration_sha256"]
                 and jobs.canonical_digest(w) == config["source_workflow"]["record_digest"]
                 and w["limits"] == config["limits"] and w["device"] == config["device"],
                 "Original workflow/resource provenance changed")
    spec = json.loads(read_pin(config["source_deployment"]))
    jobs.require(w["arguments"] == ["--spec", config["source_deployment"]["path"],
                                   "--spec-sha256", config["source_deployment"]["sha256"]]
                 and config["python"] == spec["python"]
                 and config["venv_root"] == spec["deployment"]["venv_root"]
                 and config["pyvenv_cfg"] == spec["recovered_backend"]["pyvenv_cfg"]
                 and config["distribution_lock"] == spec["recovered_backend"]["distribution_lock"]
                 and config.get("cache_configuration") == cache_sources(spec)
                 and Path(config["runtime_library"]["path"]) ==
                     Path(config["venv_root"])/"lib/python3.12/site-packages/nvidia/cu13/lib/libcudart.so.13",
                 "Diagnostic does not reuse the exact original native environment")
    load_cache_configuration(config["cache_configuration"])
    return task, config, w


def worker_spec(task, config, source):
    w = dict(source)
    refs = [*w.get("inputs", []), task["configuration"], task["executable"],
            *config["cache_configuration"].values(),
            *[config[k] for k in ("runtime_library", "pyvenv_cfg", "distribution_lock",
                                  "strace", "collector", "worker_source")]]
    refs = {r["path"]: r for r in refs}
    w.update(executable=task["executable"], arguments=["--trace"],
             cwd=str(Path(task["executable"]["path"]).parent), inputs=list(refs.values()),
             limits={**source["limits"], "wall_seconds": 20, "startup_timeout_seconds": 20,
                     "progress_timeout_seconds": 20, "checkpoint_grace_seconds": 5})
    return w


class Diagnostic:
    def __init__(self, state, ident):
        self.state = Path(state).resolve()
        jobs.require(type(ident) is str and __import__("re").fullmatch(r"[0-9a-f]{32}", ident),
                     "Use an exact diagnostic task identity")
        self.id = ident
        self.root = self.state/"diagnostics/cuda"/ident
        self.file = self.root/"status.json"
        self.trainer = jobs.TrainingJobs(self.state)

    def save(self, s):
        s["updated_epoch"] = time.time()
        atomic_json(self.file, s)

    def cancelled(self, s):
        if (self.root/"cancel.json").exists():
            return "operator-cancel"
        stopped, generation = jobs.stop_state(self.state)
        if stopped or generation != s["stop_generation"]:
            return "operator-stop"
        return None

    def observe(self, s, w):
        props = custody.unit_properties(s["worker_unit"])
        process = custody.process_identity(s["worker_unit"], props)
        if s.get("process"):
            jobs.require(process == s["process"], "Diagnostic process identity changed")
            return props
        # A lost systemd acknowledgement may be reconciled only from the exact
        # live command, environment, new invocation and owned cgroup.
        proc = Path("/proc")/str(process["pid"])
        argv = (proc/"cmdline").read_bytes().split(b"\0")
        expected = os.fsencode(w["executable"]["path"])
        setup = os.fsencode(str(HERE.with_name("training_worker_exec.py")))
        jobs.require(expected in argv or setup in argv and os.fsencode(str(self.root)) in argv,
                     "Unacknowledged worker command differs")
        env = dict(value.split(b"=",1) for value in (proc/"environ").read_bytes().split(b"\0") if b"=" in value)
        jobs.require(env.get(b"DULCHE_TRAIN_JOB") == self.id.encode()
                     and env.get(b"CUDA_VISIBLE_DEVICES") == w["device"].encode()
                     and process["unit_started_monotonic"] >= int(s["dispatch_monotonic"]*1e6),
                     "Unacknowledged worker owner or invocation differs")
        jobs.require(custody.process_identity(s["worker_unit"], custody.unit_properties(s["worker_unit"])) == process,
                     "Worker changed during ownership observation")
        s["process"] = process
        self.save(s)
        return props

    def arm(self, s):
        import pooled_runtime as physical
        path = physical._quarantine_path(physical._runtime_directory(None), "rtx5080")
        record = {"schema": "dulche-cuda-diagnostic-release-v1", "id": self.id,
                  "configuration": s["configuration"], "worker_unit": s["worker_unit"],
                  "supervisor_unit": s["supervisor_unit"], "device": s["device"],
                  "owner_pid": os.getpid(), "created_epoch": time.time()}
        raw = json.dumps(record, sort_keys=True).encode()
        s["physical_fence"] = {"path": str(path), "sha256": hashlib.sha256(raw).hexdigest()}
        self.save(s)  # Persist the exact fence intent before the exclusive file effect.
        physical._write_fence(path, raw)

    def fence(self, s):
        import pooled_runtime as physical
        reference = s["physical_fence"]
        expected = physical._quarantine_path(physical._runtime_directory(None), "rtx5080")
        jobs.require(Path(reference["path"]) == expected, "Diagnostic physical fence path differs")
        if expected.exists():
            value = json.loads(read_pin(reference, 1024**2))
            jobs.require(value.get("schema") == "dulche-cuda-diagnostic-release-v1"
                         and value.get("id") == self.id and value.get("configuration") == s["configuration"]
                         and value.get("worker_unit") == s["worker_unit"]
                         and value.get("supervisor_unit") == s["supervisor_unit"]
                         and value.get("device") == s["device"], "Diagnostic physical fence owner differs")
        return reference

    @contextlib.contextmanager
    def dispatch_fence(self, s):
        with (self.root/"dispatch.lock").open("a") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            with jobs.stop_fence(self.state, s["stop_generation"]):
                yield

    def sample(self, source, s):
        try:
            return self.trainer._resource_sample(source, s)
        except (OSError, ValueError, KeyError, subprocess.SubprocessError) as exc:
            return {"epoch": time.time(), "causes": ["telemetry-unavailable"], "error": str(exc)[:200]}

    def settle(self, s):
        reference = self.fence(s)
        process = s.get("process")
        if not process:
            props = custody.unit_properties(s["worker_unit"])
            if (not os.path.lexists(self.root/"launch.json")
                    and props.get("LoadState") == "not-found"):
                # _start_worker publishes launch.json before any systemd effect.
                # An absent launch journal plus absent exact unit is a no-spawn
                # boundary, including a crash after arming but before dispatch.
                import pooled_runtime as physical
                ref = s["physical_fence"]
                if Path(ref["path"]).exists():
                    physical._retire_residency({Path(ref["path"]): ref["sha256"]})
                s.update(worker_stop_verified=True, worker_gpu_release_verified=True,
                         final_worker_vram_mib=0, physical_fence_retired=True,
                         process_never_dispatched=True)
                self.save(s)
                return True
            s["phase"], s["reason"] = "outcome-unknown", "Worker identity was not independently observed"
            self.save(s)
            return False
        props = custody.unit_properties(s["worker_unit"])
        owned = custody.same_invocation(props, process)
        if owned:
            custody.cgroup_state(process["cgroup"], process["cgroup_identity"])
            jobs.run(["systemctl", "--user", "stop", s["worker_unit"]], check=False, timeout=10)
        props = custody.unit_properties(s["worker_unit"])
        custody.same_invocation(props, process)
        drained = custody.process_drained(process, process)
        terminal = props.get("LoadState") == "not-found" or props.get("ActiveState") in ("inactive", "failed")
        s["settlement"] = drained
        s["worker_stop_verified"] = bool(terminal and drained["verified"])
        if not s["worker_stop_verified"]:
            s["phase"], s["reason"] = "outcome-unknown", "Exact diagnostic process/cgroup release is unverified"
            self.save(s)
            return False
        final = jobs.gpu_sample(s["device"], set(s.get("observed_pids", [])) | {process["pid"]})
        s["worker_gpu_release_verified"] = not final["visible_gpu_pids"] and final["worker_vram_mib"] == 0
        s["final_worker_vram_mib"] = final["worker_vram_mib"]
        self.save(s)
        if not s["worker_gpu_release_verified"]:
            s["phase"], s["reason"] = "outcome-unknown", "Diagnostic device allocation release is unverified"
            self.save(s)
            return False
        custody.same_invocation(custody.unit_properties(s["worker_unit"]), process)
        import pooled_runtime as physical
        ref = self.fence(s)
        physical._retire_residency({Path(ref["path"]): ref["sha256"]})
        s["physical_fence_retired"] = True
        self.save(s)
        return True

    def supervise(self):
        with (self.root/"owner.lock").open("a") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            s = jobs.json_file(self.file)
            props = custody.unit_properties(s["supervisor_unit"])
            jobs.require(int(props.get("MainPID") or 0) == os.getpid(),
                         "Diagnostic must run in its exact independent owner unit")
            task, config, source = verify_task(self.state, s["task"])
            w = worker_spec(task, config, source)
            if s.get("physical_fence") or s.get("dispatch_monotonic") is not None:
                # A restart reconciles the old effect; it never repeats CUDA.
                self.settle(s)
                if s.get("physical_fence_retired"):
                    s["phase"], s["reason"] = "interrupted", "Prior diagnostic settled; no automatic replay"
                    self.save(s)
                return s
            while time.time() < s["admission_deadline"]:
                reason = self.cancelled(s)
                if reason:
                    s.update(phase="cancelled", reason=reason)
                    self.save(s)
                    return s
                sample = self.sample(source, s)
                s.update(phase="waiting", resources=sample, reason=", ".join(sample["causes"]) or "Checking device ownership")
                self.save(s)
                if not sample["causes"]:
                    try:
                        with training_claim(s["device"]):
                            fresh = self.sample(source, s)
                            if not fresh["causes"]:
                                return self.run_claimed(s, task, config, w)
                    except Exception as exc:
                        cause = exc
                        while cause.__cause__:
                            cause = cause.__cause__
                        if not isinstance(cause, BlockingIOError):
                            raise
                        s["reason"] = "device-owner-active"
                        self.save(s)
                time.sleep(min(2, max(0, s["admission_deadline"]-time.time())))
            s.update(phase="expired", reason="Diagnostic admission deadline reached without a worker")
            self.save(s)
            return s

    def run_claimed(self, s, task, config, w):
        out = self.root/"output"
        control = self.root/"control.json"
        atomic_json(control, {"job": self.id, "action": "wait", "permit_until_monotonic": 0})
        budget = jobs.ComputeBudget()
        reason = None
        result = None
        try:
            with self.dispatch_fence(s):
                jobs.require(self.cancelled(s) is None and time.time() < s["admission_deadline"],
                             "Diagnostic admission was cancelled or expired")
                # Arm the existing physical quarantine before a worker can exist.
                self.arm(s)
                s.update(phase="dispatching", dispatch_monotonic=time.monotonic(),
                         execution_deadline=time.time()+20, absolute_deadline=time.time()+25)
                self.save(s)
                try:
                    pid, _ = self.trainer._start_worker(w, s, self.root)
                    s["start_acknowledged"] = True
                    self.save(s)
                except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as exc:
                    s["start_acknowledged"] = False
                    s["start_error"] = str(exc)[:300]
                    self.save(s)
                self.observe(s, w)
            while time.time() < s["execution_deadline"]:
                reason = self.cancelled(s)
                props = custody.unit_properties(s["worker_unit"])
                custody.same_invocation(props, s["process"])
                if reason:
                    break
                if (out/"result.json").exists():
                    result, digest = custody.read_receipt(out/"result.json")
                    s["result_sha256"] = digest
                    self.save(s)
                    break
                if props.get("SubState") != "running":
                    reason = "Diagnostic exited without a measured runtime result"
                    break
                self.observe(s, w)
                host = jobs.host_sample(self.root)
                group = jobs.group_counters(props["ControlGroup"])
                s["observed_pids"] = sorted(set(s.get("observed_pids", [])) | group["pids"])
                gpu = jobs.gpu_sample(s["device"], group["pids"])
                allowed, measured_reason, pct = budget.assess(w["limits"], host, group, gpu)
                measured_reason = jobs.resource_reason(measured_reason, {
                    **gpu, "temperature_limit_reached": gpu["temperature_c"] >= w["limits"]["max_gpu_temperature_c"]})
                if jobs.inference_busy(self.state):
                    measured_reason = "inference-priority"
                s.update(phase="running", resources={"host": host, "gpu": gpu, "reason": measured_reason,
                                                    "measured_compute_pct": pct})
                self.save(s)
                if measured_reason not in ("measuring", "budget-idle", "cpu-quota", "gpu-duty-window"):
                    reason = measured_reason
                    break
                progress = jobs.json_file(out/"progress.json") if (out/"progress.json").exists() else {}
                ready = (progress.get("schema") == SCHEMA and progress.get("purpose") == "cuda-init-diagnostic"
                         and progress.get("job") == self.id and progress.get("pid") == s["process"]["pid"]
                         and progress.get("configuration") == task["configuration"] and progress.get("phase") == "ready")
                now = time.monotonic()
                permit = now+max(0,min(.9,1-((now-budget.origin)%10))) if allowed and ready else 0
                atomic_json(control, {"job": self.id, "action": "run" if permit else "wait",
                                      "permit_until_monotonic": permit})
                time.sleep(.2)
            else:
                reason = "Diagnostic execution deadline reached"
        except Exception as exc:
            reason = str(exc)[:400]
        finally:
            atomic_json(control, {"job": self.id, "action": "stop", "permit_until_monotonic": 0})
            settled = self.settle(s) if s.get("physical_fence") else True
        if not settled:
            return s
        if self.cancelled(s):
            reason = self.cancelled(s)
        try:
            if result is not None and reason is None:
                jobs.require(result.get("schema") == SCHEMA and result.get("purpose") == "cuda-init-diagnostic"
                             and result.get("configuration") == task["configuration"] and result.get("job") == self.id
                             and result.get("pid") == s["process"]["pid"]
                             and result.get("starttime_ticks") == s["process"]["starttime_ticks"]
                             and result.get("operation") == "cudaGetDeviceCount"
                             and result.get("runtime_library") == config["runtime_library"]
                             and result.get("cache_configuration") == config["cache_configuration"]
                             and type(result.get("cuda_error_code")) is int
                             and result.get("training_started") is False and result.get("optimizer_updates") == 0
                             and result.get("promotion") is False and result.get("process_stop_verified") is False,
                             "Diagnostic result identity or truthfulness differs")
                s.update(phase="completed", reason="CUDA runtime query measured; no training performed", result=result)
            else:
                s.update(phase="cancelled" if reason and reason.startswith("operator-") else "failed",
                         reason=reason or "No measured diagnostic result")
        except (ValueError, KeyError, TypeError) as exc:
            s.update(phase="failed", reason="Invalid diagnostic result: "+str(exc)[:300])
        self.save(s)
        return s


def launch(state, task_pin):
    state = Path(state).resolve()
    stopped, generation = jobs.stop_state(state)
    jobs.require(not stopped, "Global Stop prevents diagnostic admission")
    task, config, _ = verify_task(state, task_pin)
    stopped, observed = jobs.stop_state(state)
    jobs.require(not stopped and observed == generation,
                 "Operator Stop changed during diagnostic preflight")
    ident = uuid.uuid4().hex
    owner = Diagnostic(state, ident)
    (owner.root/"output").mkdir(mode=0o700, parents=True)
    s = {"schema": SCHEMA, "purpose": "cuda-init-diagnostic", "id": ident, "task": task_pin,
         "configuration": task["configuration"], "device": config["device"], "phase": "waiting",
         "created_epoch": time.time(), "admission_deadline": time.time()+120,
         "stop_generation": generation, "checkpoint": None,
         "supervisor_unit": "dulche-cuda-diagnostic-"+ident+".service",
         "worker_unit": "dulche-cuda-diagnostic-"+ident+"-worker.service",
         "training_started": False, "optimizer_updates": 0, "promotion": False}
    owner.save(s)
    dispatch = owner.root/"owner-dispatch.json"
    atomic_json(dispatch, {"unit": s["supervisor_unit"], "acknowledgement": "pending", "created_epoch": time.time()})
    issued = False
    try:
        with jobs.stop_fence(state, generation):
            issued = True
            jobs.run(["systemd-run", "--user", "--unit="+s["supervisor_unit"],
                      "-p", "Type=exec", "-p", "Restart=no", "-p", "RuntimeMaxSec=155s",
                      "-p", "Nice=10", sys.executable, str(HERE), "--state", str(state), "supervise", ident])
    except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as exc:
        atomic_json(dispatch, {"unit": s["supervisor_unit"], "acknowledgement": "unknown" if issued else "not-issued",
                               "error": str(exc)[:300], "updated_epoch": time.time()})
        if not issued:
            s.update(phase="cancelled", reason="Operator Stop prevented owner dispatch",
                     owner_process_never_dispatched=True)
            owner.save(s)
    else:
        atomic_json(dispatch, {"unit": s["supervisor_unit"], "acknowledgement": "accepted",
                               "updated_epoch": time.time()})
    return {"id": ident, "purpose": "cuda-init-diagnostic", "status": str(owner.file),
            "training_started": False, "optimizer_updates": 0, "promotion": False}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--state", required=True)
    sub = parser.add_subparsers(dest="command", required=True)
    prepare_p = sub.add_parser("prepare")
    prepare_p.add_argument("--workflow", required=True)
    prepare_p.add_argument("--output", required=True)
    prepare_p.add_argument("--collector", required=True)
    launch_p = sub.add_parser("launch")
    launch_p.add_argument("--manifest", required=True)
    launch_p.add_argument("--sha256", required=True)
    for name in ("supervise", "cancel", "status"):
        sub.add_parser(name).add_argument("id")
    args = parser.parse_args(argv)
    if args.command == "prepare":
        result = prepare(args.state, args.workflow, args.output, args.collector)
    elif args.command == "launch":
        result = launch(args.state, {"path": args.manifest, "sha256": args.sha256})
    else:
        owner = Diagnostic(args.state, args.id)
        if args.command == "supervise":
            try:
                result = owner.supervise()
            except Exception as exc:
                result = jobs.json_file(owner.file)
                uncertain = result.get("physical_fence") and not result.get("physical_fence_retired")
                result.update(phase="outcome-unknown" if uncertain else "failed", reason=str(exc)[:400])
                owner.save(result)
        elif args.command == "cancel":
            with (owner.root/"dispatch.lock").open("a") as lock:
                fcntl.flock(lock, fcntl.LOCK_EX)
                atomic_json(owner.root/"cancel.json", {"requested_epoch": time.time()})
            result = {"id": args.id, "cancel_requested": True}
        else:
            result = jobs.json_file(owner.file)
    print(json.dumps(result, sort_keys=True))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
