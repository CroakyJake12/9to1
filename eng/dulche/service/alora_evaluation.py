"""Pinned native ALORA evaluation contracts for the existing Cycle owner.

This adapter measures source-specific token loss. It does not qualify general
capability, invent independent held-out custody, promote a serving model, start
an inference service, or implement another training supervisor.
"""
from __future__ import annotations

import argparse
import json
import math
from pathlib import Path
import re

import alora_backend as backend

REQUEST = "dulche-native-evaluator-request-v1"
CONFIG = "dulche-native-evaluator-config-v1"
EVIDENCE = "dulche-native-evaluation-evidence-v1"
NATIVE_SHA = "91739bc0d1e9f168ae964deb635499e166437cbad1b4423ce5629338561f7f1c"
MODE = "exclusive-cpu-v1"
CHECKS = ("checkpoint_integrity", "finite_loss", "source_specific_no_regression")
SCOPE = "Pinned complete split token-weighted causal loss; no coding, agent, visual or general-capability qualification"
TOKENIZER_PINS = {
    "tokenizer_sha256": "0997f410c57a1f4e53b09e4be8f4a172d90edd9564368fb0847030937229b9f3",
    "config_sha256": "b11349aafa7cdc6a320767cf7ceb29ed82f7eda5d65e8e0819e76f0ce947bf27",
    "template_sha256": "c3cf9e34abf4f9e36c2d72165aa9c132d3e2a725b6c2586aaa3a8af9d7a81041",
}
IDENTIFIER = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,127}\Z")
require = backend.require


def name(value):
    require(type(value) is str and IDENTIFIER.fullmatch(value), "Invalid evaluator owner identity")
    return value


def finite(value):
    return type(value) in (int, float) and math.isfinite(value)


def pin_only(value):
    require(type(value) is dict, "Missing exact artifact identity")
    result = {key: value.get(key) for key in ("path", "sha256")}
    require(type(result["path"]) is str and Path(result["path"]).is_absolute() and
            ".." not in Path(result["path"]).parts and
            type(result["sha256"]) is str and backend.SHA.fullmatch(result["sha256"]),
            "Invalid exact artifact identity")
    return result


def read_document(path, maximum=4*1024*1024):
    return backend.document(backend.read_regular(path, maximum))


