#!/usr/bin/env python3
"""Read-only private sprint preflight and immutable branch-delta review.

Complements the established development workflow; never authorizes a merge or
claims production qualification. The existing --root worker sweep is retained.
"""

from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys


SCHEMA_VERSION = 1
PRIVATE_URLS = {
    "https://github.com/CroakyJake12/9to1-overnight-recovery-20261126.git",
    "https://github.com/CroakyJake12/9to1-overnight-recovery-20261126",
    "git@github.com:CroakyJake12/9to1-overnight-recovery-20261126.git",
}
WORKERS = ("thunder", "independence", "spaces", "build", "games", "work-organise", "cui", "haven")
SERVICE = "eng/dulche/service/"
SHARED = "9to1 Workspace/shared/"
DESKTOP = SHARED + "src/Haven.Desktop/"

# Review routing only: explicit current coordination decisions can supersede it.
OWNER_PREFIXES = {
    "thunder": ("9to1 Models/", "eng/dulche/vendor/", SERVICE + "gpu_", SERVICE + "pooled_",
                SERVICE + "v100_", SERVICE + "volta_", SERVICE + "alora_", SERVICE + "training_"),
    "independence": (SERVICE + "swarm", SERVICE + "agent", SERVICE + "rag", SERVICE + "task_schedules",
                     SHARED + "src/Haven.Application/Execution/", "9to1 Workspace/Dev/Autonomous/"),
    "spaces": ("9to1 Workspace/Spaces/", "9to1 Workspace/Assistants/",
               DESKTOP + "Services/Spaces", DESKTOP + "Views/Pages/Chat/"),
    "build": ("9to1 Workspace/Dev/", "9to1 Workspace/Sites/", "9to1 Workspace/Data/",
              "9to1 Workspace/Stacks/", DESKTOP + "Services/Build", DESKTOP + "Services/Developer",
              DESKTOP + "Views/Pages/Development/"),
    "games": (SHARED + "src/Haven.Application/Games/", SHARED + "src/Haven.Core/Games/",
              SHARED + "src/Haven.Infrastructure/Games/", DESKTOP + "Views/Pages/Games/",
              DESKTOP + "Services/Games"),
    "work-organise": tuple("9to1 Workspace/" + name + "/" for name in
                           ("Write", "Present", "Boards", "Canvas", "Flow", "Cards", "Mail", "Planner", "Files", "Automations")),
    "cui": ("framework/CUI/", SHARED + "src/Haven.UI/", SHARED + "src/Haven.SharedHeader/"),
    "haven": ("9to1 Workspace/Home/", "eng/development/", SHARED + "src/Haven.Infrastructure/Persistence/"),
    "integration": ("docs/sprint/coordination", "docs/sprint/integration",
                    "eng/development/sprint_integration_preflight.py",
                    "eng/development/test_sprint_integration_preflight.py"),
}
SHARED_PREFIXES = {
    "native composition and registration": (DESKTOP + "App.", DESKTOP + "Services/NativeAppContentRegistry"),
    "production model and run protocol": (DESKTOP + "Services/DulcheLocalClient", DESKTOP + "Services/DulcheSocketModelProvider",
                                          SERVICE + "daemon.py", "9to1 Workspace/Dev/Autonomous/IDeveloperModelGateway.cs",
                                          "9to1 Workspace/Dev/Autonomous/DulcheUnixSocketGateway.cs"),
    "authenticated app lifecycle": (DESKTOP + "Services/BuildBrowseAppContentFactory.cs",
                                    DESKTOP + "Services/GamesBrowseAppContentFactory.cs",
                                    DESKTOP + "Services/SpacesBrowseAppContentSession.ClosePreparation.cs"),
    "persistent paths, settings and migrations": (SHARED + "src/Haven.Application/Abstractions.cs",
                                                 SHARED + "src/Haven.Application/VersionedAtomicSettingsStore",
                                                 DESKTOP + "Services/UserPreferencesService",
                                                 SHARED + "src/Haven.Infrastructure/Persistence/SQLite/"),
    "CUI and native build dependencies": ("framework/CUI/", DESKTOP + "Haven.Desktop.csproj",
                                          SHARED + "src/Directory.Packages.props", "global.json", "NuGet.Config"),
    "Work and Spaces content rendering": (DESKTOP + "Services/BoardsRichDocument",
                                          DESKTOP + "Services/BoardsWritableRichDocument",
                                          DESKTOP + "Views/Pages/Chat/ChatGenUiSurfaceMount.cs",
                                          DESKTOP + "HavenUI/GenerativeUi/",
                                          SHARED + "src/Haven.Application/GenerativeUi/"),
}


