# Manage task inventory and Spaces workbench — product verification

**Date:** 2026-12-22
**Request:** R-0021 / `manage.task-inventory`
**Surface:** `manage.task-inventory`

## Implemented / mounted

- `V10TaskInventoryService` projects canonical `ITaskInventoryService`
  (`rt.TaskInventory`): register, list with read-only filters, open workbench.
- Authored `Views/Pages/TaskInventory/TaskInventory.cui` and
  `TaskInventoryCuiView` (`CuiRichParser` + `CuiSceneHost`).
- Mounted **Manage** top-bar button + `manage.tasks` host in the real production
  shell (`App.UnifiedWorkspaceHost` → `BrowseNativeWorkspace` +
  `BrowseWorkspace.cui`).
- Release build: **Build succeeded, 0 Error(s)** (`/tmp/opencode/build-product-r0021a.log`).

## Real UI verification (synthetic only)

Private Xvfb `:98`; disposable profile
`/tmp/opencode/haven-r0010-profile`; source-built Release binary; synthetic
records only. No real task, schedule, workbench or output was changed.

1. Clicked **Manage** in the real Automations top bar. The authored CUI panel
   rendered with list/filter, open-workbench and register controls; no rows or
   workbench yet. Evidence: `01-panel-list-open-empty.png`.
2. Registered `task-1` with title “Synthetic document review”, objective summary
   “Review the synthetic document”, responsible agent `agent-writer`, state
   `in_progress`, execution location `spaces`, latest activity “Synthetic
   checkpoint saved”, workbench identity blank (canonical
   `spaces-task-task-1`), not scheduled, Goal `goal-1` “Review synthetic
   document” state `active` control `automatic` with completion conditions
   “draft reviewed”, “feedback captured”, Plan `step-1` completed (order 1) and
   `step-2` in_progress (order 2, dependency `step-1`), question `q-1`
   “Which synthetic section needs revision?” answered “Section 2”, history
   `h-1` activity “Started synthetic review”, checkpoint `cp-1` revision `rev-1`
   “Synthetic checkpoint saved” and output `out-1` “Synthetic review card”
   kind `review` reference `synthetic://outputs/review-1` ready `v1`.
   Canonical `info.task-inventory.json` recorded the task and workbench
   `spaces-task-task-1`. Audit `task_inventory.registered`.
   Evidence: `02-task1-registered.png`, `03-task1-registered-fields.png`,
   `info.task-inventory.json`, `audit-actions.txt`.
3. Registered a second owner-scoped task `task-2`: title “Synthetic weekly
   digest”, objective summary “Prepare synthetic weekly digest”, responsible
   agent `agent-digest`, state `scheduled`, execution location `schedule`,
   latest activity “Synthetic schedule ready”, scheduled work `true`, next check
   `2026-12-23T09:00:00Z`, Goal `goal-2` scheduled with conditions “digest
   prepared”, “delivery checked”. Canonical retained both `task-1` and `task-2`
   under workbench `spaces-task-task-2`. Audit `task_inventory.registered`.
   Evidence: `04-task2-registered-scheduled.png`.
4. Clicked **List tasks** with no filters. Canonical list showed 2 of 2 rows;
   UI rows included each task's title, objective summary, responsible agent,
   current state, execution location, latest activity, scheduled flag, next check
   and workbench identity. Evidence: `05-list-all-two-rows.png`.
5. Searched `digest` with no state filter and clicked **List tasks**:
   narrowed to 1 of 2 (`task-2`) without changing any task.
   Evidence: `06-list-search-digest.png`.
6. Searched `review` with state filter `in_progress`: narrowed to 1 of 2
   (`task-1`). Evidence: `07-list-search-and-state-review.png`.
7. Cleared search with state filter `completed`: narrowed to 0 of 2 with no rows.
   Evidence: `08-list-state-completed-none.png`.
8. Opened `task-2`: the workbench displayed scheduled work `true` and next check
   `2026-12-23T09:00:00Z` at `spaces-task-task-2` on surface `spaces`, with
   Goal `goal-2` and completion conditions, Plan 2 steps with separate states/
   dependencies/action availability/waiting reason, question `q-1`, history `h-1`,
   checkpoint `cp-1` and output `out-1`.
   Evidence: `09-open-task2-scheduled-next-check.png`.
9. Opened `task-1`: the same persisted Spaces workbench
   `spaces-task-task-1` reopened with Goal `goal-1`, Plan 2 steps, question
   `q-1` with answer, history `h-1`, checkpoint `cp-1` revision `rev-1` and
   output `out-1` ready `v1`.
   Evidence: `10-open-task1-workbench.png`.

## Read-only filter confirmation

- Canonical `info.task-inventory.json` after all list/filter/open operations
  retained the same 2 tasks, states (`task-1` in_progress, `task-2` scheduled
  with next check `2026-12-23T09:00:00Z`), plan states and workbench ids.
- Audit contains only the two `task_inventory.registered` entries
  (`task-1`, `task-2`); list/filter/open actions changed no task.
