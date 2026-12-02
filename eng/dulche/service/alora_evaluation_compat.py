"""Exact imported-seed source provenance for independent CPU evaluation only.

This is not a training identity migration. The original checkpoint and adapter
remain unchanged; only the five reviewed, byte-specific source transitions below
may explain the aggregate backend manifest difference at evaluation.
"""
from __future__ import annotations

import os
from pathlib import Path
import stat

import alora_backend as backend

SCHEMA = "dulche-alora-imported-seed-evaluation-compatibility-v1"
ORIGINAL_SHA = "90527eb80359d3678aa15096b7cdb2b597912e3e01f2d36fff2bc0a9ddd3fba3"
CURRENT_SHA = "df30df9f95767deab5c312fda1bc73b11de455251594522f80091b56f89cd039"
SEED_SHA = "0dca10a9cb13774d8c841c48cc411cfa56bdcfc7612242dc40eed3f51561de7e"
ADAPTER_SHA = "2e88d67e40b28740ed0f4a497695f138e7b1feb0b6c8c2f116d0fc40a38f4125"
TRANSITIONS = {
    "curriculum.py": ("51719b666c7abefdf8eaedcf6f0d10fe90d3c42c8ba0af9524dec4b59ca049bb",
                      "cec22184b92cd0a0975df136958cb4dd4f05379c7a1de304c8977e05de47b3c0",
                      "Existing Round2 curriculum categories and proportions"),
    "data.py": ("0283fa647ae9b84309a8090f23823269e822f0c8f20ae57ad579738c248227b8",
                "dc38ee5fd49975d1898983a1bf366bc814553edefe5942ce2b820241c51a9d23",
                "Existing Round2 category names; token and row contracts retained"),
    "pilot.py": ("3acf92829e991088a7c9a683692d23c5e89a7061bda79e9cedc40c53436f8adc",
                 "511df2260f03e37b21b3ad912827c20bfb4de5704f562f600daf78017c311644",
                 "Existing dated Round2 authorization and supplied-category counts"),
    "gguf_store.py": ("163b63f47d1593d72822dd5ea4c0f3be528071b0952515a85bef499083a65676",
                      "4d6bbaea21cd3066e0ff204dfc0ddc78464431d33a7faee7aed950eacdf56c45",
                      "Reviewed full-content source identity alias; live stat checks retained"),
    "workflow.py": ("024cbd1b8ffd35a4e4fbd63d2dffc8110d68266e78efde58517bb58cafae0746",
                    "0ac7e6ffcff34a41af288134a95be6af74e5b03953b090f053b7936584a53e5f",
                    "Existing pinned shared training lock included in read roots"),
}
SOURCE_COUNT = 30
GGUF_FILES = ("constants.py", "gguf_reader.py", "quants.py")
SCOPE = "Exact imported seed CPU evaluation; no checkpoint rewrite, optimizer update or promotion"
require = backend.require


def exact_pin(value):
    return {key: value[key] for key in ("path", "sha256")}


def source_files(root):
    root = Path(root)
    fd = backend.directory(root, readable=True)
    try:
        names = sorted(name for name in os.listdir(fd)
                       if name.endswith(".py") and not name.startswith("test_"))
        require(len(names) == SOURCE_COUNT, "Complete reviewed 30-file backend source set required")
        for name in names:
            require(stat.S_ISREG(os.stat(name, dir_fd=fd, follow_symlinks=False).st_mode),
                    "Backend source must be an ordinary file")
        return {name: backend.read_regular(root/name, 4*1024*1024) for name in names}
    finally:
        os.close(fd)


def declared_sources(spec):
    root = Path(spec["deployment"]["root"])/"trainer/source/alora"
    refs = [item for item in spec["deployment"]["sources"]
            if Path(item["path"]).parent == root and Path(item["path"]).suffix == ".py"
            and not Path(item["path"]).name.startswith("test_")]
    values = {Path(item["path"]).name: item for item in refs}
    require(len(values) == len(refs) == SOURCE_COUNT,
            "Current backend source closure is incomplete or ambiguous")
    return values


