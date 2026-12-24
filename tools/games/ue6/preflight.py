#!/usr/bin/env python3
"""Read-only preflight for a dedicated UE6 build/runtime host.

This tool never downloads, builds, installs, edits or launches Unreal Engine. It
only measures the host and the engine checkout so the Compute / Foundations
worker can decide whether the P0 build (Setup.sh + UBT UnrealEditor) may start.

Stages:
  host          Host capacity, OS tools, checkout revision and dependency size.
  build-ready   host + OneTimeSetupPerformed, bundled Linux SDK and dotnet.
  runtime-ready build-ready + executable UnrealEditor and a usable GPU path.

Exit 0 when every required check passes, 2 otherwise.
"""
from __future__ import annotations

import argparse
import json
import os
import platform
import re
import shutil
import subprocess
import sys
from pathlib import Path

EXPECTED_REVISION = "8c550612d0b46732436a612bab768486ff220838"
DEFAULT_ENGINE = os.environ.get("NINE_TO_ONE_UE6_ROOT", "/home/jacob/Documents/GitHub/9to1-games-unreal")
STAGES = ("host", "build-ready", "runtime-ready")
GIB = 1024 ** 3


def run(argv: list[str], cwd: str | None = None, timeout: int = 10) -> tuple[int, str]:
    try:
        done = subprocess.run(argv, cwd=cwd, text=True, capture_output=True, timeout=timeout)
        return done.returncode, (done.stdout + done.stderr).strip()
    except Exception as error:  # noqa: BLE001 - reported as measured evidence
        return 127, f"{type(error).__name__}: {error}"


def meminfo() -> dict[str, int]:
    values: dict[str, int] = {}
    try:
        for line in Path("/proc/meminfo").read_text().splitlines():
            key, _, rest = line.partition(":")
            parts = rest.split()
            if parts:
                values[key.strip()] = int(parts[0]) * 1024
    except OSError:
        pass
    return values


def dependency_footprint(manifest: Path) -> dict[str, int]:
    """Read the gitdeps manifest without double counting its overlapping rows.

    The manifest has 131,600 <File> rows, 86,952 <Blob> rows (the extracted
    files, Size attribute) and 12,349 <Pack> rows (download archives carrying
    both uncompressed Size and CompressedSize). A naive sum of every ``Size="``
    attribute counts Pack Size and CompressedSize and also Blob Size, which
    overstates the footprint (219.98 GB). The measured values here are:
    blob_bytes (files on disk after sync), pack_bytes (uncompressed packs),
    download_bytes (CompressedSize of the packs) and peak_bytes (blobs plus the
    compressed pack cache while Setup.sh holds both).
    """
    if not manifest.is_file():
        return {"files": 0, "blobs": 0, "packs": 0, "blob_bytes": 0, "pack_bytes": 0,
                "download_bytes": 0, "peak_bytes": 0}
    data = manifest.read_bytes()
    blobs = [int(value) for value in re.findall(rb'<Blob\b[^>]*?\bSize="(\d+)"', data)]
    packs = re.findall(rb'<Pack\b[^>]*?>', data)
    pack_bytes = sum(int(re.search(rb'\bSize="(\d+)"', row).group(1)) for row in packs)
    download_bytes = sum(int(re.search(rb'\bCompressedSize="(\d+)"', row).group(1)) for row in packs)
    blob_bytes = sum(blobs)
    return {
        "files": len(re.findall(rb'<File\b', data)),
        "blobs": len(blobs),
        "packs": len(packs),
        "blob_bytes": blob_bytes,
        "pack_bytes": pack_bytes,
        "download_bytes": download_bytes,
        "peak_bytes": blob_bytes + download_bytes,
    }


