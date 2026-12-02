"""Exact donor cache and validation-prefix continuation for native CPU evaluation.

This is a bridge around the pinned evaluator, not another evaluator. It never
changes row contents, decoder/head math, resource admission, or final holdout
custody. An incomplete prefix is evidence of completed work, never a gate pass.
"""
from __future__ import annotations

import copy
import math
from pathlib import Path
import re
import time
import types

import alora_backend as backend

CACHE = "dulche-native-evaluation-cache-v1"
CONTINUATION = "dulche-native-validation-continuation-v1"
PROGRESS = "dulche-native-evaluation-progress-v1"
CACHE_SHA = "b302e702cfa34988548ba42fc547910af9f83b0b445b80117aa9759209ae8b16"
# The first retained trained-prefix producer predates this opt-in bridge.
LEGACY_WORKER = "9a381ac4b838bf2a47e5c710868cbfaf08736387f076da14c0566dafbb93c620"
LEGACY_CONTRACT = "25e080a9a7767659c7f6657b9a2d721438049d224125ef2f3ab711ce72c50ac4"
# Exact installed producer before the full-prefix publication repair. Its
# validated row math is unchanged; only a zero-new-row publication was missing.
PREVIOUS_PROGRESS = "06262b171e6c8ba9fe08a746e5a816e6ff8237208f5623968075ecb4e3e9e9df"
SETTINGS = {"regular_bytes": 4 << 30, "expert_bytes": 8 << 30,
            "min_available_ram_bytes": 20 << 30, "max_process_rss_bytes": 44 << 30,
            "skip_tensor_names": []}
require = backend.require


def _pin(value):
    require(type(value) is dict and set(value) == {"path", "sha256"} and
            type(value["path"]) is str and Path(value["path"]).is_absolute() and
            ".." not in Path(value["path"]).parts and
            type(value["sha256"]) is str and backend.SHA.fullmatch(value["sha256"]),
            "Expected an exact bounded artifact pin")
    return value


def _document(reference, maximum=4*1024*1024):
    return backend.document(backend.pin(_pin(reference), maximum))


def _source_map(config):
    sources = config.get("sources")
    require(type(sources) is list and 4 <= len(sources) <= 8, "Evaluator source closure is invalid")
    result = {}
    root = Path(config["root"])
    for reference in sources:
        _pin(reference)
        path = Path(reference["path"])
        require(path.parent == root and path.name not in result,
                "Evaluator source location or membership changed")
        backend.pin(reference, 4*1024*1024)
        result[path.name] = reference["sha256"]
    return result


def _cache_source(spec):
    expected = Path(spec["deployment"]["root"])/"trainer/performance/decoded_cache.py"
    sources = [p for p in spec["deployment"]["sources"] if Path(p["path"]) == expected]
    require(len(sources) == 1 and sources[0]["sha256"] == CACHE_SHA,
            "The registered deployment lacks the exact original decoded cache")
    return _pin(sources[0])


def _cache_limits(spec):
    require(spec["limits"]["ram_mib"] * 1024**2 >= SETTINGS["max_process_rss_bytes"] and
            spec["limits"]["min_free_ram_mib"] * 1024**2 <= SETTINGS["min_available_ram_bytes"],
            "This deployment needs a separately reviewed tighter cache profile")


def prepare_cache(policy, spec, output):
    require(policy == {"schema": CACHE}, "Unsupported decoded-cache opt-in")
    reference = _cache_source(spec)
    raw = backend.pin(reference, 4*1024*1024)
    _cache_limits(spec)
    output = Path(output)
    backend.make_directory(output)
    value = {"schema": CACHE, "original": reference,
             "retained": backend.write_new(output/"decoded_cache.py", raw),
             "settings": copy.deepcopy(SETTINGS),
             "math_changed": False, "execution_device": "cpu"}
    return backend.write_new(output/"cache.json", backend.canonical(value)+b"\n")


