#!/usr/bin/env python3
"""Check retained 9to1 Linux browser packages before staging a new private publish.

The engine inventory pins are those compiled into Browse. This is a local
packaging operation. It neither downloads nor runs a browser, and never writes
to a stamped installation. Use the original release stage tools for new pins.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import tempfile

NATIVE = Path(__file__).resolve().parents[2] / "9to1 Workspace/Browse/NativeLinux"
ENGINES = {
    "chromium": ("ExplicitChromiumRuntime.cs", "PinnedInventory", "chrome-linux64/chrome"),
    "firefox": ("FirefoxRuntimeResolver.cs", "ManifestPin", "firefox/firefox"),
}
MANIFEST = "runtime-manifest.json"


def require(ok, message):
    if not ok:
        raise ValueError(message)


def verify(directory, engine):
    source, constant, binary = ENGINES[engine]
    pins = re.findall(r'const string ' + constant + r' = "([a-f0-9]{64})";', (NATIVE / source).read_text())
    require(len(pins) == 1, f"Missing unambiguous {engine} inventory pin")
    root = directory / engine
    metadata = root / MANIFEST
    require(metadata.resolve(strict=True) == metadata and metadata.is_file() and
            metadata.stat().st_size <= 4_194_304, f"Invalid {engine} manifest file")
    payload = metadata.read_bytes()
    require(hashlib.sha256(payload).hexdigest() == pins[0], f"Unreviewed {engine} manifest")
    record = json.loads(payload)
    require(record["platform"] == "linux-x64" and record["binary"] == binary and
            record["schema"] == f"9to1.{engine}-explicit-runtime/v1", f"Wrong {engine} platform")
    files = {item["path"]: item for item in record["files"]}
    require(binary in files and len(files) == len(record["files"]), f"Invalid {engine} file list")
    found = set()
    for path in root.rglob("*"):
        mode = path.lstat().st_mode
        require(not stat.S_ISLNK(mode) and not (mode & 0o6000), f"Invalid engine entry {path.name}")
        if stat.S_ISDIR(mode) or path == metadata:
            continue
        name = path.relative_to(root).as_posix()
        require(stat.S_ISREG(mode) and name in files and
                path.stat().st_size == files[name]["bytes"], f"Unexpected or changed engine file {name}")
        with path.open("rb") as stream:
            require(hashlib.file_digest(stream, "sha256").hexdigest() == files[name]["sha256"].lower(),
                    f"Incorrect engine file content {name}")
        found.add(name)
    require(found == set(files) and os.access(root / binary, os.X_OK), f"Incomplete {engine} package")
    print(f"Verified {engine} · {len(files)} files · {pins[0]}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("engines", type=Path, help="Existing immutable release's engines directory")
    parser.add_argument("--stage", type=Path, help="Fresh self-contained, unstamped publish directory")
    args = parser.parse_args()
    engines = args.engines.absolute()
    for engine in ENGINES:
        verify(engines, engine)
    if args.stage is None:
        return
    publish = args.stage.absolute()
    require(publish.resolve(strict=True) == publish and (publish / "Haven").is_file() and
            (publish / "Haven.deps.json").is_file() and not os.path.lexists(publish / "preview-source-commit.txt"),
            "Choose an unstamped private desktop publish.")
    target = publish / "engines"
    require(not os.path.lexists(target), "Cannot replace an existing browser directory.")
    with tempfile.TemporaryDirectory(prefix=".browsers-", dir=publish) as temp:
        staged = Path(temp) / "engines"
        for engine in ENGINES:
            shutil.copytree(engines / engine, staged / engine, symlinks=True)
            verify(staged, engine)
        require(not os.path.lexists(target), "The browser destination changed.")
        staged.rename(target)


if __name__ == "__main__":
    main()
