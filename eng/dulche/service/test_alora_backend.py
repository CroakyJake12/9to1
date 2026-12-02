"""CPU fixtures for recovered-backend admission and checkpoint-yield integration.

No fixture imports Torch, reads real training data, probes a GPU or starts a
service. Native arithmetic/snapshot serialization is deliberately not simulated
as hardware proof. Real files, source hashing, locks, TrainingControl,
TrainingJobs registration and Cycle creation exercise their actual contracts.
"""
from __future__ import annotations

import ast
import copy
import datetime as dt
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
from types import SimpleNamespace
import unittest
from unittest import mock

import alora_backend as backend
import alora_backend_worker as worker
from training_worker_client import TrainingControl, CheckpointRequired


def write(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    raw = value if isinstance(value, bytes) else backend.canonical(value)
    path.write_bytes(raw)
    return {"path": str(path), "sha256": backend.digest(raw)}


def editable_cleanup(root):
    for path in root.rglob("*"):
        if path.is_dir() and not path.is_symlink():
            path.chmod(0o700)
    root.chmod(0o700)


LAUNCH = b'''from pathlib import Path
import os
BASE = Path(__file__).resolve().parent
PERFORMANCE = BASE.parent / "performance"
V100 = BASE.parent / "v100"
GPU_DEQUANT_ROOT = BASE.parent / "gpu-dequant-v2"
def main():
    lock = open(BASE / "training.lock", "a+")
    torch.cuda.init()
    if baseline_identity != transfer_proof["target_identity"]:
        raise RuntimeError("identity")
    if True:
        if True:
            if True:
                try:
                    source_root = custody_root_for(receipt)
                    saved = old_publisher.load(publication)
                except Exception:
                    raise
'''
STORE = b'''import hashlib
def construct():
    if True:
        if True:
            self.source_identity = hashlib.sha256(_canonical(self._identity)).hexdigest()
'''
WORKFLOW = b'''from pathlib import Path
def read_roots(spec):
    return sorted({spec["deployment"]["root"], spec["deployment"]["venv_root"],
                   spec["dataset"]["root"], *(str(Path(pin["path"]).parent) for pin in spec["shards"])})
'''


class Fixture(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.root = Path(temp.name)
        self.addCleanup(temp.cleanup)
        self.addCleanup(editable_cleanup, self.root)
        self.donor = self.root / "original"
        source = {"trainer/launch_round2.py": LAUNCH,
                  "trainer/source/alora/gguf_store.py": STORE,
                  "trainer/source/alora/workflow.py": WORKFLOW,
                  "trainer/round2_migration.py": b"# CPU fixture only\n",
                  "trainer/identity_migration.py": b"# CPU fixture only\n"}
        for name in ("decoded_cache.py", "rss_trim.py"):
            source["trainer/performance/" + name] = b"# CPU fixture only\n"
        for name in ("client.py", "protocol.py", "runtime.py", "server.py"):
            source["trainer/v100/" + name] = b"# CPU fixture only\n"
        for name, raw in source.items():
            write(self.donor / name, raw)
        self.critical = {name: backend.digest(raw) for name, raw in source.items()}
        self.patch(mock.patch.object(backend, "KNOWN_SOURCES", self.critical))
        self.patch(mock.patch.object(backend, "REQUIRED_METADATA", set()))
        venv = self.root / "venv"
        (venv / "bin").mkdir(parents=True)
        python = venv / "bin/python"
        python.symlink_to(Path(sys.executable).resolve())
        py = {"path": str(python), "sha256": backend.digest(backend.read_regular(python.resolve()))}
        cfg = write(venv / "pyvenv.cfg", b"software fixture; runtime inventory is mocked")
        self.inventory = {"python": "3.12.3", "prefix": str(venv), "packages": dict(backend.VERSIONS)}
        self.runtime = self.patch(mock.patch.object(backend, "runtime_inventory", return_value=self.inventory))
        lock = write(self.root / "distribution-lock.json", self.inventory["packages"])
        shards, files = [], []
        for index in range(3):
            p = self.root / ("model-" + str(index) + ".gguf")
            ref = write(p, b"software fixture shard " + bytes([index]))
            actual = backend.file_stat(p.stat())
            historical = {**actual, "device": actual["device"] + 1}
            shards.append({"path": ref["path"], "attested_sha256": ref["sha256"],
                           "size_bytes": len(p.read_bytes()), "stat": historical})
            files.append({"path": ref["path"], "sha256": ref["sha256"],
                          "size_bytes": len(p.read_bytes()), "stat_before": actual, "stat_after": actual})
        self.attestation = {"shards": shards, "kind": "software-fixture"}
        identity = write(self.root / "history/identity.json", {"loader": {
            "source_attestation": self.attestation,
            "source_identity": backend.digest(backend.canonical(self.attestation))}})
        proof = write(self.root / "proof.json", {
            "schema": "dulche-alora-model-content-proof-v1", "original_identity": identity,
            "files": files, "started_epoch": 1, "finished_epoch": 2})
        shared = self.root / "history/training.lock"
        write(shared, b"")
        checkpoint = write(self.root / "seed.snapshot", b"software native-checkpoint fixture")
        self.patch(mock.patch.object(backend, "KNOWN_CHECKPOINTS", {checkpoint["sha256"]: 466}))
        receipt = write(self.root / "checkpoint-receipt.json", {
            "sha256": checkpoint["sha256"], "steps": 466,
            "publication": {"checkpoint": {"sha256": checkpoint["sha256"]}}})
        dataset = write(self.root / "dataset/manifest.json", {"schema": 1, "purpose": "software_test_only",
            "files": [{"split": name, "sha256": str(i)*64}
                      for i, name in enumerate(("train", "validation", "final_held_out"), 1)]})
        recipe = {"schema": "alora-gpu-pilot-request-v1", "purpose": "real_training",
                  "id": "recovered-fixture", "model": "fixture-model", "device": backend.RTX,
                  "python": py, "control_client": write(self.root / "old-control.py", b"# fixture"),
                  "config": write(self.root / "config.json", {"fixture": True}),
                  "profile": write(self.root / "profile.json", {"fixture": True}),
                  "pilot": write(self.root / "pilot.json", {"fixture": True}),
                  "profile_record_sha256": "1"*64,
                  "dataset": {"manifest": dataset, "root": str(self.root / "dataset"),
                              "max_tokens": 512, "vocab_size": 248320},
                  "shards": [{k: item[k] for k in ("path", "sha256", "size_bytes")} for item in files],
                  "settings": {"target_updates": 2}, "limits": {
                      "ram_mib": 64, "min_free_ram_mib": 64, "vram_mib": 32,
                      "max_gpu_temperature_c": 68, "checkpoint_reserve_bytes": 4096,
                      "max_checkpoint_bytes": 65536, "wall_seconds": 60,
                      "progress_timeout_seconds": 10, "checkpoint_grace_seconds": 5}}
        recipe_pin = write(self.root / "recipe.json", recipe)
        self.patch(mock.patch.object(backend, "KNOWN_RECIPE", recipe_pin["sha256"]))
        self.req = {"schema": backend.SCHEMA, "id": "fixture-import", "operation_root": str(self.donor),
                    "source_files": {name: backend.digest(raw) for name, raw in source.items()},
                    "recipe": recipe_pin, "python": py, "pyvenv_cfg": cfg, "distribution_lock": lock,
                    "original_identity": identity, "model_content_proof": proof,
                    "checkpoint": {**checkpoint, "steps": 466}, "checkpoint_receipt": receipt,
                    "global_lock": {"path": str(shared), "stat": backend.file_stat(shared.stat())}}
        self.request = write(self.root / "request.json", self.req)

    def patch(self, patcher):
        value = patcher.start()
        self.addCleanup(patcher.stop)
        return value

    def prepare(self, name="bundle"):
        return backend.RecoveredAloraBackend().prepare(
            self.request["path"], self.request["sha256"], self.root / name)

    def update_request(self):
        self.request = write(self.root / "request.json", self.req)

    def register_fixture(self, result):
        import training_jobs as jobs
        jobs.custody_path()
        from custody import provenance
        self.patch(mock.patch.object(provenance, "validate_dataset_manifest", side_effect=lambda x, **_: x))
        self.patch(mock.patch.object(provenance, "verify_dataset_files"))
        self.patch(mock.patch.object(jobs, "host_sample", return_value={"available_disk_bytes": 100*jobs.GiB}))
        dispatch = self.patch(mock.patch.object(jobs, "run", side_effect=AssertionError("No process expected")))
        state = self.root / "state"
        registered = backend.RecoveredAloraBackend().register(
            state, result["deployment"]["path"], result["deployment"]["sha256"])
        dispatch.assert_not_called()
        return state, registered


class ImportTests(Fixture):
    def test_frozen_successor_preserves_donor_and_workflow_contract(self):
        before = {p: p.read_bytes() for p in self.donor.rglob("*.py")}
        result = self.prepare()
        self.assertFalse(result["gpu_qualified"])
        self.assertFalse(result["registered"])
        spec = backend.verify_deployment(**{"path": result["deployment"]["path"],
                                            "sha256": result["deployment"]["sha256"]})
        self.assertEqual(spec["recovered_backend"]["execution_mode"], "rtx-only")
        recipe = backend.document(backend.pin(spec["recovered_backend"]["effective_recipe"]))
        self.assertEqual(recipe["schema"], "alora-gpu-pilot-request-v1")
        self.assertNotIn("deployment", recipe)
        self.assertEqual(recipe["config"], spec["config"])
        self.assertEqual(spec["request_sha256"], spec["recovered_backend"]["effective_recipe"]["sha256"])
        self.assertEqual(before, {p: p.read_bytes() for p in before})
        repaired = (self.root / "bundle/trainer/launch_round2.py").read_text()
        self.assertIn("lock = acquire_shared_lock()", repaired)
        self.assertIn("guard()\n    torch.cuda.init()", repaired)
        self.assertIn("load_admitted_checkpoint(receipt)", repaired)
        self.assertNotIn("old_publisher.load", repaired)
        workflow = backend.document(backend.pin(result["workflow"]))
        self.assertIn(str(self.root / "history"), workflow["read_only_roots"])
        self.assertEqual(workflow["worker_protocol"], "checkpoint-yield-v1")
        self.assertEqual(len({v["path"] for v in workflow["inputs"]}), len(workflow["inputs"]))
        ast.parse((self.root / "bundle/worker").read_text())

    def test_missing_full_hash_proof_preserves_candidate_but_blocks_admission(self):
        self.req["model_content_proof"] = None
        self.update_request()
        result = self.prepare()
        self.assertEqual(result["missing"], ["independent-full-model-content-proof"])
        with self.assertRaisesRegex(ValueError, "full-model proof"):
            backend.verify_deployment(result["deployment"]["path"], result["deployment"]["sha256"])

    def test_source_or_recipe_revision_requires_new_independent_review(self):
        self.req["source_files"]["trainer/launch_round2.py"] = "0"*64
        self.update_request()
        with self.assertRaisesRegex(ValueError, "critical donor"):
            self.prepare()
        self.assertFalse((self.root / "bundle").exists())

    def test_interrupted_bundle_has_no_completion_marker_and_is_not_reused(self):
        real = backend.write_new
        def fail_worker(path, *args, **kwargs):
            if Path(path).name == "worker":
                raise OSError("fixture disk interruption")
            return real(path, *args, **kwargs)
        with mock.patch.object(backend, "write_new", side_effect=fail_worker):
            with self.assertRaisesRegex(OSError, "disk interruption"):
                self.prepare()
        self.assertFalse((self.root / "bundle/import.json").exists())
        with self.assertRaises(FileExistsError):
            self.prepare()

    def test_shared_lock_replacement_and_parent_symlink_are_refused(self):
        self.req["global_lock"]["path"] = str(self.root / "different.lock")
        self.update_request()
        with self.assertRaisesRegex(ValueError, "original shared lock"):
            self.prepare()
        linked = self.root / "linked"
        linked.symlink_to(self.donor, target_is_directory=True)
        with self.assertRaises(OSError):
            backend.read_regular(linked / "trainer/launch_round2.py")

    def test_runtime_distribution_changes_prevent_import(self):
        self.inventory["packages"] = {**self.inventory["packages"], "torch": "unqualified"}
        with self.assertRaisesRegex(ValueError, "versions differ"):
            self.prepare()
        self.assertFalse((self.root / "bundle").exists())

    def test_model_file_change_invalidates_prior_full_content_proof(self):
        proof = self.req["model_content_proof"]
        p = Path(self.attestation["shards"][0]["path"])
        p.write_bytes(b"replaced fixture bytes")
        with self.assertRaisesRegex(ValueError, "file instance changed"):
            backend.verify_content_proof(self.req["original_identity"], proof)

    def test_proof_cannot_cover_only_two_shards_or_different_content(self):
        proof = backend.document(backend.pin(self.req["model_content_proof"]))
        proof["files"].pop()
        ref = write(self.root / "incomplete-proof.json", proof)
        with self.assertRaisesRegex(ValueError, "Incomplete"):
            backend.verify_content_proof(self.req["original_identity"], ref)
        proof = backend.document(backend.pin(self.req["model_content_proof"]))
        proof["files"][0]["sha256"] = "f"*64
        ref = write(self.root / "incorrect-proof.json", proof)
        with self.assertRaisesRegex(ValueError, "full hash differs"):
            backend.verify_content_proof(self.req["original_identity"], ref)

    def test_portable_alias_keeps_live_stat_and_all_other_identity_fields_exact(self):
        admitted = backend.verify_content_proof(self.req["original_identity"], self.req["model_content_proof"])
        actual = copy.deepcopy(self.attestation)
        for item, proof in zip(actual["shards"], admitted["proof"]["files"]):
            item["stat"] = proof["stat_after"]
        original_actual = copy.deepcopy(actual)
        with self.assertRaisesRegex(ValueError, "No independently"):
            backend.portable_source_identity(actual)
        token = backend.PORTABILITY.set(admitted)
        try:
            self.assertEqual(backend.portable_source_identity(actual), admitted["historical_identity"])
            self.assertEqual(actual, original_actual)
            actual["shards"][0]["stat"] = {**actual["shards"][0]["stat"], "inode": 0}
            with self.assertRaisesRegex(ValueError, "shard instance"):
                backend.portable_source_identity(actual)
            actual = copy.deepcopy(original_actual)
            actual["kind"] = "different-structure"
            with self.assertRaisesRegex(ValueError, "structural metadata"):
                backend.portable_source_identity(actual)
        finally:
            backend.PORTABILITY.reset(token)

    def test_registration_reuses_real_owner_and_never_starts_worker(self):
        result = self.prepare()
        state, registered = self.register_fixture(result)
        self.assertEqual(registered["registered"], "fixture-import")
        self.assertTrue((state / "training/workflows/fixture-import.json").is_file())

    def test_real_dataset_validator_rejects_the_protocol_fixture(self):
        result = self.prepare()
        with self.assertRaisesRegex(ValueError, "purpose|real_training|manifest"):
            backend.RecoveredAloraBackend().register(
                self.root / "state", result["deployment"]["path"], result["deployment"]["sha256"])

    def test_cycle_uses_existing_owner_and_independent_gates(self):
        result = self.prepare()
        state, _ = self.register_fixture(result)
        plan = {"schema": "dulche-training-cycle-v1", "id": "fixture-cycle",
                "objective": "CPU protocol only", "mentor": "fixture-mentor",
                "workflow": "fixture-import", "models": ["fixture-mentor"],
                "required_checks": ["independent-behavior"], "validation_id": "validation",
                "heldout_id": "independent-heldout", "target_cycles": 2, "max_cycles": 2,
                "deadline": dt.datetime.fromtimestamp(time.time()+3600, dt.UTC).isoformat()}
        ref = write(self.root / "plan.json", plan)
        created = backend.RecoveredAloraBackend().create_cycle(
            state, result["deployment"]["path"], result["deployment"]["sha256"],
            ref["path"], ref["sha256"])
        self.assertEqual(created["phase"], "baseline")
        self.assertTrue((state / "training/cycles/fixture-cycle/cycle.json").is_file())

    def test_changed_source_is_rejected_before_bootstrap_import(self):
        result = self.prepare()
        spec_path = Path(result["deployment"]["path"])
        spec_path.chmod(0o600)
        spec = backend.document(spec_path.read_bytes())
        # This fixture bootstrap uses the host Python, never the recovered runtime.
        spec["deployment"]["venv_root"] = str(Path(sys.prefix).resolve())
        write(spec_path, spec)
        source = self.root / "bundle/bridge/alora_backend_worker.py"
        source.chmod(0o600)
        marker = self.root / "unsafe-import-marker"
        source.write_text("from pathlib import Path\nPath(" + repr(str(marker)) + ").touch()\n")
        run = subprocess.run([sys.executable, "-I", "-B", str(self.root / "bundle/worker"),
                              "--spec", str(spec_path), "--spec-sha256", backend.digest(spec_path.read_bytes())],
                             capture_output=True, text=True, timeout=5)
        self.assertNotEqual(run.returncode, 0)
        self.assertIn("changed before import", run.stderr)
        self.assertFalse(marker.exists())


class Interrupted(RuntimeError):
    pass


class WorkerTests(Fixture):
    def setup_worker(self, *, resume=0, action="run"):
        result = self.prepare()
        spec = backend.document(backend.pin(result["deployment"]))
        jid = "a"*32
        job_dir = self.root / "jobs" / jid
        output = job_dir / "output"
        (output / "checkpoints").mkdir(parents=True)
        write(job_dir / "status.json", {"absolute_deadline": time.time()+60})
        self.control_path = job_dir / "control.json"
        write(self.control_path, {"job": jid, "action": action, "permit_until_monotonic": time.monotonic()+60})
        self.patch(mock.patch.dict(os.environ, {"DULCHE_TRAIN_JOB": jid, "DULCHE_TRAIN_OUTPUT": str(output),
                                               "DULCHE_TRAIN_CONTROL": str(self.control_path)}))
        resume_pin = None
        if resume:
            payload = b"software resume fixture"
            resume_pin = write(self.root / "cas" / backend.digest(payload), payload)
        job = SimpleNamespace(job_id=jid, output=output, control_path=self.control_path,
                              completed_steps=resume, resume_path=Path(resume_pin["path"]) if resume_pin else None,
                              resume_sha256=resume_pin["sha256"] if resume_pin else None,
                              resume_size=len(payload) if resume_pin else None, workflow_sha256=result["workflow"]["sha256"])
        self.calls = []
        donor = SimpleNamespace(STOP=False, STATE={"phase": "starting", "checkpoint": None},
                                guard=lambda **kw: self.calls.append(("guard", kw["allow_stopping"])))
        def status(**values):
            donor.STATE.update(values)
        donor.status = status
        control = TrainingControl()
        bridge = worker.DonorControl(spec, job, donor, control, CheckpointRequired, Interrupted)
        self.donor, self.bridge, self.control, self.job = donor, bridge, control, job
        def main():
            lock = donor.acquire_shared_lock()
            self.assertFalse(lock.closed)
            donor.status(checkpoint=bridge.seed_record, steps=bridge.seed_record["steps"])
            for step in range(bridge.seed_record["steps"]+1, bridge.origin+bridge.target+1):
                donor.guard()
                ref = write(donor.ROOT / "custody" / ("step-" + str(step)), b"software checkpoint " + str(step).encode())
                donor.status(checkpoint={**ref, "steps": step}, steps=step, phase="training")
                if donor.STOP:
                    break
            donor.status(phase="paused")
            return 0
        donor.main = main
        return bridge

    def test_new_updates_only_and_checkpoint_completion(self):
        bridge = self.setup_worker()
        result = bridge.run()
        self.assertEqual((result["phase"], result["steps"], result["baseline_updates"]), ("completed", 2, 466))
        progress = backend.document((self.job.output / "progress.json").read_bytes())
        self.assertEqual(progress["checkpoint"]["steps"], 2)
        self.assertEqual(progress["checkpoint"]["sha256"],
                         backend.digest((self.job.output / "checkpoints" / progress["checkpoint"]["path"]).read_bytes()))
        self.assertTrue(bridge.lock.closed)
        self.assertIn(("guard", False), self.calls)

    def test_supervisor_resume_continues_from_relative_counter(self):
        bridge = self.setup_worker(resume=1)
        result = bridge.run()
        self.assertEqual(result["steps"], 2)
        self.assertEqual(bridge.seed_record["steps"], 467)
        self.assertEqual(result["phase"], "completed")

    def test_cancel_before_donor_preserves_seed_and_runs_no_compute(self):
        bridge = self.setup_worker(action="checkpoint-and-exit")
        self.donor.main = mock.Mock(side_effect=AssertionError("Donor must not run"))
        result = bridge.run()
        self.assertEqual((result["phase"], result["steps"]), ("paused", 0))
        self.donor.main.assert_not_called()
        self.assertEqual(self.calls, [])
        self.assertEqual(result["checkpoint"]["sha256"], bridge.seed["sha256"])

    def test_expired_permit_waits_then_obeys_stop(self):
        bridge = self.setup_worker()
        write(self.control_path, {"job": self.job.job_id, "action": "run", "permit_until_monotonic": 0})
        def stop(_):
            write(self.control_path, {"job": self.job.job_id, "action": "stop"})
        with mock.patch("training_worker_client.time.sleep", side_effect=stop):
            result = bridge.run()
        self.assertEqual(result["phase"], "paused")
        self.assertEqual(self.calls, [])

    def test_runtime_error_is_not_reported_as_completed_or_paused(self):
        bridge = self.setup_worker()
        self.donor.main = mock.Mock(side_effect=RuntimeError("fixture compiler failure"))
        with self.assertRaisesRegex(RuntimeError, "compiler failure"):
            bridge.run()
        self.assertEqual(self.control.record["phase"], "running")
        self.assertEqual(self.control.record["steps"], 0)

    def test_existing_global_owner_blocks_without_competing_training(self):
        bridge = self.setup_worker()
        held = worker.open_shared_lock(bridge.meta["global_lock"])
        try:
            with self.assertRaises(BlockingIOError):
                bridge.run()
            self.assertEqual(self.control.record["steps"], 0)
            self.assertNotEqual(self.control.record["phase"], "completed")
        finally:
            held.close()

    def test_checkpoint_escape_and_counter_inflation_are_refused(self):
        bridge = self.setup_worker()
        bridge.control.ready(0)
        ref = write(self.root / "outside", b"fixture")
        with self.assertRaisesRegex(ValueError, "outside"):
            bridge.checkpoint({**ref, "steps": 467})
        with self.assertRaisesRegex(ValueError, "counter"):
            bridge.checkpoint({**bridge.seed, "steps": 999})
        with self.assertRaisesRegex(ValueError, "Seed bytes"):
            bridge.checkpoint({**bridge.seed, "steps": 467})
        self.assertEqual(bridge.control.record["steps"], 0)

    def test_drain_retains_original_hardware_guard_without_compute_permit(self):
        bridge = self.setup_worker(action="stop")
        bridge.guard(allow_stopping=True)
        self.assertEqual(self.calls, [("guard", True)])
        with self.assertRaises(Interrupted):
            bridge.guard()

    def test_shared_lock_replacement_after_preparation_is_refused(self):
        bridge = self.setup_worker()
        path = Path(bridge.meta["global_lock"]["path"])
        path.unlink()
        path.write_bytes(b"")
        with self.assertRaisesRegex(ValueError, "global training lock differs"):
            worker.open_shared_lock(bridge.meta["global_lock"])

    def test_native_resume_decode_uses_real_custody_and_checks_absolute_counters(self):
        bridge = self.setup_worker(resume=1)
        import training_jobs as jobs
        jobs.custody_path()
        from custody import snapshot
        bridge.root.mkdir()
        data = {"purpose": "real_training", "failed": False, "updates": 467, "cursor": 467}
        with mock.patch.object(snapshot, "load_snapshot", return_value=data) as decoder:
            decoded = bridge.load_admitted_checkpoint(bridge.seed_record)
            self.assertEqual(decoded["updates"], 467)
            self.assertTrue(list((bridge.root / "seed-custody/runs").iterdir()))
            self.assertEqual(decoder.call_count, 1)
        data["cursor"] = 1
        with mock.patch.object(snapshot, "load_snapshot", return_value=data):
            with self.assertRaisesRegex(ValueError, "counters"):
                bridge.load_admitted_checkpoint(bridge.seed_record)
        with self.assertRaisesRegex(ValueError, "Unadmitted"):
            bridge.load_admitted_checkpoint({**bridge.seed_record, "steps": 999})

    def test_stop_after_one_update_retains_exact_resume_checkpoint(self):
        bridge = self.setup_worker()
        original_status = self.donor.status
        def status(**values):
            original_status(**values)
            if values.get("steps") == 467:
                write(self.control_path, {"job": self.job.job_id, "action": "stop"})
        bridge.original_status = status
        result = bridge.run()
        self.assertEqual((result["phase"], result["steps"]), ("paused", 1))
        self.assertEqual(result["checkpoint"]["steps"], 1)
        self.assertTrue(bridge.lock.closed)



class DescriptorIsolationTests(unittest.TestCase):
    @unittest.skipUnless(sys.platform == "linux", "Real Landlock isolation is Linux-only")
    def test_bootstrap_and_bridge_traverse_only_without_ancestor_read_rights(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            allowed, denied, output = root / "allowed", root / "denied", root / "output"
            allowed.mkdir()
            output.mkdir()
            (allowed / "input").write_bytes(b"admitted")
            denied.write_bytes(b"unadmitted")
            (root / "alias").symlink_to(allowed, target_is_directory=True)
            (allowed / "alias").symlink_to(allowed / "input")
            child = r'''import errno
import os
from pathlib import Path
import sys
import alora_backend as backend
from training_worker_exec import restrict_files
root = Path(sys.argv[1])
allowed, output = root / "allowed/input", root / "output"
namespace = {"__name__": "custody_test"}
exec(compile(backend.launcher_source(sys.executable), "<frozen-bootstrap>", "exec"), namespace)
try:
    restrict_files(["/usr", "/lib", "/lib64", "/etc", str(allowed)], output, ["/dev/null"])
except OSError as exc:
    if exc.errno in (errno.ENOSYS, errno.EOPNOTSUPP, errno.EPERM):
        print("Landlock unavailable: " + str(exc))
        raise SystemExit(77)
    raise
except RuntimeError as exc:
    if "ABI 5" in str(exc) or "x86-64 Linux" in str(exc):
        print(str(exc))
        raise SystemExit(77)
    raise
for read in (backend.read_regular, namespace["read"]):
    assert read(allowed, 64) == b"admitted"
    for forbidden in (root / "denied", root / "alias/input", root / "allowed/alias"):
        try:
            read(forbidden, 64)
        except OSError:
            pass
        else:
            raise AssertionError("Unadmitted or symlinked read succeeded")
try:
    os.listdir(root)
except PermissionError:
    pass
else:
    raise AssertionError("Ancestor directory became readable")
backend.write_new(output / "checkpoint", b"durable")
backend.make_directory(output / "nested")
assert backend.read_regular(output / "checkpoint") == b"durable"
print("bounded reads, denied ancestors, symlink refusal and fsynced output verified")
'''
            result = subprocess.run([sys.executable, "-B", "-c", child, str(root)],
                                    cwd=Path(backend.__file__).parent,
                                    capture_output=True, text=True, timeout=15)
            if result.returncode == 77:
                self.skipTest(result.stdout.strip())
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            self.assertEqual((output / "checkpoint").read_bytes(), b"durable")
            self.assertTrue((output / "nested").is_dir())


if __name__ == "__main__":
    unittest.main()
