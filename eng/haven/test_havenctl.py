"""Lifecycle acceptance tests using disposable releases and a local Unix API.

No real systemd instance, installed application, GPU, model or user state is
changed. Unit source bytes come from the owning checked-in Dulche templates.
"""

import copy
import errno
import fcntl
import hashlib
import http.server
import io
import json
import os
from pathlib import Path
import socket
import socketserver
import stat
import struct
import subprocess
import tempfile
import threading
import time
import unittest
from unittest import mock

import havenctl as h


SERVICE_SOURCE = Path(__file__).resolve().parents[1] / "dulche/service"


def status_body():
    return {"version": 1, "service": "Dulche", "instance_id": "instance-original",
            "phase": "ready", "accepting": True, "stop_all": True, "policy": "never",
            "models": [{"id": "local-test", "name": "Local model", "state": "suspended",
                        "manual_suspended": True, "pressure_suspended": False}],
            "agents": [], "resources": {"sample_at": 1000, "total_ram_mib": 98304,
                                        "available_ram_mib": 70000, "cpu_busy_pct": 2.5}}


class FakeManager:
    """Minimal systemd state machine: commands alter only this test fixture."""

    def __init__(self, paths, release, events):
        self.paths, self.release, self.events = paths, release, events
        self.linger = "yes"
        self.failures = {}
        self.stop_settles = True
        self.states = {}
        for name in (*h.UNITS, h.TARGET):
            target = name == h.TARGET
            active = name in h.BACKEND
            self.states[name] = {
                "Id": name, "LoadState": "not-found" if target else "loaded",
                "ActiveState": "active" if active else "inactive", "SubState": "running" if active else "dead",
                "UnitFileState": "" if target else "disabled" if name.endswith(".socket") else "static",
                "FragmentPath": "" if target else str(release / name), "DropInPaths": "",
                "NeedDaemonReload": "no", "MainPID": "222" if name == h.BACKEND[1] else "0",
                "NRestarts": "0", "Result": "success"}

    def action(self, argv):
        return next((item for item in argv[1:] if item in {
            "show", "show-user", "daemon-reload", "enable", "disable", "start", "stop"}), None)

    def __call__(self, argv, timeout=5):
        argv = list(argv)
        self.events.append(("manager", tuple(argv)))
        action = self.action(argv)
        failure = self.failures.get(action)
        if failure:
            if callable(failure):
                return failure(argv)
            if isinstance(failure, BaseException):
                raise failure
            return subprocess.CompletedProcess(argv, failure, "", "private-manager-diagnostic")
        if action == "show-user":
            return subprocess.CompletedProcess(argv, 0, self.linger + "\n", "")
        if action == "show":
            output = "\n\n".join("\n".join(f"{key}={row.get(key, '')}" for key in h.PROPERTIES)
                                     for row in self.states.values()) + "\n"
            return subprocess.CompletedProcess(argv, 0, output, "")
        if action == "daemon-reload":
            if (self.paths.units / h.TARGET).is_file():
                self.states[h.TARGET].update(LoadState="loaded", FragmentPath=str(self.paths.units / h.TARGET),
                                             UnitFileState=self.states[h.TARGET]["UnitFileState"] or "disabled",
                                             NeedDaemonReload="no")
        elif action in ("enable", "disable"):
            self.states[h.TARGET]["UnitFileState"] = "enabled" if action == "enable" else "disabled"
            wants = self.paths.units / "default.target.wants"
            wants.mkdir(exist_ok=True)
            link = wants / h.TARGET
            if action == "enable":
                if not link.is_symlink():
                    link.symlink_to(self.paths.units / h.TARGET)
            else:
                link.unlink(missing_ok=True)
        elif action in ("start", "stop"):
            for name in argv[argv.index(action) + 1:]:
                if name in self.states:
                    self.states[name]["ActiveState"] = ("active" if action == "start" else
                                                       "inactive" if self.stop_settles else "deactivating")
        else:
            raise AssertionError(f"Unapproved manager command in test: {argv}")
        return subprocess.CompletedProcess(argv, 0, "", "")

    def mutations(self):
        return [argv for kind, argv in self.events if kind == "manager" and self.action(argv) not in ("show", "show-user")]


class FakeOwner:
    def __init__(self, events):
        self.events = events
        self.status = status_body()
        self.gets = 0
        self.get_hook = None
        self.prepare_code = 200
        self.prepare_receipt = {"phase": "upgrading", "models_preserved": True}
        self.after_prepare = None

    def __call__(self, paths, method, route, timeout=3):
        self.events.append(("api", (method, route)))
        if method == "GET" and route == "/v1/status":
            self.gets += 1
            if self.get_hook:
                result = self.get_hook(self.gets)
                if result is not None:
                    return result
            return 200, copy.deepcopy(self.status)
        if route == "/v1/service/prepare-upgrade":
            if self.prepare_code == 200:
                self.status.update(phase="upgrading", accepting=False)
            if self.after_prepare:
                self.after_prepare()
            return self.prepare_code, copy.deepcopy(self.prepare_receipt)
        if route == "/v1/service/cancel-upgrade":
            self.status.update(phase="ready", accepting=True)
            return 200, {"phase": "ready"}
        raise AssertionError(f"Unapproved API mutation: {method} {route}")

    def calls(self):
        return [args for kind, args in self.events if kind == "api"]


