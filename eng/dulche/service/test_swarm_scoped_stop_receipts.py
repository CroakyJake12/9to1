"""Scoped Stop preserves settled receipts without interpreting late answers."""
import json
import sqlite3
import unittest
from types import SimpleNamespace
from unittest.mock import Mock, patch

from state import Fault
from swarm import Swarm


class ScopedStopReceiptTests(unittest.TestCase):
    def setUp(self):
        self.db = sqlite3.connect(":memory:")
        self.addCleanup(self.db.close)
        self.db.execute("CREATE TABLE parent (doc TEXT)")
        self.db.execute("CREATE TABLE child (id TEXT PRIMARY KEY, result TEXT)")
        self.doc = {"state": "running", "reason": None, "jobs": {}, "tasks": {},
                    "config": {"check_in": {"on_error": False}}}
        self.db.execute("INSERT INTO parent VALUES (?)", (json.dumps(self.doc),))
        self.s = Swarm.__new__(Swarm)
        self.s.ctx = SimpleNamespace(state=SimpleNamespace(status=self.status),
                                     jobs=SimpleNamespace(active={}))
        self.s._save = self.save
        self.s._record_result = Mock(side_effect=self.normal_result)
        self.s._capture_tool_receipts = Mock(side_effect=self.capture)
        self.s._error = Mock()
        self.s._signal = Mock()
        patcher = patch("swarm.sample")
        patcher.start()
        self.addCleanup(patcher.stop)

    def save(self, doc):
        self.db.execute("UPDATE parent SET doc=?", (json.dumps(doc),))
        self.db.commit()

    def reload(self):
        return json.loads(self.db.execute("SELECT doc FROM parent").fetchone()[0])

    def status(self, run, *, full=False):
        result = json.loads(self.db.execute("SELECT result FROM child WHERE id=?", (run,)).fetchone()[0])
        return result if full else {"state": result["state"]}

    def capture(self, doc, task, steps):
        task["verification"] = steps

    def normal_result(self, doc, key, entry, result):
        entry["outcome"] = result["state"]
        if not doc["tasks"][entry["worker"]].get("stop_latched"):
            doc["tasks"][entry["worker"]]["state"] = "done"

    def add(self, run="r", *, kind="tools", state="completed", stopped=True, reason=None):
        steps = [{"recipe": "verify", "exit_code": 0, "log": "receipt"}]
        self.doc["jobs"][run] = {"run": run, "kind": kind, "worker": run, "handled": False}
        self.doc["tasks"][run] = {"state": "stopped" if stopped else "tools",
                                    "stop_latched": stopped, "verified": False}
        self.db.execute("INSERT INTO child VALUES (?,?)", (run, json.dumps({
            "state": state, "reason": reason, "completed_steps": steps,
            "request": {"steps": [{}, {}]}})))
        self.save(self.doc)
        return steps

    def test_late_fixed_receipt_survives_reload_without_new_verification(self):
        steps = self.add()
        self.s._consume(self.doc)
        saved = self.reload()
        self.assertEqual(steps, saved["tasks"]["r"]["verification"])
        self.assertEqual("stopped", saved["tasks"]["r"]["state"])
        self.assertFalse(saved["tasks"]["r"]["verified"])
        self.assertTrue(saved["tasks"]["r"]["stop_latched"])
        self.assertEqual("completed", saved["jobs"]["r"]["outcome"])
        self.s._record_result.assert_not_called()
        self.s._consume(saved)
        self.s._capture_tool_receipts.assert_called_once()

    def test_uncertain_effect_requires_review_without_reopening_stopped_child(self):
        steps = self.add(state="review", reason="External acknowledgement unknown")
        self.s._consume(self.doc)
        saved = self.reload()
        self.assertEqual("blocked", saved["state"])
        self.assertEqual("review", saved["tasks"]["r"]["state"])
        self.assertTrue(saved["tasks"]["r"]["stop_latched"])
        self.assertEqual(steps, saved["tasks"]["r"]["verification"])
        self.assertEqual("review", saved["jobs"]["r"]["outcome"])
        self.s._record_result.assert_not_called()

    def test_parked_stopped_tool_keeps_partial_receipts(self):
        steps = self.add(state="checkpointed", reason="Model suspended")
        self.s._consume(self.doc)
        saved = self.reload()
        self.assertEqual(steps, saved["tasks"]["r"]["verification"])
        self.assertEqual("checkpointed", saved["jobs"]["r"]["outcome"])
        self.assertEqual("stopped", saved["tasks"]["r"]["state"])

    def test_active_child_not_acknowledged_during_cleanup(self):
        self.add()
        self.s.ctx.jobs.active["r"] = object()
        self.s._consume(self.doc)
        self.assertFalse(self.reload()["jobs"]["r"]["handled"])
        self.s._capture_tool_receipts.assert_not_called()

    def test_failed_projection_keeps_child_unhandled_for_retry(self):
        steps = self.add()
        self.s._capture_tool_receipts.side_effect = Fault(409, "Receipt temporarily unavailable")
        with self.assertRaises(Fault):
            self.s._consume(self.doc)
        self.assertFalse(self.reload()["jobs"]["r"]["handled"])
        self.assertFalse(self.doc["jobs"]["r"]["handled"])
        self.s._capture_tool_receipts.side_effect = self.capture
        self.s._consume(self.reload())
        self.assertEqual(steps, self.reload()["tasks"]["r"]["verification"])
        self.assertTrue(self.reload()["jobs"]["r"]["handled"])

    def test_late_worker_answer_is_not_interpreted(self):
        self.add(kind="worker")
        self.s._consume(self.doc)
        self.s._record_result.assert_not_called()
        self.s._capture_tool_receipts.assert_not_called()
        self.assertEqual("stopped", self.reload()["tasks"]["r"]["state"])

    def test_unstopped_sibling_still_uses_ordinary_result_path(self):
        self.add("held", kind="worker")
        self.add("sibling", stopped=False)
        self.s._consume(self.doc)
        self.s._record_result.assert_called_once()
        self.assertEqual("done", self.reload()["tasks"]["sibling"]["state"])


if __name__ == "__main__":
    unittest.main()
