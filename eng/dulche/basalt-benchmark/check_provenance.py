#!/usr/bin/env python3
"""CPU-only provenance checks for the pinned Basalt donor and Dulche's mirrors of it.

Verifies, without building, downloading or touching a GPU:
  * the gitlink/submodule HEAD is exactly the pinned commit and tag;
  * the donor tree is unmodified (adapter lives outside the donor);
  * licence texts are present;
  * donor docs/models/models.json matches the expected catalogue values;
  * the C# BasaltDonorPin + BasaltDonorCatalog mirror both the pin and the
    donor catalogue (ids, contexts, modalities, GPU ceilings, expert residency).

Also validates benchmark receipts (--receipt) and comparability (--compare).
Exit 0 = all requested checks passed; 1 = failures printed. Actual donor
build / sm_120 execution is an approved-checkpoint activity and is NOT
performed or claimed by this script (see QUALIFICATION.md).
"""

from __future__ import annotations

import argparse
import json
import re
import subprocess
import sys
from pathlib import Path

EXPECTED_COMMIT = "c696074aa19b348df8efcdf2ce5da31f3a61293e"
EXPECTED_TAG = "v0.7.2"
EXPECTED_VERSION = "0.7.2"
DONOR_REL = Path("9to1 Models/Dulche Alpha/InferenceEngines/NativeBasalt/Source/basalt")
CATALOG_REL = Path("9to1 Models/Dulche Alpha/InferenceEngines/Basalt/BasaltDonorCatalog.cs")

# id -> (maxContext, inputs, maxGpus, expertsInRam, buildId) at the pinned commit,
# from donor docs/models/models.json + docs/building.md BASALT_MODELS table.
EXPECTED_MODELS = {
    "Qwen3.8-Flash-Next": (262144, ["text", "image", "video"], 8, True, "qwen4exp"),
    "DeepSeek-V4.1-Flash": (1048576, ["text", "image"], 5, True, "deepseek41"),
    "Qwen3.8-27B": (262144, ["text", "image", "video"], 8, False, "qwen35"),
    "Qwen4-35B-A3B": (1048576, ["text", "image", "video"], 1, True, "qwen4exp"),
    "Qwen3.6-35B-A3B": (262144, ["text", "image", "video"], 1, False, "qwen35moe"),
    "Hy4-flash": (1048576, ["text", "image"], 4, True, "hy4flash"),
    "Inkling-2-Mini": (1048576, ["text", "image"], 2, True, "inkling2"),
    "ERNIE-5.5-Flash": (1048576, ["text"], 4, True, "ernie55"),
    "Gemma-4-26B-A4B": (262144, ["text", "image"], 1, True, "gemma4"),
    "Gemma-4-31B": (262144, ["text", "image"], 1, False, "gemma4"),
    "Gemma-4-12B": (262144, ["text"], 1, False, "gemma4"),
    "GLM-5.3-Flash": (1048576, ["text"], 2, True, "glm5next"),
}


def _git(root: Path, *args: str, cwd: Path | None = None) -> str:
    result = subprocess.run(["git", "-C", str(cwd or root), *args],
                            capture_output=True, text=True, timeout=30)
    if result.returncode != 0:
        raise RuntimeError(f"git {' '.join(args)} failed: {result.stderr.strip()}")
    return result.stdout.strip()


def check_git_pin(root: Path, runner=_git) -> list[str]:
    errors = []
    try:
        listing = runner(root, "ls-tree", "HEAD", str(DONOR_REL))
    except Exception as exc:  # noqa: BLE001 - reported as check failure
        return [f"gitlink lookup failed: {exc}"]
    parts = listing.split()
    if len(parts) < 3 or parts[0] != "160000" or parts[2] != EXPECTED_COMMIT:
        errors.append(f"gitlink for donor is {listing!r}, expected mode 160000 commit {EXPECTED_COMMIT}")
    donor = root / DONOR_REL
    if not donor.is_dir():
        return errors + [f"donor submodule not initialised at {DONOR_REL} (run git submodule update --init)"]
    try:
        head = runner(root, "rev-parse", "HEAD", cwd=donor)
        if head != EXPECTED_COMMIT:
            errors.append(f"donor HEAD is {head}, expected pinned {EXPECTED_COMMIT}")
        describe = runner(root, "describe", "--tags", "--exact-match", cwd=donor)
        if describe != EXPECTED_TAG:
            errors.append(f"donor tag is {describe!r}, expected {EXPECTED_TAG}")
        status = runner(root, "status", "--porcelain", cwd=donor)
        if status:
            errors.append(f"donor tree is modified (adapter must live outside the donor):\n{status}")
    except Exception as exc:  # noqa: BLE001
        errors.append(f"donor git checks failed: {exc}")
    return errors