class InstallationTestCase(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="haven-test-")
        self.addCleanup(self.temp.cleanup)
        root = Path(self.temp.name)
        self.paths = h.Paths(root / "owner", root / "runtime", os.getuid())
        for path in (self.paths.home, self.paths.runtime, self.paths.base, self.paths.base / "releases", self.paths.units):
            path.mkdir(mode=0o700, parents=True, exist_ok=True)
            path.chmod(0o700)
        self.sources = {name: (SERVICE_SOURCE / name).read_bytes() for name in h.UNITS}
        # Inspection must treat release code as bytes; executing this is a test failure.
        self.sources.update({"daemon.py": b"raise RuntimeError('installed code executed')\n",
                             "openai_gateway.py": b"raise RuntimeError('installed code executed')\n"})
        self.install_sources()
        self.events = []
        self.manager = FakeManager(self.paths, self.release, self.events)
        self.owner = FakeOwner(self.events)

    def install_sources(self):
        manifest = {name: hashlib.sha256(raw).hexdigest() for name, raw in self.sources.items()}
        revision = hashlib.sha256(json.dumps(manifest, sort_keys=True).encode()).hexdigest()
        destination = self.paths.base / "releases" / revision
        if not destination.exists():
            destination.mkdir(mode=0o700)
            for name, raw in self.sources.items():
                path = destination / name
                path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
                path.write_bytes(raw)
                path.chmod(0o400)
            (destination / "manifest.json").write_text(json.dumps(manifest, indent=2))
            (destination / "manifest.json").chmod(0o400)
            for path in destination.rglob("*"):
                if path.is_dir():
                    path.chmod(0o500)
            destination.chmod(0o500)
        current = self.paths.base / "current"
        current.unlink(missing_ok=True)
        current.symlink_to(destination)
        for name in h.UNITS:
            unit = self.paths.units / name
            unit.unlink(missing_ok=True)
            unit.symlink_to(current / name)
        self.release = destination

    def managed_target(self, *, gateway=False, enabled=False):
        path = self.paths.units / h.TARGET
        path.write_bytes(h.target_content(gateway))
        path.chmod(0o600)
        self.manager.states[h.TARGET].update(LoadState="loaded", FragmentPath=str(path),
                                             UnitFileState="enabled" if enabled else "disabled")
        wants = self.paths.units / "default.target.wants"
        wants.mkdir(exist_ok=True)
        link = wants / h.TARGET
        link.unlink(missing_ok=True)
        if enabled:
            link.symlink_to(path)

    def replace_file(self, path, content):
        path.chmod(0o600)
        path.write_bytes(content)
        path.chmod(0o400)

    def assert_no_mutation(self):
        self.assertEqual([], self.manager.mutations())
        self.assertFalse(any(method == "POST" for method, route in self.owner.calls()))

    def assert_error(self, code, function, *args, **kwargs):
        with self.assertRaises(h.HavenError) as raised:
            function(*args, **kwargs)
        self.assertEqual(code, raised.exception.code)
        return raised.exception


