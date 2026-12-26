#!/usr/bin/env python3
"""Build the isolated Browse runtime package for Ubuntu amd64.

The source is the pinned, already acquired engine inventory. This tool runs
unprivileged, never downloads, installs or activates anything and never packages
the user's Haven install or profile. Qualification binaries stay local.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import stat
import struct
import subprocess
import sys
import tarfile
import tempfile
from dataclasses import dataclass
from pathlib import Path
from typing import Any, NoReturn

PACKAGE_NAME = "9to1-browse"
VERSION = "156.0.8078.47-1+local1"
ARCHITECTURE = "amd64"
TARGET_PREFIX = "/opt/9to1"
BROWSER_BINARY_REL = "engines/chromium/chrome-linux64/chrome"
BROWSER_MANIFEST_REL = "engines/chromium/runtime-manifest.json"
PINNED_BROWSER_MANIFEST_SHA256 = "edc4a0a8f29cc9d57f708bac52e78c0dac6c32b7e8bcf969d2c43dcc07921c13"
PROFILE_TEMPLATE = "9to1-chromium"
PROFILE_INSTALL_REL = "etc/apparmor.d/9to1-chromium"
MAX_FILES = 2200
MAX_TOTAL_BYTES = 1024 ** 3
PROFILE = 'abi <abi/4.0>,\ninclude <tunables/global>\n\nprofile 9to1-chromium /opt/9to1/engines/chromium/chrome-linux64/chrome flags=(unconfined) {\n  userns,\n}\n'


class PackagingError(RuntimeError):
    """A concise, user-facing packaging refusal."""


@dataclass(frozen=True)
class Entry:
    rel: str
    kind: str  # "dir" or "file"
    size: int
    sha256: str
    mode: int  # permission bits only


def fail(message: str) -> NoReturn:
    raise PackagingError(message)


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def join_rel(root: Path, rel: str) -> Path:
    return root.joinpath(*rel.split("/"))


def run_checked(command: list[str], *, input_bytes: bytes | None = None,
                capture: bool = True) -> subprocess.CompletedProcess:
    try:
        result = subprocess.run(command, input=input_bytes, capture_output=capture,
                                text=False, check=False)
    except OSError as error:
        fail(f"Could not run required tool {command[0]}: {error}")
    if result.returncode != 0:
        stderr = (result.stderr or b"").decode("utf-8", "replace").strip()
        stdout = (result.stdout or b"").decode("utf-8", "replace").strip()
        detail = stderr or stdout or f"exit {result.returncode}"
        fail(f"Command failed ({' '.join(command)}): {detail}")
    return result


def find_tool(name: str, extra_paths: tuple[str, ...] = ()) -> str:
    found = shutil.which(name)
    if found:
        return found
    for candidate in extra_paths:
        if os.path.isfile(candidate) and os.access(candidate, os.X_OK):
            return candidate
    fail(f"Required packaging dependency is missing: {name}")
    raise AssertionError("unreachable")


def validate_tools(version: str) -> dict[str, str]:
    dpkg = find_tool("dpkg")
    dpkg_deb = find_tool("dpkg-deb")
    parser = find_tool("apparmor_parser", ("/usr/sbin/apparmor_parser", "/sbin/apparmor_parser"))
    help_result = subprocess.run([dpkg_deb, "--help"], capture_output=True, text=False, check=False)
    help_text = (help_result.stdout or b"").decode("utf-8", "replace") + (help_result.stderr or b"").decode("utf-8", "replace")
    if help_result.returncode != 0 or "--root-owner-group" not in help_text:
        fail("dpkg-deb does not support --root-owner-group; a normal Ubuntu package build tool is required.")
    run_checked([dpkg, "--validate-version", version])
    version_result = subprocess.run([parser, "--version"], capture_output=True, text=False, check=False)
    if version_result.returncode != 0:
        fail("apparmor_parser is not runnable; cannot syntax-check the Chromium userns profile.")
    return {"dpkg": dpkg, "dpkg-deb": dpkg_deb, "apparmor_parser": parser}


def read_regular_text(root: Path, entries: dict[str, Entry], rel: str, limit: int, label: str) -> str:
    entry = entries.get(rel)
    if entry is None or entry.kind != "file":
        fail(f"{label} is missing: {rel}")
    if entry.size > limit:
        fail(f"{label} is too large ({entry.size} bytes): {rel}")
    try:
        raw = join_rel(root, rel).read_bytes()
    except OSError as error:
        fail(f"Cannot read {label} {rel}: {error}")
    try:
        text = raw.decode("utf-8")
    except UnicodeDecodeError as error:
        fail(f"{label} is not valid UTF-8: {rel}: {error}")
    if "\x00" in text:
        fail(f"{label} contains NUL characters: {rel}")
    return text


def read_regular_json(root: Path, entries: dict[str, Entry], rel: str, limit: int, label: str) -> Any:
    text = read_regular_text(root, entries, rel, limit, label)
    try:
        return json.loads(text)
    except json.JSONDecodeError as error:
        fail(f"{label} is not valid JSON ({rel}): {error}")
    raise AssertionError("unreachable")


def scan_tree(root: Path) -> dict[str, Entry]:
    try:
        root_st = root.lstat()
    except OSError as error:
        fail(f"Cannot inspect directory {root}: {error}")
    if stat.S_ISLNK(root_st.st_mode) or not stat.S_ISDIR(root_st.st_mode):
        fail(f"Expected a regular non-symlink directory: {root}")
    entries: dict[str, Entry] = {}
    file_count = 0
    total_bytes = 0

    def scan(directory: Path, rel_dir: str) -> None:
        nonlocal file_count, total_bytes
        try:
            with os.scandir(directory) as iterator:
                items = sorted(iterator, key=lambda item: item.name)
        except OSError as error:
            fail(f"Cannot list directory {directory}: {error}")
        for item in items:
            name = item.name
            if name in ("", ".", "..") or any(ch in name for ch in ("\n", "\r", "\\", "\x00")):
                fail(f"Unsafe path component in payload: {name!r}")
            rel = f"{rel_dir}/{name}" if rel_dir else name
            parts = rel.split("/")
            if any(part in ("", ".", "..") for part in parts):
                fail(f"Unsafe relative path in payload: {rel}")
            if ".git" in parts:
                fail(f"Development marker (.git path) present in payload: {rel}")
            if name == "preview-source-commit.txt":
                fail(f"Development marker present in payload: {rel}")
            try:
                st = item.stat(follow_symlinks=False)
            except OSError as error:
                fail(f"Cannot inspect payload entry {rel}: {error}")
            mode = stat.S_IMODE(st.st_mode)
            if mode & (stat.S_ISUID | stat.S_ISGID | stat.S_ISVTX):
                fail(f"Dangerous special permission mode {oct(mode)} on payload entry: {rel}")
            if stat.S_ISLNK(st.st_mode):
                fail(f"Symbolic link is not allowed in payload: {rel}")
            if stat.S_ISDIR(st.st_mode):
                entries[rel] = Entry(rel, "dir", 0, "", mode)
                scan(Path(item.path), rel)
            elif stat.S_ISREG(st.st_mode):
                if st.st_nlink != 1:
                    fail(f"Hard link is not allowed in payload: {rel}")
                file_count += 1
                if file_count > MAX_FILES:
                    fail("Payload contains too many files.")
                total_bytes += st.st_size
                if st.st_size < 0 or total_bytes > MAX_TOTAL_BYTES:
                    fail("Payload exceeds the safe expanded size limit.")
                digest = sha256_file(Path(item.path))
                entries[rel] = Entry(rel, "file", st.st_size, digest, mode)
            else:
                fail(f"Special file is not allowed in payload: {rel}")

    scan(root, "")
    return entries


def validate_elf_x64(root: Path, entries: dict[str, Entry], rel: str, *, execute_type: bool = False) -> None:
    entry = entries.get(rel)
    if entry is None or entry.kind != "file":
        fail(f"Required ELF binary is missing or not a regular file: {rel}")
    if execute_type and not (entry.mode & 0o111):
        fail(f"Required executable lacks an execute bit in the published payload: {rel}")
    path = join_rel(root, rel)
    try:
        with path.open("rb") as handle:
            header = handle.read(20)
    except OSError as error:
        fail(f"Cannot read ELF header {rel}: {error}")
    if len(header) < 20 or header[:4] != b"\x7fELF" or header[4] != 2 or header[5] != 1:
        fail(f"Not a 64-bit little-endian ELF file: {rel}")
    e_type = struct.unpack_from("<H", header, 16)[0]
    machine = struct.unpack_from("<H", header, 18)[0]
    if machine != 62:
        fail(f"ELF architecture mismatch for {rel}: e_machine={machine}, expected 62 (x86-64).")
    if execute_type and e_type not in (2, 3):
        fail(f"Required executable has unsupported ELF type {e_type}: {rel}")


def validate_browser_bundle(root: Path, entries: dict[str, Entry]) -> None:
    manifest_entry = entries.get(BROWSER_MANIFEST_REL)
    if manifest_entry is None or manifest_entry.kind != "file":
        fail(f"Chromium runtime manifest is missing: {BROWSER_MANIFEST_REL}")
    if manifest_entry.sha256 != PINNED_BROWSER_MANIFEST_SHA256:
        fail("Chromium runtime-manifest.json SHA-256 differs from the pinned local-dev manifest hash.")
    if manifest_entry.size > 4 * 1024 * 1024:
        fail("Chromium runtime manifest is too large.")
    manifest = read_regular_json(root, entries, BROWSER_MANIFEST_REL, 4 * 1024 * 1024,
                                 "Chromium runtime manifest")
    if not isinstance(manifest, dict):
        fail("Chromium runtime manifest must be a JSON object.")
    if manifest.get("schema") != "9to1.chromium-explicit-runtime/v1":
        fail("Chromium runtime manifest schema is not 9to1.chromium-explicit-runtime/v1.")
    if manifest.get("platform") != "linux-x64":
        fail("Chromium runtime manifest platform must be linux-x64.")
    if manifest.get("binary") != "chrome-linux64/chrome":
        fail("Chromium runtime manifest binary must be chrome-linux64/chrome.")
    files = manifest.get("files")
    if not isinstance(files, list) or not (1 <= len(files) <= 2048):
        fail("Chromium runtime manifest files list must contain 1..2048 entries.")
    declared: dict[str, tuple[int, str]] = {}
    for item in files:
        if not isinstance(item, dict):
            fail("Chromium runtime manifest contains a non-object files entry.")
        rel = item.get("path")
        size = item.get("bytes")
        digest = item.get("sha256")
        if not isinstance(rel, str) or not rel.startswith("chrome-linux64/"):
            fail("Chromium manifest path must be under chrome-linux64/.")
        if "\\" in rel or any(part in ("", ".", "..") for part in rel.split("/")):
            fail(f"Chromium manifest has an unsafe path: {rel}")
        if rel in declared:
            fail(f"Chromium manifest duplicates path: {rel}")
        if type(size) is not int or size < 0:
            fail(f"Chromium manifest has invalid byte size for {rel}.")
        if not isinstance(digest, str) or not re.fullmatch(r"[0-9a-fA-F]{64}", digest):
            fail(f"Chromium manifest has invalid SHA-256 for {rel}.")
        entry = entries.get(f"engines/chromium/{rel}")
        if entry is None or entry.kind != "file":
            fail(f"Chromium payload file is missing or not regular: {rel}")
        if entry.size != size:
            fail(f"Chromium payload size differs from manifest: {rel}")
        if entry.sha256 != digest.lower():
            fail(f"Chromium payload SHA-256 differs from manifest: {rel}")
        declared[rel] = (size, digest.lower())
    if "chrome-linux64/chrome" not in declared:
        fail("Chromium manifest must declare chrome-linux64/chrome.")
    if entries[BROWSER_BINARY_REL].mode & 0o111 == 0:
        fail("Chromium binary is not executable in the published payload.")
    validate_elf_x64(root, entries, BROWSER_BINARY_REL, execute_type=True)

    expected_files = {"engines/chromium/runtime-manifest.json"}
    expected_files.update(f"engines/chromium/{rel}" for rel in declared)
    expected_dirs = {"engines/chromium"}
    for rel in expected_files:
        parts = rel.split("/")
        for index in range(3, len(parts)):
            expected_dirs.add("/".join(parts[:index]))
    actual_files: set[str] = set()
    actual_dirs: set[str] = set()
    for rel, entry in entries.items():
        if rel == "engines/chromium" or rel.startswith("engines/chromium/"):
            if entry.kind == "file":
                actual_files.add(rel)
            else:
                actual_dirs.add(rel)
    if actual_files != expected_files:
        extra = sorted(actual_files - expected_files)
        missing = sorted(expected_files - actual_files)
        detail = []
        if extra:
            detail.append("extra=" + ", ".join(extra[:8]))
        if missing:
            detail.append("missing=" + ", ".join(missing[:8]))
        fail("Chromium bundle inventory differs from its exact manifest (" + "; ".join(detail) + ").")
    if actual_dirs != expected_dirs:
        extra = sorted(actual_dirs - expected_dirs)
        missing = sorted(expected_dirs - actual_dirs)
        detail = []
        if extra:
            detail.append("extra=" + ", ".join(extra[:8]))
        if missing:
            detail.append("missing=" + ", ".join(missing[:8]))
        fail("Chromium bundle directory inventory differs from its exact manifest (" + "; ".join(detail) + ").")


def write_file(path: Path, text: str, mode: int) -> None:
    path.parent.mkdir(parents=True, exist_ok=True, mode=0o755)
    path.write_text(text, encoding="utf-8")
    os.chmod(path, mode)


def verify_profile_syntax(parser: str, profile_stage: Path) -> None:
    result = subprocess.run([parser, "-Q", "-K", "-T", str(profile_stage)],
                            capture_output=True, text=False, check=False)
    if result.returncode != 0:
        stderr = (result.stderr or b"").decode("utf-8", "replace").strip()
        stdout = (result.stdout or b"").decode("utf-8", "replace").strip()
        fail("AppArmor profile syntax/no-load/no-cache check failed: " + (stderr or stdout or f"exit {result.returncode}"))


def verify_deb_inventory(dpkg_deb: str, deb: Path, stage_entries: dict[str, Entry]) -> None:
    expected_files: dict[str, Entry] = {}
    expected_dirs: set[str] = set()
    for rel, entry in stage_entries.items():
        if rel == "DEBIAN" or rel.startswith("DEBIAN/"):
            continue
        if entry.kind == "file":
            expected_files[rel] = entry
        else:
            expected_dirs.add(rel)
    process = subprocess.Popen([dpkg_deb, "--fsys-tarfile", str(deb)], stdout=subprocess.PIPE,
                               stderr=subprocess.PIPE)
    seen_files: set[str] = set()
    seen_dirs: set[str] = set()
    try:
        assert process.stdout is not None
        with tarfile.open(fileobj=process.stdout, mode="r|") as archive:
            for member in archive:
                name = member.name
                if name.startswith("./"):
                    name = name[2:]
                name = name.rstrip("/")
                if name in ("", "."):
                    continue
                if name.startswith("/") or any(part in ("", ".", "..") for part in name.split("/")):
                    fail(f"Built package contains unsafe path: {member.name}")
                mode = member.mode & 0o7777
                if mode & (stat.S_ISUID | stat.S_ISGID | stat.S_ISVTX):
                    fail(f"Built package contains special permission bits: {name} ({oct(mode)})")
                if member.uid != 0 or member.gid != 0:
                    fail(f"Built package member is not root-owned: {name} ({member.uid}:{member.gid})")
                if member.isdir():
                    if name in seen_dirs:
                        fail(f"Built package repeats directory: {name}")
                    if mode != 0o755:
                        fail(f"Built package directory mode is not 0755: {name} ({oct(mode)})")
                    seen_dirs.add(name)
                    if name not in expected_dirs:
                        fail(f"Built package contains unexpected directory: {name}")
                elif member.isfile():
                    if name in seen_files:
                        fail(f"Built package repeats file: {name}")
                    if name not in expected_files:
                        fail(f"Built package contains unexpected file: {name}")
                    expected = expected_files[name]
                    if mode != expected.mode:
                        fail(f"Built package mode differs for {name}: {oct(mode)} != {oct(expected.mode)}")
                    if member.size != expected.size:
                        fail(f"Built package size differs for {name}: {member.size} != {expected.size}")
                    extracted = archive.extractfile(member)
                    if extracted is None:
                        fail(f"Cannot read built package file: {name}")
                    digest = hashlib.sha256()
                    for chunk in iter(lambda: extracted.read(1024 * 1024), b""):
                        digest.update(chunk)
                    if digest.hexdigest() != expected.sha256:
                        fail(f"Built package SHA-256 differs for {name}.")
                    seen_files.add(name)
                else:
                    fail(f"Built package contains a link or special member: {name}")
    except (tarfile.TarError, OSError) as error:
        fail(f"Cannot verify built package inventory: {error}")
    finally:
        if process.stdout is not None:
            process.stdout.close()
        stderr = process.stderr.read() if process.stderr is not None else b""
        if process.stderr is not None:
            process.stderr.close()
        returncode = process.wait()
    if returncode != 0:
        fail("dpkg-deb --fsys-tarfile failed: " + (stderr or b"").decode("utf-8", "replace").strip())
    missing_files = sorted(set(expected_files) - seen_files)
    missing_dirs = sorted(expected_dirs - seen_dirs)
    if missing_files or missing_dirs:
        detail = []
        if missing_files:
            detail.append("missing files=" + ", ".join(missing_files[:8]))
        if missing_dirs:
            detail.append("missing dirs=" + ", ".join(missing_dirs[:8]))
        fail("Built package inventory is incomplete (" + "; ".join(detail) + ").")
    for rel in expected_files:
        if rel == PROFILE_INSTALL_REL and expected_files[rel].mode != 0o644:
            fail("Installed AppArmor profile is not mode 0644.")
    for rel in expected_dirs:
        if rel == "opt/9to1" and expected_files and any(
                entry.mode & 0o022 for entry in expected_files.values()
                if entry.rel.startswith("opt/9to1/")):
            fail("Installed payload path is group/world writable.")


def build_package(runtime: Path, output: Path) -> None:
    if os.getuid() == 0:
        fail("Build the package as a normal user.")
    if runtime.is_symlink() or output.is_symlink() or output.exists():
        fail("Use the original directory and a fresh output file.")
    runtime = runtime.resolve(strict=True)
    if not runtime.is_dir() or output.suffix != ".deb" or runtime in output.resolve().parents:
        fail("Choose a .deb output path outside the browser inventory.")
    tools = validate_tools(VERSION)
    templates = Path(__file__).resolve().parent / "packaging" / "ubuntu"
    source = scan_tree(runtime)
    manifest = source.get("runtime-manifest.json")
    if not manifest or manifest.sha256 != PINNED_BROWSER_MANIFEST_SHA256:
        fail("Only the pinned Chromium release can be packaged.")
    with tempfile.TemporaryDirectory(prefix="browse-build-", dir=output.parent) as tmp:
        stage = Path(tmp) / "root"
        dest = stage / TARGET_PREFIX.lstrip("/")
        engine = dest / "engines/chromium"
        engine.mkdir(parents=True)
        for rel, item in source.items():
            target = join_rel(engine, rel)
            if item.kind == "dir":
                # The source archive includes an empty extensions/ directory.
                # Materialise only parent directories of actual inventoried files.
                continue
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(join_rel(runtime, rel), target)
            os.chmod(target, 0o755 if rel in ("chrome-linux64/chrome", "chrome-linux64/chrome_crashpad_handler") else 0o644)
        validate_browser_bundle(dest, scan_tree(dest))
        profile = (templates / PROFILE_TEMPLATE).read_text(encoding="utf-8")
        if profile != PROFILE:
            fail("The AppArmor rule must match the one approved executable.")
        write_file(stage / PROFILE_INSTALL_REL, profile, 0o644)
        verify_profile_syntax(tools["apparmor_parser"], stage / PROFILE_INSTALL_REL)
        checks = "".join(f"{item.sha256}  {item.rel}\n" for item in scan_tree(stage).values() if item.kind == "file")
        write_file(stage / "usr/share/9to1-browse/SHA256SUMS", checks, 0o644)
        write_file(stage / "DEBIAN/control", f"""Package: {PACKAGE_NAME}