def engine_preflight(args: argparse.Namespace) -> tuple[list[dict], dict]:
    checks: list[dict] = []

    def check(name: str, ok: bool, detail: str, required: bool = True, level: str = "FAIL") -> None:
        checks.append({
            "name": name,
            "ok": ok,
            "required": required,
            "detail": detail,
        })
        if not ok and not required:
            checks[-1]["warning"] = True

    engine = Path(args.engine).expanduser().resolve()
    facts: dict = {"engine": str(engine), "stage": args.stage}

    # Host facts.
    try:
        os_release = {}
        for line in Path("/etc/os-release").read_text().splitlines():
            if "=" in line:
                key, value = line.split("=", 1)
                os_release[key] = value.strip().strip('"')
        os_name = os_release.get("PRETTY_NAME", platform.platform())
    except OSError:
        os_name = platform.platform()
    facts["os"] = os_name
    facts["hostname"] = platform.node()
    facts["kernel"] = platform.release()
    facts["machine"] = platform.machine()
    check("os.linux-x64", sys.platform.startswith("linux") and platform.machine() in ("x86_64", "amd64"),
          f"{os_name} ({platform.machine()})")

    cores = os.cpu_count() or 0
    facts["cpu_cores"] = cores
    check("cpu.cores", cores >= args.min_cores, f"{cores} logical CPUs (minimum {args.min_cores})")

    mem = meminfo()
    total_ram = mem.get("MemTotal", 0)
    available_ram = mem.get("MemAvailable", 0)
    swap_total = mem.get("SwapTotal", 0)
    swap_free = mem.get("SwapFree", 0)
    swap_used = max(0, swap_total - swap_free)
    facts["ram_total_gib"] = round(total_ram / GIB, 1)
    facts["ram_available_gib"] = round(available_ram / GIB, 1)
    facts["swap_total_gib"] = round(swap_total / GIB, 1)
    facts["swap_used_gib"] = round(swap_used / GIB, 1)
    check("ram.total", total_ram >= args.min_ram_gb * GIB,
          f"{total_ram / GIB:.1f} GiB total, {available_ram / GIB:.1f} GiB available (minimum {args.min_ram_gb} GiB total)")
    check("ram.available", available_ram >= args.min_available_ram_gb * GIB,
          f"{available_ram / GIB:.1f} GiB available (minimum {args.min_available_ram_gb} GiB)")
    check("swap.total", swap_total >= args.min_swap_gb * GIB,
          f"{swap_total / GIB:.1f} GiB total, {swap_used / GIB:.1f} GiB used (minimum {args.min_swap_gb} GiB)")
    if swap_total > 0:
        share = swap_used / swap_total
        check("swap.usage", share <= 0.5,
              f"{share * 100:.0f}% of swap used; a dedicated host should start with swap largely free",
              required=False, level="WARN")

    # Disk at the engine location (walk up to an existing parent if absent).
    disk_target = engine
    while not disk_target.exists() and disk_target != disk_target.parent:
        disk_target = disk_target.parent
    try:
        stats = os.statvfs(disk_target)
        free_bytes = stats.f_bavail * stats.f_frsize
    except OSError:
        free_bytes = 0
    facts["disk_free_gib"] = round(free_bytes / GIB, 1)

    manifest = engine / "Engine/Build/Commit.gitdeps.xml"
    deps = dependency_footprint(manifest)
    facts["gitdeps_files"] = deps["files"]
    facts["gitdeps_blobs"] = deps["blobs"]
    facts["gitdeps_packs"] = deps["packs"]
    facts["gitdeps_blob_gb"] = round(deps["blob_bytes"] / 1e9, 2)
    facts["gitdeps_blob_gib"] = round(deps["blob_bytes"] / GIB, 1)
    facts["gitdeps_pack_gb"] = round(deps["pack_bytes"] / 1e9, 2)
    facts["gitdeps_download_gb"] = round(deps["download_bytes"] / 1e9, 2)
    facts["gitdeps_peak_gb"] = round(deps["peak_bytes"] / 1e9, 2)
    measured = (
        f"{free_bytes / GIB:.1f} GiB free on {disk_target}; gitdeps {deps['files']} files / {deps['blobs']} blobs "
        f"({deps['blob_bytes'] / 1e9:.2f} GB unpacked, {deps['download_bytes'] / 1e9:.2f} GB compressed packs, "
        f"{deps['peak_bytes'] / 1e9:.2f} GB peak with cache); minimum {args.min_free_gb} GiB free "
        "(dependencies plus build/intermediate/headroom)"
    )
    check("disk.free", free_bytes >= args.min_free_gb * GIB, measured)

    # Basic build tools on the host. Setup.sh installs build-essential via sudo
    # only when missing; a dedicated worker should pre-provision it.
    for tool in ("git", "curl", "make"):
        path = shutil.which(tool)
        check(f"tool.{tool}", path is not None, path or "missing from PATH")

    # GPU / display facts. Real UE6 renderer/PIE acceptance needs a hardware GPU
    # with working drivers; VMware SVGA / llvmpipe can at most smoke-launch.
    facts["display"] = os.environ.get("DISPLAY", "")
    facts["wayland_display"] = os.environ.get("WAYLAND_DISPLAY", "")
    render_nodes = sorted(str(path) for path in Path("/dev/dri").glob("renderD*")) if Path("/dev/dri").is_dir() else []
    facts["render_nodes"] = render_nodes
    vendors: list[str] = []
    for vendor_file in sorted(Path("/sys/class/drm").glob("card*/device/vendor")):
        try:
            vendors.append(vendor_file.read_text().strip())
        except OSError:
            pass
    facts["gpu_vendors"] = vendors
    virtual_gpu = any(vendor.lower() in ("0x15ad", "0x1234") for vendor in vendors) or not vendors
    nvidia = shutil.which("nvidia-smi")
    if nvidia:
        code, output = run([nvidia, "--query-gpu=name,memory.total,driver_version", "--format=csv,noheader"], timeout=8)
        facts["nvidia_smi"] = output[:400] if code == 0 else "unavailable: " + output[:200]
    check("gpu.render-node", bool(render_nodes), ", ".join(render_nodes) or "no /dev/dri/renderD* node")
    check("gpu.hardware", not virtual_gpu,
          f"GPU vendors {vendors or ['none']}; a physical GPU with working drivers is required for renderer/PIE acceptance",
          required=not args.allow_virtual_gpu, level="WARN" if args.allow_virtual_gpu else "FAIL")
    vulkan = shutil.which("vulkaninfo")
    icd_dirs = [Path("/usr/share/vulkan/icd.d"), Path("/etc/vulkan/icd.d")]
    icds = sorted(str(path) for directory in icd_dirs if directory.is_dir() for path in directory.glob("*.json"))
    facts["vulkaninfo"] = vulkan or ""
    facts["vulkan_icds"] = len(icds)
    check("gpu.vulkan-tools", vulkan is not None,
          (vulkan or "vulkaninfo missing") + f"; {len(icds)} Vulkan ICD manifest(s)",
          required=False, level="WARN")

    # Engine checkout facts.
    check("engine.dir", engine.is_dir(), str(engine))
    revision = ""
    if engine.is_dir():
        code, output = run(["git", "rev-parse", "HEAD"], cwd=str(engine))
        revision = output.splitlines()[-1] if code == 0 and output else ""
        code_branch, branch = run(["git", "branch", "--show-current"], cwd=str(engine))
        code_status, status = run(["git", "status", "--porcelain=v1"], cwd=str(engine), timeout=45)
        facts["revision"] = revision
        facts["branch"] = branch if code_branch == 0 else ""
        facts["modified_files"] = [line for line in status.splitlines() if line.strip()] if code_status == 0 else []
        pinned_in_history = False
        if revision and revision != EXPECTED_REVISION:
            code_anc, _ = run(["git", "merge-base", "--is-ancestor", EXPECTED_REVISION, revision],
                              cwd=str(engine), timeout=30)
            pinned_in_history = code_anc == 0
        facts["pinned_ancestor"] = pinned_in_history
        expected_ok = True if not args.expect_revision else (revision == EXPECTED_REVISION or pinned_in_history)
        revision_detail = f"{revision or 'unknown'} (expected {EXPECTED_REVISION})"
        if pinned_in_history:
            revision_detail = (f"{revision} (9to1 fork baseline descending from pinned {EXPECTED_REVISION})")
        check("engine.revision", expected_ok, revision_detail)
        if code_status != 0:
            check("engine.clean", False, "git status did not complete: " + status[:200], required=False, level="WARN")
        else:
            check("engine.clean", not facts["modified_files"],
                  "clean" if not facts["modified_files"] else "modified: " + ", ".join(facts["modified_files"][:8]),
                  required=False, level="WARN")
        code_ls, tracked = run(["git", "ls-files"], cwd=str(engine), timeout=30)
        facts["tracked_files"] = len(tracked.splitlines()) if code_ls == 0 else 0
        check("engine.tracked-files", facts["tracked_files"] >= 250000,
              f"{facts['tracked_files']} tracked files (full UE6 source tree)")

    version_file = engine / "Engine/Build/Build.version"
    version = {}
    if version_file.is_file():
        try:
            version = json.loads(version_file.read_text())
        except (OSError, json.JSONDecodeError):
            version = {}
    facts["engine_version"] = f"{version.get('MajorVersion')}.{version.get('MinorVersion')}.{version.get('PatchVersion')} ({version.get('BranchName')})"
    check("engine.version", version.get("MajorVersion") == 6 and version.get("BranchName") == "UE6",
          facts["engine_version"])

    binaries_linux = engine / "Engine/Binaries/Linux"
    editor = binaries_linux / "UnrealEditor"
    facts["binaries_linux"] = sorted(path.name for path in binaries_linux.iterdir()) if binaries_linux.is_dir() else []
    facts["editor_binary"] = str(editor)
    facts["editor_present"] = editor.is_file() and os.access(editor, os.X_OK)

    sdk_main = ""
    sdk_json = engine / "Engine/Config/Linux/Linux_SDK.json"
    if sdk_json.is_file():
        try:
            sdk_main = json.loads(sdk_json.read_text()).get("MainVersion", "")
        except (OSError, json.JSONDecodeError):
            sdk_main = ""
    setup_marker = engine / "Engine/Build/OneTimeSetupPerformed"
    sdk_dir = engine / "Engine/Extras/ThirdPartyNotUE/SDKs/HostLinux/Linux_x64" / sdk_main if sdk_main else Path("/nonexistent")
    facts["sdk_main"] = sdk_main
    facts["setup_performed"] = setup_marker.is_file()
    facts["sdk_installed"] = bool(sdk_main) and sdk_dir.is_dir()
    dotnet = shutil.which("dotnet")
    facts["dotnet"] = dotnet or ""
    if dotnet:
        code, sdks = run([dotnet, "--list-sdks"], timeout=10)
        facts["dotnet_sdks"] = sdks.splitlines() if code == 0 else []
    else:
        facts["dotnet_sdks"] = []

    if args.stage in ("build-ready", "runtime-ready"):
        check("engine.setup", facts["setup_performed"],
              str(setup_marker) + (" present" if facts["setup_performed"] else " absent: run ./Setup.sh on this dedicated host"))
        check("engine.sdk", facts["sdk_installed"],
              str(sdk_dir) + (" present" if facts["sdk_installed"] else " absent: Setup.sh installs " + (sdk_main or "the Linux SDK")))
        check("engine.dotnet", bool(dotnet), dotnet or "dotnet missing from PATH (Setup.sh/SetupEnvironment.sh provides bundled dotnet)")

    if args.stage == "runtime-ready":
        check("engine.editor-binary", facts["editor_present"],
              str(editor) + (" present" if facts["editor_present"] else " absent: build UnrealEditor with UBT"))

    return checks, facts


