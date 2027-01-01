#!/usr/bin/env python3
"""Turn a completed publish-haven-linux.sh directory into a local Haven .deb."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import stat
import struct
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
ASSETS = ROOT / "9to1 Workspace/shared/src/Haven.Desktop/Assets"
TARGETS = {"linux-x64": ("amd64", 62), "linux-arm64": ("arm64", 183)}
RUNTIME_LIBS = ("libcoreclr.so", "libhostfxr.so", "libhostpolicy.so")
NATIVE_DEPENDS = (
    "libc6, libgcc-s1, libstdc++6, zlib1g, libssl3t64 | libssl3, "
    "libicu78 | libicu76 | libicu74 | libicu72 | libicu70, libfontconfig1, libfreetype6, "
    "libx11-6, libxext6, libxrandr2, libxi6, libxcursor1, libice6, libsm6, libgl1, libegl1, "
    "libdbus-1-3, libgomp1, libasound2t64 | libasound2, libglib2.0-0t64 | libglib2.0-0, "
    "libcairo2, libxml2, libpango-1.0-0, libpangocairo-1.0-0, librsvg2-2, libharfbuzz0b"
)
# Linux x64 adds LibreOfficeKit and the two codec ABIs required by
# 9to1 Workspace/Create/Media/build_linux.py for FFmpeg and FFprobe.
X64_DEPENDS = (
    "libnss3, libnspr4, libcups2t64 | libcups2, libavahi-client3, libavahi-common3, "
    "libgssapi-krb5-2, libx11-xcb1, libxinerama1, libxrender1, libmp3lame0, libvpx9"
)


def require(condition, message):
    if not condition:
        raise ValueError(message)


def copy_publish(source, destination):
    """Materialise regular files only. Never copy links, ownership, ACLs or xattrs."""
    def on_error(error):
        raise error

    for directory, folders, files, fd in os.fwalk(source, onerror=on_error):
        relative = Path(directory).relative_to(source)
        target = destination / relative
        target.mkdir(parents=True, exist_ok=True)
        for name in folders + files:
            entry = relative / name
            require(name.isprintable() and "\\" not in name and name not in {
                ".git", ".env", "preview-source-commit.txt"
            }, f"Unsafe or development file in publish tree: {entry!r}")
            require(entry.parts[0] != "engines", "Package managed engines separately from Haven.")
            info = os.stat(name, dir_fd=fd, follow_symlinks=False)
            require(not info.st_mode & 0o7000, f"Special permission bits on {entry}")
            if stat.S_ISDIR(info.st_mode):
                continue
            require(stat.S_ISREG(info.st_mode), f"Link or special file in publish tree: {entry}")
            # Do not follow a replacement link or block on a replacement FIFO.
            with os.fdopen(os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=fd), "rb") as src:
                require(os.path.samestat(info, os.fstat(src.fileno())), f"Publish input changed: {entry}")
                with (target / name).open("xb") as dst:
                    shutil.copyfileobj(src, dst)
                require(os.fstat(src.fileno()).st_ctime_ns == info.st_ctime_ns, f"Publish input changed: {entry}")
            (target / name).chmod(0o755 if info.st_mode & 0o111 else 0o644)


def check_elf(path, machine):
    with path.open("rb") as stream:
        header = stream.read(64)
    require(len(header) == 64 and header[:6] == b"\x7fELF\x02\x01"
            and struct.unpack_from("<H", header, 16)[0] in (2, 3)
            and struct.unpack_from("<H", header, 18)[0] == machine,
            f"Invalid or wrong-architecture Linux ELF file: {path.name}")


def metadata(path):
    def unique_fields(pairs):
        result = dict(pairs)
        require(len(result) == len(pairs), f"Duplicate metadata field in {path.name}")
        return result

    require(path.stat().st_size <= 16 * 1024 * 1024, f"Oversized metadata: {path.name}")
    value = json.loads(path.read_bytes(), object_pairs_hook=unique_fields)
    require(isinstance(value, dict), f"Invalid metadata: {path.name}")
    return value


def check_native_workers(root):
    # Reuse the producers' pinned source and inventory checks on the private
    # copy, so a missing, stale or partial worker cannot ship.
    scripts = ROOT / "eng/development"
    boards = root / "Tools/Boards"
    builder = runpy.run_path(str(scripts / "build_boards_linux_x64.py"))
    receipt = metadata(boards / "source-build.json")
    require(receipt.get("target") == builder["TARGET"] and receipt.get("upstream") == builder["REVISION"]
            and receipt.get("client") == builder["CLIENT_REVISION"] and receipt.get("inputs") == builder["inputs"]()
            and receipt.get("outputs") == builder["outputs"](boards),
            "Boards files or revision disagree with the pinned worker.")

    office = root / "Tools/Office"
    producer = runpy.run_path(str(scripts / "build_office_linux_x64.py"))
    metadata(office / producer["RECEIPT"])
    producer["verify"](office, producer["inputs"]())
    check_elf(office / "nine-office", TARGETS["linux-x64"][1])
    check_elf(office / "engine/program/libmergedlo.so", TARGETS["linux-x64"][1])


def validate_publish(root):
    manifest = metadata(root / "9to1-package-manifest.json")
    rid = manifest.get("runtime_identifier")
    require(type(manifest.get("schema")) is int and manifest["schema"] == 1 and rid in TARGETS
            and manifest.get("target_framework") == "net10.0"
            and re.fullmatch("[0-9a-f]{40}", manifest.get("source_revision", "")),
            "Expected a schema 1 Haven Linux .NET 10 manifest and a source revision.")
    arch, machine = TARGETS[rid]
    require(manifest.get("browser_engine") is None, "Use the separate Browse package.")
    require(manifest.get("games_engine") is None, "Bundled Games engines are unsupported.")
    if "games" in manifest:
        games = manifest["games"]
        require(isinstance(games, dict) and games.get("engine") == "UE6"
                and games.get("provisioning") == "external", "Games requires external UE6 provisioning.")
    require(manifest.get("apphost") == {"path": "Haven", "elf_machine": machine},
            "Apphost metadata disagrees with the Linux target.")
    host = root / "Haven"
    check_elf(host, machine)
    require(host.stat().st_mode & 0o111 and host.stat().st_size < 16 * 1024 * 1024
            and b"Haven.dll\0" in host.read_bytes(), "Expected an executable apphost bound to Haven.dll.")
    for assembly in ("Haven.dll", "HavenOS.Spaces.dll"):
        require((root / assembly).stat().st_size > 0, f"Missing assembly: {assembly}")
    canvas = root / "libcakeos_canvas_rnote_poc.so"
    check_elf(canvas, machine)
    docs = root / "docs/canvas-native"
    stage = metadata(docs / "native-stage.json")
    require(stage.get("schema") == "9to1.canvas-linux-stage/v1" and stage.get("rid") == rid
            and stage.get("staged_for_head") == manifest["source_revision"]
            and stage.get("library") == {"bytes": canvas.stat().st_size, "sha256": digest(canvas)},
            "Canvas library or revision disagrees with its stage receipt.")
    for role in ("build_receipt", "corresponding_source"):
        record = stage.get(role)
        require(isinstance(record, dict) and type(record.get("bytes")) is int and record["bytes"] > 0
                and re.fullmatch("[0-9a-f]{64}", record.get("sha256", "")),
                f"Missing Canvas identity for {role}.")
    for notice in ("LICENSE-GPL-3.0-or-later.txt", "PROVENANCE.md"):
        require((docs / notice).stat().st_size > 0, f"Empty Canvas notice: {notice}")
    depends = NATIVE_DEPENDS
    if rid == "linux-x64":
        check_native_workers(root)
        depends += ", " + X64_DEPENDS
    else:
        for name in ("Office", "Boards"):
            require(not (root / "Tools" / name).exists(), f"The {name} worker is packaged on x64 only.")
    deps = metadata(root / "Haven.deps.json")
    require(deps["runtimeTarget"]["name"] == f".NETCoreApp,Version=v10.0/{rid}",
            "Dependency target disagrees with the manifest.")
    options = metadata(root / "Haven.runtimeconfig.json")["runtimeOptions"]
    contained = manifest.get("self_contained")
    require(options.get("tfm") == "net10.0" and type(contained) is bool,
            "Expected a .NET 10 runtime declaration.")
    declarations = [name for name in ("framework", "frameworks", "includedFrameworks") if name in options]
    require(len(declarations) == 1 and contained == ("includedFrameworks" in declarations),
            "Runtime configuration and self-contained status disagree.")
    frameworks = options[declarations[0]]
    if declarations == ["framework"]:
        frameworks = [frameworks]
    require(isinstance(frameworks, list) and len(frameworks) == 1
            and frameworks[0]["name"] == "Microsoft.NETCore.App"
            and re.fullmatch(r"10\.0\.[0-9]+", frameworks[0]["version"]),
            "Expected the .NET 10 Microsoft.NETCore.App runtime.")
    if contained:
        for library in RUNTIME_LIBS:
            check_elf(root / library, machine)
        require((root / "System.Private.CoreLib.dll").stat().st_size > 0, "Empty self-contained CoreLib.")
        return arch, depends
    require(not any((root / name).exists() for name in (*RUNTIME_LIBS, "System.Private.CoreLib.dll")),
            "Unexpected private .NET runtime in framework-dependent publish.")
    return arch, f"dotnet-runtime-10.0 (>= {frameworks[0]['version']}), {depends}"


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def stage_package(stage, source, version, epoch):
    runtime = stage / "usr/lib/haven"
    copy_publish(source, runtime)
    arch, depends = validate_publish(runtime)
    launcher = stage / "usr/bin/haven"
    launcher.parent.mkdir()
    launcher.write_text('#!/bin/sh\nexec /usr/lib/haven/Haven "$@"\n')
    launcher.chmod(0o755)
    share = stage / "usr/share"
    applications = share / "applications"
    applications.mkdir(parents=True)
    shutil.copyfile(HERE / "haven.desktop", applications / "haven.desktop")
    for size in (32, 192, 1024):
        directory = share / f"icons/hicolor/{size}x{size}/apps"
        directory.mkdir(parents=True)
        shutil.copyfile(ASSETS / f"haven-{size}.png", directory / "haven.png")
    docs = share / "doc/haven"
    docs.mkdir(parents=True)
    shutil.copyfile(ROOT / "LICENSE", docs / "copyright")
    shutil.copyfile(ROOT / "THIRD_PARTY.md", docs / "THIRD_PARTY.md")
    with (docs / "SHA256SUMS").open("x", encoding="utf-8") as checks:
        for path in sorted(stage.rglob("*")):
            if path.is_file() and path != docs / "SHA256SUMS":
                checks.write(f"{digest(path)}  {path.relative_to(stage)}\n")
    size_kib = sum((p.stat().st_size + 1023) // 1024 if p.is_file() else 1 for p in stage.rglob("*"))
    control = stage / "DEBIAN/control"
    control.parent.mkdir()
    control.write_text(f"""Package: haven
