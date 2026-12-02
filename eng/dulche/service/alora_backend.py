"""Import the recovered selected-expert ALORA backend without activating it.

Only the supplied donor bytes are copied. TrainingJobs and Cycle remain the
process/resource/state owners. Full-content proof permits an explicit historical
identity alias while every donor per-read file-instance check remains intact.
"""
from __future__ import annotations

import argparse
import ast
import contextvars
import copy
import hashlib
import json
import math
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
from typing import Protocol

BACKEND = "alora-round2-selected-expert-v1"
SCHEMA = "dulche-recovered-alora-import-v1"
DEPLOYMENT = "dulche-recovered-alora-deployment-v1"
RTX = "GPU-6cc11d2c-f0b1-4c95-d8f6-bfc3832655c2"
SHA = re.compile(r"[0-9a-f]{64}\Z")
ID = re.compile(r"[a-z0-9][a-z0-9-]{0,62}\Z")
MAX_FILE = 64 * 1024 * 1024
KNOWN_RECIPE = "f4fc8d99a9a95840c4fbaac9821f9d5a3f836e8a01f201f8994e65ed1b4d6a82"
KNOWN_CHECKPOINTS = {
    "2f6fdb818304b74ed6119c20e4445e7711fba6eb1f681027620a9c1890deedd2": 320,
    "0dca10a9cb13774d8c841c48cc411cfa56bdcfc7612242dc40eed3f51561de7e": 466,
}
KNOWN_SOURCES = {
    "trainer/launch_round2.py": "0b394ef60db49a81171a54eac0123f22fcfc56b62767c7082da8f86f4a73ffcf",
    "trainer/round2_migration.py": "1bb3732a6af0ddd6702792109ce4069cfe7850bd9d0a0e16b343774ed491266d",
    "trainer/identity_migration.py": "bfe148d77d25647a8013fd8efa62fa2f50f73a7e0b3939cd5e8ae5d8fcdfcc4b",
    "trainer/source/alora/gguf_store.py": "163b63f47d1593d72822dd5ea4c0f3be528071b0952515a85bef499083a65676",
    "trainer/gpu-dequant-v2/kernels.py": "599eea4b59fed60f1cef3efeb2733a513903d9973814fde8a540020037ac9389",
    "trainer/gpu-dequant-v2/materializer.py": "139fde47a126b38bc952000e399cdfcb91ccfad5e96c6f0339fda1945f06d688",
}
REQUIRED_METADATA = {
    "trainer/gpu-dequant-config.json", "trainer/performance/rss-trim-proof.json",
    "trainer/gpu-dequant-v2/qualification.json",
    "trainer/gpu-dequant-v2/materializer-proof-v2.json",
    "trainer/gpu-dequant-v2/independent-index-review-v2.json",
}
VERSIONS = {"torch": "2.13.0+cu130", "numpy": "2.5.4",
            "safetensors": "0.8.0", "transformers": "5.20.1", "triton": "3.7.1"}
PORTABILITY = contextvars.ContextVar("recovered_alora_portability", default=None)


def require(value, message):
    if not value:
        raise ValueError(message)


def canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"),
                      ensure_ascii=True, allow_nan=False).encode("ascii")


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def document(raw):
    def pairs(items):
        result = {}
        for key, value in items:
            require(key not in result, "Duplicate JSON field")
            result[key] = value
        return result
    def invalid(_):
        raise ValueError("Nonfinite JSON value")
    value = json.loads(raw, object_pairs_hook=pairs, parse_constant=invalid)
    require(type(value) is dict, "Expected an object")
    return value


def fields(value, required, optional=()):
    require(type(value) is dict and set(required) <= value.keys() <=
            set(required) | set(optional), "Unexpected or missing fields")


def file_stat(value):
    return {"device": value.st_dev, "inode": value.st_ino, "size_bytes": value.st_size,
            "mtime_ns": value.st_mtime_ns, "ctime_ns": value.st_ctime_ns}


