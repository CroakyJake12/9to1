#!/usr/bin/python3
"""Build or restore the reviewed, code-only backend continuation snapshot.

No network, model, service, Git mutation or live profile access is performed.
The source manifest records a private-repository base plus exact file bytes;
restoration does not manufacture a Git history or prove production readiness.
"""
from __future__ import annotations

import argparse
import base64
import binascii
import gzip
import hashlib
import io
import json
import os
from pathlib import Path, PurePosixPath
import re
import stat
import sys
import tarfile

REPOSITORY = "CroakyJake12/9to1-overnight-recovery-20261126"
SCHEMA = "9to1-source-bootstrap-v1"
PYTHON_ROOTS = (
    "eng/dulche/service",
    "eng/development/local-swarm",
    "9to1 Models/Dulche Alpha/Training",
    "eng/continuation",
)
DONOR_FILES = (
    "9to1 Workspace/Home/Source/Dulche/bundle/__init__.py",
    "9to1 Workspace/Home/Source/Dulche/bundle/formats.py",
    "9to1 Workspace/Home/Source/Dulche/bundle/identity.py",
    "9to1 Workspace/Home/Source/Dulche/llamacpp/gguf.py",
)
ANCILLARY_FILES = (
    "eng/dulche/service/dulche-backend.service",
    "eng/dulche/service/dulche-backend.socket",
    "eng/dulche/service/dulche-openai.service",
    "eng/dulche/service/dulche-openai.socket",
    "eng/dulche/service/candidate-evidence.json",
    "eng/dulche/service/authorize-v100-this-boot.sh",
    "eng/development/guarded_lowmem_build.py",
    "eng/development/local-swarm/priority-config.json",
    "eng/continuation/github_bootstrap.js",
)
REQUIRED_FILES = (
    "eng/dulche/service/qualify_independence.py",
    "eng/continuation/source_bootstrap.py",
    *DONOR_FILES,
    *ANCILLARY_FILES,
)
EXCLUDED_DIRECTORIES = frozenset({
    ".git", ".venv", "venv", "__pycache__", "site-packages", "node_modules",
    "bin", "obj", "profiles", "user-data", "userdata", "state", "logs", "runs",
    "models", "weights", "datasets", "checkpoints", "cache", "caches", ".ssh",
})
PART_BYTES = 48 * 1024
MAX_FILES = 4096
MAX_FILE_BYTES = 8 * 1024 * 1024
MAX_SOURCE_BYTES = 64 * 1024 * 1024
MAX_ARCHIVE_BYTES = 32 * 1024 * 1024
MAX_METADATA_BYTES = 2 * 1024 * 1024
MAX_PARTS = (MAX_ARCHIVE_BYTES + PART_BYTES - 1) // PART_BYTES
SHA1 = re.compile(r"[0-9a-f]{40}\Z")
SHA256 = re.compile(r"[0-9a-f]{64}\Z")
POLICY = {
    "python_roots": list(PYTHON_ROOTS),
    "donor_files": list(DONOR_FILES),
    "ancillary_files": list(ANCILLARY_FILES),
    "suffix": ".py",
    "excluded_directories": sorted(EXCLUDED_DIRECTORIES),
    "includes_runtime_state": False,
    "includes_model_weights": False,
    "includes_git_history": False,
    "includes_desktop_source": False,
    "historical_config_is_inert": True,
}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def sha256(raw):
    return hashlib.sha256(raw).hexdigest()


def git_blob(raw):
    return hashlib.sha1(b"blob " + str(len(raw)).encode("ascii") + b"\0" + raw).hexdigest()


def encoded(value):
    return (json.dumps(value, sort_keys=True, indent=2, ensure_ascii=False, allow_nan=False) + "\n").encode("utf-8")


def relative_path(value):
    require(type(value) is str and value and "\\" not in value
            and not any(ord(char) < 32 for char in value), "Invalid relative source path")
    path = PurePosixPath(value)
    require(not path.is_absolute() and str(path) == value
            and not any(part in (".", "..") for part in path.parts), "Source path escapes its root")
    return path