def prepare(request_pin, output):
    """Freeze an evaluator; no model import, evaluation, registration or launch."""
    req = backend.document(backend.pin(request_pin, 4*1024*1024))
    backend.fields(req, ("schema", "id", "runtime_template", "native_evaluator",
                        "state_directory", "api_socket", "max_rows", "max_wall_seconds"),
                   ("seed_source_compatibility", "cpu_reference_dispatch", "cpu_decoded_cache", "validation_continuation"))
    require(req["schema"] == REQUEST, "Unsupported evaluator preparation request")
    name(req["id"])
    for key in ("state_directory", "api_socket"):
        value = req[key]
        require(type(value) is str and Path(value).is_absolute() and
                ".." not in Path(value).parts and not any(c in value for c in "\0\r\n"),
                "Evaluator requires exact local owner paths")
    require(type(req["max_rows"]) is int and 1 <= req["max_rows"] <= 512 and
            type(req["max_wall_seconds"]) is int and 1 <= req["max_wall_seconds"] <= 86400,
            "Evaluator row/time limits are outside their bounded contract")
    native = backend.pin(req["native_evaluator"], 4*1024*1024)
    require(req["native_evaluator"]["sha256"] == NATIVE_SHA,
            "Native evaluator changed; independent source review is required")
    spec = backend.verify_deployment(req["runtime_template"]["path"],
                                     req["runtime_template"]["sha256"])
    invocation = spec["python"]["path"]
    require(type(invocation) is str and len(invocation.encode()) <= 240 and
            not any(c.isspace() or c == "\\0" for c in invocation),
            "Recovered interpreter cannot be represented by an exact executable shebang")
    output = Path(output)
    backend.make_directory(output)
    sources = []
    here = Path(__file__).resolve().parent
    source_names = ["alora_backend.py", "alora_backend_worker.py"]
    if "seed_source_compatibility" in req:
        source_names.append("alora_evaluation_compat.py")
    if "cpu_reference_dispatch" in req:
        source_names.append("alora_cpu_reference.py")
    if "cpu_decoded_cache" in req or "validation_continuation" in req:
        source_names.append("alora_evaluation_progress.py")
    source_names += ["alora_evaluation.py", "alora_evaluation_worker.py"]
    for item in source_names:
        sources.append(backend.write_new(output/item, backend.read_regular(here/item)))
    native_pin = backend.write_new(output/"native_evaluate.py", native)
    runtime = {"python": spec["python"],
               "pyvenv_cfg": spec["recovered_backend"]["pyvenv_cfg"],
               "distribution_lock": backend.copy_pin(spec["recovered_backend"]["distribution_lock"],
                                                      output/"distributions.json"),
               "venv_root": spec["deployment"]["venv_root"]}
    config = {"schema": CONFIG, "id": req["id"], "root": str(output),
              "state_directory": req["state_directory"], "api_socket": req["api_socket"],
              "runtime": runtime, "native_evaluator": native_pin, "sources": sources,
              "max_rows": req["max_rows"], "max_wall_seconds": req["max_wall_seconds"],
              "gate_resource_mode": MODE, "required_checks": list(CHECKS),
              "execution_device": "cpu", "promotion_policy": "manual",
              "scope": SCOPE, "preparation_request": request_pin}
    if "seed_source_compatibility" in req:
        from alora_evaluation_compat import prepare as prepare_compatibility
        config["seed_source_compatibility"] = prepare_compatibility(
            req["seed_source_compatibility"], spec, req["runtime_template"], output/"seed-source-compatibility")
    if "cpu_reference_dispatch" in req:
        from alora_cpu_reference import prepare as prepare_cpu_reference
        config["cpu_reference_dispatch"] = prepare_cpu_reference(
            req["cpu_reference_dispatch"], spec, output/"cpu-reference-dispatch")
    if "cpu_decoded_cache" in req:
        from alora_evaluation_progress import prepare_cache
        config["cpu_decoded_cache"] = prepare_cache(req["cpu_decoded_cache"], spec, output/"cpu-decoded-cache")
    if "validation_continuation" in req:
        from alora_evaluation_progress import prepare_continuation
        config["validation_continuation"] = prepare_continuation(
            req["validation_continuation"], config, req["runtime_template"], output/"validation-continuation")
    config_pin = backend.write_new(output/"evaluator.json", backend.canonical(config)+b"\n")
    program = launcher_source(runtime, sources, config_pin)
    executable = backend.write_new(output/"evaluate", program, 0o555)
    return {"schema": CONFIG, "gate_executable": executable, "contract": config_pin,
            "gate_resource_mode": MODE, "required_checks": list(CHECKS),
            "heldout_pending": True, "execution_device": "cpu", "promotion_policy": "manual",
            "registered": False, "model_execution_performed": False, "gpu_qualified": False,
            **{key: config[key] for key in ("cpu_reference_dispatch", "cpu_decoded_cache", "validation_continuation")
               if key in config}}


