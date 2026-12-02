"""A settled model-suspension checkpoint must not deadlock a Swarm pause."""
import json
import tempfile
import time
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock, patch

from state import State
from swarm import Swarm


class PauseSettlementTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.state = State(Path(self.tmp.name))
        self.addCleanup(self.state.db.close)
        self.state.db.execute("CREATE TABLE swarms(id TEXT PRIMARY KEY, doc TEXT NOT NULL)")
        self.swarm = Swarm.__new__(Swarm)
        self.jobs = SimpleNamespace(active={}, stop=Mock(), resume=Mock())
        self.release = Mock(return_value={"state": "unloaded"})
        self.swarm.ctx = SimpleNamespace(state=self.state, jobs=self.jobs, phase="ready",
                                         resources={}, swarm_residency=self.release)
        self.swarm._reconcile_intents = Mock()
        self.swarm._restore_after_blocker_review = Mock(return_value=True)
        self.swarm._record_result = Mock(side_effect=AssertionError("Unexpected result consumption"))
        for name in ("sample", "resource_sample"):
            p = patch("swarm." + name)
            p.start()
            self.addCleanup(p.stop)
        self.doc = {"id": "s", "state": "pausing", "started_mono": time.monotonic(),
                    "config": {"mentor": {}}, "reservations": ["m"],
                    "jobs": {"tools:t": {"run": "r", "worker": "t", "kind": "tools",
                                         "handled": False, "model": "m"}},
                    "tasks": {"t": {"state": "tools", "stop_latched": False}}}
        request = {"kind": "swarm", "swarm_id": "s", "task_id": "t",
                   "swarm_job_kind": "tools", "steps": [{"type": "recipe"}, {"type": "recipe"}]}
        self.state.db.execute("INSERT INTO runs VALUES(?,?,?,?,?,?,?,?,?)",
                              ("r", "key", json.dumps(request), "m", "checkpointed", 1,
                               "Model suspended", 1, 1))
        self.state.db.execute("INSERT INTO steps VALUES(?,?,?)", ("r", 0, '{"receipt":"retained"}'))
        self.state.db.execute("INSERT INTO swarms VALUES(?,?)", ("s", json.dumps(self.doc)))

    def step(self):
        with self.state.lock:
            self.swarm._step(self.doc)
        self.jobs.resume.assert_not_called()
        self.jobs.stop.assert_not_called()

    def assert_checkpoint_retained(self):
        run = self.state.status("r", full=True)
        self.assertEqual("checkpointed", run["state"])
        self.assertEqual(1, run["step"])
        self.assertEqual([{"receipt": "retained"}], run["completed_steps"])
        self.assertFalse(self.doc["jobs"]["tools:t"]["handled"])
        self.assertEqual("tools_parked", self.doc["tasks"]["t"]["state"])

    def test_partial_checkpoint_allows_pause_without_requeue_or_losing_receipts(self):
        self.step()
        self.assertEqual("paused", self.swarm._get("s")["state"])
        self.assertEqual([], self.swarm._get("s")["reservations"])
        self.assert_checkpoint_retained()
        self.release.assert_called_once_with("m", "release", None, "s")

    def test_active_scheduler_control_prevents_pause_even_with_checkpoint_row(self):
        self.doc["tasks"]["t"]["state"] = "tools_parked"
        self.jobs.active["r"] = {}
        self.step()
        self.assertEqual("pausing", self.doc["state"])
        self.release.assert_not_called()
        self.jobs.active.clear()
        self.step()
        self.assertEqual("paused", self.doc["state"])
        self.assert_checkpoint_retained()

    def test_stale_parked_state_does_not_hide_queued_child(self):
        self.doc["tasks"]["t"]["state"] = "tools_parked"
        self.state.db.execute("UPDATE runs SET state='queued' WHERE id='r'")
        self.step()
        self.assertEqual("pausing", self.doc["state"])
        self.release.assert_not_called()

    def test_other_unsettled_child_prevents_pause(self):
        self.state.db.execute("INSERT INTO runs VALUES(?,?,?,?,?,?,?,?,?)",
                              ("r2", "key2", '{}', "m", "running", 0, None, 1, 1))
        self.doc["jobs"]["worker:u"] = {"run": "r2", "worker": "u", "kind": "worker", "handled": False}
        self.doc["tasks"]["u"] = {"state": "generating"}
        self.step()
        self.assertEqual("pausing", self.doc["state"])
        self.release.assert_not_called()

    def test_pending_release_is_retried_while_paused_after_reopen(self):
        self.release.side_effect = [{"state": "unloading"}, {"state": "unloaded"}]
        self.step()
        self.assertEqual("paused", self.swarm._get("s")["state"])
        self.assertEqual(["m"], self.swarm._get("s")["reservations"])
        self.doc = self.swarm._get("s")
        self.step()
        self.assertEqual([], self.swarm._get("s")["reservations"])
        self.assert_checkpoint_retained()
        self.assertEqual(2, self.release.call_count)

    def test_no_parked_child_still_pauses_without_dispatching_unadmitted_intent(self):
        self.doc["jobs"]["tools:t"].pop("run")
        self.step()
        self.assertEqual("paused", self.swarm._get("s")["state"])
        self.assertEqual([], self.swarm._get("s")["reservations"])
