"""Integrity boundary for 9to1's pinned Volta Forever VM runtime.

The two tree digests bind every shipped source/payload entry to the reviewed
release. Updating the dependency intentionally requires updating these pins,
the vendored lock and the runtime qualification evidence together.
"""
from __future__ import annotations

import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import os
import stat

SOURCE_COMMIT = "3acad54248ed0954a6bf7a8dcd51202dda0cc1ed"
SOURCE_ARCHIVE = "6cef50b1d9ca4198f0955ae47cb0120200a2dbd663b355f58b87a343be6f6f38"
RELEASE_SHA256 = "5fd641fc8cdb0f83584206e5c0c799b977bbf9692d9cb63608ac5a71d45f75e6"
SOURCE_TREE = "453a7744a20a51e220fdc5926bc191b87f182baf4bb0161471bb35d65753e1ed"
PAYLOAD_TREE = "412b9450aacc06f5e465bd6be1a14299804d5735ff9b9567bb68183e60d07c9b"
HEX64 = re.compile(r"[0-9a-f]{64}\Z")


def _relative(value):
    return (isinstance(value, str) and bool(value)
            and not PurePosixPath(value).is_absolute()
            and str(PurePosixPath(value)) == value and ".." not in PurePosixPath(value).parts)


def _tree(section, expected):
    files, links = section.get("files_sha256"), section.get("symlinks", {})
    if (not isinstance(files, dict) or not files or not isinstance(links, dict)
            or any(not _relative(k) or not isinstance(v, str) or not HEX64.fullmatch(v)
                   for k, v in files.items())
            or any(not _relative(k) or not _relative(v) for k, v in links.items())):
        raise ValueError("The Volta Forever file manifest is invalid")
    encoded = json.dumps({"files_sha256": files, "symlinks": links},
                         sort_keys=True, separators=(",", ":")).encode()
    if hashlib.sha256(encoded).hexdigest() != expected:
        raise ValueError("The Volta Forever file manifest differs from the pinned release")


def load_lock(path=None, *, verify_source=False):
    if path is None:
        installed = Path(__file__).with_name("volta-forever.lock.json")
        path = installed if installed.is_file() else Path(__file__).parent.parent / "vendor/volta-forever.lock.json"
    path = Path(path)
    if path.is_symlink() or path.stat().st_size > 1_048_576:
        raise ValueError("The Volta Forever source lock is not a bounded regular file")
    lock = json.loads(path.read_text())
    source, release = lock.get("source", {}), lock.get("release", {})
    if (lock.get("schema") != "9to1.volta-forever/v1"
            or lock.get("upstream_repository") != "https://github.com/nbald/volta-forever"
            or source.get("commit") != SOURCE_COMMIT or source.get("tag") != "v0.1.6"
            or source.get("archive_sha256") != SOURCE_ARCHIVE
            or release.get("version") != "0.1.6" or release.get("sha256") != RELEASE_SHA256
            or release.get("version_file") != "0.1.6 3acad54"):
        raise ValueError("Volta Forever is not pinned to the reviewed source and release")
    _tree(source, SOURCE_TREE)
    _tree(release, PAYLOAD_TREE)
    if verify_source:
        # Used by deployment while the original repository is available. The
        # installed release then hashes this lock in its own immutable manifest.
        root = path.parent / "volta-forever/source"
        if not root.is_dir() or root.is_symlink():
            raise ValueError("The vendored Volta Forever source is unavailable")
        for relative, expected in source["files_sha256"].items():
            file = root / relative
            if file.is_symlink() or hashlib.sha256(file.read_bytes()).hexdigest() != expected:
                raise ValueError("The vendored Volta Forever source changed: " + relative)
        for relative, target in source["symlinks"].items():
            file = root / relative
            if not file.is_symlink() or str(file.readlink()) != target:
                raise ValueError("The vendored Volta Forever source link changed: " + relative)
    return lock


