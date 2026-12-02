"""Exercise scoped Stop through actual structural receipt projection and SQLite."""
import json
from pathlib import Path
import tempfile
import unittest

import test_swarm_scoped_stop_receipts as scoped
from swarm import Swarm


class StopProjectionCombinedTests(unittest.TestCase):
    def setUp(self):
        self.h = scoped.ScopedStopReceiptTests()
        self.addCleanup(self.h.doCleanups)
        self.h.setUp()
        root = tempfile.TemporaryDirectory()
        self.addCleanup(root.cleanup)
        self.root = Path(root.name)
        (self.root / "logs").mkdir()
        self.h.s.ctx.state.directory = self.root
        self.h.s._capture_tool_receipts = Swarm._capture_tool_receipts.__get__(self.h.s, Swarm)
        self.h.doc["id"] = "parent"
        self.h.doc["config"]["workers"] = [{"role": "dev", "recipe_outputs": {"stage": "git-patch-candidate"}}]

    def stage(self, *, foreign=False, state="completed"):
        self.h.add(state=state)
        task = self.h.doc["tasks"]["r"]
        task.update(id="r", role="dev", requested_recipes=["stage"], artifact_sha256="a" * 64)
        log = self.root / "logs" / "stage.log"
        log.write_text(json.dumps({"kind": "swarm_patch_candidate", "swarm_id": "parent",
                                   "task_id": "foreign" if foreign else "r", "artifact_sha256": "a" * 64,
                                   "base_commit": "b" * 40, "candidate_commit": "c" * 40,
                                   "paths": ["src.py"], "verified": False, "promoted": False}) + "\n")
        full = self.h.status("r", full=True)
        full["completed_steps"] = [{"recipe": "stage", "exit_code": 0, "log": str(log)}]
        self.h.db.execute("UPDATE child SET result=? WHERE id='r'", (json.dumps(full),))
        self.h.save(self.h.doc)
        return full["completed_steps"]

    def test_exact_staged_candidate_remains_unverified_after_stop(self):
        steps = self.stage()
        self.h.s._consume(self.h.doc)
        saved = self.h.reload()
        task = saved["tasks"]["r"]
        self.assertEqual(steps, task["verification"])
        self.assertEqual(1, len(task["worktree_candidates"]))
        self.assertEqual("c" * 40, task["worktree_candidates"][0]["candidate_commit"])
        self.assertFalse(task["worktree_candidates"][0]["verified"])
        self.assertFalse(task["worktree_candidates"][0]["promoted"])
        self.assertFalse(task["verified"])
        self.assertEqual("stopped", task["state"])
        self.assertEqual([], task["missing_worktree_receipts"])
        self.h.s._record_result.assert_not_called()
        self.h.s._consume(saved)
        self.assertEqual(saved, self.h.reload())

    def test_foreign_candidate_cannot_be_projected_as_own(self):
        steps = self.stage(foreign=True)
        self.h.s._consume(self.h.doc)
        task = self.h.reload()["tasks"]["r"]
        self.assertEqual(steps, task["verification"])
        self.assertEqual([], task["worktree_candidates"])
        self.assertEqual(["stage"], task["missing_worktree_receipts"])
        self.assertFalse(task["verified"])

    def test_uncertain_effect_does_not_reopen_terminal_parent(self):
        self.stage(state="review")
        self.h.doc["state"] = "stopped"
        self.h.save(self.h.doc)
        self.h.s._consume(self.h.doc)
        saved = self.h.reload()
        self.assertEqual("stopped", saved["state"])
        self.assertEqual("review", saved["tasks"]["r"]["state"])
        self.assertTrue(saved["tasks"]["r"]["stop_latched"])
        self.assertEqual("review", saved["jobs"]["r"]["outcome"])
        self.h.s._record_result.assert_not_called()
