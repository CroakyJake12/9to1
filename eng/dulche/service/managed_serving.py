"""Use installed, guarded native services through Dulche's existing lifecycle owner.

Registrations are private machine configuration, never commands supplied by chat.
The registered unit retains its launcher, artifact checks and independent guards.
"""
from __future__ import annotations

import contextlib
import hashlib
import http.client
import json
import os
from pathlib import Path
import re
import socket
import stat
import subprocess
import threading
import time

from engine_profiles import EngineError, EngineHTTPError, GPU_RTX, GPU_V100

CGROUP_ROOT = Path("/sys/fs/cgroup")


class NativeHealthError(EngineError):
    """A proved ready, owned endpoint no longer serves its registered engine."""


def verify_released_groups(unit, before, after, *retained):
    """Retain the pre-stop cgroup: systemd can clear ControlGroup on exit."""
    groups = {state.get("ControlGroup") for state in (before, after, *retained) if state.get("ControlGroup")}
    if not groups:
        if all(state.get("ActiveState") == "inactive" and int(state.get("MainPID", 0)) <= 1
               for state in (before, after)):
            return
        raise EngineError("The owned native unit has no verifiable cgroup identity")
    root = CGROUP_ROOT.resolve(strict=True)
    for group in groups:
        if not isinstance(group, str) or not group.startswith("/") or not group.endswith("/" + unit):
            raise EngineError("The native cgroup does not identify the registered unit")
        path = (root / group.lstrip("/")).resolve()
        if not path.is_relative_to(root) or path == root or path.name != unit:
            raise EngineError("The native cgroup escaped the registered hierarchy")
        if not path.exists():
            continue
        if not path.is_dir():
            raise EngineError("The native cgroup is not a directory")
        def unreadable(error):
            raise error
        try:
            for directory, _, _ in os.walk(path, onerror=unreadable, followlinks=False):
                pids = (Path(directory) / "cgroup.procs").read_text().splitlines()
                if any(not row.isdigit() or int(row) <= 0 for row in pids):
                    raise EngineError("The native cgroup contains an invalid process observation")
                if pids:
                    raise EngineError("The owned native cgroup still contains processes; release is unverified")
        except OSError as exc:
            if path.exists():
                raise EngineError("The existing native cgroup could not be inspected; release is unverified") from exc


def _private_bytes(path):
    path = Path(path)
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC)
    with os.fdopen(fd, "rb") as stream:
        info = os.fstat(stream.fileno())
        if (not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid()
                or info.st_mode & 0o022 or info.st_size > 1024 * 1024):
            raise EngineError("Managed runtime configuration must be an owned regular file")
        raw = stream.read(1024 * 1024 + 1)
        after = os.fstat(stream.fileno())
        if (len(raw) > 1024 * 1024
                or (info.st_dev, info.st_ino, info.st_mode, info.st_uid, info.st_size, info.st_mtime_ns, info.st_ctime_ns)
                != (after.st_dev, after.st_ino, after.st_mode, after.st_uid, after.st_size, after.st_mtime_ns, after.st_ctime_ns)):
            raise EngineError("Managed runtime configuration changed or exceeded its size limit")
    return raw


def private_json(path):
    value = json.loads(_private_bytes(path))
    if not isinstance(value, dict):
        raise EngineError("Managed runtime configuration must be an object")
    return value


def unit_state(name):
    reply = subprocess.run(["systemctl", "--user", "show", name,
                            "-p", "ActiveState", "-p", "SubState", "-p", "MainPID",
                            "-p", "ControlGroup", "-p", "Result", "-p", "Slice",
                            "-p", "InvocationID"],
                           capture_output=True, text=True, timeout=5)
    if reply.returncode:
        raise EngineError("The registered native service is unavailable")
    return dict(line.split("=", 1) for line in reply.stdout.splitlines() if "=" in line)