class InspectionError(Exception):
    """A bounded inspection failed; no mutation was attempted."""


def decode(raw: bytes) -> str:
    # JSON escapes retain unusual Git path bytes instead of replacing or dropping them.
    return raw.decode("utf-8", errors="surrogateescape")


class Repository:
    def __init__(self, directory: str):
        self.path = Path(directory).resolve(strict=True)
        if not self.path.is_dir():
            raise InspectionError("--repo must name a Git repository directory")
        self.env = os.environ.copy()
        for key in ("GIT_DIR", "GIT_COMMON_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY",
                    "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_NAMESPACE", "GIT_EXTERNAL_DIFF"):
            self.env.pop(key, None)
        self.env.update(GIT_OPTIONAL_LOCKS="0", GIT_TERMINAL_PROMPT="0", GIT_NO_LAZY_FETCH="1",
                        GIT_NO_REPLACE_OBJECTS="1", LC_ALL="C")
        self.bare = self.git("rev-parse", "--is-bare-repository").stdout.strip() == b"true"

    def git(self, *args: str, allowed: tuple[int, ...] = (0,)) -> subprocess.CompletedProcess:
        command = ["git", "--no-optional-locks", "--no-replace-objects", "-c", "core.fsmonitor=false",
                   "-c", "core.untrackedCache=false", *args]
        try:
            result = subprocess.run(command, cwd=self.path, env=self.env, capture_output=True, timeout=30)
        except (OSError, subprocess.TimeoutExpired) as error:
            raise InspectionError(f"Git inspection could not finish: {error}") from error
        if result.returncode not in allowed:
            detail = decode(result.stderr).strip()[:2000]
            raise InspectionError(f"git {args[0]} failed ({result.returncode}): {detail}")
        return result

    def resolve(self, ref: str) -> dict:
        if not ref or "\0" in ref:
            raise InspectionError("Refs must be nonempty and contain no NUL bytes")
        try:
            sha = decode(self.git("rev-parse", "--verify", "--end-of-options", ref + "^{commit}").stdout).strip()
        except InspectionError as error:
            raise InspectionError(f"Cannot resolve commit ref {ref!r}: {error}") from error
        if not re.fullmatch(r"(?:[0-9a-f]{40}|[0-9a-f]{64})", sha):
            raise InspectionError(f"Ref {ref!r} did not resolve to exactly one commit")
        return {"requested_ref": ref, "commit": sha}

    def ancestry(self, base: str, head: str) -> dict:
        result = self.git("merge-base", "--all", base, head, allowed=(0, 1))
        bases = sorted(decode(result.stdout).split())
        if not bases:
            relation = "unrelated"
        elif len(bases) != 1:
            relation = "ambiguous_merge_bases"
        elif base == head:
            relation = "equal"
        elif bases == [base]:
            relation = "base_is_ancestor"
        elif bases == [head]:
            relation = "head_is_ancestor"
        else:
            relation = "diverged"
        return {"relation": relation, "merge_bases": bases,
                "blocks_ancestry_admission": relation in ("unrelated", "ambiguous_merge_bases")}

    def changes(self, base: str, head: str, declared_owner: str | None) -> list[dict]:
        raw = self.git("diff-tree", "--no-commit-id", "--raw", "-r", "-z", "--no-abbrev",
                       "--no-renames", "--no-ext-diff", "--no-textconv", base, head, "--").stdout
        entries = raw.split(b"\0")
        if entries[-1] != b"" or (len(entries) - 1) % 2:
            raise InspectionError("Unexpected NUL-delimited Git diff output")
        changes = []
        for index in range(0, len(entries) - 1, 2):
            header, path = entries[index], decode(entries[index + 1])
            fields = header.lstrip(b":").split()
            if not header.startswith(b":") or len(fields) != 5 or not path:
                raise InspectionError("Unexpected raw Git diff record")
            old_mode, new_mode, old_id, new_id, status = map(decode, fields)
            owners = sorted(owner for owner, prefixes in OWNER_PREFIXES.items() if path.startswith(prefixes))
            hotspots = sorted(label for label, prefixes in SHARED_PREFIXES.items() if path.startswith(prefixes))
            changes.append({"path": path, "change": status,
                            "before": object_record(old_mode, old_id), "after": object_record(new_mode, new_id),
                            "suggested_owners": owners, "shared_hotspots": hotspots,
                            "declared_owner_matches": None if declared_owner is None else declared_owner in owners})
        return sorted(changes, key=lambda row: row["path"])

    def worktree(self) -> dict:
        if self.bare:
            return {"available": False, "reason": "bare_repository"}
        raw = self.git("status", "--porcelain=v1", "-z", "--untracked-files=all", "--ignore-submodules=none").stdout
        rows, entries, index = [], raw.split(b"\0"), 0
        while index < len(entries) - 1:
            entry = entries[index]
            if len(entry) < 4 or entry[2:3] != b" ":
                raise InspectionError("Unexpected NUL-delimited Git status output")
            code = decode(entry[:2])
            row = {"status": code, "path": decode(entry[3:])}
            index += 1
            if "R" in code or "C" in code:
                if index >= len(entries) - 1:
                    raise InspectionError("Incomplete Git status rename record")
                row["original_path"] = decode(entries[index])
                index += 1
            rows.append(row)
        tracked = sum(row["status"] != "??" for row in rows)
        untracked = sum(row["status"] == "??" for row in rows)
        return {"available": True, "tracked_dirty": tracked > 0, "untracked_present": untracked > 0,
                "tracked_entry_count": tracked, "untracked_entry_count": untracked, "entries": rows,
                "submodule_worktrees": "Git status indicators; nested paths not enumerated", "ignored_files": "not inspected"}


