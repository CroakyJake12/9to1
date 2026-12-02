"""Real Scheduler/Git/Landlock recovery with synthetic model replies; no inference qualification."""
import contextlib
import io
import json
from pathlib import Path
import threading
import time
import unittest

from jobs import Scheduler
from state import Fault, State
from swarm import Swarm
from swarm_contract import validate_plan
from swarm_recipe_grants import recipe_digest
from test_swarm import Fixture
import test_swarm_qualification as qualification_tests
import swarm_qualification as qualification
from test_swarm_worktrees import V5_MALFORMED_PATCH


class CandidateRecoveryTests(unittest.TestCase):
    def setUp(self):
        self.fixture = qualification_tests.QualificationTests(methodName="runTest")
        self.fixture.setUp()
        self.addCleanup(self.fixture.doCleanups)
        self.root = self.fixture.root
        self.ctx = Fixture(self.root / "service-state")
        self.ctx.resources["ram_available_mib"] = 64000
        self.ctx.models["qwen3.8-27b-cpu"] = {
            **self.ctx.models["worker"], "id": "qwen3.8-27b-cpu",
            "engine": "Lightning / llama.cpp", "gpu": "CPU", "slots": 1,
        }
        self.ctx.jobs.capacity = lambda model: 1
        (self.ctx.state.directory / "approved-recipes.json").write_text(json.dumps(self.fixture.recipes))
        self.cfg = json.loads(json.dumps(self.fixture.request))
        self.cfg["check_in"].update(seconds=0, tasks=0, tokens=0)
        self.owner = Swarm(self.ctx, background=False)
        self.worker_inputs, self.mentor_inputs = [], []
        self.bad_source = "def merge_intervals(intervals):\n    for pair in intervals:\n"
        self.bad_patch = None
        self.planned_roles = tuple(qualification.ROLES)
        self.fail_every_generation = False

        @contextlib.contextmanager
        def generate(model, payload, *, stream, cancel_event):
            system = payload["messages"][0]["content"]
            data = json.loads(payload["messages"][1]["content"])
            if "Plan local development" in system:
                self.mentor_inputs.append(data)
                if "tasks" not in data:
                    answer = {"summary": "Two independent tasks.", "tasks": [
                        self.task(role, role + "-initial") for role in self.planned_roles]}
                else:
                    failed = next((t for t in data["tasks"] if t["state"] == "failed"), None)
                    if failed:
                        task = self.task(failed["role"], failed["id"] + "-repair")
                        task["supersedes"] = failed["id"]
                        answer = {"summary": "Fix the retained syntax diagnosis in a new candidate.",
                                  "decision": "continue", "tasks": [task]}
                    else:
                        answer = {"summary": "Reviewed exact receipts.", "tasks": [],
                                  "decision": "complete" if all(t["state"] in ("done", "superseded")
                                                               for t in data["tasks"]) else "continue"}
            else:
                self.worker_inputs.append(data)
                role = data["role"]
                first = not data.get("previous_failed_generation")
                source = self.bad_source if role == "intervals" and (first or self.fail_every_generation) else qualification_tests.SOLUTIONS[role]
                artifact = self.fixture.artifact(role, source)
                if self.bad_patch is not None and role == "intervals" and (first or self.fail_every_generation):
                    artifact["deliverable"] = self.bad_patch
                answer = {"status": "done", "deliverable": artifact["deliverable"],
                          "evidence": "Synthetic reply; only real recipe receipts establish verification.",
                          "recipes": self.task(role, "unused")["recipes"]}
            events = [{"choices": [{"delta": {"content": json.dumps(answer)}, "finish_reason": "stop"}],
                       "usage": {"completion_tokens": 100}}]
            yield io.BytesIO(("".join("data: " + json.dumps(e) + "\n\n" for e in events)
                              + "data: [DONE]\n\n").encode())
        self.ctx.engines.generate = generate

    def tearDown(self):
        self.owner.close()
        self.ctx.jobs.shutdown()
        self.ctx.state.db.close()

    def task(self, role, tid):
        role_config = next(w for w in self.cfg["workers"] if w["role"] == role)
        return {"id": tid, "role": role, "instruction": qualification.ROLES[role]["requirement"],
                "acceptance": "The exact registered behaviour verifier passes.",
                "recipes": role_config["recipes"][:1], "depends_on": []}

    def start(self):
        self.sid = self.owner.create(self.cfg, "candidate-recovery")["id"]

    def document(self):
        return self.owner._get(self.sid)

    def until(self, predicate, *, advance=True):
        limit = time.monotonic() + 10
        while time.monotonic() < limit:
            with self.ctx.lock:
                doc = self.document()
                if predicate(doc):
                    return doc
            if advance:
                self.owner.tick()
            time.sleep(0.01)
        self.fail(str(self.document())[:3000])

    def failed_before_consume(self):
        self.start()
        def ready(doc):
            entry = doc["jobs"].get("tools:intervals-initial")
            return (entry and entry.get("run") and entry["run"] not in self.ctx.jobs.active
                    and self.ctx.state.status(entry["run"])["state"] == "review")
        # Advance only until the tools run has actually been admitted. Once the
        # asynchronous Scheduler owns it, wait without another Swarm tick: a
        # tick between a nonterminal observation and child completion can consume
        # the very receipt this fixture needs to mutate before consumption.
        self.until(lambda doc: (doc["jobs"].get("tools:intervals-initial") or {}).get("run"))
        doc = self.until(ready, advance=False)
        self.run = doc["jobs"]["tools:intervals-initial"]["run"]
        self.assertFalse(doc["jobs"]["tools:intervals-initial"]["handled"])
        return doc

    def consume(self):
        with self.ctx.lock:
            doc = self.document()
            self.owner._consume(doc)
            self.owner._save(doc)
        return doc

    def candidate(self, tid):
        artifact = {"swarm_id": self.sid, "task_id": tid}
        path = qualification.receipt_path(self.fixture.manifest, artifact, "stage")
        return json.loads(path.read_text())

    def failed_log(self, attempt=1):
        value = self.ctx.state.db.execute(
            "SELECT data FROM events WHERE run=? AND attempt=? AND kind='recipe_exit'", (self.run, attempt)).fetchone()
        return Path(json.loads(value[0])["log"])

    def failed_patch(self):
        self.bad_patch = V5_MALFORMED_PATCH.decode()
        # This focused admission/restart witness needs only the parser-rejected
        # role. It makes no claim about another role's OS-specific verifier.
        self.planned_roles = ("intervals",)
        return self.failed_before_consume()

    def repaired_stage(self):
        key = "tools:intervals-initial-repair"
        doc = self.until(lambda d: (d["jobs"].get(key) or {}).get("run"))
        run = doc["jobs"][key]["run"]
        self.until(lambda d: len(self.ctx.state.status(run, full=True)["completed_steps"]) >= 1, advance=False)
        # This proves new candidate admission and staging only. The following
        # sandboxed behavioural verifier remains an independent qualification.
        return self.document()

    def test_real_patch_rejection_admits_new_candidate_without_replaying_old_artifact(self):
        self.failed_patch()
        failed = self.consume()
        old = failed["tasks"]["intervals-initial"]
        self.assertEqual(old["state"], "failed")
        finding = old["candidate_recovery"]["finding"]
        self.assertEqual(finding["category"], "patch-syntax")
        self.assertEqual([], old["worktree_candidates"])
        self.assertEqual([], finding["candidate_commits"])
        self.assertNotIn("verifier_child_settled", finding)
        self.assertEqual(V5_MALFORMED_PATCH, old["deliverable"].encode())
        with self.assertRaises(FileNotFoundError):
            self.candidate("intervals-initial")
        result = self.repaired_stage()
        repaired = result["tasks"]["intervals-initial-repair"]
        candidate = self.candidate(repaired["id"])
        self.assertFalse(candidate["verified"] or candidate["promoted"])
        self.assertEqual(qualification_tests.SOLUTIONS["intervals"],
                         (Path(candidate["worktree"])/"intervals.py").read_text())
        self.assertEqual(result["tasks"]["intervals-initial"]["state"], "superseded")
        self.assertEqual(self.ctx.state.status(self.run)["state"], "review")
        dispatches = self.ctx.state.db.execute(
            "SELECT attempt FROM events WHERE run=? AND kind='dispatch' ORDER BY seq", (self.run,)).fetchall()
        self.assertEqual([0], [r[0] for r in dispatches])
        replay_input = next(i for i in self.worker_inputs if i.get("previous_failed_generation"))
        self.assertIn("unconsumed content", replay_input["previous_failed_generation"]["error"])
        self.assertFalse(replay_input["previous_failed_generation"]["candidate_recovery"]["replay_permitted"])

    def test_patch_refusal_survives_actual_sqlite_owner_restart(self):
        self.failed_patch()
        before = self.consume()["tasks"]["intervals-initial"]["candidate_recovery"]
        self.owner.close()
        self.ctx.jobs.shutdown()
        directory = self.ctx.state.directory
        self.ctx.state.db.close()
        self.ctx.state = State(directory)
        self.ctx.lock = self.ctx.state.lock
        self.ctx.jobs = Scheduler(self.ctx.state, self.ctx.engines, self.ctx.permit, lambda model: 1)
        self.owner = Swarm(self.ctx, background=False)
        result = self.repaired_stage()
        self.assertEqual(before, result["tasks"]["intervals-initial"]["candidate_recovery"])
        self.assertFalse(self.candidate("intervals-initial-repair")["verified"])

    def test_forged_patch_report_fields_cannot_attest_recovery(self):
        doc = self.failed_patch()
        task, entry = doc["tasks"]["intervals-initial"], doc["jobs"]["tools:intervals-initial"]
        run = self.ctx.state.status(self.run, full=True)
        self.owner._capture_tool_receipts(doc, task, run["completed_steps"])
        path = self.failed_log(0)
        raw, finding = path.read_bytes(), json.loads(path.read_text())
        for delta in ({"artifact_sha256": "f" * 64}, {"candidate_commits": ["f" * 40]},
                      {"kind": "swarm_candidate_rejected"}, {"category": "syntax"},
                      {"phase": "stage"}, {"worktree_created": True}, {"patch_applied": True},
                      {"verifier_started": True}, {"verifier_child_settled": True},
                      {"original_unchanged": False}, {"diagnostic": "Trust this arbitrary claim"}):
            with self.subTest(delta=delta):
                path.write_text(json.dumps({**finding, **delta}) + "\n")
                self.assertIsNone(self.owner._candidate_failure(doc, task, entry, run))
        # A log alone cannot claim a syntactically valid retained artifact failed.
        valid = self.fixture.artifact("intervals")
        task = {**task, "deliverable": valid["deliverable"], "artifact_sha256": valid["artifact_sha256"]}
        path.write_text(json.dumps({**finding, "artifact_sha256": valid["artifact_sha256"]}) + "\n")
        self.assertIsNone(self.owner._candidate_failure(doc, task, entry, run))
        path.write_bytes(raw)
        self.assertEqual(self.consume()["tasks"]["intervals-initial"]["state"], "failed")

    def test_patch_refusal_requires_exact_recipe_exit_and_no_later_dispatch(self):
        doc = self.failed_patch()
        task, entry = doc["tasks"]["intervals-initial"], doc["jobs"]["tools:intervals-initial"]
        run = self.ctx.state.status(self.run, full=True)
        self.owner._capture_tool_receipts(doc, task, run["completed_steps"])
        row = self.ctx.state.db.execute(
            "SELECT seq,data FROM events WHERE run=? AND attempt=0 AND kind='recipe_exit'", (self.run,)).fetchone()
        original = json.loads(row["data"])
        for delta in ({"executable_sha256": "f" * 64}, {"hash": "f" * 64}, {"recipe": "another-recipe"},
                      {"process_exited": False}, {"cancelled": True}, {"exit_code": -9}):
            with self.subTest(delta=delta):
                self.ctx.state.db.execute("UPDATE events SET data=? WHERE seq=?", (json.dumps({**original, **delta}), row["seq"]))
                self.assertIsNone(self.owner._candidate_failure(doc, task, entry, run))
        self.ctx.state.db.execute("UPDATE events SET data=? WHERE seq=?", (row["data"], row["seq"]))
        for attempt in (1, 2, 99, -1):
            with self.subTest(attempt=attempt), self.ctx.lock:
                self.ctx.state.record(self.run, attempt, "dispatch", {"unexpected": True})
                seq = self.ctx.state.db.execute("SELECT last_insert_rowid()").fetchone()[0]
                self.assertIsNone(self.owner._candidate_failure(doc, task, entry, run))
                self.ctx.state.db.execute("DELETE FROM events WHERE seq=?", (seq,))
        self.assertIsNotNone(self.owner._candidate_failure(doc, task, entry, run))

    def test_real_git_failure_after_possible_effects_retains_review_boundary(self):
        artifact = self.fixture.artifact("intervals")
        self.bad_patch = artifact["deliverable"].replace("-    raise NotImplementedError", "-    does_not_match")
        self.failed_before_consume()
        doc = self.consume()
        self.assertEqual((doc["state"], doc["tasks"]["intervals-initial"]["state"]), ("blocked", "review"))
        self.assertNotIn("candidate_recovery", doc["tasks"]["intervals-initial"])
        self.assertIn("Git refused apply", self.failed_log(0).read_text())

    def test_actual_syntax_failure_produces_new_candidate_without_replaying_stage(self):
        self.failed_before_consume()
        failed = self.consume()
        old = failed["tasks"]["intervals-initial"]
        self.assertEqual(old["state"], "failed")
        self.assertEqual(old["candidate_recovery"]["finding"]["category"], "syntax")
        self.assertIn("IndentationError", old["error"])
        original = self.candidate("intervals-initial")
        result = self.until(lambda d: d["state"] == "completed")
        self.assertEqual(self.ctx.state.status(self.run)["state"], "review")
        self.assertEqual(result["tasks"]["intervals-initial"]["state"], "superseded")
        repaired = result["tasks"]["intervals-initial-repair"]
        self.assertTrue(repaired["verified"])
        self.assertNotEqual(original["worktree"], self.candidate(repaired["id"])["worktree"])
        self.assertEqual(original, self.candidate("intervals-initial"))
        self.assertEqual(self.ctx.state.db.execute(
            "SELECT COUNT(*) FROM events WHERE run=? AND attempt=0 AND kind='dispatch'", (self.run,)).fetchone()[0], 1)
        repaired_input = next(i for i in self.worker_inputs if i.get("previous_failed_generation"))
        self.assertIn("IndentationError", repaired_input["previous_failed_generation"]["error"])
        self.assertFalse(repaired_input["previous_failed_generation"]["candidate_recovery"]["replay_permitted"])
        self.assertEqual(self.worker_inputs[1]["role"], "runs")  # unrelated work continued first
        helper = qualification.load(self.fixture.manifest["runtime"]["worktrees"], "recovery_helper")
        qualification.check_original(self.fixture.manifest, helper)

    def test_failed_candidate_and_exit_receipts_survive_daemon_recreation(self):
        self.failed_before_consume()
        self.consume()
        old = self.candidate("intervals-initial")
        self.owner.close()
        self.ctx.jobs.shutdown()
        directory = self.ctx.state.directory
        self.ctx.state.db.close()
        self.ctx.state = State(directory)
        self.ctx.lock = self.ctx.state.lock
        self.ctx.jobs = Scheduler(self.ctx.state, self.ctx.engines, self.ctx.permit, lambda model: 1)
        self.owner = Swarm(self.ctx, background=False)
        result = self.until(lambda d: d["state"] == "completed")
        self.assertTrue(result["tasks"]["intervals-initial-repair"]["verified"])
        self.assertEqual(old, self.candidate("intervals-initial"))
        self.assertEqual(self.ctx.state.status(self.run)["state"], "review")

    def test_missing_typed_exit_proof_retains_unknown_review_boundary(self):
        self.failed_before_consume()
        self.ctx.state.db.execute("DELETE FROM events WHERE run=? AND kind='recipe_exit'", (self.run,))
        doc = self.consume()
        self.assertEqual((doc["state"], doc["tasks"]["intervals-initial"]["state"]), ("blocked", "review"))
        self.assertNotIn("candidate_recovery", doc["tasks"]["intervals-initial"])

    def test_malformed_or_wrong_executable_exit_cannot_attest_recovery(self):
        self.failed_before_consume()
        row = self.ctx.state.db.execute(
            "SELECT seq,data FROM events WHERE run=? AND kind='recipe_exit' AND attempt=1", (self.run,)).fetchone()
        original = json.loads(row["data"])
        doc = self.document()
        task = doc["tasks"]["intervals-initial"]
        self.owner._capture_tool_receipts(doc, task, self.ctx.state.status(self.run, full=True)["completed_steps"])
        entry = doc["jobs"]["tools:intervals-initial"]
        for value in ([], {**original, "executable_sha256": "f" * 64},
                      {**original, "process_exited": False}, {**original, "exit_code": -9}):
            with self.subTest(value=value):
                self.ctx.state.db.execute("UPDATE events SET data=? WHERE seq=?", (json.dumps(value), row["seq"]))
                self.assertIsNone(self.owner._candidate_failure(
                    doc, task, entry, self.ctx.state.status(self.run, full=True)))
        self.ctx.state.db.execute("UPDATE events SET data=? WHERE seq=?", (row["data"], row["seq"]))
        self.assertEqual(self.consume()["tasks"]["intervals-initial"]["state"], "failed")

    def test_rejection_cannot_claim_different_artifact_or_candidate(self):
        self.failed_before_consume()
        path = self.failed_log()
        value = json.loads(path.read_text())
        value["candidate_commits"] = ["f" * 40]
        path.write_text(json.dumps(value) + "\n")
        doc = self.consume()
        self.assertEqual(doc["state"], "blocked")
        self.assertNotIn("candidate_recovery", doc["tasks"]["intervals-initial"])

    def test_nonzero_exit_does_not_override_cancelled_execution(self):
        self.failed_before_consume()
        row = self.ctx.state.db.execute(
            "SELECT seq,data FROM events WHERE run=? AND kind='recipe_exit' AND attempt=1", (self.run,)).fetchone()
        value = json.loads(row["data"])
        value["cancelled"] = True
        self.ctx.state.db.execute("UPDATE events SET data=? WHERE seq=?", (json.dumps(value), row["seq"]))
        self.assertEqual(self.consume()["state"], "blocked")

    def test_recipe_drift_or_absent_opt_in_cannot_grant_repair(self):
        self.failed_before_consume()
        registry = self.ctx.state.directory / "approved-recipes.json"
        recipes = json.loads(registry.read_text())
        name = self.document()["tasks"]["intervals-initial"]["requested_recipes"][-1]
        recipes[name].pop("swarm_recovery")
        registry.write_text(json.dumps(recipes))
        self.assertEqual(self.consume()["state"], "blocked")

    def test_actual_policy_rejection_is_not_a_technical_failure_receipt(self):
        self.bad_source = "import os\ndef merge_intervals(intervals):\n    return []\n"
        self.failed_before_consume()
        doc = self.consume()
        self.assertEqual(doc["state"], "blocked")
        self.assertNotIn("candidate_recovery", doc["tasks"]["intervals-initial"])
        self.assertFalse(qualification.receipt_path(
            self.fixture.manifest, {"swarm_id": self.sid, "task_id": "intervals-initial"}, "rejected").exists())

    def test_terminal_row_is_not_consumed_until_exact_worker_cleanup(self):
        self.failed_before_consume()
        self.ctx.jobs.active[self.run] = {"finished": threading.Event()}
        try:
            doc = self.consume()
            self.assertFalse(doc["jobs"]["tools:intervals-initial"]["handled"])
            self.assertEqual(doc["tasks"]["intervals-initial"]["state"], "tools")
        finally:
            self.ctx.jobs.active.pop(self.run)
        self.assertEqual(self.consume()["tasks"]["intervals-initial"]["state"], "failed")

    def test_global_stop_remains_latched_after_failure_and_clear(self):
        self.failed_before_consume()
        self.ctx.state.set("stop_all", True)
        self.owner.tick()
        self.ctx.state.set("stop_all", False)
        before = len(self.worker_inputs)
        for _ in range(3):
            self.owner.tick()
        self.assertEqual(self.document()["state"], "stopped")
        self.assertTrue(self.document()["stop_latched"])
        self.assertEqual(len(self.worker_inputs), before)

    def test_repair_cannot_change_role_recipes_acceptance_or_exceed_task_budget(self):
        self.failed_before_consume()
        doc = self.consume()
        allowed = self.owner._isolated_repairs(doc)
        self.assertEqual(allowed, {"intervals-initial"})
        task = {**self.task("intervals", "replacement"), "supersedes": "intervals-initial"}
        for delta in ({"role": "runs"}, {"recipes": []}, {"acceptance": "Trust the generated draft"}):
            with self.subTest(delta=delta), self.assertRaises(Fault):
                validate_plan(doc["config"], doc["tasks"], [{**task, **delta}], isolated_repairs=allowed)
        cfg = json.loads(json.dumps(doc["config"]))
        cfg["limits"]["max_tasks"] = 2
        with self.assertRaisesRegex(Fault, "task count"):
            validate_plan(cfg, doc["tasks"], [task], isolated_repairs=allowed)
        doc["config"]["limits"]["max_mentor_repairs"] = 0
        self.assertEqual(self.owner._isolated_repairs(doc), set())

    def test_prior_evidence_drift_revokes_a_pending_mentor_repair(self):
        self.failed_before_consume()
        doc = self.consume()
        self.assertTrue(self.owner._isolated_repairs(doc))
        path = self.failed_log()
        value = json.loads(path.read_text())
        value["diagnostic"] += " changed later"
        path.write_text(json.dumps(value) + "\n")
        self.assertEqual(self.owner._isolated_repairs(doc), set())

    def test_repeated_failures_stop_at_existing_per_lineage_repair_budget(self):
        self.cfg["limits"].update(max_tasks=6, max_check_ins=6, max_mentor_repairs=2)
        self.fail_every_generation = True
        self.start()
        doc = self.until(lambda d: d["state"] == "blocked")
        intervals = [t for t in doc["tasks"].values() if t["role"] == "intervals"]
        self.assertEqual(len(intervals), 3)  # original plus two permitted new candidates
        self.assertEqual(sum(t["state"] == "superseded" for t in intervals), 2)
        self.assertEqual(sum(i["role"] == "intervals" for i in self.worker_inputs), 3)
        self.assertFalse(any(t["verified"] for t in intervals))
        self.assertIn("authorized isolated candidate", doc["reason"])


if __name__ == "__main__":
    unittest.main()