def verify_cache(reference, spec=None):
    value = _document(reference)
    backend.fields(value, ("schema", "original", "retained", "settings", "math_changed", "execution_device"))
    require(value["schema"] == CACHE and value["settings"] == SETTINGS and
            value["math_changed"] is False and value["execution_device"] == "cpu" and
            _pin(value["original"])["sha256"] == CACHE_SHA and
            value["retained"] == {"path": str(Path(reference["path"]).parent/"decoded_cache.py"),
                                  "sha256": CACHE_SHA},
            "Decoded-cache source, scope or original resource safeguards differ")
    current = None
    if spec is not None:
        current = _cache_source(spec)
        _cache_limits(spec)
    raw = backend.pin(value["original"], 4*1024*1024)
    require(backend.pin(value["retained"], 4*1024*1024) == raw, "Retained cache bytes differ")
    if current is not None:
        require(backend.pin(current, 4*1024*1024) == raw, "Deployment cache bytes differ from original authority")
    return value, raw


def semantics(config):
    """Content identities that determine the original CPU numerical execution."""
    from alora_evaluation import CONFIG, NATIVE_SHA, CHECKS, MODE
    from alora_cpu_reference import verify
    require(config.get("schema") == CONFIG and config.get("native_evaluator", {}).get("sha256") == NATIVE_SHA and
            config.get("execution_device") == "cpu" and config.get("gate_resource_mode") == MODE and
            config.get("required_checks") == list(CHECKS) and config.get("promotion_policy") == "manual" and
            "cpu_reference_dispatch" in config,
            "Continuation requires the explicit original CPU reference evaluator")
    backend.pin(_pin(config["native_evaluator"]), 4*1024*1024)
    sources = _source_map(config)
    common = ("alora_backend.py", "alora_backend_worker.py", "alora_cpu_reference.py")
    require(all(name in sources for name in common), "CPU numerical source closure is incomplete")
    runtime = config["runtime"]
    invocation = Path(runtime["python"]["path"])
    require(invocation.parent.parent.resolve(strict=True) == Path(runtime["venv_root"]) and
            backend.digest(backend.read_regular(invocation.resolve(strict=True), 16*1024*1024)) ==
            runtime["python"]["sha256"], "Recovered interpreter identity changed")
    for key in ("pyvenv_cfg", "distribution_lock"):
        backend.pin(_pin(runtime[key]), 16*1024*1024)
    reference, _ = verify(config["cpu_reference_dispatch"], runtime)
    result = {"native_evaluator_sha256": NATIVE_SHA,
              "sources": {name: sources[name] for name in common},
              "runtime": {"python": runtime["python"], "pyvenv_cfg": runtime["pyvenv_cfg"],
                          "distribution_lock_sha256": runtime["distribution_lock"]["sha256"],
                          "venv_root": runtime["venv_root"]},
              "cpu_reference": {"functions": reference["functions"],
                                "original_sources": {name: row["original"]
                                                     for name, row in reference["sources"].items()}}}
    if "seed_source_compatibility" in config:
        require("alora_evaluation_compat.py" in sources, "Seed compatibility source is missing")
        value = _document(config["seed_source_compatibility"])
        for name in ("original", "current"):
            backend.pin(_pin(value[name]["manifest"]), 4*1024*1024)
        result["seed_compatibility"] = {
            "helper_sha256": sources["alora_evaluation_compat.py"],
            "checkpoint_sha256": value["checkpoint"]["sha256"],
            "adapter_sha256": value["adapter"]["sha256"],
            "deployment_sha256": value["deployment"]["sha256"],
            "original_manifest_sha256": value["original"]["manifest"]["sha256"],
            "current_manifest_sha256": value["current"]["manifest"]["sha256"],
            "native_updates": value["native_updates"]}
    if "cpu_decoded_cache" in config:
        verify_cache(config["cpu_decoded_cache"])
    return result


