"""Run a frozen recovered ALORA donor inside its existing admitted worker.

No process launch, service management, GPU discovery or fallback environment is
implemented here. TrainingJobs grants permits and owns interruption/retry. The
adapter retains the donor's hardware guards, native snapshot validation and
optimizer migration; progress counts only new updates beyond the imported seed.
"""
from __future__ import annotations

import argparse
import fcntl
import importlib.metadata
import importlib.util
import io
import math
import os
from pathlib import Path
import platform
import stat
import sys
import time

import alora_backend as backend


def import_file(name, source_pin):
    """Execute only the verified source bytes, never a cached or reopened file."""
    path = Path(source_pin["path"])
    raw = backend.pin(source_pin)
    spec = importlib.util.spec_from_file_location(name, path)
    backend.require(spec is not None and spec.loader is not None, "Cannot import frozen worker module")
    module = importlib.util.module_from_spec(spec)
    absent = object()
    previous = sys.modules.get(name, absent)
    sys.modules[name] = module
    try:
        exec(compile(raw, str(path), "exec", dont_inherit=True), module.__dict__)
    except BaseException:
        if previous is absent:
            sys.modules.pop(name, None)
        else:
            sys.modules[name] = previous
        raise
    return module


def import_donor(spec, root):
    path = str(root / "trainer/launch_round2.py")
    matches = [pin for pin in spec["deployment"]["sources"] if pin["path"] == path]
    backend.require(len(matches) == 1, "Recovered donor must have one exact source pin")
    return import_file("_dulche_recovered_alora_donor", matches[0])


def open_shared_lock(reference):
    """Acquire the original existing lock; never create a competing lock file."""
    path = Path(reference["path"])
    parent = backend.directory(path.parent)
    try:
        fd = os.open(path.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC,
                     dir_fd=parent)
        try:
            before = os.fstat(fd)
            backend.require(stat.S_ISREG(before.st_mode) and before.st_size == 0 and
                            backend.file_stat(before) == reference["stat"],
                            "Original global training lock differs")
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            after = os.stat(path.name, dir_fd=parent, follow_symlinks=False)
            backend.require(backend.file_stat(after) == reference["stat"],
                            "Global lock was replaced during acquisition")
        except BaseException:
            os.close(fd)
            raise
    finally:
        os.close(parent)
    return os.fdopen(fd, "rb")


