"""Derive an objective-specific recovered ALORA workflow without training it.

Run conversion in a fresh original-environment process. The native frozen donor
provides its exact dataset, pilot and profile validators. Transfer preserves
observations/selection and explicitly records zero fresh calibration. The
existing TrainingJobs/Cycle remain the only training and evaluation owners.
"""
from __future__ import annotations

import argparse
import copy
import importlib.util
import json
import os
from pathlib import Path
import sys

import alora_backend as backend

REQUEST = "dulche-alora-objective-derivation-v1"
POLICY = "alora-round2-selected-expert-v1"


def transfer_profile(source_pin, target_identity, *, profiler, experts_per_layer):
    """Transfer existing routing evidence; never relabel it as a new measurement."""
    source = backend.document(backend.pin(source_pin))
    previous = profiler.from_record(source, expected_sha256=source["sha256"])
    before = {k: sorted(v) for k, v in previous.select(
        experts_per_layer, require_all_categories=False).items()}
    record = copy.deepcopy(source)
    record["source_dataset"] = dict(target_identity)
    record.pop("sha256")
    # Native profile canonicalization uses UTF-8 and default ensure_ascii=True.
    record["sha256"] = backend.digest(backend.canonical(record))
    current = profiler.from_record(record, expected_sha256=record["sha256"])
    after = {k: sorted(v) for k, v in current.select(
        experts_per_layer, require_all_categories=False).items()}
    backend.require(before == after, "Profile transfer would change the trained expert selection")
    backend.require(all(source[key] == record[key] for key in source
                        if key not in ("source_dataset", "sha256")),
                    "Profile transfer changed historical routing observations or statistics")
    receipt = {"schema": "dulche-alora-profile-transfer-v1", "kind": "transferred",
               "origin_profile": source_pin, "origin_dataset": source["source_dataset"],
               "target_manifest_sha256": target_identity["manifest_sha256"],
               "target_dataset_sha256": target_identity["dataset_sha256"],
               "target_profile_sha256": record["sha256"],
               "fresh_activation_observations": False, "fresh_observations": 0,
               "observations_reused": len(source["observations"]),
               "observations_sha256": backend.digest(backend.canonical(source["observations"])),
               "selected_experts_sha256": backend.digest(backend.canonical(before)),
               "selection_unchanged": True, "trained_checkpoint_plan_validation": "mandatory in native restore"}
    return record, receipt


def _relocate(value, old, new):
    if isinstance(value, str) and (value == str(old) or value.startswith(str(old) + "/")):
        return str(new) + value[len(str(old)):]
    if type(value) is list:
        return [_relocate(v, old, new) for v in value]
    if type(value) is dict:
        return {k: _relocate(v, old, new) for k, v in value.items()}
    return value


def _parents(path, root):
    missing = []
    parent = path.parent
    while parent != root and not parent.exists():
        missing.append(parent)
        parent = parent.parent
    for parent in reversed(missing):
        backend.make_directory(parent)


def require_template(template):
    backend.require(not any(key in template["recovered_backend"] for key in
                            ("objective_binding", "derivation_request", "template_deployment")),
                    "Use an original imported checkpoint template; cross-objective derived-template reuse is not supported")