def _origin(origin, config, spec_pin):
    """Recheck a retained result and the independent original process settlement."""
    from alora_evaluation import name, launcher_source
    backend.fields(origin, ("configuration", "plan", "request", "resources", "result"))
    previous_config = _document(origin["configuration"])
    current_sources, previous_sources = _source_map(config), _source_map(previous_config)
    pair = (previous_sources.get("alora_evaluation.py"), previous_sources.get("alora_evaluation_worker.py"))
    require(pair in ((LEGACY_CONTRACT, LEGACY_WORKER),
                     (current_sources["alora_evaluation.py"], current_sources["alora_evaluation_worker.py"])),
            "The prior evaluator bridge is not a reviewed prefix producer")
    if pair == (LEGACY_CONTRACT, LEGACY_WORKER):
        require(not {"cpu_decoded_cache", "validation_continuation"} & previous_config.keys(),
                "Legacy evaluator cannot attest newer cache or continuation behavior")
    else:
        require(previous_sources.get("alora_evaluation_progress.py") in
                (current_sources.get("alora_evaluation_progress.py"), PREVIOUS_PROGRESS),
                "The prior continuation bridge changed")
    current_semantics = semantics(config)
    require(semantics(previous_config) == current_semantics,
            "Continuation changes native evaluation or CPU dispatch semantics")
    require(previous_config["state_directory"] == config["state_directory"],
            "Continuation belongs to another durable execution owner")
    request, resources = _document(origin["request"]), _document(origin["resources"])
    cid, rid = name(request.get("cycle")), name(request.get("request_id"))
    stage, number = request.get("stage"), request.get("round")
    require(stage in ("baseline", "review") and type(number) is int and 0 <= number <= 128,
            "Only validation baseline/review work can be continued; no final-held-out reuse")
    folder = Path(origin["request"]["path"]).parent
    parent = Path(config["state_directory"])/"training/cycles"/cid/"gates"
    require(folder.parent == parent and re.fullmatch(
        str(number).zfill(4)+"-"+stage+r"(?:-attempt-[A-Za-z0-9_.-]{1,128})?", folder.name) and
        Path(origin["request"]["path"]).name == "request.json" and
        Path(origin["resources"]["path"]) == folder/"resources.json",
        "Continuation request or resource evidence is outside its exact gate")
    cycle = backend.document(backend.read_regular(parent.parent/"cycle.json", 16*1024*1024))
    # Cycle.create retains the input file's raw hash alongside its parsed plan.
    # Pin that original file separately, then compare its exact JSON meaning;
    # pretty-printing is not part of the canonical parsed-plan representation.
    plan = _document(origin["plan"])
    require(cycle.get("plan_sha256") == origin["plan"]["sha256"] and
            backend.canonical(cycle.get("plan")) == backend.canonical(plan),
            "Prior Cycle did not authorize the exact original source plan")
    executable = {"path": str(Path(previous_config["root"])/"evaluate"),
                  "sha256": backend.digest(launcher_source(previous_config["runtime"],
                                                            previous_config["sources"], origin["configuration"]))}
    require(cycle.get("id") == cid and
            plan.get("gate_executable") == executable and plan.get("workflow") == request.get("workflow") and
            cycle.get("workflow_sha256") == request.get("workflow_sha256"),
            "Prior Cycle did not authorize this exact isolated evaluator configuration")
    backend.pin(executable, 4*1024*1024)
    relative = Path(origin["result"]["path"]).relative_to(folder)
    require(len(relative.parts) == 4 and
            re.fullmatch("native-"+re.escape(rid)+r"-[0-2]", relative.parts[0]) and
            relative.parts[1:] == ("candidate", "native", "result.json"),
            "Continuation result is not the exact candidate evaluation")
    process = resources.get("process", {})
    settlement = resources.get("settlement_observation", {})
    # The raw request file was independently pinned above. The resource owner
    # records TrainingJobs.canonical_digest(gate), not its formatted file hash.
    request_identity = backend.digest(backend.canonical(request))
    require(resources.get("schema") == "dulche-gate-resource-owner-v1" and
            resources.get("request_id") == rid and resources.get("owner") == "gate-"+rid and
            resources.get("request_sha256") == request_identity and
            resources.get("phase") == "restored" and resources.get("process_stop_verified") is True and
            settlement.get("verified") is True and settlement.get("process_gone") is True and
            settlement.get("cgroup_empty") is True and
            type(process.get("pid")) is int and process["pid"] > 0 and
            type(process.get("starttime_ticks")) is int and process["starttime_ticks"] > 0,
            "The prior evaluator has no independently settled process and restored resource window")
    report = _document(origin["result"], 8*1024*1024)
    require(report.get("phase") in ("failed", "evaluating", "evaluated", "complete") and
            report.get("device") == "cpu" and report.get("evaluation_mode") == "trained" and
            report.get("allow_concurrent_cpu") is False and
            report.get("adapter_integrity_verified") is True and report.get("adapter_load_verified") is True and
            report.get("split") == "validation" and report.get("spec_sha256") == spec_pin["sha256"] and
            report.get("tool_sha256") == config["native_evaluator"]["sha256"] and
            report.get("cuda_initialized", False) is False,
            "Prior evidence does not identify this trained CPU validation")
    scores = report.get("scores")
    require(type(scores) is dict and set(scores) == {"trained"} and
            type(scores["trained"]) is list and 0 < len(scores["trained"]) <= 512,
            "Prior evidence has no bounded nonempty trained prefix")
    original_adapter = folder/relative.parts[0]/"candidate/adapter.safetensors"
    backend.pin({"path": str(original_adapter), "sha256": report["adapter_sha256"]}, 16*1024*1024)
    return report, request, current_semantics