def runtime_manifest(spec):
    # Read the pinned original environment metadata; do not import Torch/NumPy.
    lock = backend.document(backend.pin(spec["recovered_backend"]["distribution_lock"]))
    root = Path(spec["deployment"]["venv_root"])/"lib/python3.12/site-packages/gguf"
    refs = {name: {"path": str(root/name),
                   "sha256": backend.digest(backend.read_regular(root/name, 4*1024*1024))}
            for name in GGUF_FILES}
    require(type(lock.get("gguf")) is str and type(lock.get("numpy")) is str,
            "Original GGUF/NumPy environment metadata is unavailable")
    return {"schema": 1, "gguf_version": lock["gguf"], "numpy_version": lock["numpy"],
            "gguf_sources": {name: item["sha256"] for name, item in refs.items()}}, refs


def check_manifests(original, current):
    keys = {"schema", "gguf_version", "numpy_version", "gguf_sources", "alora_sources"}
    require(type(original) is dict and type(current) is dict
            and set(original) == set(current) == keys and original["schema"] == current["schema"] == 1,
            "Unexpected backend manifest fields")
    old, new = original["alora_sources"], current["alora_sources"]
    require(type(old) is dict and type(new) is dict and set(old) == set(new)
            and len(old) == SOURCE_COUNT, "Complete original/current backend manifests differ in membership")
    changes = {name for name in old if old[name] != new[name]}
    require(changes == set(TRANSITIONS), "An unlisted or missing backend source transition was found")
    for name, (before, after, _) in TRANSITIONS.items():
        require(old[name] == before and new[name] == after,
                "A reviewed byte-specific backend source transition changed: "+name)
    require({key: original[key] for key in keys if key != "alora_sources"}
            == {key: current[key] for key in keys if key != "alora_sources"},
            "GGUF source or environment identity changed")
    require(backend.digest(backend.canonical(original)) == ORIGINAL_SHA
            and backend.digest(backend.canonical(current)) == CURRENT_SHA,
            "Original/current complete backend manifest digest differs")


def prepare(request, spec, spec_pin, output):
    backend.fields(request, ("original_backend_root", "seed_adapter"))
    require(spec["recovered_backend"]["checkpoint"]["sha256"] == SEED_SHA
            and spec["recovered_backend"]["checkpoint"]["steps"] == 466
            and request["seed_adapter"]["sha256"] == ADAPTER_SHA,
            "Source compatibility applies only to the exact 466-update imported seed and adapter")
    adapter = backend.pin(request["seed_adapter"], 16*1024*1024)
    seed = exact_pin(spec["recovered_backend"]["checkpoint"])
    backend.pin(seed, spec["limits"]["max_checkpoint_bytes"])
    original_raw = source_files(request["original_backend_root"])
    current_raw = source_files(Path(spec["deployment"]["root"])/"trainer/source/alora")
    declared = declared_sources(spec)
    require(set(current_raw) == set(declared)
            and all(backend.digest(raw) == declared[name]["sha256"] for name, raw in current_raw.items()),
            "Current source bytes differ from the registered deployment")
    runtime, gguf = runtime_manifest(spec)
    original = {**runtime, "alora_sources": {name: backend.digest(raw) for name, raw in original_raw.items()}}
    current = {**runtime, "alora_sources": {name: backend.digest(raw) for name, raw in current_raw.items()}}
    check_manifests(original, current)
    output = Path(output)
    backend.make_directory(output)
    def freeze(name, manifest, values):
        folder = output/name
        backend.make_directory(folder)
        refs = [backend.write_new(folder/file, raw) for file, raw in sorted(values.items())]
        return {"manifest": backend.write_new(folder/"manifest.json", backend.canonical(manifest)+b"\n"),
                "sources": refs}
    left = freeze("original", original, original_raw)
    right = freeze("current", current, current_raw)
    folder = output/"gguf"
    backend.make_directory(folder)
    gguf_pins = [backend.copy_pin(gguf[name], folder/name) for name in GGUF_FILES]
    receipt = {"schema": SCHEMA, "scope": SCOPE, "deployment": exact_pin(spec_pin),
               "checkpoint": seed, "native_updates": 466,
               "adapter": backend.write_new(output/"seed-adapter.safetensors", adapter),
               "original": left, "current": right, "gguf_sources": gguf_pins,
               "distribution_lock": backend.copy_pin(spec["recovered_backend"]["distribution_lock"],
                                                     output/"distributions.json"),
               "transitions": [{"path": name, "before_sha256": before, "after_sha256": after, "scope": scope}
                               for name, (before, after, scope) in sorted(TRANSITIONS.items())],
               "checkpoint_identity_rewritten": False, "model_math_changed": False,
               "runtime_evaluation_performed": False}
    return backend.write_new(output/"compatibility.json", backend.canonical(receipt)+b"\n")