def launcher_source(runtime, sources, config_pin):
    """The exact isolated bootstrap, also used to verify retained execution authority."""
    program = ("#!" + runtime["python"]["path"] + " -I\n" +
               "import hashlib,os,stat,sys,types\nfrom pathlib import Path\n" +
               "pins=" + repr(sources) + "\n" +
               "contract=" + repr(config_pin) + "\n" + '''
def read(pin):
    path = Path(pin["path"])
    if not path.is_absolute() or ".." in path.parts:
        raise ValueError("Invalid evaluator source path")
    parent = os.open("/", os.O_PATH | os.O_DIRECTORY | os.O_CLOEXEC)
    try:
        for part in path.parts[1:-1]:
            child = os.open(part, os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=parent)
            os.close(parent)
            parent = child
        fd = os.open(path.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=parent)
    finally:
        os.close(parent)
    with os.fdopen(fd, "rb") as stream:
        before = os.fstat(stream.fileno())
        if not stat.S_ISREG(before.st_mode) or before.st_size > 4*1024*1024:
            raise ValueError("Unbounded evaluator input")
        raw = stream.read(4*1024*1024+1)
        after = os.fstat(stream.fileno())
    if len(raw)>4*1024*1024 or any(getattr(before,k)!=getattr(after,k) for k in
            ("st_dev","st_ino","st_size","st_mtime_ns","st_ctime_ns")):
        raise ValueError("Evaluator input changed during read")
    if hashlib.sha256(raw).hexdigest()!=pin["sha256"]:
        raise ValueError("Evaluator input digest changed")
    return raw

verified = [(pin, read(pin)) for pin in pins]
read(contract)
sys.dont_write_bytecode = True
os.environ.update(CUDA_VISIBLE_DEVICES="",HF_HUB_OFFLINE="1",TRANSFORMERS_OFFLINE="1")
for pin,raw in verified:
    module = types.ModuleType(Path(pin["path"]).stem)
    module.__file__ = pin["path"]
    sys.modules[module.__name__] = module
    exec(compile(raw,pin["path"],"exec"),module.__dict__)
if len(sys.argv)!=3:
    raise ValueError("Cycle gate requires its exact request and receipt paths")
sys.modules["alora_evaluation_worker"].run(contract, Path(sys.argv[1]), Path(sys.argv[2]),
                                         executable=Path(sys.argv[0]))
''')
    return program.encode()


def configuration(reference):
    value = backend.document(backend.pin(reference, 4*1024*1024))
    backend.fields(value, ("schema", "id", "root", "state_directory", "api_socket",
                          "runtime", "native_evaluator", "sources", "max_rows",
                          "max_wall_seconds", "gate_resource_mode", "required_checks",
                          "execution_device", "promotion_policy", "scope", "preparation_request"),
                   ("seed_source_compatibility", "cpu_reference_dispatch", "cpu_decoded_cache", "validation_continuation"))
    name(value["id"])
    require(type(value["max_rows"]) is int and 1 <= value["max_rows"] <= 512 and
            type(value["max_wall_seconds"]) is int and 1 <= value["max_wall_seconds"] <= 86400,
            "Evaluator resource bounds changed")
    source_names = {"alora_backend.py", "alora_backend_worker.py", "alora_evaluation.py", "alora_evaluation_worker.py"}
    if "seed_source_compatibility" in value:
        source_names.add("alora_evaluation_compat.py")
        backend.pin(pin_only(value["seed_source_compatibility"]), 4*1024*1024)
    if "cpu_reference_dispatch" in value:
        from alora_cpu_reference import verify as verify_cpu_reference
        source_names.add("alora_cpu_reference.py")
        verify_cpu_reference(value["cpu_reference_dispatch"], value["runtime"])
    if "cpu_decoded_cache" in value or "validation_continuation" in value:
        source_names.add("alora_evaluation_progress.py")
    require(type(value["sources"]) is list and len(value["sources"]) == len(source_names) and
            {Path(pin_only(p)["path"]).name for p in value["sources"]} == source_names and
            all(Path(p["path"]).parent == Path(value["root"]) for p in value["sources"]),
            "Evaluator source closure differs")
    require(value.get("schema") == CONFIG and
            Path(reference["path"]) == Path(value["root"])/"evaluator.json" and
            value.get("gate_resource_mode") == MODE and value.get("execution_device") == "cpu" and
            value.get("promotion_policy") == "manual" and value.get("required_checks") == list(CHECKS),
            "Evaluator configuration or declared scope changed")
    require(value["native_evaluator"]["sha256"] == NATIVE_SHA, "Unreviewed native evaluator")
    for item in value["sources"]:
        backend.pin(item)
    backend.pin(value["native_evaluator"], 4*1024*1024)
    if "cpu_decoded_cache" in value:
        from alora_evaluation_progress import verify_cache
        verify_cache(value["cpu_decoded_cache"])
    if "validation_continuation" in value:
        from alora_evaluation_progress import verify_continuation
        verify_continuation(value["validation_continuation"], value)
    return value