def admitted_path(value):
    path = relative_path(value)
    require(not any(part in EXCLUDED_DIRECTORIES for part in path.parts), "Excluded source directory")
    return value in DONOR_FILES or value in ANCILLARY_FILES or (
        path.suffix == ".py" and any(value.startswith(prefix + "/") for prefix in PYTHON_ROOTS))


def read_regular(path, maximum):
    """Read a bounded regular file without following its final symlink."""
    path = Path(path)
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC)
    with os.fdopen(fd, "rb") as stream:
        before = os.fstat(stream.fileno())
        require(stat.S_ISREG(before.st_mode) and before.st_size <= maximum,
                "Expected bounded regular file: " + str(path))
        raw = stream.read(maximum + 1)
        after = os.fstat(stream.fileno())
    require(len(raw) <= maximum and all(getattr(before, key) == getattr(after, key)
            for key in ("st_dev", "st_ino", "st_size", "st_mtime_ns", "st_ctime_ns")),
            "File changed while reading: " + str(path))
    return raw, before


def checked_source(root, relative):
    require(admitted_path(relative), "Source path is outside the code allowlist")
    target = root.joinpath(*relative_path(relative).parts)
    for ancestor in (target, *target.parents):
        if ancestor == root:
            break
        require(not ancestor.is_symlink(), "Source symlink is not admitted: " + relative)
    raw, info = read_regular(target, MAX_FILE_BYTES)
    return raw, "100755" if info.st_mode & 0o111 else "100644"


def source_paths(root):
    root = Path(root).resolve(strict=True)
    require(root.is_dir(), "Source root must be a directory")
    paths = set(DONOR_FILES) | set(ANCILLARY_FILES)
    for prefix in PYTHON_ROOTS:
        base = root / prefix
        require(base.is_dir() and not base.is_symlink(), "Missing ordinary source directory: " + prefix)
        found = 0
        for directory, directories, names in os.walk(base, followlinks=False):
            directories[:] = sorted(name for name in directories if name not in EXCLUDED_DIRECTORIES)
            for name in directories:
                require(not (Path(directory) / name).is_symlink(), "Source directory symlink is not admitted")
            for name in names:
                if name.endswith(".py"):
                    relative = (Path(directory) / name).relative_to(root).as_posix()
                    require(admitted_path(relative), "Unexpected source selection")
                    paths.add(relative)
                    found += 1
        require(found, "Source directory has no Python modules: " + prefix)
    require(set(REQUIRED_FILES) <= paths and len(paths) <= MAX_FILES, "Incomplete or oversized source inventory")
    return root, sorted(paths)


def collect(root):
    root, paths = source_paths(root)
    entries, contents, total = [], {}, 0
    for path in paths:
        raw, mode = checked_source(root, path)
        total += len(raw)
        require(total <= MAX_SOURCE_BYTES, "Source inventory exceeds its byte allowance")
        entries.append({"path": path, "mode": mode, "size": len(raw),
                        "sha256": sha256(raw), "git_blob_sha1": git_blob(raw)})
        contents[path] = raw
    return entries, contents


def inventory(root, base_commit):
    require(type(base_commit) is str and SHA1.fullmatch(base_commit), "Exact private base commit required")
    entries, _ = collect(root)
    return {
        "schema": SCHEMA + "-source",
        "repository": REPOSITORY,
        "base_commit": base_commit,
        "provenance": "Reviewed source files over the private base; exact per-file hashes, no Git ancestry.",
        "policy": POLICY,
        "files": entries,
    }


