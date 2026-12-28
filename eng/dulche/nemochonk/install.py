"""Register an already installed IQ3_S pack with the Linux Thunder owner.

Installation never loads a model, changes the default or restarts the backend.
"""
from __future__ import annotations

import argparse
import os
from pathlib import Path
import re
import secrets
import socket
import subprocess
import sys

from launch import (CONTROL, ENGINE, HOME, MODEL, PACK, PYTHON, ROOT, SERVICE,
                    check, sha, verify_assets)

SOURCE = Path(__file__).resolve().parent
UNITS = HOME / ".config/systemd/user"
sys.path.insert(0, str(SERVICE.resolve(strict=True)))
from engine_profiles import GPU_RTX, atomic_json
from managed_guards import ManagedGuardAdmission, SCHEMA
from managed_serving import ManagedServing, private_json, unit_state
from physical_admission import resource_lock
from pooled_runtime import RTX_UUID
from v100_recover import guard_runtime


def create(path, content):
    with path.open("xb") as out:
        out.write(content)
        out.flush()
        os.fsync(out.fileno())


def setup_guard(folder, unit):
    config = folder / "thermal.json"
    helper = folder / "runtime_guard.py"
    runtime = guard_runtime(ROOT)
    rule = {"id": "rtx5080", "kind": "nvml", "index": 0, "thermal_policy_version": "active-cooling-v1",
            "warn_c": 75, "stop_c": 80, "core_grace_s": 10, "core_emergency_c": 85,
            "memory_stop_c": 80, "clear_c": 6, "allow_simulated": False, "jump_min_c": 75,
            "rise_min_c": 60, "rise_window_s": 30, "startup_timeout_s": 10, "unreadable_timeout_s": 5,
            "min_host_available_mib": 12288}
    for action in ("stop", "kill", "verify"):
        rule[action + "_cmd"] = ["/usr/bin/python3", str(helper), action]
    atomic_json(config, {"interval_s": 1, "devices": [rule], "status_file": str(folder / "thermal-status.json"),
                         "log": str(folder / "thermal-events.jsonl")})
    create(UNITS / unit, f"""[Unit]
Description=Dulche Mistral 5 Nano RTX thermal guard

[Service]
Type=simple
WorkingDirectory={runtime}
ExecStart=/usr/bin/python3 -B -m serve.thermal_guard --config {config}
UMask=0077
KillMode=control-group
NotifyAccess=main
WatchdogSec=10
Restart=no
""".encode())
    entry = {"kind": "strata-rtx-thermal", "device_uuid": RTX_UUID,
             "unit_sha256": sha(UNITS / unit), "config": str(config), "config_sha256": sha(config),
             "stop_helper_sha256": sha(helper)}
    return {"schema": SCHEMA, "runtime_manifest_sha256": sha(ROOT / "thermal-guard-source.json"),
            "guards": {unit: entry}}


def stage(pack, receipt, workers, port):
    folder = ROOT / ("dulche-" + MODEL + "-" + secrets.token_hex(6))
    folder.mkdir(mode=0o700)
    guard = folder.name + "-guard.service"
    unit = folder.name + ".service"
    for name in ("launch.py", "runtime_guard.py"):
        create(folder / name, (SOURCE / name).read_bytes())
    launcher = folder / "launch.py"
    source = folder / "profile.json"
    atomic_json(source, {"model_name": MODEL, "host": "127.0.0.1", "port": port,
                         "api_key": secrets.token_hex(32), "exe": str(ENGINE / "strata-nemochonk"),
                         "args": ["--native", str(pack), "--max-context", "32768"],
                         "env": {"CUDA_VISIBLE_DEVICES": RTX_UUID}, "cpu_experts": workers,
                         "pack_identity": receipt})
    admission = setup_guard(folder, guard)
    service = f"""[Unit]
Description=Dulche Thunder Mistral 5 Nano IQ3_S
BindsTo={guard}
After={guard}

[Service]
Type=simple
Slice=app.slice
WorkingDirectory={folder}
ExecStart={PYTHON} -I -B {launcher}
UMask=0077
KillMode=control-group
Restart=no
TimeoutStopSec=15
LimitCORE=0
MemoryMax=50G
MemorySwapMax=0
NoNewPrivileges=yes
RestrictAddressFamilies=AF_INET AF_UNIX AF_NETLINK
StandardOutput=null
StandardError=null
""".encode()
    create(folder / "service.unit", service)
    create(UNITS / unit, service)
    subprocess.run(["systemctl", "--user", "daemon-reload"], check=True, timeout=20)
    return {"kind": "strata-native-service", "unit": unit, "guard_units": [guard],
            "name": "Mistral 5 Nano · IQ3_S", "gpu": GPU_RTX, "quantization": "GSQ-RCO-IQ3_S",
            "capabilities": ["text", "streaming", "usage", "tools"], "guard_admission": admission,
            "ready_file": str(folder / "ready.json"), "source": str(source), "source_sha256": sha(source),
            "launcher": str(launcher), "launcher_sha256": sha(launcher)}


