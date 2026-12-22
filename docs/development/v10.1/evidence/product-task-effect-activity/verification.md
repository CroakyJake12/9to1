# Task effect activity list — partial product verification

**Date:** 2026-12-22
**Request:** R-0013 / C-0012 (V10-REQ-00514)
**Surface:** `composer.task-effects`

## Implemented / mounted

- `V10TaskEffectActivityService` projects canonical
  `ITaskEffectActivityService` (StartTask, OpenTask, Queue, OpenEntry, Confirm,
  ReportUncertain, ResolveReconciliation, Retry, ReportFailed, CorrectFailed).
- Authored `Views/Pages/TaskEffects/TaskEffectActivity.cui` renders the task
  effect activity list, task start form, move-effect queue form, confirm-awaiting
  form, uncertain/reconciliation form and failed-entry correction form.
- `TaskEffectActivityCuiView` renders that CUI through `CuiRichParser` +
  `CuiSceneHost` over the canonical service.
- Mounted in the real production shell `App.UnifiedWorkspaceHost` →
  `BrowseNativeWorkspace` + `BrowseWorkspace.cui`: a **Task effects** top-bar
  button and `task.effects` native host now render on the real shell path.
- Guarded Release build: **Build succeeded, 0 Error(s)**.

## Real UI verification (synthetic only)

Private Xvfb `:98`; disposable profile `/tmp/opencode/haven-r0010-home` +
`/tmp/opencode/haven-r0010-profile`; source-built Release binary. Synthetic
task/effect records only; nothing was sent, moved or written to real items.

1. Opened **Automations**; the **Task effects** button rendered in the real top
   bar beside Organise. Clicking it opened the panel with CUI-rendered
   `Task effect activity list`. Evidence: `task-effects-shell-button.png`.
2. Clicked **Start task** (`task-synthetic-1`) and **Queue effect** (effect
   `effect-1`, kind `move`, owning service `files`, item
   `Inbox/Synthetic item`, destination `Archive/Synthetic item`). Canonical
   `platform.task-effects.json` recorded:
   - item `effect-1`, state `awaiting-action`, attempt `1`,
   - `currentItem = Inbox/Synthetic item`,
   - `message = Effect item effect-1 is awaiting action by owning service files.`,
   - `receiptId` absent, `canUndo = false`, `canRetry = false`,
     `availableForCorrection = false`.
   Audit: `task_effects.task_started`, `task_effects.effect_queued`.
   Evidence: `task-effects-awaiting-queue.png`, `platform.task-effects.json`.

## Outstanding

- **Confirm awaiting entry did not complete** in the tested CUI: `effect-1` stayed
  `awaiting-action` with no receipt after the Confirm action; the completed
  entry/receipt/undo display and canonical state were not captured.
- **Uncertain → reconciliation (confirmed/failed/retry-required), retry, failed
  report and failed-item correction flows were not exercised.**
- The CUI form inputs are bound two-way, but changing a submitted value did not
  immediately enable/complete the dependent action in this run; default synthetic
  values worked for Start/Queue. The Start action initially remained disabled
  with an empty Task identity, so Task identity was defaulted for the run.
- No node/build/connect verification beyond Automations; R-0013 remains
  `ACKNOWLEDGED`, not `READY_FOR_INTEGRATION`.

## Follow-up: Confirm, receipt and reconciliation verified (2026-12-22)

- **Confirm completed** `effect-1` through the real CUI Confirm action
  (`effects.confirm`): canonical state `completed`, `receiptId = receipt-1`,
  `currentItem = Archive/Synthetic item`, `canUndo = true`,
  `undoAction = Undo move`; CUI status showed
  `Confirmed effect effect-1: completed · receipt receipt-1 · undo: Undo move`.
  Audit: `task_effects.effect_confirmed`.
  Evidence: `task-effects-confirmed-receipt-undo.png`.
- Queue `effect-2`, clicked **Report uncertain**: state
  `reconciliation-in-progress`, `reconciliationState = in-progress`,
  `canRetry = false`, message reconciliation in progress before retry;
  audit `task_effects.uncertain_reported`.
  Evidence: `task-effects-reconciliation-in-progress.png`.
- Clicked **Resolve reconciliation** with outcome `confirmed`: canonical state
  `completed`, `reconciliationState = resolved-confirmed`,
  `receiptId = receipt-1`, `canUndo = true`, `undoAction = Undo move`;
  audit `task_effects.reconciliation_resolved`.
- Queued `effect-3`; a Ctrl+Tab keyboard navigation landed on Confirm instead of
  Report uncertain and confirmed `effect-3` with receipt `receipt-1` / Undo move
  (additional `effect_confirmed` audit entry). Final canonical state has three
  completed entries: `effect-1` (confirmed), `effect-2` (confirmed after
  reconciliation), `effect-3` (confirmed); all expose receipt `receipt-1` and
  `Undo move`.
  Evidence: `task-effects-final-state.png`.

## Remaining R-0013 gaps

- Reconcile outcomes `failed` and `retry-required`, **Retry after
  reconciliation**, **Report failed**, and **Correct failed entry** were not
  exercised in real UI; no failed/corrected canonical entry exists.
- Completed-entry **Open entry** was not separately clicked (completed entries
  display current item/receipt/undo from canonical projection).
- CUI keyboard focus order is not obvious in the tall scrolling panel; a
  Shift+Tab navigation hit Confirm instead of Report uncertain, producing the
  extra confirmed `effect-3`.
- R-0013 remains `ACKNOWLEDGED`; not `READY_FOR_INTEGRATION`.
