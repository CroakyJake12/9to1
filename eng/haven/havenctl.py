#!/usr/bin/env python3
"""Inspect and manage reviewed local 9to1 services without ChatGPT or a desktop.

Configuration, activation and stopping are separate operations. This tool never
changes model policy, clears Stop, imports installed service code, starts a
benchmark, changes a GPU service, or replaces an installed release.
"""

from __future__ import annotations

import argparse
import configparser
from contextlib import contextmanager
from dataclasses import dataclass
import fcntl
import hashlib
import http.client
import json
import os
from pathlib import Path, PurePosixPath
import re
import socket
import stat
import struct
import subprocess
import sys
import tempfile
import time

from resource_snapshot import project_status


BACKEND = ("dulche-backend.socket", "dulche-backend.service")
GATEWAY = ("dulche-openai.socket", "dulche-openai.service")
UNITS = BACKEND + GATEWAY
TARGET = "9to1-haven.target"
PROPERTIES = ("Id", "LoadState", "ActiveState", "SubState", "UnitFileState",
              "FragmentPath", "DropInPaths", "NeedDaemonReload", "MainPID",
              "NRestarts", "Result")
MAX_MANIFEST = 512 * 1024
MAX_SOURCE_FILE = 16 * 1024 * 1024
MAX_RELEASE = 128 * 1024 * 1024
MAX_API = 2 * 1024 * 1024
HEX = re.compile(r"[0-9a-f]{64}\Z")


class HavenError(Exception):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code


@dataclass(frozen=True)
class Paths:
    home: Path
    runtime: Path
    uid: int

    @classmethod
    def current(cls):
        return cls(Path.home(), Path(os.environ.get("XDG_RUNTIME_DIR", f"/run/user/{os.getuid()}")), os.getuid())

    @property
    def base(self):
        return self.home / ".local/share/9to1/dulche-service"

    @property
    def units(self):
        return self.home / ".config/systemd/user"

    @property
    def api(self):
        return self.runtime / "9to1-dulche/api.sock"


@dataclass(frozen=True)
class Release:
    path: Path
    revision: str
    files: int


def run_command(argv, timeout=5):
    """Only bounded fixed systemd commands; do not return their raw diagnostics."""
    env = {**os.environ, "LC_ALL": "C", "SYSTEMD_COLORS": "0", "SYSTEMD_PAGER": "cat"}
    try:
        result = subprocess.run(argv, capture_output=True, text=True, timeout=timeout,
                                check=False, env=env)
    except (OSError, subprocess.TimeoutExpired) as exc:
        raise HavenError("manager_unavailable", "The local service manager did not respond in time.") from exc
    if len(result.stdout) > 65536:
        raise HavenError("manager_response_large", "The local service manager returned an oversized response.")
    return result


def manager(runner, *args, check=True):
    result = runner(["/usr/bin/systemctl", "--user", "--no-pager", *args])
    if check and result.returncode:
        raise HavenError("manager_action_failed", "The requested service-manager operation did not complete; inspect current status before retrying.")
    return result


def _directory(path, uid, *, private=False, frozen=False):
    info = path.lstat()
    mask = 0o077 if private else 0o022
    if (not stat.S_ISDIR(info.st_mode) or info.st_uid != uid
            or info.st_mode & mask or (frozen and info.st_mode & 0o222)):
        raise HavenError("unsafe_directory", "A required owner directory has unexpected identity or permissions.")


def _read(path, uid, limit, *, frozen=False):
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, "rb") as stream:
        info = os.fstat(stream.fileno())
        if (not stat.S_ISREG(info.st_mode) or info.st_uid != uid
                or info.st_mode & 0o022 or (frozen and info.st_mode & 0o222)
                or info.st_size > limit):
            raise HavenError("unsafe_file", "A required owner file has unexpected type, permissions or size.")
        raw = stream.read(limit + 1)
        if len(raw) > limit:
            raise HavenError("unsafe_file", "A required owner file exceeds its size limit.")
        return raw