class InspectTests(InstallationTestCase):
    def test_inspect_has_no_write_activation_or_installed_code_execution(self):
        before = sorted(str(path.relative_to(self.paths.home)) for path in self.paths.home.rglob("*"))
        result = h.inspect(self.paths, self.manager, self.owner, now=1001)
        after = sorted(str(path.relative_to(self.paths.home)) for path in self.paths.home.rglob("*"))
        self.assertEqual(before, after)
        self.assertFalse((self.paths.base / "install.lock").exists())
        self.assertTrue(result["backend_ready"])
        self.assertTrue(result["read_only"])
        self.assert_no_mutation()

    def test_observation_timestamp_is_captured_after_api_collection(self):
        clock = {"now": 990}

        def observed_during_get(count):
            self.owner.status["resources"]["sample_at"] = 1000
            clock["now"] = 1001

        self.owner.get_hook = observed_during_get
        with mock.patch.object(h.time, "time", side_effect=lambda: clock["now"]):
            result = h.inspect(self.paths, self.manager, self.owner)
        self.assertEqual(1001, result["observed_at"])
        self.assertEqual("fresh", result["telemetry"]["freshness"]["state"])

    def test_dormant_backend_is_not_socket_activated_by_a_status_probe(self):
        self.manager.states[h.BACKEND[1]]["ActiveState"] = "inactive"
        result = h.inspect(self.paths, self.manager, self.owner, now=1001)
        self.assertEqual([], self.owner.calls())
        self.assertIn("backend_not_running", result["issues"])
        self.assertFalse(result["backend_ready"])
        self.assert_no_mutation()

    def test_active_services_enabled_startup_and_before_login_are_distinct(self):
        self.managed_target(enabled=True)
        self.manager.linger = "no"
        result = h.inspect(self.paths, self.manager, self.owner, now=1001)
        self.assertTrue(result["backend_ready"])
        self.assertTrue(result["startup"]["enabled"])
        self.assertFalse(result["startup"]["before_login_configured"])
        self.assertFalse(result["startup"]["cold_boot_verified"])
        self.assertIn("before_login_unverified", result["issues"])
        self.manager.linger = "yes"
        result = h.inspect(self.paths, self.manager, self.owner, now=1001)
        self.assertTrue(result["startup"]["before_login_configured"])
        self.assertFalse(result["startup"]["cold_boot_verified"])

    def test_manager_enabled_without_default_target_link_is_not_persistent_startup(self):
        self.managed_target(enabled=True)
        (self.paths.units / "default.target.wants" / h.TARGET).unlink()
        result = h.inspect(self.paths, self.manager, self.owner, now=1001)
        self.assertTrue(result["backend_ready"])
        self.assertFalse(result["startup"]["enabled"])
        self.assertFalse(result["startup"]["before_login_configured"])
        self.assertEqual("missing", result["startup"]["default_target_link"])
        self.assertIn("startup_enablement_link_unverified", result["issues"])
        self.assert_no_mutation()

    def test_malformed_default_target_links_are_reported_without_mutation(self):
        self.managed_target(enabled=True)
        link = self.paths.units / "default.target.wants" / h.TARGET
        for kind in ("dangling", "cyclic", "regular"):
            with self.subTest(kind=kind):
                link.unlink()
                if kind == "regular":
                    link.write_text("foreign")
                else:
                    link.symlink_to(link.name if kind == "cyclic" else "absent")
                result = h.inspect(self.paths, self.manager, self.owner, now=1001)
                self.assertTrue(result["backend_ready"])
                self.assertFalse(result["startup"]["before_login_configured"])
                self.assertEqual("drift", result["startup"]["default_target_link"])
                self.assertIn("startup_enablement_link_unverified", result["issues"])
                self.assert_no_mutation()

    def test_selected_gateway_override_does_not_qualify_before_login(self):
        self.managed_target(gateway=True, enabled=True)
        self.manager.states[h.GATEWAY[0]]["DropInPaths"] = "/unexpected/override.conf"
        result = h.inspect(self.paths, self.manager, self.owner, now=1001)
        self.assertTrue(result["backend_ready"])
        self.assertTrue(result["startup"]["enabled"])
        self.assertFalse(result["startup"]["before_login_configured"])
        self.assertFalse(result["startup"]["dependency_units_verified"])
        self.assertIn("startup_gateway_effective_unverified", result["issues"])
        self.assert_no_mutation()

    def test_unselected_gateway_override_does_not_disqualify_backend_startup(self):
        self.managed_target(enabled=True)
        self.manager.states[h.GATEWAY[0]]["DropInPaths"] = "/unexpected/override.conf"
        result = h.inspect(self.paths, self.manager, self.owner, now=1001)
        self.assertTrue(result["backend_ready"])
        self.assertTrue(result["startup"]["before_login_configured"])
        self.assertTrue(result["startup"]["dependency_units_verified"])
        self.assert_no_mutation()

    def test_enabled_socket_link_drift_is_scoped_to_selected_dependencies(self):
        wants = self.paths.units / "sockets.target.wants"
        wants.mkdir()
        (wants / h.GATEWAY[0]).symlink_to(wants / "absent-old-release")
        self.managed_target(gateway=True, enabled=True)
        result = h.inspect(self.paths, self.manager, self.owner, now=1001)
        self.assertTrue(result["backend_ready"])
        self.assertFalse(result["startup"]["before_login_configured"])
        self.assertIn(h.GATEWAY[0], result["startup"]["socket_link_drift"])
        self.managed_target(gateway=False, enabled=True)
        result = h.inspect(self.paths, self.manager, self.owner, now=1001)
        self.assertTrue(result["startup"]["before_login_configured"])
        self.assertTrue(result["startup"]["dependency_units_verified"])
        self.assertIn(h.GATEWAY[0], result["startup"]["socket_link_drift"])
        self.assert_no_mutation()

    def test_cyclic_backend_socket_link_reports_drift_without_crashing(self):
        wants = self.paths.units / "sockets.target.wants"
        wants.mkdir()
        link = wants / h.BACKEND[0]
        link.symlink_to(link.name)
        self.managed_target(enabled=True)
        result = h.inspect(self.paths, self.manager, self.owner, now=1001)
        self.assertTrue(result["backend_ready"])
        self.assertFalse(result["startup"]["before_login_configured"])
        self.assertIn(h.BACKEND[0], result["startup"]["socket_link_drift"])
        self.assert_no_mutation()

    def test_regular_backend_socket_enablement_entry_requires_review(self):
        wants = self.paths.units / "sockets.target.wants"
        wants.mkdir()
        (wants / h.BACKEND[0]).write_text("not a managed symlink")
        self.managed_target(enabled=True)
        result = h.inspect(self.paths, self.manager, self.owner, now=1001)
        self.assertTrue(result["backend_ready"])
        self.assertFalse(result["startup"]["before_login_configured"])
        self.assertIn(h.BACKEND[0], result["startup"]["socket_link_drift"])
        self.assert_no_mutation()

    def test_healthy_telemetry_and_error_bodies_remain_separate(self):
        self.managed_target(enabled=True)
        secret = "do-not-export-this-credential"
        self.owner.status.update(service_error=secret, api_key=secret)
        self.owner.status["models"][0].update(path=secret, error=secret)
        self.owner.status["agents"] = [{"model": "local-test", "state": "completed", "objective": secret}]
        result = h.inspect(self.paths, self.manager, self.owner, now=1001)
        self.assertEqual([], result["issues"])
        self.assertEqual("fresh", result["telemetry"]["freshness"]["state"])
        self.assertTrue(result["telemetry"]["service"]["stop_all"])
        self.assertNotIn(secret, json.dumps(result))

    def test_stale_sample_is_not_mistaken_for_an_unavailable_service(self):
        self.managed_target(enabled=True)
        result = h.inspect(self.paths, self.manager, self.owner, now=1020)
        self.assertTrue(result["backend_ready"])
        self.assertEqual("stale", result["telemetry"]["freshness"]["state"])
        self.assertIn("telemetry_not_fresh", result["issues"])

    def test_release_failure_prevents_api_probe_and_reports_no_private_exception_text(self):
        self.replace_file(self.release / "daemon.py", b"sensitive-source-change")
        result = h.inspect(self.paths, self.manager, self.owner, now=1001)
        self.assertFalse(result["release"]["verified"])
        self.assertIn("release_content", result["issues"])
        self.assertEqual([], self.owner.calls())
        self.assertNotIn("sensitive-source-change", json.dumps(result))