def verify(reference, spec, spec_pin):
    value = backend.document(backend.pin(reference, 4*1024*1024))
    backend.fields(value, ("schema", "scope", "deployment", "checkpoint", "native_updates",
                          "adapter", "original", "current", "gguf_sources", "distribution_lock",
                          "transitions", "checkpoint_identity_rewritten", "model_math_changed",
                          "runtime_evaluation_performed"))
    require(value["schema"] == SCHEMA and value["scope"] == SCOPE
            and value["deployment"] == exact_pin(spec_pin)
            and value["checkpoint"] == exact_pin(spec["recovered_backend"]["checkpoint"])
            and value["checkpoint"]["sha256"] == SEED_SHA
            and value["native_updates"] == spec["recovered_backend"]["checkpoint"]["steps"] == 466
            and value["adapter"]["sha256"] == ADAPTER_SHA
            and value["checkpoint_identity_rewritten"] is False and value["model_math_changed"] is False
            and value["runtime_evaluation_performed"] is False, "Evaluation source compatibility custody changed")
    expected = [{"path": name, "before_sha256": before, "after_sha256": after, "scope": scope}
                for name, (before, after, scope) in sorted(TRANSITIONS.items())]
    require(value["transitions"] == expected, "Named source transition receipt changed")
    manifests = []
    for side in ("original", "current"):
        retained = value[side]
        backend.fields(retained, ("manifest", "sources"))
        manifest = backend.document(backend.pin(retained["manifest"], 4*1024*1024))
        refs = retained["sources"]
        require(type(refs) is list and len(refs) == SOURCE_COUNT
                and len({Path(item["path"]).name for item in refs}) == SOURCE_COUNT,
                "Frozen complete source set is unavailable")
        hashes = {Path(item["path"]).name: backend.digest(backend.pin(item, 4*1024*1024)) for item in refs}
        require(hashes == manifest["alora_sources"], "Frozen source bytes differ from the complete manifest")
        manifests.append(manifest)
    check_manifests(*manifests)
    live = declared_sources(spec)
    require({name: backend.digest(backend.pin(pin, 4*1024*1024)) for name, pin in live.items()}
            == manifests[1]["alora_sources"], "Current deployment source custody changed")
    runtime, _ = runtime_manifest(spec)
    require({key: manifests[1][key] for key in runtime} == runtime,
            "Current environment differs from source compatibility evidence")
    refs = value["gguf_sources"]
    require(type(refs) is list and len(refs) == 3
            and {Path(item["path"]).name: backend.digest(backend.pin(item, 4*1024*1024)) for item in refs}
            == runtime["gguf_sources"], "Frozen GGUF execution source bytes changed")
    require(backend.pin(value["distribution_lock"]) ==
            backend.pin(spec["recovered_backend"]["distribution_lock"]),
            "Original distribution metadata changed")
    backend.pin(value["adapter"], 16*1024*1024)
    return value, manifests


def accept(reference, spec, spec_pin, checkpoint, adapter, reported, expected):
    require(checkpoint.get("kind") == "imported-seed" and checkpoint.get("native_updates") == 466
            and checkpoint.get("sha256") == SEED_SHA and adapter.get("sha256") == ADAPTER_SHA,
            "Only the exact imported seed adapter may use evaluation source compatibility")
    value, (original, current) = verify(reference, spec, spec_pin)
    require(exact_pin(checkpoint) == value["checkpoint"]
            and reported.get("backend_source_sha256") == CURRENT_SHA
            and reported.get("backend_source_manifest") == current
            and expected.get("backend_source_sha256") == ORIGINAL_SHA,
            "Observed loader does not match the exact source compatibility manifests")
    require(backend.digest(backend.pin(exact_pin(adapter), 16*1024*1024)) == ADAPTER_SHA,
            "Exported imported-seed adapter changed")
    return {"receipt": reference, "scope": SCOPE, "checkpoint": value["checkpoint"],
            "adapter_sha256": ADAPTER_SHA, "original_manifest": value["original"]["manifest"],
            "current_manifest": value["current"]["manifest"], "transitions": value["transitions"],
            "checkpoint_identity_rewritten": False, "other_loader_checks_retained": True,
            "adapter_plan_shape_dtype_and_finite_checks_retained": True}