def main() -> int:
    parser = argparse.ArgumentParser(description="Read-only preflight for a dedicated UE6 build/runtime host")
    parser.add_argument("--engine", default=DEFAULT_ENGINE, help=f"UE6 checkout path (default {DEFAULT_ENGINE})")
    parser.add_argument("--stage", choices=STAGES, default="host")
    parser.add_argument("--min-cores", type=int, default=8)
    parser.add_argument("--min-ram-gb", type=int, default=64)
    parser.add_argument("--min-available-ram-gb", type=int, default=48)
    parser.add_argument("--min-swap-gb", type=int, default=32)
    parser.add_argument("--min-free-gb", type=int, default=300)
    parser.add_argument("--allow-virtual-gpu", action="store_true",
                        help="allow a virtual/software GPU (build/launch smoke only, not renderer acceptance)")
    parser.add_argument("--no-expect-revision", dest="expect_revision", action="store_false",
                        help="do not require the pinned revision (diagnostics only)")
    parser.add_argument("--json", action="store_true")
    args = parser.parse_args()

    checks, facts = engine_preflight(args)
    failures = [check for check in checks if not check["ok"] and check.get("required", True) and not check.get("warning")]
    warnings = [check for check in checks if not check["ok"] and (check.get("warning") or not check.get("required", True))]
    if args.json:
        print(json.dumps({
            "stage": args.stage,
            "status": "PASS" if not failures else "FAIL",
            "failed": len(failures),
            "warnings": len(warnings),
            "facts": facts,
            "checks": checks,
        }, indent=2))
    else:
        for check in checks:
            if check["ok"]:
                state = "PASS"
            elif check.get("warning") or not check.get("required", True):
                state = "WARN"
            else:
                state = "FAIL"
            print(f"CHECK {state} {check['name']}: {check['detail']}")
        print(f"PREFLIGHT={'PASS' if not failures else 'FAIL'} stage={args.stage} failed={len(failures)} warnings={len(warnings)}")
    return 0 if not failures else 2


if __name__ == "__main__":
    raise SystemExit(main())
