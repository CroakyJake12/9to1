#!/usr/bin/env python3
"""Verify exact pinned VF source and an optional extracted release; no execution."""
from __future__ import annotations
import argparse
import hashlib
import json
import os
import stat
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent

def digest(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()

def verify_tree(root: Path, files: dict[str, str], links: dict[str, str]) -> int:
    if not root.is_dir() or root.is_symlink():
        raise ValueError(f"expected a real directory: {root}")
    expected = set(files) | set(links)
    observed: set[str] = set()
    for directory, dirs, names in os.walk(root, followlinks=False):
        for name in list(dirs):
            path = Path(directory) / name
            if path.is_symlink():
                names.append(name)
                dirs.remove(name)
        for name in names:
            observed.add((Path(directory) / name).relative_to(root).as_posix())
    if observed != expected:
        raise ValueError(f"file set differs: missing={sorted(expected-observed)}, extra={sorted(observed-expected)}")
    for rel, wanted in files.items():
        path = root / rel
        if path.is_symlink() or not path.is_file():
            raise ValueError(f"expected regular file: {rel}")
        if digest(path) != wanted:
            raise ValueError(f"SHA-256 differs: {rel}")
    for rel, wanted in links.items():
        path = root / rel
        if not path.is_symlink() or os.readlink(path) != wanted:
            raise ValueError(f"symlink differs: {rel}")
        if not path.resolve().is_relative_to(root.resolve()):
            raise ValueError(f"symlink escapes pinned tree: {rel}")
    return len(expected)

def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--release-root", type=Path)
    args = parser.parse_args()
    lock = json.loads((HERE.parent / "volta-forever.lock.json").read_text())
    if lock.get("schema") != "9to1.volta-forever/v1":
        raise ValueError("unsupported pin schema")
    source = lock["source"]
    manifest_path = HERE / "source-files.json"
    if digest(manifest_path) != source["file_manifest_sha256"]:
        raise ValueError("source manifest SHA-256 differs")
    manifest = json.loads(manifest_path.read_text())
    if manifest.get("commit") != source["commit"]:
        raise ValueError("source manifest commit differs")
    count = verify_tree(HERE / "source", source["files_sha256"], source["symlinks"])
    rows = manifest["files"]
    for row in rows:
        if "executable" in row:
            executable = bool((HERE / "source" / row["path"]).stat().st_mode & 0o111)
            if executable != row["executable"]:
                raise ValueError(f"executable mode differs: {row['path']}")
    print(f"Verified {count} pinned source entries at {source['commit']}")
    if args.release_root is not None:
        release = lock["release"]
        count = verify_tree(args.release_root, release["files_sha256"], release["symlinks"])
        if (args.release_root / "VERSION").read_text().strip() != release["version_file"]:
            raise ValueError("release VERSION differs")
        print(f"Verified {count} pinned release entries: {release['version_file']}")
    return 0

if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (OSError, KeyError, TypeError, ValueError) as exc:
        print(f"Pin verification failed: {exc}", file=sys.stderr)
        raise SystemExit(1)