def directory(path, *, readable=False):
    """Traverse without directory-read grants; optionally open the final fd for fsync."""
    path = Path(path)
    require(path.is_absolute() and ".." not in path.parts, "Absolute ordinary path required")
    fd = os.open("/", os.O_PATH | os.O_DIRECTORY | os.O_CLOEXEC)
    try:
        for name in path.parts[1:]:
            nxt = os.open(name, os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW |
                          os.O_CLOEXEC, dir_fd=fd)
            os.close(fd)
            fd = nxt
        if readable:
            # Only publication needs a readable final directory for fsync.
            # Ancestors remain O_PATH even when the output directory is writable.
            nxt = os.open(".", os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW |
                          os.O_CLOEXEC, dir_fd=fd)
            os.close(fd)
            fd = nxt
        return fd
    except BaseException:
        os.close(fd)
        raise


def read_regular(path, maximum=MAX_FILE):
    path = Path(path)
    parent = directory(path.parent)
    try:
        fd = os.open(path.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK |
                     os.O_CLOEXEC, dir_fd=parent)
    finally:
        os.close(parent)
    with os.fdopen(fd, "rb") as stream:
        before = os.fstat(stream.fileno())
        require(stat.S_ISREG(before.st_mode) and before.st_size <= maximum,
                "Input is not a bounded regular file")
        raw = stream.read(maximum + 1)
        require(len(raw) <= maximum and file_stat(before) == file_stat(os.fstat(stream.fileno())),
                "Input changed while read")
        return raw


def pin(value, maximum=MAX_FILE):
    fields(value, ("path", "sha256"))
    require(type(value["sha256"]) is str and SHA.fullmatch(value["sha256"]), "Exact SHA-256 required")
    raw = read_regular(value["path"], maximum)
    require(digest(raw) == value["sha256"], "Pinned input bytes changed: " + value["path"])
    return raw


def write_new(path, raw, mode=0o444):
    """Exclusive descriptor-relative publication in the new private bundle."""
    path = Path(path)
    parent = directory(path.parent, readable=True)
    try:
        fd = os.open(path.name, os.O_WRONLY | os.O_CREAT | os.O_EXCL |
                     os.O_NOFOLLOW | os.O_CLOEXEC, mode, dir_fd=parent)
        with os.fdopen(fd, "wb") as stream:
            stream.write(raw)
            stream.flush()
            os.fsync(stream.fileno())
        os.fsync(parent)
    finally:
        os.close(parent)
    return {"path": str(path), "sha256": digest(raw)}


def make_directory(path):
    path = Path(path)
    parent = directory(path.parent, readable=True)
    try:
        os.mkdir(path.name, 0o700, dir_fd=parent)
        os.fsync(parent)
    finally:
        os.close(parent)


def copy_pin(value, destination):
    return write_new(destination, pin(value))


def normalized_distributions(values):
    require(type(values) is dict and 5 <= len(values) <= 2048, "Complete distribution lock required")
    result = {}
    for name, version in values.items():
        require(type(name) is str and re.fullmatch(r"[A-Za-z0-9_.-]{1,128}", name)
                and type(version) is str and 0 < len(version) <= 128, "Invalid distribution")
        key = re.sub(r"[-_.]+", "-", name).lower()
        require(key not in result, "Duplicate normalized distribution")
        result[key] = version
    require(all(result.get(k) == v for k, v in VERSIONS.items()), "Recovered runtime versions differ")
    return result


def runtime_inventory(python):
    # Constant stdlib inspection only: no Torch import, CUDA probe or install.
    source = ("import importlib.metadata,json,platform,sys;"
              "print(json.dumps({'python':platform.python_version(),'prefix':sys.prefix,"
              "'packages':{d.metadata['Name']:d.version for d in importlib.metadata.distributions()}}))")
    result = subprocess.run([str(python), "-I", "-B", "-c", source], check=True,
                            capture_output=True, text=True, timeout=20)
    require(len(result.stdout) <= 1024 * 1024, "Runtime inventory exceeds bound")
    return document(result.stdout)


def check_runtime(spec, *, inspect=True):
    invocation = Path(spec["python"]["path"])
    resolved = invocation.resolve(strict=True)
    require(digest(read_regular(resolved)) == spec["python"]["sha256"], "Original interpreter changed")
    pin(spec["pyvenv_cfg"])
    lock = normalized_distributions(document(pin(spec["distribution_lock"])))
    venv = Path(spec["pyvenv_cfg"]["path"]).parent
    require(invocation.parent.parent.resolve(strict=True) == venv, "Virtual environment identity differs")
    if inspect:
        current = runtime_inventory(invocation)
        require(current["python"] == "3.12.3" and Path(current["prefix"]).resolve() == venv
                and normalized_distributions(current["packages"]) == lock, "Recovered environment metadata changed")
    return {"path": str(resolved), "sha256": spec["python"]["sha256"]}, str(venv)


