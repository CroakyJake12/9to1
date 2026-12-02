"""In-process owner route and monitor integration, not Unix transport qualification.

Real schedule admission and training capability APIs are used. Peer credentials
are supplied by a fixture because this host may forbid Unix socket creation.
No GPU, training worker or registered development recipe executes in this suite.
"""

import json
import os
from pathlib import Path
import struct
import tempfile
import threading
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

from controller import Controller
from daemon import Handler
from state import Fault, State
from task_schedules import TaskSchedules
from test_task_schedules import MockExecutor
from training_api import TrainingApi


class IndependenceApiTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.state = State(directory.name)
        self.addCleanup(self.state.db.close)
        registry = Path(directory.name) / "approved-recipes.json"
        registry.write_text(json.dumps({"check": {"argv": ["/usr/bin/true"], "cwd": directory.name}}))
        registry.chmod(0o600)
        self.jobs = MockExecutor(self.state)
        self.ctx = SimpleNamespace(
            phase="ready", state=self.state, jobs=self.jobs,
            task_schedules=TaskSchedules(self.jobs, clock=lambda: 1000),
            training_api=TrainingApi(self.state),
            external=SimpleNamespace(authorize=lambda _: "fixture-client"),
        )
        disk = patch("jobs.shutil.disk_usage", return_value=SimpleNamespace(free=100 * 2**30))
        disk.start()
        self.addCleanup(disk.stop)

    def call(self, method, path, body=None, key=None):
        handler = Handler.__new__(Handler)
        handler.server = SimpleNamespace(controller=self.ctx)
        handler.command, handler.path = method, path
        handler.headers = {"Idempotency-Key": key} if key else {}
        handler.connection = SimpleNamespace(getsockopt=lambda *_: struct.pack("3i", os.getpid(), os.getuid(), os.getgid()))
        handler._body = lambda: {} if body is None else body
        handler.send_json = lambda code, value: (code, value)
        return handler.handle_api()

    def test_retrieval_catalog_owner_route_is_metadata_only_and_read_only(self):
        import rag
        source = Path(self.state.directory) / "spec.md"
        source.write_text("Private fixture text")
        indexed = rag.index(self.state.directory, "product", [source])
        code, data = self.call("GET", "/v1/rag/corpora")
        self.assertEqual(200, code)
        self.assertEqual(indexed["sha256"], data["corpora"][0]["pin"])
        self.assertEqual("product", data["corpora"][0]["corpus"])
        self.assertNotIn("Private fixture text", json.dumps(data))
        with self.assertRaises(Fault) as error:
            self.call("POST", "/v1/rag/corpora", {"corpus": "product"})
        self.assertEqual(405, error.exception.status)
        with self.assertRaises(Fault) as error:
            self.call("GET", "/v1/external-api/rag/corpora")
        self.assertEqual(404, error.exception.status)

    def schedule_body(self):
        return {"title": "Owner registered check", "interval_seconds": 60,
                "request": {"model": "fixture", "steps": [{"type": "recipe", "name": "check"}]}}

    def create_schedule(self):
        code, value = self.call("POST", "/v1/agents/schedules", self.schedule_body(), "schedule-one")
        self.assertEqual(201, code)
        return value

    def test_schedule_routes_admit_one_durable_occurrence_and_replay_creation(self):
        first = self.create_schedule()
        self.assertEqual(first["id"], self.create_schedule()["id"])
        code, result = self.call("POST", "/v1/agents/schedules/" + first["id"] + "/check-now")
        self.assertEqual(200, code)
        run = result["active_run"]
        self.assertIsNotNone(run)
        self.assertEqual("queued", self.state.status(run)["state"])
        self.call("POST", "/v1/agents/schedules/" + first["id"] + "/check-now")
        self.assertEqual(1, self.state.db.execute("SELECT count(*) FROM runs").fetchone()[0])
        code, listing = self.call("GET", "/v1/agents/schedules?limit=1&offset=0")
        self.assertEqual(200, code)
        self.assertEqual(first["id"], listing["items"][0]["id"])
        self.assertNotIn("request", listing["items"][0])

    def test_drain_blocks_new_schedule_work_but_allows_disable(self):
        created = self.create_schedule()
        route = "/v1/agents/schedules/" + created["id"]
        self.ctx.phase = "draining"
        for path, body in (("/v1/agents/schedules", self.schedule_body()),
                           (route + "/check-now", {}), (route + "/enable", {"enabled": True})):
            with self.subTest(path=path), self.assertRaises(Fault) as error:
                self.call("POST", path, body, "blocked")
            self.assertEqual(503, error.exception.status)
        code, result = self.call("POST", route + "/enable", {"enabled": False})
        self.assertEqual(200, code)
        self.assertFalse(result["enabled"])
        self.assertEqual(200, self.call("GET", route)[0])

    def test_schedule_routes_do_not_fall_through_to_run_controls(self):
        for path in ("/v1/agents/schedules/unknown/stop", "/v1/agents/schedules/unknown/review"):
            with self.subTest(path=path), self.assertRaises(Fault) as error:
                self.call("POST", path)
            self.assertEqual(404, error.exception.status)

    def test_schedule_controls_require_exact_body(self):
        created = self.create_schedule()
        route = "/v1/agents/schedules/" + created["id"]
        for suffix, body in (("/enable", {"enabled": False, "request": {}}),
                             ("/enable", {"enabled": 0}), ("/check-now", {"force": True})):
            with self.subTest(suffix=suffix, body=body), self.assertRaises(Fault) as error:
                self.call("POST", route + suffix, body)
            self.assertEqual(400, error.exception.status)

    def test_training_capability_and_legacy_status_routes_use_actual_facade(self):
        code, result = self.call("GET", "/v1/training/capabilities")
        self.assertEqual(200, code)
        self.assertEqual("dulche-training-api-v1", result["schema"])
        self.assertFalse(result["multi_gpu_training"]["supported"])
        code, result = self.call("GET", "/v1/training/status")
        self.assertEqual(200, code)
        self.assertEqual([], result["jobs"])
        self.assertIn("capabilities", result)

    def test_training_drain_preserves_cooperative_pause_and_cancel(self):
        handler = Mock(return_value=(202, {"cooperative": True}))
        self.ctx.training_api = SimpleNamespace(handle=handler)
        self.ctx.phase = "draining"
        with self.assertRaises(Fault) as error:
            self.call("POST", "/v1/training/jobs", {}, "start")
        self.assertEqual(503, error.exception.status)
        handler.assert_not_called()
        for kind in ("jobs", "cycles"):
            for action in ("pause", "cancel"):
                path = f"/v1/training/{kind}/fixture/{action}"
                code, _ = self.call("POST", path, {}, "control")
                self.assertEqual(202, code)
                handler.assert_called_with("POST", ["training", kind, "fixture", action], {}, {}, "control")

    def test_external_inference_clients_cannot_reach_training_or_schedules(self):
        training = Mock()
        schedules = Mock()
        self.ctx.training_api, self.ctx.task_schedules = training, schedules
        for path in ("/v1/external-api/training/jobs", "/v1/external-api/agents/schedules"):
            with self.subTest(path=path), self.assertRaises(Fault) as error:
                self.call("POST", path, {}, "denied")
            self.assertEqual(404, error.exception.status)
        training.handle.assert_not_called()
        schedules.create.assert_not_called()

    def test_monitor_still_ticks_schedules_after_resource_probe_failure(self):
        finished = threading.Event()
        tick = Mock(side_effect=finished.set)
        fixture = SimpleNamespace(finished=finished, phase="ready", interval=0,
                                  _poll=Mock(side_effect=RuntimeError("probe fixture")),
                                  task_schedules=SimpleNamespace(tick=tick))
        with self.assertLogs("dulche", level="WARNING"):
            Controller._monitor(fixture)
        tick.assert_called_once_with()

    def test_monitor_advances_train_start_intents_after_schedule_failure(self):
        finished = threading.Event()
        training = Mock()
        training.tick.side_effect = finished.set
        fixture = SimpleNamespace(finished=finished, interval=0, phase="ready",
                                  _poll=Mock(side_effect=RuntimeError("probe unavailable")),
                                  task_schedules=SimpleNamespace(tick=Mock(side_effect=RuntimeError("schedule unavailable"))),
                                  training_api=training)
        with self.assertLogs("dulche", level="WARNING"):
            Controller._monitor(fixture)
        training.tick.assert_called_once_with()

    def test_monitor_does_not_admit_train_work_while_upgrading(self):
        finished = threading.Event()
        training = Mock()
        fixture = SimpleNamespace(finished=finished, interval=0, phase="upgrading",
                                  _poll=Mock(side_effect=finished.set),
                                  task_schedules=SimpleNamespace(tick=Mock()),
                                  training_api=training)
        Controller._monitor(fixture)
        training.tick.assert_not_called()

    def test_monitor_does_not_admit_schedules_while_upgrading(self):
        finished = threading.Event()
        tick = Mock()
        fixture = SimpleNamespace(finished=finished, phase="upgrading", interval=0,
                                  _poll=Mock(side_effect=finished.set),
                                  task_schedules=SimpleNamespace(tick=tick))
        Controller._monitor(fixture)
        tick.assert_not_called()


if __name__ == "__main__":
    unittest.main()