def validate_manifest(manifest):
    require(type(manifest) is dict and set(manifest) ==
            {"schema", "repository", "base_commit", "provenance", "policy", "files"},
            "Unexpected source manifest fields")
    require(manifest["schema"] == SCHEMA + "-source" and manifest["repository"] == REPOSITORY
            and type(manifest["base_commit"]) is str and SHA1.fullmatch(manifest["base_commit"])
            and manifest["policy"] == POLICY, "Source manifest scope differs")
    entries = manifest["files"]
    require(type(entries) is list and 0 < len(entries) <= MAX_FILES, "Invalid source inventory size")
    paths, total = [], 0
    for item in entries:
        require(type(item) is dict and set(item) == {"path", "mode", "size", "sha256", "git_blob_sha1"},
                "Unexpected source entry fields")
        require(admitted_path(item["path"]) and item["mode"] in ("100644", "100755")
                and type(item["size"]) is int and 0 <= item["size"] <= MAX_FILE_BYTES
                and type(item["sha256"]) is str and SHA256.fullmatch(item["sha256"])
                and type(item["git_blob_sha1"]) is str and SHA1.fullmatch(item["git_blob_sha1"]),
                "Malformed source entry")
        paths.append(item["path"])
        total += item["size"]
    require(paths == sorted(set(paths)) and set(REQUIRED_FILES) <= set(paths)
            and all(any(p.startswith(prefix + "/") for p in paths) for prefix in PYTHON_ROOTS)
            and total <= MAX_SOURCE_BYTES, "Incomplete, duplicate or oversized source inventory")
    return entries


def write_new(path, raw):
    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW | os.O_CLOEXEC, 0o600)
    with os.fdopen(fd, "wb") as stream:
        stream.write(raw)
        stream.flush()
        os.fsync(stream.fileno())


def load_json(path, maximum=MAX_METADATA_BYTES):
    raw, _ = read_regular(path, maximum)
    return json.loads(raw), raw


def build(root, manifest_path, output):
    manifest, manifest_raw = load_json(manifest_path)
    entries = validate_manifest(manifest)
    current, contents = collect(root)
    require(current == entries, "Source changed since inventory review; create and review a fresh inventory")
    buffer = io.BytesIO()
    with gzip.GzipFile(filename="", mode="wb", fileobj=buffer, mtime=0, compresslevel=9) as compressed:
        with tarfile.open(fileobj=compressed, mode="w", format=tarfile.USTAR_FORMAT) as archive:
            for entry in entries:
                info = tarfile.TarInfo(entry["path"])
                info.size = entry["size"]
                info.mode = int(entry["mode"][-3:], 8)
                info.mtime = info.uid = info.gid = 0
                info.uname = info.gname = ""
                archive.addfile(info, io.BytesIO(contents[entry["path"]]))
    raw = buffer.getvalue()
    require(len(raw) <= MAX_ARCHIVE_BYTES, "Compressed source exceeds its byte allowance")
    # Detect added/removed/changed selected source before publishing any output.
    require(collect(root)[0] == entries, "Source changed while building; no snapshot was published")
    output = Path(output)
    require(output.is_absolute() and not output.exists() and not output.is_symlink(),
            "Choose a new absolute bundle directory")
    output.mkdir(mode=0o700)
    parts = []
    for number, start in enumerate(range(0, len(raw), PART_BYTES), 1):
        body = raw[start:start + PART_BYTES]
        text = base64.b64encode(body) + b"\n"
        name = "source-" + str(number).zfill(4) + ".tar.gz.b64"
        write_new(output / name, text)
        parts.append({"path": name, "decoded_bytes": len(body), "sha256": sha256(body),
                      "text_bytes": len(text), "git_blob_sha1": git_blob(text)})
    write_new(output / "source-manifest.json", manifest_raw)
    index = {"schema": SCHEMA, "source_manifest": "source-manifest.json",
             "source_manifest_sha256": sha256(manifest_raw),
             "source_manifest_git_blob_sha1": git_blob(manifest_raw),
             "archive_sha256": sha256(raw), "archive_bytes": len(raw),
             "source_bytes": sum(item["size"] for item in entries), "file_count": len(entries),
             "encoding": "independent-base64-parts-of-gzip-ustar", "parts": parts}
    index_raw = encoded(index)
    write_new(output / "index.json", index_raw)
    return {"index": str(output / "index.json"), "index_git_blob_sha1": git_blob(index_raw),
            "source_manifest_sha256": index["source_manifest_sha256"], "file_count": len(entries),
            "source_bytes": index["source_bytes"], "archive_bytes": len(raw), "parts": len(parts)}


