"""Prepare and run an isolated, independently guarded Volta Forever pool comparison.

Preparation never starts a VM, guard, engine or GPU workload. The explicit run
command owns a separate state directory and transient combined guard, retaining
both existing guards and their exact sensor/thermal policies. Its qualification
entry cannot make a production recipe ready without exact comparison evidence.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import time
import urllib.request

from engine_profiles import INKLING_POOL, atomic_json
from volta_forever import (SOURCE_COMMIT, RELEASE_SHA256, PAYLOAD_TREE,
                           guest_recipe, pool_fingerprint)

SCHEMA = "9to1.volta-forever-pool-qualification/v1"
PROMPT = "Reply with exactly the word READY."
SERVICE = Path(__file__).resolve().parent


def _sha(path):
    with Path(path).open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def _read(path):
    from pooled_runtime import read_private_json
    return read_private_json(Path(path))


def _event(phase, **fields):
    print(json.dumps({"phase": phase, **fields}, sort_keys=True), flush=True)


def prepare(directory, source, guard_runtime, rtx_config, v100_config, vf_root, cuda12, retained_guards):
    import re
    if (not isinstance(retained_guards, (list, tuple)) or len(retained_guards) != 2
            or len(set(retained_guards)) != 2
            or any(not isinstance(unit, str) or not re.fullmatch(r"[a-z0-9-]+\.service", unit)
                   for unit in retained_guards)):
        raise ValueError("Retain exactly two identified independent guard units")
    directory = Path(directory).resolve()
    if directory.exists():
        raise ValueError("Choose a new candidate directory; preparation never overwrites evidence")
    directory.mkdir(parents=True, mode=0o700)
    service = directory / "service"
    service.mkdir(mode=0o700)
    files = {}
    for path in sorted(SERVICE.glob("*.py")):
        if not path.name.startswith("test_"):
            content = path.read_bytes()
            compile(content, str(path), "exec")
            (service / path.name).write_bytes(content)
            (service / path.name).chmod(0o400)
            files[path.name] = _sha(service / path.name)
    installed_lock = SERVICE / "volta-forever.lock.json"
    lock = installed_lock if installed_lock.is_file() else SERVICE.parent / "vendor/volta-forever.lock.json"
    from volta_forever import load_lock
    load_lock(lock)
    shutil.copyfile(lock, service / lock.name)
    (service / lock.name).chmod(0o400)
    files[lock.name] = _sha(service / lock.name)
    state = directory / "state"
    (state / "engines").mkdir(parents=True, mode=0o700)
    token = hashlib.sha256(str(directory).encode()).hexdigest()[:12]
    unit = "dulche-vf-thermal-" + token + ".service"
    rtx = next(row for row in _read(rtx_config)["devices"] if row["id"] == "rtx5080")
    v100 = next(row for row in _read(v100_config)["devices"] if row["id"] == "v100")
    from thermal_policy import active_cooling_rule
    if not active_cooling_rule(rtx, "rtx5080") or not active_cooling_rule(v100, "v100"):
        raise ValueError("Candidate preparation requires the unchanged active-cooling policies")
    devices = []
    for role, original, helper in (("rtx5080", rtx, "native_guard.py"), ("v100", v100, "pooled_guard.py")):
        row = dict(original)
        for field, action in (("stop_cmd", "stop"), ("kill_cmd", "kill"), ("verify_cmd", "verify")):
            row[field] = ["/usr/bin/python3", str(service / helper), "--state-dir", str(state), action]
        devices.append(row)
    guard_runtime = Path(guard_runtime).resolve()
    module = guard_runtime / "serve/thermal_guard.py"
    if not module.is_file():
        raise ValueError("The reviewed independent thermal guard runtime is unavailable")
    guard = {"interval_s": 1.0, "log": str(directory / "thermal-events.jsonl"),
             "status_file": str(directory / "thermal-status.json"), "devices": devices,
             "guard_unit": unit, "guard_module_sha256": _sha(module), "control_state_dir": str(state),
             "retained_guard_units": list(retained_guards)}
    atomic_json(directory / "thermal-config.json", guard)
    base = _read(source)
    base["guard_config"] = str(directory / "thermal-config.json")
    base["run_timeout"] = 900
    for key in ("volta_forever", "volta_forever_qualification", "qualification_mode", "qualification_intent_path"):
        base.pop(key, None)
    atomic_json(directory / "baseline-source.json", base)
    atomic_json(directory / "candidate.json", {
        "schema": "9to1.volta-forever-comparison/v1", "directory": str(directory),
        "state_dir": str(state), "guard_runtime": str(guard_runtime), "guard_unit": unit,
        "service_files_sha256": files, "vf_root": vf_root, "cuda12": cuda12,
        "retained_guard_units": list(retained_guards),
        "prompt": PROMPT, "expected_final": "READY", "max_tokens": 128, "seed": 1,
    })
    _event("prepared", candidate=str(directory), guard_unit=unit, gpu_work_started=False)
    return directory


def _candidate(directory):
    directory = Path(directory).resolve()
    cfg = _read(directory / "candidate.json")
    if cfg.get("schema") != "9to1.volta-forever-comparison/v1" or cfg.get("directory") != str(directory):
        raise ValueError("Candidate identity changed")
    for name, expected in cfg["service_files_sha256"].items():
        path = directory / "service" / name
        if path.is_symlink() or not path.resolve().is_relative_to(directory / "service") or _sha(path) != expected:
            raise ValueError("The frozen qualification service changed: " + name)
    return directory, cfg


def capture_dependencies(directory):
    """Bounded read-only inspection of the already-owned VM and CUDA libraries."""
    from v100_recover import owned_vm, ssh, V100_UUID
    directory, cfg = _candidate(directory)
    if not owned_vm():
        raise ValueError("The owned V100 VM must already be online")
    # Values travel as JSON literals over the fixed stdin transport, never shell text.
    source = r'''
import hashlib,json,os,pathlib,stat,subprocess
request=json.loads(REQUEST)
root=pathlib.Path(request["cuda12"])
if root.resolve(strict=True)!=root or not root.is_dir():
    raise RuntimeError("CUDA 12 directory changed")
files,links={},{}
for current,dirs,names in os.walk(root,followlinks=False):
    parent=pathlib.Path(current)
    for path in [parent,*(parent/name for name in dirs+names)]:
        info=path.lstat()
        rel=str(path.relative_to(root))
        if stat.S_ISLNK(info.st_mode):
            links[rel]=os.readlink(path)
            if path.name in dirs: dirs.remove(path.name)
        elif info.st_uid!=os.getuid() or info.st_mode&0o022:
            raise RuntimeError("Unprotected CUDA 12 entry")
        elif stat.S_ISREG(info.st_mode):
            with path.open("rb") as handle:
                files[rel]=hashlib.file_digest(handle,"sha256").hexdigest()
        elif not stat.S_ISDIR(info.st_mode):
            raise RuntimeError("Unsupported CUDA 12 entry")
driver=subprocess.run(["nvidia-smi","--id="+request["uuid"],"--query-gpu=driver_version","--format=csv,noheader"],
                      check=True,capture_output=True,text=True,timeout=3).stdout.strip()
print(json.dumps({"driver_version":driver,"cuda12_files_sha256":files,"cuda12_symlinks":links}))
'''
    request = json.dumps({"cuda12": cfg["cuda12"], "uuid": V100_UUID})
    observed = json.loads(ssh("python3 -", input=source.replace("REQUEST", repr(request)), timeout=45).stdout)
    wrapper = {"schema": "9to1.volta-forever-guest/v1", "source_commit": SOURCE_COMMIT,
               "release_sha256": RELEASE_SHA256, "payload_sha256": PAYLOAD_TREE,
               "root": cfg["vf_root"], "cuda12": cfg["cuda12"], **observed}
    guest_recipe(wrapper)
    atomic_json(directory / "guest-runtime.json", wrapper)
    recipe = {**_read(directory / "baseline-source.json"), "volta_forever": wrapper}
    atomic_json(directory / "vf-source.json", recipe)
    atomic_json(Path(cfg["state_dir"]) / "qualification-intent.json",
                {"schema": "9to1.volta-forever-candidate/v1", "state_dir": cfg["state_dir"],
                 "recipe_sha256": pool_fingerprint(recipe)})
    _event("dependencies-pinned", driver_version=observed["driver_version"],
           files=len(observed["cuda12_files_sha256"]), gpu_work_started=False)


def run_variant(directory, variant):
    # Always execute the frozen candidate copy, so guard helpers, ownership
    # checks, and the runtime worker agree on their reviewed source paths.
    directory, candidate = _candidate(directory)
    if SERVICE != directory / "service":
        raise ValueError("Run the frozen candidate service/pool_qualification.py")
    from engines import EngineManager, _command, _unit
    from pooled_engine import launch, guard_coverage, status_path
    from pooled_runtime import capture_guard, assert_devices_available
    manager = EngineManager(state_dir=candidate["state_dir"])
    recipe = _read(directory / ("vf-source.json" if variant == "vf" else "baseline-source.json"))
    # Both variants bind the same VF comparison identity, including dependencies.
    comparison = _read(directory / "vf-source.json")
    fingerprint = pool_fingerprint(comparison)
    actual_fingerprint = pool_fingerprint({**recipe, "volta_forever": comparison["volta_forever"]})
    if actual_fingerprint != fingerprint or variant == "baseline" and "volta_forever" in recipe:
        raise ValueError("The baseline and VF recipes differ beyond the frozen Volta Forever wrapper")
    atomic_json(manager.root / "inkling-pool-source.json", recipe)
    guard_config = directory / "thermal-config.json"
    guard_unit = candidate["guard_unit"]
    created_guard, guard_pin, released = False, None, False
    record = manager._record(INKLING_POOL)
    result = None
    try:
        for unit in candidate["retained_guard_units"]:
            if _unit(unit).get("ActiveState") != "active":
                raise RuntimeError("The existing independent guard must remain active: " + unit)
        if _unit(guard_unit).get("ActiveState") not in ("active", "activating"):
            _command(["systemd-run", "--user", "--collect", "--unit=" + guard_unit,
                      "-p", "Type=exec", "-p", "KillMode=control-group", "-p", "UMask=0077",
                      "-p", "WorkingDirectory=" + candidate["guard_runtime"],
                      "-p", "BindsTo=" + " ".join(candidate["retained_guard_units"]),
                      "-p", "After=" + " ".join(candidate["retained_guard_units"]),
                      "/usr/bin/python3", "-B", "-m", "serve.thermal_guard", "--config", str(guard_config)])
            created_guard = True
        deadline = time.monotonic() + 12
        while True:
            try:
                guard_pin = guard_coverage(guard_config, state_dir=manager.state_dir)
                break
            except (OSError, ValueError, RuntimeError):
                if time.monotonic() >= deadline:
                    raise
                time.sleep(0.2)
        _event("guard-ready", variant=variant, guard_unit=guard_unit)
        started = time.monotonic()
        with manager._change(physical=True):
            spec = manager._spec(INKLING_POOL)
            manager._admit_devices(spec)
            props = ["systemd-run", "--user", "--collect", "--unit=" + manager._name(INKLING_POOL),
                     "-p", "Type=exec", "-p", "KillMode=control-group", "-p", "Restart=no",
                     "-p", "TimeoutStopSec=30s"]
            launch(manager, spec, recipe["context"], recipe["threads"], "qualification", props,
                   _command, _unit, qualification=variant == "vf")
        deadline = time.monotonic() + 360
        while True:
            status = manager.status(INKLING_POOL)
            if status["state"] == "loaded":
                break
            if status["state"] not in ("loading",) or time.monotonic() >= deadline:
                raise RuntimeError("Candidate pool did not reach verified dual-GPU readiness: " + str(status.get("state")))
            time.sleep(0.5)
        _event("dual-gpu-ready", variant=variant, load_seconds=time.monotonic() - started)
        owned = _read(record)
        payload = {"model": INKLING_POOL, "messages": [{"role": "user", "content": candidate["prompt"]}],
                   "temperature": 0, "seed": candidate["seed"], "max_tokens": candidate["max_tokens"],
                   "stream": False, "cache_prompt": False,
                   "chat_template_kwargs": {"enable_thinking": False}}
        req = urllib.request.Request("http://127.0.0.1:" + str(owned["port"]) + "/v1/chat/completions",
                                     data=json.dumps(payload).encode(),
                                     headers={"Authorization": "Bearer " + owned["key"], "Content-Type": "application/json"})
        requested = time.monotonic()
        with urllib.request.urlopen(req, timeout=180) as response:
            answer = json.loads(response.read(1_048_576))
        choice = answer["choices"][0]
        message = choice["message"]
        output = {key: message.get(key) for key in ("content", "reasoning_content", "tool_calls")}
        if (choice.get("finish_reason") != "stop" or not isinstance(output["content"], str)
                or output["content"].strip() != candidate["expected_final"]):
            atomic_json(directory / (variant + "-incomplete-answer.json"), answer)
            raise RuntimeError("The comparison requires a completed final READY answer, not a truncated reasoning prefix")
        tokens = answer.get("usage", {}).get("completion_tokens")
        if type(tokens) is not int or not 1 <= tokens <= candidate["max_tokens"] or not any(output.values()):
            raise RuntimeError("The candidate did not return a bounded nonempty completion")
        snapshot = _read(status_path(record))
        dual = snapshot.get("launch_id") == owned["launch_id"] and snapshot.get("dual_allocations_observed") is True
        if not dual:
            raise RuntimeError("The completion lacks attributable dual-GPU execution")
        result = {"schema": SCHEMA, "variant": variant, "recipe_sha256": fingerprint,
                  "executed_recipe_sha256": actual_fingerprint, "finish_reason": choice["finish_reason"],
                  "prompt_sha256": hashlib.sha256(candidate["prompt"].encode()).hexdigest(),
                  "seed": candidate["seed"], "max_tokens": candidate["max_tokens"],
                  "completion_tokens": tokens, "output": output,
                  "output_sha256": hashlib.sha256(json.dumps(output, sort_keys=True, separators=(",", ":")).encode()).hexdigest(),
                  "dual_allocations_observed": True, "stop_verified": False,
                  "request_seconds": time.monotonic() - requested, "completed_at": time.time()}
    finally:
        try:
            manager.unload(INKLING_POOL)
            assert_devices_available(["rtx5080", "v100"])
            released = True
        finally:
            if result is not None:
                result["stop_verified"] = released
                atomic_json(directory / (variant + "-result.json"), result)
            if created_guard and released and guard_pin is not None:
                if capture_guard(guard_config) != guard_pin:
                    raise RuntimeError("Candidate guard identity changed; refusing to stop a replacement")
                _command(["systemctl", "--user", "stop", guard_unit])
    _event("variant-complete", variant=variant, stop_verified=released,
           output_sha256=result["output_sha256"])
    return result


def finalize(directory):
    directory, cfg = _candidate(directory)
    recipe = _read(directory / "vf-source.json")
    fingerprint = pool_fingerprint(recipe)
    baseline, candidate = [_read(directory / (name + "-result.json")) for name in ("baseline", "vf")]
    for variant, result in (("baseline", baseline), ("vf", candidate)):
        actual_output = hashlib.sha256(json.dumps(result.get("output"), sort_keys=True, separators=(",", ":")).encode()).hexdigest()
        if (result.get("schema") != SCHEMA or result.get("variant") != variant
                or result.get("output_sha256") != actual_output
                or type(result.get("completion_tokens")) is not int
                or not 1 <= result["completion_tokens"] <= cfg["max_tokens"]
                or result.get("recipe_sha256") != fingerprint
                or result.get("executed_recipe_sha256") != fingerprint
                or result.get("finish_reason") != "stop"
                or not isinstance((result.get("output") or {}).get("content"), str)
                or result["output"]["content"].strip() != cfg.get("expected_final")
                or result.get("dual_allocations_observed") is not True or result.get("stop_verified") is not True
                or result.get("seed") != cfg["seed"] or result.get("max_tokens") != cfg["max_tokens"]
                or result.get("prompt_sha256") != hashlib.sha256(cfg["prompt"].encode()).hexdigest()):
            raise ValueError("Both exact, successfully released comparison runs are required")
    if (baseline["output_sha256"] != candidate["output_sha256"]
            or baseline["completion_tokens"] != candidate["completion_tokens"]):
        raise ValueError("Volta Forever changed the greedy completion; this candidate is not qualified")
    evidence = {"schema": SCHEMA, "recipe_sha256": fingerprint,
                "qualification_scope": "fixed-inkling-completed-greedy-fixture",
                "finish_reason": "stop", "final_content": candidate["output"]["content"],
                "expected_final": cfg["expected_final"], "max_tokens": cfg["max_tokens"],
                "completion_tokens": candidate["completion_tokens"],
                "pending_qualification": ["representative-context", "batching", "cancellation", "worker-loss-reconnect", "native-thunder-bridge"],
                "greedy_match": True, "dual_allocations_observed": True, "stop_verified": True,
                "baseline_output_sha256": baseline["output_sha256"], "candidate_output_sha256": candidate["output_sha256"],
                "prompt_sha256": baseline["prompt_sha256"],
                "baseline_result_sha256": _sha(directory / "baseline-result.json"),
                "candidate_result_sha256": _sha(directory / "vf-result.json"),
                "scope": "One frozen model/build/placement and greedy fixture; no native Thunder cross-VM claim."}
    path = directory / "qualification-evidence.json"
    atomic_json(path, evidence)
    recipe["volta_forever_qualification"] = {
        "schema": SCHEMA, "recipe_sha256": fingerprint,
        "evidence_path": str(path), "evidence_sha256": _sha(path)}
    from volta_forever import require_pool
    require_pool(recipe)
    atomic_json(directory / "qualified-source.json", recipe)
    _event("experimental-fixture-passed", source=str(directory / "qualified-source.json"),
           broad_qualification_ready=False,
           production_config_changed=False, recipe_sha256=fingerprint)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="action", required=True)
    p = sub.add_parser("prepare")
    p.add_argument("directory", type=Path)
    p.add_argument("--source", type=Path, required=True)
    p.add_argument("--guard-runtime", type=Path, required=True)
    p.add_argument("--rtx-config", type=Path, required=True)
    p.add_argument("--v100-config", type=Path, required=True)
    p.add_argument("--vf-root", required=True)
    p.add_argument("--cuda12", required=True)
    p.add_argument("--retained-guard", action="append", required=True,
                   help="Existing independent guard unit to retain; specify exactly twice")
    for action in ("capture-guest", "run", "finalize"):
        p = sub.add_parser(action)
        p.add_argument("directory", type=Path)
        if action == "run":
            p.add_argument("variant", choices=("baseline", "vf"))
    args = parser.parse_args()
    if args.action == "prepare":
        prepare(args.directory, args.source, args.guard_runtime, args.rtx_config,
                args.v100_config, args.vf_root, args.cuda12, args.retained_guard)
    elif args.action == "capture-guest":
        capture_dependencies(args.directory)
    elif args.action == "run":
        run_variant(args.directory, args.variant)
    else:
        finalize(args.directory)


if __name__ == "__main__":
    main()
