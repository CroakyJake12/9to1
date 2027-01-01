#!/usr/bin/env python3
"""Authoritative ARM64/x64 platform package and donor runtime inventory gate for 9to1 Haven.

Distinguishes a plain `dotnet publish` archive from an acceptance-ready platform package.
Verifies real ELF headers (e_machine == 183 for linux-arm64, 62 for linux-x64), checks required
platform core binaries and app donor runtimes, and refuses release acceptance if any required
architecture artifact is missing or wrong-architecture.

Read-only with respect to `.github/scripts/native16-arm64/verify-arm64-publish.READONLY.py` and
isolated from updater services (owned by rolling-update) and Games/Build lanes (Ember 01-06).
"""

from __future__ import annotations

import argparse
import json
import struct
import sys
from dataclasses import asdict, dataclass
from pathlib import Path
from typing import Dict, List, Optional, Tuple

ELF_MAGIC = b"\x7fELF"
ELF_MACHINE_BY_RID = {
    "linux-arm64": (183, "AArch64"),
    "linux-x64": (62, "x86-64"),
}
ELF_MACHINE_NAMES = {
    40: "ARM (32-bit)",
    62: "x86-64",
    183: "AArch64",
}


@dataclass(frozen=True)
class ArtifactCheck:
    name: str
    category: str  # core_platform | donor_runtime
    route_owner: str
    required_for_release: bool
    status: str  # ok | missing | wrong_architecture | non_elf | directory_missing
    matched_paths: List[str]
    detected_machine: Optional[str]
    remediation: str


def read_elf_machine(path: Path) -> Optional[Tuple[int, str]]:
    """Return (e_machine, human_name) for a 64/32-bit little-endian ELF file, or None if not ELF."""
    try:
        with path.open("rb") as fh:
            hdr = fh.read(20)
    except OSError:
        return None
    if len(hdr) < 20 or hdr[:4] != ELF_MAGIC:
        return None
    endian = "<" if hdr[5] == 1 else ">"
    machine = struct.unpack(f"{endian}H", hdr[18:20])[0]
    return machine, ELF_MACHINE_NAMES.get(machine, f"ELF-{machine}")


# RID directories whose native assets belong to a different target than linux-arm64/linux-x64.
# NuGet runtime selection is per-RID, so assets under a foreign RID directory are never
# loaded by the target app; pruning them cannot break the target runtime, while leaving
# them makes a staged package fail the foreign-ELF gate (e.g. Whisper.net bundles
# runtimes/linux-arm + linux-x64 + noavx assets into every publish).
FOREIGN_RUNTIME_RIDS = {
    "linux-arm64": {"linux-arm", "linux-x64", "linux-musl-x64", "linux-musl-arm64", "osx-x64", "osx-arm64", "win-x64", "win-arm64", "win-x86"},
    "linux-x64": {"linux-arm", "linux-arm64", "linux-musl-x64", "linux-musl-arm64", "osx-x64", "osx-arm64", "win-x64", "win-arm64", "win-x86"},
}


def prune_foreign_runtimes(package_dir: Path, target_rid: str = "linux-arm64") -> List[str]:
    """Remove ELF files under `runtimes/<foreign-rid>/` directories anywhere in the package.

    Only files inside a `runtimes/<rid>` segment that does not belong to the target are
    removed; target-RID assets and all non-runtime files are untouched. Returns the
    package-relative paths removed (sorted).
    """
    if target_rid not in ELF_MACHINE_BY_RID:
        raise ValueError(f"Unsupported target RID '{target_rid}'. Supported: {sorted(ELF_MACHINE_BY_RID)}")
    foreign_rids = FOREIGN_RUNTIME_RIDS[target_rid]
    removed: List[str] = []
    for candidate in sorted(package_dir.rglob("*")):
        if not candidate.is_file():
            continue
        parts = candidate.relative_to(package_dir).parts
        if len(parts) < 3 or "runtimes" not in parts:
            continue
        idx = parts.index("runtimes")
        # Layouts: runtimes/<rid>/... and runtimes/noavx/<rid>/...
        if not any(segment in foreign_rids for segment in parts[idx + 1: idx + 3]):
            continue
        if read_elf_machine(candidate) is None:
            continue
        candidate.unlink()
        removed.append(str(candidate.relative_to(package_dir)))
    return sorted(removed)


def _find_exact_filenames(root: Path, filename: str) -> List[Path]:
    return sorted(p for p in root.rglob(filename) if p.is_file())


