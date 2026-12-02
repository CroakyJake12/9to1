"""Durable model-recovery admission, without model execution."""
import json
import tempfile
import threading
import unittest
from pathlib import Path

from jobs import Scheduler
from state import Fault, State


class AutoResumeTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.state = State(Path(self.tmp.name))
        self.addCleanup(self.state.db.close)
        self.state.db.execute("CREATE TABLE swarms(id TEXT PRIMARY KEY, doc TEXT NOT NULL)")
        self.s = Scheduler.__new__(Scheduler)
        self.s.state = self.state
        self.s.cv = threading.Condition(self.state.lock)
        self.s.active = {}
        self.admissions = []
        self.s.admit = self.admissions.append
        self.doc = {"state": "running", "tasks": {"t": {}}, "jobs": {
            "worker:t": {"run": "r", "worker": "t", "kind": "worker", "model": "m", "handled": False}
        }}
        self.request = {"kind": "swarm", "swarm_id": "s", "task_id": "t", "swarm_job_kind": "worker"}
        self.state.db.execute("INSERT INTO runs VALUES(?,?,?,?,?,?,?,?,?)",
                              ("r", "key", json.dumps(self.request), "m", "checkpointed", 1, "Model suspended", 1, 1))
        self.state.db.execute("INSERT INTO steps VALUES(?,?,?)", ("r", 0, '{"receipt":"retained"}'))
        self.save_parent()

    def save_parent(self):
        self.state.db.execute("INSERT OR REPLACE INTO swarms VALUES(?,?)", ("s", json.dumps(self.doc)))

    def assert_held(self):
        self.s.recover_model("m")
        self.assertEqual("checkpointed", self.state.status("r")["state"])
        self.assertEqual([], self.state.events("r"))
        self.assertEqual([], self.admissions)
        self.assertEqual([{"receipt": "retained"}], self.state.status("r", full=True)["completed_steps"])

    def test_held_parent_states(self):
        for status in ("paused", "pausing", "blocked", "waiting_for_resources", "stopped", "completed"):
            with self.subTest(status=status):
                self.doc["state"] = status
                self.save_parent()
                self.assert_held()

    def test_unlinked_or_handled_child(self):
        self.doc["jobs"]["worker:t"]["handled"] = True
        self.save_parent()
        self.assert_held()
        self.doc["jobs"]["worker:t"].update(handled=False, run="foreign")
        self.save_parent()
        self.assert_held()

    def test_task_stop_latch(self):
        self.doc["tasks"]["t"]["stop_latched"] = True
        self.save_parent()
        self.assert_held()

    def test_missing_or_malformed_parent(self):
        self.state.db.execute("DELETE FROM swarms")
        self.assert_held()
        self.state.db.execute("INSERT INTO swarms VALUES(?,?)", ("s", "not-json"))
        self.assert_held()

    def test_running_exact_child_resumes_once_with_receipts(self):
        self.s.recover_model("m")
        self.s.recover_model("m")
        status = self.state.status("r", full=True)
        self.assertEqual("queued", status["state"])
        self.assertEqual(1, status["step"])
        self.assertEqual([{"receipt": "retained"}], status["completed_steps"])
        self.assertEqual(["m"], self.admissions)
        self.assertEqual(["resume"], [e["kind"] for e in self.state.events("r")])

    def test_explicit_parent_resume_path_retained(self):
        self.doc["state"] = "paused"
        self.save_parent()
        self.s.resume("r")
        self.assertEqual("queued", self.state.status("r")["state"])

    def test_ordinary_recovery_unchanged(self):
        self.state.db.execute("UPDATE runs SET request=? WHERE id='r'", ('{"kind":"chat"}',))
        self.s.recover_model("m")
        self.assertEqual("queued", self.state.status("r")["state"])

    def test_global_stop_retained(self):
        self.state.set("stop_all", True)
        self.assert_held()
        with self.assertRaises(Fault):
            self.s.resume("r", auto=True)

    def test_direct_late_auto_resume_checks_parent_again(self):
        self.doc["state"] = "paused"
        self.save_parent()
        with self.assertRaises(Fault):
            self.s.resume("r", auto=True)
        self.assert_held()
