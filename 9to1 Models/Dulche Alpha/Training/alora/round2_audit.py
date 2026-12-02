"""Read-only audit of a recovered Round 2 donor; never imports Torch or runs it.

The recorded environment is a recovery lead, not an installed or working
backend. Exact owner-pinned donor evidence is required; no environment is
created and no inferred kernel, version, path, or training recipe is used.
"""
from __future__ import annotations

import importlib.metadata
from pathlib import Path
import platform
import re
import sys

from custody.artifacts import checked_path, relative_parts
from .workflow import _python_pins, read_json, verify_artifact

RECORDED_PYTHON = "3.12.3"
RECORDED_DISTRIBUTIONS = {
    "torch": "2.13.0+cu130", "numpy": "2.5.4", "safetensors": "0.8.0",
    "transformers": "5.20.1", "triton": "3.7.1",
}
RECORDED_PAYLOADS = {
    "recovery/text-only-model/native-checkpoint/payload":
        "2f6fdb818304b74ed6119c20e4445e7711fba6eb1f681027620a9c1890deedd2",
    "recovery/multimodal-model/native-checkpoint/payload":
        "0dca10a9cb13774d8c841c48cc411cfa56bdcfc7612242dc40eed3f51561de7e",
}
REQUIRED_SOURCES = {
    "trainer/launch_round2.py", "trainer/round2_migration.py",
    "trainer/request-rehearsal.json", "training-supervisor/supervisor.py",
    "recovery/recovery-manifest.json",
}
SHA = re.compile(r"[0-9a-f]{64}\Z")
NAME = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,127}\Z")


def _fields(value, keys):
    if type(value) is not dict or set(value) != set(keys):
        raise ValueError("Unexpected recovered donor audit fields")
    return value


def _digest(value):
    if type(value) is not str or not SHA.fullmatch(value):
        raise ValueError("Exact recovered SHA-256 is required")
    return value


def _dist_name(name):
    if type(name) is not str or not NAME.fullmatch(name):
        raise ValueError("Invalid distribution name")
    return re.sub(r"[-_.]+", "-", name).lower()


def _lock(values):
    if type(values) is not dict or not 5 <= len(values) <= 2048:
        raise ValueError("Complete recovered distribution version lock required")
    result = {}
    for name, version in values.items():
        key = _dist_name(name)
        if (key in result or type(version) is not str or not version
                or len(version) > 128 or any(c.isspace() for c in version)):
            raise ValueError("Duplicate or invalid locked distribution")
        result[key] = version
    for name, expected in RECORDED_DISTRIBUTIONS.items():
        if result.get(name) != expected:
            raise ValueError("Recovered lock differs from recorded Round 2 " + name)
    return result


def _installed():
    values = {}
    for distribution in importlib.metadata.distributions():
        name = _dist_name(distribution.metadata["Name"])
        if name in values:
            raise ValueError("Duplicate installed distribution metadata: " + name)
        values[name] = distribution.version
    return values


def _check_versions(lock, *, python_version, installed):
    if python_version != RECORDED_PYTHON:
        raise ValueError("Python differs from recorded Round 2 version")
    expected = _lock(lock)
    actual = _lock(installed)
    if expected != actual:
        missing = sorted(expected.keys() - actual.keys())
        extra = sorted(actual.keys() - expected.keys())
        different = sorted(k for k in expected.keys() & actual.keys() if expected[k] != actual[k])
        raise ValueError("Recovered environment metadata mismatch: "
                         f"missing={missing[:20]} extra={extra[:20]} changed={different[:20]}")
    return len(expected)


def _root_pin(root, relative, expected, limit):
    # Relative path validation belongs to existing custody code; no links,
    # traversal, or path guessing. Limit is a trusted local audit bound.
    path = root.joinpath(*relative_parts(relative))
    verify_artifact({"path": str(path), "sha256": _digest(expected)}, limit=limit)


def audit_round2(request_path, *, request_sha256, _versions=_installed):
    """Audit approved recovered bytes/metadata; not a launch or admission API."""
    verify_artifact({"path": str(request_path), "sha256": _digest(request_sha256)}, limit=1024*1024)
    request = read_json(request_path, sha256=request_sha256, limit=1024*1024)
    _fields(request, ("schema", "operation_root", "python", "pyvenv_cfg",
                      "distribution_lock", "source_files", "kernel_files",
                      "original_recipe", "successful_update_receipt", "global_lock_path"))
    if request["schema"] != "alora-round2-recovered-audit-v1":
        raise ValueError("Unknown recovered donor audit schema")
    root = Path(request["operation_root"])
    checked_path(root, directory=True)
    # Preserve exact venv spelling, rather than comparing only its symlink target.
    python = request["python"]
    _fields(python, ("path", "sha256"))
    if Path(sys.executable) != Path(python["path"]):
        raise ValueError("Run the audit with the recovered venv interpreter itself")
    resolved, config, venv = _python_pins(python)
    if config != request["pyvenv_cfg"] or Path(sys.prefix).resolve() != Path(venv):
        raise ValueError("Recovered virtual environment configuration differs")
    lock_pin = request["distribution_lock"]
    verify_artifact(lock_pin, limit=1024*1024)
    lock = read_json(lock_pin["path"], sha256=lock_pin["sha256"], limit=1024*1024)
    packages = _check_versions(lock, python_version=platform.python_version(), installed=_versions())
    source, kernels = request["source_files"], request["kernel_files"]
    if (type(source) is not dict or not REQUIRED_SOURCES <= source.keys() or len(source) > 2048
            or type(kernels) is not dict or not 1 <= len(kernels) <= 2048
            or source.keys() & kernels.keys()):
        raise ValueError("Recovered launcher, source closure and separate kernel pins are required")
    for relative, sha in {**source, **kernels}.items():
        _root_pin(root, relative, sha, 64*1024*1024)
    for relative, sha in RECORDED_PAYLOADS.items():
        _root_pin(root, relative, sha, 64*1024**3)
    # The original recipe and actual successful update receipt must be
    # retained separately. A hash match is not arithmetic/semantic proof.
    recipe = verify_artifact(request["original_recipe"], limit=16*1024*1024)
    receipt = verify_artifact(request["successful_update_receipt"], limit=16*1024*1024)
    if recipe == receipt or request["original_recipe"]["sha256"] == request["successful_update_receipt"]["sha256"]:
        raise ValueError("Original recipe and successful-update receipt must be distinct")
    lock_path = Path(request["global_lock_path"])
    if not lock_path.is_absolute() or ".." in lock_path.parts:
        raise ValueError("Recovered global lock path must be exact and absolute")
    # Merely inspect the lock parent; never acquire/create/release the live lock.
    checked_path(lock_path.parent, directory=True)
    return {"schema": "alora-round2-recovered-audit-receipt-v1",
            "request_sha256": request_sha256, "python_sha256": resolved["sha256"],
            "pyvenv_cfg_sha256": config["sha256"], "distribution_count": packages,
            "source_files_verified": len(source), "kernel_files_verified": len(kernels),
            "recorded_native_payloads_verified": len(RECORDED_PAYLOADS),
            "recipe_sha256": request["original_recipe"]["sha256"],
            "update_receipt_sha256": request["successful_update_receipt"]["sha256"],
            "global_lock_identity_verified": False,
            "package_binary_integrity_proven": False,
            "source_closure_completeness_proven": False,
            "optimizer_update_semantics_verified": False,
            "gpu_qualified": False, "registered": False, "training_started": False}