class ReleaseAndUnitTests(InstallationTestCase):
    def test_missing_executed_entrypoint_is_refused_even_with_valid_revision_digest(self):
        del self.sources["daemon.py"]
        self.install_sources()
        self.assert_error("manifest_invalid", h.verify_release, self.paths)

    def test_changed_manifest_digest_is_refused(self):
        manifest = json.loads((self.release / "manifest.json").read_text())
        manifest["daemon.py"] = "0" * 64
        self.replace_file(self.release / "manifest.json", json.dumps(manifest).encode())
        self.assert_error("manifest_digest", h.verify_release, self.paths)

    def test_changed_source_hash_is_refused(self):
        self.replace_file(self.release / "daemon.py", b"changed\n")
        self.assert_error("release_content", h.verify_release, self.paths)

    def test_source_and_revision_symlinks_are_refused(self):
        source = self.release / "daemon.py"
        self.release.chmod(0o700)
        source.unlink()
        source.symlink_to(self.release / "openai_gateway.py")
        self.release.chmod(0o500)
        with self.assertRaises((h.HavenError, OSError)):
            h.verify_release(self.paths)
        self.release.chmod(0o700)
        source.unlink()
        source.write_bytes(self.sources["daemon.py"])
        source.chmod(0o400)
        self.release.chmod(0o500)
        original = self.release
        moved = original.with_name("elsewhere")
        original.rename(moved)
        original.symlink_to(moved)
        with self.assertRaises((h.HavenError, OSError)):
            h.verify_release(self.paths)

    def test_writable_release_or_source_is_refused(self):
        for target in (self.release, self.release / "daemon.py"):
            with self.subTest(target=target.name):
                previous = stat.S_IMODE(target.stat().st_mode)
                target.chmod(previous | 0o200)
                with self.assertRaises(h.HavenError):
                    h.verify_release(self.paths)
                target.chmod(previous)

    def test_foreign_unit_link_is_refused_before_manager_mutation(self):
        link = self.paths.units / h.BACKEND[1]
        link.unlink()
        link.symlink_to(self.release / h.BACKEND[1])
        self.assert_error("unit_link_changed", h.enable_startup, self.paths, self.manager)
        self.assertEqual([], self.manager.mutations())
        self.assertFalse((self.paths.units / h.TARGET).exists())

    def test_masked_overridden_and_pending_reload_units_are_refused(self):
        row = self.manager.states[h.BACKEND[1]]
        original = row.copy()
        for change in ({"LoadState": "masked", "FragmentPath": "/dev/null"},
                       {"DropInPaths": "/unrelated/override.conf"}, {"NeedDaemonReload": "yes"}):
            with self.subTest(change=change):
                row.update(original)
                row.update(change)
                self.assert_error("effective_unit_changed", h.enable_startup, self.paths, self.manager)
                self.assertEqual([], self.manager.mutations())
                self.assertFalse((self.paths.units / h.TARGET).exists())

    def test_public_gateway_bind_is_rejected_even_with_a_valid_manifest(self):
        self.sources[h.GATEWAY[0]] = self.sources[h.GATEWAY[0]].replace(b"127.0.0.1:18740", b"0.0.0.0:18740")
        self.install_sources()
        self.assert_error("unit_contract_changed", h.verify_release, self.paths)

    def test_extra_exec_or_environment_directives_are_not_accepted(self):
        original = self.sources[h.BACKEND[1]]
        for directive in (b"ExecStartPost=/bin/anything\n", b"Environment=LD_PRELOAD=/private/path\n"):
            with self.subTest(directive=directive):
                self.sources[h.BACKEND[1]] = original + directive
                self.install_sources()
                self.assert_error("unit_contract_changed", h.verify_release, self.paths)


