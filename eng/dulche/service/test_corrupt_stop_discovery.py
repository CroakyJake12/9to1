"""Corrupt retained authority cannot hide other runs or prevent owner Stop."""
import json
import tempfile
import threading
import unittest
from pathlib import Path

from jobs import Scheduler
from state import Fault, State


class CorruptStopDiscoveryTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.state = State(self.root)
        self.addCleanup(self.state.db.close)
        self.scheduler = Scheduler.__new__(Scheduler)
        self.scheduler.state = self.state
        self.scheduler.cv = threading.Condition(self.state.lock)
        self.scheduler.active = {}

    def seed(self, run, raw, created, *, status="queued", reason=None, active=False):
        self.state.db.execute("INSERT INTO runs VALUES(?,?,?,?,?,?,?,?,?)", (
            run, "key-" + run, raw, "m", status, 1, reason, created, created))
        self.state.db.execute("INSERT INTO steps VALUES(?,?,?)", (run, 0, '{"receipt":"retained"}'))
        if active:
            control = {"cancel": threading.Event(), "finished": threading.Event(), "phase": "generate"}
            self.scheduler.active[run] = control
            return control

    def raw(self, run):
        return self.state.db.execute("SELECT request FROM runs WHERE id=?", (run,)).fetchone()[0]

    def persisted(self, run):
        return self.state.db.execute("SELECT state,step,reason,updated FROM runs WHERE id=?", (run,)).fetchone()

    def test_recent_keeps_corrupt_and_healthy_metadata_without_contents(self):
        raw = '{"private":"never-echo"'
        self.seed("valid", '{"kind":"agent","objective":"healthy"}', 1)
        self.seed("bad", raw, 2, status="checkpointed", reason="Model suspended")
        self.state.db.execute("INSERT INTO run_recovery VALUES(?,?,?,?,?,?)", ("bad", 1, 2, 0, 3, "retained"))
        before = tuple(self.persisted("bad"))
        rows = self.state.recent(2)
        self.assertEqual(["bad", "valid"], [r["id"] for r in rows])
        self.assertEqual("checkpointed", rows[0]["state"])
        self.assertEqual("Model suspended", rows[0]["reason"])
        self.assertEqual(1, rows[0]["step"])
        self.assertEqual(2, rows[0]["recovery"]["retries"])
        self.assertIn("review", rows[0]["objective"])
        self.assertIn("request_error", rows[0])
        self.assertNotIn("never-echo", json.dumps(rows))
        self.assertNotIn("request", rows[0])
        self.assertEqual(self.state.status("valid"), rows[1])
        self.assertEqual(raw, self.raw("bad"))
        self.assertEqual(before, tuple(self.persisted("bad")))
        self.assertEqual([], self.state.events("bad"))

    def test_discovery_tolerance_never_weakens_strict_status(self):
        for i, raw in enumerate(('[]', 'null', '42', '"text"', 'true', b'\xff', '[' * 10000 + ']' * 10000)):
            run = str(i)
            self.seed(run, raw, i)
            with self.subTest(raw=type(raw).__name__, i=i):
                self.assertIn("request_error", self.state.recent(1)[0])
                for full in (False, True):
                    with self.assertRaises(Fault) as error:
                        self.state.status(run, full=full)
                    self.assertEqual(409, error.exception.status)
                self.assertEqual(raw, self.raw(run))
        self.assertEqual(7, len(self.state.recent()))

    def test_global_stop_does_not_abort_on_corrupt_request_or_stop_valid_chat(self):
        self.seed("bad", 'not-json', 1)
        self.seed("bad-shape", '[]', 2)
        other = self.seed("agent", '{"kind":"agent"}', 3, status="running", active=True)
        chat = self.seed("chat", '{"kind":"chat"}', 4, status="running", active=True)
        stopped = self.scheduler.stop()
        self.assertEqual({"bad", "bad-shape", "agent"}, set(stopped))
        self.assertTrue(self.state.get("stop_all"))
        self.assertEqual(1, self.state.get("stop_generation"))
        self.assertTrue(other["cancel"].is_set())
        self.assertFalse(chat["cancel"].is_set())
        self.assertEqual("running", self.state.status("chat")["state"])
        for run in stopped:
            self.assertEqual("stopped", self.persisted(run)[0])
            self.assertEqual(1, self.persisted(run)[1])
            self.assertEqual(["stopped"], [e["kind"] for e in self.state.events(run)])
        self.assertEqual('not-json', self.raw("bad"))
        self.assertEqual('[]', self.raw("bad-shape"))

    def test_scoped_stop_acknowledges_only_exact_execution_cleanup(self):
        control = self.seed("bad", b'\xff', 1, status="running", active=True)
        other = self.seed("other", '{"kind":"agent"}', 2, status="running", active=True)
        receipt = self.scheduler.request_stop("bad")
        self.assertTrue(control["cancel"].is_set())
        self.assertFalse(other["cancel"].is_set())
        self.assertFalse(self.state.get("stop_all", False))
        self.assertFalse(receipt.wait(0)["settled"])
        control["finished"].set()
        self.assertFalse(receipt.wait(0)["settled"])
        self.scheduler.active.pop("bad")
        result = receipt.wait(0)
        self.assertTrue(result["settled"])
        self.assertEqual("stopped", result["state"])
        self.assertIn("request_error", result)
        self.assertEqual(b'\xff', self.raw("bad"))

    def test_uncertain_recipe_remains_review_and_receipt_is_preserved(self):
        self.seed("bad", 'null', 1, status="running", reason="recipe dispatched")
        result = self.scheduler.request_stop("bad").wait(0)
        self.assertEqual("review", result["state"])
        self.assertTrue(result["settled"])
        self.assertEqual(1, result["step"])
        self.assertEqual(["review"], [e["kind"] for e in self.state.events("bad")])
        self.assertEqual('{"receipt":"retained"}', self.state.db.execute(
            "SELECT result FROM steps WHERE run='bad' AND n=0").fetchone()[0])
        self.assertEqual('null', self.raw("bad"))

    def test_model_scoped_stop_preserves_other_models(self):
        self.seed("bad", 'not-json', 1)
        self.seed("other", '{"kind":"agent"}', 2)
        self.state.db.execute("UPDATE runs SET model='other-m' WHERE id='other'")
        self.assertEqual(["bad"], self.scheduler.stop(model="m"))
        self.assertEqual("stopped", self.persisted("bad")[0])
        self.assertEqual("queued", self.persisted("other")[0])
        self.assertFalse(self.state.get("stop_all", False))

    def test_missing_scoped_stop_still_refuses_without_mutation(self):
        self.seed("other", '{"kind":"agent"}', 1)
        for missing, status in (("missing", 404), ("", 400)):
            with self.assertRaises(Fault) as error:
                self.scheduler.request_stop(missing)
            self.assertEqual(status, error.exception.status)
        self.assertEqual("queued", self.persisted("other")[0])
        self.assertFalse(self.state.get("stop_all", False))

    def test_restart_retains_corrupt_stop_and_healthy_discovery(self):
        self.seed("bad", 'not-json', 1)
        self.seed("good", '{"kind":"agent"}', 2)
        self.scheduler.request_stop("bad")
        again = State(self.root)
        self.addCleanup(again.db.close)
        rows = {r["id"]: r for r in again.recent()}
        self.assertEqual("stopped", rows["bad"]["state"])
        self.assertIn("request_error", rows["bad"])
        self.assertEqual("queued", rows["good"]["state"])
        self.assertEqual(["stopped"], [e["kind"] for e in again.events("bad")])
        with self.assertRaises(Fault):
            again.status("bad", full=True)


if __name__ == "__main__":
    unittest.main()
