"""CPU-only Train preparation tests with real Scheduler admission and fake generation."""
import json
import errno
import hashlib
import os
from pathlib import Path
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from state import State, Fault
from jobs import Scheduler
from test_task_schedules import MockExecutor, SimulatedCrash
from training_api import TrainingApi
from training_preparation import partition, rows
import training_api


class PreparationTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.state = State(tmp.name)
        self.addCleanup(self.state.db.close)
        self.scheduler = MockExecutor(self.state)
        self.scheduler.stop = lambda **kw: Scheduler.stop(self.scheduler, **kw)
        self.api = TrainingApi(self.state, scheduler=self.scheduler)
        self.prep = self.api.preparation
        disk = patch("jobs.shutil.disk_usage", return_value=SimpleNamespace(free=100 * 2**30))
        disk.start()
        self.addCleanup(disk.stop)
        self.objective_id = "a" * 32
        self.body = {"id": self.objective_id, "objective": "Improve safe testing",
                     "mentor_model": "mentor", "target_model": "target",
                     "device_ids": ["gpu-a", "gpu-b"], "constraints": "Bounded and safe",
                     "deadline": "2099-01-01T00:00:00Z", "generated_rows": 12}

    def create(self):
        code, response = self.api.handle("POST", ["training", "objectives"], self.body,
                                         idempotency_key="save")
        self.assertEqual(201, code)
        return response["request"]["result"]

    def start(self):
        self.create()
        self.prep.start(self.objective_id)
        self.prep.tick()
        return self.prep.get(self.objective_id)["run"]

    def complete(self, run, value, *, reason="stop", refusal=False):
        answer = {"choices": [{"finish_reason": reason, "message": {
            "content": json.dumps(value), "refusal": refusal}}]}
        with self.state.transaction() as db:
            db.execute("INSERT INTO steps VALUES(?,?,?)", (run, 0, json.dumps(answer)))
            db.execute("UPDATE runs SET state='completed',step=1 WHERE id=?", (run,))

    def valid_strategy(self):
        return {"strategy": "Produce original examples", "topics": ["tests"],
                "quality_checks": ["Check correctness"]}

    def test_save_is_not_start_and_full_preparation(self):
        self.assertEqual("saved", self.create()["state"])
        self.prep.tick()
        self.assertEqual(0, self.scheduler.calls)
        self.prep.start(self.objective_id)
        self.prep.tick()
        self.complete(self.prep.get(self.objective_id)["run"], self.valid_strategy())
        self.prep.tick()
        self.assertEqual("dataset", self.prep.get(self.objective_id)["stage"])
        self.prep.tick()
        run = self.prep.get(self.objective_id)["run"]
        self.complete(run, {"rows": [{"prompt": "Prompt " + str(i), "response": "Response " + str(i)}
                                     for i in range(12)]})
        self.prep.tick()
        result = self.prep.get(self.objective_id)
        self.assertEqual("prepared", result["state"])
        candidate = result["candidate"]
        self.assertFalse(candidate["training_started"])
        self.assertFalse(candidate["independent_evaluation"])
        self.assertEqual(12, sum(x["rows"] for x in candidate["splits"].values()))
        import hashlib
        from pathlib import Path
        groups = []
        for ref in candidate["splits"].values():
            raw = Path(ref["path"]).read_bytes()
            self.assertEqual(ref["sha256"], hashlib.sha256(raw).hexdigest())
            groups.append({x["prompt"] for x in json.loads(raw)["rows"]})
        self.assertEqual(12, len(set.union(*groups)))

    def _prepared(self):
        run = self.start()
        self.complete(run, self.valid_strategy())
        self.prep.tick()
        self.prep.tick()
        self.complete(self.prep.get(self.objective_id)["run"],
                      {"rows": [{"prompt": str(i), "response": str(i+1)} for i in range(12)]})
        self.prep.tick()
        return self.prep.get(self.objective_id)

    def completed_dataset(self):
        run = self.start()
        self.complete(run, self.valid_strategy())
        self.prep.tick()
        self.prep.tick()
        run = self.prep.get(self.objective_id)["run"]
        self.complete(run, {"rows": [{"prompt": "Prompt "+str(i), "response": "Answer "+str(i)}
                                     for i in range(12)]})
        return run

    def seed_input(self, prompt="Previously admitted seed"):
        raw = json.dumps({"rows": [{"prompt": prompt, "response": "Owned seed answer"}]}).encode()
        path = Path(self.state.directory)/"selected-seed.json"
        path.write_bytes(raw)
        self.body["seed_dataset"] = {"path": str(path), "sha256": hashlib.sha256(raw).hexdigest()}

    def repaired_dataset(self):
        from test_training_data_review import DataReviewTests
        case = DataReviewTests()
        self.addCleanup(case.doCleanups)
        case.setUp()
        case.flow()
        case.review(decision="reject")
        case.prep.tick()
        run = case.prep._read(case.objective_id)["run"]
        case.complete(run, {"rows": [{"prompt": "Quality replacement "+str(i), "response": "Answer "+str(i)}
                                    for i in range(12)]})
        return case, run

    def publication_error(self, name="validation.json", *, after=False, predicate=None):
        original = training_api._write_private
        def write(directory, filename, raw, *, replace):
            selected = filename == name and (predicate is None or predicate(json.loads(raw)))
            if selected and not after:
                raise BlockingIOError(errno.EAGAIN, "Synthetic temporary publication contention")
            result = original(directory, filename, raw, replace=replace)
            if selected:
                raise BlockingIOError(errno.EAGAIN, "Synthetic lost publication acknowledgement")
            return result
        return patch("training_api._write_private", side_effect=write)

    def restart_publication(self, now):
        self.api = TrainingApi(self.state, scheduler=self.scheduler, clock=lambda: now)
        self.prep = self.api.preparation

    def test_partial_publication_restarts_from_exact_completed_output_without_model_replay(self):
        run = self.completed_dataset()
        with self.publication_error():
            self.prep.tick()
        waiting = self.prep.get(self.objective_id)
        self.assertEqual("generating", waiting["state"])
        self.assertEqual(run, waiting["run"])
        self.assertEqual(1, waiting["publication"]["attempts"])
        train = self.prep.root/self.objective_id/"train.json"
        retained = train.read_bytes()
        self.assertFalse(train.with_name("validation.json").exists())
        self.restart_publication(waiting["publication"]["retry_at"]-.1)
        self.prep.tick()
        self.assertEqual(1, self.prep.get(self.objective_id)["publication"]["attempts"])
        self.restart_publication(waiting["publication"]["retry_at"]+.1)
        self.prep.tick()
        result = self.prep.get(self.objective_id)
        self.assertEqual("prepared", result["state"])
        self.assertNotIn("publication", result)
        self.assertEqual(retained, train.read_bytes())
        self.assertEqual(2, self.scheduler.calls)
        self.assertEqual([run], [item["run"] for item in result["history"] if item["stage"] == "dataset"])
        self.assertTrue(self.prep.verify_candidate(self.objective_id)["bytes_verified"])

    def test_split_write_lost_ack_preserves_published_bytes_and_resumes_same_generation(self):
        run = self.completed_dataset()
        with self.publication_error(after=True):
            self.prep.tick()
        waiting = self.prep.get(self.objective_id)
        validation = self.prep.root/self.objective_id/"validation.json"
        retained = validation.read_bytes()
        self.restart_publication(waiting["publication"]["retry_at"]+.1)
        self.prep.tick()
        self.assertEqual("prepared", self.prep.get(self.objective_id)["state"])
        self.assertEqual(retained, validation.read_bytes())
        self.assertEqual("completed", self.state.status(run)["state"])
        self.assertEqual(2, self.scheduler.calls)

    def test_completed_owner_lost_ack_reconciles_without_duplicate_history_or_dispatch(self):
        run = self.completed_dataset()
        with self.publication_error(self.objective_id+".json", after=True,
                                    predicate=lambda doc: doc["state"] == "prepared"):
            self.prep.tick()
        result = self.prep.get(self.objective_id)
        self.assertEqual("prepared", result["state"])
        self.assertNotIn("reason", result)
        self.restart_publication(self.prep.clock()+10)
        self.prep.tick()
        self.assertEqual([run], [r["run"] for r in self.prep.get(self.objective_id)["history"]
                                if r["stage"] == "dataset"])
        self.assertEqual(2, self.scheduler.calls)

    def test_nonretryable_lost_ack_and_failed_readback_do_not_overwrite_published_owner(self):
        self.completed_dataset()
        original = training_api._write_private
        original_read = self.prep._read
        unknown = False
        def write(directory, name, raw, *, replace):
            nonlocal unknown
            result = original(directory, name, raw, replace=replace)
            if name == self.objective_id+".json" and json.loads(raw)["state"] == "prepared":
                unknown = True
                raise OSError(errno.EIO, "Synthetic lost final write acknowledgement")
            return result
        def read(identity):
            if unknown:
                raise OSError(errno.EIO, "Synthetic temporarily unavailable readback")
            return original_read(identity)
        with patch("training_api._write_private", side_effect=write), patch.object(self.prep, "_read", side_effect=read):
            self.prep.tick()
        self.assertEqual("prepared", self.prep.get(self.objective_id)["state"])
        self.restart_publication(self.prep.clock()+10)
        self.prep.tick()
        self.assertEqual("prepared", self.prep.get(self.objective_id)["state"])
        self.assertEqual(2, self.scheduler.calls)

    def test_strategy_publication_failure_preserves_completed_stage_across_restart(self):
        run = self.start()
        self.complete(run, self.valid_strategy())
        with self.publication_error(self.objective_id+".json",
                                    predicate=lambda doc: doc["stage"] == "dataset"):
            self.prep.tick()
        waiting = self.prep.get(self.objective_id)
        self.assertEqual("planning", waiting["state"])
        self.assertEqual("strategy", waiting["stage"])
        self.assertEqual(run, waiting["run"])
        self.restart_publication(waiting["publication"]["retry_at"]+.1)
        self.prep.tick()
        result = self.prep.get(self.objective_id)
        self.assertEqual("queued", result["state"])
        self.assertEqual("dataset", result["stage"])
        self.assertEqual(1, self.scheduler.calls)
        self.assertEqual(1, len(result["history"]))
        self.prep.tick()
        self.assertEqual(2, self.scheduler.calls)

    def test_conflicting_partial_split_is_retained_and_refuses_automatic_overwrite(self):
        run = self.completed_dataset()
        with self.publication_error():
            self.prep.tick()
        waiting = self.prep.get(self.objective_id)
        path = self.prep.root/self.objective_id/"train.json"
        conflicting = path.read_bytes()+b" "
        path.write_bytes(conflicting)
        self.restart_publication(waiting["publication"]["retry_at"]+.1)
        self.prep.tick()
        blocked = self.prep.get(self.objective_id)
        self.assertEqual("blocked", blocked["state"])
        self.assertIn("conflicts", blocked["reason"])
        self.assertEqual(conflicting, path.read_bytes())
        self.assertEqual(run, blocked["run"])
        self.assertEqual(2, self.scheduler.calls)

    def test_publication_stop_then_clear_survives_restart_and_retains_partial_evidence(self):
        self.completed_dataset()
        with self.publication_error():
            self.prep.tick()
        waiting = self.prep.get(self.objective_id)
        train = self.prep.root/self.objective_id/"train.json"
        retained = train.read_bytes()
        Scheduler.stop(self.scheduler)
        self.state.set("stop_all", False)
        self.restart_publication(waiting["publication"]["retry_at"]+.1)
        self.prep.tick()
        self.assertEqual("cancelled", self.prep.get(self.objective_id)["state"])
        self.assertEqual(retained, train.read_bytes())
        self.assertFalse(train.with_name("validation.json").exists())
        self.assertEqual(2, self.scheduler.calls)

    def test_publication_deadline_during_backoff_cancels_without_new_generation(self):
        self.completed_dataset()
        with self.publication_error():
            self.prep.tick()
        waiting = self.prep.get(self.objective_id)
        self.restart_publication(waiting["cutoff"]+.1)
        self.prep.tick()
        self.assertEqual("cancelled", self.prep.get(self.objective_id)["state"])
        self.assertEqual(2, self.scheduler.calls)

    def test_publication_retry_budget_survives_restarts_and_does_not_starve_other_objective(self):
        self.completed_dataset()
        with self.publication_error():
            for count in range(1, 5):
                self.prep.tick()
                waiting = self.prep.get(self.objective_id)
                self.assertEqual(count, waiting["publication"]["attempts"])
                self.assertEqual("generating", waiting["state"])
                self.restart_publication(waiting["publication"]["retry_at"]+.1)
            self.prep.tick()
        blocked = self.prep.get(self.objective_id)
        self.assertEqual("blocked", blocked["state"])
        self.assertIn("storage retry budget", blocked["reason"])
        self.assertEqual(2, self.scheduler.calls)
        other = {**self.body, "id": "b"*32}
        self.prep.create(other)
        self.prep.start(other["id"])
        self.prep.tick()
        self.assertEqual(3, self.scheduler.calls)

    def test_missing_or_changed_completed_receipt_cannot_replay_publication_or_generation(self):
        run = self.completed_dataset()
        with self.publication_error():
            self.prep.tick()
        waiting = self.prep._read(self.objective_id)
        with self.state.transaction() as db:
            db.execute("UPDATE steps SET result=? WHERE run=?", (json.dumps({"choices": []}), run))
        self.restart_publication(waiting["publication"]["retry_at"]+.1)
        self.prep.tick()
        self.assertEqual("blocked", self.prep.get(self.objective_id)["state"])
        self.assertEqual(2, self.scheduler.calls)
        # Restore the exact owner checkpoint, then remove its known scheduler
        # row. Missing acknowledgement is never permission to create again.
        self.prep._save(waiting)
        with self.state.transaction() as db:
            db.execute("DELETE FROM steps WHERE run=?", (run,))
            db.execute("DELETE FROM events WHERE run=?", (run,))
            db.execute("DELETE FROM runs WHERE id=?", (run,))
        self.prep.tick()
        self.assertEqual("blocked", self.prep.get(self.objective_id)["state"])
        self.assertIn("settlement remains unknown", self.prep.get(self.objective_id)["reason"])
        self.assertEqual(2, self.scheduler.calls)

    def test_crash_after_durable_publication_reservation_has_no_early_writes_or_model_replay(self):
        self.completed_dataset()
        original = training_api._write_private
        def crash(directory, name, raw, *, replace):
            result = original(directory, name, raw, replace=replace)
            if name == self.objective_id+".json" and "publication" in json.loads(raw):
                raise SimulatedCrash()
            return result
        with patch("training_api._write_private", side_effect=crash), self.assertRaises(SimulatedCrash):
            self.prep.tick()
        waiting = self.prep.get(self.objective_id)
        self.assertEqual(1, waiting["publication"]["attempts"])
        self.assertFalse((self.prep.root/self.objective_id/"train.json").exists())
        self.restart_publication(waiting["publication"]["retry_at"]+.1)
        self.prep.tick()
        self.assertEqual("prepared", self.prep.get(self.objective_id)["state"])
        self.assertEqual(2, self.scheduler.calls)

    def test_stop_during_split_publication_prevents_completed_owner_commit(self):
        self.completed_dataset()
        original = training_api._write_private
        def stopped(directory, name, raw, *, replace):
            result = original(directory, name, raw, replace=replace)
            if name == "validation.json":
                Scheduler.stop(self.scheduler)
                self.state.set("stop_all", False)
            return result
        with patch("training_api._write_private", side_effect=stopped):
            self.prep.tick()
        result = self.prep.get(self.objective_id)
        self.assertEqual("cancelled", result["state"])
        self.assertNotIn("candidate", result)
        self.assertTrue((self.prep.root/self.objective_id/"train.json").exists())
        self.assertEqual(2, self.scheduler.calls)

    def test_permission_denial_is_not_retried_as_storage_contention(self):
        self.completed_dataset()
        with patch.object(self.prep, "_publish_split", side_effect=PermissionError(errno.EACCES, "Denied")):
            self.prep.tick()
        self.assertEqual("blocked", self.prep.get(self.objective_id)["state"])
        self.assertEqual(1, self.prep.get(self.objective_id)["publication"]["attempts"])
        self.prep.tick()
        self.assertEqual(2, self.scheduler.calls)

    def test_changed_split_between_writes_and_owner_commit_is_not_published(self):
        self.completed_dataset()
        original = training_api._write_private
        def changed(directory, name, raw, *, replace):
            result = original(directory, name, raw, replace=replace)
            if name == "final_held_out.json":
                (self.prep.root/self.objective_id/"train.json").write_bytes(b"conflicting bytes")
            return result
        with patch("training_api._write_private", side_effect=changed):
            self.prep.tick()
        result = self.prep.get(self.objective_id)
        self.assertEqual("blocked", result["state"])
        self.assertIn("changed before owner commit", result["reason"])
        self.assertNotIn("candidate", result)
        self.assertEqual(2, self.scheduler.calls)

    def test_exact_admitted_seed_read_contention_resumes_without_another_mentor_run(self):
        self.seed_input()
        run = self.completed_dataset()
        retained = self.prep._read(self.objective_id)["seed"]
        original_open, failed = os.open, []
        def opened(path, flags, *args, **kwargs):
            if os.fspath(path) == retained["path"] and not failed:
                failed.append(True)
                raise BlockingIOError(errno.EAGAIN, "Synthetic retained-seed contention")
            return original_open(path, flags, *args, **kwargs)
        with patch("os.open", side_effect=opened):
            self.prep.tick()
        waiting = self.prep.get(self.objective_id)
        self.assertEqual([True], failed)
        self.assertEqual("generating", waiting["state"])
        self.assertEqual(1, waiting["publication"]["attempts"])
        self.assertNotIn("artifacts", waiting["publication"])
        self.restart_publication(waiting["publication"]["retry_at"]+.1)
        self.prep.tick()
        self.assertEqual("prepared", self.prep.get(self.objective_id)["state"])
        self.assertEqual(9, self.prep.verify_candidate(self.objective_id)["splits"]["train"]["rows"])
        self.assertEqual("completed", self.state.status(run)["state"])
        self.assertEqual(2, self.scheduler.calls)

    def test_changed_admitted_seed_blocks_without_using_model_repair_permission(self):
        self.seed_input()
        self.completed_dataset()
        retained = self.prep._read(self.objective_id)["seed"]
        Path(retained["path"]).write_bytes(b'{"rows": []}')
        self.prep.tick()
        self.assertEqual("blocked", self.prep.get(self.objective_id)["state"])
        self.assertIn("digest mismatch", self.prep.get(self.objective_id)["reason"])
        self.assertEqual(2, self.scheduler.calls)

    def test_generated_seed_overlap_keeps_existing_bounded_output_repair(self):
        self.seed_input(prompt="Prompt 0")
        run = self.completed_dataset()
        self.prep.tick()
        record = self.prep.get(self.objective_id)
        self.assertEqual("queued", record["state"])
        self.assertEqual(1, record["attempt"])
        self.assertIn("overlap", record["repair"])
        self.assertNotIn("publication", record)
        self.assertFalse((self.prep.root/self.objective_id/"train.json").exists())
        self.assertEqual(run, record["history"][-1]["run"])
        self.prep.tick()
        self.assertEqual(3, self.scheduler.calls)

    def test_rejected_archive_read_contention_uses_same_bounded_publication_after_restart(self):
        case, run = self.repaired_dataset()
        original_open, failed = os.open, []
        def opened(path, flags, *args, **kwargs):
            directory = kwargs.get("dir_fd")
            if (os.fspath(path) == "train.json" and directory is not None and not failed
                    and os.readlink("/proc/self/fd/"+str(directory)).endswith("/rejected-candidate-0")):
                failed.append(True)
                raise BlockingIOError(errno.EAGAIN, "Synthetic rejected-archive contention")
            return original_open(path, flags, *args, **kwargs)
        original = (case.prep.root/case.objective_id/"train.json").read_bytes()
        calls = case.scheduler.calls
        with patch("os.open", side_effect=opened):
            case.prep.tick()
        waiting = case.prep.get(case.objective_id)
        self.assertEqual([True], failed)
        self.assertEqual("generating", waiting["state"])
        self.assertEqual(1, waiting["publication"]["attempts"])
        self.assertEqual(original, (case.prep.root/case.objective_id/"train.json").read_bytes())
        case.restart()
        case.prep.clock = lambda: waiting["publication"]["retry_at"]+.1
        case.prep.tick()
        final = case.prep.get(case.objective_id)
        self.assertEqual("prepared", final["state"])
        self.assertEqual(1, final["review_revision"])
        self.assertEqual(run, final["history"][-1]["run"])
        self.assertEqual(original, (case.prep.root/case.objective_id/"rejected-candidate-0/train.json").read_bytes())
        self.assertTrue(case.prep.verify_candidate(case.objective_id)["bytes_verified"])
        self.assertEqual(calls, case.scheduler.calls)

    def test_conflicting_rejected_archive_never_authorizes_candidate_replacement(self):
        case, run = self.repaired_dataset()
        source = case.prep.root/case.objective_id/"train.json"
        before = source.read_bytes()
        archive = source.parent/"rejected-candidate-0/train.json"
        archive.write_bytes(before+b" ")
        calls = case.scheduler.calls
        case.prep.tick()
        record = case.prep.get(case.objective_id)
        self.assertEqual("blocked", record["state"])
        self.assertIn("Archived rejected candidate changed", record["reason"])
        self.assertEqual(before, source.read_bytes())
        self.assertEqual(run, record["run"])
        self.assertEqual(calls, case.scheduler.calls)

    def test_candidate_integrity_readback_does_not_return_rows_or_dispatch(self):
        record = self._prepared()
        before = self.scheduler.calls
        code, result = self.api.handle("GET", ["training", "objectives", self.objective_id,
                                                "candidate-integrity"])
        self.assertEqual(200, code)
        self.assertTrue(result["bytes_verified"])
        self.assertFalse(result["eligibility_verified"])
        self.assertEqual(record["candidate"]["splits"], result["splits"])
        self.assertEqual(before, self.scheduler.calls)
        self.assertEqual("prepared", self.prep.get(self.objective_id)["state"])

    def test_candidate_integrity_refuses_changed_bytes_and_foreign_path(self):
        from pathlib import Path
        record = self._prepared()
        path = Path(record["candidate"]["splits"]["train"]["path"])
        path.write_bytes(path.read_bytes()+b" ")
        with self.assertRaises(Fault):
            self.prep.verify_candidate(self.objective_id)
        stored = self.prep._read(self.objective_id)
        stored["candidate"]["splits"]["train"]["path"] = str(path.parent / "validation.json")
        self.prep._save(stored)
        with self.assertRaises(Fault):
            self.prep.verify_candidate(self.objective_id)

    def test_candidate_integrity_refuses_symlink_even_with_matching_content(self):
        from pathlib import Path
        record = self._prepared()
        path = Path(record["candidate"]["splits"]["validation"]["path"])
        copy = path.parent / "other.json"
        path.rename(copy)
        path.symlink_to(copy)
        with self.assertRaises(Fault):
            self.prep.verify_candidate(self.objective_id)

    def _import_request(self, record):
        train = record["candidate"]["splits"]["train"]
        return {"schema": "alora-reviewed-import-v1", "purpose": "real_training",
                "mentor": "mentor", "target_model": "target", "reviewer": "reviewer",
                "review_evidence": "owner-selected review reference",
                "tokenizer": {"path": "/approved/tokenizer.json", "sha256": "1"*64},
                "tokenizers_version": "pinned", "render": {}, "vocab_size": 100,
                "max_tokens": 128, "sources": [
                    {"split": "train", "document": {k: train[k] for k in ("path", "sha256")},
                     "author": "mentor", "categories": [], "lineage": []},
                    {"split": "validation", "document": {"path": "/approved/validation.json", "sha256": "2"*64},
                     "author": "reviewer", "categories": [], "lineage": []},
                    {"split": "final_held_out", "document": {"path": "/approved/heldout.json", "sha256": "3"*64},
                     "author": "reviewer", "categories": [], "lineage": []}]}

    def _pin_import(self, request):
        import hashlib
        from pathlib import Path
        raw = json.dumps(request).encode()
        path = self.prep.root / "review-test.json"
        path.write_bytes(raw)
        return {"request": {"path": str(path), "sha256": hashlib.sha256(raw).hexdigest()}}

    def test_review_import_pins_candidate_and_survives_restart_without_dispatch(self):
        record = self._prepared()
        request = self._import_request(record)
        body = self._pin_import(request)
        before = self.scheduler.calls
        code, response = self.api.handle("POST", ["training", "objectives", self.objective_id,
                                                 "review-import"], body, idempotency_key="review-import")
        self.assertEqual(201, code)
        receipt = response["request"]["result"]
        self.assertEqual(record["candidate"]["splits"]["train"]["sha256"], receipt["candidate_train_sha256"])
        self.assertFalse(receipt["training_started"])
        self.assertFalse(receipt["eligibility_verified"])
        self.assertFalse(receipt["import_executed"])
        self.assertEqual(before, self.scheduler.calls)
        recovered = TrainingApi(self.state, scheduler=self.scheduler).preparation
        self.assertEqual(receipt, recovered.get(self.objective_id)["reviewed_import"])
        self.assertEqual(receipt, recovered.review_import(self.objective_id, body))
        request["review_evidence"] = "changed"
        with self.assertRaises(Fault):
            recovered.review_import(self.objective_id, self._pin_import(request))

    def test_review_import_refuses_target_drift_and_reused_candidate_holdout(self):
        record = self._prepared()
        request = self._import_request(record)
        request["target_model"] = "other"
        with self.assertRaises(Fault):
            self.prep.review_import(self.objective_id, self._pin_import(request))
        request["target_model"] = "target"
        reserved = record["candidate"]["splits"]["validation"]
        request["sources"][1]["document"] = {k: reserved[k] for k in ("path", "sha256")}
        with self.assertRaises(Fault):
            self.prep.review_import(self.objective_id, self._pin_import(request))
        self.assertNotIn("reviewed_import", self.prep.get(self.objective_id))

    def test_review_import_refuses_changed_candidate_even_after_review(self):
        from pathlib import Path
        record = self._prepared()
        body = self._pin_import(self._import_request(record))
        self.prep.review_import(self.objective_id, body)
        path = Path(record["candidate"]["splits"]["train"]["path"])
        path.write_bytes(path.read_bytes() + b" ")
        with self.assertRaises(Fault):
            self.prep.review_import(self.objective_id, body)

    def test_lost_ack_reconciles_exact_run_after_restart(self):
        self.create()
        self.prep.start(self.objective_id)
        self.scheduler.crash = "after"
        with self.assertRaises(SimulatedCrash):
            self.prep.tick()
        recovered = TrainingApi(self.state, scheduler=self.scheduler).preparation
        recovered.tick()
        self.assertEqual(1, self.scheduler.calls)
        self.assertEqual(1, self.state.db.execute("SELECT count(*) FROM runs").fetchone()[0])
        self.assertIsNotNone(recovered.get(self.objective_id)["run"])

    def test_malformed_output_repair_is_bounded(self):
        run = self.start()
        for index in range(3):
            self.complete(run, {"invalid": index})
            self.prep.tick()
            if index < 2:
                self.prep.tick()
                run = self.prep.get(self.objective_id)["run"]
        self.assertEqual("blocked", self.prep.get(self.objective_id)["state"])
        self.assertEqual(3, self.scheduler.calls)

    def test_malformed_envelope_repair_survives_real_status_readback(self):
        run = self.start()
        envelopes = [None, {"choices": [42]}, {"choices": [{"message": []}]}]
        for index, envelope in enumerate(envelopes):
            with self.state.transaction() as db:
                db.execute("INSERT INTO steps VALUES(?,?,?)", (run, 0, json.dumps(envelope)))
                db.execute("UPDATE runs SET state='completed',step=1 WHERE id=?", (run,))
            status = self.state.status(run, full=True)
            self.assertEqual([envelope], status["completed_steps"])
            self.prep.tick()
            if index < 2:
                self.assertEqual("queued", self.prep.get(self.objective_id)["state"])
                self.prep.tick()
                run = self.prep.get(self.objective_id)["run"]
        self.assertEqual("blocked", self.prep.get(self.objective_id)["state"])
        self.assertEqual(3, self.scheduler.calls)
        # A corrupt receipt must not starve another authorised objective.
        other = {**self.body, "id": "b" * 32}
        self.prep.create(other)
        self.prep.start(other["id"])
        self.prep.tick()
        self.assertEqual(4, self.scheduler.calls)

    def test_refusal_does_not_dispatch_repair(self):
        run = self.start()
        self.complete(run, self.valid_strategy(), refusal=True)
        self.prep.tick()
        self.prep.tick()
        self.assertEqual("blocked", self.prep.get(self.objective_id)["state"])
        self.assertEqual(1, self.scheduler.calls)

    def test_cancel_before_link_reconciles_and_stops(self):
        self.create()
        self.prep.start(self.objective_id)
        self.scheduler.crash = "after"
        with self.assertRaises(SimulatedCrash):
            self.prep.tick()
        result = self.prep.cancel(self.objective_id)
        self.assertEqual("cancelled", result["state"])
        self.assertEqual("stopped", self.state.status(result["run"])["state"])
        self.prep.tick()
        self.assertEqual(1, self.scheduler.calls)

    def test_global_stop_prevents_new_stage_even_after_completed_plan(self):
        run = self.start()
        self.complete(run, self.valid_strategy())
        self.state.set("stop_all", True)
        self.prep.tick()
        self.assertEqual("cancelled", self.prep.get(self.objective_id)["state"])
        self.assertEqual(1, self.scheduler.calls)

    def test_global_stop_then_allow_does_not_revive_between_stage_work(self):
        run = self.start()
        self.complete(run, self.valid_strategy())
        self.prep.tick()
        self.assertEqual("dataset", self.prep.get(self.objective_id)["stage"])
        Scheduler.stop(self.scheduler)
        self.state.set("stop_all", False)
        recovered = TrainingApi(self.state, scheduler=self.scheduler).preparation
        recovered.tick()
        self.assertEqual("cancelled", recovered.get(self.objective_id)["state"])
        self.assertEqual(1, self.scheduler.calls)
        # A separately saved new objective can be explicitly started.
        other = {**self.body, "id": "b" * 32}
        recovered.create(other)
        recovered.start(other["id"])
        recovered.tick()
        self.assertEqual(2, self.scheduler.calls)

    def test_normalized_duplicates_and_seed_leakage_are_rejected(self):
        with self.assertRaises(Fault):
            rows([{"prompt": "Ｔest  x", "response": "a"}, {"prompt": "test x", "response": "b"}])
        seed = [{"prompt": "Prompt 0", "response": "old"}]
        with self.assertRaises(Fault):
            partition(seed, [{"prompt": "prompt 0", "response": "new"}], self.objective_id)
        generated = [{"prompt": str(i), "response": "new"} for i in range(12)]
        splits = partition(seed, generated, self.objective_id)
        self.assertIn(seed[0], splits["train"])
        self.assertNotIn(seed[0], splits["validation"] + splits["final_held_out"])

    def test_id_conflict_and_wrong_scheduler_receipt(self):
        self.create()
        with self.assertRaises(Fault):
            self.prep.create({**self.body, "objective": "different"})
        self.prep.start(self.objective_id)
        record = self.prep._read(self.objective_id)
        self.scheduler.create({"kind": "agent", "model": "other",
                               "steps": [{"type": "generate", "payload": {"messages": [{"role":"user","content":"other"}]}}]},
                              self.prep._key(record))
        self.prep.tick()
        self.assertEqual("blocked", self.prep.get(self.objective_id)["state"])
        self.assertEqual(1, self.scheduler.calls)


if __name__ == "__main__":
    unittest.main()