def verify_content_proof(identity_pin, proof_pin, *, current=True):
    original = document(pin(identity_pin))
    attestation = original["loader"]["source_attestation"]
    prior = original["loader"]["source_identity"]
    require(SHA.fullmatch(prior or "") and digest(canonical(attestation)) == prior,
            "Original model attestation identity differs")
    require(type(attestation.get("shards")) is list and len(attestation["shards"]) == 3,
            "Recover the exact three original shards")
    proof = document(pin(proof_pin))
    fields(proof, ("schema", "original_identity", "files", "started_epoch", "finished_epoch"))
    require(proof["schema"] == "dulche-alora-model-content-proof-v1"
            and proof["original_identity"] == identity_pin, "Independent content proof identity differs")
    require(all(type(proof[k]) in (int, float) and math.isfinite(proof[k]) for k in
                ("started_epoch", "finished_epoch")) and
            0 < proof["started_epoch"] <= proof["finished_epoch"], "Invalid content-proof interval")
    require(type(proof["files"]) is list and len(proof["files"]) == 3, "Incomplete full-shard proof")
    observed = {}
    for item in proof["files"]:
        fields(item, ("path", "sha256", "size_bytes", "stat_before", "stat_after"))
        require(item["path"] not in observed, "Duplicate full-shard proof")
        require(item["stat_before"] == item["stat_after"], "Shard changed during full hashing")
        fields(item["stat_after"], ("device", "inode", "size_bytes", "mtime_ns", "ctime_ns"))
        require(all(type(v) is int and v >= 0 for v in item["stat_after"].values()),
                "Invalid full-shard file instance")
        require(item["size_bytes"] == item["stat_after"]["size_bytes"], "Proof size differs")
        observed[item["path"]] = item
    for shard in attestation["shards"]:
        item = observed.get(shard["path"])
        require(item and item["sha256"] == shard["attested_sha256"] and
                item["size_bytes"] == shard["size_bytes"], "Independent full hash differs from frozen base")
        if current:
            p = Path(item["path"])
            parent = directory(p.parent)
            try:
                fd = os.open(p.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=parent)
                try:
                    info = os.fstat(fd)
                    require(stat.S_ISREG(info.st_mode) and file_stat(info) == item["stat_after"],
                            "Model file instance changed after independent hashing")
                finally:
                    os.close(fd)
            finally:
                os.close(parent)
    return {"historical_identity": prior, "attestation": attestation,
            "proof": proof, "proof_sha256": proof_pin["sha256"]}


def portable_source_identity(actual):
    """Retain a historical logical identity only with exact content-proof mapping.

    The store retains its actual _identity and _shards.stat values. Its original
    per-read device/inode/size/mtime/ctime checks are never changed.
    """
    admitted = PORTABILITY.get()
    require(admitted is not None, "No independently admitted model-content mapping")
    original = admitted["attestation"]
    before, now = copy.deepcopy(original), copy.deepcopy(actual)
    proof = {item["path"]: item for item in admitted["proof"]["files"]}
    require(type(now.get("shards")) is list, "Runtime model attestation missing")
    for item in now["shards"]:
        require(item["path"] in proof and item["stat"] == proof[item["path"]]["stat_after"],
                "Runtime shard instance differs from full-content proof")
    for doc in (before, now):
        for item in doc["shards"]:
            item.pop("stat")
    require(before == now, "Runtime content, paths or structural metadata differs")
    return admitted["historical_identity"]


def replace_once(text, old, new):
    require(text.count(old) == 1, "Reviewed donor source anchor changed")
    return text.replace(old, new, 1)


