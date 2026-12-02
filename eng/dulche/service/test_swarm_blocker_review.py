"""Real SQLite/Scheduler integration with mocked model replies; no GPU qualification."""

import contextlib
import io
import json
import threading
import time
import unittest
import tempfile
from pathlib import Path

from jobs import Scheduler
from state import Fault, State
from swarm import Swarm
from swarm_contract import configuration
from swarm_recipe_grants import child_stop_reason
from test_swarm import Fixture


class SimulatedCrash(BaseException):
    pass


class BlockerReviewTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        self.ctx = Fixture(self.root)
        self.owner = Swarm(self.ctx, background=False)
        self.cfg = {
            "objective": "Finish the scoped objective, recovering ordinary failures",
            "completion_criteria": "The implementation and its verification are complete",
            "working_directory": str(self.root),
            "mentor": {"model": "mentor"},
            "workers": [
                {"role": "developer", "model": "worker", "recipes": ["check"],
                 "autonomy": "approved_recipes", "verify_recipe": "check"},
                {"role": "reviewer", "model": "reviewer"},
            ],
            "max_workers": 2,
            "check_in": {"seconds": 0, "tasks": 0, "tokens": 0},
        }
        self.findings = []
        self.review_inputs = []
        self.review_gate = threading.Event()
        self.review_gate.set()
        original = self.ctx.engines.generate

        @contextlib.contextmanager
        def generate(model, payload, *, stream, cancel_event):
            if not payload["messages"][0]["content"].startswith("Independently review"):
                with original(model, payload, stream=stream, cancel_event=cancel_event) as result:
                    yield result
                return
            data = json.loads(payload["messages"][1]["content"])
            self.review_inputs.append((model, data, payload["messages"]))
            while not self.review_gate.wait(0.01):
                if cancel_event.is_set():
                    raise Fault(409, "Reviewer cancelled")
            snapshot = data["snapshot"]
            answer = {
                "snapshot_sha256": data["snapshot_sha256"],
                "working_agent_id": snapshot["working_agent_id"],
                "reviewer_agent_id": snapshot["reviewer_agent_id"],
                "decision": "blocked",
                "reason": "Required owner-controlled physical input is unavailable; its receipt records the constraint.",
                "evidence": [next(iter(snapshot["evidence"]))],
                "alternatives": ["Preserve the task and await the missing owner-controlled input."],
            }
            override = self.findings.pop(0) if self.findings else {}
            answer = override(answer) if callable(override) else {**answer, **override}
            event = {"choices": [{"delta": {"content": json.dumps(answer)}, "finish_reason": "stop"}],
                     "usage": {"completion_tokens": 32}}
            yield io.BytesIO(("data: " + json.dumps(event) + "\n\ndata: [DONE]\n\n").encode())

        self.ctx.engines.generate = generate

    def tearDown(self):
        self.review_gate.set()
        self.ctx.engines.gate.set()
        self.owner.close()
        self.ctx.jobs.shutdown()
        self.ctx.state.db.close()
        self.tmp.cleanup()

    def start(self):
        self.sid = self.owner.create(self.cfg, "blocker-test")["id"]
        return self.sid

    def public(self):
        return self.owner.handle("GET", ["swarms", self.sid])[1]

    def until(self, predicate):
        until = time.monotonic() + 5
        while time.monotonic() < until:
            self.owner.tick()
            view = self.public()
            if predicate(view):
                return view
            time.sleep(0.01)
        self.fail(str(self.public())[:3000])

    def propose(self, *, task_id="a", ready=False):
        self.start()
        with self.ctx.lock:
            doc = self.owner._get(self.sid)
            doc["tasks"] = {
                task_id: {
                    "id": task_id, "role": "developer",
                    "instruction": "Process the required physical input",
                    "acceptance": "Record verified output", "depends_on": [],
                    "recipes": [], "state": "failed", "verified": False,
                    "error": "The required owner-controlled physical input is unavailable.",
                }
            }
            if ready:
                doc["tasks"]["independent"] = {
                    "id": "independent", "role": "reviewer",
                    "instruction": "Complete independent documentation",
                    "acceptance": "A checked document", "depends_on": [],
                    "recipes": [], "state": "pending", "verified": False, "milestone": False,
                }
            self.owner._request_blocker_review(doc, "Cannot finish without the physical input", None)
            self.owner._save(doc)
        return self.public()

    def restart_owner(self):
        self.owner.close()
        self.owner = Swarm(self.ctx, background=False)

    def test_empty_continue_after_settlement_invokes_independent_review(self):
        original = self.ctx.engines.generate

        @contextlib.contextmanager
        def generate(model, payload, *, stream, cancel_event):
            if "Plan local development" in payload["messages"][0]["content"]:
                data = json.loads(payload["messages"][1]["content"])
                if "tasks" in data:
                    answer = {"decision": "continue", "summary": "Continue without new tasks.", "tasks": []}
                    event = {"choices": [{"delta": {"content": json.dumps(answer)}, "finish_reason": "stop"}]}
                    yield io.BytesIO(("data: " + json.dumps(event) + "\n\ndata: [DONE]\n\n").encode())
                    return
            with original(model, payload, stream=stream, cancel_event=cancel_event) as result:
                yield result

        self.ctx.engines.generate = generate
        self.start()
        result = self.until(lambda v: v["blocker_review_status"] == "confirmed")
        self.assertEqual("paused", result["state"])
        self.assertEqual(3, result["completed_tasks"])
        self.assertEqual(1, result["check_ins"])
        self.assertEqual(1, len(self.review_inputs))
        self.assertIn("without actionable authorized work", result["blocker_reviews"][0]["proposal"])
        self.restart_owner()
        self.assertEqual(result["blocker_reviews"], self.public()["blocker_reviews"])
        self.assertEqual(3, self.public()["completed_tasks"])

    def test_configuration_defaults_reuse_model_without_reusing_agent_context(self):
        cfg = configuration(self.ctx, self.cfg)
        self.assertEqual(cfg["mentor"], cfg["blocker_reviewer"])
        self.assertEqual(cfg["limits"]["max_blocker_reviews"], 2)
        for invalid in (True, -1, 17, 10**400):
            with self.subTest(invalid=str(invalid)[:12]), self.assertRaises(Fault):
                configuration(self.ctx, {**self.cfg, "limits": {"max_blocker_reviews": invalid}})

    def test_confirmed_blocker_has_separate_identity_exact_evidence_and_durable_receipt(self):
        self.propose()
        result = self.until(lambda v: v["blocker_review_status"] == "confirmed")
        record = result["blocker_reviews"][0]
        self.assertEqual(result["state"], "paused")
        self.assertIn("Incomplete, independently reviewed", result["reason"])
        self.assertNotEqual(record["working_agent_id"], record["reviewer_agent_id"])
        self.assertEqual(record["snapshot_sha256"], record["finding"]["snapshot_sha256"])
        self.assertEqual(record["finding"]["evidence"], ["task:a"])
        self.assertEqual(len(self.review_inputs), 1)
        self.assertEqual(len(self.review_inputs[0][2]), 2)
        request = self.ctx.state.status(record["finding"]["run"], full=True)["request"]
        self.assertEqual([s["type"] for s in request["steps"]], ["generate"])
        self.assertEqual(request["swarm_job_kind"], "blocker_review")
        self.restart_owner()
        self.assertEqual(self.public()["blocker_reviews"], result["blocker_reviews"])

    def test_explicit_review_model_uses_its_pinned_participant(self):
        self.cfg["blocker_reviewer"] = {"model": "reviewer"}
        self.propose()
        result = self.until(lambda v: v["blocker_review_status"] == "confirmed")
        self.assertEqual(self.review_inputs[0][0], "reviewer")
        self.assertEqual(result["blocker_reviews"][0]["reviewer_model"], "reviewer")
        run = result["blocker_reviews"][0]["finding"]["run"]
        self.assertEqual(self.ctx.state.status(run, full=True)["request"]["model"], "reviewer")

    def test_rejected_blocker_returns_concrete_alternative_to_mentor(self):
        self.findings = [{"decision": "continue", "reason": "Use the permitted local fixture first.",
                          "alternatives": ["Generate the local fixture and run its check."]}]
        self.propose()
        result = self.until(lambda v: v["blocker_review_status"] == "rejected")
        self.assertEqual(result["state"], "running")
        doc = self.owner._get(self.sid)
        mentor_input = json.loads(self.owner._mentor_messages(doc, True)[1]["content"])
        finding = mentor_input["blocker_findings"][0]["finding"]
        self.assertEqual(finding["alternatives"], ["Generate the local fixture and run its check."])
        self.assertFalse(doc["tasks"]["a"]["verified"])

    def test_self_review_identity_is_rejected_then_corrected_with_diagnostic(self):
        self.findings = [lambda a: {**a, "reviewer_agent_id": a["working_agent_id"]}]
        self.propose()
        result = self.until(lambda v: v["blocker_review_status"] == "confirmed")
        review = result["blocker_reviews"][0]
        self.assertEqual(len(review["attempts"]), 2)
        self.assertEqual(review["attempts"][0]["state"], "failed")
        self.assertIn("identities", review["diagnostics"][0]["error"])
        self.assertTrue(self.review_inputs[1][1]["diagnostics"])
        self.assertEqual(self.review_inputs[0][1]["snapshot"], self.review_inputs[1][1]["snapshot"])

    def test_unknown_evidence_cannot_confirm_and_exhaustion_is_explicitly_unconfirmed(self):
        self.findings = [{"evidence": ["invented"]}, {"evidence": []}]
        self.propose()
        result = self.until(lambda v: v["blocker_review_status"] == "unavailable")
        self.assertEqual(result["state"], "blocked")
        self.assertIn("unconfirmed", result["reason"])
        self.assertEqual(len(self.review_inputs), 2)
        self.assertNotIn("finding", result["blocker_reviews"][0])
        with self.assertRaises(Fault):
            self.owner.command(self.sid, "resume", {})
        self.owner.tick()
        self.assertEqual(len(self.review_inputs), 2)

    def test_no_review_budget_is_a_retained_unconfirmed_hold(self):
        self.cfg["limits"] = {"max_blocker_reviews": 0}
        self.propose()
        result = self.until(lambda v: v["blocker_review_status"] == "unavailable")
        self.assertEqual(len(self.review_inputs), 0)
        self.assertIn("unconfirmed", result["reason"])
        self.assertEqual(len(result["tasks"]), 1)

    def test_manual_observation_invalidates_inflight_finding_without_mutating_snapshot(self):
        self.review_gate.clear()
        initial = self.propose()["blocker_reviews"][0]["snapshot"]
        self.until(lambda v: bool(self.review_inputs))
        self.owner.command(self.sid, "check-in", {"note": "The physical input is now available."})
        self.review_gate.set()
        result = self.until(lambda v: v["blocker_review_status"] == "stale")
        record = result["blocker_reviews"][0]
        self.assertEqual(record["snapshot"], initial)
        self.assertEqual(result["state"], "running")
        self.assertIn("cannot authorize", result["reason"])

    def test_user_pause_is_not_reversed_by_rejected_blocker(self):
        self.findings = [{"decision": "continue"}]
        self.review_gate.clear()
        self.propose()
        self.until(lambda v: bool(self.review_inputs))
        self.owner.command(self.sid, "pause", {})
        self.review_gate.set()
        result = self.until(lambda v: v["state"] == "paused")
        self.assertEqual(result["blocker_review_status"], "rejected")
        self.owner.tick()
        self.assertEqual(self.public()["state"], "paused")

    def test_user_stop_cancels_review_and_never_requires_a_reviewer_verdict(self):
        self.review_gate.clear()
        self.propose()
        self.until(lambda v: bool(self.review_inputs))
        result = self.owner.command(self.sid, "stop", {})
        self.assertEqual(result["state"], "stopped")
        self.assertEqual(result["blocker_review_status"], "cancelled")
        self.review_gate.set()
        self.restart_owner()
        self.owner.tick()
        self.assertEqual(self.public()["state"], "stopped")
        self.assertEqual(len(self.review_inputs), 1)

    def test_emergency_stop_prevents_even_initial_reviewer_admission(self):
        self.propose()
        self.ctx.state.set("stop_all", True)
        self.owner.tick()
        self.assertEqual(self.public()["state"], "stopped")
        self.assertEqual(len(self.review_inputs), 0)
        self.assertEqual(self.ctx.state.db.execute("SELECT COUNT(*) FROM runs").fetchone()[0], 0)

    def test_lost_enqueue_ack_links_one_exact_review_run(self):
        self.propose()
        original = self.ctx.jobs.create

        def lose_ack(request, key):
            original(request, key)
            raise RuntimeError("Acknowledgement lost after commit")

        self.ctx.jobs.create = lose_ack
        result = self.until(lambda v: v["blocker_review_status"] == "confirmed")
        self.assertEqual(len(result["jobs"]), 1)
        self.assertEqual(self.ctx.state.db.execute("SELECT COUNT(*) FROM runs").fetchone()[0], 1)

    def test_restart_before_enqueue_recovers_the_saved_exact_intent(self):
        self._crash_and_recover(enqueued=False)

    def test_restart_after_enqueue_recovers_receipt_without_duplicate_review(self):
        self._crash_and_recover(enqueued=True)

    def _crash_and_recover(self, *, enqueued):
        self.propose()
        original = self.ctx.jobs.create

        def crash(request, key):
            if enqueued:
                original(request, key)
            raise SimulatedCrash()

        self.ctx.jobs.create = crash
        with self.assertRaises(SimulatedCrash):
            self.owner.tick()
        saved = self.owner._get(self.sid)
        intent = next(iter(saved["jobs"].values()))["intent"]
        self.assertEqual(intent["swarm_job_kind"], "blocker_review")
        self.assertEqual(self.ctx.state.db.execute("SELECT COUNT(*) FROM runs").fetchone()[0], int(enqueued))
        self.ctx.jobs.create = original
        self.restart_owner()
        result = self.until(lambda v: v["blocker_review_status"] == "confirmed")
        actual = self.ctx.state.status(result["blocker_reviews"][0]["finding"]["run"], full=True)["request"]
        self.assertEqual(intent, actual)
        self.assertEqual(self.ctx.state.db.execute("SELECT COUNT(*) FROM runs").fetchone()[0], 1)
        self.assertEqual(len(self.review_inputs), 1)

    def test_dispatch_guard_rejects_missing_or_self_owned_review_identity(self):
        self.propose()
        record = self.public()["blocker_reviews"][0]
        self.assertIsNone(child_stop_reason(self.ctx.state, self.sid, record["id"], "blocker_review"))
        self.assertIsNotNone(child_stop_reason(self.ctx.state, self.sid, "missing", "blocker_review"))
        with self.ctx.lock:
            doc = self.owner._get(self.sid)
            doc["blocker_reviews"][0]["reviewer_agent_id"] = record["working_agent_id"]
            self.owner._save(doc)
        self.assertIsNotNone(child_stop_reason(self.ctx.state, self.sid, record["id"], "blocker_review"))

    def test_ready_independent_work_runs_before_any_blocker_review(self):
        view = self.propose(ready=True)
        self.assertEqual(view["state"], "running")
        self.assertEqual(view["stage"], "worker_allocation")
        self.assertEqual(view["blocker_reviews"], [])
        result = self.until(lambda v: any(t["id"] == "independent" and t["state"] == "done" for t in v["tasks"]))
        self.assertEqual(len(self.review_inputs), 0)
        self.assertTrue(any(t["id"] == "a" and t["state"] == "failed" for t in result["tasks"]))

    def test_exhausted_malformed_mentor_output_receives_separate_blocker_review(self):
        self.cfg["limits"] = {"max_mentor_repairs": 0}
        self.ctx.engines.bad_plan = [{"id": "bad", "role": "unlisted",
                                     "instruction": "Do something", "acceptance": "A result"}]
        self.start()
        result = self.until(lambda v: v["blocker_review_status"] == "confirmed")
        self.assertEqual([j["kind"] for j in result["jobs"]], ["mentor_plan", "blocker_review"])
        review = result["blocker_reviews"][0]
        self.assertEqual(review["working_run"], result["jobs"][0]["run"])
        self.assertIn("run:plan:0", review["snapshot"]["evidence"])

    def test_worker_identity_is_disjoint_and_cannot_stop_the_independent_reviewer(self):
        self.review_gate.clear()
        initial = self.propose(task_id="blocker-1")
        self.assertNotEqual(initial["blocker_reviews"][0]["id"], "blocker-1")
        self.until(lambda v: bool(self.review_inputs))
        self.owner._stop_task(self.owner._get(self.sid), "blocker-1")
        self.review_gate.set()
        result = self.until(lambda v: v["blocker_review_status"] == "stale")
        review_run = next(j for j in result["jobs"] if j["kind"] == "blocker_review")["run"]
        self.assertEqual(self.ctx.state.status(review_run)["state"], "completed")
        self.assertTrue(result["tasks"][0]["stop_latched"])

    def test_manual_model_suspension_is_preserved_without_reviewer_override(self):
        self.propose()
        self.ctx.models["mentor"]["manual_suspended"] = True
        self.owner.tick()
        self.assertEqual(self.public()["state"], "blocked")
        self.assertEqual(len(self.review_inputs), 0)
        self.assertTrue(self.ctx.models["mentor"]["manual_suspended"])

    def test_rejected_blocker_guides_a_fresh_initial_plan_after_malformed_output(self):
        self.cfg["limits"] = {"max_mentor_repairs": 0}
        self.ctx.engines.bad_plan = [{"id": "bad", "role": "unlisted",
                                     "instruction": "Do something", "acceptance": "A result"}]

        def recover(answer):
            self.ctx.engines.bad_plan = None
            return {**answer, "decision": "continue",
                    "reason": "The configured developer role can handle the task.",
                    "alternatives": ["Correct the role identifier and produce a valid plan."]}

        self.findings = [recover]
        self.start()
        self.until(lambda v: len(self.ctx.engines.mentor_inputs) >= 2)
        next_plan = self.ctx.engines.mentor_inputs[1]
        self.assertNotIn("tasks", next_plan)
        self.assertEqual(next_plan["blocker_findings"][0]["status"], "rejected")
        self.assertIn("Correct the role identifier",
                      next_plan["blocker_findings"][0]["finding"]["alternatives"][0])

    def test_wrong_snapshot_digest_cannot_confirm(self):
        self.findings = [{"snapshot_sha256": "0" * 64}]
        self.propose()
        result = self.until(lambda v: v["blocker_review_status"] == "confirmed")
        review = result["blocker_reviews"][0]
        self.assertEqual(len(review["attempts"]), 2)
        self.assertIn("snapshot", review["diagnostics"][0]["error"])
        self.assertEqual(review["snapshot_sha256"], review["finding"]["snapshot_sha256"])

    def test_direct_reviewer_stop_stops_parent_without_waiting_for_review(self):
        self.review_gate.clear()
        self.propose()
        self.until(lambda v: bool(self.review_inputs))
        run = self.public()["jobs"][0]["run"]
        self.owner.on_job_stop(run)
        self.assertEqual(self.public()["state"], "stopped")
        self.assertEqual(self.public()["blocker_review_status"], "cancelled")

    def test_time_limit_cancels_pending_review_without_claiming_genuine_blocker(self):
        self.cfg["limits"] = {"max_seconds": 3600}
        self.propose()
        with self.ctx.lock:
            doc = self.owner._get(self.sid)
            doc["started_mono"] = time.monotonic() - doc["config"]["limits"]["max_seconds"] - 1
            self.owner._save(doc)
        self.owner.tick()
        self.assertEqual(self.public()["state"], "limit_reached")
        self.assertEqual(self.public()["blocker_review_status"], "cancelled")
        self.assertEqual(len(self.review_inputs), 0)

    def test_confirmed_receipt_recovers_with_new_database_connection_and_scheduler(self):
        self.propose()
        self.owner.tick()
        run = self.public()["jobs"][0]["run"]
        deadline = time.monotonic() + 3
        while self.ctx.state.status(run)["state"] != "completed" and time.monotonic() < deadline:
            time.sleep(0.01)
        self.assertEqual(self.ctx.state.status(run)["state"], "completed")
        self.assertEqual(self.public()["blocker_review_status"], "pending")
        self.owner.close()
        self.ctx.jobs.shutdown()
        self.ctx.state.db.close()
        self.ctx.state = State(self.root)
        self.ctx.lock = self.ctx.state.lock
        self.ctx.jobs = Scheduler(self.ctx.state, self.ctx.engines, self.ctx.permit, lambda _: 2)
        self.owner = Swarm(self.ctx, background=False)
        result = self.until(lambda v: v["blocker_review_status"] == "confirmed")
        self.assertEqual(result["blocker_reviews"][0]["finding"]["run"], run)
        self.assertEqual(self.ctx.state.db.execute("SELECT COUNT(*) FROM runs").fetchone()[0], 1)
        self.assertEqual(len(self.review_inputs), 1)

    def test_permission_refusal_is_not_sent_to_reviewer_to_override(self):
        @contextlib.contextmanager
        def refused(model, payload, **kwargs):
            raise Fault(403, "Explicit owner permission is absent")
            yield

        self.ctx.engines.generate = refused
        self.start()
        result = self.until(lambda v: v["state"] == "blocked")
        self.assertEqual(result["blocker_reviews"], [])
        self.assertEqual(len(result["jobs"]), 1)
        self.assertIn("permission", result["reason"])

    def test_failed_review_preserves_operator_pause(self):
        self.cfg["limits"] = {"max_blocker_reviews": 1}
        self.findings = [{"evidence": []}]
        self.review_gate.clear()
        self.propose()
        self.until(lambda v: bool(self.review_inputs))
        self.owner.command(self.sid, "pause", {})
        self.review_gate.set()
        result = self.until(lambda v: v["state"] == "paused")
        self.assertEqual(result["blocker_review_status"], "unavailable")
        self.assertEqual(result["state"], "paused")

    def test_actual_mentor_pause_proposal_is_reviewed_before_pausing(self):
        original = self.ctx.engines.generate

        @contextlib.contextmanager
        def proposing(model, payload, *, stream, cancel_event):
            data = json.loads(payload["messages"][1]["content"])
            if ("Plan local development" in payload["messages"][0]["content"] and "tasks" in data):
                answer = {"decision": "pause", "summary": "Physical acceptance still requires an owner input.",
                          "tasks": []}
                event = {"choices": [{"delta": {"content": json.dumps(answer)}, "finish_reason": "stop"}],
                         "usage": {"completion_tokens": 32}}
                yield io.BytesIO(("data: " + json.dumps(event) + "\n\ndata: [DONE]\n\n").encode())
            else:
                with original(model, payload, stream=stream, cancel_event=cancel_event) as response:
                    yield response

        self.ctx.engines.generate = proposing
        self.start()
        result = self.until(lambda v: v["blocker_review_status"] == "confirmed")
        record = result["blocker_reviews"][0]
        self.assertEqual(result["state"], "paused")
        self.assertEqual(result["decisions"][-1]["decision"], "pause")
        self.assertEqual(record["working_run"], result["decisions"][-1]["run"])
        self.assertEqual(len(self.review_inputs), 1)
        self.assertTrue(any(j["kind"] == "mentor_review" for j in result["jobs"]))
        self.assertNotEqual(record["finding"]["run"], record["working_run"])

    def test_alternating_reviewer_handoff_and_mentor_handback_share_one_gpu(self):
        self.cfg["strategy"] = "alternating"
        self.cfg["blocker_reviewer"] = {"model": "reviewer"}
        self.ctx.models["reviewer"].update(gpu="RTX 5080", state="unloaded")
        original = self.ctx.swarm_residency

        def one_model_per_gpu(mid, target, profile, owner):
            if target == "load" and any(
                other != mid and row["gpu"] == self.ctx.models[mid]["gpu"] and row["state"] == "loaded"
                for other, row in self.ctx.models.items()
            ):
                raise Fault(409, "GPU busy with another resident model")
            return original(mid, target, profile, owner)

        self.ctx.swarm_residency = one_model_per_gpu
        self.findings = [{"decision": "continue"}]
        self.propose()
        self.until(lambda v: v["blocker_review_status"] == "rejected")
        self.until(lambda v: bool(self.ctx.engines.mentor_inputs))
        transitions = [(mid, target) for mid, target, _, _ in self.ctx.transitions]
        self.assertLess(transitions.index(("mentor", "unload")), transitions.index(("reviewer", "load")))
        self.assertLess(transitions.index(("reviewer", "unload")), transitions.index(("mentor", "load")))
        self.assertEqual(len(self.review_inputs), 1)

    def test_pending_residency_alternative_invalidates_inflight_finding(self):
        self.review_gate.clear()
        initial = self.propose()["blocker_reviews"][0]
        self.until(lambda v: bool(self.review_inputs))
        self.owner.command(self.sid, "configure", {"strategy": "alternating"})
        self.review_gate.set()
        result = self.until(lambda v: v["blocker_review_status"] == "stale")
        self.assertEqual(initial["snapshot"]["residency"]["strategy"], "resident")
        self.assertEqual(result["blocker_reviews"][0]["snapshot_sha256"], initial["snapshot_sha256"])
        self.assertEqual(result["state"], "running")

    def test_pause_after_saved_unadmitted_review_intent_resumes_exact_request(self):
        self.propose()
        original = self.ctx.jobs.create

        def crash(request, key):
            raise SimulatedCrash()

        self.ctx.jobs.create = crash
        with self.assertRaises(SimulatedCrash):
            self.owner.tick()
        saved = self.owner._get(self.sid)
        intent = next(iter(saved["jobs"].values()))["intent"]
        self.ctx.jobs.create = original
        self.restart_owner()
        self.owner.command(self.sid, "pause", {})
        self.owner.tick()
        self.assertEqual(self.public()["state"], "paused")
        self.assertEqual(self.ctx.state.db.execute("SELECT COUNT(*) FROM runs").fetchone()[0], 0)
        self.owner.command(self.sid, "resume", {})
        result = self.until(lambda v: v["blocker_review_status"] == "confirmed")
        actual = self.ctx.state.status(result["blocker_reviews"][0]["finding"]["run"], full=True)["request"]
        self.assertEqual(actual, intent)
        self.assertEqual(self.ctx.state.db.execute("SELECT COUNT(*) FROM runs").fetchone()[0], 1)

    def test_pause_after_saved_unadmitted_mentor_intent_does_not_strand_old_claim(self):
        self.start()
        original = self.ctx.jobs.create

        def crash(request, key):
            raise SimulatedCrash()

        self.ctx.jobs.create = crash
        with self.assertRaises(SimulatedCrash):
            self.owner.tick()
        saved = self.owner._get(self.sid)
        intent = saved["jobs"]["plan:0"]["intent"]
        self.ctx.jobs.create = original
        self.restart_owner()
        self.owner.command(self.sid, "pause", {})
        self.owner.tick()
        self.assertEqual(self.public()["state"], "paused")
        self.owner.command(self.sid, "resume", {})
        self.until(lambda v: any(j["kind"] == "worker" for j in v["jobs"]))
        doc = self.owner._get(self.sid)
        self.assertIn("plan:0", doc["jobs"])
        self.assertNotIn("plan:1", doc["jobs"])
        self.assertEqual(self.ctx.state.status(doc["jobs"]["plan:0"]["run"], full=True)["request"], intent)

    def test_pending_configuration_can_release_review_stuck_before_admission(self):
        self.cfg["blocker_reviewer"] = {"model": "reviewer"}
        self.ctx.models["reviewer"].update(gpu="RTX 5080", state="unloaded")
        original = self.ctx.swarm_residency

        def unavailable(mid, target, profile, owner):
            if mid == "reviewer" and target == "load":
                raise Fault(409, "GPU busy with resident mentor")
            return original(mid, target, profile, owner)

        self.ctx.swarm_residency = unavailable
        self.propose()
        self.owner.tick()
        self.assertEqual(self.public()["stage"], "blocker_review")
        self.assertEqual(len(self.review_inputs), 0)
        self.owner.command(self.sid, "configure", {"strategy": "alternating"})
        self.owner.tick()
        self.assertEqual(self.public()["blocker_review_status"], "stale")
        self.assertEqual(self.public()["state"], "running")
        self.assertEqual(len(self.review_inputs), 0)


if __name__ == "__main__":
    unittest.main()
