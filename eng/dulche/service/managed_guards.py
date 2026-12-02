"""Explicit admission for already installed, independently supervised thermal guards.

This module never installs units, changes thermal limits or grants VFIO authority.
EngineManager calls prepare while retaining its lifecycle and physical admission
locks. Unannotated managed profiles keep their previous fail-closed behaviour.
"""
from __future__ import annotations

import configparser
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import subprocess
import time

from engine_profiles import EngineBusy, EngineError
from engine_readiness import private_bytes
from thermal_policy import active_cooling_rule

SCHEMA = "9to1.guard-admission/v1"
PROC_ROOT = Path("/proc")


def _need(value, message):
    if not value:
        raise EngineError(message)


def _json(path):
    try:
        value = json.loads(private_bytes(path, 1024 * 1024))
    except (OSError, ValueError, UnicodeError, RecursionError) as exc:
        raise EngineError("Guard configuration is unavailable or not private bounded JSON") from exc
    _need(isinstance(value, dict), "Guard configuration must be an object")
    return value


def _pin(path, expected):
    _need(isinstance(expected, str) and re.fullmatch(r"[0-9a-f]{64}", expected),
          "Guard evidence needs an exact SHA256 pin")
    try:
        data = private_bytes(path, 1024 * 1024)
    except (OSError, ValueError) as exc:
        raise EngineError("Pinned guard source is unavailable or changed ownership") from exc
    _need(hashlib.sha256(data).hexdigest() == expected, "Pinned guard source changed; review its registration")
    return data


def _unit(name):
    args = ["systemctl", "--user", "show", name]
    for prop in ("LoadState", "ActiveState", "MainPID", "InvocationID", "ControlGroup",
                 "FragmentPath", "DropInPaths", "BindsTo", "After"):
        args += ["-p", prop]
    try:
        result = subprocess.run(args, capture_output=True, text=True, timeout=5)
    except (OSError, subprocess.SubprocessError) as exc:
        raise EngineError("Cannot inspect the registered guard dependency") from exc
    _need(result.returncode == 0, "Cannot inspect the registered guard dependency")
    return dict(line.split("=", 1) for line in result.stdout.splitlines() if "=" in line)


def policy_digest(config):
    """Pin every policy field while allowing relocation of identical maintained helpers."""
    try:
        value = json.loads(json.dumps(config, allow_nan=False))
    except (ValueError, TypeError, RecursionError) as exc:
        raise EngineError("Thermal policy must contain finite JSON configuration") from exc
    _need(isinstance(value, dict), "Maintained thermal policy must be an object")
    rules = value.get("devices")
    _need(isinstance(rules, list) and len(rules) == 2 and all(isinstance(row, dict) for row in rules),
          "Maintained policy must contain both device rules")
    for row in rules:
        role = row.get("id")
        _need(role in ("rtx5080", "v100"), "Unknown device in the maintained thermal policy")
        filename = "native_guard.py" if role == "rtx5080" else "pooled_guard.py"
        maintained = Path(__file__).with_name(filename).resolve()
        digest = hashlib.sha256(private_bytes(maintained, 1024 * 1024)).hexdigest()
        for field, action in (("stop_cmd", "stop"), ("verify_cmd", "verify"), ("kill_cmd", "kill")):
            argv = row.get(field)
            _need(isinstance(argv, list) and len(argv) == 3
                  and argv[0] == "/usr/bin/python3" and argv[2] == action
                  and isinstance(argv[1], str) and Path(argv[1]).is_absolute()
                  and Path(argv[1]).name == filename,
                  "Guard policy does not use the maintained per-device stop helper")
            _pin(Path(argv[1]), digest)
            row[field] = [argv[0], {"helper": filename, "sha256": digest}, action]
    return hashlib.sha256(json.dumps(value, sort_keys=True, separators=(",", ":"),
                                     allow_nan=False).encode()).hexdigest()


def _rtx_policy(rule):
    return (rule.get("id") == "rtx5080" and rule.get("kind") == "nvml"
            and type(rule.get("index")) is int and rule["index"] == 0
            and active_cooling_rule(rule, "rtx5080")
            and not rule.get("standby_file") and rule.get("stop_url") is None
            and type(rule.get("min_host_available_mib")) is int
            and 8192 <= rule["min_host_available_mib"] <= 1048576
            and type(rule.get("unreadable_timeout_s")) in (int, float)
            and 0 < rule["unreadable_timeout_s"] <= 5
            and type(rule.get("startup_timeout_s")) in (int, float)
            and 0 < rule["startup_timeout_s"] <= 10)


