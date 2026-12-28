# Retired owner guard (28 December 2026)

Review branch based on `7d2ad20f9748c3dbf8ebdcbb25b3914b57d6cf6c` (private consolidated migration candidate, not main). The existing surface conformance comparator measured aggregate foreign markup counts and omitted the path set-difference if the total stayed equal or shrank. That allowed a new HUI/AXAML file to replace an existing markup file without reporting a breach. Recording a new baseline could also absorb a violation.

The existing `eng/spec-coverage/surface_conformance.py` now checks the exact foreign path additions regardless of count, refuses to record a baseline that admits new or previously retired owners, and reads an explicit `retired_surface_owners.json` tombstone list of audited obsolete internal Files, Planner, Team Chat/input and Write helper identities. It checks both their exact source paths and their unambiguous symbol references in first-party source/build-resource files. Existing donor/fixture exclusions and genuine shared CUI infrastructure remain; this is not an indiscriminate framework or legacy platform ban. Retirements should be added only after callers migrate and actual route interactions, data and platform boundaries are verified.

## Actual static CLI verification

On this isolated checkout, with the old baseline unchanged:
- Normal `check`: exit 0, own CUI 128 (baseline 73), donor mirror 1784 (1784), foreign markup 90 (93), shell 52.
- Temporarily substitute one different synthetic HUI path for an existing measured AXAML path (same total): actual `check` exits 1 and identifies the new path; `record --reason ...` also exits 1 and leaves the baseline bytes unchanged.
- Temporarily reintroduce the exact retired `PlanPage.axaml` path and a synthetic source reference to `FilesNativeWindowSession`: actual `check` exits 1 and identifies both. Removed both temporary fixtures immediately and restored the moved file; clean `check` exit 0 again.
- `git diff --check` clean. No application code-test suites added or run. Existing gate still invokes this actual CLI.

This checks static source/path invariants only. It does not prove platform parity, prevent arbitrary renamed duplicate implementations, guarantee future PR reviewers cannot undo the guard, or prove runtime route ownership. Pair it with the admitted metadata-only mounted-route receipt and actual navigation/cold reopen on each supported platform and package. Do not edit the baseline or retirement list merely to silence a breach. Old-package-to-new-package disposable migration proof remains separate from same-build cold restart evidence.
