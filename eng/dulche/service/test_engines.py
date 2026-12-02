"""Engine allocation, settings, transport and production recovery boundaries."""

import contextlib
import http.server
import os
import tempfile
import threading
import unittest
from pathlib import Path
from unittest import mock

import engines
import v100_authority
import v100_recover
from engine_profiles import PRIMARY, EngineError, EngineHTTPError


class ServiceFixture(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.manager = engines.EngineManager(self.root / "state")
        self.model_path = self.root / "fixture.gguf"
        self.model_path.write_bytes(b"GGUF" + b"0" * 32)
        self.spec = {
            "id": "fixture",
            "name": "Fixture",
            "gpu": "CPU",
            "engine": "Lightning / llama.cpp",
            "context": 2048,
            "max_context": 4096,
            "slots": 1,
            "quantization": "Q4_K_M",
            "path": str(self.model_path),
            "bytes": self.model_path.stat().st_size,
        }

    def test_registered_artifact_respects_canonical_catalogue_deletion(self):
        record = {
            **self.spec,
            "backend": "llama.cpp",
            "format": "gguf",
            "context_length": 4096,
        }
        catalog = mock.Mock()
        catalog.installed.return_value = [record]
        self.manager.use_catalog(catalog)
        with mock.patch.object(engines, "_unit", return_value={}):
            self.assertEqual(
                self.manager.register_gguf("fixture", self.model_path, record)["id"],
                "fixture",
            )
            catalog.installed.return_value = []
            with self.assertRaisesRegex(EngineError, "Unknown installed model"):
                self.manager.status("fixture")
        self.assertFalse(self.manager.registry.exists())

    def test_arbitrary_executables_and_gpu_changes_are_rejected_without_load(self):
        with mock.patch.object(self.manager, "_spec", return_value=self.spec):
            for overrides in (
                {"exe": "/bin/true"},
                {"gpu": "RTX 5080"},
                {"context": 5000},
                {"threads": True},
                {"quantization": "Q8_0"},
                {"profile": ["untrusted"]},
            ):
                with self.subTest(overrides=overrides), self.assertRaises(EngineError):
                    self.manager.validate_settings("fixture", overrides)
            result = self.manager.validate_settings(
                "fixture", {"context": 1024, "threads": 2, "profile": "experimental"}
            )
            self.assertEqual(result["threads"], 2)
            self.assertEqual(result["context"], 1024)

    def test_native_reserve_and_previous_context_are_protected(self):
        spec = {
            **self.spec,
            "id": PRIMARY,
            "gpu": "RTX 5080",
            "engine": "Thunder / Strata",
            "context": 524288,
        }
        with mock.patch.object(self.manager, "_spec", return_value=spec):
            for overrides in (
                {"vram_reserve_mib": 0},
                {"context": 2048},
                {"threads": 1},
            ):
                with self.subTest(overrides=overrides), self.assertRaises(EngineError):
                    self.manager.validate_settings(PRIMARY, overrides)

    def test_http_refusal_retains_status_without_exposing_private_error_body(self):
        messages = [{"role": "user", "content": "private fixture prompt"}]
        observed = ({"state": "loaded"}, (19000, "private-fixture-key", "dulche", 123), {})
        for operation in ("generate", "count"):
            for status in (403, 429, 503):
                with self.subTest(operation=operation, status=status):
                    response = mock.Mock(status=status)
                    response.read.return_value = b'private-fixture-key private fixture prompt'
                    connection = mock.Mock()
                    connection.getresponse.return_value = response
                    with mock.patch.object(self.manager, "_spec", return_value=self.spec), \
                            mock.patch.object(self.manager, "_observe", return_value=observed), \
                            mock.patch.object(engines.http.client, "HTTPConnection", return_value=connection), \
                            self.assertRaises(EngineHTTPError) as raised:
                        if operation == "generate":
                            with self.manager.generate("fixture", {"messages": messages}):
                                self.fail("A rejected request yielded a response")
                        else:
                            self.manager.count_prompt("fixture", messages)
                    self.assertEqual(status, raised.exception.status)
                    self.assertIsInstance(raised.exception, EngineError)
                    self.assertIn(str(status), str(raised.exception))
                    self.assertNotIn("private-fixture-key", str(raised.exception))
                    self.assertNotIn("private fixture prompt", str(raised.exception))
                    response.read.assert_not_called()
                    connection.close.assert_called_once()
                    if operation == "generate":
                        response.close.assert_called_once()

    def test_unload_rejects_unrelated_process_even_when_unit_name_matches(self):
        observed = (
            {"state": "loading"},
            None,
            {"ActiveState": "active", "MainPID": "123"},
        )
        with (
            mock.patch.object(
                self.manager, "_change", return_value=contextlib.nullcontext()
            ),
            mock.patch.object(self.manager, "_spec", return_value=self.spec),
            mock.patch.object(self.manager, "_observe", return_value=observed),
            mock.patch.object(self.manager, "_owns", return_value=False),
            mock.patch.object(engines, "_members", return_value={123}),
            mock.patch.object(engines, "_command") as command,
        ):
            with self.assertRaisesRegex(EngineError, "ownership"):
                self.manager.unload("fixture")
            command.assert_not_called()

    def test_startup_timeout_settles_owned_process_before_releasing_admission(self):
        held = []

        @contextlib.contextmanager
        def admission(**kwargs):
            self.assertEqual({"physical": True}, kwargs)
            self.assertFalse(held, "Cleanup reacquired the lifecycle lock")
            held.append(True)
            try:
                yield
            finally:
                held.pop()

        current = {"state": "loading", "gpu": "CPU", "settings": {}}
        unit = {"ActiveState": "active", "MainPID": "123"}

        def command(argv, **kwargs):
            self.assertTrue(held, "Startup released admission before cleanup")
            self.assertEqual(["systemctl", "--user", "stop", self.manager._name("fixture")], argv)

        with mock.patch.object(self.manager, "_change", side_effect=admission) as lock, \
                mock.patch.object(self.manager, "_spec", return_value=self.spec), \
                mock.patch.object(self.manager, "_observe", return_value=(current, None, unit)), \
                mock.patch.object(self.manager, "_settings", return_value=(2048, 4)), \
                mock.patch.object(self.manager, "_owns", return_value=True), \
                mock.patch.object(self.manager, "status", return_value={"state": "unloaded"}), \
                mock.patch.object(engines, "_members", return_value={123}), \
                mock.patch.object(engines, "_unit", return_value={"ActiveState": "inactive"}), \
                mock.patch.object(engines, "_command", side_effect=command) as stop, \
                mock.patch.object(engines.time, "monotonic", side_effect=[10, 161]):
            with self.assertRaisesRegex(EngineError, "startup deadline"):
                self.manager.load("fixture")
        self.assertFalse(held)
        lock.assert_called_once_with(physical=True)
        stop.assert_called_once()

    def test_startup_timeout_preserves_foreign_process_and_reports_unverified_cleanup(self):
        current = {"state": "loading", "gpu": "CPU", "settings": {}}
        unit = {"ActiveState": "active", "MainPID": "123"}
        with mock.patch.object(self.manager, "_change", return_value=contextlib.nullcontext()), \
                mock.patch.object(self.manager, "_spec", return_value=self.spec), \
                mock.patch.object(self.manager, "_observe", return_value=(current, None, unit)), \
                mock.patch.object(self.manager, "_settings", return_value=(2048, 4)), \
                mock.patch.object(self.manager, "_owns", return_value=False), \
                mock.patch.object(engines, "_members", return_value={123}), \
                mock.patch.object(engines, "_command") as stop, \
                mock.patch.object(engines.time, "monotonic", side_effect=[10, 161]):
            with self.assertRaisesRegex(EngineError, "startup deadline.*cleanup is unverified.*ownership"):
                self.manager.load("fixture")
        stop.assert_not_called()

    def test_startup_timeout_keeps_failed_stop_diagnostics(self):
        current = {"state": "loading", "gpu": "CPU", "settings": {}}
        unit = {"ActiveState": "active", "MainPID": "123"}
        with mock.patch.object(self.manager, "_change", return_value=contextlib.nullcontext()), \
                mock.patch.object(self.manager, "_spec", return_value=self.spec), \
                mock.patch.object(self.manager, "_observe", return_value=(current, None, unit)), \
                mock.patch.object(self.manager, "_settings", return_value=(2048, 4)), \
                mock.patch.object(self.manager, "_owns", return_value=True), \
                mock.patch.object(engines, "_members", return_value={123}), \
                mock.patch.object(engines, "_command", side_effect=EngineError("fixture stop failed")), \
                mock.patch.object(engines.time, "monotonic", side_effect=[10, 161]):
            with self.assertRaisesRegex(EngineError, "startup deadline.*cleanup is unverified.*fixture stop failed"):
                self.manager.load("fixture")

    def test_release_counts_only_owned_gpu_pids_not_display_or_another_model(self):
        spec = {**self.spec, "id": PRIMARY}
        live = (
            {"state": "loaded", "ownership": "dulche"},
            (18500, "not-used", "dulche", 123),
            {"ActiveState": "active"},
        )
        with (
            mock.patch.object(
                self.manager, "_change", return_value=contextlib.nullcontext()
            ),
            mock.patch.object(self.manager, "_spec", return_value=spec),
            mock.patch.object(self.manager, "_observe", return_value=live),
            mock.patch.object(self.manager, "_owns", return_value=True),
            mock.patch.object(
                self.manager, "status", return_value={"state": "unloaded"}
            ),
            mock.patch.object(
                engines, "_unit", return_value={"ActiveState": "inactive"}
            ),
            mock.patch.object(engines, "_members", return_value={123, 124}),
            mock.patch.object(
                engines,
                "_gpu_allocations",
                side_effect=[
                    [(124, "gpu", 7000), (9, "gpu", 9000)],
                    [(9, "gpu", 11000)],
                ],
            ),
            mock.patch.object(engines, "_command") as command,
        ):
            result = self.manager.unload(PRIMARY)
            self.assertEqual(result["released_vram_mib"], 7000)
            self.assertTrue(result["release_verified"])
            self.assertEqual(
                command.call_args.args[0],
                ["systemctl", "--user", "stop", self.manager._name(PRIMARY)],
            )

    def test_cancel_interrupts_wait_for_headers_and_a_blocked_sse_read(self):
        for with_headers in (False, True):
            with self.subTest(with_headers=with_headers):
                started = threading.Event()
                hang = threading.Event()
                cancel = threading.Event()
                done = threading.Event()
                errors = []

                class Slow(http.server.BaseHTTPRequestHandler):
                    def do_POST(self):
                        self.rfile.read(int(self.headers["Content-Length"]))
                        if with_headers:
                            self.send_response(200)
                            self.send_header("Content-Type", "text/event-stream")
                            self.end_headers()
                            self.wfile.flush()
                        started.set()
                        hang.wait(5)

                    def log_message(self, *_):
                        pass

                fake = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Slow)
                thread = threading.Thread(target=fake.serve_forever, daemon=True)
                thread.start()
                port = fake.server_address[1]
                self.assertTrue(engines._listener(os.getpid(), port))
                self.assertFalse(engines._listener(0, port))

                def consume():
                    try:
                        with self.manager.generate(
                            "fixture",
                            {"messages": []},
                            stream=True,
                            cancel_event=cancel,
                        ) as reply:
                            reply.readline()
                    except OSError as exc:
                        errors.append(exc)
                    finally:
                        done.set()

                try:
                    with (
                        mock.patch.object(
                            self.manager, "_spec", return_value=self.spec
                        ),
                        mock.patch.object(
                            self.manager,
                            "_observe",
                            return_value=(
                                {"state": "loaded"},
                                (port, "key", "dulche", 123),
                                {},
                            ),
                        ),
                    ):
                        consumer = threading.Thread(target=consume, daemon=True)
                        consumer.start()
                        self.assertTrue(started.wait(2))
                        cancel.set()
                        self.assertTrue(
                            done.wait(1),
                            "request transport remained blocked after cancel",
                        )
                finally:
                    hang.set()
                    fake.shutdown()
                    fake.server_close()

    def test_missing_authority_does_not_start_guest(self):
        with (
            mock.patch.object(v100_recover, "authority", side_effect=FileNotFoundError),
            mock.patch.object(v100_recover, "boot_guest") as boot,
            mock.patch.object(v100_recover, "emergency_detach") as detach,
        ):
            with self.assertRaises(FileNotFoundError):
                v100_recover.up(self.root)
            boot.assert_not_called()
            detach.assert_not_called()

    def test_v100_cold_recovery_failure_before_ownership_does_not_detach(self):
        with (
            mock.patch.object(v100_recover, "authority", return_value={"ok": True}),
            mock.patch.object(v100_recover, "assets"),
            mock.patch.object(v100_recover, "owned_vm", return_value=False),
            mock.patch.object(v100_recover, "active", return_value=False),
            mock.patch.object(v100_recover, "other_guard", return_value=False),
            mock.patch.object(
                v100_recover, "boot_guest", side_effect=RuntimeError("port occupied")
            ),
            mock.patch.object(v100_recover, "emergency_detach") as detach,
        ):
            with self.assertRaisesRegex(RuntimeError, "port occupied"):
                v100_recover.up(self.root)
            detach.assert_not_called()

    def test_mismatching_driver_never_modified_by_privileged_authority(self):
        with (
            mock.patch.object(
                v100_authority, "identity", return_value=self.root / "group"
            ),
            mock.patch.object(v100_authority, "driver", return_value="other-driver"),
            mock.patch.object(v100_authority.subprocess, "run") as run,
        ):
            with self.assertRaisesRegex(RuntimeError, "unexpected driver"):
                v100_authority.attach(1000, 1000)
            run.assert_not_called()