Version: {version}
Architecture: {arch}
Section: utils
Priority: optional
Maintainer: 9to1 Development <local-dev@9to1.invalid>
Installed-Size: {size_kib}
Depends: {depends}
Description: 9to1 Haven desktop workspace
 Open apps, documents and Spaces from Haven.
 Local build for evaluation. Browser runtimes are packaged separately.
""")
    for path in [stage, *stage.rglob("*")]:
        os.utime(path, (epoch, epoch))


def build(source, output, version):
    require(not source.is_symlink() and source.is_dir(), "Use the original publish directory.")
    source = source.resolve(strict=True)
    require(output.suffix == ".deb" and not output.is_symlink() and not output.exists(),
            "Choose a fresh .deb output file.")
    output = output.resolve()
    require(not output.is_relative_to(source), "Choose an output file outside the publish directory.")
    require(re.fullmatch(r"[0-9][a-zA-Z0-9.+:~-]*", version), "Invalid Debian version.")
    subprocess.run(["dpkg", "--validate-version", version], check=True)
    epoch = os.environ.get("SOURCE_DATE_EPOCH", "0")
    require(re.fullmatch("[0-9]{1,10}", epoch), "Invalid SOURCE_DATE_EPOCH.")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent, prefix=".haven-deb-") as tmp:
        stage = Path(tmp) / "root"
        stage_package(stage, source, version, int(epoch))
        package = Path(tmp) / "haven.deb"
        subprocess.run(["dpkg-deb", "--root-owner-group", "--threads-max=1", "-Zzstd", "-z3",
                        "--build", stage, package], check=True,
                       env={**os.environ, "SOURCE_DATE_EPOCH": epoch, "LC_ALL": "C"})
        checksum = digest(package)
        os.link(package, output)  # Fails atomically if another build created the same output.
    print(f"{checksum}  {output}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--publish-dir", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--version", required=True)
    args = parser.parse_args()
    os.umask(0o022)  # TemporaryDirectory keeps staging private even with installable file modes.
    try:
        build(args.publish_dir, args.output, args.version)
    except (OSError, ValueError, KeyError, TypeError, AttributeError, subprocess.CalledProcessError) as error:
        raise SystemExit(f"Haven packaging failed: {error}") from error
