#!/usr/bin/env python3
"""Verify the LibreOffice engine identity used by Present and its adjacent engines.

tdf#168910 ("drawinglayer: Disable CairoSDPR by default") is present in the
maintained 26.2 branch from 26.2.7.2 and in the 26.8 branch from 26.8.2.2.
Older engines reproduce zoom-dependent missing gradients/backgrounds and must
not be accepted for Present rendering, preview/export, Write or Calc checks.
"""

from __future__ import annotations

import argparse
import json
import re
import shutil
import subprocess
import sys
from pathlib import Path

MIN_FIXED_26_2 = (26, 2, 7, 2)
MIN_FIXED_26_8 = (26, 8, 2, 2)
VERSION_RE = re.compile(r"LibreOffice\s+(\d+)\.(\d+)\.(\d+)\.(\d+)\s+([0-9A-Za-z]+)")


def parse_version(output: str) -> tuple[tuple[int, int, int, int], str]:
    if not output.strip():
        raise RuntimeError("LibreOffice version output is empty; the engine is unavailable")
    match = VERSION_RE.search(output)
    if match is None:
        raise RuntimeError(f"could not parse a LibreOffice four-part version from: {output.strip()!r}")
    version = tuple(int(part) for part in match.groups()[:4])
    return version, match.group(5)


def is_fixed(version: tuple[int, int, int, int]) -> bool:
    major, minor = version[0], version[1]
    if (major, minor) == (26, 2):
        return version >= MIN_FIXED_26_2
    if (major, minor) == (26, 8):
        return version >= MIN_FIXED_26_8
    return version >= MIN_FIXED_26_8


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--program-dir", default="/usr/lib/libreoffice/program")
    parser.add_argument("--soffice", default=None)
    parser.add_argument("--json", default=None)
    args = parser.parse_args()

    program_dir = Path(args.program_dir)
    soffice = Path(args.soffice) if args.soffice else program_dir / "soffice"
    runtime_library = next(
        (path for path in (program_dir / "libsofficeapp.so", program_dir / "libmergedlo.so") if path.is_file()),
        None,
    )
    if runtime_library is None:
        print(
            f"FAIL: no LibreOfficeKit runtime library (libsofficeapp.so/libmergedlo.so) in {program_dir}",
            file=sys.stderr,
        )
        return 1
    executable = str(soffice) if soffice.exists() else (shutil.which("soffice") or shutil.which("libreoffice"))
    if executable is None:
        print("FAIL: no soffice/libreoffice executable found", file=sys.stderr)
        return 1

    completed = subprocess.run(
        [executable, "--version"],
        capture_output=True,
        text=True,
        timeout=60,
        check=False,
    )
    output = (completed.stdout + completed.stderr).strip()
    try:
        version, build_id = parse_version(output)
    except RuntimeError as error:
        print(f"FAIL: {error}", file=sys.stderr)
        return 1

    fixed = is_fixed(version)
    record = {
        "program_dir": str(program_dir),
        "runtime_library": str(runtime_library),
        "soffice": executable,
        "version": ".".join(str(part) for part in version),
        "build_id": build_id,
        "minimum_fixed_26_2": ".".join(str(part) for part in MIN_FIXED_26_2),
        "minimum_fixed_26_8": ".".join(str(part) for part in MIN_FIXED_26_8),
        "tdf_168910_cairo_sdpr_disabled_by_default": fixed,
        "causal_attribution": "version-gate only; multi-zoom fixture validation required for rendering acceptance",
    }
    if args.json:
        Path(args.json).parent.mkdir(parents=True, exist_ok=True)
        Path(args.json).write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")

    print(
        f"LibreOffice engine {record['version']} build {build_id} at {program_dir}; "
        f"tdf#168910 fixed release gate={'PASS' if fixed else 'FAIL'}"
    )
    if not fixed:
        print(
            "FAIL: engine predates the maintained upstream release containing tdf#168910 "
            "(26.2.7.2 or 26.8.2.2); use a compatible maintained upstream release or backport",
            file=sys.stderr,
        )
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
