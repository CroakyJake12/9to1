#!/usr/bin/env python3
"""Build the desktop Rnote bridge from the locked, patched sources.

Run under the serial SDK lock and guarded_lowmem_build.py. No network, profile
access, source-tree staging in target/, or changes to the pinned submodule.
"""
import argparse
import json
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
HELPERS = ROOT / ".github/scripts/native16-arm64/rnote-native"
sys.path.insert(0, str(HELPERS))
from rnote_native_stage import CRATE, LIBRARY, MANAGED, RASTERIZER, identity, require, source_contract
from rnote_source_patches import REVISION, apply_vendor_patches

TARGET = "x86_64-unknown-linux-gnu"
OUT = ROOT / CRATE.parent / "obj/rnote-linux-x64"
BINARY = OUT / TARGET / "release" / LIBRARY
RECEIPT = OUT / "source-build.json"


def snapshot(work):
    # Older checkouts include a tracked target tree. Only source and licence
    # material enters the existing shared source-contract checker.
    for item in (ROOT / CRATE).iterdir():
        if item.name == "target":
            continue
        require(not item.is_symlink(), "Unexpected Canvas source link")
        sources = item.rglob("*") if item.is_dir() else [item]
        for path in sources:
            require(not path.is_symlink(), "Unexpected Canvas source link")
            if path.is_file():
                destination = work / path.relative_to(ROOT)
                destination.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(path, destination)
    for relative in (MANAGED, RASTERIZER):
        (work / relative).parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(ROOT / relative, work / relative)
    result = source_contract(work)
    for helper in (HELPERS / "rnote_source_patches.py", HELPERS / "rnote_native_stage.py", Path(__file__).resolve()):
        result["source_inputs"][helper.relative_to(ROOT).as_posix()] = identity(helper)
    return result


def attest(contract, binary=BINARY):
    for name, expected in contract["source_inputs"].items():
        require(identity(ROOT / name) == expected, "Changed Canvas source input: " + name)
    with binary.open("rb") as library:
        header = library.read(20)
    require(header[:6] == bytes((127, 69, 76, 70, 2, 1)) and int.from_bytes(header[16:18], "little") == 3
            and int.from_bytes(header[18:20], "little") == 62, "Expected an x86-64 Linux shared library")
    symbols = subprocess.check_output(["readelf", "--dyn-syms", "--wide", binary], text=True)
    exports = {f[7] for line in symbols.splitlines() if len(f := line.split()) >= 8
               and f[3] == "FUNC" and f[4] == "GLOBAL" and f[6] != "UND"}
    missing = set(contract["required_symbols"]) - exports
    require(not missing, "Missing native Canvas symbols: " + ", ".join(sorted(missing)))
    return identity(binary)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--verify", action="store_true", help="Check the build receipt before packaging")
    args = parser.parse_args()
    os.umask(0o077)
    require(platform.system() == "Linux" and platform.machine() == "x86_64", "Run on a Linux x64 host")
    os.chdir(ROOT)
    if args.verify:
        require(RECEIPT.is_file() and not RECEIPT.is_symlink(), "Build the Linux x64 Canvas bridge before publishing")
    else:
        OUT.mkdir(parents=True, exist_ok=True)
    require(not OUT.is_symlink() and OUT.resolve() == OUT, "The Canvas build directory must be local to this checkout")
    with tempfile.TemporaryDirectory(prefix="canvas-source-", dir=OUT) as scratch:
        work = Path(scratch)
        contract = snapshot(work)
        if args.verify:
            saved = json.loads(RECEIPT.read_text())
            require(saved["target"] == TARGET and saved["upstream"] == REVISION and saved["contract"] == contract,
                    "The Canvas inputs have changed. Rebuild the native library.")
            require(saved["library"] == attest(contract), "The Canvas binary differs from its build receipt")
            print("Canvas library matches the locked build and required entry points.")
            return
        toolchain = subprocess.check_output(["rustc", "-vV"], text=True)
        require("host: " + TARGET in toolchain.splitlines(), "A native Linux x64 Rust toolchain is required")
        manifest = work / CRATE / "Cargo.toml"
        vendor = work / "vendor"
        config = work / "vendor.toml"
        with config.open("x") as stream:
            subprocess.run(["cargo", "vendor", "--offline", "--locked", "--versioned-dirs",
                            "--manifest-path", manifest, vendor], stdout=stream, check=True)
        applied = apply_vendor_patches(work, vendor)
        # Cargo identifies git packages by the upstream revision. A previous
        # derivative may share that revision. Never reuse its compiled crates.
        target = work / "target"
        command = ["cargo", "build", "--frozen", "--release", "--lib", "--jobs", "3",
                   "--manifest-path", manifest, "--target-dir", target,
                   "--target", TARGET, "--config", config]
        subprocess.run(command, check=True)
        built = target / TARGET / "release" / LIBRARY
        receipt = {"schema": "9to1.canvas.linux-x64/v1", "upstream": REVISION, "target": TARGET,
                   "toolchain": toolchain.splitlines(), "contract": contract, "derivative": applied,
                   "library": attest(contract, built)}
        BINARY.parent.mkdir(parents=True, exist_ok=True)
        require(BINARY.parent.resolve() == BINARY.parent, "Unexpected Canvas output link")
        os.replace(built, BINARY)
        pending = work / "receipt.json"
        pending.write_text(json.dumps(receipt, indent=2, sort_keys=True) + "\n")
        os.replace(pending, RECEIPT)
        print("Built", BINARY, receipt["library"]["sha256"])


if __name__ == "__main__":
    main()