def _unit_contract(name, raw):
    parser = configparser.ConfigParser(interpolation=None, strict=True)
    parser.optionxform = str
    try:
        parser.read_string(raw.decode("utf-8"))
        if parser.defaults():
            raise ValueError("default directives")
        if name.endswith(".service"):
            values = dict(parser["Service"])
            unit = dict(parser["Unit"])
            module = "daemon.py" if name in BACKEND else "openai_gateway.py"
            expected = f'/usr/bin/python3 -B "%h/.local/share/9to1/dulche-service/current/{module}"'
            allowed = {"Type", "ExecStart", "Restart", "RestartSec", "TimeoutStopSec", "UMask",
                       "NoNewPrivileges", "KillMode", "MemoryMax", "MemorySwapMax", "TasksMax"}
            valid = (set(values) <= allowed and values.get("Type") == "simple"
                     and values.get("ExecStart") == expected and values.get("Restart") == "on-failure"
                     and values.get("NoNewPrivileges") == "yes" and values.get("UMask") == "0077"
                     and values.get("RestartSec") == "3")
            if name in BACKEND:
                valid = valid and values.get("KillMode") == "control-group"
                valid = valid and parser["Unit"].get("StartLimitBurst") == "4"
                valid = valid and parser["Unit"].get("StartLimitIntervalSec") == "2min"
            dependencies = {BACKEND[0]} if name in BACKEND else {BACKEND[0], GATEWAY[0]}
            valid = (valid and set(unit) <= {"Description", "Requires", "After", "StartLimitBurst", "StartLimitIntervalSec"}
                     and set(unit.get("Requires", "").split()) == dependencies
                     and set(unit.get("After", "").split()) == dependencies)
        else:
            values = dict(parser["Socket"])
            if name in BACKEND:
                valid = (set(values) <= {"ListenStream", "SocketMode", "DirectoryMode", "RemoveOnStop"}
                         and values.get("ListenStream") == "%t/9to1-dulche/api.sock"
                         and values.get("SocketMode") == "0600" and values.get("DirectoryMode") == "0700")
            else:
                valid = (set(values) <= {"ListenStream", "Backlog", "NoDelay"}
                         and values.get("ListenStream") == "127.0.0.1:18740")
            valid = (valid and set(parser["Unit"]) <= {"Description"}
                     and dict(parser["Install"]) == {"WantedBy": "sockets.target"})
        allowed_sections = {"Unit", "Service"} if name.endswith(".service") else {"Unit", "Socket", "Install"}
        if not valid or set(parser.sections()) - allowed_sections:
            raise ValueError("unit contract")
    except (ValueError, KeyError, configparser.Error, UnicodeError) as exc:
        raise HavenError("unit_contract_changed", "Installed units differ from the supported private-socket/loopback service contract; review with the inference owner.") from exc


def verify_release(paths):
    """Verify frozen content as data. Never import/execute code from a release."""
    _directory(paths.base, paths.uid, private=True)
    _directory(paths.base / "releases", paths.uid, private=True)
    current = paths.base / "current"
    if not current.is_symlink():
        raise HavenError("release_missing", "No reviewed immutable Dulche release is installed.")
    destination = Path(os.readlink(current))
    if not destination.is_absolute():
        destination = current.parent / destination
    if destination.parent != paths.base / "releases" or not HEX.fullmatch(destination.name):
        raise HavenError("release_identity", "The current release does not reference an ordinary installed revision.")
    _directory(destination, paths.uid, private=True, frozen=True)
    try:
        manifest = json.loads(_read(destination / "manifest.json", paths.uid, MAX_MANIFEST, frozen=True))
    except (ValueError, UnicodeError) as exc:
        raise HavenError("manifest_invalid", "The installed release manifest is invalid.") from exc
    if (not isinstance(manifest, dict) or not 6 <= len(manifest) <= 512
            or not {*UNITS, "daemon.py", "openai_gateway.py"}.issubset(manifest)):
        raise HavenError("manifest_invalid", "The installed release manifest lacks required service files.")
    if hashlib.sha256(json.dumps(manifest, sort_keys=True).encode()).hexdigest() != destination.name:
        raise HavenError("manifest_digest", "The installed release manifest differs from its revision.")
    total = 0
    for name, digest in manifest.items():
        relative = PurePosixPath(name)
        if (not name or relative.is_absolute() or str(relative) != name or ".." in relative.parts
                or len(name) > 512 or not relative.parts
                or any(not re.fullmatch(r"[A-Za-z0-9_.-]+", part) for part in relative.parts)
                or not isinstance(digest, str) or not HEX.fullmatch(digest)):
            raise HavenError("manifest_path", "The release manifest contains an invalid source entry.")
        source = destination.joinpath(*relative.parts)
        for parent in source.parents:
            if parent == destination:
                break
            _directory(parent, paths.uid, private=True, frozen=True)
        raw = _read(source, paths.uid, MAX_SOURCE_FILE, frozen=True)
        total += len(raw)
        if total > MAX_RELEASE or hashlib.sha256(raw).hexdigest() != digest:
            raise HavenError("release_content", "Installed source differs from the frozen manifest or exceeds its budget.")
        if name in UNITS:
            _unit_contract(name, raw)
    actual = set()
    pending = [destination]
    count = 0
    while pending:
        directory = pending.pop()
        with os.scandir(directory) as entries:
            for entry in entries:
                count += 1
                if count > 1024:
                    raise HavenError("release_content", "The installed release contains too many source entries.")
                if entry.is_dir(follow_symlinks=False):
                    _directory(Path(entry.path), paths.uid, private=True, frozen=True)
                    pending.append(Path(entry.path))
                elif entry.is_file(follow_symlinks=False):
                    actual.add(str(Path(entry.path).relative_to(destination)))
                else:
                    raise HavenError("release_content", "The installed release contains a nonregular source entry.")
    if actual != set(manifest) | {"manifest.json"}:
        raise HavenError("release_content", "The installed release has unrecorded or missing source files.")
    _directory(paths.units, paths.uid)
    for name in UNITS:
        link = paths.units / name
        if not link.is_symlink() or os.readlink(link) != str(current / name):
            raise HavenError("unit_link_changed", "A service unit is not linked through the reviewed current release.")
    return Release(destination, destination.name, len(manifest))