def owner_documents(config, request_path, receipt_path, executable):
    gate = read_document(request_path)
    require(gate.get("schema") == "dulche-cycle-gate-v1", "Unsupported Cycle evaluation request")
    cid, rid = name(gate.get("cycle")), name(gate.get("request_id"))
    require(gate.get("stage") in ("baseline", "review", "final") and
            type(gate.get("round")) is int and 0 <= gate["round"] <= 128,
            "Unsupported Cycle gate stage")
    require(gate.get("required_checks") == list(CHECKS), "Unmeasured checks cannot be claimed")
    root = Path(config["state_directory"])/"training/cycles"/cid
    folder = root/"gates"/(str(gate["round"]).zfill(4)+"-"+gate["stage"])
    require(Path(request_path) == folder/"request.json" and Path(receipt_path) == folder/"receipt.json",
            "Gate output must belong to its exact existing Cycle stage")
    cycle = read_document(root/"cycle.json",16*1024*1024)
    plan = cycle.get("plan",{})
    require(cycle.get("id") == cid and cycle.get("phase") == gate["stage"] and
            plan.get("workflow") == gate.get("workflow") and
            cycle.get("workflow_sha256") == gate.get("workflow_sha256") and
            plan.get("gate_resource_mode") == MODE and plan.get("mentor") == gate.get("mentor"),
            "Cycle owner or resource declaration differs from this request")
    require(pin_only(plan["gate_executable"])["sha256"] ==
            backend.digest(backend.read_regular(executable)), "Invoked evaluator differs from Cycle plan")
    require(type(plan.get("models")) is list and bool(plan["models"]) and
            all(type(model) is str and model for model in plan["models"]) and
            len(plan["models"]) == len(set(plan["models"])) and
            plan["mentor"] in plan["models"], "Invalid Cycle resource model declaration")
    require(gate.get("resource_window_owner") == "gate-"+rid and
            type(gate.get("stop_generation")) is int and gate["stop_generation"] >= 0 and
            gate.get("resource_models") == plan.get("models") and
            finite(gate.get("evaluation_deadline_epoch")),
            "Missing exact evaluation resource owner and cutoff")
    return gate, cycle, folder


def registered_backend(config, gate):
    wid = name(gate.get("workflow"))
    record = read_document(Path(config["state_directory"])/"training/workflows"/(wid+".json"))
    workflow = record.get("manifest")
    require(type(workflow) is dict and workflow.get("id") == wid and
            record.get("record_digest") == backend.digest(backend.canonical(workflow)) and
            record.get("digest") == gate.get("workflow_sha256"), "Registered workflow identity changed")
    args = workflow.get("arguments")
    require(type(args) is list and len(args) == 4 and args[0] == "--spec" and args[2] == "--spec-sha256",
            "Evaluator only supports the exact recovered backend contract")
    spec_pin = {"path": args[1], "sha256": args[3]}
    require(spec_pin in workflow["inputs"], "Deployment is not a registered workflow input")
    spec = backend.verify_deployment(spec_pin["path"],spec_pin["sha256"],runtime=False)
    require(backend.expected_workflow(spec,spec_pin,workflow["executable"]) == workflow and
            spec["python"] == config["runtime"]["python"] and
            spec["deployment"]["venv_root"] == config["runtime"]["venv_root"] and
            spec["recovered_backend"]["pyvenv_cfg"] == config["runtime"]["pyvenv_cfg"] and
            backend.pin(spec["recovered_backend"]["distribution_lock"]) ==
            backend.pin(config["runtime"]["distribution_lock"]),
            "Evaluator environment or backend differs from its reviewed contract")
    if "seed_source_compatibility" in config:
        from alora_evaluation_compat import verify as verify_compatibility
        verify_compatibility(config["seed_source_compatibility"], spec, spec_pin)
    if "cpu_reference_dispatch" in config:
        from alora_cpu_reference import verify as verify_cpu_reference
        verify_cpu_reference(config["cpu_reference_dispatch"], config["runtime"])
    if "cpu_decoded_cache" in config:
        from alora_evaluation_progress import verify_cache
        verify_cache(config["cpu_decoded_cache"], spec)
    return spec, spec_pin, workflow


