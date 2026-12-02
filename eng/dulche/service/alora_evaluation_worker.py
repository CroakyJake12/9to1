"""Execute a pinned native CPU evaluation inside an existing Cycle gate lease."""
from __future__ import annotations

import contextlib
import fcntl
import http.client
import importlib.abc
import importlib.metadata
import importlib.util
import io
import json
import os
from pathlib import Path
import platform
import re
import socket
import sqlite3
import stat
import sys
import time
import types
from urllib.parse import quote

import alora_backend as backend
from alora_backend_worker import open_shared_lock, configure_caches
import alora_evaluation as contract

require = backend.require


class LocalHTTP(http.client.HTTPConnection):
    def __init__(self, path):
        super().__init__("localhost",timeout=5)
        self.path = path

    def connect(self):
        self.sock = socket.socket(socket.AF_UNIX,socket.SOCK_STREAM)
        self.sock.settimeout(self.timeout)
        self.sock.connect(self.path)


def window_status(path):
    connection = LocalHTTP(path)
    try:
        connection.request("GET","/v1/resources/training-window")
        response = connection.getresponse()
        raw = response.read(1024*1024+1)
        require(response.status == 200 and len(raw) <= 1024*1024,
                "Current evaluation resource window is unavailable")
        return backend.document(raw)
    finally:
        connection.close()


def stop_state(directory):
    path = Path(directory)/"service.sqlite3"
    fd = backend.directory(path.parent)
    try:
        before = os.stat(path.name,dir_fd=fd,follow_symlinks=False)
        require(stat.S_ISREG(before.st_mode) and before.st_uid == os.getuid(),
                "Dulche stop-state owner changed")
        with contextlib.closing(sqlite3.connect("file:"+quote(str(path),safe="/")+"?mode=ro",uri=True,timeout=2)) as db:
            rows = dict(db.execute("SELECT k,value FROM config WHERE k IN ('stop_all','stop_generation')"))
        after = os.stat(path.name,dir_fd=fd,follow_symlinks=False)
        require((before.st_dev,before.st_ino) == (after.st_dev,after.st_ino),
                "Dulche stop-state file was replaced")
    finally:
        os.close(fd)
    stopped = json.loads(rows.get("stop_all","false"))
    generation = json.loads(rows.get("stop_generation","0"))
    require(type(stopped) is bool and type(generation) is int and generation >= 0,
            "Dulche Stop state is invalid")
    return stopped,generation


class Lease:
    def __init__(self, config, gate, folder, *, window=window_status, stopped=stop_state, clock=time.time):
        self.config,self.gate,self.folder = config,gate,Path(folder)
        self.window,self.stopped,self.clock = window,stopped,clock
        self.last = None
        self.deadline = gate["evaluation_deadline_epoch"]

    def check(self, *, force=False):
        now = self.clock()
        require(now < self.deadline, "Independent evaluation deadline elapsed")
        require(not (self.folder.parent.parent/"pause.json").exists(),
                "Cycle evaluation was explicitly paused")
        if not force and self.last is not None and now-self.last < 1:
            return
        stopped,generation = self.stopped(self.config["state_directory"])
        require(not stopped and generation == self.gate["stop_generation"],
                "Independent evaluation was stopped")
        value = self.window(self.config["api_socket"])
        require(value.get("owner") == self.gate["resource_window_owner"] and
                value.get("phase") == "held" and value.get("release_valid") is True and
                not value.get("direct_inference_waiting") and not value.get("broker_inference_waiting"),
                "Evaluation resource lease is no longer exclusively released")
        models = value.get("models")
        require(type(models) is list and len(models) == len(self.gate["resource_models"]) and
                all(type(row) is dict for row in models) and {row.get("id") for row in models} ==
                set(self.gate["resource_models"]), "Evaluation window omitted a declared model")
        for row in models:
            if row.get("prior_state") == "loaded":
                require((row.get("release") or {}).get("release_verified") is True,
                        "Mentor allocation release has not been independently verified")
        self.last = now