def repair_source(relative, raw):
    """Small reviewed successor edits; the donor tree is never modified."""
    text = raw.decode("utf-8")
    changes = []
    if relative == "trainer/launch_round2.py":
        for name in ("PERFORMANCE", "V100", "GPU_DEQUANT_ROOT"):
            old = name + " = BASE.parent / "
            text = replace_once(text, old, name + " = BASE / ")
        text = replace_once(text, 'lock = open(BASE / "training.lock", "a+")',
                            'lock = acquire_shared_lock()')
        text = replace_once(text, "    torch.cuda.init()", "    guard()\n    torch.cuda.init()")
        text = replace_once(text, 'if baseline_identity != transfer_proof["target_identity"]:',
                            'if any(baseline_identity.get(k) != v for k, v in transfer_proof["target_identity"].items()):')
        start = '                    source_root = custody_root_for(receipt)\n'
        end = '                    saved = old_publisher.load(publication)\n'
        require(text.count(start) == text.count(end) == 1, "Checkpoint import anchor changed")
        a, b = text.index(start), text.index(end) + len(end)
        require(a < b, "Checkpoint import anchor order changed")
        text = text[:a] + '                    saved = load_admitted_checkpoint(receipt)\n' + text[b:]
        changes = ["relocated-dependencies", "shared-readonly-global-lock",
                   "permit-before-cuda-init", "exact-transfer-fields",
                   "supervised-pinned-snapshot-import"]
    elif relative == "trainer/source/alora/gguf_store.py":
        old = '            self.source_identity = hashlib.sha256(_canonical(self._identity)).hexdigest()'
        text = replace_once(text, old, old + '\n            from alora_backend import portable_source_identity'
                            '\n            self.source_identity = portable_source_identity(self._identity)')
        changes = ["explicit-full-content-identity-alias-live-stat-checks-retained"]
    elif relative == "trainer/source/alora/workflow.py":
        old = '                   spec["dataset"]["root"], *(str(Path(pin["path"]).parent) for pin in spec["shards"])})'
        text = replace_once(text, old,
                            '                   spec["dataset"]["root"], *(str(Path(pin["path"]).parent) for pin in spec["shards"]),'
                            '\n                   str(Path(spec["recovered_backend"]["global_lock"]["path"]).parent)})')
        changes = ["existing-admission-includes-shared-lock-read-root"]
    if relative.endswith(".py"):
        ast.parse(text, filename=relative)
    return text.encode(), changes


def source_inventory(root):
    """Only source/proof files; never datasets, tokens, SSH config or checkpoints."""
    root = Path(root)
    found = set(KNOWN_SOURCES) | REQUIRED_METADATA | {
        "trainer/performance/decoded_cache.py", "trainer/performance/rss_trim.py",
        "trainer/v100/client.py", "trainer/v100/protocol.py",
        "trainer/v100/runtime.py", "trainer/v100/server.py",
    }
    for p in (root / "trainer/source").rglob("*.py"):
        require(not p.is_symlink(), "Donor source link refused")
        found.add(str(p.relative_to(root)))
    return sorted(found)


class TrainingBackend(Protocol):
    """Backends prepare pinned workflows; existing owners execute and evaluate."""
    id: str
    def prepare(self, request, sha256, output): ...
    def register(self, state, deployment, sha256): ...


