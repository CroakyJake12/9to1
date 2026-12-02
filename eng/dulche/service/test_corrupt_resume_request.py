"""Corrupt durable requests cannot abort recovery or acquire admission."""
import json
import tempfile
import threading
import unittest
from pathlib import Path

from jobs import Scheduler
from state import Fault, State


class CorruptResumeRequestTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.state = State(self.root)
        self.addCleanup(self.state.db.close)
        self.state.db.execute("CREATE TABLE swarms(id TEXT PRIMARY KEY, doc TEXT NOT NULL)")
        self.s = Scheduler.__new__(Scheduler)
        self.s.state = self.state
        self.s.cv = threading.Condition(self.state.lock)
        self.s.active = {}
        self.admissions = []
        self.s.admit = self.admissions.append
        self.request = {"kind": "swarm", "swarm_id": "s", "task_id": "t",
                        "swarm_job_kind": "worker"}
        self.seed("bad", json.dumps(self.request), 1)
        self.seed("good", '{"kind":"chat","objective":"valid sibling"}', 2)
        self.state.db.execute("INSERT INTO swarms VALUES(?,?)", ("s", json.dumps({
            "state": "running", "tasks": {"t": {}}, "jobs": {"worker:t": {
                "run": "bad", "worker": "t", "kind": "worker", "model": "m", "handled": False}}})))

    def seed(self, run, request, created):
        self.state.db.execute("INSERT INTO runs VALUES(?,?,?,?,?,?,?,?,?)", (
            run, "key-" + run, request, "m", "checkpointed", 1, "Model suspended", created, created))
        self.state.db.execute("INSERT INTO steps VALUES(?,?,?)", (run, 0, '{"receipt":"retained"}'))

    def corrupt(self, value):
        self.state.db.execute("UPDATE runs SET request=? WHERE id='bad'", (value,))

    def assert_preserved(self, value):
        row = self.state.db.execute("SELECT request,state,step,reason,updated FROM runs WHERE id='bad'").fetchone()
        self.assertEqual((value, "checkpointed", 1, "Model suspended", 1), tuple(row))
        self.assertEqual([], self.state.events("bad"))
        self.assertEqual('{"receipt":"retained"}', self.state.db.execute(
            "SELECT result FROM steps WHERE run='bad' AND n=0").fetchone()[0])

    def test_invalid_json_is_typed_and_does_not_echo_request(self):
        raw = '{"private":"do-not-echo"'
        self.corrupt(raw)
        for full in (False, True):
            with self.subTest(full=full):
                with self.assertRaises(Fault) as error:
                    self.state.status("bad", full=full)
                self.assertEqual(409, error.exception.status)
                self.assertNotIn("do-not-echo", str(error.exception))
        self.assert_preserved(raw)

    def test_non_object_json_is_rejected_before_resume(self):
        for raw in ('null', '[]', '42', '"text"', 'true'):
            self.corrupt(raw)
            for auto in (False, True):
                with self.subTest(raw=raw, auto=auto):
                    with self.assertRaises(Fault) as error:
                        self.s.resume("bad", auto=auto)
                    self.assertEqual(409, error.exception.status)
            self.assert_preserved(raw)
        self.assertEqual([], self.admissions)

    def test_malformed_request_does_not_abort_other_model_recovery(self):
        raw = 'not-json'
        self.corrupt(raw)
        self.s.recover_model("m")
        self.s.recover_model("m")
        self.assert_preserved(raw)
        self.assertEqual("queued", self.state.status("good")["state"])
        self.assertEqual(["m"], self.admissions)
        self.assertEqual(["resume"], [e["kind"] for e in self.state.events("good")])

    def test_deeply_nested_corruption_fails_closed(self):
        raw = '[' * 10_000 + ']' * 10_000
        self.corrupt(raw)
        with self.assertRaises(Fault) as error:
            self.s.resume("bad", auto=True)
        self.assertEqual(409, error.exception.status)
        self.assertEqual([], self.admissions)
        self.assert_preserved(raw)

    def test_corruption_survives_restart_without_effect_replay(self):
        raw = b'\xff'
        self.corrupt(raw)
        again = State(self.root)
        self.addCleanup(again.db.close)
        self.state = self.s.state = again
        self.s.cv = threading.Condition(again.lock)
        self.s.recover_model("m")
        self.assert_preserved(raw)
        self.assertEqual("queued", again.status("good")["state"])
        self.assertEqual(["m"], self.admissions)

    def test_valid_linked_swarm_and_ordinary_request_still_resume(self):
        self.s.recover_model("m")
        self.assertEqual(["m", "m"], self.admissions)
        for run in ("bad", "good"):
            with self.subTest(run=run):
                info = self.state.status(run, full=True)
                self.assertEqual("queued", info["state"])
                self.assertEqual(1, info["step"])
                self.assertEqual([{"receipt": "retained"}], info["completed_steps"])

    def test_missing_run_still_reports_not_found(self):
        with self.assertRaises(Fault) as error:
            self.state.status("missing")
        self.assertEqual(404, error.exception.status)


if __name__ == "__main__":
    unittest.main()
