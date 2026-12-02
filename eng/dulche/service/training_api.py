"""Local Train management facade over the existing durable job/cycle owners.

This accepts pinned, independently prepared workflows and evaluation receipts.
It does not create training data, infer an ALORA environment, or qualify a GPU.
Mutations require an idempotency key; a lost dispatch acknowledgement is retained
without replaying a potentially started worker. Cancellation is cooperative
checkpoint-and-stop, never an assertion that a process has already exited.
"""
from __future__ import annotations

from contextlib import contextmanager
import fcntl
import hashlib
import json
import math
import os
from pathlib import Path
import re
import stat
import subprocess
import threading
import time
import uuid

from state import Fault
import training_cycle as cycles
import training_jobs as jobs

MAX_INPUT = 1024 * 1024
MAX_LOG = 64 * 1024
KEY = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}\Z")
ATTEMPT = re.compile(r"[0-9a-f]{32}\Z")
LOGS = {"worker": "output/worker.log", "resources": "resources.jsonl"}


def _fields(value, required=(), optional=()):
    if (type(value) is not dict
            or not set(required) <= value.keys() <= set(required) | set(optional)):
        raise Fault(400, "Request has missing or unrecognised fields")
    return value


def _identifier(value, *, attempt=False):
    rule = ATTEMPT if attempt else jobs.ID
    if not isinstance(value, str) or not rule.fullmatch(value):
        raise Fault(400, "Invalid training " + ("attempt" if attempt else "workflow/cycle") + " ID")
    return value


def _sha(value):
    if not isinstance(value, str) or not jobs.DIGEST.fullmatch(value):
        raise Fault(400, "An exact lowercase SHA-256 digest is required")
    return value


def _json(raw):
    def pairs(items):
        value = {}
        for key, item in items:
            if key in value:
                raise ValueError("Duplicate JSON key")
            value[key] = item
        return value

    def constant(_):
        raise ValueError("Nonfinite JSON number")

    def number(text):
        value = float(text)
        if not math.isfinite(value):
            raise ValueError("Nonfinite JSON number")
        return value

    value = json.loads(raw, object_pairs_hook=pairs, parse_constant=constant,
                       parse_float=number)
    if not isinstance(value, dict):
        raise ValueError("Expected a JSON object")
    return value


def _read_regular(path, limit=MAX_INPUT):
    """Read one bounded regular document; never wait on a FIFO or follow a link."""
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_CLOEXEC | os.O_NONBLOCK)
    return _read_regular_fd(fd, limit)


def _read_regular_fd(fd, limit=MAX_INPUT):
    with os.fdopen(fd, "rb") as stream:
        before = os.fstat(stream.fileno())
        if not stat.S_ISREG(before.st_mode) or before.st_size > limit:
            raise ValueError("Training document is not a bounded regular file")
        raw = stream.read(limit + 1)
        after = os.fstat(stream.fileno())
    if (len(raw) > limit or (before.st_dev, before.st_ino, before.st_size, before.st_mtime_ns)
            != (after.st_dev, after.st_ino, after.st_size, after.st_mtime_ns)):
        raise ValueError("Training document changed while being read")
    return raw


def _write_private(directory, name, raw, *, replace):
    """Publish bytes relative to an already verified directory descriptor."""
    temporary = ".write-" + uuid.uuid4().hex
    fd = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW,
                 0o600, dir_fd=directory)
    try:
        with os.fdopen(fd, "wb") as stream:
            stream.write(raw)
            stream.flush()
            os.fsync(stream.fileno())
        if replace:
            os.replace(temporary, name, src_dir_fd=directory, dst_dir_fd=directory)
        else:
            os.link(temporary, name, src_dir_fd=directory, dst_dir_fd=directory,
                    follow_symlinks=False)
    finally:
        try:
            os.unlink(temporary, dir_fd=directory)
        except FileNotFoundError:
            pass
    os.fsync(directory)


def _query_int(query, key, default, maximum):
    value = query.get(key, [default])
    value = value[0] if isinstance(value, list) and len(value) == 1 else value
    if isinstance(value, bool) or not re.fullmatch(r"[0-9]+", str(value)):
        raise Fault(400, "Invalid " + key)
    result = int(value)
    if not 0 <= result <= maximum:
        raise Fault(400, key + " exceeds its bound")
    return result