def _check_elf_artifact(
    root: Path,
    name: str,
    category: str,
    route_owner: str,
    required_for_release: bool,
    expected_machine: int,
    expected_arch_name: str,
    remediation: str,
) -> ArtifactCheck:
    matches = _find_exact_filenames(root, name)
    if not matches:
        return ArtifactCheck(
            name=name,
            category=category,
            route_owner=route_owner,
            required_for_release=required_for_release,
            status="missing",
            matched_paths=[],
            detected_machine=None,
            remediation=remediation,
        )

    rel_paths = [str(p.relative_to(root)) for p in matches]
    machines = [read_elf_machine(p) for p in matches]
    valid = [m for m in machines if m is not None and m[0] == expected_machine]
    foreign = [m for m in machines if m is not None and m[0] != expected_machine]
    if valid and not foreign:
        return ArtifactCheck(
            name=name,
            category=category,
            route_owner=route_owner,
            required_for_release=required_for_release,
            status="ok",
            matched_paths=rel_paths,
            detected_machine=expected_arch_name,
            remediation="",
        )

    non_none = [m for m in machines if m is not None]
    if non_none:
        detected = ", ".join(sorted({m[1] for m in non_none}))
        return ArtifactCheck(
            name=name,
            category=category,
            route_owner=route_owner,
            required_for_release=required_for_release,
            status="wrong_architecture",
            matched_paths=rel_paths,
            detected_machine=detected,
            remediation=f"Found {detected} instead of {expected_arch_name}. {remediation}",
        )

    return ArtifactCheck(
        name=name,
        category=category,
        route_owner=route_owner,
        required_for_release=required_for_release,
        status="non_elf",
        matched_paths=rel_paths,
        detected_machine="non-ELF",
        remediation=remediation,
    )


def _check_engine_dir(
    root: Path,
    name: str,
    subpath: str,
    route_owner: str,
    required_for_release: bool,
    expected_machine: int,
    expected_arch_name: str,
    remediation: str,
) -> ArtifactCheck:
    target = root / subpath
    if not target.exists() or not target.is_dir():
        return ArtifactCheck(
            name=name,
            category="donor_runtime",
            route_owner=route_owner,
            required_for_release=required_for_release,
            status="directory_missing",
            matched_paths=[],
            detected_machine=None,
            remediation=remediation,
        )

    elf_hits: List[Tuple[str, int, str]] = []
    for f in sorted(target.rglob("*")):
        if not f.is_file():
            continue
        m = read_elf_machine(f)
        if m is not None:
            elf_hits.append((str(f.relative_to(root)), m[0], m[1]))

    if not elf_hits:
        return ArtifactCheck(
            name=name,
            category="donor_runtime",
            route_owner=route_owner,
            required_for_release=required_for_release,
            status="missing",
            matched_paths=[],
            detected_machine=None,
            remediation=remediation,
        )

    wrong = [h for h in elf_hits if h[1] != expected_machine]
    if wrong:
        detected = ", ".join(sorted({h[2] for h in wrong}))
        return ArtifactCheck(
            name=name,
            category="donor_runtime",
            route_owner=route_owner,
            required_for_release=required_for_release,
            status="wrong_architecture",
            matched_paths=[h[0] for h in wrong[:10]],
            detected_machine=detected,
            remediation=f"Engine directory contains {detected} binaries instead of {expected_arch_name}. {remediation}",
        )

    return ArtifactCheck(
        name=name,
        category="donor_runtime",
        route_owner=route_owner,
        required_for_release=required_for_release,
        status="ok",
        matched_paths=[h[0] for h in elf_hits[:10]],
        detected_machine=expected_arch_name,
        remediation="",
    )


