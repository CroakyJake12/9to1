"""Guard admission with private-file/process fixtures; no real units or GPUs start."""
import contextlib
import hashlib
import itertools
import json
import tempfile
import time
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

import engines
import managed_guards as guards
import v100_authority
import v100_recover
from engine_profiles import EngineBusy, EngineError, atomic_json


class GuardAdmissionTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.home = Path(self.temp.name) / "home"
        self.home.mkdir(mode=0o700)
        self.directory = self.home / "state/engines"
        self.directory.mkdir(parents=True, mode=0o700)
        self.runtime = self.home / ".local/share/9to1/dulche-bridge/thermal-fixture"
        (self.runtime / "serve").mkdir(parents=True, mode=0o700)
        files = {}
        for name in ("serve/__init__.py", "serve/telemetry.py", "serve/thermal_guard.py"):
            path = self.runtime / name
            path.write_text("# verified fixture; never executed\n")
            path.chmod(0o600)
            files[name] = hashlib.sha256(path.read_bytes()).hexdigest()
        atomic_json(self.directory / "thermal-guard-source.json",
                    {"schema": "dulche-thermal-runtime/v1", "directory": str(self.runtime), "files": files})
        self.guard_name, self.model_unit = "alora-fixture-thermal.service", "alora-fixture.service"
        self.launcher = self.home / "native/launch.py"
        self.launcher.parent.mkdir(mode=0o700)
        self.launcher.write_text("# fixture launcher\n")
        self.launcher.chmod(0o600)
        self.helper = self.launcher.with_name("runtime_guard.py")
        self.helper.write_text("# fixture stop helper\n")
        self.helper.chmod(0o600)
        self.config_path = self.home / "native/thermal.json"
        self.config = {"interval_s": 1.0, "status_file": str(self.home / "native/thermal-status.json"),
                       "log": str(self.home / "native/thermal-events.jsonl"), "devices": [self.rtx_rule()]}
        atomic_json(self.config_path, self.config)
        self.unit_path = self.home / ".config/systemd/user" / self.guard_name
        self.unit_path.parent.mkdir(parents=True, mode=0o700)
        self.unit_path.write_text(
            "[Unit]\nDescription=Fixture independent thermal guard\n\n[Service]\n"
            "Type=simple\nWorkingDirectory=" + str(self.runtime) + "\n"
            "ExecStart=/usr/bin/python3 -B -m serve.thermal_guard --config " + str(self.config_path) + "\n"
            "KillMode=control-group\nRestart=no\nTimeoutStopSec=15\n")
        self.unit_path.chmod(0o600)
        self.uuid = "GPU-6cc11d2c-f0b1-4c95-d8f6-bfc3832655c2"
        entry = {"kind": "strata-rtx-thermal", "unit_sha256": self.digest(self.unit_path),
                 "config": str(self.config_path), "config_sha256": self.digest(self.config_path),
                 "stop_helper_sha256": self.digest(self.helper), "device_uuid": self.uuid}
        self.profile = {"unit": self.model_unit, "launcher": str(self.launcher), "guard_units": [self.guard_name],
                        "guard_admission": {"schema": guards.SCHEMA,
                            "runtime_manifest_sha256": self.digest(self.directory / "thermal-guard-source.json"),
                            "guards": {self.guard_name: entry}}}
        self.states = {self.model_unit: {"LoadState": "loaded", "BindsTo": self.guard_name, "After": self.guard_name},
                       self.guard_name: {"LoadState": "loaded", "FragmentPath": str(self.unit_path),
                                         "DropInPaths": "", "ActiveState": "inactive", "MainPID": "0"}}
        self.proc = self.home / "proc"
        self.proc.mkdir()
        (self.proc / "meminfo").write_text("MemAvailable: 16777216 kB\n")
        self.calls = []
        self.publish_on_start = True
        self.stack = contextlib.ExitStack()
        self.addCleanup(self.stack.close)
        self.stack.enter_context(mock.patch.object(guards.Path, "home", return_value=self.home))
        self.stack.enter_context(mock.patch.object(guards, "PROC_ROOT", self.proc))
        self.unit_probe = self.stack.enter_context(mock.patch.object(guards, "_unit",
                                                                    side_effect=lambda name: dict(self.states[name])))
        self.command = self.stack.enter_context(mock.patch.object(guards.subprocess, "run", side_effect=self.run_command))
        self.owner = guards.ManagedGuardAdmission(self.directory)

    @staticmethod
    def digest(path):
        return hashlib.sha256(Path(path).read_bytes()).hexdigest()

    def rtx_rule(self):
        return {"id": "rtx5080", "kind": "nvml", "index": 0, "thermal_policy_version": "active-cooling-v1",
                "warn_c": 75, "stop_c": 80, "core_grace_s": 10, "core_emergency_c": 85,
                "memory_stop_c": 80, "jump_min_c": 75, "allow_simulated": False,
                "min_host_available_mib": 8192, "stop_url": None,
                "unreadable_timeout_s": 5, "startup_timeout_s": 10,
                **{field: ["/usr/bin/python3", str(self.helper), action]
                   for field, action in (("stop_cmd", "stop"), ("verify_cmd", "verify"), ("kill_cmd", "kill"))}}

    def activate(self, name=None, config_path=None, config=None, *, publish=True, pid=123):
        name, config_path, config = name or self.guard_name, config_path or self.config_path, config or self.config
        group = "/user.slice/user-1000.slice/" + name
        self.states[name].update(ActiveState="active", MainPID=str(pid), InvocationID="1" * 32, ControlGroup=group)
        proc = self.proc / str(pid)
        proc.mkdir(exist_ok=True)
        for filename, target in (("exe", Path("/usr/bin/python3").resolve()), ("cwd", self.runtime)):
            (proc / filename).unlink(missing_ok=True)
            (proc / filename).symlink_to(target)
        (proc / "cmdline").write_bytes(b"/usr/bin/python3\0-B\0-m\0serve.thermal_guard\0--config\0"
                                      + str(config_path).encode() + b"\0")
        (proc / "cgroup").write_text("0::" + group + "\n")
        if publish:
            self.publish(config)

    def publish(self, config=None):
        config = config or self.config
        devices = {}
        for rule in config["devices"]:
            devices[rule["id"]] = {"stopped": False, "telemetry_ok": True,
                "reading_full": {"temp": 25, "temp_mem": 30 if rule["id"] == "v100" else None,
                    "driver_ok": True, "simulated": False, "pci": "0000:01:00.0", "power_limit_active": 165}}
        atomic_json(Path(config["status_file"]), {"ts": time.time(), "halted": False, "devices": devices})

    def run_command(self, argv, **kwargs):
        self.calls.append(argv)
        if argv == ["systemctl", "--user", "start", self.guard_name]:
            self.activate(publish=self.publish_on_start)
            return SimpleNamespace(returncode=0, stdout="", stderr="")
        if argv[:1] == ["nvidia-smi"]:
            return SimpleNamespace(returncode=0, stdout=self.uuid + ", 00000000:01:00.0\n", stderr="")
        self.fail("Unapproved fixture command: " + repr(argv))

    @contextlib.contextmanager
    def expired_deadline(self):
        with mock.patch.object(guards.time, "monotonic", side_effect=itertools.count(0, 21)), \
                mock.patch.object(guards.time, "sleep") as sleep:
            yield
            sleep.assert_not_called()

    @contextlib.contextmanager
    def live_publications(self):
        original = guards._snapshot
        def sample(config):
            self.publish(config)
            return original(config)
        with mock.patch.object(guards, "_snapshot", side_effect=sample):
            yield

    def test_legacy_profile_has_no_automatic_dependency_side_effects(self):
        self.profile.pop("guard_admission")
        self.owner.prepare(self.profile)
        self.unit_probe.assert_not_called()
        self.command.assert_not_called()

    def test_cold_guard_starts_only_pinned_owner_then_proves_live_hardware(self):
        self.owner.prepare(self.profile)
        self.assertEqual(["systemctl", "--user", "start", self.guard_name], self.calls[0])
        self.assertEqual("nvidia-smi", self.calls[1][0])
        self.assertEqual(2, len(self.calls))

    def test_live_guard_is_verified_without_restarting_it(self):
        self.activate()
        with self.live_publications():
            self.owner.prepare(self.profile)
        self.assertEqual([["nvidia-smi", "--query-gpu=uuid,pci.bus_id", "--format=csv,noheader,nounits"]], self.calls)

    def test_changed_source_pin_refuses_before_any_service_action(self):
        for path in (self.config_path, self.helper, self.unit_path,
                     self.runtime / "serve/thermal_guard.py"):
            before = path.read_bytes()
            try:
                path.write_bytes(before + b"\n# changed\n")
                with self.subTest(path=path.name), self.assertRaises((EngineError, RuntimeError)):
                    self.owner.prepare(self.profile)
                self.assertEqual([], self.calls)
            finally:
                path.write_bytes(before)

    def test_group_writable_runtime_remains_refused_before_service_actions(self):
        for name in ("serve/__init__.py", "serve/telemetry.py", "serve/thermal_guard.py"):
            path = self.runtime / name
            try:
                path.chmod(0o660)
                with self.subTest(path=name), self.assertRaisesRegex(RuntimeError, "reviewed installation"):
                    self.owner.prepare(self.profile)
                self.assertEqual([], self.calls)
            finally:
                path.chmod(0o600)

    def test_unreviewed_unit_actions_and_dropins_cannot_be_blessed_by_a_hash_alone(self):
        self.unit_path.write_text(self.unit_path.read_text() + "ExecStartPre=/bin/false\n")
        self.profile["guard_admission"]["guards"][self.guard_name]["unit_sha256"] = self.digest(self.unit_path)
        with self.assertRaisesRegex(EngineError, "unsupported actions"):
            self.owner.prepare(self.profile)
        self.assertEqual([], self.calls)

    def test_unit_dropin_refuses_before_any_service_action(self):
        self.states[self.guard_name]["DropInPaths"] = str(self.home / "unreviewed.conf")
        with self.assertRaisesRegex(EngineError, "unreviewed drop-ins"):
            self.owner.prepare(self.profile)
        self.assertEqual([], self.calls)

    def test_repinning_does_not_allow_disabled_or_simulated_rtx_protection(self):
        for field, value in (("standby_file", "/tmp/standby"), ("allow_simulated", True),
                             ("stop_c", 90), ("unreadable_timeout_s", 100),
                             ("startup_timeout_s", 100), ("min_host_available_mib", 0)):
            config = json.loads(json.dumps(self.config))
            config["devices"][0][field] = value
            atomic_json(self.config_path, config)
            self.profile["guard_admission"]["guards"][self.guard_name]["config_sha256"] = self.digest(self.config_path)
            with self.subTest(field=field), self.assertRaisesRegex(EngineError, "thermal or memory protection"):
                self.owner.prepare(self.profile)
            self.assertEqual([], self.calls)

    def test_all_guard_dependencies_and_lifetime_bindings_are_required(self):
        self.states[self.model_unit]["BindsTo"] = ""
        with self.assertRaisesRegex(EngineError, "bind its lifetime"):
            self.owner.prepare(self.profile)
        self.assertEqual([], self.calls)
        self.states[self.model_unit]["BindsTo"] = self.guard_name
        self.profile["guard_units"].append("dulche-unregistered.service")
        with self.assertRaisesRegex(EngineError, "every registered dependency"):
            self.owner.prepare(self.profile)
        self.assertEqual([], self.calls)

    def test_previous_invocation_telemetry_cannot_admit_a_new_guard(self):
        self.publish()
        self.publish_on_start = False
        with self.expired_deadline(), self.assertRaisesRegex(EngineBusy, "own fresh telemetry"):
            self.owner.prepare(self.profile)
        self.assertEqual([["systemctl", "--user", "start", self.guard_name]], self.calls)

    def test_new_already_active_invocation_cannot_inherit_previous_process_telemetry(self):
        self.activate(pid=123)
        previous = Path(self.config["status_file"]).read_bytes()
        self.activate(pid=124, publish=False)
        self.states[self.guard_name]["InvocationID"] = "2" * 32
        with self.expired_deadline(), self.assertRaisesRegex(EngineBusy, "own fresh telemetry"):
            self.owner.prepare(self.profile)
        self.assertEqual(previous, Path(self.config["status_file"]).read_bytes())
        self.assertEqual([], self.calls)

    def test_process_replacement_during_hardware_proof_requires_a_new_admission(self):
        self.activate(pid=123)
        original = self.run_command
        def replaced(argv, **kwargs):
            result = original(argv, **kwargs)
            if argv[:1] == ["nvidia-smi"]:
                self.activate(pid=124, publish=False)
                self.states[self.guard_name]["InvocationID"] = "2" * 32
            return result
        self.command.side_effect = replaced
        with self.live_publications(), self.expired_deadline(), \
                self.assertRaisesRegex(EngineError, "invocation changed"):
            self.owner.prepare(self.profile)
        self.assertFalse(any(argv[:3] == ["systemctl", "--user", "start"] for argv in self.calls))

    def test_unhealthy_telemetry_never_restarts_or_bypasses_an_active_guard(self):
        self.activate()
        path = Path(self.config["status_file"])
        for change in ("stale", "future", "halted", "stopped", "simulated", "driver", "hot", "malformed"):
            self.publish()
            state = json.loads(path.read_text())
            row = state["devices"]["rtx5080"]
            if change == "stale": state["ts"] -= 10
            elif change == "future": state["ts"] += 10
            elif change == "halted": state["halted"] = True
            elif change == "stopped": row["stopped"] = True
            elif change == "simulated": row["reading_full"]["simulated"] = True
            elif change == "driver": row["reading_full"]["driver_ok"] = False
            elif change == "hot": row["reading_full"]["temp"] = 80
            else: state["devices"] = []
            atomic_json(path, state)
            with self.subTest(change=change), self.expired_deadline(), self.assertRaises(EngineBusy):
                self.owner.prepare(self.profile)
            self.assertEqual([], self.calls)

    def test_foreign_guard_process_is_not_claimed_or_restarted(self):
        self.activate()
        (self.proc / "123/cmdline").write_bytes(b"/usr/bin/python3\0foreign.py\0")
        with self.expired_deadline(), self.assertRaisesRegex(EngineError, "differs from its pinned runtime"):
            self.owner.prepare(self.profile)
        self.assertEqual([], self.calls)

    def test_exact_gpu_and_host_memory_reserve_remain_mandatory(self):
        self.activate()
        self.profile["guard_admission"]["guards"][self.guard_name]["device_uuid"] = "GPU-00000000-0000-0000-0000-000000000000"
        with self.live_publications(), self.expired_deadline(), self.assertRaisesRegex(EngineError, "physical GPU"):
            self.owner.prepare(self.profile)
        self.profile["guard_admission"]["guards"][self.guard_name]["device_uuid"] = self.uuid
        (self.proc / "meminfo").write_text("MemAvailable: 1024 kB\n")
        with self.live_publications(), self.expired_deadline(), self.assertRaisesRegex(EngineBusy, "host-memory reserve"):
            self.owner.prepare(self.profile)

    def add_v100(self):
        name = v100_recover.GUARD_UNIT
        status = self.home / "v100-status.json"
        self.stack.enter_context(mock.patch.object(v100_recover, "GUARD", status))
        standby = self.home / "v100-standby"
        self.stack.enter_context(mock.patch.object(v100_recover, "STANDBY", standby))
        rules = [self.rtx_rule(), {"id": "v100", "kind": "remote", "host": "127.0.0.1", "port": 19109,
            "thermal_policy_version": "active-cooling-v1", "warn_c": 75, "stop_c": 80, "core_grace_s": 10,
            "core_emergency_c": 82, "memory_stop_c": 68, "jump_min_c": 75, "allow_simulated": False,
            "power_limit_w": 165, "rise_min_c": 75, "jump_c": 10, "rise_c_per_min": 15,
            "telemetry_timeout_s": 15, "unreadable_timeout_s": 5, "stop_url": None,
            "startup_timeout_s": 20, "standby_file": str(standby)}]
        for row in rules:
            helper = Path(guards.__file__).with_name("native_guard.py" if row["id"] == "rtx5080" else "pooled_guard.py")
            for field, action in (("stop_cmd", "stop"), ("verify_cmd", "verify"), ("kill_cmd", "kill")):
                row[field] = ["/usr/bin/python3", str(helper), action]
        config = {"interval_s": 1, "status_file": str(status),
                  "log": str(status.parent / "thermal_events.jsonl"), "devices": rules}
        path = self.directory / "v100-guard.json"
        atomic_json(path, config)
        self.profile["guard_units"].append(name)  # Preparation must still order the shared guard first.
        self.profile["guard_admission"]["guards"][name] = {"kind": "dulche-v100-thermal",
                                                           "policy_sha256": guards.policy_digest(config)}
        self.states[self.model_unit].update(BindsTo=" ".join(self.profile["guard_units"]),
                                           After=" ".join(self.profile["guard_units"]))
        self.states[name] = {"LoadState": "not-found", "ActiveState": "inactive", "MainPID": "0"}
        return name, path, config

    def test_absent_per_boot_authority_cannot_start_guard_guest_or_worker(self):
        self.add_v100()
        authority = self.stack.enter_context(mock.patch.object(v100_authority, "SOCKET"))
        authority.is_socket.return_value = False
        with mock.patch.object(v100_recover, "up") as up, \
                self.assertRaisesRegex(EngineError, "per-boot operating-system authority"):
            self.owner.prepare(self.profile)
        up.assert_not_called()
        self.assertEqual([], self.calls)

    def test_v100_reservation_preserves_both_existing_owners_without_starting(self):
        import pooled_runtime
        self.add_v100()
        authority = self.stack.enter_context(mock.patch.object(v100_authority, "SOCKET"))
        authority.is_socket.return_value = True
        with mock.patch.object(v100_recover, "up") as up, \
                mock.patch.object(pooled_runtime, "assert_devices_available", side_effect=RuntimeError("reserved")), \
                self.assertRaisesRegex(EngineBusy, "reserved"):
            self.owner.prepare(self.profile)
        up.assert_not_called()
        self.assertEqual([], self.calls)

    def test_all_guard_pins_are_checked_before_starting_the_first_dependency(self):
        self.add_v100()
        self.config_path.write_text(self.config_path.read_text() + " ")
        with mock.patch.object(v100_recover, "up") as up, self.assertRaisesRegex(EngineError, "source changed"):
            self.owner.prepare(self.profile)
        up.assert_not_called()
        self.assertEqual([], self.calls)

    def test_repinning_cannot_redirect_v100_telemetry_or_operator_standby(self):
        name, path, original = self.add_v100()
        for field, value in (("host", "192.0.2.1"), ("port", 1234), ("standby_file", "/tmp/other")):
            config = json.loads(json.dumps(original))
            config["devices"][1][field] = value
            atomic_json(path, config)
            self.profile["guard_admission"]["guards"][name]["policy_sha256"] = guards.policy_digest(config)
            with self.subTest(field=field), mock.patch.object(v100_recover, "up") as up, \
                    self.assertRaisesRegex(EngineError, "telemetry, standby or memory policy changed"):
                self.owner.prepare(self.profile)
            up.assert_not_called()
            self.assertEqual([], self.calls)

    def test_v100_dependency_reuses_guarded_transport_without_loading_a_worker(self):
        import pooled_runtime
        name, path, config = self.add_v100()
        authority = self.stack.enter_context(mock.patch.object(v100_authority, "SOCKET"))
        authority.is_socket.return_value = True
        order = []
        def up(directory, *, start_worker):
            self.assertEqual(self.directory, directory)
            self.assertIs(start_worker, False)
            order.append("v100")
            self.activate(name, path, config, pid=124)
        with mock.patch.object(v100_recover, "up", side_effect=up) as start, \
                mock.patch.object(v100_recover, "guarded", return_value=True), \
                mock.patch.object(v100_recover, "safe_sensor", return_value={}), \
                mock.patch.object(v100_recover, "owned_vm", return_value=True), \
                mock.patch.object(pooled_runtime, "assert_devices_available") as admission:
            self.owner.prepare(self.profile)
        admission.assert_called_once_with(("v100",))
        start.assert_called_once_with(self.directory, start_worker=False)
        self.assertEqual(["v100"], order)
        self.assertEqual(["systemctl", "--user", "start", self.guard_name], self.calls[0])

    def test_manager_retains_physical_lifecycle_admission_through_guards_and_load(self):
        manager = engines.EngineManager(self.home / "manager-state")
        managed = mock.Mock()
        managed.handles.return_value = True
        managed.status.return_value = {"state": "unloaded"}
        managed.spec.return_value = {"id": "fixture", "gpu": "RTX 5080"}
        events, held = [], []
        @contextlib.contextmanager
        def custody(physical=False):
            self.assertIs(physical, True)
            held.append(True)
            yield
            held.pop()
        def record(name):
            def call(*args):
                self.assertTrue(held)
                events.append(name)
                return {"state": "loaded"}
            return call
        managed.prepare_guards.side_effect = record("guards")
        managed.load.side_effect = record("load")
        with mock.patch.object(manager, "_managed_serving", return_value=managed), \
                mock.patch.object(manager, "_change", side_effect=custody), \
                mock.patch.object(manager, "_admit_devices", side_effect=record("admission")):
            self.assertEqual("loaded", manager.load("fixture")["state"])
        self.assertEqual(["admission", "guards", "load"], events)


if __name__ == "__main__":
    unittest.main()