def derive_bundle(template, template_pin, *, identifier, objective_pin, imported,
                  dataset_root, profile, profile_receipt, evaluation, request_pin, output):
    """Seal a new acyclic input graph; preserve template source/runtime/config."""
    require_template(template)
    backend.require(backend.ID.fullmatch(identifier), "Invalid derived workflow identifier")
    output, original = Path(output), Path(template["deployment"]["root"])
    backend.require(output.is_absolute() and original not in (output, *output.parents),
                    "Derived workflow must not overwrite or nest inside its template")
    backend.make_directory(output)
    for name in ("inputs", "bridge", "trainer", "trainer/source"):
        backend.make_directory(output / name)
    spec = _relocate(copy.deepcopy(template), original, output)
    sources = {}
    replaced = {"inputs/dataset.json", "inputs/profile.json", "inputs/effective-recipe.json"}
    all_pins = [*template["deployment"]["sources"], template["config"], template["profile"],
                template["dataset"]["manifest"], template["control_client"], template["pilot"]]
    for pin in all_pins:
        path = Path(pin["path"])
        if original in path.parents:
            relative = str(path.relative_to(original))
            if relative in replaced:
                continue
            destination = output / relative
            if str(destination) not in sources:
                _parents(destination, output)
                sources[str(destination)] = backend.copy_pin(pin, destination)
        else:
            backend.pin(pin)
            sources[pin["path"]] = pin
    spec["id"] = identifier
    dataset_pin = {"path": str(Path(dataset_root) / "manifest.json"),
                   "sha256": imported["manifest_sha256"]}
    spec["dataset"] = {"root": str(dataset_root),
                       "manifest": backend.copy_pin(dataset_pin, output / "inputs/dataset.json"),
                       "max_tokens": imported["max_tokens"], "vocab_size": imported["vocab_size"]}
    spec["profile"] = backend.write_new(output / "inputs/profile.json", backend.canonical(profile) + b"\n")
    spec["profile_record_sha256"] = profile["sha256"]
    receipt_pin = backend.write_new(output / "inputs/import-receipt.json", backend.canonical(imported) + b"\n")
    origin_pin = backend.copy_pin(profile_receipt["origin_profile"], output / "inputs/origin-profile.json")
    profile_receipt = {**profile_receipt, "origin_profile": origin_pin}
    transfer_pin = backend.write_new(output / "inputs/profile-transfer.json",
                                      backend.canonical(profile_receipt) + b"\n")
    evaluation = copy.deepcopy(evaluation)
    # The evaluator remains separately authored/pinned, never mentor-provided code.
    evaluator = backend.copy_pin(evaluation["gate_executable"], output / "inputs/evaluator")
    Path(evaluator["path"]).chmod(0o555)
    evaluation["gate_executable"] = evaluator
    for name in ("validation_benchmark", "final_benchmark"):
        if name in evaluation:
            # A projection manifest resolves split files relative to its own
            # immutable root. Moving only its JSON would silently break those
            # input paths; retain the exact externally reviewed artifact pin.
            backend.pin(evaluation[name])
            sources[evaluation[name]["path"]] = evaluation[name]
    objective = backend.document(backend.pin(objective_pin, 4*1024*1024))
    automatic_quality = objective.get("reviewed_import", {}).get("automatic_quality")
    if automatic_quality is not None:
        backend.fields(automatic_quality, ("schema", "template", "receipt"))
        backend.require(automatic_quality["schema"] == "train-local-quality-authority-v1",
                        "Unsupported automatic local quality authority")
        for pin in (automatic_quality["template"], automatic_quality["receipt"]):
            backend.pin(pin, 4*1024*1024)
            sources[pin["path"]] = pin
    choice = objective["training_setup"]
    seed = spec["recovered_backend"]["checkpoint"]
    backend.require(choice["starting_artifact"] == {"kind": "checkpoint", "sha256": seed["sha256"]} and
                    choice["backend_id"] == backend.BACKEND and
                    choice["reviewer_model"] == imported["reviewer"] and
                    choice.get("promotion_policy", "manual") == "manual",
                    "Derived objective setup differs from the recovered backend or evaluator")
    binding = {"schema": "train-objective-workflow-binding-v1",
               "objective_id": objective["id"], "objective_record_sha256": objective_pin["sha256"],
               "backend_id": backend.BACKEND, "import_receipt": receipt_pin,
               "reviewer_model": choice["reviewer_model"], "starting_artifact": choice["starting_artifact"],
               "evaluation": evaluation, "deployment": str(output / "deployment.json"),
               "profile_provenance": {"kind": "transferred", "receipt": transfer_pin}}
    binding_pin = backend.write_new(output / "inputs/train-binding.json", backend.canonical(binding)+b"\n")
    derivation_pin = backend.copy_pin(request_pin, output / "inputs/derivation-request.json")
    meta = spec["recovered_backend"]
    meta.update(template_deployment=template_pin, derivation_request=derivation_pin,
                objective_binding=binding_pin, corpus_policy=imported["corpus_policy"],
                profile_provenance={"kind": "transferred", "receipt": transfer_pin})
    recipe = {k: copy.deepcopy(spec[k]) for k in template
              if k not in ("request_sha256", "deployment", "recovered_backend")}
    recipe["schema"] = meta["source_recipe_schema"]
    effective = backend.write_new(output / "inputs/effective-recipe.json", backend.canonical(recipe)+b"\n")
    meta["effective_recipe"] = effective
    spec["request_sha256"] = effective["sha256"]
    for pin in (receipt_pin, transfer_pin, origin_pin, evaluator, binding_pin, derivation_pin, effective):
        sources[pin["path"]] = pin
    spec["deployment"]["sources"] = sorted(sources.values(), key=lambda p:p["path"])
    spec_pin = backend.write_new(output / "deployment.json", backend.canonical(spec)+b"\n")
    worker = backend.write_new(output / "worker", backend.launcher_source(spec["python"]["path"]), 0o555)
    workflow_pin = backend.write_new(output / "workflow.json",
                                     backend.canonical(backend.expected_workflow(spec, spec_pin, worker))+b"\n")
    result = {"schema": backend.DEPLOYMENT, "backend": backend.BACKEND, "deployment": spec_pin,
              "workflow": workflow_pin, "executable": worker, "missing": [],
              "worker_protocol": "checkpoint-yield-v1", "registered": False,
              "training_started": False, "gpu_qualified": False,
              "initialization_policy": meta["initialization_policy"],
              "objective_id": objective["id"], "profile_provenance": "transferred",
              "fresh_activation_observations": False}
    backend.write_new(output / "import.json", backend.canonical(result)+b"\n")
    for parent in sorted((p for p in output.rglob("*") if p.is_dir()),
                         key=lambda p:len(p.parts), reverse=True):
        parent.chmod(0o555)
    output.chmod(0o555)
    return result