class FrozenSources(importlib.abc.MetaPathFinder,importlib.abc.Loader):
    """Import the verified donor Python bytes, without a second path read."""
    def __init__(self,spec):
        root = Path(spec["deployment"]["root"])
        self.modules = {}
        for pin in spec["deployment"]["sources"]:
            path = Path(pin["path"])
            if path.suffix != ".py":
                continue
            if path.is_relative_to(root/"trainer/source"):
                parts = list(path.relative_to(root/"trainer/source").with_suffix("").parts)
                package = parts[-1] == "__init__"
                if package:
                    parts.pop()
                name = ".".join(parts)
            elif path.parent == root/"trainer" and path.stem == "identity_migration":
                name,package = path.stem,False
            else:
                continue
            require(name not in self.modules and name not in sys.modules,
                    "Evaluation inherited a foreign donor module")
            self.modules[name] = (pin,backend.pin(pin),package)

    def find_spec(self,fullname,path=None,target=None):
        if fullname in self.modules:
            return importlib.util.spec_from_loader(fullname,self,is_package=self.modules[fullname][2])
        if fullname == "alora" or fullname.startswith("alora.") or fullname == "custody" or fullname.startswith("custody."):
            raise ImportError("Donor module is outside the admitted source closure: "+fullname)
        return None

    def create_module(self,spec):
        return None

    def exec_module(self,module):
        pin,raw,package = self.modules[module.__name__]
        module.__file__ = pin["path"]
        if package:
            module.__path__ = [str(Path(pin["path"]).parent)]
        exec(compile(raw,pin["path"],"exec"),module.__dict__)


def compile_native(raw, path, *, progress=False):
    require(backend.digest(raw) == contract.NATIVE_SHA, "Unreviewed native evaluator bytes")
    text = raw.decode()
    text = backend.replace_once(text, "lock = (run_dir / lock_name).open('a+')",
                                "lock = acquire_shared_lock()")
    text = backend.replace_once(text,
        "    if identity['dataset_manifest_sha256'] != spec['dataset']['manifest']['sha256'] or identity['profile_sha256'] != spec['profile_record_sha256']:\n        raise ValueError('Checkpoint belongs to a different dataset/profile')",
        "    validate_checkpoint_identity(identity, checkpoint_sha, spec)")
    text = backend.replace_once(text, "    raw = path.read_bytes()",
                                "    raw = read_evaluation_bytes(path, entry)")
    text = backend.replace_once(text,
        "if model.alora_loader_report.get(key) != expected_loader.get(key):",
        "if model.alora_loader_report.get(key) != expected_loader.get(key) and not (key == 'backend_source_sha256' and accept_reviewed_backend_source(model.alora_loader_report, expected_loader)):")
    if progress:
        from alora_evaluation_progress import instrument
        text = instrument(text)
    module = types.ModuleType("_dulche_native_evaluation")
    module.__file__ = str(path)
    exec(compile(text,str(path),"exec"),module.__dict__)
    return module,{"original_sha256":contract.NATIVE_SHA,"compiled_sha256":backend.digest(text.encode()),
                   "repairs":["original-shared-training-lock","explicit-seed-versus-candidate-evaluation-identity",
                              "bounded-verified-evaluation-bytes", "exact-imported-seed-source-compatibility-callback"] +
                             (["original-decoded-cache-and-exact-validation-prefix-bookkeeping"] if progress else []),
                   "model_math_changed":False}