class RecoveredAloraBackend:
    id = BACKEND

    def prepare(self, request, sha256, output):
        request_pin = {"path": str(request), "sha256": sha256}
        req = document(pin(request_pin, 4 * 1024 * 1024))
        fields(req, ("schema", "id", "operation_root", "source_files", "recipe",
                     "python", "pyvenv_cfg", "distribution_lock", "original_identity",
                     "model_content_proof", "checkpoint", "checkpoint_receipt", "global_lock"))
        require(req["schema"] == SCHEMA and ID.fullmatch(req["id"] or ""), "Unknown backend request")
        donor = Path(req["operation_root"])
        os.close(directory(donor))
        inventory = source_inventory(donor)
        require(set(req["source_files"]) == set(inventory), "Incomplete or extra donor source closure")
        require(all(req["source_files"].get(k) == v for k, v in KNOWN_SOURCES.items()),
                "Recovered critical donor source differs; new independent review required")
        source_bytes = {name: pin({"path": str(donor / name), "sha256": req["source_files"][name]})
                        for name in inventory}
        require(req["recipe"].get("sha256") == KNOWN_RECIPE,
                "Only the recovered recipe is admitted; a new recipe needs independent review")
        recipe = document(pin(req["recipe"]))
        require(recipe.get("device") == RTX and recipe.get("purpose") == "real_training",
                "Only the recovered explicit RTX recipe is admitted")
        require(recipe["python"] == req["python"], "Preserve exact original interpreter invocation")
        python_resolved, venv = check_runtime(req)
        checkpoint = req["checkpoint"]
        fields(checkpoint, ("path", "sha256", "steps"))
        require(KNOWN_CHECKPOINTS.get(checkpoint["sha256"]) == checkpoint["steps"],
                "Only the preserved 320/466 native baseline may seed this backend")
        payload_pin = {k: checkpoint[k] for k in ("path", "sha256")}
        payload = pin(payload_pin)
        receipt = document(pin(req["checkpoint_receipt"]))
        require(receipt.get("sha256") == checkpoint["sha256"] and
                receipt.get("steps") == checkpoint["steps"] and
                receipt["publication"]["checkpoint"]["sha256"] == checkpoint["sha256"],
                "Native checkpoint receipt differs")
        require(type(recipe["settings"]["target_updates"]) is int and
                1 <= recipe["settings"]["target_updates"] <= 128, "Unbounded additional updates")
        fields(req["global_lock"], ("path", "stat"))
        require(Path(req["global_lock"]["path"]) == Path(req["original_identity"]["path"]).with_name("training.lock"),
                "Use the original shared lock beside the attested identity")
        lock_raw = read_regular(req["global_lock"]["path"])
        require(not lock_raw and file_stat(Path(req["global_lock"]["path"]).stat()) == req["global_lock"]["stat"],
                "Original shared training lock identity differs")
        admitted = None
        if req["model_content_proof"] is not None:
            admitted = verify_content_proof(req["original_identity"], req["model_content_proof"])
        else:
            pin(req["original_identity"])
        output = Path(output)
        require(output.is_absolute() and donor not in (output, *output.parents),
                "Use a new absolute directory outside the original donor")
        make_directory(output)
        for name in ("inputs", "bridge", "trainer", "trainer/source"):
            make_directory(output / name)
        copied, repairs = [], []
        for name, raw in source_bytes.items():
            destination = output / name
            missing = []
            parent = destination.parent
            while parent != output and not parent.exists():
                missing.append(parent)
                parent = parent.parent
            for parent in reversed(missing):
                make_directory(parent)
            modified, changes = repair_source(name, raw)
            copied.append(write_new(destination, modified))
            if changes:
                repairs.append({"path": name, "before": digest(raw), "after": digest(modified),
                                "changes": changes})
        here = Path(__file__).resolve().parent
        for name in ("alora_backend.py", "alora_backend_worker.py", "training_worker_client.py"):
            copied.append(write_new(output / "bridge" / name, read_regular(here / name)))
        spec = copy.deepcopy(recipe)
        spec["id"] = req["id"]
        for name in ("config", "profile", "pilot"):
            if name in spec:
                spec[name] = copy_pin(spec[name], output / "inputs" / (name + ".json"))
        spec["dataset"]["manifest"] = copy_pin(spec["dataset"]["manifest"], output / "inputs/dataset.json")
        spec["control_client"] = next(p for p in copied if p["path"].endswith("/training_worker_client.py"))
        extra = {}
        for name in ("original_identity", "distribution_lock", "checkpoint_receipt"):
            extra[name] = copy_pin(req[name], output / "inputs" / (name + ".json"))
        if admitted:
            extra["model_content_proof"] = copy_pin(req["model_content_proof"], output / "inputs/model-content-proof.json")
            # The copied proof still binds the ORIGINAL identity pin. Keep that
            # exact original evidence read-only and verify it again at admission.
        else:
            extra["model_content_proof"] = None
        extra["original_identity_source"] = req["original_identity"]
        extra["checkpoint"] = {**write_new(output / "inputs/seed.snapshot", payload), "steps": checkpoint["steps"]}
        request_copy = copy_pin(req["recipe"], output / "inputs/original-recipe.json")
        extra.update(schema=DEPLOYMENT, backend=BACKEND, request_sha256=sha256,
                     recipe=request_copy, repairs=repairs, global_lock=req["global_lock"],
                     source_recipe_schema=recipe["schema"], execution_mode="rtx-only",
                     python=req["python"], pyvenv_cfg=req["pyvenv_cfg"],
                     initialization_policy={
                         "seed_native_updates": checkpoint["steps"],
                         "first_run": "round1-to-round2-bootstrap: adapter tensors preserved; Adam moments and RNG reinitialized under recovered schedule",
                         "supervisor_resume": "native checkpoint identity, adapter, Adam, RNG and cursor validated before continuation",
                         "fresh_calibration": False},
                     registered=False, gpu_qualified=False,
                     missing=[] if admitted else ["independent-full-model-content-proof"])
        extra["effective_recipe"] = write_new(output / "inputs/effective-recipe.json", canonical(spec) + b"\n")
        spec["schema"] = DEPLOYMENT
        spec["request_sha256"] = extra["effective_recipe"]["sha256"]
        spec["recovered_backend"] = extra
        retained = ("original_identity", "distribution_lock", "checkpoint_receipt",
                    "original_identity_source", "recipe", "effective_recipe")
        sources = copied + [extra[k] for k in retained]
        if extra["model_content_proof"]:
            sources.append(extra["model_content_proof"])
        sources.append({k: extra["checkpoint"][k] for k in ("path", "sha256")})
        sources = sorted({p["path"]: p for p in sources}.values(), key=lambda p: p["path"])
        spec["deployment"] = {"root": str(output), "source_root": str(output / "trainer/source"),
                              "workflow_path": str(output / "workflow.json"), "sources": sources,
                              "python_resolved": python_resolved, "python_venv_config": req["pyvenv_cfg"],
                              "venv_root": venv}
        spec_pin = write_new(output / "deployment.json", canonical(spec) + b"\n")
        launcher = launcher_source(req["python"]["path"])
        worker = write_new(output / "worker", launcher, 0o555)
        workflow = expected_workflow(spec, spec_pin, worker)
        workflow_pin = write_new(output / "workflow.json", canonical(workflow) + b"\n")
        # Completion marker is last. An interrupted import never appears ready.
        result = {"schema": DEPLOYMENT, "backend": BACKEND, "deployment": spec_pin,
                  "workflow": workflow_pin, "executable": worker, "missing": extra["missing"],
                  "worker_protocol": "checkpoint-yield-v1", "registered": False,
                  "training_started": False, "gpu_qualified": False,
                  "initialization_policy": extra["initialization_policy"]}
        write_new(output / "import.json", canonical(result) + b"\n")
        for parent in sorted((p for p in output.rglob("*") if p.is_dir()), key=lambda p: len(p.parts), reverse=True):
            parent.chmod(0o555)
        output.chmod(0o555)
        return result

    def register(self, state, deployment, sha256):
        spec = verify_deployment(deployment, sha256)
        from training_jobs import TrainingJobs
        workflow = Path(spec["deployment"]["workflow_path"])
        raw = read_regular(workflow)
        return TrainingJobs(state).register(workflow, digest(raw))

    def create_cycle(self, state, deployment, sha256, plan, plan_sha256, *, objective=None, import_receipt=None):
        """Create only; existing baseline/evaluator/context gates remain required."""
        spec = verify_deployment(deployment, sha256)
        from training_jobs import TrainingJobs
        from training_cycle import Cycle
        trainer = TrainingJobs(state)
        registered, registered_sha = trainer.workflow(spec["id"])
        require(registered_sha == digest(read_regular(spec["deployment"]["workflow_path"])),
                "Registered workflow differs from this imported backend")
        body = document(pin({"path": str(plan), "sha256": plan_sha256}))
        require(body.get("workflow") == spec["id"], "Cycle selected a different backend")
        if objective is not None:
            record = document(pin(objective))
            require(record.get("schema") == "train-objective-v1" and
                    record.get("state") == "prepared" and
                    record.get("objective") == body.get("objective") and
                    record.get("mentor_model") == body.get("mentor") and
                    record.get("target_model") == spec["model"] and
                    record.get("device_ids") == [spec["device"]],
                    "Cycle does not match the selected prepared objective")
            handoff = record.get("reviewed_import")
            require(type(handoff) is dict and handoff.get("candidate_bytes_verified") is True,
                    "Prepared text has no reviewed corpus handoff")
            require(import_receipt is not None, "An executed reviewed corpus import receipt is required")
            imported = document(pin(import_receipt))
            require(imported.get("schema") == "alora-reviewed-import-receipt-v1" and
                    imported.get("purpose") == "real_training" and
                    imported.get("objective_id") == record["id"] and
                    imported.get("objective_record_sha256") == objective["sha256"] and
                    imported.get("request_sha256") == handoff["request_sha256"] and
                    imported.get("candidate_train_sha256") == handoff["candidate_train_sha256"] and
                    imported.get("manifest_sha256") == spec["dataset"]["manifest"]["sha256"] and
                    imported.get("target_model") == spec["model"] and
                    imported.get("vocab_size") == spec["dataset"]["vocab_size"] and
                    imported.get("max_tokens") == spec["dataset"]["max_tokens"] and
                    imported.get("custody_bytes_verified") is True,
                    "Reviewed objective corpus does not match this exact recovered recipe")
            # Independent evaluator admission remains owned by Cycle.
        elif import_receipt is not None:
            raise ValueError("Import receipt requires its exact prepared objective")
        return Cycle(state, body["id"], trainer=trainer).create(Path(plan), plan_sha256)


