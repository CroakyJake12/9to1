#!/usr/bin/env python3
"""Read-only Games restart evidence for an explicitly disposable project.

No launcher, process control, UI inference, profile inspection or release verdict.
"""
import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import stat
import sys

SCHEMA = "9to1.games-restart-project-bytes/v1"


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def timestamp(value):
    result = datetime.fromisoformat(value)
    require(result.tzinfo is not None, "Timestamp must include an offset")
    return result


def identity(info):
    return (info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns, info.st_ctime_ns)


def observe(path, *, parent_fd=None, metadata=False, allow_missing=False, include_identity=False):
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=parent_fd)
    except FileNotFoundError:
        if allow_missing:
            return None
        raise
    try:
        before = os.fstat(fd)
        require(stat.S_ISREG(before.st_mode), "Expected regular file")
        if metadata:
            require(before.st_size <= 4 * 1024 * 1024, "Metadata exceeds launcher receipt capacity (4 MiB)")
        stream = os.fdopen(fd, "rb", closefd=False)
        with stream:
            digest = hashlib.sha256()
            raw = bytearray() if metadata else None
            for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                digest.update(chunk)
                if metadata:
                    require(len(raw) + len(chunk) <= 4 * 1024 * 1024, "Metadata exceeds launcher receipt capacity (4 MiB)")
                    raw.extend(chunk)
        after = os.fstat(fd)
        current = os.stat(path, dir_fd=parent_fd, follow_symlinks=False)
        require(identity(before) == identity(after) == identity(current), "File changed during observation")
    finally:
        os.close(fd)
    if metadata:
        return json.loads(raw), digest.hexdigest()
    observation = {"sha256": digest.hexdigest(), "bytes": before.st_size}
    return (observation, identity(before)) if include_identity else observation


def relative(value):
    path = PurePosixPath(value)
    require(bool(path.parts) and not path.is_absolute() and str(path) == value
            and ".." not in path.parts and "\\" not in value, "Expected canonical relative project path")
    require(not any(part.startswith(".") for part in path.parts), "Hidden/generated paths are not project evidence")
    return path


def walk_parent(root_fd, parts):
    # Rewalk from the pinned root instead of trusting a detached directory fd.
    # Only one fd per traversal remains open, independent of directory depth.
    fd = os.dup(root_fd)
    try:
        chain = [identity(os.fstat(fd))]
        for index, part in enumerate(parts[:-1]):
            try:
                next_fd = os.open(part, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=fd)
            except FileNotFoundError:
                return fd, chain, index
            os.close(fd)
            fd = next_fd
            chain.append(identity(os.fstat(fd)))
        return fd, chain, None
    except BaseException:
        os.close(fd)
        raise


def project_file(root_fd, value):
    parts = relative(value).parts
    fd, chain, missing = walk_parent(root_fd, parts)
    try:
        observation = None if missing is not None else observe(
            parts[-1], parent_fd=fd, allow_missing=True, include_identity=True)
        current_fd, current_chain, current_missing = walk_parent(root_fd, parts)
        try:
            require(chain == current_chain and missing == current_missing,
                    "Project path changed during observation")
            if missing is not None:
                return None
            try:
                current = os.stat(parts[-1], dir_fd=current_fd, follow_symlinks=False)
            except FileNotFoundError:
                require(observation is None, "Project file disappeared during observation")
                return None
            require(observation is not None and identity(current) == observation[1],
                    "Project file changed during observation")
            return observation[0]
        finally:
            os.close(current_fd)
    finally:
        os.close(fd)

