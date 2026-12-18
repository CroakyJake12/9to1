# ALORA independent UI/UX acceptance worker

ALORA is a separate persistent worker, not a DeepSeek subagent. It owns UI/UX acceptance for V10.1 surfaces and fixes UI/UX defects centrally using the shared 9UI/CUI foundations. It runs against the owner-configured ALORA model only and never falls back to another provider.

## Runtime identity

| Item | Value |
| --- | --- |
| Gateway | `http://127.0.0.1:18740/v1` |
| Model | `qwen3.8-flash-next-alora-multimodal-rtx-20261128` |
| Active adapter | `alora-multimodal-0dca10a9cb13` |
| Service | `alora-worker.service` (systemd user unit) |
| Persistent instance/session | durable `meta.instance_id` reported by `aloractl.py status`; survives worker restarts |
| Durable state | `~/.local/state/9to1/alora/worker.sqlite3` |
| Isolated worktree | `/tmp/opencode/alora-workspace` |
| Task branch | `alora/task-<task-id>` based on `v10.1-shared-foundations` |
| Private display | `:99` (Xvfb 1600x1100 + Openbox; shared `:0` is never used) |
| Disposable Haven profile | `/tmp/opencode/alora-haven-profile` |
| Fixture workspace | `/tmp/opencode/alora-files-workspace` |
| Evidence | worktree `docs/development/v10.1/evidence/alora/<task-id>/` |
| API key | read in-process from the owner credential file; never logged or passed to the model |

The worker calls the Dulche loopback gateway directly. If the model is unloaded, it requests a load through the owner `dulchectl.py` and waits for the exact model id. It does not substitute another model.

## Start, stop, and monitor

```sh
# One-time install/refresh and start
cp tools/alora/alora-worker.service ~/.config/systemd/user/alora-worker.service
systemctl --user daemon-reload
systemctl --user enable --now alora-worker.service

# Health and current status
systemctl --user status alora-worker.service --no-pager
python3 tools/alora/aloractl.py status
python3 tools/alora/aloractl.py health

# Live progress
python3 tools/alora/aloractl.py list
python3 tools/alora/aloractl.py show <task-id>
journalctl --user -u alora-worker.service -f
```

The service has `Restart=always`. A heartbeat/event is written to SQLite on every start, model load, task claim, step, checkpoint, escalation and finish. A monitor can alert on `python3 tools/alora/aloractl.py health`: `running > 0` with a stale task `updated_at`/last event or no worker heartbeat indicates a stall. A separate optional timer can run `health`; the lead checks progress about every 10–15 minutes and at every milestone or notification.

## Durable task queue and checkpoints

Tasks are SQLite rows in `tasks`, with independent per-task conversations in `messages` (`active=1` is the live context), tool ledger in `tool_calls`, timeline in `events`, checkpoints in `checkpoints`, separate surface statuses in `surfaces`, and acceptance feedback in `feedback`.

- `queued` → claimed by the worker → `running`.
- `completed` / `awaiting_feedback` / `needs_lead` are final for that run; `resume <task-id>` makes a handed-back task `running` again from its persisted step and conversation.
- Surface statuses are deliberately separate: `not_started`, `implementation_complete`, `awaiting_ui_ux_acceptance`, `acceptance_in_progress`, `changes_required`, `accepted`, `regression_detected`.
- Each task step is checkpointed; the model conversation is persisted before tool execution. After a worker restart, unmatched tool calls are recovered. Read-only calls retry; an interrupted mutating call is handed back to the model with an explicit instruction to inspect state before retrying, so side effects are not silently duplicated.
- The active conversation is compacted with ALORA itself when estimated context approaches 300k tokens or the endpoint reports a context-length error. The summary is checkpointed and the original messages stay archived (`active=0`).
- Endpoint interruptions, transient HTTP failures and unloaded models are retried with backoff; the task remains `running` and resumable rather than being marked failed.

## Notification and first assignment

`enqueue` is the notification mechanism. It records surface id, requirements, workflows, build/base commit and prompt, prints the task id and evidence path, and the running service claims it automatically.

```sh
python3 tools/alora/aloractl.py init   # also creates the initial surface statuses
python3 tools/alora/aloractl.py enqueue \
  --title "Accept Files V10 sharing and search surfaces" \
  --surface files.sharing \
  --requirements V10-ADD-019 V10-020 V10-038 \
  --workflows "Inspect Files sharing access panel" "Grant and revoke V10 access" "Exercise canonical search for owner, granted and ungranted principals" \
  --prompt-file /tmp/opencode/alora-task-1.md
```