def object_record(mode: str, object_id: str) -> dict | None:
    if mode == "000000":
        if set(object_id) != {"0"}:
            raise InspectionError("Absent Git object has a nonzero identity")
        return None
    if not re.fullmatch(r"(?:[0-9a-f]{40}|[0-9a-f]{64})", object_id):
        raise InspectionError("Unexpected Git object identity")
    return {"mode": mode, "object_id": object_id, "object_type": "commit" if mode == "160000" else "blob"}


def inspect_delta(repository: Repository, base_ref: str, head_ref: str,
            comparisons: list[tuple[str, str]], owner: str | None) -> dict:
    base, head = repository.resolve(base_ref), repository.resolve(head_ref)
    resolved = [(label, repository.resolve(ref)) for label, ref in comparisons]
    ancestry = repository.ancestry(base["commit"], head["commit"])
    changes = repository.changes(base["commit"], head["commit"], owner)
    by_path = {row["path"]: row for row in changes}
    overlaps, branches = [], []
    blocked = ancestry["blocks_ancestry_admission"]
    for label, other in resolved:
        relation = repository.ancestry(base["commit"], other["commit"])
        other_changes = repository.changes(base["commit"], other["commit"], None)
        blocked |= relation["blocks_ancestry_admission"]
        common = []
        for row in other_changes:
            if row["path"] in by_path:
                candidate = by_path[row["path"]]
                common.append({"path": row["path"], "candidate_change": candidate["change"],
                               "comparison_change": row["change"], "same_postimage": candidate["after"] == row["after"],
                               "candidate_after": candidate["after"], "comparison_after": row["after"]})
        overlaps.append({"label": label, "paths": common})
        branches.append({"label": label, **other, "ancestry": relation,
                         "changed_path_count": len(other_changes), "overlap_count": len(common)})
    return {"schema_version": SCHEMA_VERSION, "status": "blocked" if blocked else "review_required",
            "repository": str(repository.path), "base": base, "head": head, "ancestry": ancestry,
            "declared_owner": owner, "ownership_rules": "built-in review routing; current coordination takes precedence",
            "delta_semantics": "explicit base tree to head tree; not branch-exclusive commits",
            "rename_detection": "disabled; moves appear as deletion and addition",
            "changes": changes, "comparisons": branches, "overlaps": overlaps,
            "worktree": repository.worktree(), "merge_authorized": False, "production_qualified": False,
            "limitations": ["Refs are resolved once; all comparisons then use immutable commit IDs.",
                            "Path overlap is a review signal, not a proof of a merge conflict or compatibility.",
                            "Working-tree observations are not an atomic snapshot of concurrent edits.",
                            "No builds, test receipt validation, fetch, checkout, index write, merge or deployment is performed."]}


def comparison(value: str) -> tuple[str, str]:
    label, separator, ref = value.partition("=")
    if not separator or not label or not ref or "\0" in value:
        raise argparse.ArgumentTypeError("Use --compare LABEL=COMMIT_REF")
    return label, ref


def optional_revision(repository: Repository, ref: str) -> str | None:
    result = repository.git("rev-parse", "--verify", "--quiet", "--end-of-options", ref + "^{commit}", allowed=(0, 1))
    if result.returncode == 1:
        return None
    sha = decode(result.stdout).strip()
    if not re.fullmatch(r"(?:[0-9a-f]{40}|[0-9a-f]{64})", sha):
        raise InspectionError(f"Ref {ref!r} did not resolve to exactly one commit")
    return sha


