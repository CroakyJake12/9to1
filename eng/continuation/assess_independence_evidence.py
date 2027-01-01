#!/usr/bin/env python3
"""Check seven-criterion evidence completeness, never certify independence.

Receipts are integrator observations, not trusted attestations. This read-only
checker verifies their declared correlations and artifact bytes; an integrator
must still review the actual execution. Exit zero means structurally complete
evidence only. It never changes the input record or an existing release gate.
"""
from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import stat

SCHEMA = "9to1.independence-evidence/v1"
RECEIPT_SCHEMA = "9to1.independence-observation/v1"
CRITERIA = (
    "production_inference", "autonomous_development", "tool_execution",
    "recovery", "persistent_context", "verified_code_changes",
    "independent_continuation",
)
IDENTITY_FIELDS = (
    "repository", "source_revision", "runtime_release_sha256", "model_id",
    "model_sha256", "adapter_id", "adapter_sha256", "objective_id",
)
REQUIRED_ARTIFACT_ROLES = {
    "production_inference": {"generation", "runtime_identity"},
    "autonomous_development": {"objective_history"},
    "tool_execution": {"tool_execution"},
    "recovery": {"interruption", "resumption"},
    "persistent_context": {"persisted_context", "restored_context"},
    "verified_code_changes": {"source_diff", "test_result", "commit"},
    "independent_continuation": {"dependency_observation", "local_continuation"},
}
MAX_RECORD = 128 * 1024
MAX_RECEIPT = 256 * 1024
MAX_ARTIFACT = 8 * 1024 * 1024
MAX_TOTAL = 64 * 1024 * 1024
HEX40 = re.compile(r"[0-9a-f]{40}\Z")
HEX64 = re.compile(r"[0-9a-f]{64}\Z")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def text(value):
    return isinstance(value, str) and 0 < len(value.strip()) <= 4096


def digest(value, pattern=HEX64):
    return isinstance(value, str) and pattern.fullmatch(value) is not None


def timestamp(value):
    require(text(value), "A timestamp with a timezone is required")
    parsed = dt.datetime.fromisoformat(value.replace("Z", "+00:00"))
    require(parsed.utcoffset() is not None, "Timestamp has no timezone")
    return parsed


def parse_json(raw):
    def unique(pairs):
        result = {}
        for key, value in pairs:
            require(key not in result, "Duplicate JSON field: " + key)
            result[key] = value
        return result

    def nonfinite(value):
        raise ValueError("Non-finite JSON value: " + value)

    return json.loads(raw, object_pairs_hook=unique, parse_constant=nonfinite)


def relative_path(value):
    require(isinstance(value, str) and 0 < len(value) <= 1024,
            "An evidence-root-relative path is required")
    path = PurePosixPath(value)
    require(bool(path.parts) and not path.is_absolute() and str(path) == value
            and all(part not in (".", "..") for part in path.parts)
            and "\\" not in value and not any(ord(char) < 32 for char in value),
            "Evidence paths must be canonical relative paths without traversal")
    return path.parts