def benchmark(gate, spec, maximum):
    split = "final_held_out" if gate["stage"] == "final" else "validation"
    native_manifest = backend.document(backend.pin(spec["dataset"]["manifest"]))
    projection = gate.get("benchmark_artifact")
    custody = None
    retained_projection = projection
    source_evidence = None
    if gate["stage"] == "final":
        require(projection is not None and gate.get("heldout_custody") is not None,
                "Independent unseen held-out custody is required; final assessment remains pending")
        custody = backend.document(backend.pin(pin_only(gate["heldout_custody"])))
        require(custody.get("cycle") == gate["cycle"] and custody.get("previously_unseen") is True and
                type(custody.get("independent_source")) is str and custody["independent_source"].strip() and
                custody["independent_source"].strip().casefold() != gate["mentor"].strip().casefold() and
                custody.get("benchmark_id") == gate["benchmark_id"] and
                pin_only(custody["artifact"])["sha256"] == pin_only(projection)["sha256"],
                "Independent held-out custody does not bind this exact benchmark")
        # Cycle preserves the projection manifest as a content-addressed artifact.
        # Resolve its file-relative inputs through the original independently
        # attested manifest root, while requiring both copies to be identical.
        require(backend.pin(pin_only(projection)) == backend.pin(pin_only(custody["artifact"])),
                "Preserved held-out projection differs from its custody source")
        projection = pin_only(custody["artifact"])
    if projection is not None:
        projection = pin_only(projection)
        require(projection["sha256"] == gate["benchmark_sha256"], "Benchmark artifact digest differs")
        manifest = backend.document(backend.pin(projection))
        require(manifest.get("schema") == "alora-evaluation-projection-v1" and
                manifest.get("purpose") == "evaluation_only" and
                manifest.get("training_use_authorized") is False and
                manifest.get("training_dataset_manifest") == spec["dataset"]["manifest"] and
                manifest.get("vocab_size") == spec["dataset"]["vocab_size"] and
                manifest.get("max_tokens") == spec["dataset"]["max_tokens"] and
                manifest.get("tokenizer_pins") == TOKENIZER_PINS,
                "Evaluation projection is not bound to the current dataset/tokenizer/bounds")
        source_evidence = pin_only(manifest["source_evidence"])
        root = Path(projection["path"]).parent
    else:
        manifest, root = native_manifest, Path(spec["dataset"]["root"])
        hashes = sorted(row["sha256"] for row in manifest["files"] if row.get("split") == split)
        require(backend.digest(backend.canonical(hashes)) == gate["benchmark_sha256"],
                "Cycle benchmark does not bind the selected native split")
    files = [row for row in manifest["files"] if row.get("split") == split]
    require(len(files) == 1, "Native evaluator requires exactly one declared evaluation split")
    selected = files[0]
    relative = Path(selected["path"])
    require(not relative.is_absolute() and len(relative.parts) == 1 and relative.name not in (".",".."),
            "Native evaluation split must be directly inside its admitted root")
    require(type(selected.get("size_bytes")) is int and 1 <= selected["size_bytes"] <= backend.MAX_FILE,
            "Evaluation file exceeds its bounded materialization allowance")
    samples = selected.get("samples")
    require(type(samples) is list and 1 <= len(samples) <= maximum and
            all(type(row) is dict and type(row.get("id")) is str and row["id"] for row in samples) and
            len({row["id"] for row in samples}) == len(samples),
            "Evaluation sample identities/count are missing or exceed the bound")
    forbidden = {row["sha256"] for row in native_manifest["files"]
                 if row.get("split") in (("train","validation") if split == "final_held_out" else ("train",))}
    require(selected["sha256"] not in forbidden, "Evaluation bytes reuse training or development input")
    return {"split":split, "file": {"path":str(root/relative),"sha256":selected["sha256"]},
            "sample_ids":[row["id"] for row in samples], "projection":projection,
            "size_bytes":selected["size_bytes"],
            "custody":gate.get("heldout_custody"), "previously_unseen":custody is not None,
            "retained_projection":retained_projection, "source_evidence":source_evidence}