def unit_states(runner):
    args = ["show", *[f"--property={name}" for name in PROPERTIES], *UNITS, TARGET]
    response = manager(runner, *args, check=False)
    result = {}
    for block in response.stdout.strip().split("\n\n"):
        row = dict(line.split("=", 1) for line in block.splitlines() if "=" in line)
        if row.get("Id") in (*UNITS, TARGET):
            result[row["Id"]] = {key: row.get(key, "") for key in PROPERTIES}
    if set(result) != set((*UNITS, TARGET)):
        if response.returncode:
            raise HavenError("manager_unavailable", "The user service manager cannot report local unit state.")
        raise HavenError("manager_response_invalid", "The service manager returned incomplete unit identities.")
    return result


def verify_effective(paths, release, states, *, gateway=False):
    for name in BACKEND + (GATEWAY if gateway else ()):
        row = states[name]
        fragment = Path(row["FragmentPath"])
        if (row["LoadState"] != "loaded" or not fragment.is_absolute()
                or fragment.resolve() != release.path / name
                or row["DropInPaths"] or row["NeedDaemonReload"] != "no"):
            raise HavenError("effective_unit_changed", "Loaded unit identity, overrides or pending reload require review before lifecycle changes.")


def target_content(gateway=False):
    optional = " dulche-openai.socket" if gateway else ""
    return ("# Managed by eng/haven/havenctl.py. No model or GPU policy is configured here.\n"
            "[Unit]\nDescription=9to1 independent local service startup\n"
            "Requires=dulche-backend.socket\n"
            f"Wants=dulche-backend.service{optional}\n"
            "After=dulche-backend.socket\n\n[Install]\nWantedBy=default.target\n").encode()


def target_configuration(paths):
    path = paths.units / TARGET
    if not path.exists() and not path.is_symlink():
        return None
    raw = _read(path, paths.uid, 16384)
    for gateway in (False, True):
        if raw == target_content(gateway):
            return gateway
    raise HavenError("foreign_startup_target", "The existing Haven startup target is not managed by this tool; it was preserved.")


def default_target_link(paths):
    """Check the actual persistent enablement entry, not manager state alone."""
    wants = paths.units / "default.target.wants"
    link = wants / TARGET
    try:
        _directory(paths.units, paths.uid)
        _directory(wants, paths.uid)
        info = link.lstat()
    except FileNotFoundError:
        return "missing"
    except (HavenError, OSError):
        return "drift"
    try:
        if (not stat.S_ISLNK(info.st_mode) or info.st_uid != paths.uid
                or link.resolve(strict=True) != paths.units / TARGET):
            return "drift"
    except (OSError, RuntimeError):
        return "drift"
    return "verified"