class TrainingApi:
    def __init__(self, state, *, trainer=None, cycle_factory=None, scheduler=None, clock=time.time):
        self.state = Path(getattr(state, "directory", state)).resolve()
        self.training = self.state / "training"
        self.root = self.training / "api"
        self.trainer = trainer or jobs.TrainingJobs(self.state)
        self.cycle_factory = cycle_factory or (
            lambda cid: cycles.Cycle(self.state, cid, trainer=self.trainer)
        )
        self.clock = clock
        self.lock = threading.RLock()
        from training_preparation import TrainingPreparation
        self.preparation = TrainingPreparation(self, scheduler, clock=clock) if scheduler is not None else None
        from training_admission import TrainingAdmission
        self.admission = TrainingAdmission(self, self.preparation) if self.preparation is not None else None
        from training_conversion import TrainingConversion
        self.conversion = TrainingConversion(self, self.preparation, scheduler) if scheduler is not None else None
        if scheduler is not None:
            scheduler.training_recipe_resolver = self.conversion.resolve_recipe
        from training_mentor_review import TrainingMentorReview
        self.mentor_review = TrainingMentorReview(self, scheduler) if scheduler is not None else None
        from training_data_review import TrainingDataReview
        self.data_review = TrainingDataReview(self, scheduler) if scheduler is not None else None

    def tick(self):
        # Resource waiting belongs to the durable training supervisor, including
        # deployments without the optional objective-preparation scheduler.
        self.trainer.advance_admissions()
        if self.mentor_review is not None:
            self.mentor_review.tick()
        if self.preparation is not None:
            self.preparation.tick()
            self.admission.tick()

    @contextmanager
    def _private_directory(self, relative, *, create=False):
        path = Path(relative)
        if path.is_absolute() or ".." in path.parts:
            raise Fault(409, "Invalid training state directory")
        directory = os.open(self.state, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        try:
            for part in path.parts:
                if create:
                    try:
                        os.mkdir(part, mode=0o700, dir_fd=directory)
                        os.fsync(directory)
                    except FileExistsError:
                        pass
                child = os.open(part, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW,
                                dir_fd=directory)
                os.close(directory)
                directory = child
                if os.fstat(directory).st_uid != os.getuid():
                    raise Fault(409, "Training API state is not privately owned")
            yield directory
        finally:
            os.close(directory)

    @contextmanager
    def _locked(self):
        # Separate from the controller/state lock: hashing and systemd admission
        # must not stall inference state updates. flock also covers other daemons.
        with self.lock, self._private_directory(Path("training/api"), create=True) as directory:
            fd = os.open("dispatch.lock", os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW | os.O_CLOEXEC,
                         0o600, dir_fd=directory)
            with os.fdopen(fd, "a+") as stream:
                if not stat.S_ISREG(os.fstat(stream.fileno()).st_mode):
                    raise Fault(409, "Training dispatch lock is not a regular file")
                fcntl.flock(stream, fcntl.LOCK_EX)
                yield

    def _save(self, path, value):
        relative = Path(path).relative_to(self.state)
        raw = json.dumps(value, indent=2, allow_nan=False).encode("utf-8")
        # Validate every parent before creating bytes; a post-write symlink check
        # would already have allowed a corrupt state tree to redirect the write.
        with self._private_directory(relative.parent, create=True) as directory:
            _write_private(directory, relative.name, raw, replace=True)

    def _owned_open(self, relative):
        """Open inside the supervisor tree without following worker-made links."""
        parts = Path(relative).parts
        if not parts or Path(relative).is_absolute() or any(p in ("..", ".") for p in parts):
            raise Fault(400, "Invalid training artifact path")
        directory = os.open(self.training, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        try:
            for part in parts[:-1]:
                child = os.open(part, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW,
                                dir_fd=directory)
                os.close(directory)
                directory = child
            return os.open(parts[-1], os.O_RDONLY | os.O_NOFOLLOW | os.O_CLOEXEC | os.O_NONBLOCK,
                           dir_fd=directory)
        finally:
            os.close(directory)

    def _owned_document(self, relative, limit=MAX_INPUT):
        with os.fdopen(self._owned_open(relative), "rb") as stream:
            details = os.fstat(stream.fileno())
            if not stat.S_ISREG(details.st_mode) or details.st_size > limit:
                raise Fault(409, "Training record is not a bounded regular file")
            raw = stream.read(limit + 1)
        if len(raw) > limit:
            raise Fault(409, "Training record exceeded its bound")
        return _json(raw)

    def _document(self, path, limit=MAX_INPUT):
        return self._owned_document(Path(path).relative_to(self.training), limit)

    def _pinned_input(self, ref):
        _fields(ref, ("path", "sha256"))
        expected = _sha(ref["sha256"])
        value = ref["path"]
        if (not isinstance(value, str) or "\0" in value or "\n" in value
                or not Path(value).is_absolute() or ".." in Path(value).parts):
            raise Fault(400, "Specify an absolute pinned document path")
        raw = _read_regular(Path(value))
        if hashlib.sha256(raw).hexdigest() != expected:
            raise Fault(422, "Pinned training document digest mismatch")
        document = _json(raw)
        # Snapshot the exact verified bytes before calling the existing owner.
        # Later replacement of a picker-selected source cannot change admission.
        target = self.root / "inputs" / (expected + ".json")
        with self._private_directory(Path("training/api/inputs"), create=True) as directory:
            try:
                fd = os.open(target.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK,
                             dir_fd=directory)
            except FileNotFoundError:
                _write_private(directory, target.name, raw, replace=False)
            else:
                if _read_regular_fd(fd) != raw:
                    raise Fault(409, "Retained training input changed")
        return target, expected, document

    def _workflow_record(self, wid):
        wid = _identifier(wid)
        path = self.training / "workflows" / (wid + ".json")
        if not path.exists():
            raise Fault(404, "Unknown registered training workflow")
        record = self._owned_document(Path("workflows") / (wid + ".json"))
        manifest = record.get("manifest")
        if (type(manifest) is not dict or manifest.get("id") != wid or jobs.canonical_digest(manifest)
                != record.get("record_digest")):
            raise Fault(409, "Registered training workflow changed")
        _sha(record["digest"])
        return record

    def _job(self, jid):
        jid = _identifier(jid, attempt=True)
        path = self.training / "jobs" / jid
        if not (path / "status.json").exists():
            raise Fault(404, "Unknown training attempt")
        record = self._owned_document(Path("jobs") / jid / "status.json")
        if (record.get("id") != jid
                or record.get("supervisor_unit") != "dulche-training-" + jid + ".service"
                or record.get("worker_unit") != "dulche-training-" + jid + "-worker.service"):
            raise Fault(409, "Training attempt owner identity differs")
        return path, record

    def _cycle(self, cid):
        cid = _identifier(cid)
        owner = self.cycle_factory(cid)
        if not owner.file.exists():
            raise Fault(404, "Unknown training cycle")
        record = self._owned_document(Path("cycles") / cid / "cycle.json", 16 * MAX_INPUT)
        if record.get("id") != cid or record.get("schema") not in (cycles.SCHEMA, cycles.CONSTRAINED_SCHEMA):
            raise Fault(409, "Training cycle identity differs")
        return owner, record

    def _cancel_record(self, kind, identifier):
        path = self.root / "cancellations" / kind / (identifier + ".json")
        return self._document(path) if path.exists() else None

    def _set_cancel(self, kind, identifier, *, clear=False):
        record = self._cancel_record(kind, identifier) or {"id": identifier}
        record.update(requested=not clear)
        record["cleared_epoch" if clear else "requested_epoch"] = self.clock()
        self._save(self.root / "cancellations" / kind / (identifier + ".json"), record)

    def capabilities(self):
        packaged = jobs.REPO / "9to1 Models/Dulche Alpha/Training/alora"
        present = all((packaged / name).is_file() for name in ("workflow.py", "runner.py", "compute.py"))
        joint = packaged.parent / "custody"
        joint_source = all((joint / name).is_file() for name in (
            "v8_joint_registration.py", "v8_joint_jobs.py", "v8_installed_joint_owner.py",
            "v8_registered_rank.py", "v8_joint_step.py", "rank_checkpoint.py"))
        return {
            "schema": "dulche-training-api-v1",
            "workflow_protocol": jobs.SCHEMA,
            "worker_protocol": "checkpoint-yield-v1",
            "execution_constraints": {
                "schema": "dulche-training-execution-constraints-v1",
                "cycle_plan_schema": cycles.CONSTRAINED_SCHEMA,
                "legacy_min_free_disk_gib": 50,
                "explicit_min_free_disk_gib_range": [50, 1_048_576],
                "checkpoint_reserve": "Added to the retained floor for admission and continued work",
                "resume": "Inherit the original floor; an explicit new standalone request may only raise it",
            },
            "operations": ["register", "launch", "pause", "cancel", "resume",
                           "status", "logs", "checkpoint", "create-cycle", "start-cycle",
                           "submit-evaluation", "reserve-heldout", "retry-gate",
                           "objective-admission-ticket", "durable-objective-start",
                           "register-conversion-template", "durable-corpus-conversion"],
            "cancel_semantics": "Cooperative checkpoint-and-stop; observe terminal state and release evidence.",
            "dataset_preparation": {"supported": self.preparation is not None, "scope": "candidate generation and separate local quality review under an explicit template source policy; original importer eligibility and independent evaluation still required"},
            "mentor_execution": {"supported": self.preparation is not None,
                                 "scope": "durable strategy, candidate generation, bounded quality repair and opt-in measured-result review; manual promotion"},
            "mentor_continuation": {
                "supported": self.mentor_review is not None,
                "policy": __import__("training_mentor_review").DEFAULT_POLICY,
                "opt_in_required": True, "stages": ["baseline", "review"],
                "actions": ["continue", "rollback", "finish", "pause"],
                "scope": "Same pinned workflow/checkpoint only; no unimplemented tuning or dataset changes",
                "promotion_policy": "manual", "final_heldout_feedback_to_training": False,
                "hardware_qualification": "not-assessed-by-this-api"},
            "multi_gpu_training": {
                "supported": False,
                "reason": "The Train API admits a single physical device; CUDA/RPC inference is not a training bridge.",
                "fixed_recipe_joint_candidate": {
                    "source_present": joint_source,
                    "id": "qwen35-27b-v8-upper-joint-two-rank-v1",
                    "logical_ranks": ["V100 guest early (FP16)", "RTX 5080 native tail (BF16)"],
                    "available_for_launch": False,
                    "hardware_qualification": "not-assessed-by-this-api",
                    "scope": "Separate fixed-recipe training source, not pooled VRAM or Round 2 ALORA.",
                    "required": "Installed independent rank/weight owners, guarded admission, and actual paired update evidence."
                },
                "automatic_single_gpu_fallback": False,
                "fallback_scope": "Explicit registered single-device workflow only; no silent checkpoint or recipe conversion."
            },
            "backends": [
                {"id": "independent-workflow-v1", "registration": "required",
                 "devices": "cpu-or-registered-single-gpu", "hardware_qualification": "not-assessed-by-this-api"},
                {"id": "alora-selected-expert-cpu", "source_present": present,
                 "production_launcher_devices": ["cpu"] if present else [],
                 "workflow_registration_required": True, "hardware_qualification": "not-assessed-by-this-api"},
                {"id": "alora-round2-selected-expert-v1", "source_import_supported": True,
                 "automatic_import_supported": False, "execution_mode": "rtx-only",
                 "hardware_qualification": "not-assessed-by-this-api",
                 "reason": "Exact recovered environment, full model-content proof and native checkpoint required; objective admission additionally requires bound imported corpus and independent evaluator. Initial use preserves recovered adapter tensors and resets Adam moments and RNG; subsequent supervisor resume restores validated native checkpoint state. Routing-profile transfer reuses historical observations and records zero fresh calibration observations."},
            ],
        }

    def status(self):
        result = jobs.training_status(self.state)
        result["capabilities"] = self.capabilities()
        for row in result["jobs"]:
            if ATTEMPT.fullmatch(str(row.get("id", ""))):
                row["cancellation"] = self._cancel_record("jobs", row["id"])
        for row in result["cycles"]:
            if jobs.ID.fullmatch(str(row.get("id", ""))):
                row["cancellation"] = self._cancel_record("cycles", row["id"])
        return result

    def workflows(self):
        # Picking an immutable workflow must not probe every worker or require a
        # live user service manager. Launch alone revalidates its input files.
        items, unavailable = [], []
        for path in sorted((self.training / "workflows").glob("*.json")):
            try:
                record = self._workflow_record(path.stem)
                manifest = record["manifest"]
                items.append({"id": manifest["id"], "model": manifest["model"],
                              "device": manifest["device"], "sha256": record["digest"]})
            except (Fault, OSError, ValueError, KeyError, TypeError):
                unavailable.append(path.stem)
        return {"items": items, "unavailable": unavailable}

    def _checkpoint(self, jid):
        _, record = self._job(jid)
        checkpoint = record.get("checkpoint")
        if not checkpoint:
            return {"job": jid, "checkpoint": None, "verified_now": False}
        if type(checkpoint) is not dict:
            raise Fault(409, "Checkpoint receipt is malformed")
        checksum = _sha(checkpoint.get("sha256"))
        path = Path(checkpoint.get("path", ""))
        expected = self.training / "checkpoints" / checksum
        if path != expected or path.is_symlink():
            raise Fault(409, "Checkpoint is not in the supervisor's content-addressed store")
        size = checkpoint.get("size")
        if (type(size) is not int or size <= 0 or type(checkpoint.get("steps")) is not int
                or checkpoint["steps"] < 0):
            raise Fault(409, "Checkpoint receipt is malformed")
        # No tensor deserialisation or response bytes. Resume rechecks its digest.
        maximum = self._workflow_record(record["workflow"])["manifest"]["limits"]["max_checkpoint_bytes"]
        if type(maximum) is not int or not 0 < size <= maximum:
            raise Fault(409, "Checkpoint exceeds its registered byte allowance")
        fd = self._owned_open(Path("checkpoints") / checksum)
        with os.fdopen(fd, "rb") as stream:
            before = os.fstat(stream.fileno())
            if not stat.S_ISREG(before.st_mode) or before.st_size != size:
                raise Fault(409, "Checkpoint size differs from its receipt")
            actual = hashlib.file_digest(stream, "sha256").hexdigest()
            after = os.fstat(stream.fileno())
        verified = (actual == checksum and (before.st_size, before.st_mtime_ns)
                    == (after.st_size, after.st_mtime_ns))
        return {"job": jid, "checkpoint": checkpoint, "verified_now": verified,
                "checked_epoch": self.clock(), "training_quality_evaluated": False}

    def _logs(self, jid, query):
        path, _ = self._job(jid)
        stream = query.get("stream", ["worker"])
        stream = stream[0] if isinstance(stream, list) and len(stream) == 1 else stream
        if not isinstance(stream, str) or stream not in LOGS:
            raise Fault(400, "Choose worker or resources logs")
        offset = _query_int(query, "offset", 0, 2**63 - 1)
        limit = _query_int(query, "limit", 8192, MAX_LOG)
        if limit == 0:
            raise Fault(400, "Log limit must be positive")
        target = path / LOGS[stream]
        if not target.exists():
            return {"job": jid, "stream": stream, "available": False, "text": "",
                    "next_offset": offset, "has_more": False}
        fd = self._owned_open(Path("jobs") / jid / LOGS[stream])
        with os.fdopen(fd, "rb") as handle:
            snapshot = os.fstat(handle.fileno())
            if not stat.S_ISREG(snapshot.st_mode):
                raise Fault(409, "Worker log is not a regular file")
            truncated = offset > snapshot.st_size
            start = 0 if truncated else offset
            handle.seek(start)
            raw = handle.read(min(limit, snapshot.st_size - start))
        return {"job": jid, "stream": stream, "available": True,
                "text": raw.decode("utf-8", errors="replace"), "offset": start,
                "next_offset": start + len(raw), "has_more": start + len(raw) < snapshot.st_size,
                "truncated_since_offset": truncated}

    def _deadline(self, body):
        if "deadline" not in body:
            return None
        if not isinstance(body["deadline"], str):
            raise Fault(400, "Deadline must be a timezone-qualified ISO timestamp")
        cutoff = cycles.deadline(body["deadline"])
        if not math.isfinite(cutoff) or cutoff <= self.clock():
            raise Fault(422, "Training deadline has already passed")
        return cutoff

    def _dispatch_generation(self):
        stopped, generation = jobs.stop_state(self.state)
        if stopped:
            raise Fault(409, "Operator Stop prevents training admission")
        return generation

    def _dispatch(self, route, body, before_process):
        if self.preparation is not None:
            if route == ["conversion-templates", "register"]:
                return 201, self.conversion.register_template(body)
            if route == ["objectives"]:
                return 201, self.preparation.create(body)
            if len(route) == 3 and route[0] == "objectives":
                if route[2] == "review-import":
                    return 201, self.preparation.review_import(route[1], body)
                if route[2] == "admit":
                    return 202, self.admission.admit(route[1], body, before_process)
                if route[2] == "start":
                    _fields(body, (), ("workflow_id", "workflow_sha256"))
                    if body:
                        self.admission.save_intent(route[1], body)
                    return 202, self.preparation.start(route[1])
                _fields(body)
                if route[2] == "cancel":
                    self.admission.cancel_intent(route[1])
                    return 202, self.preparation.cancel(route[1])
        if route == ["workflows", "register"]:
            _fields(body, ("manifest",))
            path, sha, _ = self._pinned_input(body["manifest"])
            return 201, self.trainer.register(path, sha)
        if route == ["jobs"]:
            _fields(body, ("workflow_id", "workflow_sha256"), ("deadline", "execution_constraints"))
            constraints = (jobs.execution_constraints(body["execution_constraints"])
                           if "execution_constraints" in body else None)
            generation = self._dispatch_generation()
            wid = _identifier(body["workflow_id"])
            record = self._workflow_record(wid)
            if record["digest"] != _sha(body["workflow_sha256"]):
                raise Fault(409, "Selected workflow revision changed")
            cutoff = self._deadline(body)
            intent = before_process({
                "attempt": uuid.uuid4().hex, "workflow_id": wid,
                "workflow_sha256": record["digest"], "parent": None,
                "checkpoint_sha256": None, "cutoff": cutoff,
                "stop_generation": generation,
                **({"execution_constraints": constraints} if constraints is not None else {}),
            })
            return 202, self.trainer.launch(wid, attempt=intent["attempt"],
                                            cutoff=cutoff, api_intent=intent, constraints=constraints)
        if len(route) == 3 and route[0] == "jobs":
            jid, action = route[1:]
            _, record = self._job(jid)
            if record.get("cycle"):
                raise Fault(409, "Control this attempt through its owning cycle " + record["cycle"])
            if action in ("pause", "cancel"):
                _fields(body)
                if action == "cancel":
                    self._set_cancel("jobs", jid)
                result = self.trainer.pause(jid)
                return 202, {**result, "requested_action": action,
                             "cooperative": True, "stop_confirmed": False}
            if action == "resume":
                _fields(body, ("checkpoint_sha256",), ("deadline", "execution_constraints"))
                requested = (jobs.execution_constraints(body["execution_constraints"])
                             if "execution_constraints" in body else None)
                constraints = self.trainer.constraints_for_launch(jid, requested)
                generation = self._dispatch_generation()
                if record["phase"] == "completed" or not all(
                    jobs.unit_props(record[name]).get("ActiveState") in ("inactive", "failed")
                    for name in ("supervisor_unit", "worker_unit")
                ):
                    raise Fault(409, "Resume needs confirmed stopped workers and a resumable attempt")
                # A failed status can coexist with failed process cleanup. Never
                # treat the phase alone as proof that its device is released.
                # TrainingJobs also rechecks interrupted owners under admission
                # lock and marks those nonterminal attempts failed before resume.
                checkpoint = self._checkpoint(jid)
                if (not checkpoint["verified_now"] or checkpoint["checkpoint"]["sha256"]
                        != _sha(body["checkpoint_sha256"])):
                    raise Fault(409, "Selected resume checkpoint is unavailable or changed")
                cutoff = self._deadline(body)
                intent = before_process({
                    "attempt": uuid.uuid4().hex, "workflow_id": record["workflow"],
                    "workflow_sha256": record["workflow_digest"], "parent": jid,
                    "checkpoint_sha256": checkpoint["checkpoint"]["sha256"],
                    "cutoff": cutoff, "stop_generation": generation,
                    **({"execution_constraints": constraints} if constraints is not None else {}),
                })
                result = self.trainer.launch(record["workflow"], jid, attempt=intent["attempt"],
                                             cutoff=cutoff, api_intent=intent, constraints=constraints)
                self._set_cancel("jobs", jid, clear=True)
                return 202, result
        if route == ["cycles"]:
            _fields(body, ("plan",))
            path, sha, plan = self._pinned_input(body["plan"])
            cid = _identifier(plan.get("id"))
            owner = self.cycle_factory(cid)
            if owner.file.exists():
                _, prior = self._cycle(cid)
                if prior["plan_sha256"] != sha:
                    raise Fault(409, "Use a new cycle ID for a changed plan")
                return 200, prior
            return 201, owner.create(path, sha)
        if len(route) == 3 and route[0] == "cycles":
            cid, action = route[1:]
            owner, record = self._cycle(cid)
            if action == "start":
                _fields(body)
                cancelled = self._cancel_record("cycles", cid)
                if ((cancelled or {}).get("requested") or (owner.root / "pause.json").exists()):
                    raise Fault(409, "Explicitly resume this paused/cancelled cycle")
                before_process()
                return 202, owner.start()
            if action in ("pause", "cancel", "resume"):
                _fields(body)
                if action == "cancel":
                    self._set_cancel("cycles", cid)
                result = owner.control("pause" if action == "cancel" else action)
                if action == "resume" and record["phase"] not in cycles.TERMINAL:
                    before_process()
                    started = owner.start()
                    self._set_cancel("cycles", cid, clear=True)
                    result["supervisor"] = started
                return 202, {**result, "requested_action": action,
                             "cooperative": True, "stop_confirmed": False}
            if action in ("evaluation", "reserve-heldout"):
                _fields(body, ("receipt",))
                path, sha, _ = self._pinned_input(body["receipt"])
                result = owner.submit(path) if action == "evaluation" else owner.reserve_final(path, sha)
                return 200, result
            if action == "retry-gate":
                _fields(body)
                return 202, owner.retry_gate()
        raise Fault(404, "Unknown training management route")

    def _dispatch_receipt(self, record):
        """Read-only recovery of the exact reserved standalone attempt.

        A status file proves durable admission, not that systemd accepted the
        launch, that a worker is currently alive, or that training succeeded.
        No scanning, timestamp matching or speculative redispatch is allowed.
        """
        intent = record.get("dispatch_intent")
        if not isinstance(intent, dict):
            return None
        attempt = intent.get("attempt")
        try:
            _identifier(attempt, attempt=True)
            if intent.get("request_id") != record["id"]:
                raise Fault(409, "Training request identity differs")
            _, observed = self._job(attempt)
            if (observed.get("api_intent") != intent
                    or observed.get("workflow") != intent["workflow_id"]
                    or observed.get("workflow_digest") != intent["workflow_sha256"]
                    or observed.get("resume_of") != intent["parent"]
                    or observed.get("absolute_deadline") != intent["cutoff"]
                    or observed.get("cycle") is not None):
                raise Fault(409, "Training attempt does not match the reserved intent")
            if self.trainer.execution_constraints(observed) != intent.get("execution_constraints"):
                raise Fault(409, "Training attempt execution constraints do not match the reserved intent")
            return {"state": "matched", "attempt": attempt,
                    "phase": observed.get("phase"),
                    "observed": "persisted-supervisor-record",
                    "process_start_verified": False,
                    "training_completed_verified": False}
        except Fault as exc:
            return {"state": "not_observed" if exc.status == 404 else "identity_conflict",
                    "attempt": attempt, "process_start_verified": False}
        except (OSError, ValueError, KeyError, TypeError):
            return {"state": "unavailable", "attempt": attempt,
                    "process_start_verified": False}

    def request(self, request_id):
        _sha(request_id)
        path = self.root / "requests" / (request_id + ".json")
        if not path.exists():
            raise Fault(404, "Unknown training API request")
        record = self._document(path, 4 * MAX_INPUT)
        if record.get("state") == "dispatching":
            # A read may race a live dispatcher; never call this proof of a crash.
            record = {**record, "outcome_unknown": True,
                      "recovery": "Inspect persisted jobs/cycles before any new submission; this key will not redispatch."}
        if record.get("outcome_unknown"):
            receipt = self._dispatch_receipt(record)
            if receipt is not None:
                record = {**record, "dispatch_receipt": receipt}
        return record

    def _mutate(self, route, body, key):
        if not isinstance(key, str) or not KEY.fullmatch(key):
            raise Fault(400, "Supply an Idempotency-Key containing 1–128 safe characters")
        fingerprint = jobs.canonical_digest({"route": route, "body": body})
        rid = hashlib.sha256(key.encode("utf-8")).hexdigest()
        with self._locked():
            path = self.root / "requests" / (rid + ".json")
            if path.exists():
                old = self.request(rid)
                if old["fingerprint"] != fingerprint:
                    raise Fault(409, "Idempotency-Key already belongs to a different training request")
                return old.get("http_status", 202), {"request": old, "replayed": True}
            record = {"id": rid, "fingerprint": fingerprint, "route": route,
                      "created_epoch": self.clock(), "state": "dispatching",
                      "outcome_unknown": False}
            self._save(path, record)
            def before_process(intent=None):
                record["outcome_unknown"] = True
                record["process_dispatch_epoch"] = self.clock()
                if intent is not None:
                    intent = {**intent, "request_id": rid}
                    record["dispatch_intent"] = intent
                self._save(path, record)
                return intent
            try:
                code, result = self._dispatch(route, body, before_process)
                record.update(state="completed", http_status=code, result=result,
                              completed_epoch=self.clock(), outcome_unknown=False)
            except (Fault, OSError, ValueError, KeyError, TypeError, RuntimeError,
                    subprocess.SubprocessError) as exc:
                code = exc.status if isinstance(exc, Fault) else 422 if isinstance(exc, (ValueError, KeyError, TypeError)) else 503
                # A failure after an OS dispatch is not evidence that nothing ran.
                record.update(state="failed", http_status=code, error=str(exc)[:600],
                              completed_epoch=self.clock())
            self._save(path, record)
            return record["http_status"], {"request": self.request(rid), "replayed": False}

    def handle(self, method, route, body=None, query=None, idempotency_key=None):
        """Return (HTTP status, JSON); route starts with training, without v1.

        Integrate only behind the daemon's existing local-management authority.
        Do not expose these mutations through the external inference API.
        """
        if not isinstance(route, list) or not route or route[0] != "training":
            raise Fault(404, "Unknown training management route")
        route, query = route[1:], query or {}
        try:
            if method == "POST":
                if type(body) is not dict:
                    raise Fault(400, "Training request must be a JSON object")
                return self._mutate(route, body, idempotency_key)
            if method != "GET":
                raise Fault(405, "Training management supports GET and POST")
            if route in ([], ["status"]):
                return 200, self.status()
            if route == ["capabilities"]:
                return 200, self.capabilities()
            if self.preparation is not None:
                if route == ["conversion-templates"]:
                    return 200, self.conversion.list_templates()
                if route == ["objectives"]:
                    return 200, {"items": self.preparation.list()}
                if len(route) == 2 and route[0] == "objectives":
                    return 200, self.preparation.get(route[1])
                if len(route) == 3 and route[0] == "objectives":
                    if route[2] == "data-review":
                        return 200, {"data_review": self.data_review.observe(route[1])}
                    if route[2] == "conversion":
                        return 200, {"conversion":self.conversion.observe(route[1])}
                    if route[2] == "candidate-integrity":
                        return 200, self.preparation.verify_candidate(route[1])
                    if route[2] == "admission":
                        if set(query) - {"workflow_id", "workflow_sha256"}:
                            raise Fault(400, "Unexpected admission query fields")
                        selection = {}
                        for key, value in query.items():
                            if isinstance(value, list):
                                if len(value) != 1:
                                    raise Fault(400, "Select one admission workflow revision")
                                value = value[0]
                            selection[key] = value
                        if selection and set(selection) != {"workflow_id", "workflow_sha256"}:
                            raise Fault(400, "Select the workflow ID and exact digest together")
                        wid = _identifier(selection["workflow_id"]) if selection else None
                        sha = _sha(selection["workflow_sha256"]) if selection else None
                        return 200, self.admission.observe(route[1], wid, sha)
            if route == ["workflows"]:
                return 200, self.workflows()
            if len(route) == 2 and route[0] == "workflows":
                return 200, {**self._workflow_record(route[1]), "input_files_revalidated": False}
            if route == ["jobs"]:
                return 200, {"items": self.status()["jobs"]}
            if route == ["cycles"]:
                items = cycles.list_cycles(self.state)
                for row in items:
                    if jobs.ID.fullmatch(str(row.get("id", ""))):
                        row["cancellation"] = self._cancel_record("cycles", row["id"])
                return 200, {"items": items}
            if len(route) == 2 and route[0] == "requests":
                return 200, self.request(route[1])
            if len(route) == 2 and route[0] == "jobs":
                _, record = self._job(route[1])
                return 200, {**record, "observation": "persisted-supervisor-record",
                             "cancellation": self._cancel_record("jobs", route[1])}
            if len(route) == 3 and route[0] == "jobs":
                if route[2] == "logs":
                    return 200, self._logs(route[1], query)
                if route[2] == "checkpoint":
                    return 200, self._checkpoint(route[1])
            if len(route) in (2, 3) and route[0] == "cycles":
                owner, record = self._cycle(route[1])
                if len(route) == 2:
                    return 200, {**{k: v for k, v in record.items() if k != "events"},
                                 "event_count": len(record.get("events", [])),
                                 "cancellation": self._cancel_record("cycles", route[1])}
                if route[2] == "mentor-review":
                    if self.mentor_review is None:
                        raise Fault(503, "The local mentor Scheduler is unavailable")
                    if query:
                        raise Fault(400, "Mentor review observation takes no query overrides")
                    return 200, self.mentor_review.get(route[1])
                if route[2] == "events":
                    after = _query_int(query, "after", 0, 2**31 - 1)
                    limit = _query_int(query, "limit", 100, 200)
                    events = record.get("events", [])
                    return 200, {"items": events[after:after + limit],
                                 "next_after": min(after + limit, len(events)),
                                 "has_more": after + limit < len(events)}
                if route[2] == "gate":
                    target = owner.stage_dir(record) / "request.json"
                    if record["phase"] not in cycles.GATES or not target.exists():
                        return 200, {"cycle": route[1], "request": None,
                                     "reason": "No persisted evaluation request is currently available."}
                    relative = target.relative_to(self.training)
                    return 200, {"cycle": route[1], "request": self._owned_document(relative)}
            raise Fault(404, "Unknown training management route")
        except Fault:
            raise
        except FileNotFoundError as exc:
            raise Fault(404, "Training artifact is unavailable") from exc
        except (ValueError, KeyError, TypeError) as exc:
            raise Fault(422, "Training state or request is invalid: " + str(exc)[:400]) from exc
        except (OSError, RuntimeError, subprocess.SubprocessError) as exc:
            raise Fault(503, "Training operation is unavailable: " + str(exc)[:400]) from exc