def selected_checkpoint(config, gate, cycle, spec):
    origin = spec["recovered_backend"]["checkpoint"]
    if gate["stage"] == "baseline":
        require(gate.get("checkpoint") is None, "Baseline cannot substitute a candidate checkpoint")
        return {**pin_only(origin),"native_updates":origin["steps"],"steps":0,"kind":"imported-seed"}, None
    selected = cycle["active"]["checkpoint"] if gate["stage"] == "review" else cycle["best"]
    require(gate.get("checkpoint") == selected, "Gate checkpoint differs from its retained Cycle owner")
    require(type(selected.get("steps")) is int and selected["steps"] > 0,
            "Candidate must contain actual supervised updates")
    candidate = {**pin_only(selected),"native_updates":origin["steps"]+selected["steps"],
                 "steps":selected["steps"],"kind":"supervised-candidate"}
    if gate["stage"] != "review":
        return candidate, None
    active = cycle["active"]
    require(active.get("attempt") == gate.get("attempt") == selected.get("attempt") and
            active.get("optimizer_updates") == gate.get("optimizer_updates_expected"),
            "Independent optimizer review must bind the supervised attempt")
    parent = active.get("parent")
    if parent is None:
        previous = {**pin_only(origin),"native_updates":origin["steps"],"steps":0,"kind":"imported-seed"}
    else:
        status = read_document(Path(config["state_directory"])/"training/jobs"/name(parent)/"status.json")
        cp = status.get("checkpoint",{})
        require(status.get("id") == parent and status.get("workflow") == gate["workflow"] and
                cp.get("steps") == active.get("prior_steps"),
                "Previous checkpoint does not match the exact accepted training parent")
        previous = {**pin_only(cp),"native_updates":origin["steps"]+cp["steps"],
                    "steps":cp["steps"],"kind":"supervised-candidate"}
    require(candidate["steps"]-previous["steps"] == gate["optimizer_updates_expected"] > 0,
            "Supervisor optimizer-update delta differs from checkpoint counters")
    return candidate, previous