class ManagedServing:
    def __init__(self, root):
        self.root = Path(root)
        self.registry = self.root / "managed-serving.json"
        self._retained_groups = {}
        self._starting = {}

    @staticmethod
    def _launch_signature(profile, cfg):
        # The digest binds the complete private launch configuration without
        # publishing its API key or other private configuration values.
        raw = json.dumps({"registration": profile, "config": cfg}, sort_keys=True,
                         separators=(",", ":"), allow_nan=False).encode()
        return hashlib.sha256(raw).hexdigest()

    def _launch_receipt_path(self, mid):
        name = hashlib.sha256(mid.encode()).hexdigest()
        return self.root / ("managed-launch-" + name + ".json")

    def _verify_launch(self, mid, profile, cfg, unit, ready):
        invocation = unit.get("InvocationID")
        if not isinstance(invocation, str) or not re.fullmatch(r"[0-9a-f]{32}", invocation):
            raise NativeHealthError("The owned native runtime has no exact systemd invocation identity")
        signature = self._launch_signature(profile, cfg)
        identity = {"schema": "dulche-managed-launch/v1", "model": mid,
                    "unit": profile["unit"], "configuration_sha256": signature,
                    "invocation_id": invocation, "instance_id": ready["instance_id"],
                    "pid": ready["pid"], "control_group": unit["ControlGroup"]}
        path = self._launch_receipt_path(mid)
        starting = self._starting.get(mid)
        if (isinstance(starting, tuple) and len(starting) == 3
                and starting[:2] == (signature, invocation)):
            # Only an acknowledged fresh start may establish this binding. An
            # already-running legacy wrapper cannot prove a newly edited model
            # or sidecar registration merely by answering healthy HTTP.
            from engine_profiles import atomic_json
            from benchmark_provenance import validate_files
            self._unchanged_profile(mid, profile, cfg)
            # Publish admission and its inventory as one record. A concurrent
            # status poll must never consume a half-published startup witness.
            artifacts = starting[2]
            validate_files(artifacts)
            identity["artifacts"] = artifacts
            try:
                atomic_json(path, identity)
            except OSError as error:
                raise NativeHealthError("The owned native launch identity could not be persisted") from error
            self._starting.pop(mid, None)
            return
        try:
            saved = private_json(path)
        except (OSError, ValueError, EngineError) as error:
            raise NativeHealthError("The owned native launch identity is unverified; reload the registered model") from error
        artifacts = saved.get("artifacts")
        if {k: v for k, v in saved.items() if k != "artifacts"} != identity:
            raise NativeHealthError("The owned native launch identity differs from the selected profile; reload the registered model")
        from benchmark_provenance import validate_files
        try:
            validate_files(artifacts)
        except (OSError, ValueError, EngineError) as error:
            raise NativeHealthError("A managed launch artifact changed or is unverified; reload the registered model") from error

    def _unit(self, name, *, recover_empty=False):
        state = unit_state(name)
        group = state.get("ControlGroup")
        if group:
            self._retained_groups.setdefault(name, set()).add(group)
        elif recover_empty and not self._retained_groups.get(name):
            # A failed Type=simple service may have already lost ControlGroup.
            # Resolve only its actual owned user slice; never treat an empty
            # failed-unit observation alone as a release witness.
            slice_name = state.get("Slice", "")
            if (state.get("ActiveState") in ("inactive", "failed")
                    and int(state.get("MainPID", 0)) <= 1
                    and re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]*\.slice", slice_name)):
                parent = unit_state(slice_name)
                expected_parent = f"/user.slice/user-{os.getuid()}.slice/user@{os.getuid()}.service/"
                parent_group = parent.get("ControlGroup", "")
                if (parent.get("ActiveState") == "active"
                        and parent_group.startswith(expected_parent)
                        and parent_group.endswith("/" + slice_name)):
                    self._retained_groups.setdefault(name, set()).add(parent_group + "/" + name)
        return state

    def _release_proof(self, name, before, after):
        retained = [{"ControlGroup": group} for group in self._retained_groups.get(name, ())]
        verify_released_groups(name, before, after, *retained)

    def _retire_ready(self, mid, profile, cfg):
        path = Path(profile["ready_file"])
        if not os.path.lexists(path):
            return
        state = self._unit(profile["unit"], recover_empty=True)
        if state.get("ActiveState") not in ("inactive", "failed") or int(state.get("MainPID", 0)) > 1:
            raise EngineError("A ready receipt cannot be retired before the owned native unit settles")
        self._release_proof(profile["unit"], state, state)
        before = path.lstat()
        directory = path.parent.lstat()
        if (not stat.S_ISDIR(directory.st_mode) or directory.st_uid != os.getuid()
                or directory.st_mode & 0o022):
            raise EngineError("The ready receipt directory is not privately owned")
        try:
            ready = private_json(path)
        except (OSError, ValueError, TypeError) as error:
            raise EngineError("The existing ready receipt is malformed or unavailable; preserved for review") from error
        pid = ready.get("pid")
        if (type(pid) is not int or pid <= 1 or type(ready.get("schema_version")) is not int
                or ready.get("schema_version") != 1
                or not re.fullmatch(r"[0-9a-f]{32}", str(ready.get("instance_id", "")))
                or ready.get("model_id") != mid or ready.get("bound_host") != cfg["host"]
                or ready.get("bound_port") != cfg["port"]
                or ready.get("api_state") != "ready" or ready.get("model_state") != "ready"):
            raise EngineError("The existing ready receipt is not the registered model's exact ready identity; preserved")
        try:
            os.stat(f"/proc/{pid}")
        except FileNotFoundError:
            pass
        except OSError as error:
            raise EngineError("The old ready process cannot be inspected; receipt preserved") from error
        else:
            raise EngineError("The old ready process is still present; receipt preserved")
        # Bind and listen under one local socket: REUSEADDR allows harmless
        # TIME_WAIT, while a live listener (including a foreign one) still wins.
        # No REUSEPORT is set. Keep custody until the stale receipt is archived.
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as reservation:
            reservation.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            try:
                reservation.bind((cfg["host"], cfg["port"]))
                reservation.listen(1)
            except OSError as error:
                raise EngineError("The registered port is still in use; ready receipt preserved") from error
            after = path.lstat()
            if (before.st_dev, before.st_ino, before.st_mtime_ns, before.st_size) != (
                    after.st_dev, after.st_ino, after.st_mtime_ns, after.st_size):
                raise EngineError("The ready receipt changed during retirement; preserved")
            if private_json(path) != ready:
                raise EngineError("The ready receipt contents changed during retirement; preserved")
            archive = path.with_name(path.name + ".retired-" + ready["instance_id"] + "-" + str(time.time_ns()))
            if os.path.lexists(archive):
                raise EngineError("The ready receipt archive already exists; preserved")
            os.rename(path, archive)
            fd = os.open(path.parent, os.O_RDONLY | os.O_DIRECTORY)
            try:
                os.fsync(fd)
            finally:
                os.close(fd)

    def _entries(self):
        if not self.registry.exists():
            return {}
        value = private_json(self.registry)
        if value.get("schema") != "9to1.managed-serving/v1" or not isinstance(value.get("models"), dict):
            raise EngineError("Unknown managed runtime registry")
        return value["models"]

    def ids(self):
        return list(self._entries())

    def handles(self, mid):
        return mid in self._entries()

    def _registration(self, mid):
        profile = self._entries().get(mid)
        if not isinstance(profile, dict) or profile.get("kind") != "strata-native-service":
            raise EngineError("Unknown managed native model")
        unit = profile.get("unit", "")
        guards = profile.get("guard_units")
        if (not re.fullmatch(r"(?:dulche|alora)-[a-z0-9-]+\.service", unit)
                or not isinstance(guards, list) or not guards
                or any(not isinstance(g, str) or not re.fullmatch(r"(?:dulche|alora)-[a-z0-9-]+\.service", g) for g in guards)):
            raise EngineError("Managed runtime needs its installed guarded service units")
        for key in ("source", "launcher", "ready_file"):
            if not isinstance(profile.get(key), str) or not Path(profile[key]).is_absolute():
                raise EngineError("Managed runtime paths must be absolute")
        return profile

    def _profile(self, mid):
        profile = self._registration(mid)
        content = {}
        for key in ("source", "launcher"):
            content[key] = _private_bytes(profile[key])
            expected = profile.get(key + "_sha256")
            if not isinstance(expected, str) or hashlib.sha256(content[key]).hexdigest() != expected:
                raise EngineError("Managed runtime " + key + " changed; review its registration")
        # Parse the exact bytes whose pin was checked, never a second open that
        # could observe a replacement configuration with unverified contents.
        cfg = json.loads(content["source"])
        if (not isinstance(cfg, dict) or cfg.get("model_name") != mid or cfg.get("host") != "127.0.0.1"
                or type(cfg.get("port")) is not int or not 1024 <= cfg["port"] <= 65535
                or not isinstance(cfg.get("api_key"), str) or not cfg["api_key"]):
            raise EngineError("Managed runtime model or loopback identity changed")
        args = cfg.get("args")
        if not isinstance(args, list) or not all(isinstance(x, str) for x in args):
            raise EngineError("Invalid managed native configuration")
        fixed = profile.get("fixed_adapter")
        if fixed:
            if (not isinstance(fixed, str) or not isinstance(profile.get("adapter_path"), str)
                    or not Path(profile["adapter_path"]).is_absolute()):
                raise EngineError("Managed ALORA needs its exact adapter registration")
            # The exported GGUF adapter and merged runtime sidecar are different
            # artifacts. Preserve both identities, but never label a base-only
            # launch as trained merely because its registration names an adapter.
            runtime_adapter = self._arg(cfg, "--alora-merged")
            if not Path(runtime_adapter).is_absolute():
                raise EngineError("Managed ALORA needs an absolute merged runtime sidecar")
        elif "--alora-merged" in args:
            raise EngineError("The native ALORA sidecar has no managed adapter identity")
        return profile, cfg

    def _unchanged_profile(self, mid, profile, cfg):
        current_profile, current_cfg = self._profile(mid)
        if current_profile != profile or current_cfg != cfg:
            raise EngineError("Managed runtime registration changed during startup; retry its current profile")

    @staticmethod
    def _arg(cfg, flag):
        args = cfg["args"]
        if args.count(flag) != 1 or args.index(flag) + 1 >= len(args):
            raise EngineError("Missing unique native option " + flag)
        return args[args.index(flag) + 1]

    def spec(self, mid):
        profile, cfg = self._profile(mid)
        return self._spec_from_profile(mid, profile, cfg)

    def _spec_from_profile(self, mid, profile, cfg):
        context = int(self._arg(cfg, "--max-context"))
        gpu = profile.get("gpu", GPU_RTX)
        if gpu not in (GPU_RTX, GPU_V100) or not 512 <= context <= 1048576:
            raise EngineError("Unsupported managed device or context")
        caps = profile.get("capabilities", ["text", "streaming"])
        if not isinstance(caps, list) or any(c not in ("text", "streaming", "vision", "tools", "usage", "structured_output") for c in caps):
            raise EngineError("Invalid declared runtime capabilities")
        return {"id": mid, "name": profile.get("name", mid), "unit": profile["unit"],
                "source": profile["source"], "path": self._arg(cfg, "--native"),
                "source_sha256": profile["source_sha256"],
                "launcher_sha256": profile["launcher_sha256"],
                "base_model": profile.get("base_model"), "adapter_path": profile.get("adapter_path"),
                "runtime_adapter_path": self._arg(cfg, "--alora-merged") if profile.get("fixed_adapter") else None,
                "fixed_adapter": profile.get("fixed_adapter"), "capabilities": list(caps),
                "engine": "Thunder", "kind": "managed-strata", "gpu": gpu,
                "context": context, "max_context": context, "slots": 1,
                "quantization": profile.get("quantization", "native"),
                "physical_devices": ["rtx5080" if gpu == GPU_RTX else "v100"],
                "port": cfg["port"], "threads": 4}

    def _connection(self, mid, profile, cfg, unit):
        if unit.get("ActiveState") != "active" or int(unit.get("MainPID", 0)) <= 1:
            return None
        try:
            ready = private_json(profile["ready_file"])
            pid = ready.get("pid")
            group = unit.get("ControlGroup")
            if (type(pid) is not int or pid <= 1 or pid != int(unit["MainPID"]) or not group
                    or type(ready.get("schema_version")) is not int or ready["schema_version"] != 1
                    or not isinstance(ready.get("instance_id"), str)
                    or not re.fullmatch(r"[0-9a-f]{32}", ready["instance_id"])
                    or ready.get("model_id") != mid or ready.get("bound_port") != cfg["port"]
                    or ready.get("bound_host") != "127.0.0.1"
                    or ready.get("api_state") != "ready" or ready.get("model_state") != "ready"):
                return None
            memberships = Path(f"/proc/{pid}/cgroup").read_text().splitlines()
            if not any(line.split(":", 2)[-1] == group for line in memberships):
                return None
            from engines import _listener
            if not _listener(pid, cfg["port"]):
                return None
            conn = http.client.HTTPConnection("127.0.0.1", cfg["port"], timeout=2)
            try:
                conn.request("GET", "/health")
                reply = conn.getresponse()
                raw = reply.read(65537)
                if reply.status != 200:
                    raise NativeHealthError("The owned native endpoint failed its health check")
                if len(raw) > 65536:
                    raise NativeHealthError("The owned native health response exceeded its limit")
                try:
                    health = json.loads(raw)
                except (ValueError, UnicodeError) as error:
                    raise NativeHealthError("The owned native endpoint returned invalid health JSON") from error
                if not isinstance(health, dict) or health.get("status") != "ok":
                    raise NativeHealthError("The owned native endpoint did not confirm healthy status")
                if health.get("model") != mid:
                    raise NativeHealthError("The owned native health response identifies a different model")
                context = health.get("max_context")
                if type(context) is not int or context != int(self._arg(cfg, "--max-context")):
                    raise NativeHealthError("The owned native health context differs from the registered context")
                # Strata keeps its HTTP wrapper alive when the engine child dies.
                # A matching ready receipt proves this exact wrapper had already
                # reached model readiness; loaded=false is loss, not cold startup.
                if health.get("loaded") is False:
                    raise NativeHealthError("The owned native engine stopped after reaching readiness")
                if health.get("loaded") is not True:
                    raise NativeHealthError("The owned native endpoint did not confirm a loaded engine")
                self._verify_launch(mid, profile, cfg, unit, ready)
                self._unchanged_profile(mid, profile, cfg)
                return cfg["port"], cfg["api_key"], pid
            except (OSError, http.client.HTTPException) as error:
                # All ownership/readiness witnesses above already matched. A
                # dead or unresponsive HTTP wrapper is an engine failure, not
                # another cold-start observation. Otherwise the controller's
                # bounded recovery path never sees it and queued work waits
                # forever in "loading" after a previously successful start.
                raise NativeHealthError("The owned native endpoint lost its health transport") from error
            finally:
                conn.close()
        except (OSError, ValueError, KeyError, http.client.HTTPException):
            return None

    def status(self, mid):
        profile, cfg = self._profile(mid)
        spec = self._spec_from_profile(mid, profile, cfg)
        unit = self._unit(profile["unit"])
        health_error = None
        try:
            connection = self._connection(mid, profile, cfg, unit)
        except NativeHealthError as error:
            connection, health_error = None, str(error)
        state = "loaded" if connection else "loading" if unit.get("ActiveState") in ("activating", "active") else "unloaded"
        if health_error or unit.get("ActiveState") == "failed":
            state = "failed"
        self._unchanged_profile(mid, profile, cfg)
        return {**spec, "state": state, "managed": True, "ownership": "dulche-managed-service",
                "pid": connection[2] if connection else None,
                "settings": self._settings(spec, {}),
                "active_adapter": profile.get("fixed_adapter") if connection else None,
                "error": health_error or ("The guarded service stopped: " + unit.get("Result", "unknown") if state == "failed" else None)}

    def validate_settings(self, mid, settings=None):
        spec = self.spec(mid)
        return self._settings(spec, settings)

    @staticmethod
    def _settings(spec, settings=None):
        defaults = {"context": spec["context"], "threads": 4, "gpu": spec["gpu"],
                    "engine": "Thunder", "quantization": spec["quantization"], "profile": "verified"}
        for key, value in (settings or {}).items():
            if key == "context_length":
                key = "context"
            if key not in defaults or value != defaults[key]:
                raise EngineError("This managed profile preserves its verified model, adapter and 512k allocation")
        return defaults

    def prepare_guards(self, mid):
        """Called only by EngineManager while physical and lifecycle admission remain held."""
        profile, _ = self._profile(mid)
        if profile.get("guard_admission") is not None:
            from managed_guards import ManagedGuardAdmission
            ManagedGuardAdmission(self.root).prepare(profile)

    def load(self, mid, settings=None):
        self.validate_settings(mid, settings)
        profile, cfg = self._profile(mid)
        observed = self.status(mid)
        self._unchanged_profile(mid, profile, cfg)
        if observed["state"] == "loaded":
            return observed
        for guard in profile["guard_units"]:
            if unit_state(guard).get("ActiveState") != "active":
                raise EngineError("Required independent guard is not active: " + guard)
        previous = self._unit(profile["unit"], recover_empty=True)
        if previous.get("ActiveState") in ("active", "activating"):
            # A legacy, failed or interrupted startup cannot become the current
            # profile through systemctl start's already-active no-op. Settle it
            # before establishing a new source-to-invocation binding.
            self._stop_registered_unit(profile, expected_invocation=previous.get("InvocationID"))
        self._unit(profile["unit"], recover_empty=True)
        self._retire_ready(mid, profile, cfg)
        self._unchanged_profile(mid, profile, cfg)
        from benchmark_provenance import capture_launch_files
        artifacts = capture_launch_files(cfg)
        # Type=simple acknowledges the actual start before returning. --no-block
        # can still expose the previous inactive state while the job is queued.
        started_invocation = None
        try:
            subprocess.run(["systemctl", "--user", "start", profile["unit"]],
                           check=True, capture_output=True, timeout=10)
            started = self._unit(profile["unit"], recover_empty=True)
            invocation = started.get("InvocationID")
            if isinstance(invocation, str) and re.fullmatch(r"[0-9a-f]{32}", invocation):
                started_invocation = invocation
            if started.get("ActiveState") == "failed":
                raise EngineError("The guarded service stopped: " + started.get("Result", "unknown"))
            if not isinstance(invocation, str) or not re.fullmatch(r"[0-9a-f]{32}", invocation):
                raise EngineError("The acknowledged native start has no exact invocation identity")
            self._starting[mid] = (self._launch_signature(profile, cfg), invocation, artifacts)
            deadline = time.monotonic() + 360
            while time.monotonic() < deadline:
                self._unchanged_profile(mid, profile, cfg)
                row = self.status(mid)
                self._unchanged_profile(mid, profile, cfg)
                if row["state"] == "loaded":
                    return row
                if row["state"] != "loading":
                    raise EngineError(row.get("error") or
                                      "The guarded native startup failed; inspect " + profile["unit"])
                time.sleep(0.25)
            raise EngineError("The guarded native startup exceeded six minutes")
        except Exception as start_error:
            # A timed-out client can leave an admitted start job behind, but its
            # ownership is ambiguous without an acknowledged invocation. Never
            # stop a replacement invocation merely because it has the same name.
            try:
                self._stop_registered_unit(profile, expected_invocation=started_invocation)
            except Exception as cleanup_error:
                raise EngineError("Native startup failed (" + str(start_error) + ") and cleanup of " + profile["unit"]
                                  + " is unverified: " + str(cleanup_error)) from start_error
            raise
        finally:
            self._starting.pop(mid, None)

    def _stop_registered_unit(self, profile, *, expected_invocation=...):
        """Settle the captured registration; startup cleanup also pins its invocation.

        Lifecycle admission serializes Dulche's service actions. An independently
        replaced invocation is preserved and leaves resource release unverified.
        """
        before = self._unit(profile["unit"], recover_empty=True)
        if expected_invocation is not ...:
            if (before.get("ActiveState") in ("inactive", "failed")
                    and int(before.get("MainPID", 0)) <= 1):
                self._release_proof(profile["unit"], before, before)
                return
            if (not isinstance(expected_invocation, str)
                    or not re.fullmatch(r"[0-9a-f]{32}", expected_invocation)):
                raise EngineError("The start was not acknowledged; active invocation ownership is unverified")
            if before.get("InvocationID") != expected_invocation:
                raise EngineError("The native invocation was replaced; its replacement was preserved")
        subprocess.run(["systemctl", "--user", "stop", profile["unit"]],
                       check=True, capture_output=True, timeout=30)
        state = self._unit(profile["unit"], recover_empty=True)
        if (expected_invocation is not ... and state.get("InvocationID")
                and state["InvocationID"] != expected_invocation):
            raise EngineError("The native invocation changed during stop; release ownership is unverified")
        if int(state.get("MainPID", 0)) > 1 or state.get("ActiveState") not in ("inactive", "failed"):
            raise EngineError("The owned native unit has not settled")
        self._release_proof(profile["unit"], before, state)

    def unload(self, mid):
        # Changed source pins must block new inference, never make an already
        # registered service impossible to stop. This command remains confined
        # to its private, validated unit registration.
        profile = self._registration(mid)
        self._stop_registered_unit(profile)
        try:
            return self.status(mid)
        except (EngineError, OSError, ValueError):
            return {"id": mid, "state": "unloaded", "managed": True,
                    "ownership": "dulche-managed-service", "unit": profile["unit"],
                    "error": "Runtime stopped; source registration needs review before loading"}

    @contextlib.contextmanager
    def _post(self, mid, route, payload, cancel_event=None, timeout=1200):
        profile, cfg = self._profile(mid)
        connection = self._connection(mid, profile, cfg, unit_state(profile["unit"]))
        if connection is None:
            raise EngineError("The registered native endpoint is not ready")
        if cancel_event is not None and cancel_event.is_set():
            raise EngineError("Generation was cancelled")
        conn = http.client.HTTPConnection("127.0.0.1", connection[0], timeout=timeout)
        finished = threading.Event()
        watcher = None
        try:
            conn.connect()
            transport = conn.sock
            def watch():
                while not finished.wait(0.05):
                    if cancel_event.is_set():
                        with contextlib.suppress(OSError):
                            transport.shutdown(socket.SHUT_RDWR)
                        return
            if cancel_event is not None:
                watcher = threading.Thread(target=watch, daemon=True)
                watcher.start()
            conn.request("POST", route, json.dumps(payload).encode(),
                         {"Content-Type": "application/json", "Authorization": "Bearer " + connection[1], "Connection": "close"})
            response = conn.getresponse()
            try:
                if not 200 <= response.status < 300:
                    # The scheduler needs the status to distinguish temporary
                    # capacity failures from permission or validation refusals.
                    # Do not persist a body that may echo private request data.
                    raise EngineHTTPError(response.status, "Native endpoint refused this request")
                yield response
            finally:
                response.close()
        finally:
            finished.set()
            conn.close()
            if watcher is not None:
                watcher.join(timeout=0.2)

    def generate(self, mid, payload, stream=False, cancel_event=None):
        return self._post(mid, "/v1/chat/completions", {**payload, "model": mid, "stream": bool(stream)}, cancel_event)

    def count_prompt(self, mid, messages, options=None):
        if not isinstance(messages, list) or not messages or any(not isinstance(m, dict)
                or m.get("role") not in ("system", "user", "assistant") or not isinstance(m.get("content"), str) for m in messages):
            raise EngineError("Native token admission requires a text message history")
        options = options or {}
        if set(options) - {"reasoning_effort", "chat_template_kwargs"}:
            raise EngineError("Unsupported native count options")
        system = "\n".join(m["content"] for m in messages if m["role"] == "system")
        body = {"model": mid, "messages": [m for m in messages if m["role"] != "system"]}
        if system:
            body["system"] = system
        if options.get("reasoning_effort") == "none":
            body["thinking"] = {"type": "disabled"}
        with self._post(mid, "/v1/messages/count_tokens", body, timeout=30) as response:
            result = json.loads(response.read(16 * 1024 * 1024))
        count = result.get("input_tokens")
        if type(count) is not int or count < 0:
            raise EngineError("The native tokenizer did not return a token count")
        return {"input_tokens": count + 32, "method": "Strata rendered chat with cross-API margin", "margin_tokens": 32}