def inspect_snapshot(snapshot,checkpoint,spec,profile,torch,state_sha):
    require(type(snapshot) is dict and snapshot.get("schema") == 1 and
            snapshot.get("kind") == "alora-training" and snapshot.get("purpose") == "real_training" and
            snapshot.get("failed") is False and snapshot.get("updates") == checkpoint["native_updates"] and
            type(snapshot.get("updates")) is int and snapshot["updates"] > 0 and
            snapshot.get("cursor") == snapshot["updates"],
            "Native checkpoint success state or exact counters differ")
    identity = snapshot.get("identity")
    require(type(identity) is dict and identity.get("base_model_sha256") == profile.base_model_sha256 and
            identity.get("expert_budget_per_layer") == spec["settings"]["experts_per_layer"],
            "Checkpoint base/profile expert budget differs")
    if checkpoint["kind"] == "imported-seed":
        require(checkpoint["sha256"] == spec["recovered_backend"]["checkpoint"]["sha256"] and
                checkpoint["native_updates"] == spec["recovered_backend"]["checkpoint"]["steps"],
                "Evaluation baseline is not the exact imported seed")
    else:
        require(identity.get("dataset_manifest_sha256") == spec["dataset"]["manifest"]["sha256"] and
                identity.get("profile_sha256") == spec["profile_record_sha256"],
                "Candidate belongs to another training dataset/profile")
    selected = profile.select(spec["settings"]["experts_per_layer"],require_all_categories=False)
    plan = identity.get("plan",{})
    require(set(plan) == set(selected) and
            all(plan[name].get("experts") == list(ids) and
                plan[name].get("rank") == spec["settings"]["rank"] and
                plan[name].get("alpha") == spec["settings"]["alpha"] for name,ids in selected.items()),
            "Checkpoint selected-expert plan differs from the retained activation profile")
    adapters = snapshot.get("adapters")
    order = identity.get("parameter_order")
    require(type(adapters) is dict and adapters and type(order) is list and
            len(order) == len(set(order)) == len(adapters) and set(order) == set(adapters),
            "Checkpoint adapter parameter identities differ")
    for value in adapters.values():
        require(isinstance(value,torch.Tensor) and value.device.type == "cpu" and
                value.is_floating_point() and bool(torch.isfinite(value).all()),
                "Checkpoint contains a nonfinite or non-CPU adapter")
    optimizer = snapshot.get("optimizer")
    require(type(optimizer) is dict and set(optimizer) == {"state","param_groups"} and
            type(optimizer["state"]) is dict and type(optimizer["param_groups"]) is list and
            len(optimizer["param_groups"]) == 1 and
            optimizer["param_groups"][0].get("params") == list(range(len(order))),
            "Checkpoint Adam parameter groups differ")
    from alora.session import _finite
    require(_finite(optimizer), "Checkpoint optimizer state is nonfinite")
    slots = {}
    for index,item in optimizer["state"].items():
        require(type(index) is int and 0 <= index < len(order) and type(item) is dict and
                set(item) == {"step","exp_avg","exp_avg_sq"}, "Checkpoint Adam slot is invalid")
        parameter = adapters[order[index]]
        for key in ("exp_avg","exp_avg_sq"):
            value = item[key]
            require(isinstance(value,torch.Tensor) and value.device.type == "cpu" and
                    value.shape == parameter.shape and value.dtype == parameter.dtype,
                    "Checkpoint Adam tensor is incompatible")
        step = item["step"]
        require(isinstance(step,torch.Tensor) and step.device.type == "cpu" and step.ndim == 0 and
                step.is_floating_point() and 1 <= step.item() <= snapshot["updates"] and
                step.item() == int(step.item()) and not bool((item["exp_avg_sq"] < 0).any()),
                "Checkpoint Adam step or second moment is invalid")
        slots[order[index]] = int(step.item())
    require(slots and snapshot.get("optimizer_slots") == slots, "Checkpoint optimizer slot coverage differs")
    rng = snapshot.get("torch_cpu_rng")
    require(isinstance(rng,torch.Tensor) and rng.device.type == "cpu" and rng.dtype == torch.uint8,
            "Checkpoint CPU RNG is malformed")
    torch.Generator(device="cpu").set_state(rng)  # Validation only; never changes process RNG.
    return {"native_updates":snapshot["updates"],"identity_sha256":backend.digest(backend.canonical(identity)),
            "parameter_sha256":state_sha({"adapters":adapters}),
            "optimizer_state_sha256":state_sha({"optimizer":optimizer}),
            "inspection":"data-only native snapshot; finite CPU adapters/Adam, slot/counter/CPU-RNG validation",
            "cuda_rng_restored":False,"training_identity":identity}