def prepare_continuation(policy, config, spec_pin, output):
    backend.fields(policy, ("schema", "origin"))
    require(policy["schema"] == CONTINUATION, "Unsupported validation continuation")
    report, request, numerical = _origin(policy["origin"], config, spec_pin)
    generation = report.get("evaluation_progress", {}).get("continuation_generation", 0)
    require(type(generation) is int and 0 <= generation < 8, "Validation continuation bound exhausted")
    output = Path(output)
    backend.make_directory(output)
    retained = backend.copy_pin(policy["origin"]["result"], output/"prior-result.json")
    value = {"schema": CONTINUATION, "origin": policy["origin"], "retained_result": retained,
             "deployment": spec_pin, "semantics_sha256": backend.digest(backend.canonical(numerical)),
             "generation": generation+1, "checkpoint_sha256": report["checkpoint_sha256"],
             "adapter_sha256": report["adapter_sha256"], "split": "validation",
             "workflow_sha256": request["workflow_sha256"],
             "scope": "Same exact checkpoint and complete validation split; never fresh final-held-out qualification"}
    return backend.write_new(output/"continuation.json", backend.canonical(value)+b"\n")


def verify_continuation(reference, config, spec_pin=None):
    value = _document(reference)
    backend.fields(value, ("schema", "origin", "retained_result", "deployment", "semantics_sha256",
                          "generation", "checkpoint_sha256", "adapter_sha256", "split",
                          "workflow_sha256", "scope"))
    require(value["schema"] == CONTINUATION and value["split"] == "validation" and
            type(value["generation"]) is int and 1 <= value["generation"] <= 8,
            "Invalid validation continuation scope or generation")
    if spec_pin is not None:
        require(value["deployment"] == spec_pin, "Continuation deployment changed")
    report, request, numerical = _origin(value["origin"], config, value["deployment"])
    require(value["retained_result"] == {
                "path": str(Path(reference["path"]).parent/"prior-result.json"),
                "sha256": value["origin"]["result"]["sha256"]} and
            backend.pin(value["retained_result"], 8*1024*1024) ==
            backend.pin(value["origin"]["result"], 8*1024*1024) and
            value["semantics_sha256"] == backend.digest(backend.canonical(numerical)) and
            value["checkpoint_sha256"] == report["checkpoint_sha256"] and
            value["adapter_sha256"] == report["adapter_sha256"] and
            value["workflow_sha256"] == request["workflow_sha256"] and
            value["generation"] == report.get("evaluation_progress", {}).get("continuation_generation", 0)+1,
            "Continuation retained content or numerical authority changed")
    return value, report, request


