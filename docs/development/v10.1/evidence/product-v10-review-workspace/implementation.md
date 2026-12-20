# V10 canonical Action Log and Assumptions Bank — product integration (in progress)

**Date:** 2026-12-20  
**Candidate:** `product/v10.1-production` rebased onto platform main `a5bba0e10` (includes merge `b2698bd0a` of the earlier product branch and development review foundation)  
**Request:** `R-0002` / `C-0002` (V10-REQ-00495–00501)

## Implemented

- Added `V10TaskReviewWorkspaceService` (`Haven.Desktop/Services`) as the product adapter over the canonical V10 runtime: it feeds the real task execution history into `IActionLogService.RecordAsync` (idempotent by event id) and opens the canonical `ActionLogView`; it feeds the task's persisted assumptions into `IAssumptionReviewService.CreateAsync` (idempotent by assumption id) and opens the canonical `AssumptionBankView`.
- Added `SpaceTaskWidgetPage.V10Review.cs`: when the task Action Log is read from the real task source, the page syncs and holds the canonical `ActionLogView`; when the task assumptions are loaded from the real persisted bank, the page syncs and holds the canonical `AssumptionBankView`. Both are exposed as read-only bindings.
- Added authored CUI panels to `SpaceTaskWidget.cui` inside the existing Action Log and Assumptions tabs:
  - **V10 canonical Action Log** — heading/summary and canonical event rows (action, actor/time/attempt line, state badge, detail).
  - **V10 canonical Assumptions Bank** — heading/summary and canonical assumption cards (heading, scope/support/review/priority, snippet).
- Failure of the V10 projection is logged and does not break the existing task history/assumption views; no action is executed, no source access is granted and no canonical knowledge is edited by these read paths.

## Verification status

- Integrated `Haven.Desktop` Release build: **0 errors**, 1 pre-existing `WebRtcVadSharp` warning (`desktop-release-build.log`, guarded build `OK`, 111.1 s).
- This is source/build verification only. Real task-workspace UI interaction and independent acceptance for R-0002 remain pending; the register does not claim product-UI verification for V10-REQ-00495–00501 yet.