def load_checkpoint(checkpoint,spec,output,profile,lease):
    lease.check(force=True)
    maximum = spec["limits"]["max_checkpoint_bytes"]
    raw = backend.pin(contract.pin_only(checkpoint),maximum)
    from custody import ArtifactStore
    from custody.snapshot import load_snapshot
    import torch
    from identity_migration import state_sha
    require(not torch.cuda.is_initialized(), "CPU evaluation inherited initialized CUDA")
    store = ArtifactStore(output/"checkpoint-custody")
    plan = {"purpose":"independent_evaluation","source":contract.pin_only(checkpoint)}
    run = store.create_run("Inspect the exact independently supervised checkpoint",plan)
    attempt = store.begin_attempt(run,plan)
    reference = store.publish(attempt,"admitted.snapshot","segment_checkpoint",
                              io.BytesIO(raw),max_bytes=maximum)
    require(reference.sha256 == checkpoint["sha256"] and reference.size_bytes == len(raw),
            "Evaluation custody import changed checkpoint bytes")
    snapshot = load_snapshot(store,reference,max_bytes=maximum)
    proof = inspect_snapshot(snapshot,checkpoint,spec,profile,torch,state_sha)
    return snapshot,proof


def export_adapter(snapshot,checkpoint,spec_pin,output,*,retained_seed_adapter=None):
    from safetensors.torch import load, save_file
    target = output/"adapter.safetensors"
    require(not target.exists(), "Refuse to replace an evaluation adapter")
    if retained_seed_adapter is None:
        save_file({name:value.contiguous() for name,value in snapshot["adapters"].items()},str(target),
                  metadata={"format":"alora-selected-experts-v1","checkpoint_sha256":checkpoint["sha256"]})
    else:
        from alora_evaluation_compat import SEED_SHA, ADAPTER_SHA
        import torch
        require(checkpoint.get("kind") == "imported-seed" and checkpoint["sha256"] == SEED_SHA
                and retained_seed_adapter["sha256"] == ADAPTER_SHA,
                "Retained adapter is not the exact imported seed export")
        raw = backend.pin(retained_seed_adapter,16*1024*1024)
        tensors = load(raw)
        require(set(tensors) == set(snapshot["adapters"]) and all(
            tensors[name].device.type == "cpu" and tensors[name].shape == value.shape
            and tensors[name].dtype == value.dtype and torch.equal(tensors[name],value)
            for name,value in snapshot["adapters"].items()),
            "Retained seed adapter tensors differ from the exact checkpoint")
        backend.write_new(target,raw,0o400)
    os.chmod(target,0o400)
    adapter = {"path":str(target),"sha256":backend.digest(backend.read_regular(target))}
    metadata = {"schema":1,"format":"alora-selected-experts-v1","sha256":adapter["sha256"],
                "base_spec_sha256":spec_pin["sha256"],"checkpoint_sha256":checkpoint["sha256"],
                "identity":snapshot["identity"],"optimizer_updates":snapshot["updates"],
                "purpose":"read-only evaluation export; original training identity preserved"}
    meta = backend.write_new(output/"adapter.metadata.json",backend.canonical(metadata)+b"\n")
    return adapter,meta


