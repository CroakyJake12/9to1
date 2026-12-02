"""Write-once worker artifacts and artifact-bound operator verification receipts."""

import hashlib
import json
import os
import re
import tempfile
from pathlib import Path

from state import Fault


def record_artifact(state_dir, swarm_id, task):
    digest = hashlib.sha256(task["deliverable"].encode("utf-8")).hexdigest()
    value = {
        "schema_version": 1,
        "swarm_id": swarm_id,
        "task_id": task["id"],
        "role": task["role"],
        "acceptance": task["acceptance"],
        "deliverable": task["deliverable"],
        "artifact_sha256": digest,
    }
    root = Path(state_dir) / "swarm-artifacts"
    path = root / swarm_id
    for directory in (root, path):
        directory.mkdir(mode=0o700, exist_ok=True)
        if (
            directory.is_symlink()
            or not directory.is_dir()
            or directory.stat().st_uid != os.getuid()
        ):
            raise Fault(409, "Invalid swarm artifact directory")
    target = path / (task["id"] + ".json")
    data = (json.dumps(value, sort_keys=True, ensure_ascii=False) + "\n").encode()
    with tempfile.NamedTemporaryFile(dir=path, delete=False) as f:
        f.write(data)
        f.flush()
        os.fsync(f.fileno())
        temporary = Path(f.name)
    try:
        try:
            os.link(temporary, target)
        except FileExistsError:
            if (
                target.is_symlink()
                or target.stat().st_size != len(data)
                or target.read_bytes() != data
            ):
                raise Fault(
                    409,
                    "An existing immutable worker artifact differs; operator review required",
                )
    finally:
        temporary.unlink(missing_ok=True)
    task["artifact_sha256"] = digest
    task["artifact_path"] = str(target)


def verified_receipt(state_dir, swarm_id, task, recipe, receipts, candidates=()):
    if not recipe:
        return None
    for row in reversed(receipts):
        if (
            row.get("recipe") != recipe
            or row.get("exit_code") != 0
            or not row.get("log")
        ):
            continue
        f = Path(row["log"])
        if (
            f.is_symlink()
            or f.parent.resolve() != (Path(state_dir) / "logs").resolve()
            or not f.is_file()
        ):
            continue
        with f.open("rb") as stream:
            stream.seek(max(0, f.stat().st_size - 32768))
            lines = stream.read(32768).decode("utf-8", errors="replace").splitlines()
        for line in reversed(lines):
            try:
                value = json.loads(line)
            except ValueError:
                continue
            if not isinstance(value, dict) or value.get("verified") is not True:
                continue
            if (
                value.get("swarm_id") != swarm_id
                or value.get("task_id") != task["id"]
                or value.get("artifact_sha256") != task.get("artifact_sha256")
            ):
                continue
            expected_commits = sorted({c["candidate_commit"] for c in candidates})
            if expected_commits:
                reviewed = value.get("candidate_commits")
                if (not isinstance(reviewed, list)
                        or not all(isinstance(c, str) for c in reviewed)
                        or sorted(reviewed) != expected_commits):
                    continue
            evidence = value.get("evidence")
            if isinstance(evidence, str) and 0 < len(evidence.strip()) <= 4096:
                return {
                    "recipe": recipe,
                    "artifact_sha256": value["artifact_sha256"],
                    "evidence": evidence,
                    "candidate_commits": expected_commits,
                    "log": str(f),
                }
    return None


def candidate_receipts(state_dir, swarm_id, task, recipes, receipts):
    """Project structural staging receipts, never independent verification."""
    candidates = []
    for row in receipts:
        if (row.get("recipe") not in recipes or row.get("exit_code") != 0
                or not row.get("log")):
            continue
        path = Path(row["log"])
        if (path.is_symlink() or not path.is_file()
                or path.parent.resolve() != (Path(state_dir) / "logs").resolve()):
            continue
        with path.open("rb") as stream:
            stream.seek(max(0, path.stat().st_size - 32768))
            lines = stream.read(32768).decode("utf-8", errors="replace").splitlines()
        for line in reversed(lines):
            try:
                value = json.loads(line)
            except ValueError:
                continue
            if not isinstance(value, dict):
                continue
            paths = value.get("paths")
            if (value.get("kind") != "swarm_patch_candidate"
                    or value.get("swarm_id") != swarm_id
                    or value.get("task_id") != task["id"]
                    or value.get("artifact_sha256") != task.get("artifact_sha256")
                    or value.get("verified") is not False
                    or value.get("promoted") is not False
                    or not all(isinstance(value.get(k), str)
                               and re.fullmatch(r"[0-9a-f]{40}", value[k])
                               for k in ("base_commit", "candidate_commit"))
                    or not isinstance(paths, list) or not 1 <= len(paths) <= 256
                    or not all(isinstance(p, str) and 0 < len(p) <= 4096 for p in paths)):
                continue
            candidates.append({
                "recipe": row["recipe"], "log": str(path),
                "artifact_sha256": value["artifact_sha256"],
                "base_commit": value["base_commit"],
                "candidate_commit": value["candidate_commit"],
                "paths": paths, "verified": False, "promoted": False,
            })
            break
    return candidates
