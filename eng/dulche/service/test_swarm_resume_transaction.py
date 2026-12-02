"""Explicit Swarm resume must commit parent and child transitions together."""
import json
import sqlite3
import tempfile
import threading
import time
import unittest
from pathlib import Path
from types import SimpleNamespace

from jobs import Scheduler
from state import Fault, State
from swarm import Swarm


class ResumeTransactionTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.state = State(Path(self.tmp.name))
        self.addCleanup(self.state.db.close)
        self.state.db.execute("CREATE TABLE swarms(id TEXT PRIMARY KEY, doc TEXT NOT NULL)")
        self.scheduler = Scheduler.__new__(Scheduler)
        self.scheduler.state = self.state
        self.scheduler.cv = threading.Condition(self.state.lock)
        self.scheduler.active = {}
        self.admissions = []
        self.scheduler.admit = self.admissions.append
        self.swarm = Swarm.__new__(Swarm)
        self.swarm.ctx = SimpleNamespace(state=self.state, phase="ready", jobs=self.scheduler)
        self.swarm.lock = self.state.lock
        self.swarm.wake = threading.Event()
        self.swarm._public = lambda doc, full: doc
        self.parent = {"id": "s", "state": "paused", "reason": "operator pause",
                       "started_mono": time.monotonic(), "config": {}, "stage": "workers",
                       "jobs": {}, "tasks": {}}
        for tid, kind in (("a", "worker"), ("b", "tools")):
            run = "r-" + tid
            model = "m-" + tid
            request = {"kind": "swarm", "swarm_id": "s", "task_id": tid, "swarm_job_kind": kind}
            self.state.db.execute("INSERT INTO runs VALUES(?,?,?,?,?,?,?,?,?)",
                                  (run, "key-" + tid, json.dumps(request), model, "checkpointed", 1,
                                   "Model suspended", 1, 1))
            self.state.db.execute("INSERT INTO steps VALUES(?,?,?)", (run, 0, '{"receipt":"retained"}'))
            self.state.db.execute("INSERT INTO run_recovery VALUES(?,?,?,?,?,?)", (run, 1, 2, 1, 3, "prior"))
            self.parent["jobs"][kind + ":" + tid] = {"run": run, "worker": tid, "model": model,
                                                         "kind": kind, "handled": True, "outcome": "checkpointed"}
            self.parent["tasks"][tid] = {"state": "failed", "stop_latched": False}
        self.save_parent()

    def save_parent(self):
        self.state.db.execute("INSERT OR REPLACE INTO swarms VALUES(?,?)", ("s", json.dumps(self.parent)))

    def snapshot(self):
        return (self.swarm._get("s"), [self.state.status(r, full=True) for r in ("r-a", "r-b")],
                [self.state.events(r) for r in ("r-a", "r-b")])

    def resume(self):
        return self.swarm.command("s", "resume", {})

    def assert_unchanged(self, before):
        self.assertFalse(self.state.db.in_transaction)
        self.assertEqual(before, self.snapshot())
        self.assertFalse(self.swarm.wake.is_set())

    def assert_resumed(self):
        d = self.swarm._get("s")
        self.assertEqual("running", d["state"])
        self.assertEqual("generating", d["tasks"]["a"]["state"])
        self.assertEqual("tools", d["tasks"]["b"]["state"])
        for e in d["jobs"].values():
            self.assertFalse(e["handled"])
            self.assertIsNone(e["outcome"])
            status = self.state.status(e["run"], full=True)
            self.assertEqual("queued", status["state"])
            self.assertEqual(1, status["step"])
            self.assertNotIn("recovery", status)
            self.assertEqual([{"receipt": "retained"}], status["completed_steps"])
            self.assertEqual(["resume"], [x["kind"] for x in self.state.events(e["run"])])

    def test_second_admission_refusal_rolls_back_first_and_retry_is_exact(self):
        before = self.snapshot()
        def admit(model):
            self.admissions.append(model)
            if model == "m-b":
                raise Fault(409, "Model unavailable")
        self.scheduler.admit = admit
        with self.assertRaises(Fault):
            self.resume()
        self.assertEqual(["m-a", "m-b"], self.admissions)
        self.assert_unchanged(before)
        self.scheduler.admit = self.admissions.append
        self.resume()
        self.assert_resumed()

    def test_parent_write_failure_rolls_back_children(self):
        before = self.snapshot()
        self.state.db.execute("CREATE TRIGGER refuse_parent BEFORE UPDATE ON swarms BEGIN SELECT RAISE(ABORT, 'parent write refused'); END")
        with self.assertRaises(sqlite3.IntegrityError):
            self.resume()
        self.assert_unchanged(before)

    def test_commit_failure_rolls_back_children_parent_and_connection(self):
        before = self.snapshot()
        self.state.db.executescript("""
            CREATE TABLE parent_pin(id INTEGER PRIMARY KEY);
            CREATE TABLE deferred_pin(id INTEGER REFERENCES parent_pin(id) DEFERRABLE INITIALLY DEFERRED);
            CREATE TRIGGER late_refusal AFTER UPDATE ON swarms BEGIN INSERT INTO deferred_pin VALUES(7); END;
        """)
        with self.assertRaises(sqlite3.IntegrityError):
            self.resume()
        self.assert_unchanged(before)
        self.assertEqual(0, self.state.db.execute("SELECT count(*) FROM deferred_pin").fetchone()[0])
        self.state.db.execute("DROP TRIGGER late_refusal")
        self.resume()
        self.assert_resumed()

    def test_stale_checkpoint_does_not_reopen_stopped_child(self):
        self.state.db.execute("UPDATE runs SET state='stopped' WHERE id='r-b'")
        before = self.snapshot()
        with self.assertRaises(Fault):
            self.resume()
        self.assert_unchanged(before)

    def test_success_persists_parent_and_children_together(self):
        self.resume()
        self.assertTrue(self.swarm.wake.is_set())
        self.assert_resumed()
        with self.assertRaises(Fault):
            self.resume()
        self.assert_resumed()
        reopened = State(Path(self.tmp.name))
        try:
            self.assertEqual("running", json.loads(reopened.db.execute("SELECT doc FROM swarms WHERE id='s'").fetchone()[0])["state"])
            self.assertEqual(["queued", "queued"], [reopened.status(r)["state"] for r in ("r-a", "r-b")])
        finally:
            reopened.db.close()

    def test_active_second_child_refuses_and_rolls_back_first(self):
        self.scheduler.active["r-b"] = {}
        before = self.snapshot()
        with self.assertRaises(Fault):
            self.resume()
        self.assert_unchanged(before)

    def test_stopped_task_is_not_reopened(self):
        self.parent["tasks"]["b"]["stop_latched"] = True
        self.save_parent()
        self.resume()
        self.assertEqual("queued", self.state.status("r-a")["state"])
        self.assertEqual("checkpointed", self.state.status("r-b")["state"])
        self.assertEqual([], self.state.events("r-b"))

    def test_global_stop_leaves_everything_held(self):
        self.state.set("stop_all", True)
        before = self.snapshot()
        with self.assertRaises(Fault):
            self.resume()
        self.assert_unchanged(before)
