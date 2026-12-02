"""Bound working context without deleting durable Swarm history.

This is a deterministic projection of retained task artifacts, not an LLM-written
summary or an assertion that the separate cumulative-context audit has run.
Instructions, acceptance criteria, permissions, decisions and receipts stay exact.
Only settled deliverable bodies are replaced by explicit archive references.
"""

from contextlib import contextmanager
from copy import deepcopy
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import secrets

from state import Fault


def encoded(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"),
                      ensure_ascii=False, allow_nan=False).encode("utf-8")


def digest(value):
    return hashlib.sha256(encoded(value)).hexdigest()


class ContextBudgetExceeded(Fault):
    """A generation was refused before admission, without executing any tools."""

    def __init__(self, message, budget):
        super().__init__(422, message)
        self.budget = dict(budget)


def project_history(messages, kind, history_path):
    """Project settled output bodies; never shorten source or active instructions.

    Worker dependency outputs remain complete because they may be the actual
    source needed for the next edit. A mentor sees all task criteria and measured
    results while the complete outputs remain available at their exact anchors.
    """
    if kind != "mentor_review":
        return None
    projected = deepcopy(messages)
    replacements = []
    for index, message in enumerate(projected):
        if message.get("role") != "user":
            continue
        try:
            data = json.loads(message["content"])
        except (ValueError, KeyError, TypeError):
            continue
        if not isinstance(data, dict) or not isinstance(data.get("tasks"), list):
            continue
        changed = False
        for task_index, task in enumerate(data["tasks"]):
            if (not isinstance(task, dict)
                    or task.get("state") not in {"done", "superseded", "failed", "escalated", "conflict"}
                    or not isinstance(task.get("deliverable"), str)
                    or len(task["deliverable"]) <= 2048):
                continue
            body = task.pop("deliverable")
            reference = {
                "sha256": hashlib.sha256(body.encode("utf-8")).hexdigest(),
                "characters": len(body),
                "history_path": str(history_path),
                "message_index": index,
                "task_index": task_index,
                "task_id": task.get("id"),
                "field": "deliverable",
                "excerpt": body[:768] + "\n[Retained body omitted from working context.]\n" + body[-256:],
            }
            task["retained_deliverable"] = reference
            replacements.append({k: v for k, v in reference.items() if k != "excerpt"})
            changed = True
        if changed:
            data["context_projection"] = {
                "method": "retained-artifact-projection-v1",
                "history_path": str(history_path),
                "notice": "Settled deliverable excerpts are incomplete. All original bodies remain "
                          "in the retained history and task artifacts. Instructions, acceptance, "
                          "permissions, decisions and verification receipts are unchanged. An excerpt "
                          "is not new verification or permission; do not infer omitted source.",
            }
            message["content"] = json.dumps(data, ensure_ascii=False)
    if not replacements or len(encoded(projected)) >= len(encoded(messages)):
        return None
    return projected, replacements


def _check_archive(target, source, directory_fd):
    """Read the validated file itself, not a second resolution of its path."""
    try:
        fd = os.open(target, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=directory_fd)
    except FileNotFoundError as exc:
        raise Fault(409, "Retained Swarm context is missing; recover the original archive before retrying") from exc
    except OSError as exc:
        raise Fault(409, "Retained Swarm context is unavailable or not a private file") from exc
    with os.fdopen(fd, "rb") as stream:
        info = os.fstat(stream.fileno())
        if (not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid()
                or info.st_mode & 0o077):
            raise Fault(409, "Retained Swarm context must be a private file owned by the service user")
        if info.st_size != len(source) or stream.read(len(source) + 1) != source:
            raise Fault(409, "Retained Swarm context differs from its immutable source")
        # The descriptor can still contain the correct bytes after the named
        # archive has been replaced. Reject drift rather than accepting a proof
        # whose retained history path now names a different object.
        def identity(value):
            return (value.st_dev, value.st_ino, value.st_mode, value.st_uid,
                    value.st_gid, value.st_size, value.st_mtime_ns,
                    value.st_ctime_ns, value.st_nlink)

        try:
            named = os.stat(target, dir_fd=directory_fd, follow_symlinks=False)
            settled = os.fstat(stream.fileno())
        except OSError as exc:
            raise Fault(409, "Retained Swarm context archive changed during access") from exc
        if identity(info) != identity(settled) or identity(settled) != identity(named):
            raise Fault(409, "Retained Swarm context archive changed during access")


