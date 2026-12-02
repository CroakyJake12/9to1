"""Offline API/supervisor protocol qualification, not training or GPU evidence.

TrainingJobs and Cycle are real. Only OS process dispatch, live host probes and
dataset custody admission are mocked. The fixture dataset explicitly says
software_test_only; a separate test verifies the real validator rejects it.
No fixture executable, model, training data, GPU or user systemd manager runs.
"""
from concurrent.futures import ThreadPoolExecutor
import datetime as dt
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sqlite3
import tempfile
import threading
import time
import unittest
from unittest import mock

from engine_profiles import atomic_json
from state import Fault
import training_api as api
import training_cycle as cycles
import training_jobs as jobs


class TrainingApiTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.state = self.root / "state"
        self.state.mkdir()
        self.fixtures = self.root / "fixtures"
        self.fixtures.mkdir()
        self.now = time.time()
        self.counter = 0
        self.commands = []
        self.accepted_units = set()
        self.on_run = None
        self.unit_state = "active"
        self.trainer = jobs.TrainingJobs(self.state)
        self.api = self.fresh_api()
        self.start_patch(mock.patch.object(jobs, "run", side_effect=self.fake_run))
        self.units = self.start_patch(mock.patch.object(
            jobs, "unit_props", return_value=None, side_effect=self.observe_unit))
        self.host = self.start_patch(mock.patch.object(jobs, "host_sample", return_value={
            "available_disk_bytes": 100 * jobs.GiB,
            "available_ram_bytes": 8 * jobs.GiB,
            "full_psi_10s": 0, "swapped_pages": 0,
        }))
        self.start_patch(mock.patch.object(jobs, "inference_busy", return_value=False))
        self.start_patch(mock.patch.dict(os.environ, {
            "XDG_CONFIG_HOME": str(self.root / "config"),
        }))
        jobs.custody_path()
        from custody import provenance
        self.admission_patch = mock.patch.object(
            provenance, "validate_dataset_manifest", side_effect=lambda value, **_: value)
        self.start_patch(self.admission_patch)
        self.start_patch(mock.patch.object(provenance, "verify_dataset_files"))

        worker = self.fixtures / "never-executed-worker"
        worker.write_bytes(b"#!/bin/sh\nexit 99\n")
        worker.chmod(0o700)
        dataset = self.write_document({
            "schema": 1, "purpose": "software_test_only",
            "files": [{"split": split, "sha256": str(i) * 64}
                      for i, split in enumerate(("train", "validation", "final_held_out"), 1)],
        })
        self.workflow = {
            "schema": jobs.SCHEMA, "purpose": "real_training",
            "id": "fixture-workflow", "model": "fixture-model",
            "worker_protocol": "checkpoint-yield-v1",
            "executable": {"path": str(worker), "sha256": jobs.digest(worker)},
            "arguments": [], "inputs": [], "cwd": str(self.fixtures),
            "dataset_manifest": dataset, "dataset_root": str(self.fixtures),
            "device": "cpu", "limits": {
                "ram_mib": 16, "min_free_ram_mib": 16, "vram_mib": 0,
                "checkpoint_reserve_bytes": 1024, "max_checkpoint_bytes": 4096,
                "wall_seconds": 60, "progress_timeout_seconds": 10,
                "checkpoint_grace_seconds": 5,
            },
        }
        self.workflow_ref = self.write_document(self.workflow)

    def start_patch(self, patcher):
        value = patcher.start()
        self.addCleanup(patcher.stop)
        return value

    def fresh_api(self):
        return api.TrainingApi(self.state, trainer=self.trainer,
                               cycle_factory=self.cycle, clock=lambda: self.now)

    def cycle(self, cid):
        def no_inference(*_args, **_kwargs):
            raise AssertionError("Protocol fixture must never contact inference")
        return cycles.Cycle(self.state, cid, trainer=self.trainer, api=no_inference,
                            unit=lambda _: self.unit_state, clock=lambda: self.now)

    def observe_unit(self, name):
        # Unknown UUIDs are inactive. Tests can explicitly override the observation
        # to exercise uncertain termination, without changing production custody.
        if self.units.return_value is not None:
            return self.units.return_value
        return {"ActiveState": "active" if name.removesuffix(".service") in self.accepted_units else "inactive"}

    def fake_run(self, args, **kwargs):
        self.commands.append(list(args))
        if args[0] == "systemd-run":
            for option in args:
                if option.startswith("--unit="):
                    self.accepted_units.add(option.split("=", 1)[1].removesuffix(".service"))
        if self.on_run:
            self.on_run(args)
        return subprocess.CompletedProcess(args, 0, "", "")

    def write_document(self, value):
        self.counter += 1
        path = self.fixtures / (str(self.counter) + ".json")
        path.write_text(json.dumps(value, allow_nan=False))
        return {"path": str(path), "sha256": jobs.digest(path)}

    def artifact(self, content):
        self.counter += 1
        path = self.fixtures / ("artifact-" + str(self.counter))
        path.write_bytes(content)
        return {"path": str(path), "sha256": jobs.digest(path)}

    def post(self, route, body=None, key=None, owner=None):
        self.counter += 1
        return (owner or self.api).handle(
            "POST", ["training", *route.split("/")], body or {},
            idempotency_key=key or ("fixture-" + str(self.counter)))

    def get(self, route="status", query=None, owner=None):
        return (owner or self.api).handle("GET", ["training", *route.split("/")],
                                         query=query)[1]

    def register(self):
        code, reply = self.post("workflows/register", {"manifest": self.workflow_ref})
        self.assertEqual(code, 201, reply)
        return reply["request"]["result"]

    def launch(self, key=None):
        code, reply = self.post("jobs", {
            "workflow_id": self.workflow["id"],
            "workflow_sha256": self.workflow_ref["sha256"],
        }, key=key)
        self.assertEqual(code, 202, reply)
        self.assertEqual(reply["request"]["state"], "completed", reply)
        return reply["request"]["result"]

    def checkpoint(self, record, *, phase="paused"):
        content = b"protocol-only checkpoint fixture; no model weights"
        checksum = hashlib.sha256(content).hexdigest()
        path = self.state / "training/checkpoints" / checksum
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(content)
        record = {**record, "phase": phase, "steps": 2,
                  "checkpoint": {"path": str(path), "sha256": checksum,
                                 "size": len(content), "steps": 2}}
        atomic_json(self.trainer.job(record["id"]) / "status.json", record)
        if phase in jobs.TERMINAL:
            self.units.return_value = {"ActiveState": "inactive"}
        return record

    def create_cycle(self, **changes):
        plan = {
            "schema": cycles.SCHEMA, "id": "fixture-cycle",
            "objective": "Exercise the protocol without training",
            "mentor": "fixture-mentor", "workflow": self.workflow["id"],
            "models": ["fixture-mentor"], "required_checks": ["behavior", "regression"],
            "validation_id": "fixture-validation", "heldout_id": "fixture-heldout",
            "target_cycles": 2, "max_cycles": 3,
            "deadline": dt.datetime.fromtimestamp(self.now + 3600, dt.UTC).isoformat(),
            **changes,
        }
        ref = self.write_document(plan)
        code, reply = self.post("cycles", {"plan": ref})
        self.assertEqual(code, 201, reply)
        return reply["request"]["result"], ref

    def set_stop_state(self, stopped, generation):
        with sqlite3.connect(self.state / "service.sqlite3") as db:
            db.execute("CREATE TABLE IF NOT EXISTS config(k TEXT PRIMARY KEY,value TEXT NOT NULL)")
            db.executemany("INSERT OR REPLACE INTO config VALUES(?,?)",
                           [("stop_all", json.dumps(stopped)), ("stop_generation", json.dumps(generation))])

    def test_tick_resumes_resource_wait_after_api_restart_without_preparation_scheduler(self):
        self.register()
        with mock.patch.object(jobs, "host_sample", return_value={
                **self.host.return_value, "available_disk_bytes": 1}):
            queued = self.launch("capacity-wait")
        self.assertEqual(queued["phase"], "admission-wait")
        self.assertEqual(self.commands, [])
        fresh = self.fresh_api()
        self.assertIsNone(fresh.preparation)
        with mock.patch.object(jobs.time, "time", return_value=queued["admission"]["retry_at"] + 1):
            fresh.tick()
        observed = self.get("jobs/" + queued["id"], owner=fresh)
        self.assertEqual(observed["id"], queued["id"])
        self.assertEqual(observed["phase"], "requested")
        self.assertEqual(observed["admission"]["dispatches"], 1)
        self.assertEqual(len(self.commands), 1)
        fresh.tick()
        self.assertEqual(len(self.commands), 1)

    def test_stop_then_clear_between_api_intent_and_owner_admission_cannot_bless_old_start(self):
        self.register()
        self.set_stop_state(False, 4)
        launch = self.trainer.launch
        def intervening_stop(*args, **kwargs):
            self.assertEqual(kwargs["api_intent"]["stop_generation"], 4)
            self.set_stop_state(True, 5)
            self.set_stop_state(False, 5)
            return launch(*args, **kwargs)
        with mock.patch.object(self.trainer, "launch", side_effect=intervening_stop):
            code, reply = self.post("jobs", {
                "workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_ref["sha256"],
            }, key="stopped-before-admission")
        self.assertEqual(code, 422)
        self.assertIn("Stop", reply["request"]["error"])
        self.assertEqual(reply["request"]["dispatch_intent"]["stop_generation"], 4)
        self.assertEqual(reply["request"]["dispatch_receipt"]["state"], "not_observed")
        self.assertEqual(self.commands, [])
        self.assertEqual(self.get("jobs")["items"], [])
        _, replay = self.post("jobs", {
            "workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_ref["sha256"],
        }, key="stopped-before-admission", owner=self.fresh_api())
        self.assertTrue(replay["replayed"])
        self.assertEqual(self.commands, [])

    def test_operator_stop_rejects_before_recording_a_new_process_dispatch(self):
        self.register()
        self.set_stop_state(True, 3)
        code, reply = self.post("jobs", {
            "workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_ref["sha256"],
        })
        self.assertEqual(code, 409)
        self.assertFalse(reply["request"]["outcome_unknown"])
        self.assertNotIn("dispatch_intent", reply["request"])
        self.assertEqual(self.commands, [])

    def test_empty_discovery_is_read_only_and_capabilities_are_truthful(self):
        result = self.get()
        self.assertEqual(result["state"], "unconfigured")
        self.assertEqual(result["jobs"], [])
        self.assertEqual(result["cycles"], [])
        self.assertEqual(list(self.state.iterdir()), [])
        self.assertEqual(self.commands, [])
        capabilities = result["capabilities"]
        for key in ("dataset_preparation", "mentor_execution", "multi_gpu_training"):
            self.assertIs(capabilities[key]["supported"], False)
        joint = capabilities["multi_gpu_training"]
        self.assertFalse(joint["fixed_recipe_joint_candidate"]["available_for_launch"])
        self.assertFalse(joint["automatic_single_gpu_fallback"])
        self.assertEqual(joint["fixed_recipe_joint_candidate"]["hardware_qualification"],
                         "not-assessed-by-this-api")
        for row in capabilities["backends"]:
            self.assertEqual(row["hardware_qualification"], "not-assessed-by-this-api")

    def test_registration_preserves_exact_bytes_and_survives_source_replacement(self):
        registered = self.register()
        self.assertFalse(registered["training_launched"])
        original = Path(self.workflow_ref["path"]).read_bytes()
        Path(self.workflow_ref["path"]).write_text("{}")
        snapshot = self.state / "training/api/inputs" / (self.workflow_ref["sha256"] + ".json")
        self.assertEqual(snapshot.read_bytes(), original)
        record = self.get("workflows/fixture-workflow", owner=self.fresh_api())
        self.assertEqual(record["manifest"], self.workflow)
        self.assertFalse(record["input_files_revalidated"])
        self.assertEqual(self.get("workflows")["items"][0]["sha256"], self.workflow_ref["sha256"])
        self.assertEqual(self.commands, [])

    def test_workflow_and_cycle_discovery_do_not_probe_unrelated_active_jobs(self):
        self.register()
        self.launch()
        self.create_cycle()
        self.units.side_effect = AssertionError("Discovery must not poll systemd")
        self.assertEqual(len(self.get("workflows")["items"]), 1)
        self.assertEqual(len(self.get("cycles")["items"]), 1)

    def test_real_custody_boundary_rejects_software_fixture(self):
        self.admission_patch.stop()
        code, reply = self.post("workflows/register", {"manifest": self.workflow_ref})
        self.assertEqual(code, 422)
        self.assertIn("purpose", reply["request"]["error"].lower())
        self.assertEqual(self.get("workflows")["items"], [])
        self.assertEqual(self.commands, [])

    def test_registration_refuses_changed_digest_inline_program_and_invalid_json(self):
        bad_ref = {**self.workflow_ref, "sha256": "0" * 64}
        self.assertEqual(self.post("workflows/register", {"manifest": bad_ref})[0], 422)
        inline = self.write_document({**self.workflow, "arguments": ["-c", "echo fixture"]})
        code, result = self.post("workflows/register", {"manifest": inline})
        self.assertEqual(code, 422)
        self.assertIn("Inline shell", result["request"]["error"])
        for raw in (b'{"id":"one","id":"two"}', b'{"score":1e309}'):
            ref = self.artifact(raw)
            self.assertEqual(self.post("workflows/register", {"manifest": ref})[0], 422)
        self.assertEqual(self.commands, [])

    def test_source_links_and_nonregular_documents_are_refused_without_blocking(self):
        linked = self.fixtures / "linked.json"
        linked.symlink_to(self.workflow_ref["path"])
        fifo = self.fixtures / "fifo"
        os.mkfifo(fifo)
        for path in (linked, fifo):
            with self.subTest(path=path):
                code, reply = self.post("workflows/register", {"manifest": {
                    "path": str(path), "sha256": self.workflow_ref["sha256"],
                }})
                self.assertGreaterEqual(code, 400, reply)
        self.assertEqual(self.commands, [])

    def test_symlinked_state_ancestors_cannot_redirect_request_or_snapshot_writes(self):
        for number, relative in enumerate((
            "training", "training/api", "training/api/requests", "training/api/inputs",
        )):
            with self.subTest(relative=relative):
                state = self.root / ("linked-state-" + str(number))
                state.mkdir()
                outside = self.root / ("outside-state-" + str(number))
                outside.mkdir()
                target = state / relative
                target.parent.mkdir(parents=True, exist_ok=True)
                target.symlink_to(outside, target_is_directory=True)
                owner = api.TrainingApi(state)
                try:
                    code, _ = owner.handle("POST", ["training", "workflows", "register"],
                                           {"manifest": self.workflow_ref}, idempotency_key="linked-state")
                except Fault as failure:
                    code = failure.status
                self.assertGreaterEqual(code, 400)
                self.assertEqual(list(outside.iterdir()), [])
        self.assertEqual(self.commands, [])

    def test_symlinked_cancellation_directory_is_refused_before_any_control_change(self):
        self.register()
        record = self.launch()
        outside = self.root / "outside-cancellations"
        outside.mkdir()
        (self.api.root / "cancellations").symlink_to(outside, target_is_directory=True)
        code, _ = self.post("jobs/" + record["id"] + "/cancel")
        self.assertEqual(code, 503)
        self.assertEqual(list(outside.iterdir()), [])
        self.assertFalse((self.trainer.job(record["id"]) / "pause.json").exists())

    def test_launch_dispatch_has_durable_identity_and_never_interpolates_commands(self):
        self.register()
        key = "launch-first"
        rid = hashlib.sha256(key.encode()).hexdigest()
        def inspect_dispatch(args):
            request = jobs.json_file(self.state / "training/api/requests" / (rid + ".json"))
            self.assertEqual(request["state"], "dispatching")
            self.assertTrue(request["outcome_unknown"])
            self.assertEqual(args[0], "systemd-run")
            self.assertNotIn("shell", args)
            status = jobs.json_file(self.trainer.job(args[-1]) / "status.json")
            self.assertEqual(status["phase"], "requested")
            self.assertEqual(status["api_intent"], request["dispatch_intent"])
            self.assertEqual(request["dispatch_intent"]["attempt"], args[-1])
            self.assertEqual(request["dispatch_intent"]["request_id"], rid)
            self.assertEqual(request["dispatch_intent"]["stop_generation"], 0)
            self.assertEqual(status["admission"]["stop_generation"], 0)
        self.on_run = inspect_dispatch
        record = self.launch(key)
        self.assertEqual(record["workflow_digest"], self.workflow_ref["sha256"])
        self.assertEqual(len(self.commands), 1)
        self.assertEqual(self.get("requests/" + rid)["result"]["id"], record["id"])
        self.assertEqual(self.get("jobs/" + record["id"])["observation"], "persisted-supervisor-record")

    def test_repeated_launch_after_api_restart_is_not_dispatched_twice(self):
        self.register()
        first = self.launch("same-launch")
        code, repeated = self.post("jobs", {
            "workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_ref["sha256"],
        }, key="same-launch", owner=self.fresh_api())
        self.assertEqual(code, 202)
        self.assertTrue(repeated["replayed"])
        self.assertEqual(repeated["request"]["result"]["id"], first["id"])
        self.assertEqual(len(self.commands), 1)

    def test_concurrent_daemon_instances_dispatch_one_attempt(self):
        self.register()
        barrier = threading.Barrier(2)
        body = {"workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_ref["sha256"]}
        def launch(owner):
            barrier.wait(timeout=5)
            return owner.handle("POST", ["training", "jobs"], body, idempotency_key="parallel-key")
        with ThreadPoolExecutor(max_workers=2) as pool:
            pending = [pool.submit(launch, self.fresh_api()) for _ in range(2)]
            results = [future.result(timeout=10) for future in pending]
        self.assertEqual([r[0] for r in results], [202, 202])
        self.assertEqual(len({r[1]["request"]["result"]["id"] for r in results}), 1)
        self.assertEqual(sorted(r[1]["replayed"] for r in results), [False, True])
        self.assertEqual(len(self.commands), 1)

    def test_idempotency_key_is_required_and_bound_to_exact_submission(self):
        self.register()
        with self.assertRaises(Fault) as absent:
            self.api.handle("POST", ["training", "jobs"], {})
        self.assertEqual(absent.exception.status, 400)
        self.launch("bound-key")
        with self.assertRaises(Fault) as conflict:
            self.post("jobs", {"workflow_id": "different", "workflow_sha256": "0" * 64}, key="bound-key")
        self.assertEqual(conflict.exception.status, 409)
        self.assertEqual(len(self.commands), 1)

    def test_lost_acknowledgement_is_preserved_without_speculative_redispatch(self):
        self.register()
        def interrupted(_):
            raise KeyboardInterrupt("fixture interruption after dispatch boundary")
        self.on_run = interrupted
        with self.assertRaises(KeyboardInterrupt):
            self.launch("interrupted-key")
        self.on_run = None
        code, reply = self.post("jobs", {
            "workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_ref["sha256"],
        }, key="interrupted-key", owner=self.fresh_api())
        self.assertEqual(code, 202)
        self.assertTrue(reply["replayed"])
        self.assertTrue(reply["request"]["outcome_unknown"])
        self.assertEqual(reply["request"]["state"], "dispatching")
        self.assertIn("Inspect persisted", reply["request"]["recovery"])
        receipt = reply["request"]["dispatch_receipt"]
        self.assertEqual(receipt["state"], "matched")
        self.assertEqual(receipt["attempt"], self.commands[0][-1])
        self.assertEqual(receipt["phase"], "requested")
        self.assertFalse(receipt["process_start_verified"])
        self.assertFalse(receipt["training_completed_verified"])
        self.assertEqual(len(self.commands), 1)
        self.assertEqual(len(self.get("jobs")["items"]), 1)

    def test_unacknowledged_request_never_matches_another_attempt_or_changed_identity(self):
        self.register()
        def interrupted(_):
            raise KeyboardInterrupt("fixture lost acknowledgement")
        self.on_run = interrupted
        with self.assertRaises(KeyboardInterrupt):
            self.launch("exact-attempt")
        self.on_run = None
        rid = hashlib.sha256(b"exact-attempt").hexdigest()
        path = self.trainer.job(self.commands[0][-1]) / "status.json"
        original = jobs.json_file(path)
        changed = {**original, "api_intent": {**original["api_intent"],
                                             "request_id": "0" * 64}}
        atomic_json(path, changed)
        self.assertEqual(self.get("requests/" + rid)["dispatch_receipt"]["state"],
                         "identity_conflict")
        path.unlink()
        self.assertEqual(self.get("requests/" + rid)["dispatch_receipt"]["state"],
                         "not_observed")
        code, reply = self.post("jobs", {
            "workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_ref["sha256"],
        }, key="exact-attempt", owner=self.fresh_api())
        self.assertEqual(code, 202)
        self.assertTrue(reply["replayed"])
        self.assertEqual(len(self.commands), 1)

    def test_resume_lost_ack_preserves_parent_and_exact_checkpoint(self):
        self.register()
        prior = self.checkpoint(self.launch())
        def interrupted(_):
            raise KeyboardInterrupt("fixture lost resume acknowledgement")
        self.on_run = interrupted
        route = "jobs/" + prior["id"] + "/resume"
        body = {"checkpoint_sha256": prior["checkpoint"]["sha256"]}
        with self.assertRaises(KeyboardInterrupt):
            self.post(route, body, key="resume-lost")
        self.on_run = None
        _, reply = self.post(route, body, key="resume-lost", owner=self.fresh_api())
        record = reply["request"]
        self.assertTrue(reply["replayed"])
        self.assertEqual(record["dispatch_receipt"]["state"], "matched")
        self.assertEqual(record["dispatch_intent"]["parent"], prior["id"])
        self.assertEqual(record["dispatch_intent"]["checkpoint_sha256"], body["checkpoint_sha256"])
        self.assertEqual(len(self.commands), 2)

    def test_resume_rechecks_selected_checkpoint_at_owner_admission(self):
        self.register()
        prior = self.checkpoint(self.launch())
        launch = self.trainer.launch
        def change_checkpoint(*args, **kwargs):
            content = b"new checkpoint fixture"
            sha = hashlib.sha256(content).hexdigest()
            path = self.state / "training/checkpoints" / sha
            path.write_bytes(content)
            changed = {**prior, "checkpoint": {"sha256": sha, "path": str(path),
                                                "size": len(content), "steps": 3}}
            atomic_json(self.trainer.job(prior["id"]) / "status.json", changed)
            return launch(*args, **kwargs)
        with mock.patch.object(self.trainer, "launch", side_effect=change_checkpoint):
            code, reply = self.post("jobs/" + prior["id"] + "/resume", {
                "checkpoint_sha256": prior["checkpoint"]["sha256"],
            })
        self.assertEqual(code, 422)
        self.assertIn("Selected resume checkpoint changed", reply["request"]["error"])
        self.assertEqual(len(self.commands), 1)
        self.assertEqual(reply["request"]["dispatch_receipt"]["state"], "not_observed")

    def test_systemd_failure_is_recorded_and_not_retried_under_same_key(self):
        self.register()
        def failed(_):
            raise RuntimeError("fixture manager unavailable")
        self.on_run = failed
        body = {"workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_ref["sha256"]}
        code, reply = self.post("jobs", body, key="manager-failed")
        self.assertEqual(code, 202)
        self.assertFalse(reply["request"]["outcome_unknown"])
        status = self.get("jobs")["items"][0]
        self.assertEqual(status["phase"], "requested")
        self.assertTrue(status["admission"]["acknowledgement_unknown"])
        self.assertIn("acknowledgement unavailable", status["reason"])
        self.on_run = None
        self.assertTrue(self.post("jobs", body, key="manager-failed")[1]["replayed"])
        self.assertEqual(len(self.commands), 1)

    def test_submission_refuses_changed_revision_unknown_fields_and_expired_deadline(self):
        self.register()
        base = {"workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_ref["sha256"]}
        for body, expected in (
            ({**base, "workflow_sha256": "0" * 64}, 409),
            ({**base, "command": "echo never"}, 400),
            ({**base, "deadline": dt.datetime.fromtimestamp(self.now - 1, dt.UTC).isoformat()}, 422),
        ):
            code, reply = self.post("jobs", body)
            self.assertEqual(code, expected, reply)
            self.assertFalse(reply["request"]["outcome_unknown"])
        self.assertEqual(self.commands, [])

    def test_changed_executable_refuses_while_capacity_wait_preserves_attempt(self):
        self.register()
        body = {"workflow_id": self.workflow["id"], "workflow_sha256": self.workflow_ref["sha256"]}
        with mock.patch.object(jobs, "host_sample", return_value={
                **self.host.return_value, "available_disk_bytes": 1}):
            code, reply = self.post("jobs", body)
        self.assertEqual(code, 202)
        queued = reply["request"]["result"]
        self.assertEqual(queued["phase"], "admission-wait")
        self.assertIn("storage-floor", queued["admission"]["observation"]["causes"])
        self.assertFalse(reply["request"]["outcome_unknown"])
        self.assertEqual(len(self.get("jobs")["items"]), 1)
        Path(self.workflow["executable"]["path"]).write_bytes(b"changed fixture")
        code, reply = self.post("jobs", body)
        self.assertEqual(code, 422)
        self.assertIn("artifact bytes differ", reply["request"]["error"])
        self.assertEqual(self.commands, [])

    def test_cancel_is_durable_cooperative_and_does_not_claim_process_exit(self):
        self.register()
        record = self.launch()
        code, reply = self.post("jobs/" + record["id"] + "/cancel")
        self.assertEqual(code, 202)
        result = reply["request"]["result"]
        self.assertTrue(result["pause_requested"])
        self.assertFalse(result["stop_confirmed"])
        self.assertTrue((self.trainer.job(record["id"]) / "pause.json").exists())
        observed = self.get("jobs/" + record["id"], owner=self.fresh_api())
        self.assertTrue(observed["cancellation"]["requested"])
        self.assertEqual(observed["phase"], "paused")
        self.assertEqual(observed["pause_kind"], "operator")
        self.assertEqual(len(self.commands), 1)

    def test_verified_checkpoint_resume_preserves_registered_workflow_and_parent(self):
        self.register()
        prior = self.checkpoint(self.launch())
        self.post("jobs/" + prior["id"] + "/cancel")
        code, reply = self.post("jobs/" + prior["id"] + "/resume", {
            "checkpoint_sha256": prior["checkpoint"]["sha256"],
        })
        self.assertEqual(code, 202, reply)
        resumed = reply["request"]["result"]
        self.assertNotEqual(resumed["id"], prior["id"])
        self.assertEqual(resumed["resume_of"], prior["id"])
        self.assertEqual(resumed["checkpoint"], prior["checkpoint"])
        self.assertEqual(resumed["workflow_digest"], prior["workflow_digest"])
        self.assertFalse(self.get("jobs/" + prior["id"])["cancellation"]["requested"])
        self.assertEqual(len(self.commands), 2)

    def test_interrupted_attempt_resumes_only_after_both_process_owners_are_absent(self):
        self.register()
        prior = self.checkpoint(self.launch(), phase="running")
        body = {"checkpoint_sha256": prior["checkpoint"]["sha256"]}
        for observation in ({"ActiveState": "active"}, {}):
            self.units.return_value = observation
            self.assertEqual(self.post("jobs/" + prior["id"] + "/resume", body)[0], 409)
        self.units.return_value = {"ActiveState": "inactive"}
        code, reply = self.post("jobs/" + prior["id"] + "/resume", body)
        self.assertEqual(code, 202, reply)
        self.assertEqual(reply["request"]["result"]["resume_of"], prior["id"])
        self.assertEqual(self.get("jobs/" + prior["id"])["phase"], "failed")
        self.assertEqual(len(self.commands), 2)

    def test_terminal_phase_alone_does_not_prove_worker_cleanup_finished(self):
        self.register()
        prior = self.checkpoint(self.launch(), phase="failed")
        self.units.side_effect = [{"ActiveState": "inactive"}, {"ActiveState": "deactivating"}]
        code, reply = self.post("jobs/" + prior["id"] + "/resume", {
            "checkpoint_sha256": prior["checkpoint"]["sha256"],
        })
        self.assertEqual(code, 409)
        self.assertFalse(reply["request"]["outcome_unknown"])
        self.assertEqual(len(self.commands), 1)

    def test_resume_refuses_missing_altered_or_wrong_selected_checkpoint(self):
        self.register()
        prior = self.checkpoint(self.launch())
        route = "jobs/" + prior["id"] + "/resume"
        self.assertEqual(self.post(route, {"checkpoint_sha256": "0" * 64})[0], 409)
        path = Path(prior["checkpoint"]["path"])
        path.write_bytes(b"x" * prior["checkpoint"]["size"])
        self.assertFalse(self.get("jobs/" + prior["id"] + "/checkpoint")["verified_now"])
        self.assertEqual(self.post(route, {"checkpoint_sha256": prior["checkpoint"]["sha256"]})[0], 409)
        self.assertEqual(len(self.commands), 1)

    def test_cycle_owned_attempt_cannot_be_cancelled_or_resumed_independently(self):
        self.register()
        record = self.checkpoint(self.launch())
        record["cycle"] = "fixture-cycle"
        atomic_json(self.trainer.job(record["id"]) / "status.json", record)
        for action, body in (("cancel", {}), ("resume", {"checkpoint_sha256": record["checkpoint"]["sha256"]})):
            code, reply = self.post("jobs/" + record["id"] + "/" + action, body)
            self.assertEqual(code, 409)
            self.assertIn("owning cycle", reply["request"]["error"])
        self.assertEqual(len(self.commands), 1)

    def test_log_byte_cursors_are_bounded_and_survive_truncation(self):
        self.register()
        record = self.launch()
        route = "jobs/" + record["id"] + "/logs"
        self.assertFalse(self.get(route)["available"])
        path = self.trainer.job(record["id"]) / "output/worker.log"
        path.write_bytes(b"first\nsecond\n")
        first = self.get(route, {"limit": ["6"]})
        self.assertEqual((first["text"], first["next_offset"], first["has_more"]), ("first\n", 6, True))
        second = self.get(route, {"offset": [str(first["next_offset"])]})
        self.assertEqual(second["text"], "second\n")
        path.write_bytes(b"new\n")
        restarted = self.get(route, {"offset": [str(second["next_offset"])]})
        self.assertTrue(restarted["truncated_since_offset"])
        self.assertEqual((restarted["offset"], restarted["text"]), (0, "new\n"))
        for query in ({"limit": [str(api.MAX_LOG + 1)]}, {"stream": ["../../etc/passwd"]},
                      {"offset": ["1", "2"]}, {"limit": ["0"]}):
            with self.assertRaises(Fault):
                self.get(route, query)

    def test_logs_reject_symlink_leaf_and_symlink_parent(self):
        self.register()
        record = self.launch()
        output = self.trainer.job(record["id"]) / "output"
        source = self.artifact(b"must not be exposed by worker log links")
        log = output / "worker.log"
        log.symlink_to(source["path"])
        with self.assertRaises(Fault):
            self.get("jobs/" + record["id"] + "/logs")
        log.unlink()
        output.rename(output.with_name("original-output"))
        outside = self.root / "outside"
        outside.mkdir()
        (outside / "worker.log").write_bytes(b"private fixture")
        output.symlink_to(outside, target_is_directory=True)
        with self.assertRaises(Fault):
            self.get("jobs/" + record["id"] + "/logs")

    def test_checkpoint_inspection_checks_owned_store_and_never_claims_quality(self):
        self.register()
        record = self.checkpoint(self.launch())
        checked = self.get("jobs/" + record["id"] + "/checkpoint")
        self.assertTrue(checked["verified_now"])
        self.assertFalse(checked["training_quality_evaluated"])
        self.assertNotIn("data", checked)
        path = Path(record["checkpoint"]["path"])
        outside = self.root / "outside-checkpoint"
        path.rename(outside)
        path.symlink_to(outside)
        with self.assertRaises(Fault) as linked:
            self.get("jobs/" + record["id"] + "/checkpoint")
        self.assertEqual(linked.exception.status, 409)

    def test_cycle_plan_is_immutable_and_gets_do_not_create_gate_requests(self):
        self.register()
        record, ref = self.create_cycle()
        route = "cycles/" + record["id"]
        self.assertEqual(self.get(route)["plan"], record["plan"])
        self.assertEqual(self.get("cycles")["items"][0]["id"], record["id"])
        self.assertIsNone(self.get(route + "/gate")["request"])
        self.assertFalse((self.cycle(record["id"]).root / "gates").exists())
        self.assertEqual(self.post("cycles", {"plan": ref})[0], 200)
        changed = self.write_document({**record["plan"], "objective": "Different objective"})
        self.assertEqual(self.post("cycles", {"plan": changed})[0], 409)
        self.assertEqual(self.commands, [])

    def test_cycle_start_cancel_and_resume_use_existing_persistent_supervisor(self):
        self.register()
        record, _ = self.create_cycle()
        route = "cycles/" + record["id"]
        code, reply = self.post(route + "/start", key="start-cycle")
        self.assertEqual(code, 202, reply)
        result = reply["request"]["result"]
        self.assertFalse(result["training_started"])
        units = self.root / "config/systemd/user"
        self.assertIn("Restart=on-failure", (units / result["unit"]).read_text())
        self.assertIn("Persistent=true", (units / result["cutoff_timer"]).read_text())
        count = len(self.commands)
        self.post(route + "/start", key="start-cycle", owner=self.fresh_api())
        self.assertEqual(len(self.commands), count)
        code, cancelled = self.post(route + "/cancel")
        self.assertEqual(code, 202, cancelled)
        self.assertFalse(cancelled["request"]["result"]["stop_confirmed"])
        self.assertTrue(self.get(route)["cancellation"]["requested"])
        self.assertEqual(self.post(route + "/start")[0], 409)
        code, resumed = self.post(route + "/resume")
        self.assertEqual(code, 202, resumed)
        self.assertFalse(self.get(route)["cancellation"]["requested"])
        self.assertFalse((self.cycle(record["id"]).root / "pause.json").exists())
        self.assertEqual(len(self.commands), count + 3)

    def test_cycle_does_not_start_if_absolute_cutoff_cannot_arm(self):
        self.register()
        record, _ = self.create_cycle()
        self.unit_state = "inactive"
        code, reply = self.post("cycles/" + record["id"] + "/start")
        self.assertEqual(code, 422)
        self.assertIn("cutoff timer", reply["request"]["error"])
        self.assertTrue(reply["request"]["outcome_unknown"])
        self.assertEqual(len(self.commands), 2)
        self.assertTrue(self.commands[-1][-1].endswith("-cutoff.timer"))

    def test_pinned_evaluation_receipt_uses_exact_gate_and_preserves_context(self):
        self.register()
        record, _ = self.create_cycle()
        owner = self.cycle(record["id"])
        gate = owner.request(record)
        self.assertEqual(self.get("cycles/" + record["id"] + "/gate")["request"], gate)
        receipt = {key: gate[key] for key in (
            "cycle", "request_id", "stage", "benchmark_id", "benchmark_sha256")}
        receipt.update(checkpoint_sha256=None, score=0.5,
                       checks={"behavior": True, "regression": True},
                       evidence=self.artifact(b"independent protocol evaluator fixture"),
                       mentor_context=self.artifact(b"persisted protocol mentor fixture"))
        wrong = self.write_document({**receipt, "benchmark_id": "different-benchmark"})
        route = "cycles/" + record["id"] + "/evaluation"
        self.assertEqual(self.post(route, {"receipt": wrong})[0], 422)
        ref = self.write_document(receipt)
        code, reply = self.post(route, {"receipt": ref})
        self.assertEqual(code, 200, reply)
        self.assertTrue(reply["request"]["result"]["submitted"])
        stored = jobs.json_file(owner.stage_dir(record) / "receipt.json")
        self.assertEqual(stored, receipt)
        for field in ("evidence", "mentor_context"):
            retained = owner.root / "artifacts" / receipt[field]["sha256"]
            self.assertEqual(jobs.digest(retained), receipt[field]["sha256"])
        changed = self.write_document({**receipt, "score": 0.7})
        self.assertEqual(self.post(route, {"receipt": changed})[0], 422)
        self.assertEqual(self.commands, [])

    def test_cycle_event_pagination_and_identifiers_are_bounded(self):
        self.register()
        record, _ = self.create_cycle()
        owner = self.cycle(record["id"])
        owner.event(record, "baseline", "second fixture event")
        owner.event(record, "baseline", "third fixture event")
        route = "cycles/" + record["id"] + "/events"
        first = self.get(route, {"limit": ["2"]})
        self.assertEqual(len(first["items"]), 2)
        self.assertTrue(first["has_more"])
        second = self.get(route, {"after": [str(first["next_after"])]})
        self.assertEqual(len(second["items"]), 1)
        self.assertFalse(second["has_more"])
        for route in ("jobs/../status", "cycles/../../escape", "requests/invalid"):
            with self.assertRaises(Fault):
                self.get(route)

    def test_heldout_reservation_is_pinned_and_cannot_replace_existing_evidence(self):
        self.register()
        record, _ = self.create_cycle(heldout_pending=True)
        route = "cycles/" + record["id"] + "/reserve-heldout"
        receipt = {
            "cycle": record["id"], "previously_unseen": True,
            "independent_source": "offline custody protocol fixture",
            "benchmark_id": "fixture-final-reserved",
            "artifact": self.artifact(b"heldout receipt fixture, not evaluation data"),
        }
        ref = self.write_document(receipt)
        code, reply = self.post(route, {"receipt": ref})
        self.assertEqual(code, 200, reply)
        result = reply["request"]["result"]
        self.assertEqual(result["receipt_sha256"], ref["sha256"])
        self.assertTrue(result["before_first_worker"])
        self.assertEqual(self.post(route, {"receipt": ref})[0], 200)
        changed = self.write_document({**receipt, "benchmark_id": "replacement"})
        code, reply = self.post(route, {"receipt": changed})
        self.assertEqual(code, 422)
        self.assertIn("immutable", reply["request"]["error"])
        self.assertEqual(self.commands, [])

    def test_gate_retry_preserves_request_and_refuses_duplicate_running_evaluator(self):
        self.register()
        record, _ = self.create_cycle()
        owner = self.cycle(record["id"])
        gate = owner.request(record)
        folder = owner.stage_dir(record)
        atomic_json(folder / "dispatched.json", {"unit": "fixture-evaluator"})
        atomic_json(folder / "receipt.json", {"invalid": "offline fixture"})
        route = "cycles/" + record["id"] + "/retry-gate"
        self.assertEqual(self.post(route)[0], 422)
        self.assertTrue((folder / "dispatched.json").exists())
        self.unit_state = "inactive"
        code, reply = self.post(route)
        self.assertEqual(code, 202, reply)
        self.assertEqual(reply["request"]["result"]["request_id"], gate["request_id"])
        self.assertFalse((folder / "dispatched.json").exists())
        self.assertEqual(len(list(folder.glob("rejected-*.json"))), 1)
        self.assertEqual(jobs.json_file(folder / "request.json"), gate)
        self.assertEqual(self.commands, [])


if __name__ == "__main__":
    unittest.main()
