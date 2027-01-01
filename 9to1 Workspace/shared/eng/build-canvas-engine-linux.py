#!/usr/bin/env python3
"""Build or revalidate the current source-pinned, engine-only Rnote Linux runtime.

Uses the existing reviewed vendor patch contract and ELF inspector. No installation,
donor UI, system package acquisition or runtime acceptance is implied.
"""
from __future__ import annotations
import argparse
import importlib.util
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import sys
import tarfile

LIBRARY = "libcakeos_canvas_rnote_poc.so"
CRATE = Path("9to1 Workspace/Canvas/rnote-poc")
TARGETS = {"linux-x64": ("x86_64", "x86_64-unknown-linux-gnu", 62, "x86_64-linux-gnu"),
           "linux-arm64": ("aarch64", "aarch64-unknown-linux-gnu", 183, "aarch64-linux-gnu")}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def module(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    value = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(value)
    return value


def run(arguments, **options):
    return subprocess.run([str(value) for value in arguments], check=True, **options)


def output(arguments):
    try:
        return run(arguments, capture_output=True, text=True).stdout.strip()
    except subprocess.CalledProcessError as failure:
        if failure.stderr:
            print(failure.stderr[-12000:], file=sys.stderr, flush=True)
        raise


def write_json(path, value):
    temporary = path.with_suffix(path.suffix + ".tmp")
    temporary.write_text(json.dumps(value, indent=2) + "\n")
    os.replace(temporary, path)


def admitted_x64(root, publish, stage):
    """Retain the exact bytes checked before and after desktop publish."""
    producer = root / "eng/development/build_canvas_linux_x64.py"
    output_dir = root / CRATE.parent / "obj/rnote-linux-x64"
    record = output_dir / "source-build.json"
    before = stage.identity(record)
    receipt = json.loads(record.read_bytes())
    verify = [sys.executable, "-B", producer, "--verify"]
    run(verify)
    require(receipt["schema"] == "9to1.canvas.linux-x64/v1" and before == stage.identity(record),
            "Canvas source-build receipt changed while verifying the publish.")
    binary = output_dir / TARGETS["linux-x64"][1] / "release" / LIBRARY
    require(stage.identity(binary) == receipt["library"], "Canvas producer output changed.")
    if (publish / LIBRARY).exists() or (publish / LIBRARY).is_symlink():
        require(stage.identity(publish / LIBRARY) == receipt["library"],
                "Published Canvas library differs from the admitted producer output.")
    return receipt, binary, verify


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[3])
    parser.add_argument("--publish", required=True, type=Path)
    parser.add_argument("--rid", choices=TARGETS, required=True)
    parser.add_argument("--work", required=True, type=Path)
    parser.add_argument("--target-cache", type=Path)
    parser.add_argument("--jobs", type=int, choices=range(1, 5), default=1)
    args = parser.parse_args()
    root, publish, work = (path.resolve() for path in (args.root, args.publish, args.work))
    machine, triplet, elf_machine, system_triplet = TARGETS[args.rid]
    require(platform.machine() == machine, "Canvas must be built on its actual native Linux architecture.")
    require(sys.platform.startswith("linux"), "A native Linux build host is required.")
    require(work != publish and work not in publish.parents and publish not in work.parents,
            "Native work and publish directories must be independent.")
    require(not work.is_relative_to(root / CRATE),
            "Native build outputs must not be inside the pinned crate.")
    stage = module("canvas_stage_contract", root / ".github/scripts/native16-arm64/rnote-native/rnote_native_stage.py")
    patches = module("canvas_source_patches", root / ".github/scripts/native16-arm64/rnote-native/rnote_source_patches.py")
    inspector = module("canvas_elf_inspector", root / "9to1 Workspace/Canvas/tools/validate_rnote_native_artifact.py")
    admitted = None
    if args.rid == "linux-x64":
        require(not args.target_cache, "The x64 producer does not consume a compiler cache.")
        admitted, library, verify = admitted_x64(root, publish, stage)
        contract = admitted["contract"]
    else:
        contract = stage.source_contract(root)
        library = work / "target/release" / LIBRARY
    toolchain = output(["rustc", "-vV"])
    version = re.search(r"^release: (\d+)\.(\d+)\.(\d+)", toolchain, re.M)
    require(version and tuple(map(int, version.groups())) >= (1, 92, 0)
            and ("host: " + triplet) in toolchain.splitlines(), "Rust 1.92+ for this exact native target is required.")
    work.mkdir(parents=True, exist_ok=True)
    publish.mkdir(parents=True, exist_ok=True)
    receipt_path = work / "native-build.json"
    if admitted:
        require(toolchain.splitlines() == admitted["toolchain"], "Canvas producer and staging toolchains differ.")
    directories = [Path("/lib") / system_triplet, Path("/usr/lib") / system_triplet, Path("/lib"), Path("/usr/lib")]

    def inspect(path):
        closure = inspector.dependency_closure(path, elf_machine, directories)
        artifact = next(item for item in closure if Path(item["path"]) == path.resolve())
        missing = sorted(set(contract["required_symbols"]) - set(artifact["exports"]))
        require(not missing, "Current managed ABI is missing from native library: " + ", ".join(missing))
        optional = {}
        for soname in stage.DLOPEN:
            providers = {candidate.resolve() for folder in directories if (candidate := folder / soname).is_file()
                         and inspector.inspect_elf(candidate)["machine"] == elf_machine}
            require(len(providers) == 1, "Missing or ambiguous native rasterizer provider: " + soname)
            provider = next(iter(providers))
            optional[soname] = inspector.dependency_closure(provider, elf_machine, directories)
        return {"library": stage.identity(path), "required_symbols": contract["required_symbols"],
                "missing_full": missing, "closure": closure, "rasterizer_closure": optional,
                "native_runtime": "NOT RUN"}

    def confirm_source():
        if admitted:
            current, _, _ = admitted_x64(root, publish, stage)
            require(current == admitted, "Canvas inputs changed during staging.")
        else:
            require(stage.source_contract(root) == contract, "Native source inputs changed while compiling.")

    if receipt_path.exists():
        receipt = json.loads(receipt_path.read_text())
        require(receipt["contract"] == contract and receipt["rid"] == args.rid and receipt["toolchain"] == toolchain,
                "Native source/toolchain changed. Select a fresh HAVEN_CANVAS_BUILD_ROOT.")
        if admitted:
            require(receipt.get("producer") == admitted, "Canvas producer changed. Select a fresh HAVEN_CANVAS_BUILD_ROOT.")
        require(receipt["inspection"] == inspect(library), "Cached native artifact or dependency closure changed.")
        require(receipt["corresponding_source"]["identity"] ==
                stage.identity(receipt["corresponding_source"]["path"]), "Retained corresponding source changed.")
    else:
        require(not (work / "vendor").exists(), "Partial native work exists. Retain it and choose a fresh work directory.")
        native_prerequisites = {"pkg_config_path": os.environ.get("PKG_CONFIG_PATH", ""),
                                "versions": {name: output(["pkg-config", "--modversion", name]) for name in
                                  ("cairo", "cairo-gobject", "cairo-png", "pango", "pangocairo", "pangoft2",
                                   "glib-2.0", "gio-2.0", "gobject-2.0", "librsvg-2.0", "libxml-2.0",
                                   "freetype2", "harfbuzz", "fontconfig")}}
        if prerequisite_receipt := os.environ.get("HAVEN_CANVAS_PREREQUISITES_RECEIPT"):
            prerequisite_path = Path(prerequisite_receipt).resolve()
            native_prerequisites["supplemental"] = {"path": str(prerequisite_path),
                "identity": stage.identity(prerequisite_path), "receipt": json.loads(prerequisite_path.read_text())}
        write_json(work / "native-prerequisites.json", native_prerequisites)
        target = work / "target"
        target.mkdir(exist_ok=True)
        if args.target_cache:
            require(args.target_cache.is_dir(), "Explicit compiler cache directory is absent.")
            require(not any(target.iterdir()), "Only an empty isolated target accepts the compiler cache.")
            run(["cp", "-a", "--reflink=auto", str(args.target_cache.resolve()) + "/.", target])
        vendor = work / "vendor"
        vendor_command = ["cargo", "vendor", "--offline", "--locked", "--versioned-dirs",
                          "--manifest-path", root / CRATE / "Cargo.toml", vendor]
        config = output(vendor_command)
        require(config, "Cargo vendor did not return a locked source configuration.")
        derivative = patches.apply_vendor_patches(root, vendor)
        write_json(work / "source-patches.json", derivative)
        config_path = work / "vendor-config.toml"
        config_path.write_text(config + "\n")
        if admitted:
            # Regenerate corresponding source from the offline lock and prove
            # that the same derivative was used to make the published binary.
            require(derivative == admitted["derivative"], "Canvas donor patches differ from the x64 build.")
            build_command = verify
        else:
            build_command = ["cargo", "build", "--frozen", "--release", "--jobs", str(args.jobs), "--manifest-path",
                             root / CRATE / "Cargo.toml", "--target-dir", target, "--config", config_path]
            run(build_command)
        inspection = inspect(library)
        confirm_source()
        source_archive = work / "corresponding-source.tar.gz"
        with tarfile.open(source_archive, "x:gz", compresslevel=1, dereference=False) as archive:
            for source in sorted(vendor.rglob("*")):
                require(not source.is_symlink(), "Unreviewed vendor source symlink.")
                if source.is_file():
                    archive.add(source, arcname="rnote-source/vendor/" + source.relative_to(vendor).as_posix(), recursive=False)
            for name in contract["source_inputs"]:
                archive.add(root / name, arcname="rnote-source/repository/" + name, recursive=False)
            portable = work / "vendor-config.portable.toml"
            portable.write_text(config.replace(str(vendor), "vendor"))
            archive.add(portable, arcname="rnote-source/vendor-config.toml", recursive=False)
            archive.add(work / "source-patches.json", arcname="rnote-source/source-patches.json", recursive=False)
            archive.add(work / "native-prerequisites.json", arcname="rnote-source/native-prerequisites.json", recursive=False)
        receipt = {"schema": "9to1.canvas-linux-source-build/v1", "rid": args.rid,
                   "source_head": output(["git", "-C", root, "rev-parse", "HEAD"]),
                   "contract": contract, "toolchain": toolchain,
                   "commands": [[str(value) for value in command] for command in (vendor_command, build_command)],
                   "donor_source_patches": derivative, "inspection": inspection,
                   "native_prerequisites": native_prerequisites,
                   "corresponding_source": {"path": str(source_archive), "identity": stage.identity(source_archive)},
                   "release_ready": False, "native_runtime": "NOT RUN"}
        if admitted:
            receipt["producer"] = admitted
        confirm_source()
        write_json(receipt_path, receipt)
    if not admitted or not (publish / LIBRARY).exists():
        temporary = publish / (LIBRARY + ".tmp")
        with library.open("rb") as source, temporary.open("xb") as destination:
            shutil.copyfileobj(source, destination)
        temporary.chmod(0o755)
        require(stage.identity(temporary) == receipt["inspection"]["library"], "Native staging bytes changed.")
        os.replace(temporary, publish / LIBRARY)
    require(stage.identity(publish / LIBRARY) == receipt["inspection"]["library"],
            "Published Canvas library changed during staging.")
    documentation = publish / "docs/canvas-native"
    documentation.mkdir(parents=True, exist_ok=True)
    for source, destination in ((root / CRATE / "patches/LICENSE-GPL-3.0-or-later.txt", "LICENSE-GPL-3.0-or-later.txt"),
                                (root / CRATE / "PROVENANCE.md", "PROVENANCE.md")):
        shutil.copyfile(source, documentation / destination)
    # The full receipt stays with the corresponding source. Build paths,
    # dependency search paths and local prerequisite records are private.
    staged = {"schema": "9to1.canvas-linux-stage/v1", "rid": args.rid,
              "staged_for_head": output(["git", "-C", root, "rev-parse", "HEAD"]),
              "abi_version": contract["abi_version"],
              "required_symbols": contract["required_symbols"],
              "library": receipt["inspection"]["library"],
              "build_receipt": stage.identity(receipt_path),
              "corresponding_source": receipt["corresponding_source"]["identity"],
              "native_runtime": "NOT RUN", "release_ready": False}
    write_json(documentation / "native-stage.json", staged)
    print(json.dumps({"status": "SOURCE_BUILT_FULL_ABI_STAGED_STATICALLY_VERIFIED", "library": str(publish / LIBRARY),
                      "receipt": str(documentation / "native-stage.json"), "native_runtime": "NOT RUN"}))


if __name__ == "__main__":
    main()
