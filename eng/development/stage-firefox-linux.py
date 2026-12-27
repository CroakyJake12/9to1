#!/usr/bin/env python3
"""Stage the intact Mozilla Linux x64 distribution at packaging time.

Use the en-GB release from https://archive.mozilla.org/pub/firefox/releases/
after checking the SHA512SUMS signature with Mozilla's release key. The pinned
archive digest and matching compiled inventory pin must be updated together.
This script does not fetch binaries, execute the donor or change user profiles.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import shutil
import tarfile
import tempfile

VERSION = "162.0.2"
LOCALE = "en-GB"
SHA512 = ("c4703e591f9a895aa4e4c7f157746d4df34213516628babff3ff3dd94d8607ee"
          "fc854502e2c3c2da606c812d58c5367ca64cdbd3c47a76de6097642709539380")


def stage(archive: Path, publish: Path) -> None:
    if archive.is_symlink() or not archive.is_file() or archive.stat().st_size > 185_000_000:
        raise ValueError("Use the original Firefox release archive.")
    if publish.is_symlink() or not (publish / "Haven").is_file() or (publish / "preview-source-commit.txt").exists():
        raise ValueError("Choose an unstamped desktop publish directory.")
    parent = publish / "engines"
    if parent.is_symlink():
        raise ValueError("Engine folder cannot be a link.")
    parent.mkdir(exist_ok=True)
    destination = parent / "firefox"
    if destination.exists() or destination.is_symlink():
        raise ValueError("The destination already contains Firefox.")
    with tempfile.TemporaryDirectory(dir=parent, prefix=".mozilla-") as temporary:
        root = Path(temporary)
        entries = []
        with archive.open("rb") as stream:
            if hashlib.file_digest(stream, "sha512").hexdigest() != SHA512:
                raise ValueError("The Firefox archive does not match the reviewed release.")
            stream.seek(0)
            with tarfile.open(fileobj=stream, mode="r|xz") as source:
                for member in source:
                    path = PurePosixPath(member.name)
                    if (not path.parts or path.parts[0] != "firefox" or ".." in path.parts or
                            "\\" in member.name or not (member.isfile() or member.isdir())):
                        raise ValueError("Unsupported archive entry.")
                    target = root.joinpath(*path.parts)
                    if member.isdir():
                        target.mkdir(parents=True, exist_ok=True)
                        continue
                    target.parent.mkdir(parents=True, exist_ok=True)
                    with source.extractfile(member) as data, target.open("xb") as output:
                        shutil.copyfileobj(data, output, 1024 * 1024)
                    if target.stat().st_size != member.size:
                        raise ValueError("Incomplete Firefox archive.")
                    target.chmod(0o755 if member.mode & 0o111 else 0o644)
                    with target.open("rb") as data:
                        digest = hashlib.file_digest(data, "sha256").hexdigest()
                    entries.append({"path": str(path), "bytes": member.size, "sha256": digest})
        if not (root / "firefox" / "firefox").is_file():
            raise ValueError("The Firefox binary is missing.")
        manifest = {"schema": "9to1.firefox-explicit-runtime/v1", "platform": "linux-x64",
                    "binary": "firefox/firefox", "version": VERSION, "locale": LOCALE,
                    "archiveSha512": SHA512, "files": sorted(entries, key=lambda item: item["path"])}
        encoded = (json.dumps(manifest, sort_keys=True, separators=(",", ":")) + "\n").encode("utf8")
        (root / "runtime-manifest.json").write_bytes(encoded)
        # Move into place only once every entry and the final manifest exist.
        os.rename(root, destination)
        print(f"Firefox {VERSION} {LOCALE} · {len(entries)} files · manifest {hashlib.sha256(encoded).hexdigest()}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("publish", type=Path)
    args = parser.parse_args()
    stage(args.archive, args.publish)
