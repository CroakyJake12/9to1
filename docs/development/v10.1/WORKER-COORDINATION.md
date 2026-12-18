# V10.1 worker coordination

**Workers:** DeepSeek (lead engineer), Gemini 4 Helium (UI/UX engineer), ALORA (persistent UI/UX acceptance and remediation).

## Shared live register

Path: `~/.local/state/9to1/coordination/surface-defect-register.json`  
Lock: `surface-defect-register.lock` (exclusive `flock`, atomic replace, mode 600).  
CLI: `python3 tools/v10.1/worker_coordination.py`

The register is outside all git worktrees so each worker reads and writes the same live state. A durable snapshot is mirrored to `docs/development/v10.1/SURFACE-DEFECT-REGISTER.json` and `.md`.

The register contains:

- `workers`: role, status, worktree, branch, focus, ownership and notes.
- `surfaces`: separate implementation/acceptance status per surface, requirement ids, workflows, evidence, commit and owner.
- `defects`: id, surface, summary, severity, owner, status (`open`, `in_progress`, `fixed`, `verified`, `escalated`), evidence, task id and history.
- `notifications`: sender, recipients, surface, requirements, workflows, commit, build and message; used whenever a surface is implemented or materially updated.

```sh
python3 tools/v10.1/worker_coordination.py show
python3 tools/v10.1/worker_coordination.py notify --sender deepseek --to gemini alora \
  --surface files.sharing --requirements V10-ADD-019 --workflows "Grant and revoke access" \
  --commit <sha> --build "source build" --message "Surface materially updated"
python3 tools/v10.1/worker_coordination.py defect-add --surface files.sharing \
  --summary "..." --severity medium --owner alora --evidence <path>
python3 tools/v10.1/worker_coordination.py defect-update D-0001 --status fixed --note "..."
python3 tools/v10.1/worker_coordination.py snapshot
```

## Ownership and integration

- Each worker edits only its isolated worktree/branch.
- Gemini currently owns broad UI/UX remediation changes in `uiux/v10.1-remediation-20261218` (`Files/NativeUI/UI/FilesBrowser.cui`, Home/Spaces CUI, shared theme and CUI runtime files). ALORA checks the register before touching a shared file and does not duplicate those changes.
- ALORA owns UI/UX acceptance and directly fixes UI/UX defects using shared 9UI/CUI foundations; architectural/backend deficiencies are recorded and escalated to DeepSeek with evidence.
- ALORA branches are integrated only after its task and named surface are `accepted`, by a clean fast-forward (`tools/alora/aloractl.py integrate <task-id> --apply`). If main moved, the branch is re-based and re-accepted before integration.
- Lead checks both workers approximately every 10–15 minutes and at milestones, detects stalls/conflicting changes/unaddressed blockers, and intervenes without micromanaging normal work.
- Gemini and ALORA may independently review each other's accepted work where valuable, but a surface is not held in an endless review loop once its required workflows and defects are genuinely verified.

## Notification discipline

Whenever a surface is implemented or materially updated, notify the other UI worker and lead with its id, requirements, commit/build, evidence and expected workflows. ALORA does this automatically on assignment, task start, finish and integration, and through its shared-register defect tools.
