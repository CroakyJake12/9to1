"""Parent Stop must remain terminal during delayed or failed child settlement."""
import json
import sqlite3
import threading
import unittest
from types import SimpleNamespace
from unittest.mock import Mock, patch

from state import Fault
from swarm import Swarm


class StopSettlementTests(unittest.TestCase):
    def setUp(self):
        self.db = sqlite3.connect(":memory:")
        self.addCleanup(self.db.close)
        self.db.execute("CREATE TABLE parent (doc TEXT)")
        self.db.execute("CREATE TABLE child (id TEXT PRIMARY KEY, state TEXT, receipt TEXT)")
        self.doc = {"id": "s", "state": "running", "reason": None,
                    "reservations": ["m"], "jobs": {}, "tasks": {}, "errors": [],
                    "config": {"check_in": {"on_error": False}}}
        self.db.execute("INSERT INTO parent VALUES (?)", (json.dumps(self.doc),))
        self.s = Swarm.__new__(Swarm)
        self.s.lock = threading.RLock()
        self.s.ctx = SimpleNamespace(state=SimpleNamespace(status=self.status),
                                     jobs=SimpleNamespace(active={}, stop=Mock(side_effect=self.stop)))
        self.s._save = Mock(side_effect=self.save)
        self.s._error = Mock()
        self.s._reconcile_intents = Mock()
        self.s._retire_counts = Mock()
        self.s._retire_unadmitted = Mock()
        self.s._prune_retiring_counts = Mock()
        self.s._release = Mock()
        self.s._all = lambda: [json.loads(self.db.execute("SELECT doc FROM parent").fetchone()[0])]
        self.s._record_result = Mock(side_effect=self.late_result)
        self.s._capture_tool_receipts = Mock(side_effect=lambda d, t, steps: t.update(verification=steps))
        self.addCleanup(patch.stopall)
        patch("swarm.sample").start()

    def save(self, d):
        self.db.execute("UPDATE parent SET doc=?", (json.dumps(d),))
        self.db.commit()

    def status(self, run, *, full=False):
        row = self.db.execute("SELECT state, receipt FROM child WHERE id=?", (run,)).fetchone()
        if not row:
            raise Fault(404, "Unknown run")
        return {"state": row[0], "completed_steps": json.loads(row[1]), "request": {"steps": []}}

    def stop(self, *, run, emergency):
        if self.status(run)["state"] in ("queued", "running", "checkpointed", "failed"):
            self.db.execute("UPDATE child SET state='stopped' WHERE id=?", (run,))
            self.db.commit()

    def late_result(self, d, key, entry, result):
        # Deliberately represent a late review that would advance the objective.
        d.update(state="blocked", reason="Late result")
        self.save(d)

    def add(self, run, kind="mentor_review", status="completed", receipt=None):
        self.doc["jobs"][run] = {"run": run, "kind": kind, "worker": run, "handled": False}
        if kind in ("worker", "tools"):
            self.doc["tasks"][run] = {"state": "tools" if kind == "tools" else "generating", "verified": False}
        if status is not None:
            self.db.execute("INSERT INTO child VALUES(?,?,?)", (run, status, json.dumps(receipt or [])))
        self.save(self.doc)

    def test_late_mentor_result_is_not_interpreted_after_stop(self):
        self.add("mentor")
        self.s._stop(self.doc, "Owner Stop")
        self.s._record_result.assert_not_called()
        self.assertEqual("stopped", self.s._all()[0]["state"])
        self.assertEqual("completed", self.doc["jobs"]["mentor"]["outcome"])

    def test_missing_child_does_not_prevent_other_child_cancellation(self):
        self.add("missing", status=None)
        self.add("valid", status="queued")
        self.s._stop(self.doc, "Owner Stop")
        self.assertEqual("stopped", self.status("valid")["state"])
        self.assertFalse(self.doc["jobs"]["missing"]["handled"])
        self.assertTrue(self.doc["jobs"]["valid"]["handled"])

    def test_stop_retry_does_not_extend_elapsed_objective(self):
        self.doc.update(state="stopped", reason="Owner Stop", ended_mono=12.0)
        self.s._stop(self.doc, "Owner Stop")
        self.assertEqual(12.0, self.s._all()[0]["ended_mono"])

    def test_terminal_tick_error_never_reopens_objective(self):
        for terminal in ("stopped", "limit_reached", "completed", "completed_unverified"):
            with self.subTest(terminal=terminal):
                self.doc.update(state=terminal, reason="Original reason")
                self.save(self.doc)
                self.s._step = Mock(side_effect=Fault(404, "Missing child"))
                self.s.tick()
                self.assertEqual(terminal, self.s._all()[0]["state"])
                self.assertEqual("Original reason", self.s._all()[0]["reason"])

    def test_nonterminal_tick_error_still_blocks(self):
        self.s._step = Mock(side_effect=Fault(409, "Unavailable"))
        self.s.tick()
        self.assertEqual("blocked", self.s._all()[0]["state"])

    def test_fixed_tool_receipts_retained_without_new_verification(self):
        receipt = [{"recipe": "verify", "exit_code": 0, "log": "retained"}]
        self.add("tool", "tools", "completed", receipt)
        self.s._stop(self.doc, "Owner Stop")
        self.assertEqual(receipt, self.doc["tasks"]["tool"]["verification"])
        self.assertEqual(receipt, self.status("tool", full=True)["completed_steps"])
        self.assertFalse(self.doc["tasks"]["tool"]["verified"])
        self.s._record_result.assert_not_called()

    def test_active_child_remains_unhandled_until_cleanup(self):
        self.add("active", "worker", "running")
        self.s.ctx.jobs.active["active"] = {}
        self.s._stop(self.doc, "Owner Stop")
        self.assertFalse(self.doc["jobs"]["active"]["handled"])
        self.s.ctx.jobs.active.clear()
        self.s._stop(self.doc, "Owner Stop")
        self.assertTrue(self.doc["jobs"]["active"]["handled"])
        self.assertEqual("stopped", self.doc["tasks"]["active"]["state"])

    def test_uncertain_tool_effect_remains_review(self):
        self.add("tool", "tools", "review")
        self.s._stop(self.doc, "Owner Stop")
        self.assertEqual("review", self.doc["tasks"]["tool"]["state"])
        self.assertFalse(self.doc["tasks"]["tool"]["verified"])
        self.assertEqual("stopped", self.s._all()[0]["state"])

    def test_previous_review_is_not_downgraded_by_late_worker(self):
        self.add("worker", "worker", "completed")
        self.doc["tasks"]["worker"]["state"] = "review"
        self.s._stop(self.doc, "Owner Stop")
        self.assertEqual("review", self.doc["tasks"]["worker"]["state"])
        self.s._record_result.assert_not_called()

    def test_receipt_projection_failure_retains_raw_evidence_for_retry(self):
        receipt = [{"recipe": "verify", "exit_code": 0, "log": "retained"}]
        self.add("tool", "tools", "completed", receipt)
        self.s._capture_tool_receipts.side_effect = Fault(409, "Projection unavailable")
        self.s._stop(self.doc, "Owner Stop")
        self.assertFalse(self.doc["jobs"]["tool"]["handled"])
        self.assertEqual(receipt, self.status("tool", full=True)["completed_steps"])
        self.assertEqual("stopped", self.s._all()[0]["state"])