class StartupTests(InstallationTestCase):
    def test_plan_has_no_filesystem_or_service_mutations(self):
        plan = h.plan_startup(self.paths, self.manager)
        self.assertFalse(plan["starts_services"])
        self.assertFalse(plan["changes_model_policy"])
        self.assertFalse((self.paths.units / h.TARGET).exists())
        self.assertFalse((self.paths.base / "install.lock").exists())
        self.assert_no_mutation()

    def test_enable_installs_and_enables_target_without_starting_or_resetting_services(self):
        initial = {name: row["ActiveState"] for name, row in self.manager.states.items()}
        result = h.enable_startup(self.paths, self.manager)
        self.assertTrue(result["enabled"])
        self.assertFalse(result["started_services"])
        self.assertEqual(h.target_content(False), (self.paths.units / h.TARGET).read_bytes())
        self.assertEqual(["daemon-reload", "enable"], [self.manager.action(a) for a in self.manager.mutations()])
        self.assertEqual(initial, {name: row["ActiveState"] for name, row in self.manager.states.items()})
        self.assertEqual([], self.owner.calls())

    def test_repeat_enable_preserves_existing_gateway_opt_in(self):
        h.enable_startup(self.paths, self.manager, gateway=True)
        second = h.enable_startup(self.paths, self.manager)
        self.assertTrue(second["gateway"])
        self.assertEqual(h.target_content(True), (self.paths.units / h.TARGET).read_bytes())
        self.assertTrue(all(self.manager.action(a) in ("daemon-reload", "enable") for a in self.manager.mutations()))

    def test_foreign_target_content_and_manager_target_are_preserved(self):
        path = self.paths.units / h.TARGET
        path.write_text("[Unit]\nDescription=Someone else's target\n")
        self.assert_error("foreign_startup_target", h.enable_startup, self.paths, self.manager)
        self.assertEqual("[Unit]\nDescription=Someone else's target\n", path.read_text())
        self.assertEqual([], self.manager.mutations())
        path.unlink()
        self.manager.states[h.TARGET].update(LoadState="loaded", FragmentPath="/etc/systemd/user/9to1-haven.target")
        self.assert_error("foreign_startup_target", h.enable_startup, self.paths, self.manager)
        self.assertEqual([], self.manager.mutations())

    def test_existing_target_override_fails_before_enable(self):
        self.managed_target()
        self.manager.states[h.TARGET]["DropInPaths"] = "/elsewhere/dropin.conf"
        self.assert_error("effective_target_changed", h.enable_startup, self.paths, self.manager)
        self.assertEqual([], self.manager.mutations())

    def test_target_enablement_must_be_read_back(self):
        self.manager.failures["enable"] = lambda argv: subprocess.CompletedProcess(argv, 0, "", "")
        self.assert_error("enablement_unverified", h.enable_startup, self.paths, self.manager)
        self.assertFalse(any(self.manager.action(a) == "start" for a in self.manager.mutations()))

    def test_enable_rejects_manager_only_confirmation(self):
        def fake_enable(argv):
            self.manager.states[h.TARGET]["UnitFileState"] = "enabled"
            return subprocess.CompletedProcess(argv, 0, "", "")
        self.manager.failures["enable"] = fake_enable
        self.assert_error("enablement_unverified", h.enable_startup, self.paths, self.manager)

    def test_foreign_default_target_link_is_preserved_before_enable_or_disable(self):
        self.managed_target(enabled=True)
        link = self.paths.units / "default.target.wants" / h.TARGET
        link.unlink()
        link.write_text("foreign")
        for operation in (h.enable_startup, h.disable_startup):
            self.assert_error("startup_enablement_link_drift", operation, self.paths, self.manager)
        self.assertEqual("foreign", link.read_text())
        self.assertEqual([], self.manager.mutations())

    def test_disable_requires_link_removal_as_well_as_manager_state(self):
        self.managed_target(enabled=True)
        def fake_disable(argv):
            self.manager.states[h.TARGET]["UnitFileState"] = "disabled"
            return subprocess.CompletedProcess(argv, 0, "", "")
        self.manager.failures["disable"] = fake_disable
        self.assert_error("disablement_unverified", h.disable_startup, self.paths, self.manager)
        self.assertTrue((self.paths.units / "default.target.wants" / h.TARGET).is_symlink())

    def test_disable_does_not_stop_services_or_remove_managed_configuration(self):
        self.managed_target(gateway=True, enabled=True)
        result = h.disable_startup(self.paths, self.manager)
        self.assertTrue(result["changed"])
        self.assertFalse(result["stopped_services"])
        self.assertTrue((self.paths.units / h.TARGET).exists())
        self.assertEqual("active", self.manager.states[h.BACKEND[1]]["ActiveState"])
        self.assertEqual(["disable"], [self.manager.action(a) for a in self.manager.mutations()])

    def test_disable_absent_target_is_a_noop(self):
        result = h.disable_startup(self.paths, self.manager)
        self.assertFalse(result["changed"])
        self.assertEqual([], self.manager.mutations())

    def test_disable_refuses_an_overridden_effective_target(self):
        self.managed_target(enabled=True)
        self.manager.states[h.TARGET]["DropInPaths"] = "/elsewhere/dropin.conf"
        self.assert_error("effective_target_changed", h.disable_startup, self.paths, self.manager)
        self.assertEqual([], self.manager.mutations())

    def test_shared_install_lock_contention_blocks_lifecycle_without_waiting(self):
        with (self.paths.base / "install.lock").open("a") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            self.assert_error("lifecycle_busy", h.enable_startup, self.paths, self.manager)
        self.assertEqual([], self.manager.mutations())

    def test_existing_deployer_lock_umask_is_supported_without_replacing_or_chmod(self):
        lock = self.paths.base / "install.lock"
        lock.write_text("retained inode")
        lock.chmod(0o664)
        before = lock.stat()
        with h.lifecycle_lock(self.paths):
            self.assertEqual("retained inode", lock.read_text())
        after = lock.stat()
        self.assertEqual(before.st_ino, after.st_ino)
        self.assertEqual(0o664, stat.S_IMODE(after.st_mode))

    def test_lock_with_external_hardlink_is_refused(self):
        lock = self.paths.base / "install.lock"
        lock.touch(mode=0o600)
        os.link(lock, self.paths.home / "outside-lock-alias")
        self.assert_error("unsafe_lock", h.enable_startup, self.paths, self.manager)
        self.assertEqual([], self.manager.mutations())

    def test_shared_lock_requires_private_owner_parent(self):
        self.paths.base.chmod(0o755)
        self.assert_error("unsafe_directory", h.enable_startup, self.paths, self.manager)
        self.assertEqual([], self.manager.mutations())


