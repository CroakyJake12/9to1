"""Real SQLite/process tests for durable task recovery; inference is a CPU fixture."""

import contextlib
import errno
import io
import json
from pathlib import Path
import sys
import tempfile
import threading
import time
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from jobs import Scheduler
from run_recovery import normalize_policy, RunRecovery
from state import Fault, State
from engine_profiles import EngineHTTPError
from test_service import wait


class Engine:
    def __init__(self, failures=0):
        self.calls, self.failures = [], failures

    @contextlib.contextmanager
    def generate(self, model, payload, *, stream, cancel_event):
        self.calls.append(payload["messages"][-1]["content"])
        if self.failures:
            self.failures -= 1
            raise ConnectionError("Transient fixture disconnect")
        yield io.BytesIO(b'{"choices":[{"message":{"content":"done"}}]}')


class RecoveryTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.state = State(self.temp.name)
        self.addCleanup(self.state.db.close)
        self.disk = patch("jobs.shutil.disk_usage", return_value=SimpleNamespace(free=100 * 2**30))
        self.disk.start()
        self.addCleanup(self.disk.stop)
        self.engine = Engine()
        self.schedulers = []
        self.addCleanup(self.close_schedulers)

    def close_schedulers(self):
        for scheduler in reversed(self.schedulers):
            scheduler.shutdown()

    def scheduler(self, *, prepare=None):
        scheduler = Scheduler(self.state, self.engine, lambda *a, **k: None, lambda _: 1, prepare=prepare)
        self.schedulers.append(scheduler)
        return scheduler

    def request(self, **extra):
        return {"kind": "agent", "model": "fixture", "objective": "finish fixture",
                "recovery": {"resume_on_restart": True, "max_retries": 2, "backoff_seconds": 0.05},
                "steps": [{"type": "generate", "payload": {"messages": [{"role": "user", "content": "next"}]}}],
                **extra}

    def seed(self, run, request=None, *, state="running", reason=None, step=0):
        request = request or self.request()
        now = time.time()
        self.state.db.execute(
            "INSERT INTO runs(id,request,model,state,reason,step,created,updated) VALUES(?,?,?,?,?,?,?,?)",
            (run, json.dumps(request), "fixture", state, reason, step, now, now),
        )

    def finished(self, run):
        return wait(lambda: self.state.status(run)["state"] in {"completed", "failed", "review"})

    def register(self, name, argv, *, safe=False):
        path = Path(self.temp.name) / "approved-recipes.json"
        entries = json.loads(path.read_text()) if path.exists() else {}
        entries[name] = {"argv": argv, "cwd": self.temp.name, "timeout_s": 5, "retry_safe": safe}
        path.write_text(json.dumps(entries))
        path.chmod(0o600)

    def test_new_agents_freeze_defaults_without_upgrading_legacy_or_chat(self):
        request = self.request()
        del request["recovery"]
        normalized = normalize_policy(request)
        self.assertTrue(normalized["recovery"]["resume_on_restart"])
        self.assertNotIn("recovery", request)
        self.assertNotIn("recovery", normalize_policy({**request, "kind": "chat"}))
        self.seed("old", request)
        RunRecovery(self.state).restore()
        self.assertEqual("checkpointed", self.state.status("old")["state"])

    def test_invalid_policies_do_not_admit_or_break_restart(self):
        for policy in ({"max_retries": True}, {"max_retries": 9}, {"backoff_seconds": float("nan")},
                       {"backoff_seconds": 10**400}, {"backoff_seconds": -(10**400)},
                       {"resume_on_restart": "yes"}, {"unknown": True}, []):
            with self.subTest(policy=policy), self.assertRaises(Fault):
                normalize_policy(self.request(recovery=policy))
        self.seed("historic", self.request(recovery={"max_retries": "all"}))
        self.seed("null", self.request(recovery=None))
        self.seed("partial-policy", self.request(recovery={"resume_on_restart": True}))
        self.seed("overflow-delay", self.request(recovery={
            "resume_on_restart": True, "max_retries": 1, "backoff_seconds": 10**400}))
        RunRecovery(self.state).restore()
        for run in ("historic", "null", "partial-policy", "overflow-delay"):
            self.assertEqual("checkpointed", self.state.status(run)["state"])

    def test_invalid_schedule_timestamps_return_client_errors_without_admission(self):
        scheduler = self.scheduler()
        for when in (-1, float("inf"), float("nan"), 10**400, 253402300800):
            with self.subTest(when=when), self.assertRaises(Fault) as raised:
                scheduler.create(self.request(not_before=when))
            self.assertEqual(400, raised.exception.status)
        self.assertEqual([], self.state.recent())
        run = scheduler.create(self.request(not_before=253402300799))
        self.assertEqual("queued", self.state.status(run)["state"])
        self.assertEqual([], self.engine.calls)

    def test_low_disk_allows_exact_retained_run_lookup_but_not_new_admission(self):
        scheduler = self.scheduler()
        request = self.request(not_before=253402300799)
        run = scheduler.create(request, "durable-objective")
        original = self.state.status(run, full=True)
        event_count = len(self.state.events(run))
        # Simulate the state-volume admission threshold in a disposable SQLite DB.
        # This is a replay lookup, not authority to start a new task or recipe.
        with patch("jobs.shutil.disk_usage", return_value=SimpleNamespace(free=49 * 2**30)):
            self.assertEqual(run, scheduler.create(request, "durable-objective"))
            with self.assertRaises(Fault) as mismatch:
                scheduler.create({**request, "objective": "different objective"}, "durable-objective")
            self.assertEqual(409, mismatch.exception.status)
            with self.assertRaises(Fault) as new:
                scheduler.create(request, "new-objective")
            self.assertEqual(507, new.exception.status)
            with self.assertRaises(Fault) as unkeyed:
                scheduler.create(request)
            self.assertEqual(507, unkeyed.exception.status)
        self.assertEqual(original, self.state.status(run, full=True))
        self.assertEqual(event_count, len(self.state.events(run)))
        self.assertEqual(1, self.state.db.execute("SELECT COUNT(*) FROM runs").fetchone()[0])
        self.assertEqual([], self.engine.calls)

    def test_recipe_low_disk_rejects_before_dispatch_then_real_resume_runs_once(self):
        marker = Path(self.temp.name) / "recipe-effects"
        self.register("write-marker", [sys.executable, "-c",
            "import sys;open(sys.argv[1], 'a').write('x')", str(marker)])
        scheduler = self.scheduler()
        request = scheduler.prepare(self.request(
            recovery={"resume_on_restart": True, "max_retries": 0, "backoff_seconds": 0.05},
            steps=[{"type": "recipe", "name": "write-marker"}]))
        # At 55 GiB the ordinary job admission reserve is satisfied, but the
        # existing recipe execution floor is not. Never start a process which
        # the running guard would immediately stop, or record uncertain effects.
        with patch("jobs.shutil.disk_usage", return_value=SimpleNamespace(free=55 * 2**30)):
            run = scheduler.create(request, "disk-recipe")
            self.finished(run)
        self.assertFalse(any(event["kind"] == "dispatch" for event in self.state.events(run)))
        self.assertFalse(marker.exists())
        self.assertEqual("failed", self.state.status(run)["state"])
        self.assertIn("storage floor", self.state.status(run)["reason"])
        self.assertEqual(0, self.state.status(run)["step"])
        # Restore the test capacity report and explicitly resume the same run.
        # This launches a real approved process in a disposable directory.
        wait(lambda: run not in scheduler.active)
        scheduler.resume(run)
        self.finished(run)
        self.assertEqual("completed", self.state.status(run)["state"])
        self.assertEqual("x", marker.read_text())
        self.assertEqual(1, len([event for event in self.state.events(run) if event["kind"] == "dispatch"]))
        self.assertEqual(0, self.state.status(run, full=True)["completed_steps"][0]["exit_code"])
        self.assertEqual([], self.engine.calls)

    def test_restart_resumes_only_unfinished_steps(self):
        request = self.request()
        request["steps"].insert(0, {"type": "generate", "payload": {"messages": [{"role": "user", "content": "first"}]}})
        self.seed("restart", request, step=1)
        self.state.db.execute("INSERT INTO steps VALUES('restart',0,?)", ('{"receipt":"retained"}',))
        scheduler = self.scheduler()
        self.finished("restart")
        self.assertEqual("completed", self.state.status("restart")["state"])
        self.assertEqual(["next"], self.engine.calls)
        self.assertEqual({"receipt": "retained"}, self.state.status("restart", full=True)["completed_steps"][0])

    def test_restart_reconciles_exact_final_receipts_without_retry_authority(self):
        request = self.request(recovery={
            "resume_on_restart": False, "max_retries": 0, "backoff_seconds": 2.0})
        request["steps"] *= 2
        receipt = {"choices": [{"message": {"content": "durable result"}}]}
        for before, reason in (("running", None), ("checkpointed", "Service shutdown checkpoint")):
            run = "receipted-" + before
            self.seed(run, request, state=before, reason=reason, step=2)
            self.state.db.executemany("INSERT INTO steps VALUES(?,?,?)", [
                (run, number, json.dumps(receipt)) for number in range(2)])
            RunRecovery(self.state).restore()
            result = self.state.status(run, full=True)
            self.assertEqual("completed", result["state"])
            self.assertIsNone(result["reason"])
            self.assertEqual([receipt, receipt], result["completed_steps"])
            self.assertNotIn("recovery", result)
        self.assertEqual([], self.engine.calls)

    def test_step_counter_alone_cannot_prove_completion(self):
        request = self.request(recovery={
            "resume_on_restart": True, "max_retries": 0, "backoff_seconds": 2.0})
        request["steps"] *= 2
        for index, numbers in enumerate(([], [0], [1, 2], [-1, 0, 1])):
            run = "incomplete-receipts-" + str(index)
            self.seed(run, request, step=2)
            self.state.db.executemany("INSERT INTO steps VALUES(?,?,?)", [
                (run, number, '{"receipt":"fixture"}') for number in numbers])
            RunRecovery(self.state).restore()
            self.assertEqual("checkpointed", self.state.status(run)["state"])

    def test_final_receipts_do_not_override_explicit_stops_or_uncertain_actions(self):
        request = self.request()
        for run, before, reason, expected in (
                ("stopped-done", "stopped", "Emergency stop", "stopped"),
                ("paused-done", "checkpointed", "Model suspended", "checkpointed"),
                ("review-done", "review", "Operator review required", "review"),
                ("uncertain-done", "running", "recipe dispatched", "review")):
            self.seed(run, request, state=before, reason=reason, step=1)
            self.state.db.execute("INSERT INTO steps VALUES(?,?,?)", (run, 0, '{"receipt":"fixture"}'))
            RunRecovery(self.state).restore()
            self.assertEqual(expected, self.state.status(run)["state"])
        self.assertEqual([], self.engine.calls)

    def test_partial_stream_and_uncertain_recipe_are_not_replayed(self):
        self.seed("partial")
        attempt = self.state.begin_generation("partial", 0)
        self.state.record("partial", attempt, "chunks", [{"partial": "visible"}])
        self.seed("tool", reason="recipe dispatched")
        RunRecovery(self.state).restore()
        self.assertEqual("checkpointed", self.state.status("partial")["state"])
        self.assertEqual("review", self.state.status("tool")["state"])

    def test_stop_and_manual_pause_win_over_restart(self):
        self.seed("stopped", state="stopped", reason="Emergency stop")
        self.seed("manual", state="checkpointed", reason="Model suspended")
        self.seed("running")
        self.state.set("stop_all", True)
        RunRecovery(self.state).restore()
        self.assertEqual("stopped", self.state.status("stopped")["state"])
        self.assertEqual("Model suspended", self.state.status("manual")["reason"])
        self.assertEqual("checkpointed", self.state.status("running")["state"])

    def test_repeated_restart_cannot_reset_persisted_retry_budget(self):
        self.seed("crashing")
        recovery = RunRecovery(self.state)
        for count in (1, 2):
            recovery.restore()
            self.assertEqual("queued", self.state.status("crashing")["state"])
            self.assertEqual(count, self.state.status("crashing")["recovery"]["retries"])
            self.state.db.execute("UPDATE runs SET state='running',reason=NULL WHERE id='crashing'")
        recovery.restore()
        self.assertEqual("checkpointed", self.state.status("crashing")["state"])
        self.assertIn("budget exhausted", self.state.status("crashing")["reason"])

    def test_shutdown_during_retry_backoff_preserves_admitted_retry_and_due_time(self):
        self.engine.failures = 1
        scheduler = self.scheduler()
        request = self.request(recovery={
            "resume_on_restart": True, "max_retries": 1, "backoff_seconds": 300.0})
        run = scheduler.create(request, "shutdown-backoff")
        wait(lambda: self.state.status(run)["state"] == "queued"
             and "recovery" in self.state.status(run))
        expected = self.state.status(run)["recovery"]
        self.assertEqual(1, expected["retries"])
        scheduler.shutdown()
        self.assertEqual("Service shutdown queued checkpoint", self.state.status(run)["reason"])

        reopened = State(self.temp.name)
        replacement = None
        try:
            replacement = Scheduler(reopened, self.engine, lambda *a, **k: None, lambda _: 1)
            self.assertEqual("queued", reopened.status(run)["state"])
            self.assertEqual(expected, reopened.status(run)["recovery"])
            self.assertEqual(1, len(self.engine.calls))
            # Advance only this saved ticket's deadline; no wall-clock wait is
            # needed to prove its one already-admitted retry executes exactly once.
            with replacement.cv, reopened.transaction() as db:
                db.execute("UPDATE run_recovery SET retry_at=0 WHERE run=?", (run,))
                replacement.cv.notify_all()
            wait(lambda: reopened.status(run)["state"] == "completed")
            self.assertEqual(2, len(self.engine.calls))
            self.assertNotIn("recovery", reopened.status(run))
        finally:
            if replacement is not None:
                replacement.shutdown()
            reopened.db.close()

    def test_shutdown_queued_work_resumes_only_with_saved_opt_in(self):
        for resume, expected in ((True, "queued"), (False, "checkpointed")):
            run = "queued-" + str(resume)
            self.seed(run, self.request(recovery={
                "resume_on_restart": resume, "max_retries": 0, "backoff_seconds": 2.0}),
                state="checkpointed", reason="Service shutdown queued checkpoint")
            RunRecovery(self.state).restore()
            self.assertEqual(expected, self.state.status(run)["state"])
            self.assertNotIn("recovery", self.state.status(run))

    def test_model_recovery_never_overrides_permission_or_validation_error(self):
        self.seed("permission")
        for code in (400, 401, 403, 409, 422):
            with self.subTest(code=code):
                self.assertFalse(RunRecovery(self.state).retry(
                    "permission", Fault(code, "Restriction"), phase="inference", engine_recovering=True))
        self.assertNotIn("recovery", self.state.status("permission"))

    def test_admission_failure_between_steps_preserves_completed_receipt(self):
        request = self.request()
        request["steps"] *= 2
        checks = []
        def permit(*args, **kwargs):
            checks.append(True)
            # creation, dispatch, first step, then admission of the second step
            if len(checks) == 4:
                raise Fault(503, "Transient availability change")
        scheduler = Scheduler(self.state, self.engine, permit, lambda _: 1)
        self.schedulers.append(scheduler)
        run = scheduler.create(request, "between")
        self.finished(run)
        self.assertEqual("completed", self.state.status(run)["state"])
        self.assertEqual(2, len(self.engine.calls))
        retries = [e for e in self.state.events(run) if e["kind"] == "retry_scheduled"]
        self.assertEqual(1, retries[0]["data"]["step"])

    def test_transient_generation_retry_is_bounded_and_journaled(self):
        self.engine.failures = 9
        scheduler = self.scheduler()
        run = scheduler.create(self.request(), "bounded")
        self.finished(run)
        self.assertEqual("failed", self.state.status(run)["state"])
        self.assertEqual(3, len(self.engine.calls))
        events = [e for e in self.state.events(run) if e["kind"] == "retry_scheduled"]
        self.assertEqual([1, 2], [e["data"]["attempt"] for e in events])

    def test_healthy_busy_backend_is_retried_without_restarting_it(self):
        original = self.engine.generate
        failures = [True]
        @contextlib.contextmanager
        def generate(*args, **kwargs):
            if failures:
                failures.pop()
                raise EngineHTTPError(503, "Busy fixture")
            with original(*args, **kwargs) as reply:
                yield reply
        self.engine.generate = generate
        scheduler = self.scheduler()
        run = scheduler.create(self.request(), "healthy-busy")
        self.finished(run)
        self.assertEqual("completed", self.state.status(run)["state"])
        self.assertEqual(1, len([e for e in self.state.events(run) if e["kind"] == "retry_scheduled"]))

    def test_healthy_backend_permission_refusal_is_not_retried(self):
        calls = []
        @contextlib.contextmanager
        def generate(*args, **kwargs):
            calls.append(True)
            raise EngineHTTPError(403, "Denied fixture")
            yield  # Context-manager protocol; unreachable by design.
        self.engine.generate = generate
        scheduler = self.scheduler()
        run = scheduler.create(self.request(), "healthy-denied")
        self.finished(run)
        self.assertEqual("failed", self.state.status(run)["state"])
        self.assertEqual(1, len(calls))
        self.assertFalse(any(e["kind"] == "retry_scheduled" for e in self.state.events(run)))

    def test_transient_admission_failure_retains_same_task(self):
        calls = []
        def prepare(model):
            calls.append(model)
            if len(calls) == 1:
                raise Fault(503, "Service temporarily reconnecting")
            return True
        scheduler = self.scheduler(prepare=prepare)
        run = scheduler.create(self.request(), "admission")
        self.finished(run)
        self.assertEqual("completed", self.state.status(run)["state"])
        self.assertEqual(1, len(self.engine.calls))
        self.assertEqual(2, len(calls))

    def test_worker_start_exhaustion_preserves_retry_across_restart_and_unrelated_progress(self):
        scheduler = self.scheduler()
        original_start = threading.Thread.start
        rejected = []
        def start(thread):
            if thread.name.startswith("dulche-") and thread.name != "dulche-dispatch" and not rejected:
                rejected.append(thread._args[1])
                raise RuntimeError("can't start new thread")
            return original_start(thread)
        request = self.request(recovery={
            "resume_on_restart": True, "max_retries": 1, "backoff_seconds": 300.0})
        with patch("jobs.threading.Thread.start", start):
            run = scheduler.create(request, "start-exhaustion")
            wait(lambda: self.state.status(run).get("recovery", {}).get("retries") == 1)
        self.assertTrue(scheduler.thread.is_alive())
        self.assertNotIn(run, scheduler.active)
        self.assertFalse(rejected[0]["admitted"])
        self.assertTrue(rejected[0]["cancel"].is_set())
        self.assertTrue(rejected[0]["finished"].is_set())
        self.assertEqual([], self.engine.calls)
        self.assertEqual(request, self.state.status(run, full=True)["request"])
        expected = self.state.status(run)["recovery"]

        other = self.request(steps=[{"type": "generate", "payload": {
            "messages": [{"role": "user", "content": "unrelated"}]}}])
        unrelated = scheduler.create(other, "unrelated")
        self.finished(unrelated)
        self.assertEqual("completed", self.state.status(unrelated)["state"])
        self.assertEqual(["unrelated"], self.engine.calls)
        scheduler.shutdown()

        reopened = State(self.temp.name)
        replacement = None
        try:
            replacement = Scheduler(reopened, self.engine, lambda *a, **k: None, lambda _: 1)
            self.assertEqual("queued", reopened.status(run)["state"])
            self.assertEqual(expected, reopened.status(run)["recovery"])
            with replacement.cv, reopened.transaction() as db:
                db.execute("UPDATE run_recovery SET retry_at=0 WHERE run=?", (run,))
                replacement.cv.notify_all()
            wait(lambda: reopened.status(run)["state"] == "completed")
            self.assertEqual(["unrelated", "next"], self.engine.calls)
            self.assertEqual(1, len(reopened.status(run, full=True)["completed_steps"]))
            self.assertEqual(1, len([event for event in reopened.events(run)
                                     if event["kind"] == "worker_start_failed"]))
        finally:
            if replacement is not None:
                replacement.shutdown()
            reopened.db.close()

    def test_worker_start_exhaustion_cannot_reset_or_exceed_the_retry_budget(self):
        scheduler = self.scheduler()
        original_start = threading.Thread.start
        attempts = []
        def start(thread):
            if thread.name.startswith("dulche-") and thread.name != "dulche-dispatch":
                attempts.append(thread._args[1])
                raise RuntimeError("can't start new thread")
            return original_start(thread)
        with patch("jobs.threading.Thread.start", start):
            run = scheduler.create(self.request(), "exhausted-starts")
            self.finished(run)
        self.assertEqual("failed", self.state.status(run)["state"])
        self.assertEqual(3, len(attempts))
        self.assertEqual(2, self.state.status(run)["recovery"]["retries"])
        self.assertTrue(scheduler.thread.is_alive())
        self.assertNotIn(run, scheduler.active)
        self.assertEqual([], self.engine.calls)
        self.assertTrue(all(not control["admitted"] and control["cancel"].is_set() for control in attempts))

    def test_worker_start_permission_failure_is_not_retried(self):
        scheduler = self.scheduler()
        original_start = threading.Thread.start
        attempts = []
        def start(thread):
            if thread.name.startswith("dulche-") and thread.name != "dulche-dispatch":
                attempts.append(thread.name)
                raise PermissionError(errno.EPERM, "fixture thread creation denied")
            return original_start(thread)
        with patch("jobs.threading.Thread.start", start):
            run = scheduler.create(self.request(), "denied-thread")
            self.finished(run)
        self.assertEqual("failed", self.state.status(run)["state"])
        self.assertEqual(1, len(attempts))
        self.assertNotIn("recovery", self.state.status(run))
        self.assertEqual([], self.engine.calls)

    def test_explicit_stop_survives_restart_after_failed_worker_start(self):
        scheduler = self.scheduler()
        original_start = threading.Thread.start
        def start(thread):
            if thread.name.startswith("dulche-") and thread.name != "dulche-dispatch":
                raise RuntimeError("can't start new thread")
            return original_start(thread)
        request = self.request(recovery={
            "resume_on_restart": True, "max_retries": 1, "backoff_seconds": 300.0})
        with patch("jobs.threading.Thread.start", start):
            run = scheduler.create(request, "stop-rejected-start")
            wait(lambda: "recovery" in self.state.status(run))
        receipt = scheduler.request_stop(run).wait(0)
        self.assertEqual("stopped", receipt["state"])
        self.assertTrue(receipt["settled"])
        scheduler.shutdown()
        reopened = State(self.temp.name)
        try:
            RunRecovery(reopened).restore()
            self.assertEqual("stopped", reopened.status(run)["state"])
            self.assertEqual([], self.engine.calls)
            self.assertFalse(any(event["kind"] in {"generation_start", "dispatch"}
                                 for event in reopened.events(run)))
        finally:
            reopened.db.close()

    def late_worker_start(self, *, recipe):
        late_release, late_finished, executing, release = (threading.Event() for _ in range(4))
        first, threads = [], []
        original_start = threading.Thread.start
        original_generate = self.engine.generate
        marker = Path(self.temp.name) / "effects.txt"
        gate = Path(self.temp.name) / "release-child"
        @contextlib.contextmanager
        def generate(*args, **kwargs):
            with original_generate(*args, **kwargs) as reply:
                executing.set()
                if not release.wait(5):
                    raise TimeoutError("fixture release was not signalled")
                yield reply
        self.engine.generate = generate
        def start(thread):
            if thread.name.startswith("dulche-") and thread.name != "dulche-dispatch" and not first:
                first.append(thread._args[1])
                target = thread._target
                def late(*args, **kwargs):
                    try:
                        if not late_release.wait(5):
                            raise TimeoutError("fixture late entry was not released")
                        target(*args, **kwargs)
                    finally:
                        late_finished.set()
                thread._target = late
                threads.append(thread)
                original_start(thread)
                raise RuntimeError("fixture start returned an error after creating a late thread")
            return original_start(thread)
        scheduler = self.scheduler()
        request = self.request()
        if recipe:
            self.register("one-effect", [sys.executable, "-c",
                "import pathlib,sys,time\n"
                "with pathlib.Path(sys.argv[1]).open('a') as f: f.write('one effect\\n')\n"
                "while not pathlib.Path(sys.argv[2]).exists(): time.sleep(0.01)\n",
                str(marker), str(gate)])
            request = self.request(steps=[{"type": "recipe", "name": "one-effect"}])
        try:
            with patch("jobs.threading.Thread.start", start):
                run = scheduler.create(scheduler.prepare(request), "late-start")
                if recipe:
                    wait(lambda: marker.exists() and marker.read_text() == "one effect\n")
                else:
                    self.assertTrue(executing.wait(3))
                with scheduler.cv:
                    replacement = scheduler.active[run]
                    self.assertIsNot(replacement, first[0])
                    self.assertTrue(replacement["admitted"])
                    self.assertFalse(first[0]["admitted"])
                    self.assertTrue(first[0]["cancel"].is_set())
                late_release.set()
                self.assertTrue(late_finished.wait(2))
                with scheduler.cv:
                    self.assertIs(scheduler.active[run], replacement)
                    self.assertFalse(replacement["finished"].is_set())
                self.assertEqual([] if recipe else ["next"], self.engine.calls)
                if recipe:
                    self.assertEqual("one effect\n", marker.read_text())
                release.set()
                gate.write_text("release")
                self.finished(run)
            status = self.state.status(run, full=True)
            self.assertEqual("completed", status["state"])
            self.assertEqual(1, len(status["completed_steps"]))
            self.assertEqual(1, len([event for event in self.state.events(run)
                                     if event["kind"] == ("dispatch" if recipe else "generation_start")]))
        finally:
            late_release.set()
            release.set()
            gate.write_text("release")
            for thread in threads:
                thread.join(timeout=2)

    def test_late_rejected_worker_cannot_generate_or_retire_its_replacement(self):
        self.late_worker_start(recipe=False)

    def test_late_rejected_worker_cannot_dispatch_a_tool_or_retire_its_replacement(self):
        self.late_worker_start(recipe=True)

    def test_retry_timestamp_survives_reopened_database(self):
        self.seed("waiting")
        recovery = RunRecovery(self.state)
        self.assertTrue(recovery.retry("waiting", TimeoutError("wait"), phase="inference"))
        expected = self.state.status("waiting")["recovery"]
        reopened = State(self.temp.name)
        try:
            self.assertEqual(expected, reopened.status("waiting")["recovery"])
            self.assertEqual("queued", reopened.status("waiting")["state"])
        finally:
            reopened.db.close()

    def test_missing_executable_uses_pinned_alternative_once(self):
        self.register("missing", [str(Path(self.temp.name) / "absent-tool")])
        self.register("fallback", [sys.executable, "-c", "print('recovered')"], safe=True)
        scheduler = self.scheduler()
        request = self.request(steps=[{"type": "recipe", "name": "missing", "alternatives": [{"name": "fallback"}]}])
        run = scheduler.create(scheduler.prepare(request), "fallback")
        self.finished(run)
        status = self.state.status(run, full=True)
        self.assertEqual("completed", status["state"])
        self.assertEqual("fallback", status["completed_steps"][0]["recipe"])
        self.assertEqual(1, len([e for e in self.state.events(run) if e["kind"] == "dispatch_failed"]))

    def test_invalid_recipe_input_fails_before_dispatch_without_uncertain_review(self):
        self.register("fixture-tool", [sys.executable, "-c", "print('never dispatched')"])
        scheduler = self.scheduler()
        request = self.request(steps=[{
            "type": "recipe", "name": "fixture-tool", "input_from_step": 0}])
        with patch("jobs.subprocess.Popen") as launch:
            run = scheduler.create(scheduler.prepare(request), "invalid-input")
            self.finished(run)
        launch.assert_not_called()
        result = self.state.status(run)
        self.assertEqual("failed", result["state"])
        self.assertIn("Input must refer to an earlier completed step", result["reason"])
        self.assertFalse(any(event["kind"] in {"dispatch", "dispatch_failed"}
                             for event in self.state.events(run)))

    def test_failed_safe_recipe_uses_alternative_but_uncertain_tool_does_not(self):
        self.register("compile", [sys.executable, "-c", "raise SystemExit(1)"], safe=True)
        self.register("unsafe", [sys.executable, "-c", "raise SystemExit(1)"])
        self.register("alternate", [sys.executable, "-c", "print('alternate strategy')"], safe=True)
        scheduler = self.scheduler()
        for name, expected in (("compile", "completed"), ("unsafe", "review")):
            request = self.request(steps=[{"type": "recipe", "name": name, "alternatives": [{"name": "alternate"}]}])
            run = scheduler.create(scheduler.prepare(request), name)
            self.finished(run)
            self.assertEqual(expected, self.state.status(run)["state"])
        self.assertEqual(3, len(list((Path(self.temp.name) / "logs").glob("*.log"))))

    def test_no_alternative_does_not_repeat_unchanged_failed_build(self):
        self.register("compile", [sys.executable, "-c", "raise SystemExit(1)"], safe=True)
        scheduler = self.scheduler()
        run = scheduler.create(scheduler.prepare(self.request(steps=[{"type": "recipe", "name": "compile"}])), "once")
        self.finished(run)
        self.assertEqual("failed", self.state.status(run)["state"])
        self.assertEqual(1, len(list((Path(self.temp.name) / "logs").glob("*.log"))))

    def test_changed_alternative_registry_cannot_expand_admitted_authority(self):
        self.register("missing", [str(Path(self.temp.name) / "absent-tool")])
        self.register("fallback", [sys.executable, "-c", "print('original')"], safe=True)
        scheduler = self.scheduler()
        request = scheduler.prepare(self.request(steps=[{"type": "recipe", "name": "missing", "alternatives": [{"name": "fallback"}]}]))
        self.register("fallback", [sys.executable, "-c", "print('changed')"], safe=True)
        run = scheduler.create(request, "changed")
        self.finished(run)
        self.assertEqual("failed", self.state.status(run)["state"])
        self.assertIn("registered recipe changed", self.state.status(run)["reason"])
        self.assertEqual(1, len(list((Path(self.temp.name) / "logs").glob("*.log"))))


if __name__ == "__main__":
    unittest.main()
