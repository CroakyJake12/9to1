"""Startup isolation on real SQLite; no inference or daemon activation."""
import json
import tempfile
import unittest

from run_recovery import RunRecovery
from state import State


class CorruptStartupRecoveryTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.directory = tmp.name
        self.state = State(self.directory)
        self.addCleanup(lambda: self.state.db.close())

    def request(self):
        return {"kind": "agent", "model": "m", "objective": "retain objective",
                "steps": [{"type": "generate", "payload": {"messages": [{"role": "user", "content": "next"}]}}],
                "recovery": {"resume_on_restart": True, "max_retries": 2, "backoff_seconds": 0.05}}

    def seed(self, run, raw=None, *, state="running", reason=None, step=0):
        if raw is None:
            raw = json.dumps(self.request())
        self.state.db.execute("INSERT INTO runs VALUES(?,?,?,?,?,?,?,?,?)", (
            run, "key-" + run, raw, "m", state, step, reason, 10, 11))
        return raw

    def restore(self):
        self.state.db.close()
        self.state = State(self.directory)
        RunRecovery(self.state).restore()

    def status(self, run):
        return self.state.summary(run)

    def test_invalid_json_and_nonobject_do_not_block_healthy_siblings(self):
        for n, raw in enumerate(('{"private":"never-echo"', 'null', '[]', '42')):
            self.seed(str(n), raw)
        self.seed("healthy")
        self.restore()
        for n in range(4):
            result = self.status(str(n))
            self.assertEqual("review", result["state"])
            self.assertNotIn("never-echo", str(result) + str(self.state.events(str(n))))
        self.assertEqual("queued", self.status("healthy")["state"])

    def test_invalid_request_shape_is_not_requeued(self):
        for n, steps in enumerate((None, [], "bad", [None], [{"type": "unknown"}])):
            self.seed(str(n), json.dumps({**self.request(), "steps": steps}))
        self.seed("past-end", step=2)
        self.restore()
        for run in [str(n) for n in range(5)] + ["past-end"]:
            self.assertEqual("review", self.status(run)["state"])
            self.assertNotIn("recovery", self.status(run))

    def test_uncertain_action_and_original_receipts_survive_restart(self):
        raw = self.seed("tool", '"never-echo"', reason="recipe dispatched", step=1)
        self.state.db.execute("INSERT INTO steps VALUES(?,?,?)", ("tool", 0, '{"receipt":"saved"}'))
        self.state.db.execute("INSERT INTO run_recovery VALUES(?,?,?,?,?,?)", ("tool", 1, 1, 0, 12, "saved"))
        self.restore()
        self.assertEqual("review", self.status("tool")["state"])
        self.assertIn("effects", self.status("tool")["reason"])
        self.assertEqual((raw, "key-tool", 1, 10), tuple(self.state.db.execute(
            "SELECT request,key,step,created FROM runs WHERE id='tool'").fetchone()))
        self.assertEqual('{"receipt":"saved"}', self.state.db.execute("SELECT result FROM steps WHERE run='tool'").fetchone()[0])
        self.assertEqual((1, 12, "saved"), tuple(self.state.db.execute(
            "SELECT retries,retry_at,last_error FROM run_recovery WHERE run='tool'").fetchone()))
        events = self.state.events("tool")
        self.assertEqual(1, len(events))
        self.assertNotIn("never-echo", str(events))
        self.restore()
        self.assertEqual(events, self.state.events("tool"))

    def test_corrupt_generation_journal_blocks_replay_not_other_runs(self):
        for n, raw in enumerate(('{"private":"never-echo"', 'null', '{"step":true}', '{"step":"0"}', '{}')):
            run = str(n)
            self.seed(run)
            attempt = self.state.begin_generation(run, 0)
            self.state.record(run, attempt, "chunks", [{"partial": "already visible"}])
            self.state.db.execute("UPDATE events SET data=? WHERE seq=?", (raw, attempt))
        self.seed("healthy")
        self.restore()
        for n in range(5):
            result = self.status(str(n))
            self.assertEqual("review", result["state"])
            self.assertIn("journal", result["reason"])
            self.assertNotIn("never-echo", str(result))
            self.assertNotIn("recovery", result)
            self.assertEqual(1, self.state.db.execute(
                "SELECT count(*) FROM events WHERE run=? AND kind='chunks'", (str(n),)).fetchone()[0])
        self.assertEqual("queued", self.status("healthy")["state"])

    def test_healthy_partial_and_complete_evidence_keep_original_semantics(self):
        self.seed("partial")
        attempt = self.state.begin_generation("partial", 0)
        self.state.record("partial", attempt, "chunks", [{"visible": True}])
        self.seed("complete", step=1)
        self.state.db.execute("INSERT INTO steps VALUES(?,?,?)", ("complete", 0, '{"receipt":"saved"}'))
        self.restore()
        self.assertEqual("checkpointed", self.status("partial")["state"])
        self.assertEqual("completed", self.status("complete")["state"])

    def test_shutdown_queued_retry_preserves_budget_and_due_time(self):
        self.seed("bad", '[]', state="checkpointed", reason="Service shutdown queued checkpoint")
        self.seed("good", state="checkpointed", reason="Service shutdown queued checkpoint")
        for run in ("bad", "good"):
            self.state.db.execute("INSERT INTO run_recovery VALUES(?,?,?,?,?,?)", (run, 0, 1, 0, 123, "saved"))
        self.restore()
        self.assertEqual("review", self.status("bad")["state"])
        self.assertEqual("queued", self.status("good")["state"])
        for run in ("bad", "good"):
            self.assertEqual((1, 123, "saved"), tuple(self.state.db.execute(
                "SELECT retries,retry_at,last_error FROM run_recovery WHERE run=?", (run,)).fetchone()))

    def test_stop_and_manual_pause_are_not_reopened(self):
        self.seed("stopped", '[]', state="stopped", reason="Owner Stop")
        self.seed("manual", '[]', state="checkpointed", reason="Model suspended")
        self.seed("running")
        self.seed("bad", '[]')
        self.state.set("stop_all", True)
        self.restore()
        self.assertEqual(("stopped", "Owner Stop", 11), tuple(self.status("stopped")[k] for k in ("state", "reason", "updated")))
        self.assertEqual(("checkpointed", "Model suspended", 11), tuple(self.status("manual")[k] for k in ("state", "reason", "updated")))
        self.assertEqual("checkpointed", self.status("running")["state"])
        self.assertEqual("review", self.status("bad")["state"])

    def test_deep_historical_context_does_not_break_policy_lookup(self):
        raw = json.dumps(self.request())[:-1] + ',"history":' + '[' * 650 + '0' + ']' * 650 + '}'
        self.seed("deep", raw)
        self.restore()
        self.assertEqual("queued", self.status("deep")["state"])


if __name__ == "__main__":
    unittest.main()
