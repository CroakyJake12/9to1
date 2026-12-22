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

## Follow-up: failed entry, correction and retry-required verified (2026-12-22)

- Queued `effect-4`, clicked **Report failed** with failure reason
  `Destination unavailable`: canonical state `failed`,
  `availableForCorrection = true`, `canRetry = false`, message
  `Owning service files reported failure: Destination unavailable The item
  remains available for correction without repeating completed items.`
  Audit: `task_effects.effect_failed`.
  Evidence: `task-effects-failed-entry.png`.
- Clicked **Correct failed entry** with correction note
  `Retry with the corrected destination` (default item/destination):
  canonical `effect-4` returned to `awaiting-action` as **attempt 2**, with
  `correctionNote = Retry with the corrected destination`, no failure reason,
  `availableForCorrection = false`; message
  `Failed item corrected (Retry with the corrected destination) and returned to
  awaiting action as attempt 2; completed items were not repeated.`
  Evidence: `task-effects-corrected.png`.
- Queued `effect-5`, clicked **Report uncertain**, then changed the
  reconciliation outcome to `retry-required` and clicked **Resolve
  reconciliation**:
  - state `ready-for-retry`, `reconciliationState = resolved-retry`,
    `canRetry = true`, message
    `Reconciliation completed and retry is available; no completed item is
    repeated.`
  - Evidence: `task-effects-retry-required.png`.
- Clicked **Retry after reconciliation**:
  - `effect-5` became `awaiting-action` again as **attempt 2**,
    `canRetry = false`, `receiptId` absent, message
    `Retry attempt 2 requested; waiting for owning service files confirmation.`
  - Audit: `task_effects.retry_requested`.
  - Evidence: `task-effects-retried.png`.
- Final canonical state contains:
  - `effect-1..effect-3`: completed with receipt `receipt-1`, `Undo move`;
  - `effect-2`: `resolved-confirmed`;
  - `effect-4`: awaiting-action, attempt 2, correction note retained;
  - `effect-5`: awaiting-action, attempt 2, `resolved-retry` retained.
  Evidence: `platform.task-effects.json`, `audit-actions.txt`.

## Remaining R-0013 gaps

- **Open entry** on a completed/failed entry was not separately exercised in
  real UI; the CUI authoring includes the `effects.open-entry` action but no
  visible Open-entry button was placed in the tall scrolling panel.
- The CUI keyboard focus order remains non-obvious in the tall panel; navigation
  required Tab/Shift+Tab and coordinate correction during verification.
- R-0013 remains `ACKNOWLEDGED`; not `READY_FOR_INTEGRATION`.

## Open entry verified (2026-12-22)

- A visible **Open entry** control (`effects-open-entry`, binding
  `CanConfirm`) was added after **Confirm effect** in the authored
  `TaskEffectActivity.cui`.
- Release build: `Build succeeded, 0 Error(s)`.
- Real Files/Automations shell on the disposable profile: clicked **Open entry**;
  CUI status showed `Opened current task-effect entry.` and canonical task-effect
  state reloaded for the selected entry (`effect-1` completed with receipt
  `receipt-1` / `Undo move`; all five entries visible with their states).
- Evidence: `task-effects-open-entry.png`.
- Remaining limit (not a failed requirement): the tall scrolling CUI panel's
  keyboard focus order is non-obvious, so verification used a combination of
  corrected pointer coordinates and Tab navigation. No canonical defects remain
  for R-0013's exercised flows.