class DonorControl:
    """Translate native checkpoint publications to the existing worker protocol."""

    def __init__(self, spec, job, donor, control, checkpoint_required, interrupted):
        self.spec, self.job, self.donor, self.control = spec, job, donor, control
        self.checkpoint_required, self.interrupted = checkpoint_required, interrupted
        self.meta = spec["recovered_backend"]
        self.origin = self.meta["checkpoint"]["steps"]
        self.target = spec["settings"]["target_updates"]
        backend.require(type(self.origin) is int and self.origin > 0 and
                        type(self.target) is int and 1 <= self.target <= 128 and
                        type(job.completed_steps) is int and 0 <= job.completed_steps <= self.target,
                        "Invalid imported baseline or bounded additional-update count")
        self.output = job.output
        self.root = self.output / "donor"
        self.maximum = spec["limits"]["max_checkpoint_bytes"]
        backend.require(type(self.maximum) is int and 1 <= self.maximum <= backend.MAX_FILE,
                        "Unsupported native checkpoint byte allowance")
        if job.resume_path is None:
            backend.require(job.completed_steps == 0, "Resume counter lacks a checkpoint")
            self.seed = {k: self.meta["checkpoint"][k] for k in ("path", "sha256")}
        else:
            backend.require(job.resume_path.name == job.resume_sha256 and
                            type(job.resume_size) is int and 1 <= job.resume_size <= self.maximum,
                            "Supervisor resume is not a bounded content-addressed checkpoint")
            self.seed = {"path": str(job.resume_path), "sha256": job.resume_sha256}
        self.seed_raw = backend.pin(self.seed, self.maximum)
        backend.require(bool(self.seed_raw) and (job.resume_path is None or
                        len(self.seed_raw) == job.resume_size), "Native seed size differs")
        self.seed_record = {**self.seed, "steps": self.origin + job.completed_steps}
        self.last = None
        self.stop_reason = None
        self.original_guard, self.original_status = donor.guard, donor.status
        self.lock = None

    def acquire_shared_lock(self):
        backend.require(self.lock is None, "Shared lock already acquired by this adapter")
        self.lock = open_shared_lock(self.meta["global_lock"])
        return self.lock

    def guard(self, *, allow_stopping=False):
        # Donor snapshot draining may copy already computed state after a stop.
        # The original physical/thermal/memory guard is still called in that mode.
        if not allow_stopping:
            try:
                self.control.wait_for_compute()
            except self.checkpoint_required as exc:
                self.donor.STOP = True
                self.stop_reason = str(exc)
                raise self.interrupted(str(exc)) from exc
        return self.original_guard(allow_stopping=allow_stopping)

    def receipt_candidates(self):
        return [(self.root / "admitted-seed.json", dict(self.seed_record))]

    def load_admitted_checkpoint(self, receipt):
        backend.require(receipt == self.seed_record, "Unadmitted native checkpoint discovery")
        # Decode only the data-only native snapshot using the original custody
        # implementation, after permit admission; never pickle or torch.load.
        self.guard()
        from custody import ArtifactStore
        from custody.snapshot import load_snapshot
        store = ArtifactStore(self.root / "seed-custody")
        plan = {"purpose": "real_training", "job": self.job.job_id,
                "workflow_sha256": self.job.workflow_sha256, "source": self.seed}
        run = store.create_run("Import the admitted native ALORA checkpoint", plan)
        attempt = store.begin_attempt(run, plan)
        reference = store.publish(attempt, "admitted-native.snapshot", "segment_checkpoint",
                                  io.BytesIO(self.seed_raw), max_bytes=self.maximum)
        backend.require(reference.sha256 == self.seed["sha256"] and
                        reference.size_bytes == len(self.seed_raw), "Custody import changed seed bytes")
        snapshot = load_snapshot(store, reference, max_bytes=self.maximum)
        expected = self.seed_record["steps"]
        backend.require(snapshot.get("failed") is False and snapshot.get("purpose") == "real_training" and
                        type(snapshot.get("updates")) is int and snapshot["updates"] == expected and
                        type(snapshot.get("cursor")) is int and snapshot["cursor"] == expected,
                        "Native checkpoint counters or success state differ")
        return snapshot

    def checkpoint(self, receipt):
        backend.fields(receipt, ("path", "sha256", "steps"))
        steps = receipt["steps"]
        backend.require(type(steps) is int and
                        self.origin + self.control.record["steps"] <= steps <= self.origin + self.target,
                        "Donor checkpoint counter differs from the supervised objective")
        pin = {k: receipt[k] for k in ("path", "sha256")}
        path = Path(pin["path"])
        backend.require(pin == self.seed or self.root / "custody" in path.parents,
                        "Donor checkpoint lies outside this attempt's custody")
        if pin == self.seed:
            backend.require(steps == self.seed_record["steps"], "Seed bytes cannot claim new updates")
        raw = backend.pin(pin, self.maximum)
        backend.require(bool(raw), "Empty native checkpoint")
        relative_steps = steps - self.origin
        name = str(relative_steps).zfill(9) + "-" + pin["sha256"] + ".snapshot"
        destination = self.output / "checkpoints" / name
        try:
            backend.write_new(destination, raw, 0o400)
        except FileExistsError:
            backend.require(backend.read_regular(destination, self.maximum) == raw,
                            "Published checkpoint name collides with different bytes")
        if relative_steps > self.control.record["steps"]:
            self.control.progress(relative_steps)
        # Durably publish a checkpoint even for a newly migrated snapshot at the
        # same optimizer count. The owner binds the final exact bytes for resume.
        self.control.publish_checkpoint(name)
        self.last = dict(receipt)
        if relative_steps >= self.target:
            self.donor.STOP = True
            self.stop_reason = "Requested additional updates completed"

    def status(self, **values):
        self.original_status(**values)
        checkpoint = self.donor.STATE.get("checkpoint")
        if checkpoint is not None and checkpoint != self.last:
            self.checkpoint(checkpoint)

    def run(self):
        backend.make_directory(self.root)
        backend.write_new(self.root / "admitted-seed.json", backend.canonical(self.seed_record))
        backend.write_new(self.root / "v100-disabled.json", backend.canonical({
            "reason": "Explicit recovered RTX-only workflow; no V100 guest grant or bridge qualification",
            "capability_reduced": True, "gpu_qualified": False}))
        self.donor.ROOT = self.root
        self.donor.SPEC = Path(self.meta["effective_recipe"]["path"])
        self.donor.SPEC_SHA = self.meta["effective_recipe"]["sha256"]
        status = backend.document(backend.read_regular(self.job.control_path.parent / "status.json"))
        cutoff = status.get("absolute_deadline")
        now = time.time()
        wall = self.spec["limits"]["wall_seconds"]
        backend.require(type(wall) in (float, int) and math.isfinite(wall) and wall > 0,
                        "Invalid admitted wall limit")
        if cutoff is not None:
            backend.require(type(cutoff) in (float, int) and math.isfinite(cutoff) and cutoff > now,
                            "Objective deadline expired before execution")
        self.donor.DEADLINE = min(now + wall, cutoff if cutoff is not None else now + wall)
        self.donor.STATE["deadline"] = self.donor.DEADLINE
        self.donor.guard = self.guard
        self.donor.status = self.status
        self.donor.receipt_candidates = self.receipt_candidates
        self.donor.load_admitted_checkpoint = self.load_admitted_checkpoint
        self.donor.acquire_shared_lock = self.acquire_shared_lock
        self.control.ready(self.job.completed_steps)
        self.checkpoint(self.seed_record)
        try:
            self.guard()  # No donor import-time Torch/CUDA initialization exists.
            result = self.donor.main()
            backend.require(result == 0, "Recovered donor reported an unsuccessful exit")
        except self.interrupted as exc:
            # Pre-model cancellation already has a pinned native seed. In-model
            # interruption is handled by the donor's existing checkpoint drain.
            self.stop_reason = str(exc)
        finally:
            if self.lock is not None:
                self.lock.close()
        completed = self.control.record["steps"] >= self.target
        backend.require(self.donor.STATE.get("phase") != "failed", "Recovered donor failed")
        self.control.finish("completed" if completed else "paused")
        return {"phase": self.control.record["phase"], "steps": self.control.record["steps"],
                "baseline_updates": self.origin, "stop_reason": self.stop_reason,
                "checkpoint": self.control.record["checkpoint"]}


