# ALORA independent persistent worker — activation

**Activated:** 2026-12-18T18:45Z
**Worker code and operator CLI:** `tools/alora/` (`alora_worker.py`, `alora_computer.py`, `aloractl.py`, `alora-worker.service`)
**Base commit:** `16b584f80` (`v10.1-shared-foundations`)

## Persistent identity and endpoint

| Item | Value |
| --- | --- |
| Persistent instance/session id | `35900d9cc67141fc8043aac6fb1679e1` |
| Worker service | `alora-worker.service` (systemd user unit, `enabled`, `Restart=always`) |
| Worker PID at activation | `1977138` |
| Gateway | `http://127.0.0.1:18740/v1` |
| Model | `qwen3.8-flash-next-alora-multimodal-rtx-20261128` |
| Active adapter (owner-verified) | `alora-multimodal-0dca10a9cb13` |
| Model state at activation | loaded; gateway `/v1/models` lists only the exact ALORA id |
| API key location | owner credential file read in-process; not logged or passed to the model |

The worker never substitutes another model. If the ALORA model is unloaded it requests a load through the owner `dulchectl.py` and waits for the exact id before continuing.

## Monitoring mechanism

- `systemctl --user status alora-worker.service` shows the persistent process.
- `python3 tools/alora/aloractl.py status` reports `meta.instance_id`, worker PID, heartbeat age, exact model availability, running task step/progress and separate surface statuses.
- `journalctl --user -u alora-worker.service -f` shows live worker events without secrets.
- SQLite `events`, `checkpoints`, `tool_calls` and `messages` retain the independent per-task conversation and timestamps.
- Lead check cadence: about every 10–15 minutes and at every milestone, notification, commit or surface status change; intervene on a stale heartbeat, unreachable model, repeated endpoint errors or a `needs_lead` task without micromanaging normal steps.

## Durable task queue and workspace

- Queue/state database: `~/.local/state/9to1/alora/worker.sqlite3` (`tasks`, `messages`, `tool_calls`, `events`, `checkpoints`, `surfaces`, `feedback`, `meta`).
- Service polls automatically every 4 seconds. A queued task is claimed, gets its own conversation `task_id`, and runs on branch `alora/task-<task-id>`.
- Isolated worktree: `/tmp/opencode/alora-workspace`, created from `v10.1-shared-foundations`; the main checkout is never edited by ALORA.
- Product work and visual evidence are committed on the task branch after `finish_task`. The lead integrates only with `aloractl.py integrate <task-id> --apply`, which refuses unless the task and surface are accepted, the main checkout is clean on `v10.1-shared-foundations`, and integration is a fast-forward from the task's base.

## Recovery mechanism

- Every ALORA message, step, checkpoint and tool call is persisted in SQLite before/after execution.
- After a worker restart or endpoint interruption, a `running` task resumes from its persisted step and conversation. Read-only tool calls retry; an interrupted mutating call is handed back to the model with an instruction to inspect state before retrying, avoiding silent duplicate side effects.
- Conversation context is compacted by ALORA itself at the configured threshold or on a context-length error; the summary is checkpointed and original messages remain archived in the database.
- Transient endpoint/HTTP failures retry with backoff. An unloaded model is reloaded explicitly; tasks stay resumable rather than being marked failed.
- `aloractl.py resume <task-id>` resumes a task that was handed to the lead after a blocking escalation or step budget.
- The private GUI (Xvfb 1600x1100 + Openbox on `:99`) is isolated from shared display `:0`; the worker refuses `:0`. `haven_launch` launches the Release build from the isolated worktree with the disposable ALORA profile.

## Surface ownership at activation

Separate surface statuses are recorded in `surfaces`, initially `awaiting_ui_ux_acceptance` because prior lead evidence is not ALORA's independent acceptance:

| Surface | Status | Requirements |
| --- | --- | --- |
| `files.sharing` | `awaiting_ui_ux_acceptance` | `V10-ADD-019`, `V10-ADD-020`, `V10-ADD-038` |
| `files.search` | `awaiting_ui_ux_acceptance` | `V10-ADD-019` |
| `files.lifecycle` | `awaiting_ui_ux_acceptance` | `V10-ADD-020`, `V10-ADD-038` |

## First assigned surface

`files.sharing`: Files V10 access-panel sharing grants, revoke and multi-principal canonical search.

Expected visible workflows:

1. Open Files → Boards, select/create a folder, open Details and the V10 access panel.
2. Grant viewer and editor access to `user:second@example.com`; identify the control and confirmation as a first-time user.
3. Revoke the latest grant; confirm the UI reports the revoke.
4. Exercise canonical search for the owner, granted and ungranted principals and inspect the result panel.

ALORA must inspect the actual built UI on `:99`, identify genuine UI/UX defects, fix them centrally using shared 9UI/CUI foundations, rebuild and re-exercise the workflow through visible controls before it can record `accepted`. Architectural/backend blockers must be escalated to the lead with evidence.