def load_importer(ref):
    """Execute exactly the verified converter bytes under the donor package."""
    path = Path(ref["path"])
    raw = backend.pin(ref, 4*1024*1024)
    spec = importlib.util.spec_from_file_location("alora.candidate_import", path)
    backend.require(spec is not None, "Missing pinned corpus converter")
    module = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = module
    # Do not ask SourceFileLoader to reopen the path or consume cached bytecode.
    exec(compile(raw, str(path), "exec"), module.__dict__)
    return module


def convert(request_pin, output):
    """Fresh child entrypoint; use exact original runtime, native policy and tokenizer."""
    backend.require("alora" not in sys.modules and "custody" not in sys.modules and "torch" not in sys.modules,
                    "Objective conversion requires a fresh process with no other backend imported")
    req = backend.document(backend.pin(request_pin, 4*1024*1024))
    backend.fields(req, ("schema", "id", "template", "objective", "importer", "evaluation"))
    backend.require(req["schema"] == REQUEST, "Unsupported objective derivation request")
    template_pin = req["template"]
    template = backend.verify_deployment(template_pin["path"], template_pin["sha256"], runtime=False)
    require_template(template)
    backend.require(Path(sys.prefix).resolve() == Path(template["deployment"]["venv_root"]) and
                    Path(sys.executable).resolve() == Path(template["deployment"]["python_resolved"]["path"]),
                    "Use the original recovered virtual environment for conversion")
    # Metadata version checks precede binary tokenizer import; no Torch import.
    import importlib.metadata
    observed = {d.metadata["Name"]:d.version for d in importlib.metadata.distributions()}
    expected = backend.document(backend.pin(template["recovered_backend"]["distribution_lock"]))
    backend.require(backend.normalized_distributions(observed) == backend.normalized_distributions(expected),
                    "Conversion runtime differs from its recovered package lock")
    objective = backend.document(backend.pin(req["objective"], 4*1024*1024))
    backend.require(objective.get("state") == "prepared" and
                    objective.get("target_model") == template["model"] and
                    objective.get("device_ids") == [template["device"]],
                    "Objective differs from the selected template model or device")
    os.environ.update(CUDA_VISIBLE_DEVICES="", HF_HUB_OFFLINE="1", TRANSFORMERS_OFFLINE="1",
                      PYTHONDONTWRITEBYTECODE="1")
    sys.dont_write_bytecode = True
    sys.path.insert(0, template["deployment"]["source_root"])
    from alora.pilot import admit_pilot, validate_pilot_counts
    from alora.data import TrainingDataset, CATEGORIES
    from alora.profile import ActivationProfiler
    pilot_pin = template["pilot"]
    authorization = admit_pilot(pilot_pin)
    # Import the independently pinned generic converter into this native package,
    # so all relative parser/profile/custody imports resolve to the exact donor.
    importer = load_importer(req["importer"])
    identity = {"id": POLICY, "authorization": pilot_pin}
    policy = importer.CorpusPolicy(identity, tuple(CATEGORIES)+("uncategorized",),
              admit_pilot, lambda counts: validate_pilot_counts(counts, authorization),
              lambda *a, **kw: TrainingDataset(*a, **kw, pilot_authorization=authorization))
    root = Path(output)
    backend.make_directory(root)
    imported = importer.import_objective(Path(req["objective"]["path"]),
               record_sha256=req["objective"]["sha256"], output=root/"dataset", corpus_policy=policy)
    backend.require(imported["vocab_size"] == template["dataset"]["vocab_size"] and
                    imported["max_tokens"] <= template["dataset"]["max_tokens"],
                    "Converted corpus exceeds the recovered tokenizer/context contract")
    target_identity = {"manifest_sha256":imported["manifest_sha256"],
                       "dataset_sha256":imported["dataset_sha256"], "purpose":"real_training",
                       "format":"alora-pretokenized-jsonl-v1-pilot"}
    profile, transfer = transfer_profile(template["profile"], target_identity, profiler=ActivationProfiler,
                                         experts_per_layer=template["settings"]["experts_per_layer"])
    result = derive_bundle(template, template_pin, identifier=req["id"], objective_pin=req["objective"],
                           imported=imported, dataset_root=root/"dataset", profile=profile,
                           profile_receipt=transfer, evaluation=req["evaluation"],
                           request_pin=request_pin, output=root/"bundle")
    backend.require("torch" not in sys.modules, "Conversion unexpectedly imported a compute runtime")
    return result


