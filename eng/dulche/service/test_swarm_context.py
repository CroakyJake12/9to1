"""CPU witnesses for retained-history continuation and scoped context recovery.

Models/token counts are synthetic. SQLite, immutable archives, scheduler dispatch
and artifact verification recipes execute for real in temporary directories.
"""

import contextlib
from copy import deepcopy
import io
import json
import os
from pathlib import Path
import shutil
import tempfile
import time
import unittest
from unittest import mock

from jobs import Scheduler
from state import Fault, State
from swarm import Swarm
from swarm_artifacts import record_artifact
from swarm_context import ContextBudgetExceeded, digest, encoded, project_history, retain_projection
from swarm_contract import validate_plan
from test_swarm import Fixture


def response(answer):
    events = [
        {"choices": [{"delta": {"content": json.dumps(answer)}}]},
        {"choices": [{"delta": {}, "finish_reason": "stop"}],
         "usage": {"completion_tokens": 12}},
    ]
    return io.BytesIO(("".join("data: " + json.dumps(e) + "\n\n" for e in events)
                       + "data: [DONE]\n\n").encode())


class ProjectionTests(unittest.TestCase):
    @staticmethod
    def archive_messages():
        return [{"role": "user", "content": json.dumps({"tasks": [
            {"id": "completed", "state": "done", "deliverable": "retained body " * 1000}]})}]

    def test_only_settled_bodies_shrink_and_all_task_constraints_remain_exact(self):
        data = {
            "objective": "Finish the retained objective",
            "completion_criteria": "Observed tests and a commit",
            "project_state": {"explicit_text_sources": [{"text": "do not discard " * 4000}]},
            "human_observations": [{"note": "Keep the original API"}],
            "decisions": [{"summary": "Keep compatible file formats"}],
            "tasks": [
                {"id": "finished", "state": "done", "instruction": "Implement scoped change",
                 "acceptance": "Required behavioural checks", "recipes": ["verify"],
                 "verified": True, "verification": [{"exit_code": 0, "log": "/retained/log"}],
                 "deliverable": "original body " * 4000},
                {"id": "active", "state": "pending", "instruction": "Continue working",
                 "acceptance": "Do not weaken this", "deliverable": "active text " * 4000},
                {"id": "uncertain", "state": "review", "deliverable": "uncertain effect " * 4000},
            ],
        }
        messages = [{"role": "system", "content": "Existing system rules"},
                    {"role": "user", "content": json.dumps(data)}]
        original = deepcopy(messages)
        projected, references = project_history(messages, "mentor_review", "/retained/history.json")
        self.assertEqual(original, messages)
        self.assertEqual(messages[0], projected[0])
        self.assertEqual(len(references), 1)
        actual = json.loads(projected[1]["content"])
        self.assertEqual(data["tasks"][1:], actual["tasks"][1:])
        retained = actual["tasks"][0].pop("retained_deliverable")
        self.assertEqual({k: v for k, v in data["tasks"][0].items() if k != "deliverable"},
                         actual["tasks"][0])
        self.assertEqual(len(data["tasks"][0]["deliverable"]), retained["characters"])
        for key in ("objective", "completion_criteria", "project_state", "human_observations", "decisions"):
            self.assertEqual(data[key], actual[key])
        self.assertLess(len(encoded(projected)), len(encoded(messages)))

    def test_worker_dependencies_and_initial_source_are_never_silently_shortened(self):
        messages = [{"role": "system", "content": "Worker rules"},
                    {"role": "user", "content": json.dumps({
                        "dependency_deliverables": [{"deliverable": "source " * 20000}],
                        "project_state": {"text": "source " * 20000}})}]
        self.assertIsNone(project_history(messages, "worker", "/history"))
        self.assertIsNone(project_history(messages, "mentor_plan", "/history"))
        self.assertIsNone(project_history(messages, "mentor_review", "/history"))

    def test_existing_shared_archive_directories_are_rejected_without_chmod(self):
        for shared_level in ("parent", "swarm"):
            with self.subTest(shared_level=shared_level), tempfile.TemporaryDirectory() as temporary:
                state = Path(temporary)
                parent = state / "swarm-context"
                root = parent / ("a" * 32)
                parent.mkdir(mode=0o700)
                root.mkdir(mode=0o700)
                shared = parent if shared_level == "parent" else root
                shared.chmod(0o750)
                with self.assertRaisesRegex(Fault, "private"):
                    retain_projection(state, "a" * 32, self.archive_messages(), "mentor_review")
                self.assertEqual(0o750, shared.stat().st_mode & 0o777)
                self.assertEqual([], list(root.iterdir()))

    def test_existing_shared_archive_file_is_rejected_and_preserved(self):
        with tempfile.TemporaryDirectory() as temporary:
            messages = self.archive_messages()
            _, proof = retain_projection(temporary, "a" * 32, messages, "mentor_review")
            target = Path(proof["history_path"])
            target.chmod(0o640)
            with self.assertRaisesRegex(Fault, "private"):
                retain_projection(temporary, "a" * 32, messages, "mentor_review")
            self.assertEqual(0o640, target.stat().st_mode & 0o777)
            self.assertEqual(encoded(messages), target.read_bytes())
            self.assertEqual([target], list(target.parent.iterdir()))

    def test_directory_replacement_during_publication_cannot_publish_to_replacement(self):
        with tempfile.TemporaryDirectory() as temporary:
            state = Path(temporary)
            root = state / "swarm-context" / ("a" * 32)
            displaced = state / "displaced"
            original_link = os.link

            def swap(*args, **kwargs):
                root.rename(displaced)
                root.mkdir(mode=0o700)
                return original_link(*args, **kwargs)

            with mock.patch("swarm_context.os.link", side_effect=swap):
                with self.assertRaisesRegex(Fault, "directory.*changed"):
                    retain_projection(state, "a" * 32, self.archive_messages(), "mentor_review")
            self.assertEqual([], list(root.iterdir()))
            self.assertFalse(any(p.name.startswith(".context-") for p in displaced.iterdir()))

    def test_directory_replacement_during_recovery_refuses_saved_proof(self):
        with tempfile.TemporaryDirectory() as temporary:
            state = Path(temporary)
            messages = self.archive_messages()
            _, proof = retain_projection(state, "a" * 32, messages, "mentor_review")
            target = Path(proof["history_path"])
            root = target.parent
            displaced = state / "displaced"
            original_open = os.open

            def swap(path, flags, *args, **kwargs):
                if Path(path).name == target.name:
                    root.rename(displaced)
                    root.mkdir(mode=0o700)
                    (root / target.name).write_bytes(encoded(messages))
                    (root / target.name).chmod(0o600)
                return original_open(path, flags, *args, **kwargs)

            with mock.patch("swarm_context.os.open", side_effect=swap):
                with self.assertRaisesRegex(Fault, "directory.*changed"):
                    retain_projection(state, "a" * 32, messages, "mentor_review", expected_receipt=proof)
            self.assertEqual(encoded(messages), (displaced / target.name).read_bytes())
            self.assertEqual(encoded(messages), target.read_bytes())

    def test_file_replacement_during_publication_refuses_new_proof(self):
        with tempfile.TemporaryDirectory() as temporary:
            state = Path(temporary)
            root = state / "swarm-context" / ("a" * 32)
            messages = self.archive_messages()
            target = root / (digest(messages) + ".json")
            displaced = target.with_suffix(".original")
            original_link = os.link

            def swap(*args, **kwargs):
                original_link(*args, **kwargs)
                target.rename(displaced)
                target.write_bytes(b"replacement")
                target.chmod(0o600)

            with mock.patch("swarm_context.os.link", side_effect=swap):
                with self.assertRaisesRegex(Fault, "immutable source"):
                    retain_projection(state, "a" * 32, messages, "mentor_review")
            self.assertEqual(encoded(messages), displaced.read_bytes())
            self.assertEqual(b"replacement", target.read_bytes())
            self.assertFalse(any(p.name.startswith(".context-") for p in root.iterdir()))

    def test_file_replacement_during_recovery_refuses_saved_proof(self):
        with tempfile.TemporaryDirectory() as temporary:
            messages = self.archive_messages()
            _, proof = retain_projection(temporary, "a" * 32, messages, "mentor_review")
            target = Path(proof["history_path"])
            displaced = target.with_suffix(".original")
            original_open = os.open

            def swap(path, flags, *args, **kwargs):
                fd = original_open(path, flags, *args, **kwargs)
                if Path(path).name == target.name:
                    target.rename(displaced)
                    target.write_bytes(b"not the original retained history")
                    target.chmod(0o600)
                return fd

            with mock.patch("swarm_context.os.open", side_effect=swap):
                with self.assertRaisesRegex(Fault, "archive changed"):
                    retain_projection(temporary, "a" * 32, messages, "mentor_review",
                                      expected_receipt=proof)
            self.assertEqual(encoded(messages), displaced.read_bytes())
            self.assertEqual(b"not the original retained history", target.read_bytes())

    def test_archive_fsync_failure_removes_unpublished_temporary_file(self):
        with tempfile.TemporaryDirectory() as temporary:
            with mock.patch("swarm_context.os.fsync", side_effect=OSError("Synthetic disk flush failure")):
                with self.assertRaisesRegex(OSError, "disk flush failure"):
                    retain_projection(temporary, "a" * 32, self.archive_messages(), "mentor_review")
            self.assertEqual([], list((Path(temporary) / "swarm-context" / ("a" * 32)).iterdir()))