def settled(owner, previous):
    if previous is None:
        return
    check(re.fullmatch(r"dulche-mistral-5-nano-gsq-iq3-s-[0-9a-f]{12}\.service", previous["unit"])
          and previous["guard_units"] == [previous["unit"][:-8] + "-guard.service"]
          and Path(previous["launcher"]) == ROOT / previous["unit"][:-8] / "launch.py",
          "An unrelated profile already uses this ID")
    for name in [previous["unit"], *previous["guard_units"]]:
        state = unit_state(name)
        check(state["ActiveState"] in ("inactive", "failed") and not state.get("ControlGroup")
              and int(state["MainPID"]) == 0, "Unload IQ3_S and settle its guard first")
    owner._profile(MODEL)


def main():
    os.umask(0o077)
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pack", type=Path, default=HOME / "Documents/Strata/Models/nemochonk" / PACK)
    parser.add_argument("--cpu-experts", type=int, choices=[0, 4, 8, 12, 16, 20], default=16,
                        help="NCX CPU expert threads (0 uses automatic placement)")
    parser.add_argument("--check", action="store_true", help="verify files without registering")
    parser.add_argument("--replace", action="store_true", help="replace only a settled prior IQ3_S profile")
    options = parser.parse_args()
    check(re.fullmatch(r"/[a-zA-Z0-9/_.-]+", str(HOME)) and UNITS.is_dir() and ROOT.is_dir()
          and (CONTROL / "serve/server.py").is_file() and os.access(PYTHON, os.X_OK),
          "Use the installed Linux Dulche and Strata 0.1.96 components")
    owner = ManagedServing(ROOT)
    pack = options.pack.resolve(strict=True)
    previous = owner._registration(MODEL) if owner.handles(MODEL) else None
    cached = None
    if previous and not options.check:
        check(options.replace, "IQ3_S is already installed")
        settled(owner, previous)
        _, old = owner._profile(MODEL)
        if owner._arg(old, "--native") == str(pack):
            cached = old.get("pack_identity")
    receipt = verify_assets(pack, cached)
    guard_runtime(ROOT)
    if options.check:
        print("Verified IQ3_S pack, tokenizer, Strata engine, control and thermal runtime")
        return
    with resource_lock(), socket.socket() as port:
        # Exclude an active listener but tolerate prior loopback TIME_WAIT.
        port.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        port.bind(("127.0.0.1", 19063))
        port.listen(1)
        entries = owner._entries()
        backup = private_json(owner.registry) if owner.registry.exists() else {
            "schema": "9to1.managed-serving/v1", "models": {}
        }
        check(backup["models"] == entries, "Registration changed during verification")
        check(entries.get(MODEL) == previous, "Registration changed during verification")
        settled(owner, previous)
        profile = stage(pack, receipt, options.cpu_experts, port.getsockname()[1])
        ManagedGuardAdmission(ROOT).validate(profile)
        folder = Path(profile["launcher"]).parent
        atomic_json(folder / "registry-before.json", backup)
        check((private_json(owner.registry) == backup if owner.registry.exists() else not entries),
              "Another registration changed during installation")
        candidate = {**backup, "models": {**entries, MODEL: profile}}
        atomic_json(owner.registry, candidate)
        try:
            owner.spec(MODEL)
        except Exception:
            if private_json(owner.registry) == candidate:
                atomic_json(owner.registry, backup)
            raise
        print("Registered", MODEL, "as", profile["unit"], "without loading it")


if __name__ == "__main__":
    main()