def converter_sources():
    """Exact trusted service sources authorized by an opt-in template grant."""
    return [{"path": str(Path(__file__).with_name(name)),
             "sha256": backend.digest(backend.read_regular(Path(__file__).with_name(name)))}
            for name in ("alora_backend.py", "alora_objective.py")]


def _converter_program(template, root, sources, retained):
    program = ("#!" + template["python"]["path"] + " -I\n" +
        "import hashlib,json,os,resource,stat,sys,types\nfrom pathlib import Path\n" +
        "resource.setrlimit(resource.RLIMIT_AS,(2*1024**3,2*1024**3))\n" +
        "resource.setrlimit(resource.RLIMIT_CPU,(120,120))\n" +
        "root=Path(" + repr(str(root)) + ")\n" +
        "pins=" + repr(sources) + "\n" + r'''
def read(path):
    path = Path(path)
    if not path.is_absolute() or ".." in path.parts or path.parent != root:
        raise ValueError("Invalid frozen conversion source path")
    fd = os.open("/", os.O_PATH | os.O_DIRECTORY | os.O_CLOEXEC)
    try:
        for name in path.parts[1:-1]:
            nxt = os.open(name, os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=fd)
            os.close(fd)
            fd = nxt
        item = os.open(path.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=fd)
    finally:
        os.close(fd)
    with os.fdopen(item, "rb") as stream:
        before = os.fstat(stream.fileno())
        if not stat.S_ISREG(before.st_mode) or before.st_size > 4*1024*1024:
            raise ValueError("Invalid bounded conversion source")
        raw = stream.read(4*1024*1024+1)
        after = os.fstat(stream.fileno())
    if len(raw) > 4*1024*1024 or any(getattr(before,k) != getattr(after,k) for k in
            ("st_dev","st_ino","st_size","st_mtime_ns","st_ctime_ns")):
        raise ValueError("Frozen conversion source changed during read")
    return raw

verified = []
for pin in pins:
    raw = read(pin["path"])
    if hashlib.sha256(raw).hexdigest() != pin["sha256"]:
        raise ValueError("Frozen conversion source changed")
    verified.append((pin, raw))
os.environ.update(CUDA_VISIBLE_DEVICES="",HF_HUB_OFFLINE="1",TRANSFORMERS_OFFLINE="1")
sys.dont_write_bytecode = True
for pin, raw in verified:
    name = Path(pin["path"]).stem
    module = types.ModuleType(name)
    module.__file__ = pin["path"]
    module.__package__ = ""
    sys.modules[name] = module
    exec(compile(raw, pin["path"], "exec"), module.__dict__)
''' +
        "result=sys.modules['alora_objective'].convert(" + repr(retained) + ",root/'result')\n" +
        "print(json.dumps(result,sort_keys=True),flush=True)\n")
    return program.encode()