def read_bundle(bundle_dir, index_blob):
    require(type(index_blob) is str and SHA1.fullmatch(index_blob), "Pinned index Git blob SHA required")
    bundle_dir = Path(bundle_dir).resolve(strict=True)
    index, index_raw = load_json(bundle_dir / "index.json")
    require(git_blob(index_raw) == index_blob, "Index differs from the pinned private GitHub blob")
    require(type(index) is dict and set(index) ==
            {"schema", "source_manifest", "source_manifest_sha256", "source_manifest_git_blob_sha1",
             "archive_sha256", "archive_bytes", "source_bytes", "file_count", "encoding", "parts"},
            "Unexpected bootstrap index fields")
    require(index["schema"] == SCHEMA and index["source_manifest"] == "source-manifest.json"
            and index["encoding"] == "independent-base64-parts-of-gzip-ustar"
            and type(index["archive_bytes"]) is int and 0 < index["archive_bytes"] <= MAX_ARCHIVE_BYTES
            and type(index["source_bytes"]) is int and 0 <= index["source_bytes"] <= MAX_SOURCE_BYTES
            and type(index["file_count"]) is int and 0 < index["file_count"] <= MAX_FILES,
            "Invalid bootstrap index scope")
    manifest, manifest_raw = load_json(bundle_dir / index["source_manifest"])
    require(sha256(manifest_raw) == index["source_manifest_sha256"]
            and git_blob(manifest_raw) == index["source_manifest_git_blob_sha1"],
            "Source manifest differs from the pinned index")
    entries = validate_manifest(manifest)
    require(len(entries) == index["file_count"]
            and sum(item["size"] for item in entries) == index["source_bytes"], "Source totals differ")
    parts = index["parts"]
    require(type(parts) is list and 0 < len(parts) <= MAX_PARTS, "Invalid archive part count")
    compressed = bytearray()
    for number, part in enumerate(parts, 1):
        name = "source-" + str(number).zfill(4) + ".tar.gz.b64"
        require(type(part) is dict and set(part) ==
                {"path", "decoded_bytes", "sha256", "text_bytes", "git_blob_sha1"}
                and part["path"] == name
                and type(part["decoded_bytes"]) is int and 0 < part["decoded_bytes"] <= PART_BYTES
                and type(part["text_bytes"]) is int
                and part["text_bytes"] == 4 * ((part["decoded_bytes"] + 2) // 3) + 1,
                "Invalid or unordered archive part")
        text, _ = read_regular(bundle_dir / name, 4 * ((PART_BYTES + 2) // 3) + 1)
        require(len(text) == part["text_bytes"] and text.endswith(b"\n")
                and git_blob(text) == part["git_blob_sha1"], "Archive part text changed")
        body = base64.b64decode(text[:-1], validate=True)
        require(len(body) == part["decoded_bytes"] and sha256(body) == part["sha256"],
                "Archive part bytes changed")
        compressed.extend(body)
        require(len(compressed) <= MAX_ARCHIVE_BYTES, "Archive exceeds its byte allowance")
    require(len(compressed) == index["archive_bytes"] and sha256(compressed) == index["archive_sha256"],
            "Reassembled archive differs from its index")
    # Bound decompression before parsing any tar headers or writing any source.
    maximum = index["source_bytes"] + index["file_count"] * 1024 + 10240
    with gzip.GzipFile(fileobj=io.BytesIO(compressed), mode="rb") as stream:
        tar_bytes = stream.read(maximum + 1)
    require(len(tar_bytes) <= maximum, "Archive expands beyond its declared source allowance")
    contents = {}
    expected = {item["path"]: item for item in entries}
    with tarfile.open(fileobj=io.BytesIO(tar_bytes), mode="r:") as archive:
        for member in archive:
            require(member.name in expected and member.name not in contents
                    and member.type == tarfile.REGTYPE and not member.pax_headers,
                    "Archive contains an unexpected, duplicate or nonregular member")
            entry = expected[member.name]
            require(member.size == entry["size"] and member.mode == int(entry["mode"][-3:], 8)
                    and member.uid == member.gid == member.mtime == 0,
                    "Archive source metadata differs")
            with archive.extractfile(member) as stream:
                raw = stream.read(MAX_FILE_BYTES + 1)
            require(len(raw) == entry["size"] and sha256(raw) == entry["sha256"]
                    and git_blob(raw) == entry["git_blob_sha1"], "Archive source bytes differ")
            contents[member.name] = raw
    require(set(contents) == set(expected), "Archive is missing selected source files")
    return manifest, contents, index


def restore(bundle_dir, index_blob, destination):
    manifest, contents, index = read_bundle(bundle_dir, index_blob)
    destination = Path(destination)
    require(destination.is_absolute() and not destination.exists() and not destination.is_symlink(),
            "Choose a new absolute destination; existing work is never overwritten")
    require(destination.parent.is_dir(), "Destination parent must already exist")
    destination.mkdir(mode=0o700)
    # All content has been verified before creating the destination. A disk or
    # permission failure leaves an incomplete new directory, never a success receipt.
    for entry in manifest["files"]:
        target = destination.joinpath(*relative_path(entry["path"]).parts)
        target.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
        write_new(target, contents[entry["path"]])
        target.chmod(int(entry["mode"][-3:], 8))
    return {"schema": SCHEMA + "-restored", "destination": str(destination),
            "repository": manifest["repository"], "base_commit": manifest["base_commit"],
            "index_git_blob_sha1": index_blob, "source_manifest_sha256": index["source_manifest_sha256"],
            "files_verified": len(contents), "git_history_restored": False,
            "runtime_state_restored": False, "production_qualified": False}


def verify_source(bundle_dir, index_blob, root):
    manifest, _, index = read_bundle(bundle_dir, index_blob)
    require(collect(root)[0] == manifest["files"], "Selected source differs from the snapshot")
    return {"source_verified": True, "files_verified": len(manifest["files"]),
            "source_manifest_sha256": index["source_manifest_sha256"]}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    scan = commands.add_parser("inventory", help="List exact selected source for review; creates no archive")
    scan.add_argument("--root", required=True)
    scan.add_argument("--base-commit", required=True)
    scan.add_argument("--output", required=True)
    pack = commands.add_parser("build", help="Build from an unchanged reviewed inventory")
    pack.add_argument("--root", required=True)
    pack.add_argument("--manifest", required=True)
    pack.add_argument("--output", required=True)
    for name in ("restore", "verify-source"):
        command = commands.add_parser(name)
        command.add_argument("--bundle-dir", required=True)
        command.add_argument("--index-blob", required=True)
        command.add_argument("--destination" if name == "restore" else "--root", required=True)
    args = parser.parse_args(argv)
    if args.command == "inventory":
        value = inventory(args.root, args.base_commit)
        write_new(Path(args.output), encoded(value))
        result = {"manifest": args.output, "file_count": len(value["files"]),
                  "source_bytes": sum(item["size"] for item in value["files"]), "archive_created": False}
    elif args.command == "build":
        result = build(args.root, args.manifest, args.output)
    elif args.command == "restore":
        result = restore(args.bundle_dir, args.index_blob, args.destination)
    else:
        result = verify_source(args.bundle_dir, args.index_blob, args.root)
    print(json.dumps(result, sort_keys=True))
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (OSError, ValueError, KeyError, TypeError, EOFError, tarfile.TarError, binascii.Error) as error:
        print("Bootstrap refused: " + str(error), file=sys.stderr)
        raise SystemExit(1)