def check_donor_tree(root: Path) -> list[str]:
    errors = []
    donor = root / DONOR_REL
    license_path = donor / "LICENSE"
    if not license_path.is_file():
        errors.append("donor LICENSE missing")
    else:
        text = license_path.read_text(encoding="utf-8", errors="replace")
        if "MIT License" not in text or "Jesús Gulfo" not in text:
            errors.append("donor LICENSE is not the expected MIT text for Jesús Gulfo")
    third_party = donor / "THIRD_PARTY_LICENSES"
    if not third_party.is_file() or third_party.stat().st_size < 10_000:
        errors.append("donor THIRD_PARTY_LICENSES missing or unexpectedly small")
    models_path = donor / "docs/models/models.json"
    if not models_path.is_file():
        return errors + ["donor docs/models/models.json missing"]
    try:
        rows = {row["id"]: row for row in json.loads(models_path.read_text(encoding="utf-8"))["models"]}
    except Exception as exc:  # noqa: BLE001
        return errors + [f"donor models.json unparsable: {exc}"]
    if set(rows) != set(EXPECTED_MODELS):
        errors.append(f"donor model ids differ: extra={sorted(set(rows) - set(EXPECTED_MODELS))} missing={sorted(set(EXPECTED_MODELS) - set(rows))}")
    for model_id, (context, inputs, max_gpus, experts) in (
            (mid, vals[:4]) for mid, vals in EXPECTED_MODELS.items()):
        row = rows.get(model_id)
        if row is None:
            continue
        if row.get("maxContext") != context:
            errors.append(f"{model_id}: donor maxContext {row.get('maxContext')} != expected {context}")
        if row.get("input") != inputs:
            errors.append(f"{model_id}: donor input {row.get('input')} != expected {inputs}")
        if row.get("maxGpus") != max_gpus:
            errors.append(f"{model_id}: donor maxGpus {row.get('maxGpus')} != expected {max_gpus}")
        if row.get("expertsInRam") is not experts:
            errors.append(f"{model_id}: donor expertsInRam {row.get('expertsInRam')} != expected {experts}")
    return errors


_ROW_RE = re.compile(
    r'Row\("([^"]+)",\s*"[^"]+",\s*"[^"]+",\s*"([^"]+)",\s*(\d+),\s*\[([^\]]*)\],\s*(\d+),\s*(true|false)\)')


def check_csharp_mirror(root: Path) -> list[str]:
    errors = []
    catalog = root / CATALOG_REL
    if not catalog.is_file():
        return [f"C# donor catalog mirror missing at {CATALOG_REL}"]
    text = catalog.read_text(encoding="utf-8")
    if f'Version = "{EXPECTED_VERSION}"' not in text:
        errors.append("C# BasaltDonorPin.Version does not match the pinned donor version")
    if f'Commit = "{EXPECTED_COMMIT}"' not in text:
        errors.append("C# BasaltDonorPin.Commit does not match the pinned donor commit")
    rows = {}
    for match in _ROW_RE.finditer(text):
        model_id, build_id, context, inputs_raw, max_gpus, experts = match.groups()
        inputs = re.findall(r'"([^"]+)"', inputs_raw)
        rows[model_id] = (int(context), inputs, int(max_gpus), experts == "true", build_id)
    if set(rows) != set(EXPECTED_MODELS):
        errors.append(f"C# catalog ids differ: extra={sorted(set(rows) - set(EXPECTED_MODELS))} missing={sorted(set(EXPECTED_MODELS) - set(rows))}")
    for model_id, expected in EXPECTED_MODELS.items():
        if model_id in rows and rows[model_id] != expected:
            errors.append(f"{model_id}: C# catalog row {rows[model_id]} != expected {expected}")
    return errors


def check_provenance(root: Path, runner=_git) -> list[str]:
    return check_git_pin(root, runner) + check_donor_tree(root) + check_csharp_mirror(root)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="CPU-only Basalt donor provenance checks (no build, no GPU).")
    parser.add_argument("--repo-root", type=Path, default=Path(__file__).resolve().parents[3])
    parser.add_argument("--receipt", type=Path, default=None, help="also validate one benchmark receipt JSON")
    parser.add_argument("--compare", nargs=2, type=Path, metavar=("A", "B"), help="also validate two receipts are comparable")
    args = parser.parse_args(argv)

    errors = check_provenance(args.repo_root)
    for error in errors:
        print(f"FAIL: {error}", file=sys.stderr)

    if args.receipt is not None:
        from basalt_benchmark import validate_receipt
        receipt_errors = validate_receipt(json.loads(args.receipt.read_text(encoding="utf-8")))
        for error in receipt_errors:
            errors.append(error)
            print(f"FAIL receipt: {error}", file=sys.stderr)
    if args.compare is not None:
        from basalt_benchmark import compare_receipts
        left = json.loads(args.compare[0].read_text(encoding="utf-8"))
        right = json.loads(args.compare[1].read_text(encoding="utf-8"))
        try:
            print(compare_receipts(left, right))
        except ValueError as exc:
            errors.append(str(exc))
            print(f"FAIL compare: {exc}", file=sys.stderr)

    if errors:
        print(f"provenance check FAILED with {len(errors)} error(s); sm_120 execution remains DEFERRED (approved checkpoint only)", file=sys.stderr)
        return 1
    print("provenance check passed (pin, licences, donor catalogue and C# mirror agree); "
          "sm_120 execution remains DEFERRED (approved checkpoint only)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
