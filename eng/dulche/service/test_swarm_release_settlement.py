"""A stopped durable row is not proof of scheduler settlement."""
import json
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock

from state import State
from swarm import Swarm


class ReleaseSettlementTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.state = State(Path(directory.name))
        self.addCleanup(self.state.db.close)
        self.jobs = SimpleNamespace(active={})
        self.release = Mock(return_value={"state": "unloaded"})
        self.swarm = Swarm.__new__(Swarm)
        self.swarm.ctx = SimpleNamespace(state=self.state, jobs=self.jobs,
                                         swarm_residency=self.release)
        self.doc = {"id": "s", "state": "stopped", "reservations": ["m"],
                    "jobs": {"worker:t": {"run": "r", "handled": False}}}
        self.state.db.execute("INSERT INTO runs VALUES(?,?,?,?,?,?,?,?,?)",
                              ("r", "key", json.dumps({}), "m", "stopped", 0,
                               "Emergency stop", 1, 1))

    def attempt(self):
        with self.state.lock:
            self.swarm._release(self.doc)

    def assert_retained(self):
        self.assertEqual(["m"], self.doc["reservations"])
        self.release.assert_not_called()

    def test_stopped_row_with_active_control_retains_until_cleanup(self):
        self.jobs.active["r"] = {}
        self.attempt()
        self.assert_retained()
        self.jobs.active.clear()
        self.attempt()
        self.assertEqual([], self.doc["reservations"])
        self.release.assert_called_once_with("m", "release", None, "s")

    def test_handled_child_does_not_hide_active_control(self):
        self.doc["jobs"]["worker:t"]["handled"] = True
        self.jobs.active["r"] = {}
        self.attempt()
        self.assert_retained()

    def test_queued_or_running_row_retains_reservation(self):
        for status in ("queued", "running"):
            with self.subTest(status=status):
                self.state.db.execute("UPDATE runs SET state=? WHERE id='r'", (status,))
                self.attempt()
                self.assert_retained()

    def test_missing_run_is_not_settlement(self):
        self.doc["jobs"]["worker:t"]["run"] = "missing"
        self.attempt()
        self.assert_retained()

    def test_settled_checkpoint_can_release_without_replaying_effects(self):
        self.state.db.execute("UPDATE runs SET state='checkpointed',step=1 WHERE id='r'")
        self.state.db.execute("INSERT INTO steps VALUES(?,?,?)", ("r", 0, '{"receipt":1}'))
        self.attempt()
        self.assertEqual([], self.doc["reservations"])
        self.assertEqual([{"receipt": 1}], self.state.status("r", full=True)["completed_steps"])

    def test_transitional_release_stays_retained_and_retries(self):
        self.release.side_effect = [{"state": "unloading"}, {"state": "unloaded"}]
        self.attempt()
        self.assertEqual(["m"], self.doc["reservations"])
        self.attempt()
        self.assertEqual([], self.doc["reservations"])
        self.assertEqual(2, self.release.call_count)

    def test_unadmitted_intent_does_not_require_model_custody(self):
        self.doc["jobs"]["worker:t"].pop("run")
        self.attempt()
        self.assertEqual([], self.doc["reservations"])