def _absolute(value):
    return (isinstance(value, str) and len(value) < 4096
            and PurePosixPath(value).is_absolute() and str(PurePosixPath(value)) == value
            and ".." not in PurePosixPath(value).parts
            and not any(c in value for c in ("\0", "\n", "\r", ":")))


def guest_recipe(value):
    """Return only a validated VM-side wrapper recipe with frozen payload hashes."""
    if (not isinstance(value, dict)
            or value.get("schema") != "9to1.volta-forever-guest/v1"
            or value.get("source_commit") != SOURCE_COMMIT
            or value.get("release_sha256") != RELEASE_SHA256
            or value.get("payload_sha256") != PAYLOAD_TREE
            or not _absolute(value.get("root")) or not _absolute(value.get("cuda12"))
            or not isinstance(value.get("driver_version"), str)
            or not re.fullmatch(r"[0-9]+(?:\.[0-9]+){1,3}", value["driver_version"])):
        raise ValueError("The V100 VM needs its exact pinned Volta Forever guest manifest")
    # VF adapts applications, not the kernel driver. R580 is both the first
    # CUDA 13 branch and the last branch that supports the physical Volta GPU.
    # The exact patch version remains bound to the qualification fingerprint.
    if not value["driver_version"].startswith("580."):
        raise ValueError("The pinned Volta Forever V100 runtime requires an R580 guest driver")
    files, links = value.get("cuda12_files_sha256"), value.get("cuda12_symlinks")
    if (not isinstance(files, dict) or not files or len(files) > 512
            or not isinstance(links, dict) or len(links) > 512
            or any(not _relative(k) or not isinstance(v, str) or not HEX64.fullmatch(v)
                   for k, v in files.items())
            or any(not _relative(k) or not _relative(v) for k, v in links.items())):
        raise ValueError("The V100 runtime requires its frozen CUDA 12 dependency files")
    lock = load_lock()
    release = lock["release"]
    # A caller cannot substitute a matching launcher with different proxy libraries.
    for key in ("files_sha256", "symlinks"):
        if key in value and value[key] != release[key]:
            raise ValueError("The guest Volta Forever payload differs from the source lock")
    return {key: value[key] for key in
            ("schema", "source_commit", "release_sha256", "payload_sha256", "root", "cuda12",
             "driver_version", "cuda12_files_sha256", "cuda12_symlinks")} | {
                "files_sha256": release["files_sha256"], "symlinks": release["symlinks"]}


def pool_fingerprint(recipe):
    """Qualify one model/build/placement and dependency set, never a GPU class."""
    from pooled_backend import RTX_UUID
    from v100_recover import V100_UUID
    from engine_profiles import INKLING_POOL
    wrapper = guest_recipe(recipe.get("volta_forever"))
    if (recipe.get("alias") != INKLING_POOL
            or recipe.get("physical_devices") != ["rtx5080", "v100"]
            or recipe.get("v100_uuid") != V100_UUID
            or wrapper["cuda12"] not in recipe.get("rpc_library_dirs", [])
            or any(not isinstance(recipe.get(key), str) or not HEX64.fullmatch(recipe[key])
                   for key in ("backend_sha256", "rpc_sha256"))
            or not isinstance(recipe.get("model_identity"), dict)):
        raise ValueError("The Volta Forever qualification must identify the exact paired RPC recipe")
    fields = {key: recipe.get(key) for key in
              ("backend_path", "backend_sha256", "backend_bundle_sha256",
               "backend_source_commit", "backend_source_patch_sha256",
               "rpc_path", "rpc_sha256", "library_dirs", "rpc_library_dirs",
               "path", "context", "threads", "split_weights")}
    fields.update(contract="9to1.volta-forever-pool/v1", alias=recipe["alias"],
                  gpu_uuids=[RTX_UUID, V100_UUID],
                  model_identity={key: recipe["model_identity"].get(key) for key in ("sha256", "bytes")},
                  parallel=recipe.get("parallel", 1), kv_type=recipe.get("kv_type", "f16"),
                  cpu_moe_layers=recipe.get("cpu_moe_layers", 0),
                  display_reserved_bytes=recipe.get("display_reserved_bytes", 1_400_000_000),
                  draft=recipe.get("draft", {"enabled": False}), volta_forever=wrapper)
    return hashlib.sha256(json.dumps(fields, sort_keys=True, separators=(",", ":"),
                                     allow_nan=False).encode()).hexdigest()