class ContextRepairContractTests(unittest.TestCase):
    def setUp(self):
        grant = {"autonomy": "approved_recipes", "recipes": ["patch", "check"],
                 "verify_recipe": "check"}
        self.config = {
            "workers": [
                {"role": "developer", **grant},
                {"role": "larger", **grant},
                {"role": "unverified", **grant, "verify_recipe": None},
                {"role": "other-verifier", **grant, "verify_recipe": "patch"},
                {"role": "draft", "autonomy": "draft", "recipes": [], "verify_recipe": None},
            ],
            "limits": {"max_tasks": 16},
        }
        self.plan = [
            {"id": "source", "role": "developer", "instruction": "Read the original API",
             "acceptance": "Retain compatibility constraints", "recipes": []},
            {"id": "large", "role": "developer", "instruction": "Implement the specified parser",
             "acceptance": "Required parser tests pass", "recipes": ["patch", "check"],
             "depends_on": ["source"]},
        ]
        self.existing = validate_plan(self.config, {}, self.plan)
        self.existing["source"].update(state="done", verified=False)
        self.existing["large"].update(state="failed", context_failure={
            "kind": "pre_admission_context", "generation_dispatched": False,
            "recipes_dispatched": False})
        self.replacement = {**self.plan[1], "id": "retry", "role": "larger", "supersedes": "large"}

    def test_context_replacement_rejects_weaker_objective_checks_sources_or_verifier(self):
        original = deepcopy(self.existing)
        for change in (
            {"instruction": "Write a brief summary instead"},
            {"acceptance": "Any summary is sufficient"},
            {"recipes": []},
            {"recipes": ["check"]},
            {"depends_on": []},
            {"role": "unverified"},
            {"role": "other-verifier"},
            {"role": "draft", "recipes": []},
        ):
            with self.subTest(change=change), self.assertRaisesRegex(Fault, "Context recovery must retain"):
                validate_plan(self.config, self.existing, [{**self.replacement, **change}])
            self.assertEqual(original, self.existing)

    def test_equivalent_authorized_role_retains_contract_and_rewires_dependents(self):
        existing = deepcopy(self.existing)
        existing.update(validate_plan(self.config, {}, [{
            "id": "dependent", "role": "draft", "instruction": "Explain the result",
            "acceptance": "Explain observed behaviour", "depends_on": []}]))
        existing["dependent"]["depends_on"] = ["large"]
        result = validate_plan(self.config, existing, [{**self.replacement, "recipes": ["check", "patch"]}])
        self.assertEqual("superseded", result["large"]["state"])
        self.assertEqual("larger", result["retry"]["role"])
        for field in ("instruction", "acceptance", "depends_on"):
            self.assertEqual(existing["large"][field], result["retry"][field])
        self.assertEqual(set(existing["large"]["recipes"]), set(result["retry"]["recipes"]))
        self.assertEqual(["retry"], result["dependent"]["depends_on"])

    def test_pending_revision_and_later_generation_retry_cannot_shed_context_contract(self):
        pending = validate_plan(self.config, self.existing, [self.replacement])
        revision = {k: v for k, v in self.replacement.items() if k != "supersedes"}
        with self.assertRaisesRegex(Fault, "Context recovery must retain"):
            validate_plan(self.config, pending, [{**revision, "acceptance": "Any summary"}])
        revised = validate_plan(self.config, pending, [revision])
        self.assertEqual("large", revised["retry"]["supersedes"])
        revised["retry"].update(state="failed", error="Generation interrupted")
        next_retry = {**revision, "id": "retry-again", "supersedes": "retry"}
        with self.assertRaisesRegex(Fault, "Context recovery must retain"):
            validate_plan(self.config, revised, [{**next_retry, "instruction": "Unrelated objective"}])
        continued = validate_plan(self.config, revised, [next_retry])
        self.assertEqual(self.existing["large"]["instruction"], continued["retry-again"]["instruction"])
        self.assertEqual("retry", continued["retry-again"]["supersedes"])


class SwarmContextTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        disk_type = type(shutil.disk_usage(self.root))
        self.storage = mock.patch("shutil.disk_usage", return_value=disk_type(200 * 2**30, 0, 100 * 2**30))
        self.storage.start()
        self.ctx = Fixture(self.root)
        self.s = Swarm(self.ctx, background=False)
        self.cfg = {
            "objective": "Implement and verify scoped changes",
            "working_directory": str(self.root),
            "completion_criteria": "All tasks retain actual output and evidence",
            "mentor": {"model": "mentor", "context": 16384},
            "workers": [
                {"role": "developer", "model": "worker", "recipes": ["check"],
                 "verify_recipe": "check", "autonomy": "approved_recipes"},
                {"role": "reviewer", "model": "reviewer"},
            ],
            "max_workers": 2, "strategy": "resident",
            "check_in": {"seconds": 0, "tasks": 0, "tokens": 0},
        }

    def tearDown(self):
        self.ctx.engines.gate.set()
        self.s.close()
        self.ctx.jobs.shutdown()
        self.ctx.state.db.close()
        self.storage.stop()
        self.tmp.cleanup()

    def start(self):
        self.sid = self.s.create(self.cfg, "context-test")["id"]

    def document(self):
        with self.ctx.lock:
            return self.s._get(self.sid)

    def until(self, predicate):
        until = time.monotonic() + 7
        while time.monotonic() < until:
            self.s.tick()
            doc = self.document()
            if predicate(doc):
                return doc
            time.sleep(.01)
        self.fail(str(self.document())[-4000:])

    def seeded_review(self):
        self.start()
        doc = self.document()
        doc["tasks"] = validate_plan(doc["config"], {}, [
            {"id": "one", "role": "developer", "instruction": "Preserved instruction",
             "acceptance": "Preserved acceptance", "recipes": []},
            {"id": "two", "role": "developer", "instruction": "Preserved second instruction",
             "acceptance": "Preserved second acceptance", "recipes": []},
        ])
        for task in doc["tasks"].values():
            task.update(state="done", deliverable="retained source output " * 2200,
                        worker_evidence="Draft output; actual execution not asserted")
            record_artifact(self.ctx.state.directory, self.sid, task)
        doc.update(stage="mentor_check_in", check_ins=1)
        self.s._save(doc)
        return doc

    def test_overflow_automatically_continues_with_full_durable_history_and_no_false_verification(self):
        original = self.seeded_review()
        counts = []
        def count(mid, messages):
            counts.append(deepcopy(messages))
            return {"input_tokens": len(encoded(messages)) // 4, "method": "synthetic byte ratio"}
        self.ctx.count_prompt = count
        result = self.until(lambda d: d["state"] == "completed_unverified")
        self.assertEqual(original["tasks"], result["tasks"])
        self.assertTrue(counts)
        job = next(j for j in result["jobs"].values() if j["kind"] == "mentor_review")
        proof = job["context_check"]["projection"]
        retained = json.loads(Path(proof["history_path"]).read_text())
        self.assertEqual(proof["source_sha256"], digest(retained))
        self.assertEqual(original["tasks"]["one"]["deliverable"],
                         json.loads(retained[1]["content"])["tasks"][0]["deliverable"])
        self.assertEqual(0, sum(t["verified"] for t in result["tasks"].values()))
        self.assertTrue(all("retained_deliverable" in t for t in self.ctx.engines.mentor_inputs[0]["tasks"]))
        self.assertEqual(1, len(result["jobs"]))

    def prepare_pending_projection(self):
        doc = self.seeded_review()
        messages = self.s._mentor_messages(doc, True)
        with mock.patch.object(self.s, "_context_budget", side_effect=[
                ContextBudgetExceeded("Too large before admission", {"context": 16384}), None]):
            self.assertFalse(self.s._generate(doc, "review:1:0", "mentor_review", "mentor", "mentor",
                                               doc["config"]["mentor"], messages))
        return doc, messages

    def test_pending_projection_survives_sqlite_and_scheduler_recreation(self):
        doc, _ = self.prepare_pending_projection()
        receipt = deepcopy(doc["context_projections"]["review:1:0"])
        self.s.close()
        self.ctx.jobs.shutdown()
        self.ctx.state.db.close()
        self.ctx.state = State(self.root)
        self.ctx.lock = self.ctx.state.lock
        self.ctx.jobs = Scheduler(self.ctx.state, self.ctx.engines, self.ctx.permit, lambda mid: 2)
        self.s = Swarm(self.ctx, background=False)
        result = self.until(lambda d: d["state"] == "completed_unverified")
        self.assertEqual(receipt, result["context_projections"]["review:1:0"])
        self.assertEqual(doc["tasks"], result["tasks"])
        self.assertEqual(1, len(result["jobs"]))

    def test_missing_or_changed_archive_cannot_silently_replace_retained_history(self):
        doc, messages = self.prepare_pending_projection()
        archive = Path(doc["context_projections"]["review:1:0"]["history_path"])
        archive.write_text("[]")
        with self.assertRaisesRegex(Fault, "immutable source"):
            self.s._generate(doc, "review:1:0", "mentor_review", "mentor", "mentor",
                             doc["config"]["mentor"], messages)
        self.assertFalse(doc["jobs"])
        self.assertFalse(self.ctx.engines.mentor_inputs)

    def test_missing_pending_archive_refuses_replay_without_recreating_evidence(self):
        doc, messages = self.prepare_pending_projection()
        archive = Path(doc["context_projections"]["review:1:0"]["history_path"])
        archive.unlink()
        with self.assertRaisesRegex(Fault, "Retained Swarm context"):
            self.s._generate(doc, "review:1:0", "mentor_review", "mentor", "mentor",
                             doc["config"]["mentor"], messages)
        self.assertFalse(archive.exists())
        self.assertFalse(doc["jobs"])
        self.assertFalse(self.ctx.engines.mentor_inputs)

    def test_pending_projection_receipt_mismatch_refuses_admission(self):
        doc, messages = self.prepare_pending_projection()
        saved = doc["context_projections"]["review:1:0"]
        archive = Path(saved["history_path"])
        original = archive.read_bytes()
        saved["projected_sha256"] = "0" * 64
        with self.assertRaisesRegex(Fault, "projection receipt"):
            self.s._generate(doc, "review:1:0", "mentor_review", "mentor", "mentor",
                             doc["config"]["mentor"], messages)
        self.assertEqual(original, archive.read_bytes())
        self.assertFalse(doc["jobs"])
        self.assertFalse(self.ctx.engines.mentor_inputs)

    def test_lost_admission_reuses_exact_intent_before_new_context_or_retrieval(self):
        self.start()
        doc = self.document()
        messages = self.s._mentor_messages(doc, False)
        with mock.patch.object(self.ctx.jobs, "create", side_effect=Fault(503, "Before admission")):
            with self.assertRaisesRegex(Fault, "Before admission"):
                self.s._generate(doc, "plan:0", "mentor_plan", "mentor", "mentor",
                                 doc["config"]["mentor"], messages)
        saved = self.document()
        self.assertIn("context_check", saved["jobs"]["plan:0"])
        with mock.patch("swarm.for_swarm", side_effect=AssertionError("Do not rebuild saved intent")):
            self.assertTrue(self.s._generate(saved, "plan:0", "mentor_plan", "mentor", "mentor",
                                              saved["config"]["mentor"], [{"role": "user", "content": "changed"}]))
        run = self.ctx.state.status(saved["jobs"]["plan:0"]["run"], full=True)
        self.assertEqual(messages, run["request"]["steps"][0]["payload"]["messages"])
        self.assertEqual(1, self.ctx.state.db.execute("SELECT count(*) FROM runs").fetchone()[0])

    def test_one_overlarge_worker_continues_other_work_then_moves_unchanged_task_to_larger_role(self):
        self.cfg["mentor"]["context"] = 32768
        self.cfg["workers"][0]["context"] = 16384
        self.cfg["workers"].append({
            "role": "larger", "model": "local-mentor", "context": 32768,
            "recipes": ["check"], "verify_recipe": "check", "autonomy": "approved_recipes"})
        self.cfg["limits"] = {"max_output_tokens": 8192}
        self.ctx.engines.bad_plan = [
            {"id": "a", "role": "developer", "instruction": "overlarge " + "x" * 7990,
             "acceptance": "Checks pass.", "recipes": ["check"]},
            {"id": "b", "role": "developer", "instruction": "Produce artifact B.",
             "acceptance": "Checks pass.", "recipes": ["check"]},
            {"id": "c", "role": "reviewer", "instruction": "Summarize A.",
             "acceptance": "Deliver summary.", "depends_on": ["a"]},
        ]
        self.ctx.count_prompt = lambda mid, messages: {
            "input_tokens": 20000 if mid == "worker" and "overlarge" in messages[1]["content"] else 2000,
            "method": "synthetic context limit witness"}
        original_generate = self.ctx.engines.generate
        @contextlib.contextmanager
        def generate(mid, payload, **kwargs):
            data = json.loads(payload["messages"][1]["content"])
            if "Plan local development" in payload["messages"][0]["content"] and "tasks" in data:
                self.ctx.engines.mentor_inputs.append(data)
                failed = next((t for t in data["tasks"] if t.get("context_failure") and t["state"] == "failed"), None)
                tasks = [] if failed is None else [{
                    "id": "a-repair", "role": "larger", "instruction": failed["instruction"],
                    "acceptance": failed["acceptance"], "recipes": ["check"], "supersedes": failed["id"]}]
                complete = all(t["state"] in {"done", "superseded"} for t in data["tasks"])
                yield response({"decision": "complete" if complete else "continue",
                                "summary": "Move the unchanged task to the authorized larger context role.", "tasks": tasks})
            elif data.get("role") == "larger":
                self.ctx.engines.worker_inputs.append((mid, data))
                yield response({"status": "done", "deliverable": "Completed Produce artifact A-REPAIR.",
                                "evidence": "Synthetic generation; actual verifier will inspect this artifact.",
                                "recipes": []})
            else:
                with original_generate(mid, payload, **kwargs) as result:
                    yield result
        self.ctx.engines.generate = generate
        self.start()
        result = self.until(lambda d: d["state"] == "completed_unverified")
        task = result["tasks"]["a"]
        self.assertEqual("superseded", task["state"])
        self.assertFalse(task["context_failure"]["generation_dispatched"])
        self.assertNotIn("worker:a", result["jobs"])
        self.assertNotIn("tools:a", result["jobs"])
        self.assertTrue(result["tasks"]["b"]["verified"])
        self.assertTrue(result["tasks"]["a-repair"]["verified"])
        self.assertEqual(task["instruction"], result["tasks"]["a-repair"]["instruction"])
        self.assertEqual(task["acceptance"], result["tasks"]["a-repair"]["acceptance"])
        self.assertEqual(task["recipes"], result["tasks"]["a-repair"]["recipes"])
        self.assertEqual(["a-repair"], result["tasks"]["c"]["depends_on"])
        inputs = [data["instruction"] for _, data in self.ctx.engines.worker_inputs]
        self.assertLess(inputs.index("Produce artifact B."), inputs.index(task["instruction"]))
        self.assertEqual(self.cfg["objective"], result["objective"])


if __name__ == "__main__":
    unittest.main()