def _check_bundled_chromium(root: Path, target_rid: str) -> ArtifactCheck:
    """Verify the packaged linux-x64 Chromium bundle at engines/chromium/.

    Mirrors ExplicitChromiumRuntime: exact schema/platform/binary, every declared
    file present as a regular non-symlink file with matching size+sha256, no
    unlisted files under chrome-linux64/, binary is an x86-64 ELF and executable.
    Required for linux-x64 release acceptance; optional (and not expected) for
    linux-arm64, whose browser stage lives outside the package.
    """
    import hashlib
    import json as _json
    import os as _os

    name = "engines/chromium"
    required = target_rid == "linux-x64"
    remediation = (
        "Stage the verified pinned linux-x64 Chromium runtime under engines/chromium/ "
        "via publish-haven-linux.sh (HAVEN_CHROMIUM_RUNTIME_DIR + HAVEN_REQUIRE_CHROMIUM=1)."
    )
    engine_dir = root / "engines" / "chromium"
    if not engine_dir.is_dir() or engine_dir.is_symlink():
        return ArtifactCheck(name, "donor_runtime", "Browse / Chromium engine", required,
                             "directory_missing", [], None, remediation)
    manifest_path = engine_dir / "runtime-manifest.json"
    if not manifest_path.is_file() or manifest_path.is_symlink():
        return ArtifactCheck(name, "donor_runtime", "Browse / Chromium engine", required,
                             "missing", [], None, remediation)
    try:
        manifest = _json.loads(manifest_path.read_text(encoding="utf-8"))
        if manifest.get("schema") != "9to1.chromium-explicit-runtime/v1":
            raise ValueError("unexpected manifest schema")
        if manifest.get("platform") != "linux-x64" or manifest.get("binary") != "chrome-linux64/chrome":
            raise ValueError("manifest platform/binary mismatch")
        files = manifest.get("files")
        if not isinstance(files, list) or not files or len(files) > 2048:
            raise ValueError("manifest files list invalid")
        declared = set()
        for entry in files:
            rel = entry.get("path", "")
            if not rel.startswith("chrome-linux64/") or "\\" in rel or rel in declared:
                raise ValueError(f"unsafe or duplicate manifest path {rel!r}")
            declared.add(rel)
            full = engine_dir / rel
            if full.is_symlink() or not full.is_file():
                raise ValueError(f"payload missing or linked: {rel}")
            if full.stat().st_size != entry.get("bytes"):
                raise ValueError(f"payload size mismatch: {rel}")
            digest = hashlib.sha256(full.read_bytes()).hexdigest()
            if digest.lower() != str(entry.get("sha256", "")).lower():
                raise ValueError(f"payload sha256 mismatch: {rel}")
        if "chrome-linux64/chrome" not in declared:
            raise ValueError("manifest does not declare the browser binary")
        # A bundle with no sandbox helper can only start where unprivileged user
        # namespaces are permitted; on Ubuntu 24.04+ (apparmor_restrict_
        # unprivileged_userns=1) it aborts with "No usable sandbox!". Ship the
        # vendor chrome-sandbox (root-owned 4755 from the root packager, as in
        # the ARM pipeline) instead of weakening the sandbox with --no-sandbox.
        if "chrome-linux64/chrome-sandbox" not in declared:
            raise ValueError(
                "manifest does not declare chrome-sandbox; a helper-less bundle "
                "cannot start sandboxed where unprivileged user namespaces are "
                "restricted (Ubuntu 24.04+)")
        bin_root = engine_dir / "chrome-linux64"
        for candidate in bin_root.rglob("*"):
            if candidate.is_symlink():
                raise ValueError("payload contains a symlink")
            if candidate.is_file():
                rel = str(candidate.relative_to(engine_dir)).replace(_os.sep, "/")
                if rel not in declared:
                    raise ValueError(f"unlisted payload file: {rel}")
        binary = engine_dir / "chrome-linux64" / "chrome"
        machine = read_elf_machine(binary)
        if machine is None:
            return ArtifactCheck(name, "donor_runtime", "Browse / Chromium engine", required,
                                 "non_elf", ["engines/chromium/chrome-linux64/chrome"], "non-ELF", remediation)
        if machine[0] != 62:
            return ArtifactCheck(name, "donor_runtime", "Browse / Chromium engine", required,
                                 "wrong_architecture", ["engines/chromium/chrome-linux64/chrome"], machine[1], remediation)
        if not binary.stat().st_mode & 0o100:
            raise ValueError("browser binary is not executable")
    except (ValueError, OSError, KeyError) as exc:
        return ArtifactCheck(name, "donor_runtime", "Browse / Chromium engine", required,
                             "missing", [], None, f"Bundled Chromium verification failed: {exc}. {remediation}")
    return ArtifactCheck(name, "donor_runtime", "Browse / Chromium engine", required,
                         "ok", ["engines/chromium/chrome-linux64/chrome", "engines/chromium/runtime-manifest.json"],
                         "x86-64", "")


