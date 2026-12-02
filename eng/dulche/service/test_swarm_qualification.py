"""Synthetic artifacts exercise fixture tooling; these tests perform no inference."""
from __future__ import annotations

import difflib
import contextlib
import hashlib
import io
import json
import os
from pathlib import Path
import signal
import subprocess
import tempfile
import unittest
from unittest import mock
from types import SimpleNamespace

from swarm_contract import configuration, project_snapshot
from swarm_recipe_grants import recipe_digest

from recipe_inputs import sealed_execution, validate_inputs
import swarm_qualification as fixture
from swarm_worktrees import git, combine
from state import Fault, State
from swarm import Swarm
from test_swarm_worktrees import V5_MALFORMED_PATCH

SOLUTIONS = {
    "intervals": """def merge_intervals(intervals):
    result = []
    for start, end in sorted(intervals):
        if result and start <= result[-1][1]:
            result[-1] = (result[-1][0], max(result[-1][1], end))
        else:
            result += [(start, end)]
    return result
""",
    "runs": """def encode_runs(values):
    result = []
    for value in values:
        if result and result[-1][0] == value:
            result[-1] = (value, result[-1][1] + 1)
        else:
            result += [(value, 1)]
    return result
""",
}


class QualificationTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        original = self.root/"original"
        original.mkdir()
        git(original, "init", "-q")
        (original/"sentinel.txt").write_text("Original source must stay unchanged.\n")
        git(original, "add", ".")
        git(original, "commit", "-m", "source baseline")
        self.prepared = fixture.prepare(self.root/"qualification", original)
        self.manifest = fixture.manifest_value(self.prepared["manifest"])
        self.recipes = json.loads(fixture.read_pin(self.prepared["proposed_recipes"]))
        self.request = json.loads(fixture.read_pin(self.prepared["swarm_request"]))
        self.original = original

    def test_invalid_fresh_budgets_refuse_before_creating_project(self):
        for index, value in enumerate((None, True, 59, 3601, 900.0, "900", float("inf"))):
            with self.subTest(value=value):
                destination = self.root / ("invalid-budget-" + str(index))
                with self.assertRaisesRegex(ValueError, "bounded integer budget"):
                    fixture.prepare(destination, self.original, max_seconds=value)
                self.assertFalse(destination.exists())

    def test_fresh_budget_is_frozen_without_extending_the_previous_bundle(self):
        original_request = fixture.read_pin(self.prepared["swarm_request"])
        self.assertEqual(json.loads(original_request)["limits"]["max_seconds"], 900)
        old_reference = dict(self.prepared["swarm_request"])
        self.prepared = fixture.prepare(self.root/"qualification-bounded", self.original,
                                        max_seconds=2700)
        self.manifest = fixture.manifest_value(self.prepared["manifest"])
        self.recipes = json.loads(fixture.read_pin(self.prepared["proposed_recipes"]))
        self.request = json.loads(fixture.read_pin(self.prepared["swarm_request"]))
        self.assertEqual(self.request["limits"]["max_seconds"], 2700)
        self.assertEqual(fixture.read_pin(old_reference), original_request)
        config = self.normalized_configuration()
        roles = fixture.validate_recorded_configuration(self.manifest, config, self.request, self.recipes)
        self.assertEqual(set(roles), {"intervals", "runs"})
        config["limits"]["max_seconds"] = 2701
        with self.assertRaisesRegex(ValueError, "policy or limits differ"):
            fixture.validate_recorded_configuration(self.manifest, config, self.request, self.recipes)
        self.assertEqual(fixture.read_pin(old_reference), original_request)

    def test_prepare_cli_freezes_requested_budget_before_any_dispatch(self):
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            status = fixture.main(["prepare", "--output", str(self.root/"cli-budget"),
                                   "--original-repo", str(self.original), "--max-seconds", "3600"])
        self.assertEqual(status, 0)
        prepared = json.loads(output.getvalue())
        self.assertFalse(prepared["swarm_started"] or prepared["model_started"] or
                         prepared["live_registry_written"] or prepared["qualification_complete"])
        _, _, request, _ = fixture.bundle_value(prepared["bundle"])
        self.assertEqual(request["limits"]["max_seconds"], 3600)

    def test_strata_route_is_explicit_frozen_and_does_not_start_a_model(self):
        previous = fixture.read_pin(self.prepared["swarm_request"])
        prepared = fixture.prepare(self.root/"strata-route", self.original, inference_route="strata")
        _, manifest, request, _ = fixture.bundle_value(prepared["bundle"])
        self.assertFalse(prepared["model_started"] or prepared["swarm_started"] or
                         prepared["live_registry_written"] or prepared["qualification_complete"])
        self.assertEqual("qwen3.8-flash-next-unsloth-ud-iq4_xs", manifest["model"])
        self.assertEqual(1, manifest["model_slots"])
        self.assertFalse(manifest["physical_parallelism_qualified"])
        for participant in [request["mentor"], request["blocker_reviewer"], *request["workers"]]:
            self.assertEqual((manifest["model"], "Thunder / Strata", "RTX 5080", 32768, "disabled"),
                             tuple(participant[k] for k in ("model", "engine", "gpu", "context", "reasoning")))
        self.assertEqual(70, request["limits"]["min_free_disk_gib"])
        self.assertEqual(16384, request["limits"]["min_free_ram_mib"])
        self.assertEqual(previous, fixture.read_pin(self.prepared["swarm_request"]))

    def test_invalid_inference_route_refuses_before_creating_project(self):
        for index, route in enumerate((None, True, "auto", "external", {}, [])):
            destination = self.root/("invalid-route-"+str(index))
            with self.subTest(route=route), self.assertRaisesRegex(ValueError, "explicit supported"):
                fixture.prepare(destination, self.original, inference_route=route)
            self.assertFalse(destination.exists())

    def test_strata_normalization_preserves_exact_route_and_reasoning_protocol(self):
        self.prepared = fixture.prepare(self.root/"strata-normalization", self.original, inference_route="strata")
        _, self.manifest, self.request, self.recipes = fixture.bundle_value(self.prepared["bundle"])
        config = self.normalized_configuration()
        roles = fixture.validate_recorded_configuration(self.manifest, config, self.request, self.recipes)
        self.assertEqual({"intervals", "runs"}, set(roles))
        self.assertEqual("native_strata", config["mentor"]["reasoning_protocol"])
        self.assertEqual("native_strata_expert_cache", config["mentor"]["placement"]["kind"])
        for field, wrong in (("gpu", "CPU"), ("kind", "cpu"), ("mode", "llama_cpu_weights")):
            changed = json.loads(json.dumps(config))
            changed["mentor"]["placement"][field] = wrong
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, "placement metadata differs"):
                fixture.validate_recorded_configuration(self.manifest, changed, self.request, self.recipes)

    def test_strata_generation_requires_native_reasoning_options(self):
        prepared = fixture.prepare(self.root/"strata-generation", self.original, inference_route="strata")
        _, _, request, _ = fixture.bundle_value(prepared["bundle"])
        payload = {"messages": [{"role": "system", "content": "fixture"}, {"role": "user", "content": "{}"}],
                   "stream": True, "stream_options": {"include_usage": True}, "timings_per_token": True,
                   "reasoning_effort": "none", "temperature": 0, "seed": 4703,
                   "max_tokens": request["limits"]["max_output_tokens"], "n": 1}
        item = {"state": "completed", "request": {"steps": [{"type": "generate", "payload": payload}]},
                "steps": [{"choices": [{"finish_reason": "stop", "message": {"content": '{"status":"done"}'}}]}]}
        self.assertEqual({"status": "done"}, fixture.completed_generation(item, request))
        payload.pop("reasoning_effort")
        payload["chat_template_kwargs"] = {"enable_thinking": False}
        with self.assertRaisesRegex(ValueError, "generation policy"):
            fixture.completed_generation(item, request)

    def test_frozen_disk_floor_is_enforced_by_the_ongoing_swarm_resource_gate(self):
        owner = Swarm.__new__(Swarm)
        owner.ctx = SimpleNamespace(state=SimpleNamespace(directory=self.root),
                                    resources={"ram_available_mib": 32768})
        document = {"config": self.normalized_configuration()}
        with mock.patch("swarm.shutil.disk_usage", return_value=SimpleNamespace(free=70*2**30+1)):
            owner._resource_gate(document)
        for available in (70*2**30, 69*2**30):
            with self.subTest(available=available):
                with mock.patch("swarm.shutil.disk_usage", return_value=SimpleNamespace(free=available)):
                    with self.assertRaisesRegex(Fault, "Storage pressure blocks") as refused:
                        owner._resource_gate(document)
                self.assertEqual(refused.exception.status, 507)

    def recipe_for(self, role, action):
        return next(recipe for name, recipe in self.recipes.items() if name.endswith("-"+role+"-"+action))

    def artifact(self, role, source=None, *, tid=None):
        value = fixture.ROLES[role]
        source = SOLUTIONS[role] if source is None else source
        patch = "diff --git a/"+value["path"]+" b/"+value["path"]+"\n" + "".join(
            difflib.unified_diff(value["stub"].splitlines(True), source.splitlines(True),
                                 fromfile="a/"+value["path"], tofile="b/"+value["path"]))
        return {"schema_version": 1, "role": role, "swarm_id": "synthetic-protocol-fixture",
                "task_id": tid or role+"-task", "acceptance": value["requirement"], "deliverable": patch,
                "artifact_sha256": hashlib.sha256(patch.encode()).hexdigest()}

    def run_recipe(self, role, action, artifact):
        recipe = self.recipe_for(role, action)
        with sealed_execution(recipe) as execution:
            result = subprocess.run(recipe["argv"], executable=execution["executable"],
                                    pass_fds=execution["pass_fds"], cwd=recipe["cwd"],
                                    input=json.dumps(artifact), capture_output=True, text=True, timeout=10)
        return result

    def positive(self, role):
        artifact = self.artifact(role)
        stage = self.run_recipe(role, "stage", artifact)
        self.assertEqual(stage.returncode, 0, stage.stderr)
        candidate = json.loads(stage.stdout)
        verify = self.run_recipe(role, "verify", artifact)
        self.assertEqual(verify.returncode, 0, verify.stderr)
        proof = json.loads(verify.stdout)
        self.assertEqual(proof["candidate_commits"], [candidate["candidate_commit"]])
        self.assertEqual(proof["artifact_sha256"], artifact["artifact_sha256"])
        self.assertEqual(proof["proof"]["checks"], 40)
        self.assertTrue(proof["proof"]["outside_read_denied"])
        self.assertGreaterEqual(proof["proof"]["landlock_abi"], 5)
        self.assertFalse(proof["promoted"])
        return candidate, proof

    def normalized_configuration(self):
        # Exercise the maintained normalization, not a duplicate test-only schema.
        settings = {"context": 32768, "engine": self.request["mentor"]["engine"], "gpu": self.request["mentor"]["gpu"],
                    "quantization": "UD-IQ4_XS"}
        model = {"id": self.manifest["model"], **settings, "architecture": "qwen3",
                 "bytes": 16000000000}
        context = SimpleNamespace(
            model=lambda mid: dict(model),
            profiles=lambda mid: [{"id": "current", "settings": dict(settings)}],
            engines=SimpleNamespace(validate_settings=lambda mid, values: dict(values)),
            jobs=SimpleNamespace(_recipe=lambda name: self.recipes[name]))
        value = configuration(context, self.request)
        value["project_state"] = project_snapshot(Path(value["working_directory"]), value["references"])
        return value

    def test_exact_malformed_patch_reports_pure_pre_staging_failure(self):
        artifact = self.artifact("intervals")
        artifact.update(deliverable=V5_MALFORMED_PATCH.decode(),
                        artifact_sha256=fixture.digest(V5_MALFORMED_PATCH))
        result = self.run_recipe("intervals", "stage", artifact)
        self.assertEqual(1, result.returncode, result.stderr)
        rejected = json.loads(result.stdout)
        self.assertEqual((rejected["kind"], rejected["category"], rejected["phase"]),
                         ("swarm_patch_rejected", "patch-syntax", "patch-validation"))
        self.assertEqual(rejected["artifact_sha256"], artifact["artifact_sha256"])
        self.assertEqual([], rejected["candidate_commits"])
        self.assertTrue(rejected["original_unchanged"])
        self.assertFalse(rejected["worktree_created"] or rejected["patch_applied"] or rejected["verifier_started"])
        self.assertNotIn("verifier_child_settled", rejected)
        self.assertEqual("new-task-only", rejected["retry_scope"])
        self.assertEqual([], list(Path(self.manifest["worktrees"]).iterdir()))
        self.assertFalse(fixture.receipt_path(self.manifest, artifact, "stage").exists())
        self.assertFalse(fixture.receipt_path(self.manifest, artifact, "verify").exists())
        self.assertEqual(rejected, json.loads(fixture.receipt_path(self.manifest, artifact, "rejected").read_text()))
        helper = fixture.load(self.manifest["runtime"]["worktrees"], "syntax_helper")
        fixture.check_original(self.manifest, helper)
        # Even a known parser refusal does not authorize replay of this task ID.
        replay = self.run_recipe("intervals", "stage", artifact)
        self.assertEqual(1, replay.returncode)
        self.assertEqual("", replay.stdout)
        self.assertIn("prior candidate attempt", replay.stderr)

    def test_git_failure_after_claim_does_not_report_pre_staging_failure(self):
        artifact = self.artifact("intervals")
        artifact["deliverable"] = artifact["deliverable"].replace("-    raise NotImplementedError", "-    does_not_match")
        artifact["artifact_sha256"] = fixture.digest(artifact["deliverable"].encode())
        result = self.run_recipe("intervals", "stage", artifact)
        self.assertEqual(1, result.returncode)
        self.assertEqual("", result.stdout)
        self.assertIn("Git refused apply", result.stderr)
        self.assertEqual(1, len(list(Path(self.manifest["worktrees"]).iterdir())))
        self.assertFalse(fixture.receipt_path(self.manifest, artifact, "rejected").exists())

    def test_late_same_exception_type_cannot_claim_no_staging_effects(self):
        artifact = self.artifact("intervals")
        helper = fixture.load(self.manifest["runtime"]["worktrees"], "late_syntax_helper")
        target = Path(self.manifest["worktrees"])/("task-" + fixture.digest(
            (artifact["swarm_id"] + ":" + artifact["task_id"]).encode()))
        def late_stage(*args):
            target.mkdir()
            (target/"retained-effect.txt").write_text("A simulated partial stage, never a parser-only failure.\n")
            raise helper.PatchSyntaxError("late failure after possible effects")
        helper.stage = late_stage
        output = io.StringIO()
        with mock.patch.object(fixture, "load", return_value=helper), \
                mock.patch.object(fixture, "artifact_input", return_value=artifact), \
                contextlib.redirect_stdout(output), self.assertRaises(helper.PatchSyntaxError):
            fixture.recipe(self.prepared["manifest"], "intervals", "stage")
        self.assertTrue((target/"retained-effect.txt").exists())
        self.assertEqual("", output.getvalue())
        self.assertFalse(fixture.receipt_path(self.manifest, artifact, "rejected").exists())

    def test_changed_original_cannot_attest_a_malformed_patch(self):
        artifact = self.artifact("intervals")
        artifact.update(deliverable=V5_MALFORMED_PATCH.decode(), artifact_sha256=fixture.digest(V5_MALFORMED_PATCH))
        (self.original/"sentinel.txt").write_text("Changed original source.\n")
        result = self.run_recipe("intervals", "stage", artifact)
        self.assertEqual(1, result.returncode)
        self.assertEqual("", result.stdout)
        self.assertFalse(fixture.receipt_path(self.manifest, artifact, "rejected").exists())

    def recorded_child(self, database, doc, key, kind, tid, role, response=None, *, steps=None,
                       state="completed", content=None):
        # Match the maintained Swarm._submit and Scheduler preparation contract.
        sid = doc["id"]
        run = key.replace(":", "-")
        payload = {"messages": [{"role": "system", "content": "Synthetic custody fixture."},
                                {"role": "user", "content": "Synthetic input; no inference."}],
                   "stream": True, "stream_options": {"include_usage": True}, "timings_per_token": True,
                   "chat_template_kwargs": {"enable_thinking": False}, "temperature": 0, "seed": 4703,
                   "max_tokens": self.request["limits"]["max_output_tokens"], "n": 1,
                   "adapter_binding_id": ""}
        request = {"model": self.manifest["model"], "kind": "swarm", "swarm_id": sid,
                   "swarm_job_kind": kind, "task_id": tid, "swarm_worker": tid,
                   "objective": role+" — "+self.request["objective"],
                   "recovery": {"resume_on_restart": False, "max_retries": 3, "backoff_seconds": 2.0},
                   "steps": steps if steps is not None else [{"type": "generate", "payload": payload}]}
        database.db.execute("INSERT INTO runs(id,key,request,model,state,created,updated) VALUES(?,?,?,?,?,?,?)",
                            (run, "swarm:"+sid+":"+key, json.dumps(request), self.manifest["model"], state, 1, 2))
        if kind != "tools" and state == "completed":
            result = {"choices": [{"finish_reason": "stop", "message": {
                "content": content if content is not None else json.dumps(response)}}]}
            database.db.execute("INSERT INTO steps VALUES(?,?,?)", (run, 0, json.dumps(result)))
        doc["jobs"][key] = {"run": run, "kind": kind, "worker": tid, "role": role}
        return run

    def completed_protocol_fixture(self):
        # Synthetic database/model receipts test custody only, never real inference.
        database = State(self.root/"state")
        self.addCleanup(database.db.close)
        database.db.execute("CREATE TABLE swarms(id TEXT PRIMARY KEY,request_key TEXT UNIQUE,request_hash TEXT,doc TEXT)")
        sid = "synthetic-protocol-fixture"
        doc = {"id": sid, "objective": self.request["objective"], "state": "completed",
               "config": self.normalized_configuration(),
               "tasks": {}, "jobs": {}, "decisions": []}
        for role in fixture.ROLES:
            candidate, proof = self.positive(role)
            artifact = self.artifact(role)
            names = next(value["recipes"] for value in self.request["workers"] if value["role"] == role)
            task = {"id": artifact["task_id"], "role": role, "state": "done", "verified": True,
                    "deliverable": artifact["deliverable"], "artifact_sha256": artifact["artifact_sha256"],
                    "verification_evidence": {"candidate_commits": proof["candidate_commits"],
                        "artifact_sha256": artifact["artifact_sha256"], "recipe": names[-1]}}
            doc["tasks"][task["id"]] = task
            self.recorded_child(database, doc, "worker:"+task["id"], "worker", task["id"], role,
                                {"status": "done", "deliverable": artifact["deliverable"], "recipes": names[:1]})
            steps = [{"type": "recipe", "name": name, "artifact": True,
                      "recipe_hash": recipe_digest(self.recipes[name])} for name in names]
            tool_run = self.recorded_child(database, doc, "tools:"+task["id"], "tools", task["id"], role, steps=steps)
            for number, name in enumerate(names):
                recipe = self.recipes[name]
                executable = next(pin for pin in recipe["input_pins"] if pin["path"] == recipe["argv"][0])
                value = {"recipe": name, "exit_code": 0, "execution": "sealed-memfd-script-v1",
                         "executable_sha256": executable["sha256"]}
                database.db.execute("INSERT INTO steps VALUES(?,?,?)", (tool_run, number, json.dumps(value)))
        plan = self.recorded_child(database, doc, "plan:1", "mentor_plan", "mentor", "mentor",
                                   {"summary": "synthetic plan"})
        review = self.recorded_child(database, doc, "review:1:0", "mentor_review", "mentor", "mentor",
                                     {"decision": "complete", "summary": "synthetic review"})
        doc["decisions"] = [{"decision": "continue", "summary": "synthetic plan", "run": plan},
                            {"decision": "complete", "summary": "synthetic review", "run": review}]
        database.db.execute("INSERT INTO swarms VALUES(?,?,?,?)", (
            sid, "synthetic-key", hashlib.sha256(fixture.canonical(self.request)).hexdigest(), json.dumps(doc)))
        return database, sid

    def update_document(self, database, sid, mutate):
        doc = json.loads(database.db.execute("SELECT doc FROM swarms WHERE id=?", (sid,)).fetchone()[0])
        mutate(doc)
        database.db.execute("UPDATE swarms SET doc=? WHERE id=?", (json.dumps(doc), sid))
        return doc

    def test_collector_checks_exact_generated_patches_and_combined_behaviour(self):
        database, sid = self.completed_protocol_fixture()
        result = fixture.collect(self.prepared["bundle"], database.directory, sid, self.root/"report.json")
        report = json.loads(fixture.read_pin(result))
        self.assertTrue(report["qualified"])
        self.assertFalse(report["physical_parallelism_qualified"])
        self.assertFalse(report["promoted"])
        self.assertEqual(report["bundle"], self.prepared["bundle"])
        self.assertEqual(len(report["child_runs"]), 6)
        self.assertTrue(all(item["selected"] for item in report["child_runs"]))
        self.assertEqual({role: proof["checks"] for role, proof in report["combined_checks"].items()},
                         {"intervals": 40, "runs": 40})
        self.assertIn("qualified separately", report["inference_provenance"])

    def test_collector_refuses_a_candidate_not_produced_by_the_recorded_model(self):
        database, sid = self.completed_protocol_fixture()
        replacement = {"choices": [{"finish_reason": "stop", "message": {
            "content": json.dumps({"status": "done", "deliverable": "unrelated response"})}}]}
        database.db.execute("UPDATE steps SET result=? WHERE run=?", (json.dumps(replacement), "worker-runs-task"))
        with self.assertRaisesRegex(ValueError, "exact model-produced deliverable"):
            fixture.collect(self.prepared["bundle"], database.directory, sid, self.root/"report.json")
        self.assertFalse((self.root/"report.json").exists())
        self.assertFalse(any(path.name.startswith("integration-") for path in Path(self.manifest["worktrees"]).iterdir()))

    def test_collector_refuses_unsealed_or_different_executable_receipts(self):
        database, sid = self.completed_protocol_fixture()
        row = database.db.execute("SELECT result FROM steps WHERE run=? AND n=0", ("tools-runs-task",)).fetchone()
        original = json.loads(row[0])
        for field, replacement in (("execution", "legacy"), ("executable_sha256", "0"*64)):
            with self.subTest(field=field):
                value = {**original, field: replacement}
                database.db.execute("UPDATE steps SET result=? WHERE run=? AND n=0", (json.dumps(value), "tools-runs-task"))
                with self.assertRaisesRegex(ValueError, "Sealed exact recipe executable receipts"):
                    fixture.collect(self.prepared["bundle"], database.directory, sid, self.root/"report.json")
                self.assertFalse((self.root/"report.json").exists())

    def test_collector_refuses_changed_admitted_recipe_digest(self):
        database, sid = self.completed_protocol_fixture()
        row = database.db.execute("SELECT request FROM runs WHERE id=?", ("tools-runs-task",)).fetchone()
        value = json.loads(row[0])
        value["steps"][0]["recipe_hash"] = "0"*64
        database.db.execute("UPDATE runs SET request=? WHERE id=?", (json.dumps(value), "tools-runs-task"))
        with self.assertRaisesRegex(ValueError, "Exact admitted recipe hashes"):
            fixture.collect(self.prepared["bundle"], database.directory, sid, self.root/"report.json")
        self.assertFalse((self.root/"report.json").exists())

    def test_collector_refuses_changed_admitted_request(self):
        database, sid = self.completed_protocol_fixture()
        changed = json.loads(json.dumps(self.request))
        changed["limits"]["max_output_tokens"] += 1
        database.db.execute("UPDATE swarms SET request_hash=? WHERE id=?",
                            (hashlib.sha256(fixture.canonical(changed)).hexdigest(), sid))
        with self.assertRaisesRegex(ValueError, "admission differs from the exact frozen request"):
            fixture.collect(self.prepared["bundle"], database.directory, sid, self.root/"report.json")

    def test_collector_preserves_repaired_worker_and_mentor_history_without_selecting_it(self):
        database, sid = self.completed_protocol_fixture()
        def append_history(doc):
            self.recorded_child(database, doc, "worker:old-runs-task", "worker", "old-runs-task", "runs",
                                {"status": "done", "deliverable": "earlier incorrect patch"})
            self.recorded_child(database, doc, "tools:old-runs-task", "tools", "old-runs-task", "runs",
                                steps=[], state="failed")
            self.recorded_child(database, doc, "plan:0", "mentor_plan", "mentor", "mentor",
                                content="invalid earlier structured response")
            self.recorded_child(database, doc, "review:0:0", "mentor_review", "mentor", "mentor",
                                content="another repaired structured response")
            doc["tasks"]["old-runs-task"] = {"id": "old-runs-task", "role": "runs", "state": "superseded",
                                            "verified": False, "deliverable": "earlier incorrect patch"}
        self.update_document(database, sid, append_history)
        result = fixture.collect(self.prepared["bundle"], database.directory, sid, self.root/"report.json")
        report = json.loads(fixture.read_pin(result))
        self.assertTrue(report["qualified"])
        self.assertEqual(len(report["child_runs"]), 10)
        ignored = {item["key"]: item for item in report["child_runs"] if not item["selected"]}
        self.assertEqual(set(ignored), {"worker:old-runs-task", "tools:old-runs-task", "plan:0", "review:0:0"})
        self.assertEqual(ignored["tools:old-runs-task"]["state"], "failed")
        self.assertTrue(all(item["receipts_sha256"] and item["request_sha256"] for item in ignored.values()))

    def test_repaired_history_cannot_replace_authoritative_final_worker(self):
        database, sid = self.completed_protocol_fixture()
        def append_history(doc):
            self.recorded_child(database, doc, "worker:old-runs-task", "worker", "old-runs-task", "runs",
                                {"status": "done", "deliverable": self.artifact("runs")["deliverable"]})
            doc["tasks"]["old-runs-task"] = {"id": "old-runs-task", "role": "runs", "state": "superseded"}
        self.update_document(database, sid, append_history)
        database.db.execute("UPDATE steps SET result=? WHERE run=?", (
            json.dumps({"choices": [{"finish_reason": "stop", "message": {"content": "invalid final output"}}]}),
            "worker-runs-task"))
        with self.assertRaises(ValueError):
            fixture.collect(self.prepared["bundle"], database.directory, sid, self.root/"report.json")
        self.assertFalse((self.root/"report.json").exists())

    def test_changed_collector_source_refuses_before_reading_service_state(self):
        changed = self.root/"changed-owner.py"
        changed.write_text("raise SystemExit('unreviewed owner')\n")
        with mock.patch.object(fixture, "HERE", changed), self.assertRaisesRegex(ValueError, "owner source differs"):
            fixture.collect(self.prepared["bundle"], self.root/"absent-state", "fixture", self.root/"report.json")
        self.assertFalse((self.root/"report.json").exists())

    def test_collector_refuses_changed_participant_permission_limit_and_recipe_grant(self):
        mutations = (
            lambda c: c["workers"][0]["recipes"].append("arbitrary-action"),
            lambda c: c["mentor"].update(model="external-fixture"),
            lambda c: c["limits"].update(max_seconds=901),
            lambda c: c["workers"][0]["recipe_hashes"].update({c["workers"][0]["recipes"][0]: "0"*64}),
            lambda c: c.update(unrecognized_permission=True),
        )
        for mutate in mutations:
            config = self.normalized_configuration()
            mutate(config)
            with self.subTest(config=config), self.assertRaisesRegex(ValueError, "differ|unexpected"):
                fixture.validate_recorded_configuration(self.manifest, config, self.request, self.recipes)

    def test_preparation_is_inert_pinned_and_truthfully_serial(self):
        self.assertFalse(self.prepared["live_registry_written"])
        self.assertFalse(self.prepared["model_started"])
        self.assertFalse(self.prepared["swarm_started"])
        self.assertFalse(self.prepared["qualification_complete"])
        self.assertEqual(len(self.recipes), 4)
        for recipe in self.recipes.values():
            self.assertTrue(validate_inputs(recipe))
            self.assertFalse(recipe["retry_safe"])
            self.assertEqual(recipe["timeout_s"], 30)
        self.assertEqual(self.request["max_workers"], 1)
        self.assertEqual(self.request["mentor"]["model"], "qwen3.8-27b-cpu")
        self.assertEqual(self.request["mentor"]["profile"], "current")
        self.assertEqual(self.request["mentor"]["context"], 32768)
        self.assertEqual(self.request["mentor"]["reasoning"], "disabled")
        self.assertFalse(self.manifest["physical_parallelism_qualified"])
        self.assertEqual(git(self.original, "status", "--porcelain"), b"")

    def test_two_real_detached_candidates_pass_bounded_behaviour_and_combine(self):
        first, _ = self.positive("intervals")
        second, _ = self.positive("runs")
        combined = combine(self.manifest["project"], self.manifest["worktrees"],
                           self.manifest["project_snapshot"]["head"], ["intervals.py", "runs.py"],
                           [first["candidate_commit"], second["candidate_commit"]])
        for role, value in fixture.ROLES.items():
            source = git(Path(combined["worktree"]), "show", combined["candidate_commit"]+":"+value["path"])
            proof = fixture.evaluate(self.manifest, source, role, self.root/(role+"-combined-sandbox"))
            self.assertEqual(proof["checks"], 40)
        helper = fixture.load(self.manifest["runtime"]["worktrees"], "fixture_helper")
        fixture.check_original(self.manifest, helper)
        for value in fixture.ROLES.values():
            self.assertEqual((Path(self.manifest["project"])/value["path"]).read_text(), value["stub"])
        self.assertFalse(combined["promoted"])

    def test_incorrect_algorithm_retains_unverified_candidate_and_cannot_pass(self):
        artifact = self.artifact("runs", "def encode_runs(values):\n    return []\n")
        stage = self.run_recipe("runs", "stage", artifact)
        self.assertEqual(stage.returncode, 0, stage.stderr)
        candidate = json.loads(stage.stdout)
        result = self.run_recipe("runs", "verify", artifact)
        self.assertNotEqual(result.returncode, 0)
        rejection = json.loads(result.stdout)
        self.assertEqual(rejection["kind"], "swarm_candidate_rejected")
        self.assertEqual(rejection["category"], "behaviour")
        self.assertIn("behavioural", rejection["diagnostic"])
        self.assertEqual(rejection["candidate_commits"], [candidate["candidate_commit"]])
        self.assertTrue(rejection["verifier_child_settled"])
        self.assertTrue(rejection["original_unchanged"])
        self.assertFalse(rejection["verified"])
        self.assertTrue(Path(candidate["worktree"]).is_dir())
        self.assertFalse(fixture.receipt_path(self.manifest, artifact, "verify").exists())

    def test_model_cannot_modify_another_role_file_or_original_source(self):
        artifact = self.artifact("runs")
        artifact["role"] = "intervals"
        result = self.run_recipe("intervals", "stage", artifact)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("outside explicit grant", result.stderr)
        self.assertEqual(git(Path(self.manifest["project"]), "status", "--porcelain"), b"")
        self.assertEqual(git(self.original, "status", "--porcelain"), b"")

    def test_changed_original_source_stops_staging_before_candidate_effect(self):
        (self.original/"sentinel.txt").write_text("operator edit")
        result = self.run_recipe("runs", "stage", self.artifact("runs"))
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("must be clean", result.stderr)
        self.assertEqual(list(Path(self.manifest["worktrees"]).iterdir()), [])

    def test_duplicate_stage_is_not_replayed_or_overwritten(self):
        artifact = self.artifact("runs")
        first = self.run_recipe("runs", "stage", artifact)
        self.assertEqual(first.returncode, 0, first.stderr)
        receipt = fixture.receipt_path(self.manifest, artifact, "stage").read_bytes()
        second = self.run_recipe("runs", "stage", artifact)
        self.assertNotEqual(second.returncode, 0)
        self.assertIn("Attempt already exists", second.stderr)
        self.assertEqual(fixture.receipt_path(self.manifest, artifact, "stage").read_bytes(), receipt)

    def test_candidate_worktree_drift_is_not_verified(self):
        artifact = self.artifact("runs")
        stage = self.run_recipe("runs", "stage", artifact)
        self.assertEqual(stage.returncode, 0, stage.stderr)
        candidate = json.loads(stage.stdout)
        (Path(candidate["worktree"])/"runs.py").write_text("modified after stage")
        result = self.run_recipe("runs", "verify", artifact)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("Candidate worktree changed", result.stderr)

    def test_unbounded_loop_is_terminated_by_the_actual_child_cpu_limit(self):
        observed = []
        original_run = fixture.subprocess.run
        source = b"def encode_runs(values):\n    while True:\n        pass\n"
        def run(*args, **kwargs):
            result = original_run(*args, **kwargs)
            observed.append((result, json.loads(kwargs["input"]), kwargs["timeout"]))
            return result
        with mock.patch.object(fixture.subprocess, "run", side_effect=run):
            with self.assertRaisesRegex(ValueError, "Bounded candidate verification failed"):
                fixture.evaluate(self.manifest, source, "runs", self.root/"loop-sandbox")
        self.assertEqual(len(observed), 1)
        result, submitted, timeout = observed[0]
        self.assertEqual(result.args[:5], [self.manifest["python"]["path"], "-I", "-S", "-B", "-c"])
        self.assertEqual(submitted["source"], source.decode())
        self.assertEqual(timeout, 5)
        # The native helper installs a two-second hard RLIMIT_CPU. Its signal
        # differs from ordinary Python/import/Landlock failure (exit code 1).
        self.assertEqual(result.returncode, -signal.SIGKILL,
                         "The exact verifier child did not reach its hard CPU limit")

    def test_actual_exception_output_cannot_exceed_the_kernel_file_limit(self):
        observed = []
        original_run = fixture.subprocess.run
        def run(*args, **kwargs):
            result = original_run(*args, **kwargs)
            if "stdout" in kwargs and hasattr(kwargs["stdout"], "fileno"):
                observed.append((os.fstat(kwargs["stdout"].fileno()).st_size,
                                 kwargs["stdout"] is kwargs["stderr"], result.returncode))
            return result
        with mock.patch.object(fixture.subprocess, "run", side_effect=run):
            with self.assertRaisesRegex(ValueError, "Bounded candidate verification failed"):
                fixture.evaluate(self.manifest,
                    b"def encode_runs(values):\n    raise ValueError('x' * 131072)\n",
                    "runs", self.root/"exception-sandbox")
        self.assertEqual(len(observed), 1)
        self.assertEqual(observed[0][0], 65536)
        self.assertTrue(observed[0][1])
        self.assertNotEqual(observed[0][2], 0)

    def test_changed_frozen_helper_refuses_before_recipe_dispatch(self):
        source = Path(self.manifest["runtime"]["fixture"]["path"])
        source.chmod(0o600)
        source.write_text("raise SystemExit('replacement')\n")
        with self.assertRaisesRegex(Exception, "Pinned recipe input changed"):
            self.run_recipe("runs", "stage", self.artifact("runs"))
        self.assertEqual(list(Path(self.manifest["worktrees"]).iterdir()), [])


class PureSubsetTests(unittest.TestCase):
    def test_import_attribute_private_name_and_unregistered_call_are_refused(self):
        sources = (
            "import os\ndef encode_runs(values):\n    return []\n",
            "def encode_runs(values):\n    return values.__class__\n",
            "def encode_runs(values):\n    return __builtins__\n",
            "def encode_runs(values):\n    open('/tmp/marker', 'w')\n    return []\n",
        )
        for source in sources:
            with self.subTest(source=source), self.assertRaises(ValueError):
                fixture.compile_function(source.encode(), "runs")

    def test_actual_production_behaviour_cases_cover_boundaries_and_input_preservation(self):
        for role, source in SOLUTIONS.items():
            function = fixture.compile_function(source.encode(), role)
            checks = fixture.cases(role)
            self.assertEqual(len(checks), 40)
            for value, expected in checks:
                before = list(value)
                self.assertEqual(function(value), expected)
                self.assertEqual(value, before)


if __name__ == "__main__":
    unittest.main()