def verify_target_effective(paths, states):
    row = states[TARGET]
    fragment = Path(row["FragmentPath"])
    if (row["LoadState"] != "loaded" or not fragment.is_absolute()
            or fragment.resolve() != paths.units / TARGET or row["DropInPaths"]
            or row["NeedDaemonReload"] != "no"):
        raise HavenError("effective_target_changed", "The managed startup target has overrides, a different loaded identity or a pending reload.")


def linger_state(paths, runner):
    result = runner(["/usr/bin/loginctl", "show-user", str(paths.uid), "--property=Linger", "--value"])
    return {"yes": True, "no": False}.get(result.stdout.strip()) if result.returncode == 0 else None


class OwnerConnection(http.client.HTTPConnection):
    def __init__(self, paths, timeout):
        super().__init__("localhost", timeout=timeout)
        self.paths = paths

    def connect(self):
        paths = self.paths
        _directory(paths.runtime, paths.uid, private=True)
        _directory(paths.api.parent, paths.uid, private=True)
        info = paths.api.lstat()
        if not stat.S_ISSOCK(info.st_mode) or info.st_uid != paths.uid or info.st_mode & 0o077:
            raise HavenError("unsafe_socket", "The owner API is not a private user-owned Unix socket.")
        self.sock = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        try:
            self.sock.settimeout(self.timeout)
            self.sock.connect(str(paths.api))
            peer = struct.unpack("3i", self.sock.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))
            if peer[1] != paths.uid:
                raise HavenError("socket_peer", "The owner API peer belongs to another user.")
        except BaseException:
            self.sock.close()
            self.sock = None
            raise


def owner_request(paths, method, route, timeout=3):
    if (method, route) not in {("GET", "/v1/status"), ("POST", "/v1/service/prepare-upgrade"),
                               ("POST", "/v1/service/cancel-upgrade")}:
        raise HavenError("route_refused", "This tool only uses bounded owner lifecycle routes.")
    connection = OwnerConnection(paths, timeout)
    try:
        connection.request(method, route, "{}" if method == "POST" else None,
                           {"Content-Type": "application/json", "Connection": "close"})
        response = connection.getresponse()
        raw = response.read(MAX_API + 1)
        if len(raw) > MAX_API or not response.getheader("Content-Type", "").startswith("application/json"):
            raise HavenError("api_response_invalid", "The owner API returned an oversized or non-JSON response.")
        value = json.loads(raw)
        if not isinstance(value, dict):
            raise ValueError("object required")
        return response.status, value
    except (OSError, ValueError, http.client.HTTPException) as exc:
        raise HavenError("api_unavailable", "The owner API did not return a valid bounded response.") from exc
    finally:
        connection.close()


def valid_status(value):
    return (isinstance(value, dict) and type(value.get("version")) is int and value["version"] == 1
            and value.get("service") == "Dulche" and isinstance(value.get("instance_id"), str)
            and 1 <= len(value["instance_id"]) <= 128 and isinstance(value.get("stop_all"), bool)
            and isinstance(value.get("accepting"), bool))