def _check_games_editor(package_dir: Path, target_rid: str) -> ArtifactCheck:
    """A client may author projects offline. Editor code is never included in the package."""
    manifest = package_dir / "9to1-package-manifest.json"
    status = "missing"
    remediation = "Publish with the UE6 external editor contract."
    try:
        if manifest.is_symlink() or not manifest.is_file() or manifest.stat().st_size > 65536:
            raise ValueError()
        data = json.loads(manifest.read_text(encoding="utf-8"))
        if (not isinstance(data, dict) or type(data.get("schema")) is not int or data["schema"] != 1 or
                data.get("runtime_identifier") != target_rid or data.get("games_engine") is not None or
                data.get("games") != {"engine": "UE6", "provisioning": "external"}):
            raise ValueError()
        engines = package_dir / "engines"
        if engines.is_symlink() or (engines.exists() and any(item.name not in {"browser", "chromium"}
                                                           for item in engines.iterdir())):
            raise ValueError()
    except (ValueError, OSError):
        if manifest.exists() or manifest.is_symlink():
            status = "invalid"
    else:
        status, remediation = "ok", ""
    return ArtifactCheck("games-editor", "donor_runtime", "9to1://games", True, status,
                         [manifest.name] if status == "ok" else [], None, remediation)


def audit_package(package_dir: Path, target_rid: str = "linux-arm64") -> Dict[str, object]:
    if target_rid not in ELF_MACHINE_BY_RID:
        raise ValueError(f"Unsupported target RID '{target_rid}'. Supported: {sorted(ELF_MACHINE_BY_RID)}")
    expected_machine, expected_arch = ELF_MACHINE_BY_RID[target_rid]

    if not package_dir.exists() or not package_dir.is_dir():
        raise FileNotFoundError(f"Package directory does not exist: {package_dir}")

    # Scan all ELFs to detect stray wrong-architecture binaries bundled into the archive
    elf_summary: Dict[str, List[str]] = {"target": [], "foreign": []}
    total_files = 0
    for f in sorted(package_dir.rglob("*")):
        if not f.is_file():
            continue
        total_files += 1
        m = read_elf_machine(f)
        if m is None:
            continue
        rel = str(f.relative_to(package_dir))
        if m[0] == expected_machine:
            elf_summary["target"].append(rel)
        else:
            elf_summary["foreign"].append(f"{rel} ({m[1]})")

    checks: List[ArtifactCheck] = [
        _check_elf_artifact(
            package_dir,
            "Haven",
            "core_platform",
            "Haven Shell / Home / New Tab",
            True,
            expected_machine,
            expected_arch,
            f"Publish Haven.Desktop for {target_rid}.",
        ),
        _check_elf_artifact(
            package_dir,
            "home-root-launcher",
            "core_platform",
            "Haven Root Launcher / Platform Packaging",
            True,
            expected_machine,
            expected_arch,
            f"Build native {expected_arch} home-root-launcher via .github/scripts/native16-arm64/build-native-arm64.py (cmake).",
        ),
        _check_elf_artifact(
            package_dir,
            "libSkiaSharp.so",
            "core_platform",
            "CUI / Avalonia Skia Rendering",
            True,
            expected_machine,
            expected_arch,
            f"Bundle {target_rid} SkiaSharp native runtime.",
        ),
        _check_elf_artifact(
            package_dir,
            "libHarfBuzzSharp.so",
            "core_platform",
            "CUI / Typography Shaping",
            True,
            expected_machine,
            expected_arch,
            f"Bundle {target_rid} HarfBuzzSharp native runtime.",
        ),
        _check_elf_artifact(
            package_dir,
            "libe_sqlite3.so",
            "core_platform",
            "Home / Files / Write / Present Local Storage",
            True,
            expected_machine,
            expected_arch,
            f"Bundle {target_rid} SQLite native runtime.",
        ),
        _check_elf_artifact(
            package_dir,
            "libonnxruntime.so",
            "core_platform",
            "Local On-Device Inference / Voice",
            True,
            expected_machine,
            expected_arch,
            f"Bundle {target_rid} ONNX Runtime native library.",
        ),
        _check_elf_artifact(
            package_dir,
            "libcakeos_canvas_rnote_poc.so",
            "donor_runtime",
            "9to1://canvas (and shared ink in Present/Write)",
            True,
            expected_machine,
            expected_arch,
            f"Build native {expected_arch} libcakeos_canvas_rnote_poc.so on native {expected_arch} via '9to1 Workspace/shared/eng/build-canvas-engine-linux.py'.",
        ),
        _check_games_editor(package_dir, target_rid),
        _check_bundled_chromium(package_dir, target_rid),
        _check_engine_dir(
            package_dir,
            "engines/browser",
            "engines/browser",
            "Browse / Web Engine",
            False,
            expected_machine,
            expected_arch,
            f"Bundle native {expected_arch} browser engine sidecar under engines/browser/ for full web browsing.",
        ),
        _check_engine_dir(
            package_dir,
            "engines/libreoffice",
            "engines/libreoffice",
            "9to1://present & 9to1://write (optional LibreOfficeKit donor)",
            False,
            expected_machine,
            expected_arch,
            f"Bundle or verify system {expected_arch} LibreOffice donor runtime for office format conversion (local native editor works independently).",
        ),
    ]

    required_failures = [c for c in checks if c.required_for_release and c.status != "ok"]
    plain_desktop_publish = (
        any(c.name == "Haven" and c.status == "ok" for c in checks)
        and any(c.name == "home-root-launcher" and c.status != "ok" for c in checks)
        and any(c.name == "libcakeos_canvas_rnote_poc.so" and c.status != "ok" for c in checks)
    )
    foreign_elf_present = len(elf_summary["foreign"]) > 0
    release_accepted = len(required_failures) == 0 and not foreign_elf_present

    return {
        "schema": "9to1.platform-package-inventory/v1",
        "packageDir": str(package_dir),
        "targetRid": target_rid,
        "expectedArchitecture": expected_arch,
        "totalFiles": total_files,
        "targetElfCount": len(elf_summary["target"]),
        "foreignElfCount": len(elf_summary["foreign"]),
        "foreignElfs": elf_summary["foreign"],
        "plainDesktopPublishDetected": plain_desktop_publish,
        "foreignElfPresent": foreign_elf_present,
        "releaseAccepted": release_accepted,
        "verdict": "RELEASE_ACCEPTED"
        if release_accepted
        else (
            "REJECTED_PLAIN_DESKTOP_PUBLISH_MISSING_PLATFORM_AND_DONOR_ARTIFACTS"
            if plain_desktop_publish
            else (
                "REJECTED_FOREIGN_ARCHITECTURE_ELFS_PRESENT"
                if foreign_elf_present
                else "REJECTED_MISSING_OR_WRONG_ARCH_ARTIFACTS"
            )
        ),
        "requiredFailureCount": len(required_failures),
        "checks": [asdict(c) for c in checks],
    }