BACKENDS = {BACKEND: RecoveredAloraBackend()}


def launcher_source(python):
    """Verify the pinned closure using stdlib before importing any copied code."""
    require(type(python) is str and python.startswith("/") and
            not any(c.isspace() for c in python), "Invalid interpreter launcher path")
    return ("#!" + python + " -I\n" + r'''import hashlib
import json
import os
from pathlib import Path
import stat
import sys

def read(path, maximum):
    path = Path(path)
    if not path.is_absolute() or ".." in path.parts:
        raise ValueError("Non-absolute bootstrap input")
    fd = os.open("/", os.O_PATH | os.O_DIRECTORY | os.O_CLOEXEC)
    try:
        for name in path.parts[1:-1]:
            nxt = os.open(name, os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=fd)
            os.close(fd)
            fd = nxt
        item = os.open(path.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=fd)
    finally:
        os.close(fd)
    with os.fdopen(item, "rb") as source:
        before = os.fstat(source.fileno())
        if not stat.S_ISREG(before.st_mode) or before.st_size > maximum:
            raise ValueError("Invalid bootstrap input")
        raw = source.read(maximum + 1)
        after = os.fstat(source.fileno())
        if len(raw) > maximum or any(getattr(before, key) != getattr(after, key) for key in
                ("st_dev", "st_ino", "st_size", "st_mtime_ns", "st_ctime_ns")):
            raise ValueError("Bootstrap input changed")
        return raw

def boot():
    if len(sys.argv) != 5 or sys.argv[1] != "--spec" or sys.argv[3] != "--spec-sha256":
        raise ValueError("Use the exact registered deployment arguments")
    path = Path(sys.argv[2])
    raw = read(path, 4 * 1024 * 1024)
    if hashlib.sha256(raw).hexdigest() != sys.argv[4]:
        raise ValueError("Deployment changed before import")
    spec = json.loads(raw)
    deployment = spec["deployment"]
    root = Path(deployment["root"])
    if Path(__file__).resolve().parent != root or path != root / "deployment.json":
        raise ValueError("Deployment layout differs")
    if Path(sys.prefix).resolve() != Path(deployment["venv_root"]):
        raise ValueError("Original virtual environment is not active")
    pins = deployment["sources"] + [deployment["python_resolved"], deployment["python_venv_config"]]
    for value in pins:
        if hashlib.sha256(read(value["path"], 64 * 1024 * 1024)).hexdigest() != value["sha256"]:
            raise ValueError("Pinned execution input changed before import")
    required = {str(root / "bridge" / name) for name in
                ("alora_backend.py", "alora_backend_worker.py", "training_worker_client.py")}
    if not required <= {value["path"] for value in pins}:
        raise ValueError("Incomplete worker bridge")
    sys.dont_write_bytecode = True
    sys.path.insert(0, str(root / "bridge"))
    from alora_backend_worker import main
    return main(sys.argv[1:])

if __name__ == "__main__":
    raise SystemExit(boot())
''').encode()