Version: {VERSION}
Architecture: {ARCHITECTURE}
Section: web
Priority: optional
Maintainer: 9to1 Development <local-dev@9to1.invalid>
Installed-Size: {sum(row.size for row in source.values()) // 1024 + 64}
Depends: apparmor (>= 4.0.0~), libasound2t64 | libasound2, libatk-bridge2.0-0t64 | libatk-bridge2.0-0, libatk1.0-0t64 | libatk1.0-0, libatspi2.0-0t64 | libatspi2.0-0, libc6, libcairo2, libcups2t64 | libcups2, libdbus-1-3, libdrm2, libexpat1, libgbm1, libglib2.0-0t64 | libglib2.0-0, libnspr4, libnss3, libpango-1.0-0, libx11-6, libxcb1, libxcomposite1, libxdamage1, libxext6, libxfixes3, libxkbcommon0, libxrandr2
Description: 9to1 Browse - sandboxed Chromium runtime for Haven
 Installs one verified browser runtime for all local accounts and enables
 user namespaces for that exact executable. No default browser changes.
 Local qualification only. Do not redistribute the development binary.
""", 0o644)
        for name in ("preinst", "postinst", "prerm"):
            write_file(stage / "DEBIAN" / name, (templates / name).read_text(encoding="utf-8"), 0o755)
            run_checked(["/bin/sh", "-n", str(stage / "DEBIAN" / name)])
        for directory in [stage, *stage.rglob("*")]:
            if directory.is_dir():
                os.chmod(directory, 0o755)
        entries = scan_tree(stage)
        deb = Path(tmp) / "checked.deb"
        dpkg_deb = tools["dpkg-deb"]
        run_checked([dpkg_deb, "--build", "--root-owner-group", "-Zzstd", "-z4", str(stage), str(deb)])
        verify_deb_inventory(dpkg_deb, deb, entries)
        control = Path(tmp) / "control"
        run_checked([dpkg_deb, "--control", str(deb), str(control)])
        if scan_tree(control) != scan_tree(stage / "DEBIAN"):
            fail("The packaged installation instructions changed.")
        os.chmod(deb, 0o400)
        os.link(deb, output)
        print(f"Verified {PACKAGE_NAME} {VERSION}, SHA-256 {sha256_file(output)}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    try:
        build_package(args.runtime, args.output)
    except (PackagingError, OSError) as error:
        sys.exit(f"9to1 Browse packaging failed: {error}")