def render_markdown(report: Dict[str, object]) -> str:
    lines = [
        f"# 9to1 Platform Package Inventory ({report['targetRid']})",
        f"- **Package**: `{report['packageDir']}` ({report['totalFiles']} files)",
        f"- **Verdict**: `{report['verdict']}` (`releaseAccepted={report['releaseAccepted']}`)",
        f"- **ELF Summary**: `{report['targetElfCount']}` `{report['expectedArchitecture']}` ELFs; `{report['foreignElfCount']}` foreign-arch ELFs",
        "",
        "| Artifact | Category | Route / Owner | Required | Status | Detected Arch | Remediation |",
        "| :--- | :--- | :--- | :---: | :--- | :--- | :--- |",
    ]
    for c in report["checks"]:  # type: ignore[index]
        req = "Yes" if c["required_for_release"] else "Optional"
        det = c["detected_machine"] or "—"
        rem = c["remediation"] or "—"
        lines.append(
            f"| `{c['name']}` | `{c['category']}` | {c['route_owner']} | {req} | `{c['status']}` | {det} | {rem} |"
        )
    if report["foreignElfs"]:
        lines.append("")
        lines.append("## Foreign-Architecture ELFs Present in Archive")
        for fe in report["foreignElfs"]:  # type: ignore[index]
            lines.append(f"- `{fe}`")
    return "\n".join(lines) + "\n"


def main(argv: Optional[List[str]] = None) -> int:
    parser = argparse.ArgumentParser(description="Audit a staged 9to1 platform package for architecture & donor runtime completeness.")
    parser.add_argument("package_dir", type=Path, help="Staged publish/package directory to audit.")
    parser.add_argument("--rid", default="linux-arm64", choices=sorted(ELF_MACHINE_BY_RID), help="Target runtime identifier.")
    parser.add_argument("--format", default="markdown", choices=["json", "markdown"], help="Output format.")
    parser.add_argument("--require-accepted", action="store_true", help="Exit non-zero if releaseAccepted is false.")
    parser.add_argument("--prune-foreign", action="store_true", help="Delete foreign-RID runtime ELFs (runtimes/<foreign-rid>/...) before auditing.")
    args = parser.parse_args(argv)

    if args.prune_foreign:
        removed = prune_foreign_runtimes(args.package_dir, args.rid)
        print(f"Pruned {len(removed)} foreign-RID runtime ELF(s):", file=sys.stderr)
        for rel in removed:
            print(f"  {rel}", file=sys.stderr)
    report = audit_package(args.package_dir, args.rid)
    if args.format == "json":
        print(json.dumps(report, indent=2))
    else:
        print(render_markdown(report))

    if args.require_accepted and not report["releaseAccepted"]:
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main())