def native_result(report, expected, checkpoint, spec_pin, adapter_pin, maximum):
    require(report.get("phase") == "complete" and report.get("device") == "cpu" and
            report.get("cuda_initialized") is False and report.get("original_input_unchanged") is True and
            report.get("adapter_load_verified") is True and report.get("adapter_integrity_verified") is True and
            report.get("evaluation_mode") == "trained" and report.get("tool_sha256") == NATIVE_SHA and
            report.get("checkpoint_sha256") == checkpoint["sha256"] and
            report.get("adapter_sha256") == adapter_pin["sha256"] and
            report.get("source_checkpoint_optimizer_updates") == checkpoint["native_updates"] and
            report.get("spec_sha256") == spec_pin["sha256"] and report.get("split") == expected["split"],
            "Native result does not prove this exact CPU evaluation")
    require(pin_only(report["split_pin"]) == expected["file"], "Native evaluation used another split")
    rows = report.get("scores",{}).get("trained")
    require(type(rows) is list and len(rows) == len(expected["sample_ids"]) <= maximum and
            all(type(row) is dict and type(row.get("id")) is str for row in rows) and
            len({row["id"] for row in rows}) == len(rows) and
            {row["id"] for row in rows} == set(expected["sample_ids"]),
            "Native result lacks the complete admitted evaluation split")
    require(all(finite(row.get("loss")) and row["loss"] >= 0 and
                type(row.get("supervised_tokens")) is int and 1 <= row["supervised_tokens"] <= 65536
                for row in rows), "Nonfinite loss or invalid evaluation target count")
    tokens = sum(row["supervised_tokens"] for row in rows)
    loss = math.fsum(row["loss"]*row["supervised_tokens"] for row in rows)/tokens
    actual = report.get("token_weighted_cross_entropy",{}).get("trained")
    require(finite(actual) and math.isclose(actual,loss,rel_tol=1e-12,abs_tol=1e-12),
            "Reported aggregate is not the measured token-weighted loss")
    return {"loss":loss,"rows":len(rows),"supervised_tokens":tokens}


def receipt(gate, measurement, checkpoint_proof, evidence_pin, context_pin, *, execution, final_baseline=None):
    require(type(execution) is dict and set(execution) == {"pid","starttime_ticks","process_stop_verified"} and
            type(execution["pid"]) is int and execution["pid"] > 0 and
            type(execution["starttime_ticks"]) is int and execution["starttime_ticks"] > 0 and
            execution["process_stop_verified"] is False,
            "Evaluator must identify its live process without claiming its own exit")
    loss = measurement["loss"]
    require(finite(loss) and loss >= 0, "Evaluation loss must be finite")
    if gate["stage"] == "baseline":
        no_regression = None
    elif gate["stage"] == "final":
        require(finite(final_baseline) and final_baseline >= 0, "Final comparison needs the seed on the SAME sealed split")
        no_regression = loss <= final_baseline
    else:
        require(finite(gate.get("best_score")), "Candidate comparison lacks its measured validation baseline")
        no_regression = -loss >= gate["best_score"]
    checks = {"checkpoint_integrity":True,"finite_loss":True,"source_specific_no_regression":no_regression}
    value = {key:gate[key] for key in ("request_id","stage","cycle","benchmark_id","benchmark_sha256")}
    value.update(schema="dulche-cycle-gate-v1", checkpoint_sha256=(gate.get("checkpoint") or {}).get("sha256"),
                 score=-loss, checks=checks, evidence=evidence_pin, execution=execution,
                 scope=SCOPE, promotion_policy="manual", mentor_review_performed=False,
                 decision_source="declared source-specific measured policy")
    if gate["stage"] != "final":
        value["mentor_context"] = context_pin
    if gate["stage"] == "review":
        require(type(checkpoint_proof.get("updates")) is int and
                all(type(checkpoint_proof.get(key)) is str and backend.SHA.fullmatch(checkpoint_proof[key])
                    for key in ("optimizer_state_sha256", "parameter_before_sha256", "parameter_after_sha256")) and
                checkpoint_proof["updates"] == gate["optimizer_updates_expected"] > 0 and
                checkpoint_proof["parameter_before_sha256"] != checkpoint_proof["parameter_after_sha256"],
                "No independently verified candidate parameter change")
        value["optimizer"] = checkpoint_proof
        value["decision"] = "continue" if no_regression else "rollback"
    if gate["stage"] == "final":
        require(measurement.get("heldout_custody_verified") is True,
                "Final receipt cannot invent independent unseen custody")
        value["heldout_previously_unseen"] = True
    return value


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--request",required=True,type=Path)
    parser.add_argument("--sha256",required=True)
    parser.add_argument("--output",required=True,type=Path)
    args = parser.parse_args(argv)
    print(json.dumps(prepare({"path":str(args.request),"sha256":args.sha256},args.output),sort_keys=True))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