def evaluate_one(config,spec,spec_pin,checkpoint,expected,output,lease,profile):
    backend.make_directory(output)
    snapshot,proof = load_checkpoint(checkpoint,spec,output,profile,lease)
    if config.get("seed_source_compatibility") is not None and checkpoint.get("kind") == "imported-seed":
        from alora_evaluation_compat import verify as verify_compatibility
        retained,_ = verify_compatibility(config["seed_source_compatibility"],spec,spec_pin)
        adapter,metadata = export_adapter(snapshot,checkpoint,spec_pin,output,
                                          retained_seed_adapter=retained["adapter"])
    else:
        adapter,metadata = export_adapter(snapshot,checkpoint,spec_pin,output)
    raw = backend.pin(config["native_evaluator"],4*1024*1024)
    extended = "cpu_decoded_cache" in config or "validation_continuation" in config
    native,repairs = compile_native(raw,config["native_evaluator"]["path"], progress=extended)
    progress = None
    if extended:
        from alora_evaluation_progress import Progress
        progress = Progress(config,spec,spec_pin,checkpoint,adapter,expected,lease)
        native.install_evaluation_cache = progress.install
        native.resume_evaluation_prefix = progress.prefix
        native.evaluation_row_started = progress.row_started
        native.evaluation_row_completed = progress.row_completed
        original_atomic = native.atomic_json
        def observed_atomic(path, value):
            if Path(path).name in ("result.json", "telemetry.json"):
                value = {**value,"evaluation_progress":progress.evidence()}
            return original_atomic(path,value)
        native.atomic_json = observed_atomic
    lock = None
    def acquire():
        nonlocal lock
        require(lock is None,"Evaluation shared lock is already owned")
        lease.check(force=True)
        lock = open_shared_lock(spec["recovered_backend"]["global_lock"])
        return lock
    native.acquire_shared_lock = acquire
    def identity(value,checksum,ignored_spec):
        require(value == snapshot["identity"] and checksum == checkpoint["sha256"],
                "Native evaluator substituted checkpoint identity")
        # inspect_snapshot already checked the exact immutable seed or the current
        # candidate. Seed history is preserved; evaluating it on new data does not
        # relabel the corpus on which it was trained.
    native.validate_checkpoint_identity = identity
    source_compatibility = []
    def accept_source(reported, expected_loader):
        reference = config.get("seed_source_compatibility")
        if reference is None:
            return False
        from alora_evaluation_compat import accept
        lease.check(force=True)
        evidence = accept(reference, spec, spec_pin, checkpoint, adapter, reported, expected_loader)
        source_compatibility.append(evidence)
        return True
    native.accept_reviewed_backend_source = accept_source
    native.pinned_json = lambda pin: backend.document(backend.pin(contract.pin_only(pin)))
    native.digest = lambda path: backend.digest(backend.read_regular(Path(path)))
    def evaluation_bytes(path, entry):
        lease.check(force=True)
        require({"path":str(path),"sha256":entry["sha256"]} == expected["file"] and
                entry["size_bytes"] == expected["size_bytes"], "Native split differs from admitted metadata")
        raw = backend.pin(expected["file"])
        require(len(raw) == expected["size_bytes"], "Evaluation split size changed")
        lease.check(force=True)
        return raw
    native.read_evaluation_bytes = evaluation_bytes
    repairs["runtime_bindings"] = [
        "verified-byte donor imports", "original CPU resource guard plus live Cycle lease",
        "bounded nofollow JSON and digests", "pinned readonly GGUF residency trimmer",
        "preserved imported-seed or current candidate training identity"]
    original_guard = native.ResourceGuard
    class Guard(original_guard):
        def __init__(self,*args,**kwargs):
            super().__init__(*args,**kwargs)
            require(self.device == "cpu" and not kwargs.get("concurrent_cpu",False),
                    "Independent gate permits only exclusive native CPU evaluation")
            self.min_available_mib = max(self.min_available_mib,spec["limits"]["min_free_ram_mib"])
            self.max_rss_mib = min(self.max_rss_mib,spec["limits"]["ram_mib"])
        def __call__(self,**kwargs):
            lease.check()
            return super().__call__(**kwargs)
    native.ResourceGuard = Guard
    def trimmer(weights):
        root = Path(spec["deployment"]["root"])/"trainer/performance"
        inputs = {p["path"]:p for p in spec["deployment"]["sources"]}
        pin = inputs[str(root/"rss_trim.py")]
        proof_pin = inputs[str(root/"rss-trim-proof.json")]
        provenance = backend.document(backend.pin(proof_pin))
        source = backend.pin(pin)
        require(pin["sha256"] == native.RSS_TRIM_SHA and provenance.get("passed") is True and
                provenance.get("source_sha256") == pin["sha256"] and
                provenance.get("source_identity") == weights.source_identity,
                "Native read-only residency source/proof changed")
        module = types.ModuleType("_dulche_evaluation_trim")
        module.__file__ = pin["path"]
        exec(compile(source,pin["path"],"exec"),module.__dict__)
        return module.ReadonlyGGUFResidencyTrimmer(weights),{
            "source_sha256":pin["sha256"],"proof_sha256":proof_pin["sha256"],
            "scope":"Original read-only GGUF mapping trim; adapter/optimizer buffers unchanged"}
    native.residency_trimmer = trimmer
    remaining = min(config["max_wall_seconds"],int(lease.deadline-lease.clock()))
    require(remaining > 0,"No native evaluation time remains")
    args = ["--run-dir",str(output),"--source",str(Path(spec["deployment"]["root"])/"trainer/source"),
            "--spec",spec_pin["path"],"--spec-sha256",spec_pin["sha256"],
            "--adapter",adapter["path"],"--adapter-metadata",metadata["path"],
            "--output",str(output/"native"),"--device","cpu","--split",expected["split"],
            "--limit","0","--skip-generation","--wall-seconds",str(remaining)]
    if expected["projection"] is not None:
        args += ["--evaluation-manifest",expected["projection"]["path"],
                 "--evaluation-manifest-sha256",expected["projection"]["sha256"]]
    lease.check(force=True)
    dispatch = contextlib.nullcontext()
    if "cpu_reference_dispatch" in config:
        from alora_cpu_reference import installed as cpu_reference
        dispatch = cpu_reference(config["cpu_reference_dispatch"], config["runtime"])
    try:
        with dispatch as dispatch_evidence:
            require(native.main(args) == 0,"Native evaluator did not complete")
        if dispatch_evidence is not None:
            repairs["cpu_reference_dispatch"] = dispatch_evidence
    finally:
        try:
            if progress is not None:
                repairs["evaluation_progress"] = progress.evidence()
                progress.close()
        finally:
            if lock is not None:
                lock.close()
    lease.check(force=True)
    backend.pin(contract.pin_only(checkpoint),spec["limits"]["max_checkpoint_bytes"])
    if source_compatibility:
        repairs["backend_source_compatibility"] = source_compatibility
    result_path = output/"native/result.json"
    raw = backend.read_regular(result_path,8*1024*1024)
    result = backend.document(raw)
    measured = contract.native_result(result,expected,checkpoint,spec_pin,adapter,config["max_rows"])
    return measured,proof,{"native_result":{"path":str(result_path),"sha256":backend.digest(raw)},
                           "adapter":adapter,"adapter_metadata":metadata,"source_repairs":repairs,
                           "checkpoint":contract.pin_only(checkpoint)}