class Reader:
    """Bounded regular-file reads anchored to the explicitly selected root."""

    def __init__(self, root):
        self.root = Path(root).absolute()
        require(self.root.resolve(strict=True) == self.root,
                "Evidence root must be a canonical directory without symlink parents")
        self.total = 0

    def read(self, path, limit):
        parts = relative_path(path)
        parent = os.open(self.root, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        try:
            for part in parts[:-1]:
                child = os.open(part, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW,
                                dir_fd=parent)
                os.close(parent)
                parent = child
            fd = os.open(parts[-1], os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK,
                         dir_fd=parent)
        finally:
            os.close(parent)
        with os.fdopen(fd, "rb") as stream:
            before = os.fstat(stream.fileno())
            require(stat.S_ISREG(before.st_mode) and before.st_size <= limit,
                    "Evidence must be a bounded regular file: " + path)
            require(self.total + before.st_size <= MAX_TOTAL,
                    "Total evidence read budget exceeded")
            raw = stream.read(limit + 1)
            after = os.fstat(stream.fileno())
        self.total += len(raw)
        require(len(raw) <= limit and self.total <= MAX_TOTAL,
                "Evidence read budget exceeded")
        require(all(getattr(before, name) == getattr(after, name) for name in
                    ("st_dev", "st_ino", "st_size", "st_mtime_ns", "st_ctime_ns")),
                "Evidence changed during read: " + path)
        return raw

    def pinned(self, reference, limit):
        require(isinstance(reference, dict) and digest(reference.get("sha256")),
                "Artifact requires its exact SHA-256")
        raw = self.read(reference.get("path"), limit)
        require(hashlib.sha256(raw).hexdigest() == reference["sha256"],
                "Artifact SHA-256 mismatch: " + reference["path"])
        if "bytes" in reference:
            require(type(reference["bytes"]) is int and reference["bytes"] == len(raw),
                    "Artifact byte count mismatch: " + reference["path"])
        return raw


def test_only(value):
    if not isinstance(value, dict):
        return False
    return (value.get("schema") == "dulche-independence-software-qualification-v1"
            or value.get("evidence_kind") in ("fixture", "unit-test", "simulation", "synthetic")
            or value.get("synthetic") is True
            or value.get("model_receipts_synthetic") is True)


def validate_identity(identity):
    require(isinstance(identity, dict) and set(identity) == set(IDENTITY_FIELDS),
            "The complete source/runtime/model/adapter/objective identity is required")
    for field in ("repository", "model_id", "adapter_id", "objective_id"):
        require(text(identity[field]), "Missing identity: " + field)
    require(digest(identity["source_revision"], HEX40), "Source revision must be a full Git SHA")
    for field in ("runtime_release_sha256", "model_sha256"):
        require(digest(identity[field]), "Missing exact SHA-256 identity: " + field)
    if identity["adapter_id"] == "none":
        require(identity["adapter_sha256"] is None, "Base-model identity must have no adapter hash")
    else:
        require(digest(identity["adapter_sha256"]), "An active adapter requires its exact SHA-256")


def product_path(value):
    parts = relative_path(value)
    lowered = [part.lower() for part in parts]
    name = lowered[-1]
    return (not any(part in ("docs", "tests", "test", "fixtures", "fixture", "evidence")
                    or part.endswith((".tests", ".test"))
                    for part in lowered)
            and not name.startswith("test_") and not name.endswith(
                (".test.py", ".test.js", ".test.ts", ".spec.js", ".spec.ts", "tests.cs", "test.cs", "_test.py"))
            and PurePosixPath(name).suffix in
            {".py", ".cs", ".axaml", ".xaml", ".js", ".jsx", ".ts", ".tsx", ".c", ".cpp",
             ".cc", ".h", ".hpp", ".rs", ".go", ".sh", ".verse", ".ush", ".usf", ".cui"})


def validate_facts(criterion, facts, identity):
    require(isinstance(facts, dict), "Observed facts are required")
    required_true = {
        "production_inference": ("generation_completed", "runtime_observed", "model_observed"),
        "autonomous_development": ("objective_completed", "no_chatgpt_dependency"),
        "tool_execution": ("selected_by_local_agent",),
        "recovery": ("completed_after_recovery",),
        "persistent_context": ("objective_restored", "context_restored", "fresh_process"),
        "verified_code_changes": ("commit_created_by_local_agent",),
        "independent_continuation": ("chatgpt_bridge_unavailable", "continuation_after_disconnect", "no_chatgpt_dependency"),
    }
    for key in required_true[criterion]:
        require(facts.get(key) is True, "Missing observed fact: " + key)
    if criterion == "production_inference":
        require(text(facts.get("request_id")), "An actual generation request ID is required")
        require(type(facts.get("completion_tokens")) is int and facts["completion_tokens"] > 0,
                "A completed model output is required")
    elif criterion == "autonomous_development":
        require(facts.get("task_kind") == "9to1-product-development",
                "A real 9to1 product objective is required; disposable algorithm fixtures do not qualify")
        require(digest(facts.get("result_commit"), HEX40), "A resulting product commit is required")
    elif criterion == "tool_execution":
        tools = facts.get("tools")
        require(isinstance(tools, list) and 1 <= len(tools) <= 64,
                "Bounded actual tool executions are required")
        require(all(isinstance(tool, dict) and text(tool.get("name"))
                    and text(tool.get("invocation_id")) and type(tool.get("exit_code")) is int
                    for tool in tools) and any(tool["exit_code"] == 0 for tool in tools),
                "Tool execution identities and at least one successful execution are required")
    elif criterion == "recovery":
        for key in ("interrupted_execution_id", "resumed_execution_id", "checkpoint_id"):
            require(text(facts.get(key)), "Missing recovery identity: " + key)
        require(facts["interrupted_execution_id"] != facts["resumed_execution_id"],
                "Recovery requires a distinct execution after interruption")
        require(facts.get("resumed_objective_id") == identity["objective_id"],
                "Recovery changed the objective identity")
    elif criterion == "persistent_context":
        require(text(facts.get("checkpoint_id")), "A persisted checkpoint identity is required")
        require(facts.get("restored_objective_id") == identity["objective_id"],
                "Restored objective identity differs")
    elif criterion == "verified_code_changes":
        require(facts.get("base_commit") == identity["source_revision"],
                "Product change base differs from the observed source identity")
        result = facts.get("result_commit")
        require(digest(result, HEX40) and result != facts["base_commit"],
                "A new product commit is required")
        paths = facts.get("changed_paths")
        require(isinstance(paths, list) and 1 <= len(paths) <= 128
                and len(set(paths)) == len(paths) and any(product_path(path) for path in paths),
                "At least one product source change, beyond tests/docs/fixtures, is required")
        for path in paths:
            relative_path(path)
        tests = facts.get("tests")
        require(isinstance(tests, list) and 1 <= len(tests) <= 64,
                "Actual owning test executions are required")
        require(all(isinstance(test, dict) and text(test.get("command"))
                    and type(test.get("exit_code")) is int and test["exit_code"] == 0
                    and test.get("tested_commit") == result
                    and type(test.get("passed")) is int and test["passed"] > 0
                    for test in tests), "Tests must pass on the exact resulting product commit")
    else:
        dependencies = facts.get("dependency_inventory")
        require(isinstance(dependencies, list) and 1 <= len(dependencies) <= 64,
                "An observed dependency inventory is required")
        require(all(isinstance(item, dict) and text(item.get("name"))
                    and item.get("kind") in ("local", "independent-service", "chatgpt-dependent")
                    and type(item.get("required_for_continuation")) is bool
                    and type(item.get("observed_available")) is bool for item in dependencies),
                "Dependency inventory entries require kind, availability and continuation requirement")
        require(all(not item["required_for_continuation"] or
                    (item["kind"] != "chatgpt-dependent" and item["observed_available"])
                    for item in dependencies),
                "Continuation has a required unavailable or ChatGPT-dependent service")
        require(text(facts.get("local_supervisor")) and text(facts.get("checkpoint_id")),
                "Local supervisor and checkpoint identities are required")
        require(facts.get("resumed_objective_id") == identity["objective_id"],
                "Local continuation changed the objective identity")
        timestamp(facts.get("disconnected_at"))
        require(timestamp(facts.get("continued_at")) > timestamp(facts["disconnected_at"]),
                "Observed local continuation must occur after disconnection")


def assess(record_path, evidence_root):
    result = {"schema": "9to1.independence-evidence-assessment/v1",
              "evidence_complete": False, "independence_qualified": False,
              "review_required": True,
              "scope": "Integrity and declared correlation checks only; an integrator must review actual execution receipts. This does not replace release approval.",
              "errors": [], "criteria": {}}
    observations = {}
    try:
        reader = Reader(evidence_root)
        raw = reader.read(record_path, MAX_RECORD)
        result["record_sha256"] = hashlib.sha256(raw).hexdigest()
        record = parse_json(raw)
        require(isinstance(record, dict) and record.get("schema") == SCHEMA,
                "Unsupported independence evidence record")
        require(not test_only(record), "A fixture/unit-test record cannot attest production observations")
        require(record.get("independence_qualified") is False,
                "This assessment record must leave final independence qualification false")
        identity = record.get("identity")
        criteria = record.get("criteria")
        require(isinstance(criteria, dict) and set(criteria) == set(CRITERIA),
                "Exactly the seven independence criteria are required")
    except (OSError, ValueError, TypeError, KeyError, RecursionError) as exc:
        result["errors"].append(str(exc))
        return result
    identity_valid = True
    try:
        validate_identity(identity)
    except (ValueError, TypeError, KeyError) as exc:
        identity_valid = False
        result["errors"].append("identity: " + str(exc))
    for criterion in CRITERIA:
        item = {"evidence_complete": False, "errors": []}
        result["criteria"][criterion] = item
        try:
            entry = criteria[criterion]
            require(isinstance(entry, dict) and entry.get("status") == "observed",
                    "Criterion remains unqualified; an observed production receipt is required")
            require(identity_valid, "Production subject identity is incomplete or invalid")
            receipt = parse_json(reader.pinned(entry.get("receipt"), MAX_RECEIPT))
            require(isinstance(receipt, dict) and receipt.get("schema") == RECEIPT_SCHEMA
                    and receipt.get("criterion") == criterion,
                    "Receipt is not an observation of this criterion")
            require(receipt.get("evidence_kind") == "observed-production" and not test_only(receipt),
                    "Fixture/unit-test/synthetic receipts cannot attest production observations")
            require(receipt.get("identity") == identity,
                    "Receipt source/runtime/model/adapter/objective identity differs")
            require(text(receipt.get("observer")) and text(receipt.get("observation")),
                    "A reviewer-attributed observation is required")
            observed_at = timestamp(receipt.get("observed_at"))
            validate_facts(criterion, receipt.get("facts"), identity)
            if criterion == "independent_continuation":
                require(observed_at >= timestamp(receipt["facts"]["continued_at"]),
                        "Observation timestamp precedes the claimed local continuation")
            artifacts = receipt.get("artifacts")
            require(isinstance(artifacts, list) and 1 <= len(artifacts) <= 12,
                    "Bounded raw evidence artifacts are required")
            roles = set()
            for artifact in artifacts:
                require(isinstance(artifact, dict) and artifact.get("role")
                        in REQUIRED_ARTIFACT_ROLES[criterion], "Unexpected raw evidence role")
                roles.add(artifact["role"])
                data = reader.pinned(artifact, MAX_ARTIFACT)
                require(bool(data.strip()), "Empty raw evidence artifact")
                try:
                    parsed = parse_json(data)
                except (ValueError, UnicodeDecodeError):
                    parsed = None
                require(artifact["role"] == "test_result" or not test_only(parsed),
                        "A software fixture report cannot substitute for raw production evidence")
            require(roles == REQUIRED_ARTIFACT_ROLES[criterion], "Required raw evidence roles are missing")
            item["evidence_complete"] = True
            item["artifacts_checked"] = len(artifacts)
            observations[criterion] = receipt["facts"]
        except (OSError, ValueError, TypeError, KeyError, RecursionError) as exc:
            item["errors"].append(str(exc))
            result["errors"].append(criterion + ": " + str(exc))
    if all(name in observations for name in ("autonomous_development", "verified_code_changes")):
        if observations["autonomous_development"]["result_commit"] != observations["verified_code_changes"]["result_commit"]:
            result["errors"].append("Autonomous objective and verified code changes identify different result commits")
    continuity = ("recovery", "persistent_context", "independent_continuation")
    if all(name in observations for name in continuity):
        if len({observations[name]["checkpoint_id"] for name in continuity}) != 1:
            result["errors"].append("Recovery, persistent context and local continuation identify different checkpoints")
    result["evidence_complete"] = not result["errors"]
    return result


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("record", help="Record path relative to --evidence-root")
    parser.add_argument("--evidence-root", required=True, type=Path)
    parser.add_argument("--output", type=Path, help="Optional new assessment file; existing files are never replaced")
    args = parser.parse_args(argv)
    result = assess(args.record, args.evidence_root)
    rendered = json.dumps(result, indent=2, allow_nan=False) + "\n"
    if args.output:
        try:
            with args.output.open("x", encoding="utf-8") as stream:
                stream.write(rendered)
        except OSError as exc:
            parser.error("Could not create explicit assessment output: " + str(exc))
    print(rendered, end="")
    return 0 if result["evidence_complete"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