def verify_converter(request_pin, directory, authority_sources):
    """Rebuild the fixed command bytes; metadata alone cannot authorize code."""
    backend.require(type(authority_sources) is list and len(authority_sources) == 2 and
                    [Path(p["path"]).name for p in authority_sources] ==
                    ["alora_backend.py", "alora_objective.py"], "Converter source authority differs")
    req = backend.document(backend.pin(request_pin, 4*1024*1024))
    backend.fields(req, ("schema", "id", "template", "objective", "importer", "evaluation"))
    backend.require(req.get("schema") == REQUEST, "Unsupported objective conversion request")
    template = backend.verify_deployment(req["template"]["path"], req["template"]["sha256"])
    require_template(template)
    root = Path(directory)
    sources = []
    for original in authority_sources:
        raw = backend.pin(original, 4*1024*1024)
        retained = {"path": str(root/Path(original["path"]).name), "sha256": original["sha256"]}
        backend.require(backend.pin(retained, 4*1024*1024) == raw,
                        "Frozen converter source differs from its template authority")
        sources.append(retained)
    retained = {"path": str(root/"request.json"), "sha256": request_pin["sha256"]}
    backend.pin(retained, 4*1024*1024)
    backend.pin(req["importer"], 4*1024*1024)
    raw = _converter_program(template, root, sources, retained)
    executable = {"path": str(root/"convert"), "sha256": backend.digest(raw)}
    backend.require(backend.pin(executable, 4*1024*1024) == raw,
                    "Frozen converter executable differs from the fixed service program")
    expected = {"schema": "dulche-alora-conversion-command-v1", "executable": executable,
                "arguments": [], "cwd": str(root), "request": retained,
                "inputs": sources+[retained, req["importer"]],
                "memory_limit_bytes": 2*1024**3, "cpu_seconds": 120,
                "requires_wall_deadline": True, "training_started": False, "gpu_qualified": False}
    actual = backend.document(backend.read_regular(root/"command.json", 4*1024*1024))
    backend.require(actual == expected, "Frozen converter contract differs from its fixed program")
    return actual


def prepare_converter(request_pin, directory):
    """Freeze a CPU conversion command for a trusted service tool, without running it.

    The command uses the original interpreter with isolated imports. The copied
    bridge checks its full source closure before importing converter code.
    A service caller must retain its command/exit/log receipt and deadline.
    """
    req = backend.document(backend.pin(request_pin, 4*1024*1024))
    backend.fields(req, ("schema", "id", "template", "objective", "importer", "evaluation"))
    backend.require(req.get("schema") == REQUEST, "Unsupported objective conversion request")
    backend.pin(req["importer"], 4*1024*1024)
    template = backend.verify_deployment(req["template"]["path"], req["template"]["sha256"])
    require_template(template)
    root = Path(directory)
    backend.make_directory(root)
    sources = []
    for name in ("alora_backend.py", "alora_objective.py"):
        sources.append(backend.write_new(root/name, backend.read_regular(Path(__file__).with_name(name))))
    retained = backend.copy_pin(request_pin, root/"request.json")
    # No inline user code, shell interpolation, installs or Torch import.
    # Resource limits apply before any pinned source is read. Execute the exact
    # verified bytes rather than reopening a module through the import system.
    program = _converter_program(template, root, sources, retained)
    executable = backend.write_new(root/"convert", program, 0o555)
    record = {"schema": "dulche-alora-conversion-command-v1", "executable": executable,
              "arguments": [], "cwd": str(root), "request": retained,
              "inputs": sources+[retained, req["importer"]],
              "memory_limit_bytes": 2*1024**3, "cpu_seconds": 120,
              "requires_wall_deadline": True, "training_started": False, "gpu_qualified": False}
    backend.write_new(root/"command.json", backend.canonical(record)+b"\n")
    # The child owns its new result directory. The source files are read-only.
    return record


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--request", type=Path, required=True)
    parser.add_argument("--sha256", required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args(argv)
    print(json.dumps(convert({"path":str(args.request),"sha256":args.sha256},args.output),
                     sort_keys=True, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