def expected_workflow(spec, spec_pin, executable):
    pins = [spec_pin, spec["config"], spec["profile"], spec["dataset"]["manifest"],
            spec["control_client"], spec["deployment"]["python_resolved"],
            spec["deployment"]["python_venv_config"], *spec["deployment"]["sources"]]
    if spec.get("pilot"):
        pins.append(spec["pilot"])
    unique = {}
    for value in pins:
        require(value["path"] not in unique or unique[value["path"]] == value, "Conflicting input pins")
        unique[value["path"]] = value
    roots = {spec["deployment"]["root"], spec["deployment"]["venv_root"], spec["dataset"]["root"],
             *(str(Path(v["path"]).parent) for v in spec["shards"]),
             str(Path(spec["recovered_backend"]["global_lock"]["path"]).parent)}
    return {"schema": "dulche-independent-workflow-v1", "purpose": "real_training",
            "id": spec["id"], "model": spec["model"], "worker_protocol": "checkpoint-yield-v1",
            "executable": executable, "arguments": ["--spec", spec_pin["path"], "--spec-sha256", spec_pin["sha256"]],
            "cwd": spec["deployment"]["root"], "inputs": [unique[k] for k in sorted(unique)],
            "read_only_roots": sorted(roots), "dataset_manifest": spec["dataset"]["manifest"],
            "dataset_root": spec["dataset"]["root"], "limits": spec["limits"], "device": spec["device"]}