def _owned_stage_lock(folder):
    parent = backend.directory(folder)
    try:
        fd = os.open("native-evaluation.lock",os.O_RDWR|os.O_CREAT|os.O_NOFOLLOW|os.O_CLOEXEC,
                     0o600,dir_fd=parent)
    finally:
        os.close(parent)
    try:
        require(stat.S_ISREG(os.fstat(fd).st_mode),"Invalid evaluation stage lock")
        fcntl.flock(fd,fcntl.LOCK_EX|fcntl.LOCK_NB)
    except BaseException:
        os.close(fd)
        raise
    return os.fdopen(fd,"rb")


def reserve_heldout(folder, gate, checkpoint, spec_pin, config_pin):
    """Retain first-consumption identity across explicit archived gate retries.

    Only this gate folder is writable. Earlier final-stage markers are read
    through no-follow descriptors and pinned as retained evidence. Repeating
    the same immutable measurement does not acquire fresh held-out status.
    """
    binding = {"cycle":gate["cycle"],"benchmark_sha256":gate["benchmark_sha256"],
               "checkpoint_sha256":checkpoint["sha256"],"workflow_sha256":gate["workflow_sha256"],
               "deployment":spec_pin,"configuration":config_pin,
               "custody":contract.pin_only(gate["heldout_custody"])}
    prior,first_ids = [],set()
    parent = backend.directory(folder.parent)
    try:
        # Current backend traversal intentionally returns O_PATH descriptors.
        # Directory enumeration needs a readable fd, without broadening writes.
        readable = os.open(".",os.O_RDONLY|os.O_DIRECTORY|os.O_NOFOLLOW|os.O_CLOEXEC,dir_fd=parent)
        os.close(parent)
        parent = readable
        with os.scandir(parent) as entries:
            for index,entry in enumerate(entries):
                require(index < 2048,"Retained gate history exceeds the bounded review limit")
                if entry.name == folder.name or not re.fullmatch(
                        r"[0-9]{4}-final(?:-attempt-[A-Za-z0-9_.-]{1,128})?",entry.name):
                    continue
                require(entry.is_dir(follow_symlinks=False),"Final-stage history is not an owned ordinary directory")
                path = folder.parent/entry.name/"heldout-consumption.json"
                try:
                    raw = backend.read_regular(path,4*1024*1024)
                except FileNotFoundError:
                    continue
                previous = backend.document(raw)
                require(previous.get("schema") == "dulche-heldout-consumption-v1" and
                        previous.get("binding") == binding,
                        "Held-out history belongs to another candidate or evaluation contract; fresh independent custody required")
                first_ids.add(contract.name(previous.get("first_request_id")))
                prior.append({"path":str(path),"sha256":backend.digest(raw)})
    finally:
        os.close(parent)
    require(len(first_ids) <= 1,"Held-out first-consumption histories disagree")
    first = next(iter(first_ids)) if first_ids else gate["request_id"]
    consumption = {"schema":"dulche-heldout-consumption-v1","binding":binding,
                   "request_id":gate["request_id"],"first_request_id":first,
                   "prior":sorted(prior,key=lambda ref:ref["path"])}
    path = folder/"heldout-consumption.json"
    repeated = path.exists()
    if repeated:
        require(contract.read_document(path) == consumption,
                "Held-out stage consumption differs; independent review required")
        pin = {"path":str(path),"sha256":backend.digest(backend.read_regular(path))}
    else:
        pin = backend.write_new(path,backend.canonical(consumption)+b"\n",0o400)
    return {"marker":pin,"first_request_id":first,"retained_stage_count":len(prior)+1,
            "same_candidate_retry":bool(prior) or repeated,
            "fresh_unseen_assessment":not prior and not repeated}


