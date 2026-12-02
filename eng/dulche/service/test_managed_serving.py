"""Managed-serving custody tests: CPU fixtures, never real service actions."""
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import subprocess
import tempfile
import threading
import unittest
from unittest import mock

from benchmark_provenance import capture_launch_files
from engine_profiles import EngineError, EngineHTTPError, GPU_RTX, atomic_json
import managed_serving


MODEL = "qwen3.8-flash-next-alora-test"
UNIT = "alora-test-serving.service"
GUARD = "alora-test-thermal.service"


class ManagedServingTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name)
        self.posts = []
        self.post_status = 200
        self.post_reply = {"choices": [{"message": {"role": "assistant", "content": "fixture"}}]}
        self.health_calls = []
        self.health = {"status": "ok", "model": MODEL, "loaded": True, "max_context": 524288}
        owner = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def reply(self, value, status=200):
                raw = json.dumps(value).encode()
                self.send_response(status)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(raw)))
                self.end_headers()
                self.wfile.write(raw)

            def do_GET(self):
                owner.health_calls.append(self.path)
                self.reply(owner.health)

            def do_POST(self):
                body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
                owner.posts.append((self.path, dict(self.headers), body))
                self.reply(owner.post_reply, owner.post_status)

        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.thread = threading.Thread(target=lambda: self.server.serve_forever(poll_interval=0.01), daemon=True)
        self.thread.start()
        self.port = self.server.server_address[1]
        self.source = self.root / "source.json"
        self.launcher = self.root / "launch.py"
        self.ready = self.root / "ready.json"
        self.config = {"model_name": MODEL, "host": "127.0.0.1", "port": self.port, "api_key": "cpu-fixture-key",
                       "args": ["--native", "/models/base.strata", "--max-context", "524288",
                                "--alora-merged", "/models/adapter.safetensors"]}
        atomic_json(self.source, self.config)
        self.launcher.write_text("# CPU test registration; never executed.\n")
        self.launcher.chmod(0o700)
        self.profile = {"kind": "strata-native-service", "unit": UNIT, "guard_units": [GUARD],
                        "source": str(self.source), "launcher": str(self.launcher), "ready_file": str(self.ready),
                        "source_sha256": self.digest(self.source), "launcher_sha256": self.digest(self.launcher),
                        "gpu": GPU_RTX, "capabilities": ["text", "streaming", "vision", "tools", "structured_output"],
                        "fixed_adapter": "fixture-adapter", "adapter_path": "/models/adapter.safetensors"}
        self.save_registry()
        self.set_ready()
        self.group = "/user.slice/" + UNIT
        self.cgroup_root = self.root / "cgroups"
        self.cgroup = self.cgroup_root / self.group.lstrip("/")
        self.cgroup.mkdir(parents=True)
        (self.cgroup / "cgroup.procs").write_text("")
        self.cgroup_patch = mock.patch.object(managed_serving, "CGROUP_ROOT", self.cgroup_root)
        self.cgroup_patch.start()
        read_text = Path.read_text
        def membership(path, *args, **kwargs):
            if path == Path(f"/proc/{os.getpid()}/cgroup"):
                return "0::" + self.group + "\n"
            return read_text(path, *args, **kwargs)
        self.membership_patch = mock.patch.object(Path, "read_text", membership)
        self.membership_patch.start()
        self.active = {"ActiveState": "active", "MainPID": str(os.getpid()), "ControlGroup": self.group,
                       "Result": "success", "InvocationID": "b" * 32}
        self.inactive = {"ActiveState": "inactive", "MainPID": "0", "ControlGroup": self.group, "Result": "success"}
        self.service_state = dict(self.active)
        self.guard_state = {"ActiveState": "active", "MainPID": "123"}
        self.units = mock.patch.object(managed_serving, "unit_state", side_effect=self.unit)
        self.units.start()
        self.listener = mock.patch("engines._listener", side_effect=lambda pid, port: pid == os.getpid() and port == self.port)
        self.listener_mock = self.listener.start()
        self.bridge = managed_serving.ManagedServing(self.root)
        # Represent the acknowledged synthetic systemd start that created this
        # test's already-running HTTP fixture; no real service is launched.
        self.bridge._starting[MODEL] = (
            self.bridge._launch_signature(self.profile, self.config), "b" * 32,
            capture_launch_files(self.config))

    @staticmethod
    def digest(path):
        return hashlib.sha256(path.read_bytes()).hexdigest()

    def unit(self, name):
        if name == UNIT: return dict(self.service_state)
        if name == GUARD: return dict(self.guard_state)
        raise AssertionError("Unexpected service unit: " + name)

    def save_registry(self):
        atomic_json(self.root / "managed-serving.json", {"schema": "9to1.managed-serving/v1", "models": {MODEL: self.profile}})

    def set_ready(self, **changes):
        atomic_json(self.ready, {"pid": os.getpid(), "model_id": MODEL, "bound_port": self.port,
                                "bound_host": "127.0.0.1", "api_state": "ready", "model_state": "ready",
                                "schema_version": 1, "instance_id": "a" * 32, **changes})

    def tearDown(self):
        self.membership_patch.stop()
        self.cgroup_patch.stop()
        self.listener.stop()
        self.units.stop()
        self.server.shutdown()
        self.server.server_close()
        self.thread.join(timeout=2)
        self.temp.cleanup()

    def test_rich_generation_preserves_tools_images_and_output_contract(self):
        payload = {"model": "untrusted-request-model", "stream": False,
                   "messages": [{"role": "user", "content": [{"type": "text", "text": "Describe"},
                                {"type": "image_url", "image_url": {"url": "data:image/png;base64,AA=="}}]},
                                {"role": "assistant", "tool_calls": [{"id": "call", "type": "function", "function": {"name": "inspect", "arguments": "{}"}}]},
                                {"role": "tool", "tool_call_id": "call", "content": "done"}],
                   "tools": [{"type": "function", "function": {"name": "inspect", "parameters": {"type": "object"}}}],
                   "tool_choice": "auto", "response_format": {"type": "json_object"}, "reasoning_effort": "high"}
        with self.bridge.generate(MODEL, payload, stream=True) as response:
            self.assertEqual(json.loads(response.read())["choices"][0]["message"]["content"], "fixture")
        route, headers, body = self.posts[-1]
        self.assertEqual(route, "/v1/chat/completions")
        self.assertEqual(body, {**payload, "model": MODEL, "stream": True})
        self.assertEqual(headers["Authorization"], "Bearer cpu-fixture-key")
        self.listener_mock.assert_called_with(os.getpid(), self.port)
        self.assertIn("/health", self.health_calls)

    def test_healthy_http_refusal_preserves_status_without_exposing_request_data(self):
        messages = [{"role": "user", "content": "private fixture prompt"}]
        self.post_reply = {"error": {"message": "cpu-fixture-key private fixture prompt"}}
        for operation in ("generate", "count"):
            for status in (403, 429, 503):
                with self.subTest(operation=operation, status=status):
                    self.post_status = status
                    with self.assertRaises(EngineHTTPError) as raised:
                        if operation == "generate":
                            with self.bridge.generate(MODEL, {"messages": messages}):
                                self.fail("A rejected request yielded a response")
                        else:
                            self.bridge.count_prompt(MODEL, messages)
                    self.assertEqual(status, raised.exception.status)
                    self.assertIsInstance(raised.exception, EngineError)
                    self.assertIn(str(status), str(raised.exception))
                    self.assertNotIn("cpu-fixture-key", str(raised.exception))
                    self.assertNotIn("private fixture prompt", str(raised.exception))
                    self.assertEqual("loaded", self.bridge.status(MODEL)["state"])

    def test_ready_requires_exact_model_host_port_state_cgroup_and_listener(self):
        self.assertEqual(self.bridge.status(MODEL)["state"], "loaded")
        for changes in ({"model_id": "another-model"}, {"bound_host": "0.0.0.0"},
                        {"bound_port": self.port + 1}, {"api_state": "starting"},
                        {"model_state": "loading"}, {"pid": True},
                        {"schema_version": True}, {"schema_version": 2},
                        {"instance_id": None}, {"instance_id": "not-an-instance"}):
            self.set_ready(**changes)
            with self.subTest(changes=changes):
                self.assertEqual(self.bridge.status(MODEL)["state"], "loading")
        self.set_ready()
        self.service_state["ControlGroup"] = "/a-different-service"
        self.assertEqual(self.bridge.status(MODEL)["state"], "loading")
        self.service_state = dict(self.active)
        self.listener_mock.side_effect = lambda *_: False
        self.assertEqual(self.bridge.status(MODEL)["state"], "loading")

    def test_load_starts_only_exact_unit_and_waits_for_acknowledged_ready_state(self):
        self.ready.unlink()
        self.service_state = dict(self.inactive)
        def run(command, **kwargs):
            self.assertEqual(command, ["systemctl", "--user", "start", UNIT])
            self.assertNotIn("--no-block", command)
            self.assertTrue(kwargs["check"])
            self.set_ready()
            self.service_state = dict(self.active)
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run) as called:
            result = self.bridge.load(MODEL, {"context": 524288})
        self.assertEqual(result["state"], "loaded")
        called.assert_called_once()

    def test_idle_child_loss_is_failed_without_claiming_active_adapter_or_starting_work(self):
        self.assertEqual(self.bridge.status(MODEL)["state"], "loaded")
        self.health["loaded"] = False
        with mock.patch.object(managed_serving.subprocess, "run") as run:
            observed = self.bridge.status(MODEL)
            self.assertEqual(observed["state"], "failed")
            self.assertIn("stopped after reaching readiness", observed["error"])
            self.assertIsNone(observed["active_adapter"])
            self.assertIsNone(observed["pid"])
            # The ready receipt remains evidence even after the daemon recreates
            # its bridge. No process-local previously-loaded flag is required.
            self.assertEqual(managed_serving.ManagedServing(self.root).status(MODEL)["state"], "failed")
            with self.assertRaisesRegex(EngineError, "stopped after reaching readiness"):
                with self.bridge.generate(MODEL, {"messages": []}):
                    self.fail("Dead native engine was admitted")
            run.assert_not_called()
        self.assertEqual([], self.posts)

    def test_startup_or_unproved_ready_identity_is_not_reported_as_engine_crash(self):
        self.health["loaded"] = False
        self.ready.unlink()
        self.assertEqual(self.bridge.status(MODEL)["state"], "loading")
        self.set_ready(model_state="loading")
        self.assertEqual(self.bridge.status(MODEL)["state"], "loading")
        self.set_ready()
        self.service_state["MainPID"] = str(os.getpid() + 1)
        self.assertEqual(self.bridge.status(MODEL)["state"], "loading")
        self.service_state = dict(self.active)
        self.service_state["ControlGroup"] = "/a-different-service"
        self.assertEqual(self.bridge.status(MODEL)["state"], "loading")
        self.assertEqual([], self.health_calls)

    def test_ready_endpoint_transport_loss_is_failed_and_cannot_admit_generation(self):
        # The wrapper's ready receipt and live listener identify an already
        # loaded engine. A timeout/disconnect must enter controller recovery,
        # rather than leave the model in "loading" indefinitely.
        for failure in (TimeoutError("fixture timeout"), ConnectionRefusedError("fixture refusal"),
                        managed_serving.http.client.RemoteDisconnected("fixture disconnect")):
            connection = mock.Mock()
            connection.request.side_effect = failure
            with self.subTest(failure=type(failure).__name__), \
                    mock.patch.object(managed_serving.http.client, "HTTPConnection", return_value=connection), \
                    mock.patch.object(managed_serving.subprocess, "run") as run:
                observed = self.bridge.status(MODEL)
                self.assertEqual("failed", observed["state"])
                self.assertIn("health transport", observed["error"])
                self.assertIsNone(observed["active_adapter"])
                self.assertIsNone(observed["pid"])
                with self.assertRaises(managed_serving.NativeHealthError):
                    with self.bridge.generate(MODEL, {"messages": []}):
                        self.fail("Unresponsive owned endpoint was admitted")
                connection.close.assert_called()
                run.assert_not_called()

    def test_missing_ready_receipt_does_not_probe_or_classify_transport_failure(self):
        self.ready.unlink()
        with mock.patch.object(managed_serving.http.client, "HTTPConnection") as connection:
            self.assertEqual("loading", self.bridge.status(MODEL)["state"])
        connection.assert_not_called()

    def test_explicit_reload_recovers_owned_endpoint_after_health_transport_loss(self):
        connection_type = managed_serving.http.client.HTTPConnection
        broken = mock.Mock()
        broken.request.side_effect = TimeoutError("fixture timeout")
        calls = []

        def connection(*args, **kwargs):
            if not calls:
                return broken
            return connection_type(*args, **kwargs)

        def run(command, **kwargs):
            calls.append(command)
            self.assertEqual(command[3], UNIT)
            if command[2] == "stop":
                self.ready.unlink()
                self.service_state = dict(self.inactive)
            elif command[2] == "start":
                self.set_ready()
                self.service_state = dict(self.active)
            else:
                self.fail("Unexpected service action")
            return subprocess.CompletedProcess(command, 0)

        with mock.patch.object(managed_serving.http.client, "HTTPConnection", side_effect=connection), \
                mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            observed = self.bridge.load(MODEL)
        self.assertEqual(["stop", "start"], [command[2] for command in calls])
        self.assertEqual("loaded", observed["state"])
        self.assertEqual("fixture-adapter", observed["active_adapter"])

    def test_health_must_confirm_exact_model_context_and_loaded_boolean(self):
        original = dict(self.health)
        for change in ({"model": "another-model"}, {"max_context": 8192},
                       {"max_context": "524288"}, {"max_context": True},
                       {"max_context": None}, {"loaded": "true"}, {"loaded": None},
                       {"status": "starting"}):
            self.health = {**original, **change}
            with self.subTest(change=change):
                observed = self.bridge.status(MODEL)
                self.assertEqual(observed["state"], "failed")
                self.assertIsNone(observed["active_adapter"])
                with self.assertRaises(managed_serving.NativeHealthError):
                    with self.bridge.generate(MODEL, {"messages": []}):
                        self.fail("Mismatched engine was admitted")
        self.health = ["not", "a", "health", "object"]
        self.assertEqual(self.bridge.status(MODEL)["state"], "failed")
        self.assertEqual([], self.posts)

    def test_explicit_reload_settles_failed_owned_wrapper_before_start(self):
        self.health["loaded"] = False
        calls = []
        def run(command, **kwargs):
            calls.append(command)
            self.assertEqual(command[:3], ["systemctl", "--user", command[2]])
            self.assertEqual(command[3], UNIT)
            if command[2] == "stop":
                self.ready.unlink()
                self.service_state = dict(self.inactive)
            elif command[2] == "start":
                self.set_ready()
                self.service_state = dict(self.active)
                self.health["loaded"] = True
            else:
                self.fail("Unexpected service action")
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            observed = self.bridge.load(MODEL)
        self.assertEqual([command[2] for command in calls], ["stop", "start"])
        self.assertEqual(observed["state"], "loaded")
        self.assertEqual(observed["context"], 524288)
        self.assertEqual(observed["active_adapter"], "fixture-adapter")

    def test_failed_reload_cannot_restart_over_surviving_owned_child(self):
        self.health["loaded"] = False
        (self.cgroup / "cgroup.procs").write_text("999\n")
        def run(command, **kwargs):
            self.assertEqual(command, ["systemctl", "--user", "stop", UNIT])
            self.service_state = dict(self.inactive)
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run) as called:
            with self.assertRaisesRegex(EngineError, "still contains processes"):
                self.bridge.load(MODEL)
            called.assert_called_once()

    def test_wrong_health_after_new_start_is_settled_before_failure_returns(self):
        self.ready.unlink()
        self.service_state = dict(self.inactive)
        self.health["model"] = "another-model"
        calls = []
        def run(command, **kwargs):
            calls.append(command)
            self.assertEqual(command[3], UNIT)
            if command[2] == "start": self.set_ready()
            self.service_state = dict(self.active if command[2] == "start" else self.inactive)
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            with self.assertRaisesRegex(EngineError, "different model"):
                self.bridge.load(MODEL)
        self.assertEqual([command[2] for command in calls], ["start", "stop"])

    def test_inactive_independent_guard_blocks_load_without_service_action(self):
        self.service_state = dict(self.inactive)
        self.guard_state = {"ActiveState": "failed"}
        with mock.patch.object(managed_serving.subprocess, "run") as run:
            with self.assertRaisesRegex(EngineError, "guard is not active"):
                self.bridge.load(MODEL)
            run.assert_not_called()

    def test_source_and_launcher_pin_changes_refuse_load(self):
        for path in (self.source, self.launcher):
            original = path.read_bytes()
            path.write_bytes(original + b"\n")
            try:
                with self.subTest(path=path.name), mock.patch.object(managed_serving.subprocess, "run") as run:
                    with self.assertRaisesRegex(EngineError, "changed"):
                        self.bridge.load(MODEL)
                    run.assert_not_called()
            finally:
                path.write_bytes(original)

    def test_changed_source_still_unloads_exact_registered_unit(self):
        self.source.write_text(self.source.read_text() + "\n")
        def run(command, **kwargs):
            self.assertEqual(command, ["systemctl", "--user", "stop", UNIT])
            self.service_state = dict(self.inactive)
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run) as called:
            result = self.bridge.unload(MODEL)
        called.assert_called_once()
        self.assertEqual(result["state"], "unloaded")
        self.assertIn("registration needs review", result["error"])

    def test_surviving_main_pid_prevents_false_unload_receipt(self):
        self.service_state = {**self.inactive, "MainPID": "999"}
        with mock.patch.object(managed_serving.subprocess, "run", return_value=subprocess.CompletedProcess([], 0)):
            with self.assertRaisesRegex(EngineError, "not settled"):
                self.bridge.unload(MODEL)

    def test_inactive_unit_with_surviving_child_retains_pre_stop_cgroup(self):
        child_group = self.cgroup / "detached-child"
        child_group.mkdir()
        (child_group / "cgroup.procs").write_text("999\n")
        def run(command, **kwargs):
            self.assertEqual(command, ["systemctl", "--user", "stop", UNIT])
            self.service_state = {**self.inactive, "ControlGroup": ""}
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            with self.assertRaisesRegex(EngineError, "still contains processes"):
                self.bridge.unload(MODEL)

    def test_escaped_cgroup_cannot_produce_a_release_receipt(self):
        self.service_state = {**self.active, "ControlGroup": "/../../outside/" + UNIT}
        def run(command, **kwargs):
            self.service_state = {**self.inactive, "ControlGroup": ""}
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            with self.assertRaisesRegex(EngineError, "escaped"):
                self.bridge.unload(MODEL)

    def test_unreadable_existing_cgroup_fails_closed(self):
        (self.cgroup / "cgroup.procs").unlink()
        self.service_state = dict(self.inactive)
        with mock.patch.object(managed_serving.subprocess, "run", return_value=subprocess.CompletedProcess([], 0)):
            with self.assertRaisesRegex(EngineError, "could not be inspected"):
                self.bridge.unload(MODEL)

    def test_already_inactive_unit_with_no_cgroup_can_settle(self):
        self.service_state = {**self.inactive, "ControlGroup": ""}
        with mock.patch.object(managed_serving.subprocess, "run", return_value=subprocess.CompletedProcess([], 0)):
            self.assertEqual(self.bridge.unload(MODEL)["state"], "unloaded")

    def test_start_timeout_preserves_unacknowledged_active_invocation(self):
        self.ready.unlink()
        self.service_state = dict(self.inactive)
        calls = []
        def run(command, **kwargs):
            calls.append(command)
            if command[2] == "start":
                self.service_state = dict(self.active)
                raise subprocess.TimeoutExpired(command, 10)
            self.fail("An unacknowledged active invocation must not be stopped")
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            with self.assertRaisesRegex(EngineError, "cleanup.*unverified") as caught:
                self.bridge.load(MODEL)
        self.assertIsInstance(caught.exception.__cause__, subprocess.TimeoutExpired)
        self.assertEqual([command[2] for command in calls], ["start"])
        self.assertEqual("active", self.service_state["ActiveState"])

    def test_start_timeout_after_proved_release_keeps_original_failure(self):
        self.ready.unlink()
        self.service_state = dict(self.inactive)
        with mock.patch.object(managed_serving.subprocess, "run",
                               side_effect=subprocess.TimeoutExpired("start", 10)) as run:
            with self.assertRaises(subprocess.TimeoutExpired):
                self.bridge.load(MODEL)
        run.assert_called_once()

    def test_failed_start_cleanup_preserves_a_replacement_invocation(self):
        self.ready.unlink()
        self.service_state = dict(self.inactive)
        original_status = self.bridge.status
        calls = []
        def status(mid):
            if calls:
                self.service_state = {**self.active, "InvocationID": "c" * 32, "MainPID": "123456"}
                raise OSError("fixture readiness error")
            return original_status(mid)
        def run(command, **kwargs):
            calls.append(command)
            self.assertEqual("start", command[2], "The replacement invocation must be preserved")
            self.service_state = dict(self.active)
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(self.bridge, "status", side_effect=status), \
                mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            with self.assertRaisesRegex(EngineError, "cleanup.*unverified.*replacement was preserved"):
                self.bridge.load(MODEL)
        self.assertEqual(["start"], [command[2] for command in calls])
        self.assertEqual("c" * 32, self.service_state["InvocationID"])
        self.assertEqual("123456", self.service_state["MainPID"])

    def test_independent_restart_during_stop_cannot_claim_verified_release(self):
        def run(command, **kwargs):
            self.assertEqual(["systemctl", "--user", "stop", UNIT], command)
            self.service_state = {**self.inactive, "InvocationID": "c" * 32}
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            with self.assertRaisesRegex(EngineError, "changed during stop.*unverified"):
                self.bridge._stop_registered_unit(self.profile, expected_invocation="b" * 32)

    def test_start_failure_keeps_uncertain_cleanup_visible(self):
        self.ready.unlink()
        self.service_state = dict(self.inactive)
        def run(command, **kwargs):
            if command[2] == "start":
                self.service_state = dict(self.active)
                raise subprocess.CalledProcessError(1, command)
            self.service_state = {**self.inactive, "MainPID": "999"}
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            with self.assertRaisesRegex(EngineError, "cleanup.*unverified"):
                self.bridge.load(MODEL)

    def test_startup_status_error_stops_captured_unit_before_propagating(self):
        self.ready.unlink()
        self.service_state = dict(self.inactive)
        original_status = self.bridge.status
        calls = []
        def status(mid):
            if calls:
                raise OSError("fixture readiness read failed")
            return original_status(mid)
        def run(command, **kwargs):
            calls.append(command)
            self.assertEqual(UNIT, command[3])
            self.service_state = dict(self.active if command[2] == "start" else self.inactive)
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(self.bridge, "status", side_effect=status), \
                mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            with self.assertRaisesRegex(OSError, "readiness read failed"):
                self.bridge.load(MODEL)
        self.assertEqual(["start", "stop"], [command[2] for command in calls])
        self.assertEqual("inactive", self.service_state["ActiveState"])

    def test_startup_profile_replacement_cannot_redirect_cleanup(self):
        self.ready.unlink()
        self.service_state = dict(self.inactive)
        calls = []
        def run(command, **kwargs):
            calls.append(command)
            self.assertEqual(UNIT, command[3], "Cleanup must not stop the replacement unit")
            if command[2] == "start":
                self.service_state = dict(self.active)
                self.profile["unit"] = "alora-other-owner.service"
                self.save_registry()
            else:
                self.service_state = dict(self.inactive)
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            with self.assertRaisesRegex(EngineError, "registration changed during startup"):
                self.bridge.load(MODEL)
        self.assertEqual(["start", "stop"], [command[2] for command in calls])
        self.assertEqual("alora-other-owner.service", self.bridge._registration(MODEL)["unit"])

    def test_startup_source_change_does_not_leave_started_model_running(self):
        self.ready.unlink()
        self.service_state = dict(self.inactive)
        calls = []
        def run(command, **kwargs):
            calls.append(command)
            self.assertEqual(UNIT, command[3])
            if command[2] == "start":
                self.service_state = dict(self.active)
                self.source.write_text(self.source.read_text() + "\n")
            else:
                self.service_state = dict(self.inactive)
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            with self.assertRaisesRegex(EngineError, "source changed"):
                self.bridge.load(MODEL)
        self.assertEqual(["start", "stop"], [command[2] for command in calls])

    def test_startup_observation_error_keeps_unsettled_cleanup_visible(self):
        self.ready.unlink()
        self.service_state = dict(self.inactive)
        original_status = self.bridge.status
        started = False
        def status(mid):
            if started:
                raise OSError("fixture observation error")
            return original_status(mid)
        def run(command, **kwargs):
            nonlocal started
            if command[2] == "start":
                started = True
                self.service_state = dict(self.active)
            else:
                self.service_state = {**self.inactive, "MainPID": "999"}
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(self.bridge, "status", side_effect=status), \
                mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            with self.assertRaisesRegex(EngineError, "observation error.*cleanup.*unverified"):
                self.bridge.load(MODEL)

    def unused_port(self):
        import socket
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            return listener.getsockname()[1]

    def stale_ready(self, **changes):
        # PID outside Linux's pid_max range; no real process is signalled.
        cfg = {**self.config, "port": self.unused_port()}
        self.set_ready(pid=999999999, bound_port=cfg["port"], **changes)
        self.service_state = dict(self.inactive)
        return cfg

    def test_stale_ready_is_archived_only_after_settled_owned_custody(self):
        cfg = self.stale_ready()
        original = self.ready.read_bytes()
        self.bridge._retire_ready(MODEL, self.profile, cfg)
        self.assertFalse(self.ready.exists())
        archives = list(self.root.glob("ready.json.retired-*"))
        self.assertEqual(1, len(archives))
        self.assertEqual(original, archives[0].read_bytes())

    def test_live_or_foreign_ready_receipt_is_preserved(self):
        for changes in ({"pid": os.getpid()}, {"model_id": "foreign"}, {"bound_host": "0.0.0.0"},
                        {"schema_version": 2}, {"instance_id": "invalid"}, {"pid": True}):
            cfg = {**self.config, "port": self.unused_port()}
            self.set_ready(pid=999999999, bound_port=cfg["port"])
            value = json.loads(self.ready.read_text())
            value.update(changes)
            atomic_json(self.ready, value)
            self.service_state = dict(self.inactive)
            original = self.ready.read_bytes()
            with self.subTest(changes=changes), self.assertRaises(EngineError):
                self.bridge._retire_ready(MODEL, self.profile, cfg)
            self.assertEqual(original, self.ready.read_bytes())
        self.assertEqual([], list(self.root.glob("ready.json.retired-*")))

    def test_malformed_ready_receipt_is_preserved(self):
        self.service_state = dict(self.inactive)
        self.ready.write_text("{invalid")
        with self.assertRaisesRegex(EngineError, "malformed"):
            self.bridge._retire_ready(MODEL, self.profile, self.config)
        self.assertEqual("{invalid", self.ready.read_text())

    def test_stale_ready_cannot_be_retired_over_live_port_or_cgroup_child(self):
        self.set_ready(pid=999999999)
        self.service_state = dict(self.inactive)
        original = self.ready.read_bytes()
        with self.assertRaisesRegex(EngineError, "port is still in use"):
            self.bridge._retire_ready(MODEL, self.profile, self.config)
        self.assertEqual(original, self.ready.read_bytes())
        (self.cgroup / "cgroup.procs").write_text("12345\n")
        with self.assertRaisesRegex(EngineError, "still contains processes"):
            self.bridge._retire_ready(MODEL, self.profile, self.config)
        self.assertEqual(original, self.ready.read_bytes())

    def test_failed_empty_group_uses_only_actual_owned_user_slice(self):
        self.service_state = {"ActiveState": "failed", "MainPID": "0", "ControlGroup": "",
                              "Slice": "app.slice", "Result": "exit-code"}
        parent = f"/user.slice/user-{os.getuid()}.slice/user@{os.getuid()}.service/app.slice"
        def units(name):
            if name == "app.slice":
                return {"ActiveState": "active", "ControlGroup": parent}
            return self.unit(name)
        with mock.patch.object(managed_serving, "unit_state", side_effect=units):
            before = self.bridge._unit(UNIT, recover_empty=True)
            self.bridge._release_proof(UNIT, before, before)
            own = self.cgroup_root / parent.lstrip("/") / UNIT
            own.mkdir(parents=True)
            (own / "cgroup.procs").write_text("12345\n")
            with self.assertRaisesRegex(EngineError, "still contains processes"):
                self.bridge._release_proof(UNIT, before, before)

    def test_failed_empty_group_without_slice_custody_still_refuses_release(self):
        self.service_state = {"ActiveState": "failed", "MainPID": "0", "ControlGroup": ""}
        before = self.bridge._unit(UNIT, recover_empty=True)
        with self.assertRaisesRegex(EngineError, "no verifiable cgroup"):
            self.bridge._release_proof(UNIT, before, before)

    def test_observed_live_group_survives_systemd_clearing_failed_group(self):
        self.bridge._unit(UNIT)
        self.service_state = {"ActiveState": "failed", "MainPID": "0", "ControlGroup": "",
                              "Result": "exit-code"}
        with mock.patch.object(managed_serving.subprocess, "run",
                               return_value=subprocess.CompletedProcess([], 0)):
            self.bridge.unload(MODEL)
        (self.cgroup / "cgroup.procs").write_text("12345\n")
        with mock.patch.object(managed_serving.subprocess, "run",
                               return_value=subprocess.CompletedProcess([], 0)):
            with self.assertRaisesRegex(EngineError, "still contains processes"):
                self.bridge.unload(MODEL)

    def test_failed_start_retains_original_error_after_group_cleared(self):
        self.ready.unlink()
        self.service_state = dict(self.inactive)
        def run(command, **kwargs):
            self.service_state = {"ActiveState": "failed", "MainPID": "0", "ControlGroup": "",
                                  "Result": "exit-code"}
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            with self.assertRaisesRegex(EngineError, "guarded service stopped: exit-code") as caught:
                self.bridge.load(MODEL)
        self.assertNotIn("no verifiable cgroup", str(caught.exception))

    def test_profile_settings_cannot_silently_reduce_context_or_change_adapter(self):
        self.assertEqual(self.bridge.validate_settings(MODEL, {"context_length": 524288})["context"], 524288)
        for settings in ({"context": 8192}, {"gpu": "Other GPU"}, {"adapter": "different"}):
            with self.subTest(settings=settings), self.assertRaises(EngineError):
                self.bridge.validate_settings(MODEL, settings)

    def test_fixed_alora_registration_requires_native_sidecar_before_any_start(self):
        self.config["args"] = self.config["args"][:-2]
        atomic_json(self.source, self.config)
        self.profile["source_sha256"] = self.digest(self.source)
        self.save_registry()
        with mock.patch.object(managed_serving.subprocess, "run") as run:
            with self.assertRaisesRegex(EngineError, "--alora-merged"):
                self.bridge.load(MODEL)
            run.assert_not_called()

    def test_native_sidecar_without_fixed_adapter_cannot_claim_base_only_profile(self):
        self.profile.pop("fixed_adapter")
        self.save_registry()
        with self.assertRaisesRegex(EngineError, "no managed adapter identity"):
            self.bridge.spec(MODEL)

    def test_exported_adapter_and_native_sidecar_keep_distinct_provenance(self):
        self.profile["adapter_path"] = "/models/original-adapter.gguf"
        self.save_registry()
        self.bridge._starting[MODEL] = (
            self.bridge._launch_signature(self.profile, self.config), "b" * 32,
            capture_launch_files(self.config))
        observed = self.bridge.status(MODEL)
        self.assertEqual("loaded", observed["state"])
        self.assertEqual("/models/original-adapter.gguf", observed["adapter_path"])
        self.assertEqual("/models/adapter.safetensors", observed["runtime_adapter_path"])
        self.assertEqual(self.profile["source_sha256"], observed["source_sha256"])
        self.assertEqual(self.profile["launcher_sha256"], observed["launcher_sha256"])

    def test_active_profile_change_cannot_relabel_the_existing_loaded_adapter(self):
        self.assertEqual("loaded", self.bridge.status(MODEL)["state"])
        self.config["args"][-1] = "/models/never-launched-sidecar.f32"
        atomic_json(self.source, self.config)
        self.profile["source_sha256"] = self.digest(self.source)
        self.profile["fixed_adapter"] = "never-loaded-adapter"
        self.save_registry()
        # Recreating Dulche must preserve the same refusal, not forget the old
        # source-to-invocation binding and adopt the new labels on first read.
        for bridge in (self.bridge, managed_serving.ManagedServing(self.root)):
            with self.subTest(recreated=bridge is not self.bridge):
                observed = bridge.status(MODEL)
                self.assertEqual("failed", observed["state"])
                self.assertIsNone(observed["active_adapter"])
                with self.assertRaisesRegex(managed_serving.NativeHealthError, "launch identity differs"):
                    with bridge.generate(MODEL, {"messages": []}):
                        self.fail("Relabelled live model admitted generation")
        self.assertEqual([], self.posts)

    def test_verified_launch_binding_survives_manager_restart(self):
        self.assertEqual("loaded", self.bridge.status(MODEL)["state"])
        restarted = managed_serving.ManagedServing(self.root)
        self.assertEqual("loaded", restarted.status(MODEL)["state"])
        self.assertEqual("fixture-adapter", restarted.status(MODEL)["active_adapter"])

    def test_unverified_legacy_runtime_does_not_acquire_launch_evidence_from_status(self):
        self.bridge._starting.clear()
        with mock.patch.object(managed_serving.subprocess, "run") as run:
            observed = self.bridge.status(MODEL)
        self.assertEqual("failed", observed["state"])
        self.assertIsNone(observed["active_adapter"])
        self.assertIn("unverified", observed["error"])
        self.assertFalse(self.bridge._launch_receipt_path(MODEL).exists())
        run.assert_not_called()

    def test_changed_invocation_or_ready_instance_revokes_old_launch_binding(self):
        self.assertEqual("loaded", self.bridge.status(MODEL)["state"])
        self.service_state["InvocationID"] = "c" * 32
        self.assertEqual("failed", self.bridge.status(MODEL)["state"])
        self.service_state = dict(self.active)
        self.set_ready(instance_id="d" * 32)
        self.assertEqual("failed", self.bridge.status(MODEL)["state"])
        self.assertIsNone(self.bridge.status(MODEL)["active_adapter"])

    def test_special_configuration_file_fails_without_waiting_for_writer(self):
        fifo = self.root / "config.fifo"
        os.mkfifo(fifo, 0o600)
        with self.assertRaisesRegex(EngineError, "owned regular file"):
            managed_serving.private_json(fifo)

    def test_configuration_is_parsed_from_the_exact_hashed_snapshot(self):
        read = managed_serving._private_bytes
        reads = []
        def replacing(path):
            value = read(path)
            if Path(path) == self.source:
                reads.append(path)
                changed = {**self.config, "args": [*self.config["args"]]}
                changed["args"][1] = "/models/not-the-hashed-model.strata"
                atomic_json(self.source, changed)
            return value
        with mock.patch.object(managed_serving, "_private_bytes", side_effect=replacing):
            _, cfg = self.bridge._profile(MODEL)
        self.assertEqual(1, len(reads))
        self.assertEqual(self.config, cfg)
        with self.assertRaisesRegex(EngineError, "source changed"):
            self.bridge.load(MODEL)

    def local_launch_artifacts(self):
        paths = [self.root / name for name in ("base.strata", "sidecar.f32", "native-engine")]
        for path in paths:
            path.write_bytes((path.name + " cpu fixture").encode())
            # These admitted assets must be private even under a native user's
            # group-writable umask; production ownership checks stay unchanged.
            path.chmod(0o600)
        self.config["args"][1] = str(paths[0])
        self.config["args"][-1] = str(paths[1])
        self.config["exe"] = str(paths[2])
        atomic_json(self.source, self.config)
        self.profile["source_sha256"] = self.digest(self.source)
        self.save_registry()
        self.ready.unlink()
        self.service_state = dict(self.inactive)
        return paths

    def test_artifact_changed_during_start_is_not_bound_to_the_ready_wrapper(self):
        base, _, _ = self.local_launch_artifacts()
        calls = []
        def run(command, **kwargs):
            calls.append(command[2])
            if command[2] == "start":
                base.write_bytes(b"changed after launch admission")
                self.set_ready()
                self.service_state = dict(self.active)
            else:
                self.service_state = dict(self.inactive)
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            with self.assertRaisesRegex(EngineError, "artifact changed"):
                self.bridge.load(MODEL)
        self.assertEqual(["start", "stop"], calls)
        self.assertFalse(self.bridge._launch_receipt_path(MODEL).exists())

    def test_post_launch_artifact_change_revokes_loaded_adapter_and_survives_restart(self):
        _, sidecar, _ = self.local_launch_artifacts()
        def run(command, **kwargs):
            self.assertEqual("start", command[2])
            self.set_ready()
            self.service_state = dict(self.active)
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            self.assertEqual("loaded", self.bridge.load(MODEL)["state"])
        receipt = managed_serving.private_json(self.bridge._launch_receipt_path(MODEL))
        self.assertTrue(receipt["artifacts"]["complete"])
        sidecar.write_bytes(b"replacement sidecar")
        for bridge in (self.bridge, managed_serving.ManagedServing(self.root)):
            observed = bridge.status(MODEL)
            self.assertEqual("failed", observed["state"])
            self.assertIsNone(observed["active_adapter"])
            with self.assertRaisesRegex(managed_serving.NativeHealthError, "artifact changed"):
                with bridge.generate(MODEL, {"messages": []}):
                    self.fail("Changed sidecar admitted generation")
        self.assertEqual([], self.posts)

    def test_concurrent_status_cannot_consume_a_partial_launch_inventory(self):
        _, sidecar, _ = self.local_launch_artifacts()
        owner = self
        observed = []
        class InterleavedAdmission(dict):
            def __setitem__(self, key, value):
                super().__setitem__(key, value)
                observed.append(owner.bridge.status(MODEL)["state"])
        self.bridge._starting = InterleavedAdmission()
        def run(command, **kwargs):
            self.assertEqual("start", command[2])
            self.set_ready()
            self.service_state = dict(self.active)
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(managed_serving.subprocess, "run", side_effect=run):
            self.assertEqual("loaded", self.bridge.load(MODEL)["state"])
        self.assertEqual(["loaded"], observed)
        receipt = managed_serving.private_json(self.bridge._launch_receipt_path(MODEL))
        self.assertTrue(receipt["artifacts"]["complete"])
        sidecar.write_bytes(b"changed sidecar after concurrent status")
        self.assertEqual("failed", self.bridge.status(MODEL)["state"])

    def test_status_cannot_mix_a_foreign_description_with_the_verified_launch(self):
        self.assertEqual("loaded", self.bridge.status(MODEL)["state"])
        registered = self.bridge._profile
        original = registered(MODEL)
        foreign_cfg = {**self.config, "args": list(self.config["args"])}
        foreign_cfg["args"][-1] = "/models/never-launched-sidecar.f32"
        foreign_profile = {**self.profile, "source_sha256": "f" * 64}
        reads = []
        def changing(mid):
            reads.append(mid)
            return (foreign_profile, foreign_cfg) if len(reads) == 1 else original
        with mock.patch.object(self.bridge, "_profile", side_effect=changing):
            with self.assertRaisesRegex(EngineError, "registration changed"):
                self.bridge.status(MODEL)
        self.assertEqual("fixture-adapter", self.bridge.status(MODEL)["active_adapter"])

    def test_unsafe_unit_registration_cannot_trigger_stop(self):
        self.profile["unit"] = "unrelated-user-service.service"
        self.save_registry()
        with mock.patch.object(managed_serving.subprocess, "run") as run:
            with self.assertRaises(EngineError): self.bridge.unload(MODEL)
            run.assert_not_called()


if __name__ == "__main__":
    unittest.main()
