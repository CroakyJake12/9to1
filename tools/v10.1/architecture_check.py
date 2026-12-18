#!/usr/bin/env python3
"""V10.1 shared-foundation dependency guard.

CONTRACT-CORE and Support are dependency-neutral; each foundation references only
CONTRACT-CORE and Support; the Product library is the sole composition root that
references every foundation; the v10 CLI Host consumes Product only; the Haven
desktop references Product as its consumer. No foundation imports another
foundation, Product or Host source.
"""
from __future__ import annotations

import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
V10 = ROOT / "9to1 Workspace" / "shared" / "src" / "NineToOne.V10"
FOUNDATIONS = ["Trust", "Platform", "Information", "Interface", "Intelligence", "Development"]
NON_FOUNDATION_IMPORTS = FOUNDATIONS + ["Product", "Host"]


def project_references(path: Path) -> list[str]:
    text = path.read_text(encoding="utf-8")
    return re.findall(r'ProjectReference\s+Include="([^"]+)"', text)


def ref_name(value: str) -> str:
    return Path(value.replace("\\", "/")).stem.replace("NineToOne.V10.", "")


def main() -> int:
    issues: list[str] = []
    project_refs = {str(path.relative_to(V10)): project_references(path) for path in V10.rglob("*.csproj")}
    contracts = ref_name(project_refs.get("Contracts/NineToOne.V10.Contracts.csproj", [""])[0]) if project_refs.get("Contracts/NineToOne.V10.Contracts.csproj") else None
    contract_refs = project_refs.get("Contracts/NineToOne.V10.Contracts.csproj", [])
    if contract_refs:
        issues.append("CONTRACT-CORE must not reference any project")
    support_refs = [ref_name(item) for item in project_refs.get("Support/NineToOne.V10.Support.csproj", [])]
    if sorted(support_refs) != ["Contracts"]:
        issues.append(f"Support must reference only Contracts, got {support_refs}")
    for foundation in FOUNDATIONS:
        refs = sorted(ref_name(item) for item in project_refs.get(f"{foundation}/NineToOne.V10.{foundation}.csproj", []))
        if refs != ["Contracts", "Support"]:
            issues.append(f"{foundation} must reference only Contracts and Support, got {refs}")
        for source in (V10 / foundation).rglob("*.cs"):
            text = source.read_text(encoding="utf-8")
            for other in NON_FOUNDATION_IMPORTS:
                if other == foundation:
                    continue
                if f"NineToOne.V10.{other}" in text or re.search(rf"using\s+NineToOne\.V10\.{other}\b", text):
                    issues.append(f"{source.relative_to(ROOT)} imports {other} implementation")
    product_refs = sorted(ref_name(item) for item in project_refs.get("Product/NineToOne.V10.Product.csproj", []))
    if product_refs != sorted(["Contracts", "Support"] + FOUNDATIONS):
        issues.append(f"Product must reference Contracts, Support and all foundations, got {product_refs}")
    host_refs = sorted(ref_name(item) for item in project_refs.get("Host/NineToOne.V10.Host.csproj", []))
    if host_refs != ["Contracts", "Product", "Support"]:
        issues.append(f"Host must reference only Contracts, Product and Support, got {host_refs}")
    counts = {}
    for name, refs in project_refs.items():
        for ref in refs:
            counts[ref_name(ref)] = counts.get(ref_name(ref), 0) + 1
    foundation_consumers = {name: [project for project, refs in project_refs.items() if name in [ref_name(item) for item in refs]] for name in FOUNDATIONS}
    for foundation, users in foundation_consumers.items():
        non_product = [user for user in users if not user.startswith("Product/")]
        if non_product:
            issues.append(f"{foundation} is referenced directly outside Product: {non_product}")
    desktop = ROOT / "9to1 Workspace" / "shared" / "src" / "Haven.Desktop" / "Haven.Desktop.csproj"
    desktop_refs = [ref_name(item) for item in project_references(desktop)]
    if "Product" not in desktop_refs:
        issues.append("Haven.Desktop does not consume the V10 Product composition root")
    result = {
        "valid": not issues,
        "issues": issues,
        "contract_core_is_dependency_free": not contract_refs,
        "support_is_neutral": sorted(support_refs) == ["Contracts"],
        "foundations_reference_only_contract_core_and_support": not any("must reference only" in issue or "imports" in issue for issue in issues),
        "product_is_sole_foundation_composition_root": not any("referenced directly outside Product" in issue for issue in issues),
        "host_consumes_product": host_refs == ["Contracts", "Product", "Support"],
        "haven_desktop_consumes_product": "Product" in desktop_refs,
        "foundation_consumers": foundation_consumers,
        "projects": project_refs,
    }
    print(json.dumps(result, indent=2))
    return 0 if result["valid"] else 1


if __name__ == "__main__":
    sys.exit(main())