def process_identity():
    pid = os.getpid()
    raw = backend.read_regular(Path("/proc")/str(pid)/"stat", 65536).decode()
    fields = raw.rsplit(") ",1)[1].split()
    ticks = int(fields[19])
    require(ticks > 0, "Evaluator process start identity is unavailable")
    return {"pid":pid,"starttime_ticks":ticks,"process_stop_verified":False}


def run(config_pin,request_path,receipt_path,*,executable):
    config = contract.configuration(config_pin)
    gate,cycle,folder = contract.owner_documents(config,request_path,receipt_path,executable)
    lease = Lease(config,gate,folder)
    lease.check(force=True)
    execution = process_identity()
    with _owned_stage_lock(folder):
        require(not Path(receipt_path).exists(),"An evaluation receipt already exists; Cycle must consume it")
        spec,spec_pin,_ = contract.registered_backend(config,gate)
        runtime = config["runtime"]
        observed = {d.metadata["Name"]:d.version for d in importlib.metadata.distributions()}
        require(platform.python_version() == "3.12.3" and Path(sys.prefix).resolve() == Path(runtime["venv_root"]) and
                backend.normalized_distributions(observed) ==
                backend.normalized_distributions(backend.document(backend.pin(runtime["distribution_lock"]))),
                "Active evaluation runtime differs from the recovered environment")
        expected = contract.benchmark(gate,spec,config["max_rows"])
        checkpoint,parent = contract.selected_checkpoint(config,gate,cycle,spec)
        folder_name = "native-"+gate["request_id"]
        output = next((folder/(folder_name+"-"+str(i)) for i in range(3)
                       if not (folder/(folder_name+"-"+str(i))).exists()),None)
        require(output is not None,"Bounded evaluation retries exhausted; partial evidence retained")
        backend.make_directory(output)
        configure_caches(output)
        os.environ["CUDA_VISIBLE_DEVICES"] = ""
        consumption = (reserve_heldout(folder,gate,checkpoint,spec_pin,config_pin)
                       if gate["stage"] == "final" else None)
        if expected["source_evidence"] is not None:
            backend.pin(expected["source_evidence"])
        proof = backend.verify_content_proof(spec["recovered_backend"]["original_identity_source"],
                                             spec["recovered_backend"]["model_content_proof"])
        token = backend.PORTABILITY.set(proof)
        finder = FrozenSources(spec)
        sys.meta_path.insert(0,finder)
        try:
            from alora.profile import ActivationProfiler
            profile = ActivationProfiler.from_record(backend.document(backend.pin(spec["profile"])),
                                                       expected_sha256=spec["profile_record_sha256"])
            measured,inspection,details = evaluate_one(config,spec,spec_pin,checkpoint,expected,
                                                       output/"candidate",lease,profile)
            prior_proof = None
            if parent is not None:
                backend.make_directory(output/"parent")
                _,prior_proof = load_checkpoint(parent,spec,output/"parent",profile,lease)
            final_baseline = None
            if gate["stage"] == "final":
                seed = spec["recovered_backend"]["checkpoint"]
                seed = {**contract.pin_only(seed),"native_updates":seed["steps"],"steps":0,"kind":"imported-seed"}
                baseline,_,seed_details = evaluate_one(config,spec,spec_pin,seed,expected,
                                                        output/"seed-baseline",lease,profile)
                final_baseline = baseline["loss"]
                details["same_split_seed_baseline"] = seed_details
                measured["heldout_custody_verified"] = expected["previously_unseen"]
            optimizer = {}
            if prior_proof is not None:
                optimizer = {"updates":checkpoint["steps"]-parent["steps"],
                             "optimizer_state_sha256":inspection["optimizer_state_sha256"],
                             "parameter_before_sha256":prior_proof["parameter_sha256"],
                             "parameter_after_sha256":inspection["parameter_sha256"]}
            evidence = {"schema":contract.EVIDENCE,"request":contract.pin_only({
                            "path":str(request_path),"sha256":backend.digest(backend.read_regular(request_path))}),
                        "configuration":config_pin,"workflow_sha256":gate["workflow_sha256"],
                        "deployment":spec_pin,"measurement":measured,"benchmark":expected,
                        "checkpoint_inspection":inspection,"parent_inspection":prior_proof,
                        "native":details,"model_content_proof_sha256":proof["proof_sha256"],
                        "final_same_split_seed_loss":final_baseline,"heldout_consumption":consumption,
                        "scope":contract.SCOPE,
                        "execution_device":"cpu","gpu_qualified":False,"promotion_policy":"manual",
                        "mentor_review_performed":False, "execution":execution}
            evidence_pin = backend.write_new(output/"evidence.json",backend.canonical(evidence)+b"\n",0o400)
            previous = gate.get("mentor_context")
            if previous is not None:
                backend.pin(contract.pin_only(previous))
            context = {"schema":"dulche-evaluation-context-v1","cycle":gate["cycle"],
                       "objective":gate["objective"],"previous_context":previous,"evidence":evidence_pin,
                       "measured_loss":measured["loss"],"score":-measured["loss"],"scope":contract.SCOPE,
                       "checkpoint":contract.pin_only(checkpoint),"mentor_review_pending":True,
                       "promotion_policy":"manual"}
            context_pin = backend.write_new(output/"mentor-context.json",backend.canonical(context)+b"\n",0o400)
            result = contract.receipt(gate,measured,optimizer,evidence_pin,context_pin,
                                      execution=execution, final_baseline=final_baseline)
            lease.check(force=True)
            require(not __import__("torch").cuda.is_initialized(),"Independent CPU gate unexpectedly initialized CUDA")
            backend.write_new(receipt_path,backend.canonical(result)+b"\n",0o400)
            return result
        finally:
            sys.meta_path.remove(finder)
            backend.PORTABILITY.reset(token)