def validate_prefix(previous, report, rows, split_pin, expected, maximum):
    """Called only after native row and adapter validation; never evaluates rows."""
    require(expected["split"] == "validation" and report.get("split", "validation") == "validation" and
            type(rows) is list and 1 <= len(rows) <= maximum and
            [row["id"] for row in rows] == expected["sample_ids"] and
            len({row["id"] for row in rows}) == len(rows) and
            split_pin == previous.get("split_pin") and split_pin.get("total_rows") == len(rows) and
            {k: split_pin[k] for k in ("path", "sha256")} == expected["file"],
            "Continuation requires the same complete ordered validation split")
    for key in ("identity", "loader", "spec_sha256", "evaluation_mode", "adapter_sha256",
                "checkpoint_sha256", "device", "allow_concurrent_cpu", "tool_sha256",
                "source_checkpoint_optimizer_updates", "optimizer_updates", "adapter_tensor_count"):
        require(previous.get(key) == report.get(key), "Continuation changes validated "+key)
    require(report.get("adapter_integrity_verified") is True and report.get("adapter_load_verified") is True and
            report.get("evaluation_mode") == "trained" and report.get("device") == "cpu" and
            report.get("allow_concurrent_cpu") is False, "Current adapter has not passed native CPU validation")
    scores = previous.get("scores", {})
    require(type(scores) is dict and set(scores) == {"trained"} and
            type(scores["trained"]) is list and 0 < len(scores["trained"]) <= len(rows),
            "Invalid completed validation prefix")
    for result, row in zip(scores["trained"], rows):
        require(type(result) is dict and set(result) == {"id", "loss", "supervised_tokens"} and
                result["id"] == row["id"] and type(result["supervised_tokens"]) is int and
                result["supervised_tokens"] == sum(i != -100 for i in row["labels"][1:]) > 0 and
                type(result["loss"]) in (int, float) and math.isfinite(result["loss"]) and result["loss"] >= 0,
                "Continuation prefix has a gap, duplicate, target-count drift or nonfinite loss")
    return copy.deepcopy(scores["trained"])


def instrument(text):
    """Add four bookkeeping hooks to exact reviewed native source; leave math intact."""
    for before, after in (
        ("        guard.trimmer, trim_provenance = residency_trimmer(weights)\n",
         "        guard.trimmer, trim_provenance = residency_trimmer(weights)\n"
         "        install_evaluation_cache(weights)\n"),
        ("                scores = {first_mode: []}\n",
         "                scores = {first_mode: resume_evaluation_prefix(report, rows, split_pin)}\n"
         "                if scores[first_mode]:\n"
         "                    save(phase='evaluating', split=args.split, split_pin=split_pin, scores=scores)\n"),
        ("                    for row in rows[len(scores[mode]):]:\n                        guard()\n",
         "                    for row in rows[len(scores[mode]):]:\n"
         "                        evaluation_row_started(mode, row['id'])\n                        guard()\n"),
        ("                        save(phase='evaluating', split=args.split, split_pin=split_pin, scores=scores)\n",
         "                        evaluation_row_completed(mode, row['id'])\n"
         "                        save(phase='evaluating', split=args.split, split_pin=split_pin, scores=scores)\n")):
        text = backend.replace_once(text, before, after)
    return text


