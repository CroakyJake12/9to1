"""A bad retained ticket must not kill or silently strand the dispatch queue."""
import json
import tempfile
import threading
import unittest
from pathlib import Path
from unittest.mock import Mock, patch

from jobs import Scheduler
from state import State


class CorruptDispatchTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.state = State(Path(tmp.name))
        self.addCleanup(self.state.db.close)
        self.scheduler = Scheduler.__new__(Scheduler)
        self.scheduler.state = self.state
        self.scheduler.cv = threading.Condition(self.state.lock)
        self.scheduler.active = {}
        self.scheduler.closing = False
        self.scheduler.capacity = lambda model: 32
        self.scheduler.global_capacity = lambda model: 32
        self.scheduler.prepare_model = Mock(return_value=True)
        self.scheduler.permitted = Mock()
        self.scheduler.recovery = Mock()
        self.scheduler._execute = Mock()
        self.started = []

    def seed(self, run, raw, created, *, status="queued", retry_at=None):
        self.state.db.execute("INSERT INTO runs VALUES(?,?,?,?,?,?,?,?,?)", (
            run, "key-" + run, raw, "m", status, 1, "retained", created, created))
        self.state.db.execute("INSERT INTO steps VALUES(?,?,?)", (run, 0, '{"receipt":"retained"}'))
        if retry_at is not None:
            self.state.db.execute("INSERT INTO run_recovery VALUES(?,?,?,?,?,?)", (run, 1, 2, 0, retry_at, "original"))

    def dispatch_once(self, now=100, parent_reason=None):
        self.scheduler.closing = False
        def finish_pass(*args, **kwargs):
            self.scheduler.closing = True
        def worker(**kwargs):
            self.started.append(kwargs["args"][0])
            return Mock()
        with patch.object(self.scheduler.cv, "wait", side_effect=finish_pass), \
                patch("jobs.time.time", return_value=now), \
                patch("jobs.threading.Thread", side_effect=worker), \
                patch("jobs.child_stop_reason", return_value=parent_reason) as parent:
            self.scheduler._dispatch()
        return parent

    def row(self, run):
        return self.state.db.execute("SELECT * FROM runs WHERE id=?", (run,)).fetchone()

    def events(self, run):
        return self.state.db.execute("SELECT kind,data FROM events WHERE run=? ORDER BY seq", (run,)).fetchall()

    def test_invalid_json_preserves_receipts_and_healthy_order(self):
        raw = '{"private":"never-echo"'
        self.seed("first", '{}', 1)
        self.seed("bad", raw, 2, retry_at=0)
        self.seed("last", '{}', 3)
        self.dispatch_once()
        self.assertEqual(["first", "last"], self.started)
        row = self.row("bad")
        self.assertEqual(("review", raw, 1, "key-bad"), (row["state"], row["request"], row["step"], row["key"]))
        self.assertEqual('{"receipt":"retained"}', self.state.db.execute("SELECT result FROM steps WHERE run='bad'").fetchone()[0])
        self.assertEqual((2, "original"), tuple(self.state.db.execute("SELECT retries,last_error FROM run_recovery WHERE run='bad'").fetchone()))
        self.assertEqual(["request_invalid"], [e["kind"] for e in self.events("bad")])
        self.assertNotIn("never-echo", str(row["reason"]) + self.events("bad")[0]["data"])
        self.assertEqual(2, self.scheduler.prepare_model.call_count)
        self.scheduler.recovery.retry.assert_not_called()
        self.dispatch_once()
        self.assertEqual(1, len(self.events("bad")))

    def test_non_object_invalid_encoding_and_nesting(self):
        invalid = ['[]', 'null', '42', 'true', '"text"', b'\xff', '[' * 10000 + ']' * 10000]
        for i, raw in enumerate(invalid):
            self.seed(str(i), raw, i)
        self.seed("good", '{}', len(invalid))
        self.dispatch_once()
        self.assertEqual(["good"], self.started)
        for i, raw in enumerate(invalid):
            with self.subTest(i=i):
                self.assertEqual("review", self.row(str(i))["state"])
                self.assertEqual(raw, self.row(str(i))["request"])
        self.assertEqual(1, self.scheduler.permitted.call_count)

    def test_invalid_schedule_does_not_grant_admission(self):
        for i, value in enumerate([None, True, "0", [], {}, -1, 253402300800, float("nan"), float("inf"), 10**400]):
            self.seed(str(i), json.dumps({"not_before": value}), i)
        self.seed("good", '{"not_before":100}', 20)
        self.dispatch_once()
        self.assertEqual(["good"], self.started)
        for i in range(10):
            self.assertEqual("review", self.row(str(i))["state"])
        self.assertEqual(1, self.scheduler.prepare_model.call_count)

    def test_future_and_backoff_tickets_remain_queued_until_due(self):
        self.seed("scheduled", '{"not_before":101}', 1)
        self.seed("backoff", '{}', 2, retry_at=101)
        self.seed("bad-backoff", 'not-json', 3, retry_at=101)
        self.seed("ready", '{}', 4)
        self.dispatch_once()
        self.assertEqual(["ready"], self.started)
        for run in ("scheduled", "backoff", "bad-backoff"):
            self.assertEqual("queued", self.row(run)["state"])
            self.assertEqual([], self.events(run))
        self.dispatch_once(now=101)
        self.assertEqual(["ready", "scheduled", "backoff"], self.started)
        self.assertEqual("review", self.row("bad-backoff")["state"])

    def test_active_and_terminal_rows_not_rewritten(self):
        self.seed("active", 'not-json', 1)
        self.scheduler.active["active"] = {"model": "m"}
        self.seed("stopped", 'not-json', 2, status="stopped")
        self.seed("good", '{}', 3)
        self.dispatch_once()
        self.assertEqual(["good"], self.started)
        self.assertEqual("queued", self.row("active")["state"])
        self.assertEqual("stopped", self.row("stopped")["state"])
        self.assertEqual([], self.events("active"))
        self.assertEqual([], self.events("stopped"))

    def test_parent_stop_preserves_existing_admission_fence(self):
        self.seed("held", '{"kind":"swarm","swarm_id":"s","task_id":"t","swarm_job_kind":"worker"}', 1)
        self.seed("good", '{}', 2)
        parent = self.dispatch_once(parent_reason="Parent stopped")
        parent.assert_called_once_with(self.state, "s", "t", "worker")
        self.assertEqual(["good"], self.started)
        self.assertEqual("stopped", self.row("held")["state"])
        self.assertEqual(["parent_stop"], [e["kind"] for e in self.events("held")])


if __name__ == "__main__":
    unittest.main()
