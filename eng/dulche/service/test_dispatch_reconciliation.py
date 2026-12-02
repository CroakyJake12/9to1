"""Combined corruption isolation must preserve benchmark admission restrictions."""
import tempfile
import threading
import unittest
from pathlib import Path
from unittest.mock import Mock, patch

from jobs import Scheduler
from state import Fault, State


class DispatchReconciliationTests(unittest.TestCase):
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
        self.scheduler.capacity = lambda model: 8
        self.scheduler.global_capacity = lambda model: 8
        self.scheduler.prepare_model = Mock(return_value=True)
        self.scheduler.permitted = Mock()
        self.scheduler.recovery = Mock()
        self.scheduler.recovery.retry.return_value = False
        self.scheduler._execute = Mock()
        self.started = []

    def seed(self, run, model, raw, created):
        self.state.db.execute("INSERT INTO runs VALUES(?,?,?,?,?,?,?,?,?)", (
            run, "key-" + run, raw, model, "queued", 1, None, created, created))
        self.state.db.execute("INSERT INTO steps VALUES(?,?,?)", (run, 0, '{"receipt":"retained"}'))

    def dispatch_once(self, now=100, start_failure=None):
        self.scheduler.closing = False

        def finish_pass(*args, **kwargs):
            self.scheduler.closing = True

        def worker(**kwargs):
            run = kwargs["args"][0]
            if run == start_failure:
                return Mock(start=Mock(side_effect=RuntimeError("test start failure")))
            self.started.append(run)
            return Mock()

        with patch.object(self.scheduler.cv, "wait", side_effect=finish_pass), \
                patch("jobs.time.time", return_value=now), \
                patch("jobs.threading.Thread", side_effect=worker):
            self.scheduler._dispatch()

    def row(self, run):
        return self.state.db.execute("SELECT * FROM runs WHERE id=?", (run,)).fetchone()

    def kinds(self, run):
        return [r[0] for r in self.state.db.execute("SELECT kind FROM events WHERE run=? ORDER BY seq", (run,))]

    def test_corrupt_sibling_does_not_start_cold_benchmark(self):
        self.seed("invalid", "broken", '{"private":"opaque"', 1)
        self.seed("bench", "cold", '{"kind":"benchmark"}', 2)
        self.seed("ordinary", "ready", '{}', 3)

        def permitted(model, **kwargs):
            if model == "cold":
                raise Fault(409, "Explicit runtime load required")

        self.scheduler.permitted.side_effect = permitted
        self.dispatch_once()
        self.assertEqual(["ordinary"], self.started)
        self.scheduler.prepare_model.assert_called_once_with("ready")
        self.assertEqual("review", self.state.summary("invalid")["state"])
        self.assertEqual("failed", self.row("bench")["state"])
        self.assertEqual(["request_invalid"], self.kinds("invalid"))
        self.assertEqual(["error"], self.kinds("bench"))
        self.assertEqual('{"receipt":"retained"}', self.state.db.execute(
            "SELECT result FROM steps WHERE run='invalid'").fetchone()[0])
        self.assertNotIn("opaque", self.state.summary("invalid")["reason"])

    def test_loaded_benchmark_never_needs_prepare_even_when_ordinary_waits(self):
        self.seed("bench", "loaded", '{"kind":"benchmark"}', 1)
        self.seed("ordinary", "waiting", '{}', 2)
        self.scheduler.prepare_model.return_value = False
        self.dispatch_once()
        self.assertEqual(["bench"], self.started)
        self.scheduler.prepare_model.assert_called_once_with("waiting")
        self.scheduler.permitted.assert_called_once_with("loaded", queued=True)
        self.assertEqual("queued", self.row("ordinary")["state"])

    def test_legacy_busy_fault_waits_only_for_ordinary_requests(self):
        self.seed("bench", "cold", '{"kind":"benchmark"}', 1)
        self.seed("ordinary", "busy", '{}', 2)
        self.scheduler.prepare_model = None
        self.scheduler.permitted.side_effect = Fault(409, "Not ready")
        self.dispatch_once()
        self.assertEqual([], self.started)
        self.assertEqual("failed", self.row("bench")["state"])
        self.assertEqual("queued", self.row("ordinary")["state"])
        self.assertEqual(["error"], self.kinds("bench"))
        self.assertEqual([], self.kinds("ordinary"))

    def test_corrupt_quarantine_and_failed_worker_start_preserve_siblings(self):
        self.seed("invalid", "m", '[]', 1)
        self.seed("startfail", "m", '{}', 2)
        self.seed("good", "m", '{}', 3)
        self.dispatch_once(start_failure="startfail")
        self.assertEqual(["good"], self.started)
        self.assertEqual("review", self.row("invalid")["state"])
        self.assertEqual("failed", self.row("startfail")["state"])
        self.assertNotIn("startfail", self.scheduler.active)
        self.assertTrue(self.scheduler.active["good"]["admitted"])
        self.assertEqual(["worker_start_failed"], self.kinds("startfail"))
        self.dispatch_once()
        self.assertEqual(["request_invalid"], self.kinds("invalid"))
        self.assertEqual(["worker_start_failed"], self.kinds("startfail"))


if __name__ == "__main__":
    unittest.main()