class Progress:
    def __init__(self, config, spec, spec_pin, checkpoint, adapter, expected, lease, *, clock=time.monotonic):
        self.config, self.spec, self.spec_pin = config, spec, spec_pin
        self.checkpoint, self.adapter, self.expected, self.lease = checkpoint, adapter, expected, lease
        self.clock, self.store, self.cache = clock, None, None
        self.started, self.current, self.finished = clock(), None, []
        self.retained, self.generation, self.continuation = 0, 0, None
        self.continuation_applicability = "not-requested"

    def install(self, store):
        require(self.store is None, "Evaluation cache cannot be nested or installed twice")
        self.lease.check(force=True)
        self.store = store
        if "cpu_decoded_cache" not in self.config:
            return
        value, raw = verify_cache(self.config["cpu_decoded_cache"], self.spec)
        method = getattr(store, "_decode_slice", None)
        require(getattr(method, "__self__", None) is store and
                getattr(method, "__func__", None) is getattr(type(store), "_decode_slice", None) and
                type(store).__module__ == "alora.gguf_store",
                "Evaluation store already has a foreign decoded-slice hook")
        module = types.ModuleType("_dulche_original_decoded_cache")
        module.__file__ = value["retained"]["path"]
        exec(compile(raw, module.__file__, "exec"), module.__dict__)
        self.cache = module.DecodedSliceCache(store, **value["settings"])
        self.cache.install()
        self.lease.check(force=True)

    def prefix(self, report, rows, split_pin):
        self.lease.check(force=True)
        reference = self.config.get("validation_continuation")
        if reference is None:
            return []
        if self.lease.gate["stage"] == "final":
            self.continuation_applicability = "final-held-out-always-evaluated-without-prefix"
            return []
        require(self.expected["split"] == "validation" and self.lease.gate["stage"] in ("baseline", "review"),
                "Only validation stages support prefix continuation")
        value, previous, request = verify_continuation(reference, self.config, self.spec_pin)
        if (request["stage"], request["round"]) != (self.lease.gate["stage"], self.lease.gate["round"]):
            self.continuation_applicability = "another-stage-or-round-evaluated-without-prefix"
            return []
        require(value["checkpoint_sha256"] == self.checkpoint["sha256"] and
                value["adapter_sha256"] == self.adapter["sha256"] and
                request["workflow"] == self.lease.gate["workflow"] and
                request["workflow_sha256"] == self.lease.gate["workflow_sha256"] and
                request["benchmark_sha256"] == self.lease.gate["benchmark_sha256"] and
                request["stage"] == self.lease.gate["stage"],
                "Continuation is bound to another checkpoint, workflow or benchmark")
        retained = validate_prefix(previous, report, rows, split_pin, self.expected, self.config["max_rows"])
        self.retained, self.generation = len(retained), value["generation"]
        self.continuation = reference
        self.continuation_applicability = "same-checkpoint-validation-prefix"
        self.lease.check(force=True)
        return retained

    def row_started(self, mode, identity):
        require(mode == "trained" and self.current is None, "Unexpected concurrent native evaluation row")
        self.lease.check(force=True)
        self.current = {"id": identity, "started_monotonic": self.clock()}

    def row_completed(self, mode, identity):
        require(mode == "trained" and self.current is not None and self.current["id"] == identity and
                len(self.finished) < self.config["max_rows"], "Native row progress identity differs")
        self.finished.append({"id": identity, "elapsed_seconds": self.clock()-self.current["started_monotonic"]})
        self.current = None

    def evidence(self):
        return {"schema": PROGRESS, "continuation": self.continuation,
                "continuation_applicability": self.continuation_applicability,
                "continuation_generation": self.generation,
                "retained_rows": self.retained, "new_completed_rows": len(self.finished),
                "row_timings": copy.deepcopy(self.finished), "current_row": copy.deepcopy(self.current),
                "elapsed_seconds": self.clock()-self.started,
                "decoded_cache": self.cache.stats if self.cache is not None else None,
                "weight_store": self.store.stats if self.store is not None else None,
                "final_held_out_reused": False, "math_changed": False}

    def close(self):
        if self.cache is not None:
            self.cache.uninstall()
            self.cache = None