def configure_caches(output):
    # Preserve the recovered environment and native kernels, with writes confined
    # to the already-authorized attempt. No package installation or downloads.
    cache = output / "cache"
    backend.make_directory(cache)
    for name in ("torch", "triton", "cuda", "huggingface"):
        backend.make_directory(cache / name)
    os.environ.update(USE_HUB_KERNELS="NO", NVIDIA_TF32_OVERRIDE="0",
                      OMP_NUM_THREADS="2", MKL_NUM_THREADS="2", TORCH_HOME=str(cache / "torch"), TORCH_EXTENSIONS_DIR=str(cache / "torch"),
                      TRITON_CACHE_DIR=str(cache / "triton"), CUDA_CACHE_PATH=str(cache / "cuda"),
                      HF_HOME=str(cache / "huggingface"), HF_HUB_OFFLINE="1",
                      TRANSFORMERS_OFFLINE="1", PYTHONDONTWRITEBYTECODE="1")
    sys.dont_write_bytecode = True


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--spec", required=True, type=Path)
    parser.add_argument("--spec-sha256", required=True)
    args = parser.parse_args(argv)
    spec = backend.verify_deployment(args.spec, args.spec_sha256, runtime=False)
    meta = spec["recovered_backend"]
    observed = {d.metadata["Name"]: d.version for d in importlib.metadata.distributions()}
    backend.require(platform.python_version() == "3.12.3" and
                    Path(sys.prefix).resolve() == Path(spec["deployment"]["venv_root"]) and
                    backend.normalized_distributions(observed) ==
                    backend.normalized_distributions(backend.document(backend.pin(meta["distribution_lock"]))),
                    "Active worker runtime differs from the exact recovered environment")
    root = Path(spec["deployment"]["root"])
    sys.path.insert(0, str(root / "trainer/source"))
    sys.path.insert(0, str(root / "trainer"))
    from alora.runner import admit_gpu_job, _control_client
    from alora.gpu_workflow import validate_gpu_request
    job = admit_gpu_job(spec, {"path": str(args.spec), "sha256": args.spec_sha256})
    configure_caches(job.output)
    effective = backend.document(backend.pin(meta["effective_recipe"]))
    validate_gpu_request(effective)
    control_module = _control_client(spec["control_client"])
    control = control_module.TrainingControl()
    proof = backend.verify_content_proof(meta["original_identity_source"], meta["model_content_proof"])
    backend.write_new(job.output / "model-identity-mapping.json", backend.canonical({
        "schema": "dulche-alora-content-identity-mapping-v1",
        "historical_identity": proof["historical_identity"],
        "proof_sha256": proof["proof_sha256"], "per_read_file_instance_checks_retained": True,
        "gpu_qualified": False}))
    token = backend.PORTABILITY.set(proof)
    try:
        donor = import_donor(spec, root)
        from alora.session import ComputeInterrupted
        bridge = DonorControl(spec, job, donor, control,
                              control_module.CheckpointRequired, ComputeInterrupted)
        bridge.run()
    finally:
        backend.PORTABILITY.reset(token)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