def inspect(root, remote="overnight-recovery"):
    """Retain the original private-remote/branch/publication sweep contract."""
    repository = Repository(str(root))
    if remote != "overnight-recovery":
        raise ValueError("Expected the designated private recovery remote")
    for flags in (("--all",), ("--push", "--all")):
        try:
            urls = set(decode(repository.git("remote", "get-url", *flags, remote).stdout).splitlines())
        except InspectionError as error:
            raise ValueError("Private remote identity could not be verified") from error
        if not urls or not urls <= PRIVATE_URLS:
            raise ValueError("Private remote identity could not be verified")
    branch = decode(repository.git("branch", "--show-current").stdout).strip()
    if branch != "sprint/integration":
        raise ValueError("Run from the integration branch, not a worker checkout")
    head = repository.resolve("HEAD")["commit"]
    published = optional_revision(repository, f"refs/remotes/{remote}/sprint/integration")
    # Pin all fetched worker heads before walking their histories.
    candidates = {worker: optional_revision(repository, f"refs/remotes/{remote}/sprint/{worker}") for worker in WORKERS}
    worktree = repository.worktree()
    report = {"schema_version": SCHEMA_VERSION, "head": head, "fetched_integration": published,
              "dirty": bool(worktree.get("entries")), "worktree": worktree,
              "publication_current_at_last_fetch": head == published,
              "publication_destination_verified": True, "qualification": "NOT_ASSESSED",
              "merge_authorized": False, "production_qualified": False, "workers": {},
              "ownership_rules": "built-in review routing; current coordination takes precedence",
              "rename_detection": "disabled; moves appear as deletion and addition",
              "limitations": ["Fetched refs may be stale; this command never contacts a remote.",
                              "No builds, test receipt validation, merge or deployment is performed.",
                              "Working-tree observations can race concurrent edits."]}
    for worker, candidate in candidates.items():
        row = {"head": candidate}
        report["workers"][worker] = row
        if not candidate:
            row["state"] = "MISSING_FETCHED_REF"
            continue
        ancestry = repository.ancestry(head, candidate)
        row["ancestry"] = ancestry
        if ancestry["relation"] == "unrelated":
            row["state"] = "NO_COMMON_ANCESTRY"
            continue
        if ancestry["relation"] == "ambiguous_merge_bases":
            row["state"] = "AMBIGUOUS_MERGE_BASES"
            continue
        base = ancestry["merge_bases"][0]
        row["base"] = base
        if base == candidate:
            row["state"] = "ALREADY_CONTAINED"
            continue
        changes = repository.changes(base, candidate, worker)
        integration_changes = {change["path"]: change for change in repository.changes(base, head, None)}
        row["changes"] = changes
        row["changed_paths"] = [change["path"] for change in changes]
        row["overlap_details"] = [
            {"path": change["path"], "candidate_after": change["after"],
             "integration_after": integration_changes[change["path"]]["after"],
             "same_postimage": change["after"] == integration_changes[change["path"]]["after"]}
            for change in changes if change["path"] in integration_changes]
        row["overlapping_paths"] = [change["path"] for change in row["overlap_details"]]
        row["diff_check_pass"] = repository.git("diff", "--check", "--no-ext-diff", "--no-textconv",
                                                base, candidate, "--", allowed=(0, 1, 2)).returncode == 0
        row["state"] = "REVIEW_REQUIRED"
    return report


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path.cwd(), help="Existing integration checkout; never cloned or fetched")
    parser.add_argument("--base", help="Optional explicit baseline for an additional immutable delta report")
    parser.add_argument("--head", help="Candidate commit/ref; requires --base")
    parser.add_argument("--compare", action="append", default=[], type=comparison, metavar="LABEL=REF",
                        help="Compare another worker with the SAME explicit --base")
    parser.add_argument("--declared-owner", choices=sorted(OWNER_PREFIXES))
    args = parser.parse_args(argv)
    if bool(args.base) != bool(args.head) or ((args.compare or args.declared_owner) and not args.base):
        parser.error("--base and --head must be supplied together; --compare/--declared-owner require both")
    try:
        if len({label for label, _ in args.compare}) != len(args.compare):
            raise InspectionError("Comparison labels must be unique")
        report = inspect(args.root)
        if args.base:
            report["explicit_delta"] = inspect_delta(Repository(str(args.root)), args.base, args.head,
                                                      args.compare, args.declared_owner)
    except (InspectionError, OSError, ValueError) as error:
        parser.exit(2, f"Integration preflight refused: {error}\n")
    print(json.dumps(report, indent=2, ensure_ascii=True))
    if report["dirty"] or not report["publication_current_at_last_fetch"]:
        return 2
    if (report.get("explicit_delta", {}).get("status") == "blocked" or
            any(row["state"] in ("NO_COMMON_ANCESTRY", "AMBIGUOUS_MERGE_BASES") for row in report["workers"].values())):
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