def _private_directory(info):
    return (stat.S_ISDIR(info.st_mode) and info.st_uid == os.getuid()
            and not info.st_mode & 0o077)


@contextmanager
def _open_directory(path, *, parent_fd=None, create=False):
    try:
        if create:
            try:
                os.mkdir(path, mode=0o700, dir_fd=parent_fd)
            except FileExistsError:
                pass
        fd = os.open(path, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW,
                     dir_fd=parent_fd)
    except FileNotFoundError as exc:
        raise Fault(409, "Retained Swarm context directory is missing; recover the original archive before retrying") from exc
    except OSError as exc:
        raise Fault(409, "Swarm context directory must be private and owned by the service user") from exc
    try:
        if not _private_directory(os.fstat(fd)):
            raise Fault(409, "Swarm context directory must be private and owned by the service user")
        yield fd
    finally:
        os.close(fd)


def _verify_directory(path, fd, *, parent_fd=None):
    try:
        current = os.stat(path, dir_fd=parent_fd, follow_symlinks=False)
    except OSError as exc:
        raise Fault(409, "Swarm context directory changed during archive access") from exc
    opened = os.fstat(fd)
    if (not _private_directory(current) or not _private_directory(opened)
            or (current.st_dev, current.st_ino) != (opened.st_dev, opened.st_ino)):
        raise Fault(409, "Swarm context directory changed during archive access")


def retain_projection(state_dir, swarm_id, messages, kind, *, expected_receipt=None):
    """Archive original bytes before projection, or verify a saved projection.

    Recovery must never manufacture replacement evidence or silently adopt a
    different projection after an intent was durably recorded.
    """
    if not re.fullmatch(r"[0-9a-f]{32}", swarm_id):
        raise Fault(409, "Invalid Swarm context identity")
    source = encoded(messages)
    source_hash = hashlib.sha256(source).hexdigest()
    root = Path(state_dir) / "swarm-context" / swarm_id
    target = root / (source_hash + ".json")
    result = project_history(messages, kind, target)
    if result is None:
        if expected_receipt is not None:
            raise Fault(409, "Saved Swarm context projection receipt cannot be reproduced")
        return None
    projected, replacements = result
    proof = {
        "method": "retained-artifact-projection-v1",
        "source_sha256": source_hash,
        "source_bytes": len(source),
        "projected_sha256": digest(projected),
        "projected_bytes": len(encoded(projected)),
        "history_path": str(target),
        "retained_deliverables": replacements,
        "audit": "deterministic field projection; separate LLM cumulative audit not performed",
    }
    if expected_receipt is not None and (
            not isinstance(expected_receipt, dict)
            or any(key not in expected_receipt or expected_receipt[key] != value
                   for key, value in proof.items())):
        raise Fault(409, "Saved Swarm context projection receipt differs from the reproduced projection")
    create = expected_receipt is None
    # Anchor both directory levels before reading or publishing. A renamed
    # directory cannot redirect a private archive or substitute saved evidence.
    with _open_directory(root.parent, create=create) as parent_fd:
        with _open_directory(root.name, parent_fd=parent_fd, create=create) as root_fd:
            def verify_directories():
                _verify_directory(root.parent, parent_fd)
                _verify_directory(root.name, root_fd, parent_fd=parent_fd)

            verify_directories()
            if not create:
                _check_archive(target.name, source, root_fd)
                verify_directories()
                return projected, proof
            temporary = ".context-" + secrets.token_hex(16)
            fd = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW,
                         0o600, dir_fd=root_fd)
            try:
                with os.fdopen(fd, "wb") as stream:
                    stream.write(source)
                    stream.flush()
                    os.fsync(stream.fileno())
                verify_directories()
                try:
                    os.link(temporary, target.name, src_dir_fd=root_fd,
                            dst_dir_fd=root_fd, follow_symlinks=False)
                except FileExistsError:
                    pass
                _check_archive(target.name, source, root_fd)
                verify_directories()
            finally:
                os.unlink(temporary, dir_fd=root_fd)
            os.fsync(root_fd)
            os.fsync(parent_fd)
            verify_directories()
    return projected, proof