Initial surface statuses are `awaiting_ui_ux_acceptance`, not `accepted`, because previous lead UI evidence is not ALORA's independent acceptance. The first surface assigned to ALORA is `files.sharing`, with `files.search` and `files.lifecycle` queued as separate acceptance surfaces alongside it.

## Worker tools

ALORA has repo read/write/edit/search, V10 spec lookup, a worktree-rooted shell with a 900s cap, and real computer use:

- `desktop_screenshot` captures actual X11 pixels from `:99`.
- `desktop_act` injects visible input with `xdotool` and immediately returns the actual post-action screenshot as an image to the model.
- `haven_launch` launches the Release Haven build from the isolated worktree with the disposable profile; `reset_profile=true` is available when a clean profile is needed. It never touches the main checkout. The worker points `DBUS_SESSION_BUS_ADDRESS` at a dead private socket so Avalonia falls back to its in-process GTK folder picker on `:99`; the user's session portal runs on shared display `:0` and is deliberately never contacted.
- `surface_set`, `progress_update`, `escalate_to_lead` and `finish_task` record status, checkpoint progress, escalate architectural/backend deficiencies, and finish with an explicit acceptance decision.

The worker's system prompt forbids claiming acceptance from compilation, headless checks or screenshots alone. A surface can be `accepted` only after the expected UI workflow has been exercised through visible controls and the result observed.

## Controlled integration

All product edits happen on the task branch in the isolated worktree. `finish_task` commits the worktree changes (including evidence) and sets `integration_state=ready_for_review` for an accepted task. The lead reviews the branch/evidence and integrates only with a clean main checkout and a fast-forward:

```sh
python3 tools/alora/aloractl.py integrate <task-id>          # inspect plan
python3 tools/alora/aloractl.py integrate <task-id> --apply  # fast-forward only
```

Integration refuses if the task is not `accepted`, the named surface is not `accepted`, the main checkout is dirty or on another branch, or main has moved since the task's base. The ALORA branch must be re-based and re-accepted before integration in that case.

## Recovery playbook

1. `systemctl --user status alora-worker.service` and `aloractl.py status`.
2. If the model is not loaded, the worker requests it again; confirm `/v1/models` contains only the exact ALORA id before continuing.
3. If a task is `needs_lead`, inspect `show <task-id>`, read its evidence/commit, and either `resume <task-id>` or `feedback`/`set-surface`/`integrate`.
4. If the private GUI is stuck, restart the worker or use the worktree's `haven_launch` tool / task resume. Never use display `:0`.
5. If the worktree has partial work from an interrupted task, `resume` keeps it; a new task resets the task branch to the base and cleans untracked files.

## Shared collaboration register

DeepSeek, Gemini and ALORA share one persistent live register at `~/.local/state/9to1/coordination/surface-defect-register.json` (mode 600, atomic locked writes). Operator CLI: `python3 tools/v10.1/worker_coordination.py show|worker|surface|notify|defect-add|defect-update|sync-alora|snapshot`.

- ALORA syncs its SQLite surface statuses into the register and records notifications on assignment, task start, finish and integration.
- ALORA has `register_defect_add` and `register_defect_update` tools; every defect carries surface, severity, owner, status, evidence and task id.
- Gemini's current ownership (broad `FilesBrowser.cui`, Home, Spaces, theme and CUI runtime changes in `uiux/v10.1-remediation-20261218`) is recorded in the register. ALORA reads it before editing shared files and must not duplicate or overwrite Gemini's work; shared-foundation conflicts are coordinated through the register and lead integration.
- A readable snapshot is mirrored to `docs/development/v10.1/SURFACE-DEFECT-REGISTER.json` and `.md` for durable evidence.

## Safety and ownership rules

- Shared display `:0` is rejected by the computer-use layer.
- Shell commands cannot reference the credential directory or key file name.
- API keys are never put in the unit, database, prompts, events or logs.
- ALORA fixes UI/UX defects centrally; architectural/backend deficiencies are escalated to DeepSeek with evidence rather than hidden or worked around.
- No ALORA claim upgrades a full V10 work package or product parity by itself; the generated V10.1 register remains the evidence authority.
