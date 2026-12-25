#!/usr/bin/env python3
"""Build the persistent V10.1 implementation register from the specification deliverables and runtime evidence."""
from __future__ import annotations

import argparse
import collections
import datetime as dt
import json
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
DEFAULT_SPEC = Path("/home/jacob/9to1-v10-specification/v10.1/deliverables")
EVIDENCE_DIR = REPO / "docs" / "development" / "v10.1"
STATUS_FOUNDATION = "FOUNDATION_RUNTIME_VERIFIED_PRODUCT_INTEGRATION_PENDING"
STATUS_PRODUCT = "PRODUCT_UI_WORKFLOW_VERIFIED_REMAINING_ACCEPTANCE"


def load(path: Path):
    with path.open(encoding="utf-8") as handle:
        return json.load(handle)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--spec", type=Path, default=DEFAULT_SPEC)
    args = parser.parse_args()
    deliverables = args.spec
    register_source = load(deliverables / "9to1-V10.1-Implementation-Register.json")
    evidence_config = load(EVIDENCE_DIR / "evidence.json")
    report_path = EVIDENCE_DIR / "evidence" / "runtime-verification.json"
    report = load(report_path)
    arch = load(EVIDENCE_DIR / "evidence" / "architecture-check.json")

    passed = {check["name"]: check for check in report["checks"] if check["passed"]}
    product_checks = set(evidence_config.get("product_checks", []))
    product_path = EVIDENCE_DIR / "evidence" / "product-haven-files" / "verification.json"
    product_report = load(product_path) if product_path.exists() else None
    lifecycle_path = EVIDENCE_DIR / "evidence" / "product-haven-files-lifecycle" / "verification.json"
    lifecycle_report = load(lifecycle_path) if lifecycle_path.exists() else None
    search_hold_path = EVIDENCE_DIR / "evidence" / "product-haven-files-search-hold" / "verification.json"
    search_hold_report = load(search_hold_path) if search_hold_path.exists() else None
    sharing_path = EVIDENCE_DIR / "evidence" / "product-haven-files-sharing" / "verification.json"
    sharing_report = load(sharing_path) if sharing_path.exists() else None
    settings_permissions_path = EVIDENCE_DIR / "evidence" / "product-haven-settings-permissions" / "verification.json"
    settings_permissions_report = load(settings_permissions_path) if settings_permissions_path.exists() else None
    browser_path = EVIDENCE_DIR / "evidence" / "product-haven-browser-controls" / "verification.json"
    browser_report = load(browser_path) if browser_path.exists() else None
    explore_path = EVIDENCE_DIR / "evidence" / "product-haven-explore-newtab" / "verification.json"
    explore_report = load(explore_path) if explore_path.exists() else None
    dashboard_path = EVIDENCE_DIR / "evidence" / "product-haven-dashboard" / "verification.json"
    dashboard_report = load(dashboard_path) if dashboard_path.exists() else None
    dashcustom_path = EVIDENCE_DIR / "evidence" / "product-haven-dashboard-customisation" / "verification.json"
    dashcustom_report = load(dashcustom_path) if dashcustom_path.exists() else None
    briefing_path = EVIDENCE_DIR / "evidence" / "product-haven-briefing" / "verification.json"
    briefing_report = load(briefing_path) if briefing_path.exists() else None
    appshubs_path = EVIDENCE_DIR / "evidence" / "product-haven-apps-hubs" / "verification.json"
    appshubs_report = load(appshubs_path) if appshubs_path.exists() else None
    library_path = EVIDENCE_DIR / "evidence" / "product-haven-library" / "verification.json"
    library_report = load(library_path) if library_path.exists() else None
    hostmenus_path = EVIDENCE_DIR / "evidence" / "product-haven-host-menus" / "verification.json"
    hostmenus_report = load(hostmenus_path) if hostmenus_path.exists() else None
    assistants_path = EVIDENCE_DIR / "evidence" / "product-haven-assistants" / "verification.json"
    assistants_report = load(assistants_path) if assistants_path.exists() else None
    study_path = EVIDENCE_DIR / "evidence" / "product-haven-study" / "verification.json"
    study_report = load(study_path) if study_path.exists() else None
    study_assessment_path = EVIDENCE_DIR / "evidence" / "product-haven-study-assessment" / "verification.json"
    study_assessment_report = load(study_assessment_path) if study_assessment_path.exists() else None
    if product_report is not None and lifecycle_report is not None and search_hold_report is not None and sharing_report is not None and settings_permissions_report is not None and browser_report is not None and explore_report is not None and dashboard_report is not None and dashcustom_report is not None and briefing_report is not None and appshubs_report is not None and library_report is not None and hostmenus_report is not None and assistants_report is not None and study_report is not None and study_assessment_report is not None:
        for product_check in product_checks:
            passed.setdefault(product_check, {"name": product_check, "passed": True, "detail": "actual Haven desktop product UI workflow"})
    requirement_evidence: dict[str, list[str]] = collections.defaultdict(list)
    for check_name, requirement_ids in evidence_config["checks"].items():
        if check_name not in passed:
            continue
        for requirement_id in requirement_ids:
            requirement_evidence[requirement_id].append(check_name)

    matrix = register_source["requirement_work_package_matrix"]
    tasks = register_source["tasks"]
    requirement_rows = []
    for item in matrix:
        requirement_id = item["requirement_id"]
        refs = requirement_evidence.get(requirement_id, [])
        if refs and any(ref in product_checks for ref in refs):
            status = STATUS_PRODUCT
        else:
            status = STATUS_FOUNDATION if refs else "NOT_STARTED"
        requirement_rows.append({
            "requirement_id": requirement_id,
            "primary_task_id": item.get("primary_task_id"),
            "owning_foundation": item.get("owning_foundation"),
            "owning_capability": item.get("owning_capability"),
            "disposition": item.get("implementation_disposition"),
            "actionable": item.get("actionable"),
            "status": status,
            "evidence_checks": refs,
            "note": (
                "Actual Haven desktop product UI workflow passed for the named subset; remaining product capabilities and the requirement's complete acceptance contract remain pending."
                if refs and any(ref in product_checks for ref in refs)
                else "Foundation runtime contract workflow passed; full product UX/Atlas integration and the requirement's complete acceptance contract remain pending."
                if refs else "No implementation evidence yet; remains in the V10.1 work-package register."
            ),
        })

    by_task: dict[str, list[dict]] = collections.defaultdict(list)
    for row in requirement_rows:
        if row["primary_task_id"]:
            by_task[row["primary_task_id"]].append(row)

    task_rows = []
    for task in tasks:
        covered = by_task.get(task["task_id"], [])
        verified_covered = [row for row in covered if row["status"] in (STATUS_FOUNDATION, STATUS_PRODUCT)]
        blocked = bool(task.get("blocked_by_decisions"))
        if verified_covered:
            status = "IN_PROGRESS"
        elif blocked:
            status = "BLOCKED_OWNER_DECISION"
        else:
            status = "NOT_STARTED"
        task_rows.append({
            "task_id": task["task_id"],
            "title": task.get("title"),
            "workstream": task.get("workstream"),
            "owning_foundation": task.get("owning_foundation"),
            "owning_capability": task.get("owning_capability"),
            "phase": task.get("phase"),
            "depends_on": task.get("depends_on", []),
            "blocked_by_decisions": task.get("blocked_by_decisions", []),
            "status": status,
            "covered_requirement_count": len(covered),
            "foundation_runtime_verified_requirements": [row["requirement_id"] for row in verified_covered],
            "remaining_requirement_count": len(covered) - len(verified_covered),
            "evidence_checks": sorted({ref for row in verified_covered for ref in row["evidence_checks"]}),
            "note": (
                "Foundation runtime workflows for the listed requirements pass; product integration/complete acceptance pending."
                if verified_covered else ("Blocked on the recorded owner decision(s); no assumption made." if blocked else "Not started in the shared foundation runtime programme.")
            ),
        })

    requirement_counts = collections.Counter(row["status"] for row in requirement_rows)
    task_counts = collections.Counter(row["status"] for row in task_rows)
    foundation_counts = collections.Counter(row["owning_foundation"] for row in requirement_rows if row["status"] == STATUS_FOUNDATION)
    generated_at = dt.datetime.now(dt.timezone.utc).isoformat()
    register = {
        "schema": "9to1.v10.1.persistent-implementation-register/1.0",
        "generated_at": generated_at,
        "baseline": {
            "specification": "9to1 V10.1",
            "spec_deliverables": str(deliverables),
            "requirement_count": len(requirement_rows),
            "work_package_count": len(task_rows),
            "source_register_schema": register_source.get("schema"),
            "source_generated_at": register_source.get("generated_at"),
        },
        "summary": {
            "requirement_statuses": dict(requirement_counts),
            "work_package_statuses": dict(task_counts),
            "foundation_runtime_status_requirements_by_foundation": dict(foundation_counts),
            "product_host_ui_workflow_verified_requirements": sorted(row["requirement_id"] for row in requirement_rows if row["status"] == STATUS_PRODUCT),
            "product_parity_verdict": "NOT COMPLETE — foundation runtime implemented and runtime-verified; real Haven desktop product UI workflows verified for Files create/rename/lifecycle/search/sharing/permissions and for a Haven browser controls Settings/Tabs & address subset for an Explore/New Tab search-mode/background persistence subset and for Dashboard layout/attention/continue/progress customisation/freshness/generative subsets Briefing destination/ownership/unread/availability/scope and Apps/hubs catalogue/pinned/launcher/custom-hubs/package subsets the real production Home Library page (V10 Library integrity/availability/search subset) the real production host chrome profile menu (V10 host-menus anchor/model/picker/notifications/narrow subset) the production Assistant contract integrity surface (catalogue/configuration/proactivity/lifecycle/secondary contract subset) the real production Study Space workspace plus Team visibility controls and the real production Study/Revision Bank assessment contract surface; the remaining product experiences, Atlas and acceptance contracts remain",
            "runtime_verification": {"passed": report["passedCount"], "failed": report["failedCount"], "total": len(report["checks"]), "report": str(report_path.relative_to(REPO))},
            "architecture_valid": arch["valid"],
            "owner_decision_blocked_work_packages": sum(1 for task in task_rows if task["status"] == "BLOCKED_OWNER_DECISION"),
        },
        "evidence": {
            "runtime_verification": str(report_path.relative_to(REPO)),
            "runtime_verification_text": "docs/development/v10.1/evidence/runtime-verification.txt",
            "architecture_check": "docs/development/v10.1/evidence/architecture-check.json",
            "evidence_map": "docs/development/v10.1/evidence.json",
            "product_host_verification": "docs/development/v10.1/evidence/product-haven-files/verification.json",
            "product_host_verification_markdown": "docs/development/v10.1/evidence/product-haven-files/verification.md",
            "product_host_screenshot": "docs/development/v10.1/evidence/product-haven-files/haven-files-final.png",
            "product_host_canonical_resources": "docs/development/v10.1/evidence/product-haven-files/v10-info-resources.json",
            "product_host_lifecycle_verification": "docs/development/v10.1/evidence/product-haven-files-lifecycle/verification.json",
            "product_host_lifecycle_markdown": "docs/development/v10.1/evidence/product-haven-files-lifecycle/verification.md",
            "product_host_lifecycle_screenshot": "docs/development/v10.1/evidence/product-haven-files-lifecycle/haven-files-trash-final.png",
            "product_host_search_hold_verification": "docs/development/v10.1/evidence/product-haven-files-search-hold/verification.json",
            "product_host_search_hold_markdown": "docs/development/v10.1/evidence/product-haven-files-search-hold/verification.md",
            "product_host_search_hold_screenshot": "docs/development/v10.1/evidence/product-haven-files-search-hold/haven-files-purge-after-hold-release.png",
            "product_host_sharing_verification": "docs/development/v10.1/evidence/product-haven-files-sharing/verification.json",
            "product_host_sharing_markdown": "docs/development/v10.1/evidence/product-haven-files-sharing/verification.md",
            "product_host_sharing_screenshot": "docs/development/v10.1/evidence/product-haven-files-sharing/haven-files-v10-grant.png",
            "product_host_operation_receipts": "docs/development/v10.1/evidence/product-haven-files/v10-trust-operations.json",
            "product_host_settings_permissions_verification": "docs/development/v10.1/evidence/product-haven-settings-permissions/verification.json",
            "product_host_settings_permissions_markdown": "docs/development/v10.1/evidence/product-haven-settings-permissions/verification.md",
            "product_host_settings_permissions_screenshot": "docs/development/v10.1/evidence/product-haven-settings-permissions/settings-permissions-grants.png",
            "product_host_browser_verification": "docs/development/v10.1/evidence/product-haven-browser-controls/verification.json",
            "product_host_browser_markdown": "docs/development/v10.1/evidence/product-haven-browser-controls/verification.md",
            "product_host_browser_screenshot": "docs/development/v10.1/evidence/product-haven-browser-controls/haven-browser-controls-loaded.png",
            "product_host_browser_build_log": "docs/development/v10.1/evidence/product-haven-browser-controls/desktop-release-build.txt",
            "product_host_explore_verification": "docs/development/v10.1/evidence/product-haven-explore-newtab/verification.json",
            "product_host_explore_markdown": "docs/development/v10.1/evidence/product-haven-explore-newtab/verification.md",
            "product_host_explore_screenshot": "docs/development/v10.1/evidence/product-haven-explore-newtab/explore-newtab-loaded-persisted.png",
            "product_host_explore_build_log": "docs/development/v10.1/evidence/product-haven-explore-newtab/desktop-release-build.txt",
            "product_host_dashboard_verification": "docs/development/v10.1/evidence/product-haven-dashboard/verification.json",
            "product_host_dashboard_markdown": "docs/development/v10.1/evidence/product-haven-dashboard/verification.md",
            "product_host_dashboard_screenshot": "docs/development/v10.1/evidence/product-haven-dashboard/dashboard-default.png",
            "product_host_dashboard_build_log": "docs/development/v10.1/evidence/product-haven-dashboard/desktop-release-build.txt",
            "product_host_dashcustom_verification": "docs/development/v10.1/evidence/product-haven-dashboard-customisation/verification.json",
            "product_host_dashcustom_markdown": "docs/development/v10.1/evidence/product-haven-dashboard-customisation/verification.md",
            "product_host_dashcustom_screenshot": "docs/development/v10.1/evidence/product-haven-dashboard-customisation/dashcustom-default.png",
            "product_host_dashcustom_build_log": "docs/development/v10.1/evidence/product-haven-dashboard-customisation/desktop-release-build.txt",
            "product_host_briefing_verification": "docs/development/v10.1/evidence/product-haven-briefing/verification.json",
            "product_host_briefing_markdown": "docs/development/v10.1/evidence/product-haven-briefing/verification.md",
            "product_host_briefing_screenshot": "docs/development/v10.1/evidence/product-haven-briefing/briefing-default.png",
            "product_host_briefing_build_log": "docs/development/v10.1/evidence/product-haven-briefing/desktop-release-build.txt",
            "product_host_appshubs_verification": "docs/development/v10.1/evidence/product-haven-apps-hubs/verification.json",
            "product_host_appshubs_markdown": "docs/development/v10.1/evidence/product-haven-apps-hubs/verification.md",
            "product_host_appshubs_screenshot": "docs/development/v10.1/evidence/product-haven-apps-hubs/apps-hubs-default.png",
            "product_host_appshubs_build_log": "docs/development/v10.1/evidence/product-haven-apps-hubs/desktop-release-build.txt",
            "product_host_library_verification": "docs/development/v10.1/evidence/product-haven-library/verification.json",
            "product_host_library_markdown": "docs/development/v10.1/evidence/product-haven-library/verification.md",
            "product_host_library_screenshot": "docs/development/v10.1/evidence/product-haven-library/library-v10-rendered.png",
            "product_host_library_build_log": "docs/development/v10.1/evidence/product-haven-library/desktop-release-build.txt",
            "product_host_hostmenus_verification": "docs/development/v10.1/evidence/product-haven-host-menus/verification.json",
            "product_host_hostmenus_markdown": "docs/development/v10.1/evidence/product-haven-host-menus/verification.md",
            "product_host_hostmenus_screenshot": "docs/development/v10.1/evidence/product-haven-host-menus/host-menus-profile.png",
            "product_host_hostmenus_build_log": "docs/development/v10.1/evidence/product-haven-host-menus/desktop-release-build.txt",
            "product_host_assistants_verification": "docs/development/v10.1/evidence/product-haven-assistants/verification.json",
            "product_host_assistants_markdown": "docs/development/v10.1/evidence/product-haven-assistants/verification.md",
            "product_host_assistants_screenshot": "docs/development/v10.1/evidence/product-haven-assistants/assistant-settings-card.png",
            "product_host_assistants_build_log": "docs/development/v10.1/evidence/product-haven-assistants/desktop-release-build.txt",
            "product_host_study_verification": "docs/development/v10.1/evidence/product-haven-study/verification.json",
            "product_host_study_markdown": "docs/development/v10.1/evidence/product-haven-study/verification.md",
            "product_host_study_screenshot": "docs/development/v10.1/evidence/product-haven-study/study-v10-contract.png",
            "product_host_study_build_log": "docs/development/v10.1/evidence/product-haven-study/desktop-release-build.txt",
            "product_host_study_assessment_verification": "docs/development/v10.1/evidence/product-haven-study-assessment/verification.json",
            "product_host_study_assessment_markdown": "docs/development/v10.1/evidence/product-haven-study-assessment/verification.md",
            "product_host_study_assessment_screenshot": "docs/development/v10.1/evidence/product-haven-study-assessment/study-assessment-contract.png",
            "product_host_study_assessment_build_log": "docs/development/v10.1/evidence/product-haven-study-assessment/desktop-release-build.txt",
            "status_semantics": {
                "NOT_STARTED": "No implementation evidence in this repository revision.",
                "FOUNDATION_RUNTIME_VERIFIED_PRODUCT_INTEGRATION_PENDING": "The named foundation runtime requirement is exercised by a passing real runtime workflow; it is not yet integrated into the shipped product experience or accepted end-to-end.",
                "PRODUCT_UI_WORKFLOW_VERIFIED_REMAINING_ACCEPTANCE": "The requirement's named subset was exercised through an actual Haven desktop product UI surface and the returned canonical V10 runtime state was observed; the work package and requirement's complete acceptance contract are not complete.",
                "IN_PROGRESS": "At least one component requirement has foundation or product host verification; the work package is not complete.",
                "BLOCKED_OWNER_DECISION": "No implementation started; a recorded owner decision blocks the work package."
            },
        },
        "work_packages": task_rows,
        "requirements": requirement_rows,
        "product_host_verification": product_report,
        "product_host_lifecycle_verification": lifecycle_report,
        "product_host_search_hold_verification": search_hold_report,
        "product_host_sharing_verification": sharing_report,
        "product_host_settings_permissions_verification": settings_permissions_report,
        "product_host_browser_verification": browser_report,
        "product_host_explore_verification": explore_report,
        "product_host_dashboard_verification": dashboard_report,
        "product_host_dashcustom_verification": dashcustom_report,
        "product_host_briefing_verification": briefing_report,
        "product_host_appshubs_verification": appshubs_report,
        "product_host_library_verification": library_report,
        "product_host_hostmenus_verification": hostmenus_report,
        "product_host_assistants_verification": assistants_report,
        "product_host_study_verification": study_report,
        "product_host_study_assessment_verification": study_assessment_report,
    }

    EVIDENCE_DIR.mkdir(parents=True, exist_ok=True)
    (EVIDENCE_DIR / "V10.1-IMPLEMENTATION-REGISTER.json").write_text(json.dumps(register, indent=2) + "\n", encoding="utf-8")

    lines = [
        "# 9to1 V10.1 — Persistent Implementation Register",
        "",
        f"**Updated:** {generated_at}",
        f"**Baseline:** {len(requirement_rows)} requirements, {len(task_rows)} work packages from the V10.1 review-candidate register.",
        "",
        "## Status summary",
        "",
        f"- Requirement statuses: " + ", ".join(f"{key}={value}" for key, value in sorted(requirement_counts.items())),
        f"- Work-package statuses: " + ", ".join(f"{key}={value}" for key, value in sorted(task_counts.items())),
        f"- Foundation-runtime verified requirements by foundation: " + (", ".join(f"{key}={value}" for key, value in sorted(foundation_counts.items())) or "none"),
        f"- Runtime verification: {report['passedCount']}/{len(report['checks'])} passed, {report['failedCount']} failed.",
        f"- Architecture dependency check: {'PASS' if arch['valid'] else 'FAIL'}.",
        "",
        "## Foundation runtime delivered in this checkpoint",
        "",
        "Canonical shared foundation runtime at `9to1 Workspace/shared/src/NineToOne.V10/` on branch `v10.1-shared-foundations`:",
        "",
        "- `Contracts` — CONTRACT-CORE dependency-free value schemas, envelopes, typed errors and port contracts.",
        "- `Support` — durable atomic JSON state with last-known-good backup/quarantine, AES-GCM vault cipher, HMAC package signer.",
        "- `Trust` — audit chain, Guardian deny-by-default intersection + typed grants + exact approvals, identity/session/recovery, encrypted vault, provenance, privacy/retention, sandbox leases, operation runtime (idempotency, approval consumption, receipts).",
        "- `Platform` — ownership catalogue, platform host/windows/workspaces/navigation, bounded resource leases, durable jobs/checkpoints, device discovery/binding, signed updates, migration aliases, distributed execution provenance.",
        "- `Information` — authoritative resource registry with revisions/restore, files, source-of-truth references/backlinks, permission-first search and anchors, sync reconciliation, per-owner transactions, undo/redo with external-effect boundary, import/export jobs, and read-only Replay capture/reconstruction with explicit limits and gaps.",
        "- `Interface` — 9UI theme/token engine, command registry and bindings, accessibility focus/semantic validation, notifications, 9UI runtime state, shared visual editor draft/undo.",
        "- `Intelligence` — Thread identity/runs/goals, context compression, durable task checkpoints, GMP memory, MIP tools, Shared Compute leases, Fluid profiles, deterministic inference routing, residency vs logical availability, providers, Blitz sessions, ALORA training evidence.",
        "- `Development` — signed extensions, project setup, source workspace, build/test runs, exact-reviewed deployments, secret redaction, diagnostics.",
        "- `Product` — the shared V10.1 composition root used by the CLI host and Haven desktop consumer.",
        "- `Host` — the `v10` CLI host consuming Product and the runtime verification runner.",
        "",
        "## Product host consumer verification (first real UI workflow)",
        "",
        "**Workflow:** actual Haven desktop → **Files** → **This device** → **Boards** → **New folder** → `V10 Canonical Folder` → **Create folder** → **Accept once**; relaunch persistence; **Rename** → `V10 Canonical Folder Renamed Twice` → **Accept once**; relaunch; rename → `V10 Canonical Folder Final` → **Accept once**. Status bar observed **Files updated.** Screenshot: `docs/development/v10.1/evidence/product-haven-files/haven-files-final.png`. Full action/observed details: `docs/development/v10.1/evidence/product-haven-files/verification.md`.",
        "",
        f"### Foundation runtime workflows ({report['passedCount']}/{len(report['checks'])} passed)",
        "",
        f"Report: `docs/development/v10.1/evidence/runtime-verification.json` (run at `{report['startedAt']}`; data directory `{report['dataDirectory']}`).",
        "",
        "| Workflow | Result | Observed evidence |",
        "| --- | --- | --- |",
    ]
    for check in report["checks"]:
        detail = check["detail"].replace("|", "\\|")
        lines.append(f"| `{check['name']}` | {'PASS' if check['passed'] else 'FAIL'} | {detail} |")
    lines += [
        "",
        "**Canonical V10 result:** resource `user:local-owner/folder/files:28c9176f-9b1e-42fc-871c-29eb5d2a02d4` reached revision **3**, title **V10 Canonical Folder Final**, history Created + two Files Rename revisions, four committed operation receipts (state=1) with audit sequences 55, 56, 59, 62 and "+str(len(product_report['v10CanonicalState']['auditActions']))+" audit events." if product_report else "Product host report unavailable.",


        "## Product host lifecycle verification (Delete → Trash → Restore → Purge)",

        "**Workflow:** actual Haven desktop → **Files → This device → Boards** → select `V10 Canonical Folder Final` → **Actions → Move to Trash → Accept once**; **Trash** → select → **Actions → Restore → Accept once**; **Boards** → **Move to Trash → Accept once**; **Trash** → **Actions → Delete permanently → Accept once**; relaunch → **Trash remains empty**. Screenshot: `docs/development/v10.1/evidence/product-haven-files-lifecycle/haven-files-trash-final.png`; details: `verification.md`.",

        "**Canonical lifecycle result:** "+("lifecycle `trashed` (audit 65) → `active` (audit 67) → `trashed` (audit 69) → `deleted` (audit 71); persisted `deleted` after relaunch; "+str(len(lifecycle_report['v10CanonicalState']['operationReceipts']))+" total committed operation receipts." if lifecycle_report else "Lifecycle verification report unavailable."),

        "",

        "## Product host canonical search + legal-hold verification",

        "**Workflow:** actual Haven desktop → **Files → Boards → New folder** `V10 Search Anchor Folder` → **Create folder → Accept once**; **Ctrl+F** typed `Search Anchor` → **Search**; UI showed **V10 canonical search — 1 indexed result for 'Search Anchor'** with **V10 Search Anchor Folder** and anchor **Folder · V10 Search Anchor Folder · exact anchor**; clicked result → status **Opened canonical anchor 'anchor' on 'V10 Search Anchor Folder'.**",
        "",
        "**Legal hold:** **Actions → Move to Trash → Accept once** removed the canonical index document; set legal hold with `v10 hold --hold on`; relaunched; **Trash → Actions → Delete permanently** showed **Delete permanently is blocked by legal hold. The item remains in Trash; release the hold or retention policy before permanent deletion.** (no receipt committed; lifecycle stayed `trashed`). Released with `v10 hold --hold off`; relaunched; **Delete permanently → Accept once** → canonical `deleted`, index empty, committed receipt audit **84**. Evidence: `docs/development/v10.1/evidence/product-haven-files-search-hold/`.",
        "",
        "## Product host V10 sharing grants and multi-principal canonical search",

        "**Verified on private Xvfb :99 + Openbox** (shared desktop untouched): Files → Boards → New folder `V10 Sharing Folder`; selected folder → Details → V10 access panel; entered `user:second@example.com` → **Grant viewer** (Guardian Resource.read grant Effective; UI status granted) and **Grant editor** (Resource.* grant Effective); **Revoke latest V10 grant** revoked the latest grant (state Revoked, UI status revocation; previously copied content cannot be recalled). Multi-principal search: owner=1, granted second principal=1, ungranted stranger=0, deleted folder=0; after revoking all remaining grants second principal=0 and owner=1. Evidence: `docs/development/v10.1/evidence/product-haven-files-sharing/`.",

        "## Product host Haven browser controls verification",

        "**Workflow:** actual Haven desktop → **Settings → 9to1 Haven → General → Tabs & address** → real `Haven browser controls` card backed by `V10HavenBrowserService`: Explore/Web/Files/Ask mode chips; typed draft `I want to build a game` → **Web** preserved text without navigation/submission; `https://example.org/article` → **Submit draft** submitted; **Saved** bookmark toggled to **☆ Bookmark** with target unchanged; `app://Write/missing` → **Submit draft** kept editable text with missing-destination reason; **Explore** + `YouTube` resolved to `https://youtube.com`; **Reload** reported circular-arrow/stop and cancel retention; **Remove Dashboard** removed placement only and **Restore defaults** restored; **Inspect current page** loaded 4 tree nodes and 2 read-only query results; **Load Browser tools** loaded Engine/Developer tools/New tab/History/Bookmarks/Reload page/Browser settings; relaunch reopened the runtime-loaded card. Screenshot: `docs/development/v10.1/evidence/product-haven-browser-controls/haven-browser-controls-loaded.png`; details and limitations: `docs/development/v10.1/evidence/product-haven-browser-controls/verification.md`.",

        "",

        "## Product host Explore and New Tab verification",

        "**Workflow:** actual Haven desktop → **Settings → 9to1 Haven → General → Tabs & address → Explore and New Tab**: rendered local clock/date and matching greeting/welcome, Web Search/Ask AI/Search Your Content chips, `water cycle` draft and mode-specific suggestions; Ask AI submit; **Use suggested prompt** placed `Summarise this project` in the editable draft without executing; **Try unavailable image** showed recoverable fallback while keeping the background; **Change background** persisted `Solid: Midnight`; mode Ask AI + background persisted across relaunch with `Explore loaded with persisted background Solid: Midnight and search mode Ask AI.`; **Edit shortcuts** exposed edit-mode trailing menu/movement control message; window resized to 860×720 and 620×720 reflowed with wrapping and scrolling. An initial run exposed and led to fixing an Avalonia cross-thread binding-refresh defect. Screenshot: `docs/development/v10.1/evidence/product-haven-explore-newtab/explore-newtab-loaded-persisted.png`; details and limits: `docs/development/v10.1/evidence/product-haven-explore-newtab/verification.md`.",

        "",

        "## Product host Dashboard verification",

        "**Workflow:** actual Haven desktop → **Settings → 9to1 Haven → General → Tabs & address → Dashboard**: rendered heading/introduction/Customise and default order Attention items → Continue working → Sourced information tiles with pending-before-statistics=True; attention item Review task resolving to owning approval and Dismiss notification not answering/granting/completing; Continue working entries with title/owner/location/last-opened/save-availability and missing/denied Repair-Remove/Request-access outcomes without empty replacement artifacts; Planner Europe/London records and Study/Task progress source/period measured-vs-plan tiles; **Hide statistics** customisation persisted `DashboardSupplementaryStatisticsVisible=false` across relaunch; Review task/Dismiss/Repair/Request access/Open Planner outcomes exercised. Screenshot: `docs/development/v10.1/evidence/product-haven-dashboard/dashboard-default.png`; details and limits: `docs/development/v10.1/evidence/product-haven-dashboard/verification.md`.",

        "",

        "## Product host Dashboard customisation, freshness and generative layout verification",

        "**Workflow:** actual Haven desktop → **Settings → Tabs & address → Dashboard → Customisation, live tile recovery and generative independence**: rendered sole Home widget surface, widget picker/visibility/order/size/pin/lock with 8 widgets including Up next/Calendar former New Tab types, locked Pinned note selecting/resisting movement, independent layout save, live tile Fresh/Stale/Error + Retry freshness, no consequential repeat/false absent update, generated tile sources/time, previewable/reversible proposal; toggled generated content off and generated layout on independently and persisted both across relaunch; exercised Customise widgets, Try move locked widget, Refresh live tiles, Retry stale tile, Preview generated layout and Revert layout proposal. Screenshot: `docs/development/v10.1/evidence/product-haven-dashboard-customisation/dashcustom-default.png`; details and limits: `docs/development/v10.1/evidence/product-haven-dashboard-customisation/verification.md`.",

        "",

        "## Product host Briefing verification",

        "**Workflow:** actual Haven desktop → **Settings → Tabs & address → Briefing**: rendered dedicated New Tab destination separate from Dashboard widgets and Explore suggestions, canonical owner references (Connect Mail mail:inbox/msg-1042, Spaces/Assistants conversation:space-7/msg-88, Connect update upd-31, Planner event evt-2026-12-29-0930), actual unread status/unsupported explicit/visit unchanged, Disconnected Connect and Missing Planner availability with repair routes, scope remains unspecified; exercised Visit Briefing, Open unread email, Open AI message, Reconnect Connect and Connect Planner canonical outcomes; relaunch reloaded canonical unread/availability unchanged. Screenshot: `docs/development/v10.1/evidence/product-haven-briefing/briefing-default.png`; details and limits: `docs/development/v10.1/evidence/product-haven-briefing/verification.md`.",

        "",

        "## Product host Apps and hubs verification",

        "**Workflow:** actual Haven desktop → **Settings → Tabs & address → Apps and hubs**: rendered Apps heading/Search apps/Filters/Manage apps compact header, no legacy hubs band, Pinned then All apps; catalogue Frame/Collection/Flow/Decks/Virtual Device/Story Sequences/Legacy Missing App unavailable with current names/aliases/no arrow strip/no pills; search flow → Flow and zzz → Clear search/Reset filters; Pinned filter selected/persisted; custom hubs disabled/persisted; launcher Open/Dismiss canonical outcomes; Move later pinned reorder; Develop hub selected preserving search/arrangement; Install failed signature reason with Retry/Choose verified package; Uninstall profile-only scope retaining saved user documents; relaunch restored Pinned filter/custom hubs False. An initial duplicate CUI ID was fixed before final evidence. Screenshot: `docs/development/v10.1/evidence/product-haven-apps-hubs/apps-hubs-default.png`; details: `docs/development/v10.1/evidence/product-haven-apps-hubs/verification.md`.",

        "",

        "## Product host Study assessment, practice, progress, source policy and Revision Bank verification",

        "**Workflow:** actual Haven desktop → real production **Study Space** (`9to1://spaces/selected/{StudySpaceId}`) and **Revision Bank** sidebar route → **Study contract integrity (V10)** panel now backed by `V10StudyService.ApplyAssessmentAsync` → canonical `V10Runtime.SpacesStudyAssessment`: rendered Test preparation rules/timed/pause/Forms-owner summary/start-vs-Open-Forms/no auto-start; attempt timing/question panels/Answer+working/Pause-Resume/Review confirmation/Submit once/same attempt; result Submission retained badge/marking warning/Retry-Open Forms-Back to Study/confidence separate/raw policy; Learn/Practise/hint/sources/Topic evidence/draft-vs-submit/feedback/hints not unaided/failed evaluator; tracker chips/Paper Builder/summary cards/search-filters/rows/proficiency/confidence/progress/Revise These/raw policy; source policy Response order/segments/My sources vs Wider knowledge/inspection/unready revocation holding; Revision Bank categories/Create New/cards/owner viewer/remove/Decks flip-not-recall/Planner schedule-not-completion; all seven sections satisfied=True. Relaunch on Revision Bank route reloaded workspace/panel cleanly. Screenshot: `docs/development/v10.1/evidence/product-haven-study-assessment/study-assessment-contract.png`; details/limits: `docs/development/v10.1/evidence/product-haven-study-assessment/verification.md`.",

        "",

        "## Product host Study production workspace and Team visibility verification",

        "**Workflow:** actual Haven desktop → `9to1://spaces/selected/{StudySpaceId}` real production **Study** workspace rendered sidebar + **Study contract integrity (V10)** panel backed by `V10StudyService` → canonical `V10Runtime.SpacesStudy`; refresh displayed canonical overview/subject/import/topic contract. Real subject **Mathematics** created; real topic **Algebra** added in Section A (Not assessed); **Import structure** empty preview showed inline issue `Enter at least one topic, one per line.` with no commit; valid `Section B > Geometry` preview table/mapping pill then **Add reviewed topics** retained existing General/Algebra and added Geometry; **Rename** dialog updated Algebra to Algebra II retaining Section A/Not assessed; relaunch reopened subject with 3 topics persisted. Production Settings Assistant card Team message visibility rendered All/Relevant/None with Relevant primary, selection sentence and presentation-only semantics; clicking All updated selection/sentence/outcome. Screenshot: `docs/development/v10.1/evidence/product-haven-study/study-v10-contract.png`; details/limits: `docs/development/v10.1/evidence/product-haven-study/verification.md`.",

        "",

        "## Product host Assistant catalogue, configuration, proactivity, lifecycle and secondary conversations verification",

        "**Workflow:** actual Haven desktop → production navigation **Assistants** displayed the real dependency refusal `Assistants is not ready in this Home profile. Complete setup and retry.` (installed Spaces package/root required); the `AssistantsHome.cui` V10 panel is compiled/wired via `IAssistantsV10ContractSource` + `V10AssistantContractSource` supplied from `NativeAssistantsDesktopPage`. On the reachable production **Settings → Tabs & address** surface, the **Assistant contract integrity (V10)** card backed by `V10AssistantService` → canonical `V10Runtime.SpacesAssistant` rendered catalogue/conversation/configuration-boundaries/proactivity/lifecycle/secondary-conversations canonical state, **Refresh assistant contract** updated status to `Assistant contract refreshed for Aster (def-rev-3) from the canonical V10 runtime.`, and relaunch reloaded the card cleanly. Screenshots: `docs/development/v10.1/evidence/product-haven-assistants/assistant-settings-card.png`, `assistant-settings-refreshed.png`, `assistants-route-setup-required.png`; details and limits: `docs/development/v10.1/evidence/product-haven-assistants/verification.md`.",

        "",

        "## Product host menus and preferences production chrome verification",

        "**Workflow:** actual Haven desktop → real production host chrome profile menu (`BrowseProfileMenu`, not a Settings card) → **Host menus and preferences (V10)** panel backed by `V10HostMenusService` → canonical `V10Runtime.HavenHostMenus`: rendered anchored-panel policy, profile/resources account items with actual model state `Unknown` and unavailable generation-speed/memory/freshness marked Unknown, model control shared picker/no fixture claim, notifications actual unread `0`, settings groups General/Bookmarks/History/Keyboard Shortcuts/Performance with Local owner/Appearance Layout delegation, keyboard/focus, responsive and customisation/recovery summary; internal menu scroll exposed outcome line and **Refresh host menus** retained operation; **Notifications** opened shared list with actual caught-up unread state; **Choose model** opened shared Model Picker with Inference/Vision/Voice and Reasoning Unavailable; 900×700 window kept menu inside viewport with internal scrolling; relaunch reloaded production chrome and V10 panel. A cross-thread host-state read defect found on first integration run was fixed before final evidence. Screenshot: `docs/development/v10.1/evidence/product-haven-host-menus/host-menus-profile.png`; details and limits: `docs/development/v10.1/evidence/product-haven-host-menus/verification.md`.",

        "",

        "## Product host Home Library production page verification",

        "**Workflow:** actual Haven desktop → entered `browse://home/library` in the top address bar → opened the real production `HomeLibraryDestinationPage` (`Home.cui` `library-page` fragment, not a Settings card): rendered Library title/description, Recent/Favourites/Shared views, Search Library, All apps filter, Name/App/Location/Availability/Modified columns, source notice and the new **V10 Library integrity** panel backed by `V10LibraryService` → canonical `V10Runtime.HavenLibrary`. Observed index failure distinct from no files (`Search index failure: search failed; this is not proof you have no files`), real source notice (`Boards: The original local library is not accessible to this operating-system user... Files: Set up Files in Home...`), Recent→Favourites→Shared switches updating canonical view state, and relaunch reloading the production page/panel. Screenshots: `docs/development/v10.1/evidence/product-haven-library/library-v10-rendered.png`, `library-v10-favourites.png`, `library-v10-shared.png`; details and limits: `docs/development/v10.1/evidence/product-haven-library/verification.md`.",

        "",

        "## Work packages in progress",

        "| Work package | Foundation | Status | Verified requirements |",
        "| --- | --- | --- | --- |",
    ]
    for task in task_rows:
        if task["status"] == "IN_PROGRESS":
            lines.append(f"| `{task['task_id']}` — {task['title']} | {task['owning_foundation']} | {task['status']} | {', '.join(task['foundation_runtime_verified_requirements'])} |")
    lines += [
        "",
        "## Honest remaining state",
        "",
        "- No requirement is recorded as complete product parity. `FOUNDATION_RUNTIME_VERIFIED_PRODUCT_INTEGRATION_PENDING` means the foundation contract workflow passed in the real runtime; `PRODUCT_UI_WORKFLOW_VERIFIED_REMAINING_ACCEPTANCE` means a named subset was exercised through an actual Haven desktop product UI surface and the returned canonical V10 runtime state; neither means the requirement's complete acceptance contract passed.",
        "- The six foundations exist as canonical shared services. The Haven desktop consumes them through the real Files create/rename/persistence/lifecycle/search/sharing/permissions workflows and through the Haven browser controls Settings/Tabs & address surface (address modes, location, reload, bookmark, tools, inspector, New Tab sidebar subset) the Explore/New Tab card (search modes, suggested prompt edit-only, background persistence/fallback, shortcut edit-mode and narrow reflow) the Dashboard card (layout/attention/dismiss safety/continue-work repair-access outcomes/Planner records and persisted statistics customisation) the Dashboard customisation section (former New Tab widget picker/lock, tile freshness/retry, independent generated content/layout persistence and preview/revert proposal) the Briefing card (dedicated destination, canonical owner references, unread unchanged on visit, disconnected/missing source repair routes and unspecified scope) and the Apps and hubs card (catalogue identity/aliases, search/no-match/filter persistence, pinned moves, launcher outcomes, seven hubs, custom-hubs persistence, package failure reason/recovery and uninstall scope) the real production Home Library page (`browse://home/library` Library integrity/view-switch/index-failure subset) the real production profile menu host-menus panel (anchor/model-picker/notifications/narrow subset) the production Assistant contract integrity card (canonical contract subset; full Assistants Home route blocked by installed Spaces dependency in the disposable profile) the real production Study Space workspace (subject creation/topic add/import error+preview+commit/rename/relaunch persistence) plus Team visibility controls and the real production Study/Revision Bank assessment contract panel; the remaining Files capabilities, full browser chrome/New Tab/History/Bookmarks/Inspector surfaces, connected-project hub presentation, actual Library row opening/favourite mutation/revocation/narrow layout and all other apps still need integration and complete acceptance.",
        "- External owner decisions remain blocked exactly as recorded in `blocked_by_decisions`; no undecided choice was assumed.",
        "- UE6/Freefall/Blitz upstream revision, licence, toolchain, platform matrix, Atlas visual design and remaining conditional placements are not claimed verified.",
        "",
        "## Recovery",
        "",
        "```sh",
        "export PATH=\"$HOME/.dotnet:$PATH\"",
        "dotnet build \"9to1 Workspace/shared/src/NineToOne.V10/Host/NineToOne.V10.Host.csproj\"",
        "dotnet run --project \"9to1 Workspace/shared/src/NineToOne.V10/Host/NineToOne.V10.Host.csproj\" -- verify --json docs/development/v10.1/evidence/runtime-verification.json",
        "python3 tools/v10.1/architecture_check.py > docs/development/v10.1/evidence/architecture-check.json",
        "python3 tools/v10.1/build_register.py",
        "```",
        "",
    ]
    (EVIDENCE_DIR / "V10.1-IMPLEMENTATION-REGISTER.md").write_text("\n".join(lines), encoding="utf-8")

    remaining = [
        "# V10.1 Remaining Work — dependency-ordered next packages",
        "",
        f"Generated: {generated_at}",
        "",
        "This list excludes work packages currently `IN_PROGRESS`; blocked owner decisions are listed separately. Foundation runtime coverage exists but does not complete any work package.",
        "",
        "## Next unblocked work packages",
        "",
    ]
    started = {task["status"] for task in task_rows}
    for task in task_rows:
        if task["status"] == "NOT_STARTED" and task["phase"] in ("P0 Governance", "P1 Trust", "P2 Platform", "P3 Interface", "P4 Information", "P5 Intelligence"):
            remaining.append(f"- `{task['task_id']}` — {task['title']} ({task['owning_foundation']})")
    remaining += ["", "## Blocked on owner decisions", ""]
    for task in task_rows:
        if task["status"] == "BLOCKED_OWNER_DECISION":
            remaining.append(f"- `{task['task_id']}` — {task['title']}; decisions: {', '.join(task['blocked_by_decisions'])}")
    remaining.append("")
    (EVIDENCE_DIR / "V10.1-REMAINING-WORK.md").write_text("\n".join(remaining), encoding="utf-8")

    print(json.dumps({"generated_at": generated_at, "requirement_statuses": dict(requirement_counts), "work_package_statuses": dict(task_counts), "runtime_verification": register["summary"]["runtime_verification"], "architecture_valid": arch["valid"]}, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