def require_pool(recipe):
    """Experimental admission needs a completed exact-output fixture for this recipe.

    This is deliberately separate from broad V6 readiness; context, batching,
    cancellation and worker-recovery evidence still remain to be qualified.
    """
    wrapper = guest_recipe(recipe.get("volta_forever"))
    fingerprint = pool_fingerprint(recipe)
    receipt = recipe.get("volta_forever_qualification")
    if (not isinstance(receipt, dict)
            or receipt.get("schema") != "9to1.volta-forever-pool-qualification/v1"
            or receipt.get("recipe_sha256") != fingerprint
            or not _absolute(receipt.get("evidence_path"))
            or not isinstance(receipt.get("evidence_sha256"), str)
            or not HEX64.fullmatch(receipt["evidence_sha256"])):
        raise ValueError("This exact Volta Forever mixed-GPU recipe still requires model qualification")
    path = Path(receipt["evidence_path"])
    info = path.lstat()
    if (not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid()
            or info.st_mode & 0o022 or info.st_size > 1_048_576):
        raise ValueError("The mixed-GPU qualification evidence is not owned, protected and bounded")
    raw = path.read_bytes()
    if hashlib.sha256(raw).hexdigest() != receipt["evidence_sha256"]:
        raise ValueError("The mixed-GPU qualification evidence changed")
    evidence = json.loads(raw)
    if (not isinstance(evidence, dict)
            or evidence.get("schema") != receipt["schema"]
            or evidence.get("recipe_sha256") != fingerprint
            or evidence.get("qualification_scope") != "fixed-inkling-completed-greedy-fixture"
            or evidence.get("finish_reason") != "stop"
            or not isinstance(evidence.get("final_content"), str)
            or not evidence["final_content"].strip()
            or evidence["final_content"].strip() != evidence.get("expected_final")
            or type(evidence.get("completion_tokens")) is not int
            or type(evidence.get("max_tokens")) is not int
            or not 1 <= evidence["completion_tokens"] <= evidence["max_tokens"] <= 128
            or evidence.get("greedy_match") is not True
            or evidence.get("dual_allocations_observed") is not True
            or evidence.get("stop_verified") is not True
            or not isinstance(evidence.get("baseline_output_sha256"), str)
            or not HEX64.fullmatch(evidence["baseline_output_sha256"])
            or evidence.get("candidate_output_sha256") != evidence["baseline_output_sha256"]):
        raise ValueError("The mixed-GPU evidence does not prove exact output, dual use and verified release")
    return wrapper


def require_candidate(recipe, intent_path):
    """Explicit isolated qualification, with every runtime/guard check retained.

    The public service launcher never enables this path. It exists to gather
    model evidence before a production recipe can have a qualification receipt.
    """
    if not _absolute(str(intent_path) if intent_path is not None else None):
        raise ValueError("Qualification requires an absolute private candidate intent")
    path = Path(intent_path)
    info = path.lstat()
    if (not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid()
            or info.st_mode & 0o077 or info.st_size > 16384):
        raise ValueError("Qualification intent must be a private owned bounded file")
    intent = json.loads(path.read_text())
    if (not isinstance(intent, dict)
            or intent.get("schema") != "9to1.volta-forever-candidate/v1"
            or intent.get("recipe_sha256") != pool_fingerprint(recipe)
            or intent.get("state_dir") != str(path.parent)
            or path.name != "qualification-intent.json"
            or Path(recipe.get("guard_config", "")).parent != path.parent.parent):
        raise ValueError("The qualification intent does not identify this isolated recipe")
    return guest_recipe(recipe["volta_forever"])
