#!/usr/bin/env python3
"""Compile the headless Boards worker offline from the pinned source.

Use the serial SDK lock and guarded_lowmem_build.py. Only staged source is
writable during compilation. AppFlowy's protobuf build runs in the staging tree.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import shutil
import subprocess
import tarfile
import tempfile
import tomllib

ROOT = Path(__file__).resolve().parents[2]
BOARDS = ROOT / "9to1 Workspace/Boards"
ENGINE = BOARDS / "engine"
SOURCE = BOARDS / "Source/AppFlowy-Collab"
CLIENT = BOARDS / "Source/AppFlowy-Client"
CLIENT_REVISION = "29c9b46d7ef019b53fc223a4e63730665d1522dd"
LICENCE = "8486a10c4393cee1c25392769ddd3b2d6c242d6ec7928e1414efff7dfb2f07ef"
REVISION = "4dfccefb9e4fd35240107b93fb4b5966295b452e"
TARBALL = "e205326d701121073b0bea8758d8cabcd40b4652cf7699228577eb122a0cd5f1"
TARGET = "x86_64-unknown-linux-gnu"
OUT = BOARDS / "obj/boards-linux-x64"
PACKAGE = OUT / "package"
FILES = ("nine-boards", "AppFlowy-LICENSE", "THIRD-PARTY.md", "Cargo.lock")


def require(ok, message):
    if not ok:
        raise SystemExit(message)


def identity(file):
    require(file.is_file() and file.resolve() == file, f"Expected a regular file at {file}")
    with file.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def inputs():
    pin = subprocess.check_output(
        ["git", "rev-parse", "HEAD:" + str(SOURCE.relative_to(ROOT))], cwd=ROOT, text=True).strip()
    require(pin == REVISION, "Boards gitlink and Rust source revisions differ")
    client = subprocess.check_output(
        ["git", "rev-parse", "HEAD:" + str(CLIENT.relative_to(ROOT))], cwd=ROOT, text=True).strip()
    require(client == CLIENT_REVISION, "AppFlowy handler source differs from the selected revision")
    files = [ENGINE / "Cargo.toml", ENGINE / "Cargo.lock", ENGINE / "THIRD-PARTY.md",
             Path(__file__).resolve(), *sorted((ENGINE / "src").rglob("*.rs")),
             *sorted((ENGINE / "fork").rglob("*.rs"))]
    return {str(f.relative_to(ROOT)): identity(f) for f in files}


def outputs(folder):
    binary = folder / "nine-boards"
    require(os.access(binary, os.X_OK), "The Boards engine is not executable")
    with binary.open("rb") as stream:
        header = stream.read(20)
    require(header[:6] == b"\x7fELF\x02\x01" and int.from_bytes(header[16:18], "little") in (2, 3)
            and int.from_bytes(header[18:20], "little") == 62, "Expected a Linux x64 ELF executable")
    return {name: identity(folder / name) for name in FILES}


def stage_source(work, archive):
    dest = work / "Source/AppFlowy-Collab"
    dest.mkdir(parents=True)
    if archive:
        require(identity(archive.absolute()) == TARBALL, "Unrecognised AppFlowy source archive")
        prefix = "AppFlowy-Collab-" + REVISION + "/"
    else:
        head = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=SOURCE, text=True).strip()
        require(head == REVISION, "Initialise the pinned AppFlowy-Collab submodule")
        archive = work / "source.tar"
        subprocess.run(["git", "archive", "--output", str(archive), REVISION], cwd=SOURCE, check=True)
        prefix = ""
    with tarfile.open(archive) as source:
        for member in source:
            if member.isdir():
                continue
            require(member.isfile() and member.name.startswith(prefix), "Unexpected source archive member")
            rel = member.name[len(prefix):]
            path = dest / rel
            require(path.resolve().is_relative_to(dest), "Source path outside the staging tree")
            path.parent.mkdir(parents=True, exist_ok=True)
            with source.extractfile(member) as data, path.open("xb") as target:
                shutil.copyfileobj(data, target)
    return dest


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path, help="Local SHA-256 checked codeload source instead of the gitlink")
    parser.add_argument("--verify", action="store_true")
    parser.add_argument("--published", type=Path, help="Compare the packaged output with the same receipt")
    args = parser.parse_args()
    os.umask(0o077)
    require(platform.system() == "Linux" and platform.machine() == "x86_64", "Use a Linux x64 build host")
    require(OUT.resolve() == OUT, "Boards output must stay inside this checkout")
    contract = inputs()
    if args.verify:
        receipt = PACKAGE / "source-build.json"
        identity(receipt)
        record = json.loads(receipt.read_bytes())
        require(record["target"] == TARGET and record["upstream"] == REVISION
                and record["client"] == CLIENT_REVISION and record["inputs"] == contract,
                "Boards inputs changed. Rebuild the native worker.")
        require(record["outputs"] == outputs(PACKAGE), "Boards package differs from the source build.")
        if args.published:
            published = args.published.absolute()
            require(outputs(published) == record["outputs"] and
                    identity(published / receipt.name) == identity(receipt), "Published Boards engine mismatch")
        print("Verified AppFlowy worker and notices for Linux x64.")
        return

    OUT.mkdir(parents=True, exist_ok=True)
    version = subprocess.check_output(["rustc", "-vV"], text=True)
    require("host: " + TARGET in version.splitlines(), "Expected the native Linux x64 Rust toolchain")
    with tempfile.TemporaryDirectory(prefix="source-", dir=OUT) as scratch:
        work = Path(scratch)
        source = stage_source(work, args.archive)
        # All third-party resolutions must be present with the same versions and
        # checksums in the pinned workspace. No Cargo patch or mutable Git branch.
        def packages(lock):
            return {(p["name"], p["version"], p.get("source"), p.get("checksum"))
                    for p in tomllib.loads(lock.read_text())["package"]}
        pinned = packages(source / "Cargo.lock")
        worker = packages(ENGINE / "Cargo.lock")
        require(worker - pinned == {("nine-boards", "0.1.0", None, None)}, "Unreviewed Boards dependency change")
        for name, digest in contract.items():
            path = ROOT / name
            if not path.is_relative_to(ENGINE):
                continue
            target = work / "engine" / path.relative_to(ENGINE)
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(path, target)
            require(identity(target) == digest, "Boards source changed during staging")
        subprocess.run(["cargo", "build", "--frozen", "--release", "--jobs", "3",
                        "--target", TARGET, "--target-dir", OUT / "cargo"], cwd=work / "engine", check=True)
        require(inputs() == contract, "Boards source changed during the build")
        staged = work / "package"
        staged.mkdir()
        shutil.copy2(OUT / "cargo" / TARGET / "release/nine-boards", staged / "nine-boards")
        require(identity(source / "LICENSE") == LICENCE, "The shared AGPL licence changed")
        shutil.copyfile(source / "LICENSE", staged / "AppFlowy-LICENSE")
        shutil.copyfile(ENGINE / "THIRD-PARTY.md", staged / "THIRD-PARTY.md")
        shutil.copyfile(ENGINE / "Cargo.lock", staged / "Cargo.lock")
        result = {"target": TARGET, "upstream": REVISION, "client": CLIENT_REVISION, "inputs": contract,
                  "rustc": version.splitlines(), "outputs": outputs(staged)}
        (staged / "source-build.json").write_text(json.dumps(result, indent=2, sort_keys=True) + "\n")
        require(PACKAGE.resolve() == PACKAGE, "Invalid Boards package folder")
        PACKAGE.mkdir(exist_ok=True)
        for name in (*FILES, "source-build.json"):
            os.replace(staged / name, PACKAGE / name)
        print("Built", PACKAGE / "nine-boards", result["outputs"]["nine-boards"])


if __name__ == "__main__":
    main()