def _rtx_unit(name, row):
    expected = Path.home() / ".config/systemd/user" / name
    _need(row.get("LoadState") == "loaded" and row.get("FragmentPath") == str(expected)
          and not row.get("DropInPaths"), "Guard must use its exact installed unit without unreviewed drop-ins")
    return expected


def _parse_rtx_unit(data, runtime, config_path):
    parser = configparser.RawConfigParser(strict=True)
    parser.optionxform = str
    try:
        parser.read_string(data.decode())
    except (ValueError, UnicodeError, configparser.Error) as exc:
        raise EngineError("Guard unit is not the reviewed simple service form") from exc
    _need(not parser.defaults() and set(parser.sections()) == {"Unit", "Service"}
          and set(parser["Unit"]) <= {"Description"}
          and set(parser["Service"]) <= {"Type", "WorkingDirectory", "ExecStart", "StandardOutput",
              "StandardError", "TimeoutStopSec", "KillMode", "Restart", "UMask", "WatchdogSec", "NotifyAccess"},
          "Guard unit contains unsupported actions or dependencies")
    service = parser["Service"]
    expand = lambda text: text.replace("%h", str(Path.home()))
    try:
        argv = shlex.split(expand(service["ExecStart"]))
    except (ValueError, KeyError) as exc:
        raise EngineError("Guard unit has no exact module command") from exc
    _need(argv == ["/usr/bin/python3", "-B", "-m", "serve.thermal_guard", "--config", str(config_path)]
          and expand(service.get("WorkingDirectory", "")) == str(runtime)
          and service.get("Type") in ("simple", "exec")
          and service.get("Restart") == "no" and service.get("KillMode") == "control-group",
          "Guard unit differs from the verified standalone thermal owner")


def _live_identity(name, state, runtime, config_path):
    try:
        pid = int(state.get("MainPID", 0))
        invocation, group = state.get("InvocationID", ""), state.get("ControlGroup", "")
        _need(state.get("ActiveState") == "active" and pid > 1
              and re.fullmatch(r"[0-9a-f]{32}", invocation)
              and group.startswith("/user.slice/") and group.endswith("/" + name),
              "Registered guard has no active process invocation")
        proc = PROC_ROOT / str(pid)
        from v100_recover import guard_command_matches
        _need(proc.stat().st_uid == os.getuid()
              and (proc / "exe").resolve() == Path("/usr/bin/python3").resolve()
              and (proc / "cwd").resolve() == runtime
              and guard_command_matches((proc / "cmdline").read_bytes().rstrip(b"\0").split(b"\0"), config_path)
              and any(line.split(":", 2)[-1] == group for line in (proc / "cgroup").read_text().splitlines()),
              "Registered guard process differs from its pinned runtime and configuration")
        return invocation, pid, group
    except (OSError, ValueError, TypeError) as exc:
        raise EngineError("Cannot prove the registered guard process identity") from exc


def _snapshot(config):
    state = _json(Path(config["status_file"]))
    now, stamp = time.time(), state.get("ts")
    if (type(stamp) not in (int, float) or not 0 < stamp <= now or now - stamp >= 5
            or state.get("halted") is not False):
        raise EngineBusy("Independent thermal telemetry is stale, halted or unavailable")
    devices = state.get("devices")
    if not isinstance(devices, dict):
        raise EngineBusy("Independent thermal telemetry has no device inventory")
    for rule in config["devices"]:
        row = devices.get(rule["id"])
        if not isinstance(row, dict) or not isinstance(row.get("reading_full"), dict):
            raise EngineBusy("Independent thermal telemetry has no real device reading")
        reading = row["reading_full"]
        temp, memory = reading.get("temp"), reading.get("temp_mem")
        if (row.get("telemetry_ok") is not True or row.get("stopped") is not False
                or reading.get("driver_ok") is not True or reading.get("simulated") is True
                or type(temp) not in (int, float) or not 0 <= temp < rule["stop_c"]
                or (memory is not None and
                    (type(memory) not in (int, float) or not 0 <= memory < rule.get("memory_stop_c", rule["stop_c"])))):
            raise EngineBusy("Independent thermal telemetry does not confirm safe real device readings")
    return state