def inspect(paths, runner=run_command, request=owner_request, now=None):
    """No writes or lifecycle commands; do not probe a dormant backend."""
    observed = now
    issues = []
    release = None
    states = {}
    configured = None
    linger = None
    status = None
    effective = False
    try:
        release = verify_release(paths)
    except (HavenError, OSError) as exc:
        issues.append(exc.code if isinstance(exc, HavenError) else "installation_unavailable")
    try:
        states = unit_states(runner)
        if release:
            verify_effective(paths, release, states)
            effective = True
    except (HavenError, OSError) as exc:
        issues.append(exc.code if isinstance(exc, HavenError) else "manager_unavailable")
    try:
        configured = target_configuration(paths)
        linger = linger_state(paths, runner)
        if configured is not None and states:
            verify_target_effective(paths, states)
    except (HavenError, OSError) as exc:
        issues.append(exc.code if isinstance(exc, HavenError) else "startup_unavailable")
    link_state = default_target_link(paths)
    manager_enabled = states.get(TARGET, {}).get("UnitFileState") == "enabled"
    if (link_state == "drift"
            or manager_enabled != (link_state == "verified")):
        issues.append("startup_enablement_link_unverified")
    enabled = (manager_enabled and link_state == "verified" and configured is not None
               and "effective_target_changed" not in issues)
    if not enabled:
        issues.append("startup_not_enabled")
    if linger is not True:
        issues.append("before_login_unverified")
    if release and effective:
        if all(states.get(name, {}).get("ActiveState") == "active" for name in BACKEND):
            try:
                code, candidate = request(paths, "GET", "/v1/status")
                if code != 200 or not valid_status(candidate):
                    raise HavenError("api_status_invalid", "The backend did not identify a supported service instance.")
                status = candidate
            except (HavenError, OSError) as exc:
                issues.append(exc.code if isinstance(exc, HavenError) else "api_unavailable")
        else:
            issues.append("backend_not_running")
    # A ready backend does not establish that every selected startup
    # dependency is correctly configured for the next user-manager start.
    gateway_effective = None
    if configured is True:
        gateway_effective = False
        if release and effective:
            try:
                verify_effective(paths, release, states, gateway=True)
                gateway_effective = True
            except (HavenError, OSError, RuntimeError):
                # A malformed or cyclic effective unit path is unverified.
                pass
        if not gateway_effective:
            issues.append("startup_gateway_effective_unverified")
    drift = []
    if release:
        for name in (BACKEND[0], GATEWAY[0]):
            link = paths.units / "sockets.target.wants" / name
            try:
                info = link.lstat()
            except FileNotFoundError:
                # The dedicated target need not enable an individual socket.
                continue
            except OSError:
                drift.append(name)
                continue
            try:
                if (not stat.S_ISLNK(info.st_mode)
                        or link.resolve(strict=True) != release.path / name):
                    drift.append(name)
            except (OSError, RuntimeError):
                drift.append(name)
    if drift:
        issues.append("socket_enablement_revision_drift")
    selected_sockets = {BACKEND[0]}
    if configured is True:
        selected_sockets.add(GATEWAY[0])
    dependencies_verified = (configured is not None and effective
                             and (configured is False or gateway_effective is True)
                             and not selected_sockets.intersection(drift))
    # Hardware may be sampled while the manifest/manager/API reads are in flight.
    # Timestamp the completed observation, not the beginning of collection.
    if observed is None:
        observed = time.time()
    projection = project_status(status, observed_at=observed)
    ready = bool(status and status.get("phase") == "ready" and status.get("accepting") is True)
    if status and not ready:
        issues.append("backend_not_ready")
    if status and projection["freshness"]["state"] != "fresh":
        issues.append("telemetry_not_fresh")
    return {"schema": "haven-infrastructure-status-v1", "observed_at": observed,
            "read_only": True, "release": {"verified": release is not None,
            "revision": release.revision if release else None, "files": release.files if release else None},
            "startup": {"configured": configured is not None, "enabled": enabled,
                        "includes_gateway": configured, "linger": linger,
                        "default_target_link": link_state,
                        "dependency_units_verified": dependencies_verified,
                        "gateway_effective_verified": gateway_effective,
                        "before_login_configured": enabled and linger is True and dependencies_verified,
                        "cold_boot_verified": False, "socket_link_drift": drift},
            "backend_ready": ready, "issues": sorted(set(issues)),
            "units": {name: {"load": row["LoadState"], "active": row["ActiveState"],
                              "substate": row["SubState"], "enablement": row["UnitFileState"],
                              "overrides_present": bool(row["DropInPaths"]),
                              "reload_required": row["NeedDaemonReload"] == "yes"}
                      for name, row in states.items()}, "telemetry": projection}


@contextmanager
def lifecycle_lock(paths):
    _directory(paths.base, paths.uid, private=True)
    fd = os.open(paths.base / "install.lock", os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW | os.O_NONBLOCK, 0o600)
    try:
        info = os.fstat(fd)
        # deploy.py creates this file with the owner's umask (often 0664).
        # Its already-validated 0700 parent is the access boundary. Preserve
        # the existing lock inode/mode so other installers keep coordinating;
        # reject aliases which could expose the lock outside that boundary.
        if not stat.S_ISREG(info.st_mode) or info.st_uid != paths.uid or info.st_nlink != 1:
            raise HavenError("unsafe_lock", "The shared service installation lock is not an owner file.")
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError as exc:
            raise HavenError("lifecycle_busy", "Another reviewed service lifecycle operation is active; no change was made.") from exc
        yield
    finally:
        os.close(fd)


def _write_target(paths, content):
    _directory(paths.units, paths.uid)
    # Refuse foreign targets before publication; replacing only our two exact formats.
    target_configuration(paths)
    fd, temporary = tempfile.mkstemp(prefix=".9to1-haven-", dir=paths.units)
    try:
        with os.fdopen(fd, "wb") as stream:
            stream.write(content)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, paths.units / TARGET)
        directory = os.open(paths.units, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        try:
            os.fsync(directory)
        finally:
            os.close(directory)
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)


