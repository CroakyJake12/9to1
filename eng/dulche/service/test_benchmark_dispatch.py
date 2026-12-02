"""Real scheduler/SQLite and owner-route contracts with CPU-only stream fixtures.

No inference process, hardware guard, listener or model is started. Unix peer
credentials are supplied in-process, so this is not transport qualification.
"""

from contextlib import contextmanager
from copy import deepcopy
import io
import json
import os
import struct
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import benchmarks
from daemon import Handler
from jobs import Scheduler
from state import Fault, State
from test_benchmarks import FakeEngines, Fixture
from test_service import wait


class StreamingEngines(FakeEngines):
    def __init__(self):
        super().__init__()
        self.calls = []
        self.after_response = None
        self.failure = None

    @contextmanager
    def generate(self, model, payload, *, stream, cancel_event):
        self.calls.append((model, deepcopy(payload)))
        if self.failure is not None:
            raise self.failure
        expected = next(expected for _, prompt, expected in benchmarks.CASES
                        if payload["messages"] == [{"role": "user", "content": prompt}])
        packet = {"choices": [{"delta": {"content": json.dumps(expected)}, "finish_reason": "stop"}],
                  "usage": {"completion_tokens": 8, "prompt_tokens": 100, "total_tokens": 108}}
        yield io.BytesIO(b"data: " + json.dumps(packet).encode() + b"\n\ndata: [DONE]\n\n")
        if self.after_response:
            self.after_response(model)


class BenchmarkDispatchTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.state = State(temporary.name)
        self.addCleanup(self.state.db.close)
        disk = patch("jobs.shutil.disk_usage", return_value=SimpleNamespace(free=100 * 2**30))
        disk.start()
        self.addCleanup(disk.stop)
        self.ctx = Fixture()
        self.ctx.engines = self.engines = StreamingEngines()
        self.ctx.state, self.ctx.lock = self.state, self.state.lock
        self.ctx.phase = "ready"
        self.ctx.external = SimpleNamespace(authorize=lambda _: "fixture-external-client")
        self.capacity = 1
        self.prepared, self.recovered = [], []
        self.scheduler = Scheduler(self.state, self.engines,
            lambda mid, **kwargs: self.ctx.permit(mid), lambda _: self.capacity,
            prepare=self.prepare, recover=self.recover)
        self.addCleanup(self.scheduler.shutdown)
        self.ctx.jobs = self.scheduler

    def prepare(self, model):
        self.prepared.append(model)
        return True

    def recover(self, model, error):
        self.recovered.append((model, str(error)))
        return True

    def finish(self, run):
        wait(lambda: self.state.status(run)["state"] in {"completed", "failed", "review"})
        wait(lambda: run not in self.scheduler.active)
        return self.state.status(run, full=True)

    def dispatch(self):
        with self.scheduler.cv:
            self.capacity = 1
            self.scheduler.cv.notify_all()

    def route(self, path, method="GET", body=None):
        handler = Handler.__new__(Handler)
        handler.server = SimpleNamespace(controller=self.ctx)
        handler.path, handler.command, handler.headers = path, method, {}
        handler.connection = SimpleNamespace(getsockopt=lambda *_: struct.pack("3i", os.getpid(), os.getuid(), os.getgid()))
        handler._body = lambda: body
        handler.send_json = lambda code, value: (code, value)
        return handler.handle_api()

    def test_real_scheduler_records_each_before_and_after_and_preserves_binding_pin(self):
        self.engines.inference_management = SimpleNamespace(
            resolve_binding=lambda _: None,
            snapshot_request=lambda mid, payload: {**payload, "adapter_binding_id": ""})
        run = self.ctx.submit()
        info = self.finish(run)
        self.assertEqual("completed", info["state"], info.get("reason"))
        self.assertEqual(2, len(self.engines.calls))
        self.assertEqual(5, self.engines.observations)
        self.assertEqual([], self.prepared)
        self.assertEqual([], self.recovered)
        for answer in info["completed_steps"]:
            evidence = answer["benchmark_observation"]
            self.assertEqual(evidence["before"], evidence["after"])
            self.assertEqual(info["request"]["benchmark_contract_sha256"], evidence["before"]["contract_sha256"])
            self.assertEqual("", evidence["before"]["identity"]["selected_binding_id"])
        result = benchmarks.result(self.ctx, run)
        self.assertTrue(result["quality_gate_passed"])
        self.assertTrue(result["provenance"]["complete"])
        self.assertTrue(result["measurement_valid"], result["measurement_errors"])

    def test_queued_profile_drift_fails_before_generation_without_start_or_recovery(self):
        self.capacity = 0
        run = self.ctx.submit()
        self.engines.rows["base"]["settings"]["context"] = 65536
        self.dispatch()
        info = self.finish(run)
        self.assertEqual("failed", info["state"])
        self.assertIn("changed after admission", info["reason"])
        self.assertEqual([], self.engines.calls)
        self.assertEqual([], self.prepared)
        self.assertEqual([], self.recovered)
        self.assertEqual([], info["completed_steps"])

    def test_cold_after_admission_does_not_invoke_automatic_preparation(self):
        self.capacity = 0
        run = self.ctx.submit()
        self.engines.rows["base"]["state"] = "unloaded"
        self.dispatch()
        self.assertEqual("failed", self.finish(run)["state"])
        self.assertEqual([], self.prepared)
        self.assertEqual([], self.recovered)
        self.assertEqual([], self.engines.calls)

    def test_final_runtime_drift_preserves_failed_stream_without_success_receipt(self):
        self.engines.after_response = lambda mid: self.engines.rows[mid].update(
            benchmark_launch={"pid": 9999, "start_ticks": 8888})
        run = self.ctx.submit("trained")
        info = self.finish(run)
        self.assertEqual("failed", info["state"])
        self.assertEqual(1, len(self.engines.calls))
        self.assertEqual([], self.recovered)
        self.assertEqual([], info["completed_steps"])
        self.assertGreater(self.state.db.execute(
            "SELECT count(*) FROM events WHERE run=? AND kind='chunks'", (run,)).fetchone()[0], 0)
        self.assertFalse(benchmarks.result(self.ctx, run)["quality_gate_passed"])

    def test_benchmark_engine_failure_cannot_restart_the_model(self):
        self.engines.failure = ConnectionError("Synthetic stream connection failure")
        run = self.ctx.submit()
        self.assertEqual("failed", self.finish(run)["state"])
        self.assertEqual(1, len(self.engines.calls))
        self.assertEqual([], self.recovered)
        self.assertEqual([], self.prepared)

    def test_legacy_scheduler_runs_remain_explicitly_without_dispatch_evidence(self):
        legacy = Fixture()
        pending = legacy.submit()
        request = legacy.runs[pending]["request"]
        request.pop("benchmark_contract")
        request.pop("benchmark_contract_sha256")
        run = self.scheduler.create(request)
        info = self.finish(run)
        self.assertEqual("completed", info["state"])
        self.assertTrue(all("benchmark_observation" not in answer for answer in info["completed_steps"]))
        self.assertFalse(benchmarks.result(self.ctx, run)["provenance"]["complete"])

    def test_compare_owner_route_reads_completed_receipts_without_new_execution(self):
        a = self.ctx.submit()
        self.finish(a)
        b = self.ctx.submit("trained")
        self.finish(b)
        before = (len(self.engines.calls), self.engines.observations)
        self.ctx.phase = "draining"  # Reading a comparison remains possible.
        status, value = self.route("/v1/benchmarks/compare", "POST", {"baseline": a, "candidate": b})
        self.assertEqual(200, status)
        self.assertTrue(value["comparable"], value["reasons"])
        self.assertEqual(a, value["baseline"]["id"])
        self.assertEqual(b, value["candidate"]["id"])
        self.assertEqual(before, (len(self.engines.calls), self.engines.observations))
        json.dumps(value, allow_nan=False)

    def test_compare_route_validates_body_method_ids_and_external_scope(self):
        for body in (None, [], {}, {"baseline": "a"}, {"baseline": "a", "candidate": True},
                     {"baseline": "a", "candidate": ""}, {"baseline": "a", "candidate": " "},
                     {"baseline": "a", "candidate": "b", "override": True},
                     {"baseline": "same", "candidate": "same"}):
            with self.subTest(body=body), self.assertRaises(Fault) as error:
                self.route("/v1/benchmarks/compare", "POST", body)
            self.assertEqual(400, error.exception.status)
        with self.assertRaises(Fault) as error:
            self.route("/v1/benchmarks/compare", "POST", {"baseline": "missing-a", "candidate": "missing-b"})
        self.assertEqual(404, error.exception.status)
        with self.assertRaises(Fault) as error:
            self.route("/v1/benchmarks/compare")
        self.assertEqual(405, error.exception.status)
        with self.assertRaises(Fault) as error:
            self.route("/v1/external-api/benchmarks/compare", "POST", {"baseline": "a", "candidate": "b"})
        self.assertEqual(404, error.exception.status)
        self.assertEqual([], self.state.recent())

    def test_compare_route_returns_reasons_without_ratios_for_unfinished_runs(self):
        self.capacity = 0
        a, b = self.ctx.submit(), self.ctx.submit("trained")
        code, value = self.route("/v1/benchmarks/compare", "POST", {"baseline": a, "candidate": b})
        self.assertEqual(200, code)
        self.assertFalse(value["comparable"])
        self.assertTrue(value["reasons"])
        self.assertEqual({}, value["deltas"])
        self.assertEqual([], self.engines.calls)


if __name__ == "__main__":
    unittest.main()
