#!/usr/bin/env python3
"""V10.1 foundation dependency-direction guard for the shared foundation runtime."""
from __future__ import annotations

import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
V10 = ROOT / "9to1 Workspace" / "shared" / "src" / "NineToOne.V10"
CONTRACT = V10 / "Contracts" / "NineToOne.V10.Contracts.csproj"
FOUNDATIONS = ["Trust", "Platform", "Information", "Interface", "Intelligence", "Development"]


def project_references(path: Path) -> list[str]:
    text = path.read_text(encoding="utf-8")
    return re.findall(r'ProjectReference\s+Include="([^"]+)"', text)


def main() -> int:
    issues: list[str] = []
    project_refs = {str(path.relative_to(V10)): project_references(path) for path in V10.rglob("*.csproj")}
    if project_refs.get(str(CONTRACT.relative_to(V10)), []):
        issues.append("CONTRACT-CORE must not reference any project")
    for foundation in FOUNDATIONS:
        refs = project_refs.get(f"{foundation}/NineToOne.V10.{foundation}.csproj", [])
        allowed = {"..\\Contracts\\NineToOne.V10.Contracts.csproj", "..\\Support\\NineToOne.V10.Support.csproj"}
        unexpected = sorted(set(refs) - allowed)
        if unexpected:
            issues.append(f"{foundation} has prohibited project references: {unexpected}")
        for source in (V10 / foundation).rglob("*.cs"):
            text = source.read_text(encoding="utf-8")
            for other in FOUNDATIONS + ["Host"]:
                if other == foundation:
                    continue
                if f"NineToOne.V10.{other}" in text:
                    issues.append(f"{source.relative_to(ROOT)} imports {other} implementation")
    host_refs = project_refs.get("Host/NineToOne.V10.Host.csproj", [])
    for foundation in FOUNDATIONS:
        if f"..\\{foundation}\\NineToOne.V10.{foundation}.csproj" not in host_refs:
            issues.append(f"composition root Host does not reference {foundation}")
    if "..\\Support\\NineToOne.V10.Support.csproj" not in host_refs:
        issues.append("composition root Host does not reference Support")
    result = {
        "valid": not issues,
        "issues": issues,
        "contract_core_is_dependency_free": not project_refs.get(str(CONTRACT.relative_to(V10)), []),
        "foundations_reference_only_contract_core_and_support": not any("prohibited" in issue or "imports" in issue for issue in issues),
        "host_is_only_composition_root": len([name for name, refs in project_refs.items() if name.startswith("Host/")]) == 1,
        "projects": project_refs,
    }
    print(json.dumps(result, indent=2))
    return 0 if result["valid"] else 1


if __name__ == "__main__":
    sys.exit(main())