def verify_deployment(path, sha256, *, runtime=True):
    path = Path(path)
    spec_pin = {"path": str(path), "sha256": sha256}
    spec = document(pin(spec_pin, 4 * 1024 * 1024))
    meta, deployment = spec["recovered_backend"], spec["deployment"]
    require(spec["schema"] == meta["schema"] == DEPLOYMENT and meta["backend"] == BACKEND,
            "Unknown imported backend")
    root = Path(deployment["root"])
    require(path == root / "deployment.json" and meta["execution_mode"] == "rtx-only"
            and spec["device"] == RTX and deployment["workflow_path"] == str(root / "workflow.json"),
            "Imported backend layout or device changed")
    receipt = document(read_regular(root / "import.json"))
    require(receipt["deployment"] == spec_pin and not meta["missing"] and meta["model_content_proof"],
            "Incomplete import or independent full-model proof still missing")
    for value in deployment["sources"]:
        pin(value)
    resolved, venv = check_runtime({"python": spec["python"], "pyvenv_cfg": meta["pyvenv_cfg"],
                                    "distribution_lock": meta["distribution_lock"]}, inspect=runtime)
    require(resolved == deployment["python_resolved"] and venv == deployment["venv_root"],
            "Imported interpreter identity changed")
    verify_content_proof(meta["original_identity_source"], meta["model_content_proof"])
    require(pin(meta["original_identity"]) == pin(meta["original_identity_source"]),
            "Retained original model identity differs")
    require(digest(read_regular(root / "workflow.json")) == receipt["workflow"]["sha256"],
            "Workflow changed after import")
    expected = expected_workflow(spec, spec_pin, receipt["executable"])
    require(document(pin(receipt["workflow"])) == expected, "Registered workflow structure differs")
    pin(receipt["executable"])
    require(file_stat(Path(meta["global_lock"]["path"]).stat()) == meta["global_lock"]["stat"],
            "Shared training lock was replaced")
    return spec


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    prepare = sub.add_parser("prepare")
    prepare.add_argument("--request", required=True, type=Path)
    prepare.add_argument("--sha256", required=True)
    prepare.add_argument("--output", required=True, type=Path)
    verify = sub.add_parser("verify")
    verify.add_argument("--deployment", required=True, type=Path)
    verify.add_argument("--sha256", required=True)
    args = parser.parse_args(argv)
    if args.command == "prepare":
        result = BACKENDS[BACKEND].prepare(args.request, args.sha256, args.output)
    else:
        spec = verify_deployment(args.deployment, args.sha256)
        result = {"backend": BACKEND, "workflow": spec["id"], "admission_ready": True,
                  "gpu_qualified": False, "training_started": False}
    print(json.dumps(result, indent=2, sort_keys=True))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