def capture(project, launch_path, paths):
    project = Path(project)
    require(project.is_absolute() and project.resolve(strict=True) == project, "Project must be a canonical absolute path")
    launch, pin = observe(launch_path, metadata=True)
    paths = sorted(set(paths) | {"project.9to1game"})
    require(len(paths) > 1, "Select at least one authored project file")
    fd = os.open(project, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        before = os.fstat(fd)
        files = {name: project_file(fd, name) for name in paths}
        after = project.stat(follow_symlinks=False)
        require((before.st_dev, before.st_ino) == (after.st_dev, after.st_ino)
                and project.resolve(strict=True) == project, "Project root changed")
        require(files["project.9to1game"] is not None, "Not an existing canonical game project")
    finally:
        os.close(fd)
    return {"schema": SCHEMA, "project": str(project), "root_identity": [before.st_dev, before.st_ino],
            "run_id": launch["run_id"], "launch_sha256": pin, "at": datetime.now(timezone.utc).isoformat(), "files": files}


def compare(before, saved, reopened, old, old_pin, exit_record, new, new_pin):
    require(all(isinstance(launch["run_id"], str) and launch["run_id"] for launch in (old, new))
            and old["run_id"] != new["run_id"], "Run identity did not change")
    for launch in (old, new):
        process = launch["process"]
        require(all(type(process[key]) is int and process[key] > 0 for key in ("pid", "pgid", "session", "start_ticks"))
                and process["pid"] == process["pgid"] == process["session"], "Invalid original process identity")
        require(launch["executable"] == str(Path(launch["runtime_directory"]) / "Haven"), "Not normal Haven apphost")
        require(not launch.get("profile_reset") and not launch.get("recovery"), "Reset/recovery is not normal reopen evidence")
    require(old["process"]["pid"] != new["process"]["pid"] and old["process"]["start_ticks"] < new["process"]["start_ticks"],
            "Original process identity did not advance")
    require(exit_record["run_id"] == old["run_id"] and exit_record["process"] == old["process"]
            and type(exit_record["exit_code"]) is int and exit_record["exit_code"] == 0, "No exact clean original exit")
    for key in ("data_directory", "source_revision", "runtime_directory", "manifest_sha256", "runtime_hashes", "executable"):
        require(old[key] == new[key], "Profile/runtime identity changed: " + key)
    require(isinstance(old["source_revision"], str) and re.fullmatch(r"[0-9a-f]{40}", old["source_revision"]), "Missing exact source revision")
    for key in ("runtime_directory", "data_directory"):
        value = Path(old[key])
        require(value.is_absolute() and ".." not in value.parts and str(value) == old[key], "Invalid launcher directory identity")
    require(isinstance(old["runtime_hashes"], dict) and set(old["runtime_hashes"]) == {"Haven", "Haven.dll"}, "Missing runtime pins")
    root = Path(before["project"])
    require(root.is_absolute() and ".." not in root.parts and str(root) == before["project"], "Invalid project identity")
    root_id = before["root_identity"]
    require(isinstance(root_id, list) and len(root_id) == 2 and all(type(v) is int and v >= 0 for v in root_id), "Invalid project root identity")
    for pin in (old_pin, new_pin, old["manifest_sha256"], *old["runtime_hashes"].values()):
        require(isinstance(pin, str) and re.fullmatch(r"[0-9a-f]{64}", pin), "Malformed SHA-256 pin")
    for sample, launch, pin in ((before, old, old_pin), (saved, old, old_pin), (reopened, new, new_pin)):
        require(sample["schema"] == SCHEMA and sample["run_id"] == launch["run_id"] and sample["launch_sha256"] == pin,
                "Snapshot does not belong to the original launch receipt")
        require(sample["project"] == before["project"] and sample["root_identity"] == before["root_identity"], "Project root identity changed")
        require(set(sample["files"]) == set(before["files"]) and sample["files"]["project.9to1game"] is not None, "Project evidence set changed")
        require(isinstance(sample["files"], dict), "Invalid project evidence set")
        for name, record in sample["files"].items():
            relative(name)
            require(record is None or (isinstance(record, dict) and set(record) == {"bytes", "sha256"}
                    and type(record["bytes"]) is int and record["bytes"] >= 0
                    and re.fullmatch(r"[0-9a-f]{64}", record["sha256"])), "Invalid project file observation")
    require(timestamp(old["started_at"]) <= timestamp(before["at"]) <= timestamp(saved["at"])
            <= timestamp(exit_record["ended_at"]) <= timestamp(new["started_at"]) <= timestamp(reopened["at"]), "Restart evidence chronology mismatch")
    require(saved["files"] == reopened["files"], "Saved file bytes differ after reopening")
    changed = sorted(name for name in saved["files"] if name != "project.9to1game"
                     and saved["files"][name] is not None and saved["files"][name] != before["files"][name])
    require(changed, "No authored file creation or change was observed")
    return {"status": "PROJECT_BYTES_RETAINED", "changed_files": changed, "old_run_id": old["run_id"],
            "new_run_id": new["run_id"], "full_application_restart_verified": False,
            "remaining": "Actual normal Home/Games UI, same-profile restoration and normal-close observations require separate review."}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    collect = commands.add_parser("capture")
    collect.add_argument("--disposable-project", required=True)
    collect.add_argument("--launch", required=True)
    collect.add_argument("paths", nargs="+")
    check = commands.add_parser("compare")
    for name in ("before", "saved", "reopened", "old-launch", "old-exit", "new-launch"):
        check.add_argument("--" + name, required=True)
    args = parser.parse_args()
    try:
        if args.command == "capture":
            result = capture(args.disposable_project, args.launch, args.paths)
        else:
            old, old_pin = observe(args.old_launch, metadata=True)
            new, new_pin = observe(args.new_launch, metadata=True)
            snapshots = [observe(path, metadata=True) for path in (args.before, args.saved, args.reopened)]
            exit_record, exit_pin = observe(args.old_exit, metadata=True)
            result = compare(*(item[0] for item in snapshots), old, old_pin, exit_record, new, new_pin)
            result["input_sha256"] = dict(zip(("before", "saved", "reopened", "old_launch", "old_exit", "new_launch"),
                                               [item[1] for item in snapshots] + [old_pin, exit_pin, new_pin]))
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
        print(json.dumps({"status": "BLOCKED", "reason": str(error), "full_application_restart_verified": False}))
        return 2
    print(json.dumps(result, sort_keys=True))
    return 0


if __name__ == "__main__":
    sys.exit(main())