def _rtx_identity(snapshot, expected_uuid):
    reading = snapshot["devices"]["rtx5080"]["reading_full"]
    pci = reading.get("pci")
    _need(isinstance(pci, str) and re.fullmatch(r"[0-9a-fA-F]{4,8}:[0-9a-fA-F]{2}:[0-9a-fA-F]{2}\.[0-7]", pci),
          "RTX watchdog does not identify its physical PCI device")
    def normalized(value):
        domain, bus, device = value.lower().split(":")
        return (int(domain, 16), bus, device)
    result = subprocess.run(["nvidia-smi", "--query-gpu=uuid,pci.bus_id", "--format=csv,noheader,nounits"],
                            capture_output=True, text=True, timeout=5)
    matches = []
    for line in result.stdout.splitlines():
        parts = [part.strip() for part in line.split(",")]
        if len(parts) == 2 and parts[0] == expected_uuid:
            matches.append(parts[1])
    _need(result.returncode == 0 and len(matches) == 1 and normalized(matches[0]) == normalized(pci),
          "RTX thermal sample does not match the registered physical GPU")


class ManagedGuardAdmission:
    def __init__(self, directory):
        self.directory = Path(directory)

    def validate(self, profile):
        contract = profile.get("guard_admission")
        if contract is None:
            return []
        _need(isinstance(contract, dict) and set(contract) == {"schema", "runtime_manifest_sha256", "guards"}
              and contract.get("schema") == SCHEMA, "Unknown managed guard-admission contract")
        guards = profile["guard_units"]
        entries = contract["guards"]
        _need(isinstance(entries, dict) and len(set(guards)) == len(guards)
              and set(entries) == set(guards), "Guard admission must preserve every registered dependency")
        _pin(self.directory / "thermal-guard-source.json", contract["runtime_manifest_sha256"])
        from v100_recover import guard_runtime, GUARD, GUARD_UNIT, STANDBY
        runtime = guard_runtime(self.directory)
        service = _unit(profile["unit"])
        _need(service.get("LoadState") == "loaded"
              and set(guards) <= set(service.get("BindsTo", "").split())
              and set(guards) <= set(service.get("After", "").split()),
              "Automatic cold start requires the inference unit to bind its lifetime to every guard")
        plans = []
        for name in guards:
            entry = entries[name]
            _need(isinstance(entry, dict), "Invalid registered guard-admission evidence")
            if entry.get("kind") == "dulche-v100-thermal":
                _need(name == GUARD_UNIT and set(entry) == {"kind", "policy_sha256"},
                      "V100 bootstrap is restricted to the maintained thermal owner")
                config_path = self.directory / "v100-guard.json"
                config = _json(config_path)
                _need(policy_digest(config) == entry["policy_sha256"],
                      "V100 guard policy changed; review its registration")
                _need(config.get("status_file") == str(GUARD)
                      and config.get("log") == str(GUARD.parent / "thermal_events.jsonl")
                      and {row.get("id") for row in config["devices"]} == {"rtx5080", "v100"}
                      and len(config["devices"]) == 2, "V100 guard does not cover the exact maintained devices")
                rules = {row["id"]: row for row in config["devices"]}
                v100 = rules["v100"]
                _need(_rtx_policy(rules["rtx5080"])
                      and v100.get("kind") == "remote" and v100.get("host") == "127.0.0.1"
                      and type(v100.get("port")) is int and v100["port"] == 19109
                      and v100.get("standby_file") == str(STANDBY) and v100.get("stop_url") is None
                      and type(v100.get("startup_timeout_s")) in (int, float)
                      and 0 < v100["startup_timeout_s"] <= 20,
                      "Maintained guard telemetry, standby or memory policy changed")
            elif entry.get("kind") == "strata-rtx-thermal":
                _need(set(entry) == {"kind", "unit_sha256", "config", "config_sha256",
                                     "stop_helper_sha256", "device_uuid"}
                      and isinstance(entry["config"], str) and Path(entry["config"]).is_absolute()
                      and isinstance(entry["device_uuid"], str)
                      and re.fullmatch(r"GPU-[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}", entry["device_uuid"]),
                      "RTX bootstrap requires exact unit, configuration, helper and GPU evidence")
                config_path = Path(entry["config"])
                _pin(config_path, entry["config_sha256"])
                config = _json(config_path)
                rules = config.get("devices")
                _need(isinstance(rules, list) and len(rules) == 1 and isinstance(rules[0], dict),
                      "Standalone RTX guard must supervise exactly its registered device")
                rule = rules[0]
                _need(_rtx_policy(rule),
                      "Standalone RTX thermal or memory protection differs from its verified policy")
                helper = Path(profile["launcher"]).with_name("runtime_guard.py")
                _pin(helper, entry["stop_helper_sha256"])
                for field, action in (("stop_cmd", "stop"), ("verify_cmd", "verify"), ("kill_cmd", "kill")):
                    _need(rule.get(field) == ["/usr/bin/python3", str(helper), action],
                          "Standalone thermal actions do not belong to the registered runtime")
                _need(isinstance(config.get("status_file"), str) and Path(config["status_file"]).is_absolute(),
                      "Thermal guard must publish to its registered absolute status file")
                row = _unit(name)
                unit_path = _rtx_unit(name, row)
                _parse_rtx_unit(_pin(unit_path, entry["unit_sha256"]), runtime, config_path)
            else:
                raise EngineError("No qualified bootstrap exists for this registered guard")
            interval = config.get("interval_s")
            _need(type(interval) in (int, float) and 0 < interval <= 1,
                  "Automatic guard admission requires the verified one-second sampling bound")
            for rule in config["devices"]:
                _need(active_cooling_rule(rule, rule["id"]),
                      "Registered thermal policy is not the qualified active-cooling configuration")
            plans.append({"name": name, "kind": entry["kind"], "entry": entry,
                          "config_path": config_path, "config": config, "runtime": runtime})
        return plans

    def prepare(self, profile):
        plans = self.validate(profile)  # Validate all pins before starting any owner.
        plans.sort(key=lambda plan: plan["kind"] != "dulche-v100-thermal")
        for plan in plans:
            name, config_path, runtime = plan["name"], plan["config_path"], plan["runtime"]
            admission_started = time.time()
            before = _unit(name)
            status_path = Path(plan["config"]["status_file"])
            prior_status = status_path.lstat() if status_path.exists() else None
            prior_identity = ((prior_status.st_dev, prior_status.st_ino, prior_status.st_mtime_ns)
                              if prior_status is not None else None)
            if before.get("ActiveState") not in ("active", "activating"):
                _need(int(before.get("MainPID") or 0) <= 1,
                      "An unsettled guard process prevents automatic bootstrap")
                if plan["kind"] == "dulche-v100-thermal":
                    from v100_authority import SOCKET
                    _need(SOCKET.is_socket(),
                          "V100 thermal bootstrap requires the reviewed per-boot operating-system authority")
                    from pooled_runtime import assert_devices_available
                    try:
                        assert_devices_available(("v100",))
                    except RuntimeError as exc:
                        raise EngineBusy("V100 dependency is reserved or its physical admission is unavailable") from exc
                    from v100_recover import up
                    up(self.directory, start_worker=False)
                    _need(policy_digest(_json(config_path)) == plan["entry"]["policy_sha256"],
                          "Recovered guard policy differs from its admitted configuration")
                else:
                    try:
                        subprocess.run(["systemctl", "--user", "start", name], check=True,
                                       capture_output=True, timeout=10)
                    except (OSError, subprocess.SubprocessError) as exc:
                        raise EngineError("The registered thermal owner did not start") from exc
            deadline = time.monotonic() + 20
            admitted_identity = None
            while True:
                try:
                    live_identity = _live_identity(name, _unit(name), runtime, config_path)
                    if admitted_identity is None:
                        admitted_identity = live_identity
                    _need(live_identity == admitted_identity,
                          "Guard invocation changed during admission; retry against the settled owner")
                    snapshot = _snapshot(plan["config"])
                    # Require a publication made during this admission even for an
                    # already active unit: its snapshot may belong to a just-replaced
                    # process. Keep the same invocation before and after every proof.
                    published = status_path.lstat()
                    if (snapshot["ts"] < admission_started
                            or (published.st_dev, published.st_ino, published.st_mtime_ns) == prior_identity):
                        raise EngineBusy("Guard invocation has not published its own fresh telemetry during admission")
                    if plan["kind"] == "dulche-v100-thermal":
                        from v100_recover import guarded, safe_sensor, owned_vm
                        _need(owned_vm(), "V100 guard is not attached to the owned guest")
                        guarded()
                        safe_sensor()
                    else:
                        _rtx_identity(snapshot, plan["entry"]["device_uuid"])
                        available = next((int(line.split()[1]) // 1024 for line in
                            (PROC_ROOT / "meminfo").read_text().splitlines() if line.startswith("MemAvailable:")), 0)
                        if available < plan["config"]["devices"][0]["min_host_available_mib"]:
                            raise EngineBusy("The registered RTX guard's host-memory reserve is unavailable")
                    final_snapshot = _snapshot(plan["config"])
                    if final_snapshot["ts"] < snapshot["ts"]:
                        raise EngineBusy("Guard telemetry regressed during admission")
                    _need(_live_identity(name, _unit(name), runtime, config_path) == admitted_identity,
                          "Guard invocation changed during admission; retry against the settled owner")
                    break
                except (EngineError, OSError, ValueError, RuntimeError, subprocess.SubprocessError) as exc:
                    if time.monotonic() >= deadline:
                        if isinstance(exc, EngineError):
                            raise
                        raise EngineError("The registered guard did not prove healthy live telemetry") from exc
                    time.sleep(0.25)