def plan_startup(paths, runner=run_command, *, gateway=False):
    release = verify_release(paths)
    states = unit_states(runner)
    previous = target_configuration(paths)
    if default_target_link(paths) == "drift":
        raise HavenError("startup_enablement_link_drift", "A foreign persistent startup link was preserved; review before enabling.")
    gateway = gateway or previous is True
    verify_effective(paths, release, states, gateway=gateway)
    if previous is not None:
        verify_target_effective(paths, states)
    elif states[TARGET]["LoadState"] != "not-found" or states[TARGET]["DropInPaths"]:
        raise HavenError("foreign_startup_target", "An unmanaged startup target already exists in the service manager; it was preserved.")
    return {"schema": "haven-startup-plan-v1", "revision": release.revision,
            "target": TARGET, "gateway": gateway, "starts_services": False,
            "changes_model_policy": False, "linger": linger_state(paths, runner),
            "actions": ["Write the managed user target", "Reload user unit definitions",
                        "Enable the target for user-manager startup"],
            "immediate_activation": "Run the separate start command during the coordinated activation window."}


def enable_startup(paths, runner=run_command, *, gateway=False):
    with lifecycle_lock(paths):
        plan = plan_startup(paths, runner, gateway=gateway)
        _write_target(paths, target_content(plan["gateway"]))
        manager(runner, "daemon-reload")
        verify_target_effective(paths, unit_states(runner))
        manager(runner, "enable", TARGET)
        after = unit_states(runner)
        if (after[TARGET]["UnitFileState"] != "enabled"
                or default_target_link(paths) != "verified"):
            raise HavenError("enablement_unverified", "Startup was configured but persistent enablement could not be verified; inspect before retrying.")
        return {**plan, "configured": True, "enabled": True, "started_services": False}


def disable_startup(paths, runner=run_command):
    with lifecycle_lock(paths):
        if default_target_link(paths) == "drift":
            raise HavenError("startup_enablement_link_drift", "A foreign persistent startup link was preserved; review before disabling.")
        if target_configuration(paths) is None:
            return {"enabled": False, "changed": False, "stopped_services": False}
        verify_target_effective(paths, unit_states(runner))
        manager(runner, "disable", TARGET)
        states = unit_states(runner)
        if (states[TARGET]["UnitFileState"] in ("enabled", "enabled-runtime")
                or default_target_link(paths) != "missing"):
            raise HavenError("disablement_unverified", "The startup target remains enabled; inspect current state.")
        return {"enabled": False, "changed": True, "stopped_services": False}


def start(paths, runner=run_command, request=owner_request, *, gateway=False, timeout=20):
    with lifecycle_lock(paths):
        release = verify_release(paths)
        states = unit_states(runner)
        gateway = gateway or target_configuration(paths) is True
        verify_effective(paths, release, states, gateway=gateway)
        # Never reset a failed-unit rate limit or manual model Stop as a startup side effect.
        selected = BACKEND + ((GATEWAY[0],) if gateway else ())
        if any(states[name]["ActiveState"] in ("failed", "deactivating") for name in selected):
            raise HavenError("service_recovery_required", "A service failed or is stopping; inspect its recovery cause before starting it.")
        if any(states[name]["ActiveState"] != "active" for name in selected):
            manager(runner, "start", *selected)
        deadline = time.monotonic() + timeout
        while True:
            try:
                code, status = request(paths, "GET", "/v1/status")
                if code == 200 and valid_status(status):
                    if status.get("phase") == "ready" and status["accepting"]:
                        return {"started": True, "ready": True, "revision": release.revision,
                                "global_stop_preserved": status["stop_all"], "gateway_requested": gateway}
                    if status.get("phase") in ("draining", "upgrading", "stopping"):
                        raise HavenError("service_busy", "The backend is deliberately draining or stopping; its state was preserved.")
            except HavenError as exc:
                if exc.code not in ("api_unavailable", "api_status_invalid"):
                    raise
            if time.monotonic() >= deadline:
                raise HavenError("startup_unverified", "The backend did not become ready within the bounded startup window; it was not restarted or reset.")
            time.sleep(min(0.2, max(0, deadline - time.monotonic())))