class StartStopTests(InstallationTestCase):
    def test_start_of_live_backend_preserves_stop_and_model_policy_without_restart(self):
        before = copy.deepcopy(self.owner.status)
        result = h.start(self.paths, self.manager, self.owner, timeout=0)
        self.assertTrue(result["ready"])
        self.assertTrue(result["global_stop_preserved"])
        self.assertEqual(before, self.owner.status)
        self.assertEqual([], self.manager.mutations())
        self.assertEqual([("GET", "/v1/status")], self.owner.calls())

    def test_explicit_start_activates_only_selected_services(self):
        for name in h.BACKEND:
            self.manager.states[name]["ActiveState"] = "inactive"
        h.start(self.paths, self.manager, self.owner, timeout=0)
        mutations = self.manager.mutations()
        self.assertEqual(1, len(mutations))
        self.assertIn("start", mutations[0])
        self.assertEqual(h.BACKEND, mutations[0][mutations[0].index("start") + 1:])
        self.assertFalse(any(method == "POST" for method, route in self.owner.calls()))

    def test_failed_or_stopping_services_require_explicit_recovery(self):
        for state in ("failed", "deactivating"):
            with self.subTest(state=state):
                self.manager.states[h.BACKEND[1]]["ActiveState"] = state
                self.assert_error("service_recovery_required", h.start, self.paths, self.manager, self.owner, timeout=0)
                self.assertEqual([], self.manager.mutations())
                self.assertEqual([], self.owner.calls())

    def test_start_respects_existing_drain_and_bounded_readiness_failure(self):
        self.owner.status.update(phase="upgrading", accepting=False)
        self.assert_error("service_busy", h.start, self.paths, self.manager, self.owner, timeout=0)
        self.owner.status.update(phase="starting", accepting=False)
        self.assert_error("startup_unverified", h.start, self.paths, self.manager, self.owner, timeout=0)
        self.assertEqual([], self.manager.mutations())
        self.assertFalse(any(method == "POST" for method, route in self.owner.calls()))

    def test_stop_uses_authoritative_admission_instead_of_empty_recent_queue(self):
        self.owner.prepare_code = 409
        self.owner.prepare_receipt = {"error": "private-task-detail"}
        error = self.assert_error("work_not_quiescent", h.stop, self.paths, self.manager, self.owner, timeout=0)
        self.assertEqual([], self.manager.mutations())
        self.assertNotIn("private-task-detail", str(error))
        self.assertEqual([("GET", "/v1/status"), ("POST", "/v1/service/prepare-upgrade")], self.owner.calls())

    def test_stop_requires_a_live_ready_owner_and_never_starts_one_to_check(self):
        self.manager.states[h.BACKEND[1]]["ActiveState"] = "inactive"
        self.assert_error("stop_requires_live_backend", h.stop, self.paths, self.manager, self.owner, timeout=0)
        self.assertEqual([], self.owner.calls())
        self.assertEqual([], self.manager.mutations())

    def test_successful_quiescence_precedes_one_bounded_stop_transaction(self):
        self.managed_target(enabled=True)
        result = h.stop(self.paths, self.manager, self.owner, timeout=0)
        self.assertTrue(result["stopped"])
        self.assertTrue(result["model_preferences_preserved"])
        stop = [a for a in self.manager.mutations() if "stop" in a]
        self.assertEqual(1, len(stop))
        self.assertIn("--no-block", stop[0])
        self.assertEqual(set(h.UNITS) | {h.TARGET}, set(stop[0][stop[0].index("stop") + 1:]))
        self.assertLess(self.events.index(("api", ("POST", "/v1/service/prepare-upgrade"))),
                        self.events.index(("manager", tuple(stop[0]))))
        self.assertEqual("enabled", self.manager.states[h.TARGET]["UnitFileState"])

    def test_stop_without_haven_target_stops_only_reviewed_local_units(self):
        result = h.stop(self.paths, self.manager, self.owner, timeout=0)
        self.assertTrue(result["stopped"])
        command = self.manager.mutations()[0]
        self.assertNotIn(h.TARGET, command)
        self.assertEqual(set(h.UNITS), set(command[command.index("stop") + 1:]))

    def test_pre_stop_failure_cancels_only_its_same_instance_drain(self):
        def fail_second_get(count):
            if count == 2:
                raise h.HavenError("api_unavailable", "unavailable")
        self.owner.get_hook = fail_second_get
        self.assert_error("api_unavailable", h.stop, self.paths, self.manager, self.owner, timeout=0)
        self.assertIn(("POST", "/v1/service/cancel-upgrade"), self.owner.calls())
        self.assertEqual("ready", self.owner.status["phase"])
        self.assertEqual([], self.manager.mutations())

    def test_different_instance_is_never_cancelled_or_stopped(self):
        self.owner.after_prepare = lambda: self.owner.status.update(instance_id="instance-replacement")
        self.assert_error("drain_identity_changed", h.stop, self.paths, self.manager, self.owner, timeout=0)
        self.assertNotIn(("POST", "/v1/service/cancel-upgrade"), self.owner.calls())
        self.assertEqual([], self.manager.mutations())

    def test_accepted_stop_without_confirmation_never_cancels_restarts_or_replays(self):
        self.manager.stop_settles = False
        self.assert_error("shutdown_unverified", h.stop, self.paths, self.manager, self.owner, timeout=0)
        self.assertNotIn(("POST", "/v1/service/cancel-upgrade"), self.owner.calls())
        self.assertEqual(["stop"], [self.manager.action(a) for a in self.manager.mutations()])

    def test_ambiguous_stop_command_failure_does_not_cancel_a_possibly_accepted_stop(self):
        self.manager.failures["stop"] = h.HavenError("manager_unavailable", "timed out after possible acceptance")
        self.assert_error("manager_unavailable", h.stop, self.paths, self.manager, self.owner, timeout=0)
        self.assertNotIn(("POST", "/v1/service/cancel-upgrade"), self.owner.calls())
        self.assertEqual(["stop"], [self.manager.action(a) for a in self.manager.mutations()])


