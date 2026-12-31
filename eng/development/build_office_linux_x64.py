#!/usr/bin/env python3
"""Stage the TDF runtime and build the shared desktop worker. Linux x64 only.

Run under guarded_lowmem_build.py with the serial SDK lock. This command uses
local, hash-checked inputs only. It never installs packages or launches Office.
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

ROOT = Path(__file__).resolve().parents[2]
WORK = ROOT / "9to1 Workspace"
ENGINE = WORK / "Present/present-engine"
SOURCE = WORK / "shared/Source/LibreOffice"
OUT = WORK / "shared/obj/office-linux-x64"
REVISION = "5c56e20be6e87f32decd2f2b2a1193561a2fb49b"
ARCHIVES = {
    "libreoffice-26.8.4.1.tar.xz": "3414c0f38fe853f91bf69a4cbf6266bf3f70af7067b6de2ab4eebb0f2f723cac",
    "LibreOffice_26.8.4_Linux_x86-64_deb.tar.gz": "85f94dd96f82406b84270e3818666ef3a906a5963105fcf4c8e7724d3e6bff75",
    "nlohmann-json3-dev_3.11.3-1_all.deb": "85e4e95dc4bdc6034d593e1933ee88e085319fee36cae83c178e8ddc1a66e8fd",
}
HEADERS = {
    "LibreOfficeKitTypes.h": "62534a5f692c327b0be1b6c0331ca160347e815f6f702cf3faf6a5cea44d6464",
    "LibreOfficeKit.h": "b64561b8b1a19c7d06d91d52c821c68cf2fcbf0206d1cf0b742b4b0889c8cae4",
    "LibreOfficeKitEnums.h": "a3847b35aa4c10fa40324f7e941200868854418b039cef4a81b53c457a5f0a52",
    "LibreOfficeKit.hxx": "33e8b2ae6f520308d5394133d59e6f3d55711940b07ed0597ad7c8230ad306f1",
    "LibreOfficeKitInit.h": "8c31a6d734081d7e55ce9b7de25bf65474b6e348c1f378331c68cde6c90067a2",
}
COMPONENTS = [
    "libobasis26.8-core", "libobasis26.8-ooofonts", "libobasis26.8-writer", "libobasis26.8-impress",
    "libobasis26.8-en-us", "libobasis26.8-graphicfilter", "libobasis26.8-images",
    "libobasis26.8-libreofficekit-data", "libobasis26.8-xsltfilter", "libobasis26.8-draw",
    "libobasis26.8-math", "libreoffice26.8", "libreoffice26.8-ure", "libreoffice26.8-writer",
    "libreoffice26.8-impress", "libreoffice26.8-en-us", "libreoffice26.8-draw", "libreoffice26.8-math",
]
RECEIPT = "source-build.json"


def require(condition, message):
    if not condition:
        raise SystemExit(message)


def sha(path):
    require(path.is_file() and path.resolve() == path, f"Expected regular file {path}")
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def inputs():
    pin = subprocess.check_output(
        ["git", "rev-parse", "HEAD:" + str(SOURCE.relative_to(ROOT))], cwd=ROOT, text=True).strip()
    require(pin == REVISION, "Shared Office source revision mismatch")
    files = [Path(__file__).resolve(), ENGINE / "CMakeLists.txt", ENGINE / "include/cakeos/present/engine.hpp",
             ENGINE / "src/engine.cpp", ENGINE / "src/semantic.cpp", ENGINE / "src/worker.cpp",
             ENGINE / "WORK-EXCHANGE.md"]
    return {str(file.relative_to(ROOT)): sha(file) for file in files}


def inventory(package):
    result = {}
    for path in sorted(package.rglob("*")):
        require(not path.is_symlink(), f"Unexpected symlink {path}")
        if path.is_dir() or path == package / RECEIPT:
            continue
        require(path.is_file() and path.stat().st_mode & 0o6000 == 0, f"Invalid package entry {path}")
        result[str(path.relative_to(package))] = [sha(path), bool(path.stat().st_mode & 0o111)]
    return result


def unpack(archive, prefix, names, destination):
    pending = set(names)
    destination.mkdir(parents=True)
    with tarfile.open(archive, "r|*") as stream:
        for member in stream:
            leaf = Path(member.name).name
            if member.name != prefix + leaf or leaf not in pending:
                continue
            require(member.isfile(), "Invalid archive member")
            with stream.extractfile(member) as source, (destination / leaf).open("xb") as target:
                shutil.copyfileobj(source, target)
            pending.remove(leaf)
            if not pending:
                return
    raise SystemExit(f"Missing archive members {sorted(pending)}")


def compile_worker(folder, archives, headers):
    source, binary, dependency = (archives / name for name in ARCHIVES)
    for name, digest in ARCHIVES.items():
        require(sha(archives / name) == digest, f"Unverified download {name}")
    includes = folder / "include/LibreOfficeKit"
    if headers:
        includes.mkdir(parents=True)
        for name in HEADERS:
            shutil.copyfile(headers / name, includes / name)
    else:
        unpack(source, "libreoffice-26.8.4.1/include/LibreOfficeKit/", HEADERS, includes)
    require({name: sha(includes / name) for name in HEADERS} == HEADERS, "Incorrect LibreOfficeKit headers")
    deps = folder / "deps"
    subprocess.run(["dpkg-deb", "--extract", dependency, deps], check=True)
    build = folder / "build"
    subprocess.run(["cmake", "-S", ENGINE, "-B", build, "-DCMAKE_BUILD_TYPE=Release",
                    f"-DLIBREOFFICEKIT_INCLUDE_DIR={includes.parent}",
                    f"-Dnlohmann_json_DIR={deps}/usr/share/cmake/nlohmann_json"], check=True)
    subprocess.run(["cmake", "--build", build, "--target", "cakeos-present-worker", "--parallel", "2"], check=True)
    package = folder / "package"
    package.mkdir()
    shutil.copy2(build / "cakeos-present-worker", package / "nine-office")
    shutil.copyfile(deps / "usr/share/doc/nlohmann-json3-dev/copyright", package / "nlohmann-json-LICENSE")
    shutil.copyfile(ENGINE / "WORK-EXCHANGE.md", package / "WORK-EXCHANGE.md")
    debs = [name + "_26.8.4.1-1_amd64.deb" for name in COMPONENTS]
    unpack(binary, "LibreOffice_26.8.4.1_Linux_x86-64_deb/DEBS/", debs, folder / "debs")
    staged = folder / "runtime"
    for deb in debs:
        subprocess.run(["dpkg-deb", "--extract", folder / "debs" / deb, staged], check=True)
    runtime = staged / "opt/libreoffice26.8"
    require("buildid=" + REVISION in (runtime / "program/versionrc").read_text().splitlines(),
            "Office runtime and source mismatch")
    runtime.rename(package / "engine")
    return package


def verify(package, expected):
    record = package / RECEIPT
    sha(record)
    manifest = json.loads(record.read_bytes())
    require(manifest["upstream"] == REVISION and manifest["inputs"] == expected and
            manifest["archives"] == ARCHIVES, "Rebuild the Office worker from the current inputs")
    actual = inventory(package)
    require(actual == manifest["outputs"] and actual["nine-office"][1], "Office worker package differs")
    for name in ["LICENSE", "NOTICE", "program/libmergedlo.so", "program/libuno_sal.so.3", "program/versionrc"]:
        require("engine/" + name in actual, "Missing Office file " + name)
    print(f"Verified LibreOfficeKit {REVISION} and {len(actual)} files.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archives", type=Path)
    parser.add_argument("--headers", type=Path, help="Optional pre-extracted LibreOfficeKit release headers")
    parser.add_argument("--verify", action="store_true")
    parser.add_argument("--stage", type=Path, help="Create a new immutable publish input in a fresh destination")
    args = parser.parse_args()
    os.umask(0o077)
    require(platform.system() == "Linux" and platform.machine() == "x86_64", "Use a Linux x64 host")
    require(OUT.resolve() == OUT, "Office output must stay inside the current checkout")
    contract = inputs()
    package = OUT / hashlib.sha256(json.dumps(contract, sort_keys=True).encode()).hexdigest()
    if args.verify:
        verify(package, contract)
        if args.stage:
            destination = args.stage.absolute()
            require(destination == destination.resolve() and destination.parts[-2:] == ("Tools", "Office"),
                    "Expected a regular Tools/Office directory in the publish output")
            if not destination.exists():
                shutil.copytree(package, destination, symlinks=True)
            require(sha(package / RECEIPT) == sha(destination / RECEIPT), "Published Office receipt differs")
            verify(destination, contract)
        return
    require(not args.stage and args.archives, "Supply --archives or --verify [--stage ...]")
    OUT.mkdir(parents=True, exist_ok=True)
    if package.exists():
        verify(package, contract)
        return
    with tempfile.TemporaryDirectory(prefix="build-", dir=OUT) as scratch:
        staged = compile_worker(Path(scratch), args.archives.absolute(), args.headers)
        require(inputs() == contract, "Office inputs changed during build")
        manifest = dict(upstream=REVISION, archives=ARCHIVES, inputs=contract, outputs=inventory(staged))
        (staged / RECEIPT).write_text(json.dumps(manifest, indent=2, sort_keys=True) + "\n")
        verify(staged, contract)
        staged.rename(package)


if __name__ == "__main__":
    main()