class ReadinessRecoveryTests(unittest.TestCase):
    """Exercise real status classification using owned process and HTTP fixtures."""

    def setUp(self):
        ServiceFixture.setUp(self)
        self.unit = {"ActiveState": "active", "MainPID": "123",
                     "InvocationID": "1" * 32,
                     "ControlGroup": "/user.slice/user-1000.slice/" + self.manager._name("fixture")}
        self.connection = (19000, "private-fixture-key", "dulche", 123)
        self.record = {"port": 19000, "path": self.spec["path"],
                       "key": "private-fixture-key", "context": 2048}
        engines.atomic_json(self.manager._record("fixture"), self.record)

    def receipt(self, manager=None, spec=None):
        manager, spec = manager or self.manager, spec or self.spec
        return manager.root / (manager._name(spec["id"]) + ".ready.json")

    def observe(self, health, *, manager=None, unit=None, connection=..., owned=True, spec=None):
        manager, spec = manager or self.manager, spec or self.spec
        if connection is ...:
            connection = self.connection
        with mock.patch.object(engines, "_unit", return_value=unit or self.unit), \
                mock.patch.object(manager, "_connection", return_value=connection), \
                mock.patch.object(manager, "_owns", return_value=owned), \
                mock.patch.object(engines, "_payload", return_value=health), \
                mock.patch.object(engines, "model_placements", return_value={}):
            return manager._observe(spec)[0]

    def test_unhealthy_cold_start_is_loading_without_a_receipt(self):
        for health in ({}, {"status": "loading"}, [], None):
            with self.subTest(health=health):
                self.assertEqual("loading", self.observe(health)["state"])
                self.assertFalse(self.receipt().exists())

    def test_same_instance_health_loss_is_failed_across_controller_restart(self):
        self.assertEqual("loaded", self.observe({"status": "ok"})["state"])
        saved = self.receipt().read_text()
        self.assertNotIn("private-fixture-key", saved)
        self.assertLessEqual(len(saved.encode()), 4096)
        stamp = self.receipt().stat().st_mtime_ns
        for health in ({}, {"status": "error"}, [], None):
            restarted = engines.EngineManager(self.manager.state_dir)
            with self.subTest(health=health):
                row = self.observe(health, manager=restarted)
                self.assertEqual("failed", row["state"])
                self.assertTrue(row["managed"])
                self.assertIn("lost readiness", row["detail"])
        self.assertEqual("loaded", self.observe({"status": "ok"})["state"])
        self.assertEqual(stamp, self.receipt().stat().st_mtime_ns)

    def test_lost_listener_after_readiness_is_a_failure_of_the_owned_unit(self):
        self.observe({"status": "ok"})
        restarted = engines.EngineManager(self.manager.state_dir)
        row = self.observe({}, manager=restarted, connection=None)
        self.assertEqual("failed", row["state"])
        self.assertTrue(row["managed"])

    def test_new_invocation_leader_cgroup_or_listener_does_not_inherit_failure(self):
        self.observe({"status": "ok"})
        for unit, connection in [
            ({**self.unit, "InvocationID": "2" * 32}, self.connection),
            ({**self.unit, "MainPID": "124"}, self.connection),
            ({**self.unit, "ControlGroup": "/user.slice/other.slice/" + self.manager._name("fixture")}, self.connection),
            (self.unit, (*self.connection[:3], 124)),
        ]:
            with self.subTest(unit=unit, connection_pid=connection[3]):
                row = self.observe({}, manager=engines.EngineManager(self.manager.state_dir),
                                   unit=unit, connection=connection)
                self.assertEqual("loading", row["state"])

    def test_changed_launch_configuration_cannot_reuse_a_ready_receipt(self):
        self.observe({"status": "ok"})
        engines.atomic_json(self.manager._record("fixture"), {**self.record, "context": 4096})
        row = self.observe({}, manager=engines.EngineManager(self.manager.state_dir))
        self.assertEqual("loading", row["state"])

    def test_external_or_unowned_process_never_gains_readiness_custody(self):
        external = (*self.connection[:2], "external-strata", 123)
        self.assertEqual("loaded", self.observe({"status": "ok"}, connection=external)["state"])
        self.assertFalse(self.receipt().exists())
        self.observe({"status": "ok"})
        saved = self.receipt().read_bytes()
        row = self.observe({}, connection=external)
        self.assertEqual("loading", row["state"])
        self.assertFalse(row["managed"])
        row = self.observe({}, connection=None, owned=False)
        self.assertEqual("failed", row["state"])
        self.assertFalse(row["managed"])
        self.assertNotIn("lost readiness", row.get("detail", ""))
        self.assertEqual(saved, self.receipt().read_bytes())

    def test_missing_invocation_identity_cannot_create_a_witness(self):
        for override in ({"InvocationID": ""}, {"InvocationID": "not-an-invocation"},
                         {"ControlGroup": ""}, {"MainPID": "0"}):
            with self.subTest(override=override):
                self.assertEqual("loaded", self.observe({"status": "ok"}, unit={**self.unit, **override})["state"])
                self.assertFalse(self.receipt().exists())

    def test_malformed_oversized_unowned_or_special_receipts_are_not_evidence(self):
        import json
        self.observe({"status": "ok"})
        valid = json.loads(self.receipt().read_text())
        for value in ([], {}, {**valid, "schema": "unknown"},
                      {**valid, "listener_pid": True}, {**valid, "main_pid": 123.0},
                      {**valid, "unexpected": True}, "x" * 4097):
            with self.subTest(value_type=type(value).__name__):
                self.receipt().write_text(json.dumps(value))
                row = self.observe({}, manager=engines.EngineManager(self.manager.state_dir))
                self.assertEqual("loading", row["state"])
        self.receipt().write_text("[" * 1100 + "0" + "]" * 1100)
        self.assertEqual("loading", self.observe({}, manager=engines.EngineManager(self.manager.state_dir))["state"])
        self.receipt().write_text(json.dumps(valid))
        self.receipt().chmod(0o666)
        self.assertEqual("loading", self.observe({}, manager=engines.EngineManager(self.manager.state_dir))["state"])
        self.receipt().unlink()
        target = self.root / "unrelated.json"
        engines.atomic_json(target, valid)
        self.receipt().symlink_to(target)
        self.assertEqual("loading", self.observe({}, manager=engines.EngineManager(self.manager.state_dir))["state"])
        self.assertTrue(self.receipt().is_symlink())
        self.receipt().unlink()
        os.mkfifo(self.receipt(), 0o600)
        self.assertEqual("loading", self.observe({}, manager=engines.EngineManager(self.manager.state_dir))["state"])
        self.assertTrue(self.receipt().exists())

    def test_failed_receipt_retirement_does_not_turn_thaw_into_a_crash(self):
        spec = {**self.spec, "id": PRIMARY, "gpu": engines.GPU_RTX}
        unit = {**self.unit, "ControlGroup": "/user.slice/user-1000.slice/" + self.manager._name(PRIMARY)}
        engines.atomic_json(self.manager.root / "strata-owned.json", {"model_name": PRIMARY})
        healthy = {"status": "ok", "model": PRIMARY, "loaded": True}
        self.assertEqual("loaded", self.observe(healthy, unit=unit, spec=spec)["state"])
        with mock.patch.object(Path, "unlink", side_effect=PermissionError("fixture read-only storage")):
            row = self.observe({}, unit={**unit, "FreezerState": "frozen"}, spec=spec)
        self.assertEqual("unloaded", row["state"])
        self.assertIn("restart recovery is unverified", row["recovery_warning"])
        self.assertTrue(self.receipt(spec=spec).exists())
        row = self.observe({}, unit=unit, spec=spec)
        self.assertEqual("loading", row["state"])
        self.assertIn("restart recovery is unverified", row["recovery_warning"])
        self.assertEqual("loaded", self.observe(healthy, unit=unit, spec=spec)["state"])
        self.assertEqual("failed", self.observe({}, unit=unit, spec=spec)["state"])

    def test_storage_failure_keeps_live_readiness_and_reports_durability_gap(self):
        import engine_readiness
        with mock.patch.object(engine_readiness, "atomic_json", side_effect=OSError("private-fixture-key")):
            row = self.observe({"status": "ok"})
            self.assertEqual("loaded", row["state"])
            self.assertIn("restart recovery is unverified", row["recovery_warning"])
            self.assertNotIn("private-fixture-key", row["recovery_warning"])
        self.assertEqual("failed", self.observe({})["state"])
        self.assertEqual("loading", self.observe({}, manager=engines.EngineManager(self.manager.state_dir))["state"])

    def test_native_configuration_and_deliberate_parking_invalidate_prior_readiness(self):
        spec = {**self.spec, "id": PRIMARY, "gpu": engines.GPU_RTX}
        unit = {**self.unit, "ControlGroup": "/user.slice/user-1000.slice/" + self.manager._name(PRIMARY)}
        config = self.manager.root / "strata-owned.json"
        engines.atomic_json(config, {"model_name": PRIMARY, "api_key": "private-native-key"})
        healthy = {"status": "ok", "model": PRIMARY, "loaded": True}
        self.assertEqual("loaded", self.observe(healthy, unit=unit, spec=spec)["state"])
        self.assertNotIn("private-native-key", self.receipt(spec=spec).read_text())
        engines.atomic_json(config, {"model_name": PRIMARY, "api_key": "replacement-private-key"})
        self.assertEqual("loading", self.observe({}, unit=unit, spec=spec)["state"])
        self.assertEqual("loaded", self.observe(healthy, unit=unit, spec=spec)["state"])
        parked = self.observe({}, unit={**unit, "FreezerState": "frozen"}, spec=spec)
        self.assertEqual("unloaded", parked["state"])
        self.assertTrue(parked["resource_window_parked"])
        self.assertFalse(self.receipt(spec=spec).exists())
        self.assertEqual("loading", self.observe({}, unit=unit, spec=spec)["state"])


if __name__ == "__main__":
    unittest.main()