class UnixApiTests(InstallationTestCase):
    def server(self, *, body=None, content_type="application/json", status=200, delay=0):
        self.paths.api.parent.mkdir(mode=0o700)
        raw = json.dumps(status_body()).encode() if body is None else body
        seen = []

        class Handler(http.server.BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def do_GET(self):
                seen.append((self.command, self.path))
                time.sleep(delay)
                self.send_response(status)
                self.send_header("Content-Type", content_type)
                self.send_header("Content-Length", str(len(raw)))
                self.end_headers()
                try:
                    self.wfile.write(raw)
                except BrokenPipeError:
                    pass

            def do_POST(self):
                self.do_GET()

        try:
            server = socketserver.UnixStreamServer(str(self.paths.api), Handler)
        except OSError as exc:
            if exc.errno in (errno.EPERM, errno.EACCES, errno.EAFNOSUPPORT):
                self.skipTest(f"Native Unix socket capability unavailable: errno {exc.errno}")
            raise
        self.paths.api.chmod(0o600)
        thread = threading.Thread(target=server.serve_forever, kwargs={"poll_interval": 0.01}, daemon=True)
        thread.start()
        self.addCleanup(thread.join, 1)
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        return seen

    def test_private_unix_http_round_trip_and_route_allowlist(self):
        seen = self.server()
        code, body = h.owner_request(self.paths, "GET", "/v1/status", timeout=1)
        self.assertEqual(200, code)
        self.assertEqual("instance-original", body["instance_id"])
        self.assertEqual([("GET", "/v1/status")], seen)
        self.assert_error("route_refused", h.owner_request, self.paths, "POST", "/v1/agents/allow-new")
        self.assertEqual(1, len(seen))

    def test_nonprivate_unix_socket_is_rejected_before_contact(self):
        seen = self.server()
        self.paths.api.chmod(0o666)
        self.assert_error("unsafe_socket", h.owner_request, self.paths, "GET", "/v1/status")
        self.assertEqual([], seen)

    def test_oversized_or_non_json_responses_are_rejected_without_returning_body(self):
        self.server(body=b"private-response" * (h.MAX_API // 8), content_type="application/json")
        error = self.assert_error("api_response_invalid", h.owner_request, self.paths, "GET", "/v1/status", timeout=1)
        self.assertNotIn("private-response", str(error))

    def test_invalid_json_and_nonobject_payloads_fail_closed(self):
        self.server(body=b'["private-response"]')
        error = self.assert_error("api_unavailable", h.owner_request, self.paths, "GET", "/v1/status", timeout=1)
        self.assertNotIn("private-response", str(error))

    def test_unresponsive_unix_api_is_bounded(self):
        self.server(delay=0.15)
        started = time.monotonic()
        self.assert_error("api_unavailable", h.owner_request, self.paths, "GET", "/v1/status", timeout=0.03)
        self.assertLess(time.monotonic() - started, 0.5)

    def test_socket_peer_identity_is_verified_and_socket_closed_on_mismatch(self):
        self.server()
        fake = mock.Mock()
        fake.getsockopt.return_value = struct.pack("3i", os.getpid(), os.getuid() + 1, os.getgid())
        connection = h.OwnerConnection(self.paths, 1)
        with mock.patch.object(h.socket, "socket", return_value=fake):
            self.assert_error("socket_peer", connection.connect)
        fake.close.assert_called_once()
        self.assertIsNone(connection.sock)


class BoundedResponseTests(InstallationTestCase):
    def exchange(self, raw, *, content_type="application/json", code=200):
        wire = (f"HTTP/1.1 {code} Test\r\nContent-Type: {content_type}\r\n"
                f"Content-Length: {len(raw)}\r\nConnection: close\r\n\r\n").encode() + raw
        fake_socket = mock.Mock()
        fake_socket.makefile.return_value = io.BytesIO(wire)
        response = h.http.client.HTTPResponse(fake_socket)
        response.begin()
        connection = mock.Mock()
        connection.getresponse.return_value = response
        with mock.patch.object(h, "OwnerConnection", return_value=connection):
            try:
                return h.owner_request(self.paths, "GET", "/v1/status", timeout=0.2)
            finally:
                connection.close.assert_called_once()

    def test_standard_http_parser_preserves_error_status_for_authoritative_admission(self):
        code, body = self.exchange(b'{"phase":"ready"}', code=409)
        self.assertEqual(409, code)
        self.assertEqual({"phase": "ready"}, body)

    def test_size_and_content_type_are_bounded_before_json_is_exposed(self):
        for raw, kind in ((b"x" * (h.MAX_API + 1), "application/json"),
                          (b"private-error", "text/html")):
            with self.subTest(kind=kind, size=len(raw)):
                error = self.assert_error("api_response_invalid", self.exchange, raw, content_type=kind)
                self.assertNotIn("private-error", str(error))

    def test_malformed_json_and_non_object_error_bodies_do_not_leak(self):
        for raw in (b'{"secret":', b'["private-error"]'):
            with self.subTest(raw=raw):
                error = self.assert_error("api_unavailable", self.exchange, raw)
                self.assertNotIn("private-error", str(error))


if __name__ == "__main__":
    unittest.main()