def stop(paths, runner=run_command, request=owner_request, *, timeout=55):
    """Drain through the service's authoritative admission checks, never queue counts."""
    with lifecycle_lock(paths):
        release = verify_release(paths)
        states = unit_states(runner)
        verify_effective(paths, release, states, gateway=True)
        managed_target = target_configuration(paths) is not None
        if managed_target:
            verify_target_effective(paths, states)
        if states[BACKEND[1]]["ActiveState"] != "active":
            raise HavenError("stop_requires_live_backend", "A live owner backend is required to prove work is quiescent; no units were stopped.")
        code, before = request(paths, "GET", "/v1/status")
        if code != 200 or not valid_status(before) or before.get("phase") != "ready":
            raise HavenError("stop_requires_ready_backend", "The backend is unavailable or already draining; no units were stopped.")
        code, receipt = request(paths, "POST", "/v1/service/prepare-upgrade")
        if code != 200 or receipt.get("phase") != "upgrading" or receipt.get("models_preserved") is not True:
            raise HavenError("work_not_quiescent", "The backend did not authorize quiescence; admitted tasks and running operations were preserved.")
        stop_requested = False
        try:
            code, current = request(paths, "GET", "/v1/status")
            if (code != 200 or not valid_status(current) or current["instance_id"] != before["instance_id"]
                    or current.get("phase") != "upgrading"):
                raise HavenError("drain_identity_changed", "The service changed during drain; reconcile its current state before retrying.")
            # Stop activation sockets and services in one systemd transaction.
            selected = (GATEWAY[0], GATEWAY[1], BACKEND[0], BACKEND[1])
            if managed_target:
                selected += (TARGET,)
            # A transport failure can occur after systemd accepts the job.
            # From this point, never cancel drain or replay the stop automatically.
            stop_requested = True
            manager(runner, "--no-block", "stop", *selected)
            deadline = time.monotonic() + timeout
            while True:
                after = unit_states(runner)
                if all(after[name]["ActiveState"] == "inactive" for name in selected):
                    break
                if time.monotonic() >= deadline or any(after[name]["ActiveState"] == "failed" for name in selected):
                    raise HavenError("shutdown_unverified", "The accepted stop request has not reached a clean stopped state; inspect before retrying.")
                time.sleep(min(0.2, max(0, deadline - time.monotonic())))
            return {"stopped": True, "startup_configuration_preserved": True,
                    "model_preferences_preserved": True, "release": release.revision}
        except HavenError:
            # No broad rollback/restart. Cancel only our drain on the SAME living instance.
            try:
                after = unit_states(runner)
                if not stop_requested and after[BACKEND[1]]["ActiveState"] == "active":
                    code, current = request(paths, "GET", "/v1/status")
                    if (code == 200 and valid_status(current)
                            and current["instance_id"] == before["instance_id"] and current.get("phase") == "upgrading"):
                        request(paths, "POST", "/v1/service/cancel-upgrade")
            except (HavenError, OSError):
                pass
            raise


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("status", help="Read-only installed/boot/runtime diagnostics as redacted JSON")
    for name in ("plan-startup", "enable-startup", "start"):
        command = commands.add_parser(name)
        command.add_argument("--gateway", action="store_true", help="Include the reviewed loopback inference gateway socket")
    commands.add_parser("disable-startup", help="Disable only the managed target; leave running services alone")
    commands.add_parser("stop", help="Stop local services only after the backend confirms no admitted work")
    args = parser.parse_args(argv)
    paths = Paths.current()
    if args.command not in ("status", "plan-startup") and os.geteuid() == 0:
        raise HavenError("desktop_user_required", "Run lifecycle changes as the desktop owner, never as root.")
    operations = {"status": inspect, "plan-startup": plan_startup, "enable-startup": enable_startup,
                  "disable-startup": disable_startup, "start": start, "stop": stop}
    kwargs = {"gateway": args.gateway} if hasattr(args, "gateway") else {}
    result = operations[args.command](paths, **kwargs)
    print(json.dumps(result, indent=2, allow_nan=False))
    return 2 if args.command == "status" and result["issues"] else 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (HavenError, OSError) as exc:
        code = exc.code if isinstance(exc, HavenError) else "local_operation_failed"
        message = str(exc) if isinstance(exc, HavenError) else "A required local file or operation was unavailable; no diagnostic contents were exported."
        print(json.dumps({"ok": False, "error": code, "message": message}))
        sys.exit(2)
