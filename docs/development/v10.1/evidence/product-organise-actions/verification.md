# Organise composer binding and ACT-01 action review — partial product verification

**Date:** 2026-12-22
**Request:** R-0023 / `dev.organisation-composer-action-review`
**Surface:** `work.organise-actions-review`

## Implemented / mounted

- `V10OrganisationActionService` projects canonical `IOrganiseContextService`
  (`rt.OrganiseContexts`) and `IOrganisationActionReviewService`
  (`rt.OrganisationActions`), with approved ACT-01 execution through canonical
  `IOperationRuntime` and product owning-service handlers.
- Authored `Views/Pages/ActionsReview/ActionsReview.cui` and
  `ActionsReviewCuiView` (`CuiRichParser` + `CuiSceneHost`).
- Mounted **Actions** top-bar button + `organise.actions` host in the real
  production shell (`App.UnifiedWorkspaceHost` → `BrowseNativeWorkspace` +
  `BrowseWorkspace.cui`).
- Release builds succeeded with **0 Error(s)** (`build-product-r0023g.log`,
  `build-product-r0023f.log`, `build-product-r0023e.log`).

## Real UI verification (synthetic only)

Private Xvfb `:98`; disposable profile
`/tmp/opencode/haven-r0010-profile`; source-built Release binary; synthetic
project/records only. No OS file outside the disposable profile was changed, no
real message was sent and no real automation or device action was run.

### Organise composer bindings

1. Bound `organise-conv-1` (Files): scope `folder` / `folder-1` “Synthetic Files
   folder”, purpose “Find synthetic files”, access `private`, draft “Draft
   synthetic message”, Voice `true`. Canonical `info.organise-context.json`
   recorded compact contextual bottom entry, expanded `false`; audit
   `organise_context.composer_bound`.
   Evidence: `02-files-composer-bound.png`.
2. Saved the draft (`composer_draft_updated`) and expanded the composer
   (`composer_expanded`); canonical `expanded = true`, scope/references and
   unsent draft retained on the same conversation/task. UI message confirmed
   expanded with scoped references and draft intact, no other task launched.
   Evidence: `03-composer-expanded.png`.
3. Created and bound the remaining app contexts on the same shared Agent entry:
   - Planner `organise-conv-planner`: scope `schedule` / `schedule-1`
     “Synthetic Planner schedule”, purpose “Plan synthetic tasks”, access
     `shared`, draft “Planner draft note”, Voice `true`.
   - Connect `connect-conv`: scope `message` / `message-1`, access `private`,
     purpose “Find synthetic messages”.
   - Maps `maps-conv`: scope `route` / `route-1`, purpose “Plan synthetic
     route”, access `private`.
   - Collection `collection-conv`: scope `collection` / `collection-1`, purpose
     “Organise synthetic collection”, access `private`.
   Canonical recorded `composerBinding` for all five; audit contains
   `conversation_started` and `composer_bound` for each app.
   Evidence: `05-planner-binding-view.png`, `info.organise-context.json`,
   `audit-actions.txt`.

### ACT-01 action review and dispatch

4. First file-move attempt (`act-file-1`) exposed a product defect: the handler
   used the ACT target owner/type (`F-TRUST` / `file-move`) rather than the real
   canonical resource resolution, so the Files operation did not move the file.
   Fixed in the product handler (resolve the canonical resource by owner/type
   before `Files.MoveAsync`).
5. Prepared a fresh synthetic Files fixture through the real Files owning service:
   canonical resources root `synthetic-act01-root`, `Source …`, `Reviewed …` and
   `Synthetic report.docx` (document under source folder). Evidence:
   `11-act01-file-fixture-prepared.png`.
6. Drafted `act-file-7033f028fc9d45928c8b0ca103db6018` as `file-move` for
   `files-service`, authority `edit`, exact target and expected revision.
   Review returned `authorised` (`trust.allowed`). Execute dispatched through
   canonical `OperationRuntime` with receipt
   `operation-b368f339ba524a07a054d2d4e94ff8f0`; canonical file moved to the
   Reviewed folder (parent
   `folder-9e2d27506c84479faefad7512fd71af4`), revision `2`, history count `2`.
   Audit `operation.committed`, `organisation_action.executed`.
   Evidence: `12-second-file-action-drafted.png`,
   `13-second-file-action-authorised.png`, `14-file-move-executed.png`,
   `info.resources.json`.
7. Drafted `act-message-1` as `message-submission` for `message-service`
   with authority `send` and target
   `thread:thread-2b6001ba787449e791a71d16f1d453c6`.
   Guardian returned `review-required` with exact approval
   `approval-fc44840bbb184d728044e6af2c722e95` (`trust.approval_required`);
   approved the exact request (`approval.decided`), re-reviewed to `authorised`,
   and executed. Canonical `OperationRuntime` committed receipt
   `operation-185fb121ee584585a995b9c531a238a5`; result
   `run:run-9ea31d5bfb634dfbbc4c84aa0facd42d` created by the real canonical
   Thread service (`intel.threads.json`, run state `running`). Audit
   `approval.requested`, `organisation_action.reviewed`,
   `approval.decided`, `run.started`, `operation.committed`,
   `organisation_action.executed`.
8. Shared policy reuse with `act-shared-1` (`event-change`,
   `calendar-service`, authority `edit`, target `event:synthetic-event-1`,
   shared policy `policy-ref` / `permission-policy-ref` /
   `control-policy-ref`): Draft retained the shared policy. Review returned
   `authorised` with `existingPolicyRetained = true`,
   `redundantApprovalAvoided = true`, `approvalRequested = false`, no new
   approval. UI message: “Retained shared permission policy
   permission-policy-ref and Control policy control-policy-ref for already
   authorised instruction act-shared-1 (Event change); no redundant approval was
   requested for event:synthetic-event-1.”
   Evidence: `15-shared-policy-event-action-drafted.png`,
   `trust.organisation-actions.json`.
   Executing this shared-policy event action was refused by canonical
   `OperationRuntime` (`trust.approval_required`, receipt
   `operation-adb33d4db52941d08024ace360f44889`) because a separate exact
   approval is still required for the external effect; the action recorded
   `execution-failed` with that receipt. No external event was changed.
9. Read-only drafting with `act-readonly-1` (`device-action`,
   `device-service`, authority `read-only`): drafted and reviewed; canonical
   state `draft-only`, `executionAuthorised = false`,
   `editOrSendAuthorityGranted = false`, no approval requested and no execution
   performed (read-only UI policy in canonical).
   Evidence: `trust.organisation-actions.json`, `audit-actions.txt`.

## Remaining / not verified

- Successful execution for `event-change`, `automation-activation` and
  `device-action` through real owning-service handlers. The `event-change`
  shared-policy path records an external-effect refusal receipt as above;
  `automation-activation` was not exercised in this real-UI pass. The product
  handler for these kinds uses canonical resource-effect state because the
  disposable profile has no specialised Calendar/Automation/Device owning service.
- The `Open composer` / `Save draft` / `Expand composer` controls are wired and
  `Save draft` + `Expand` are verified; `Open composer` was exercised through
  canonical bind loading only, not separately captured after restart.
- R-0023 remains **ACKNOWLEDGED** rather than `READY_FOR_INTEGRATION` pending
  those action-kind paths; real-UI acceptance evidence for completed bindings,
  file-move, message submission, shared-policy review and read-only drafting is
  recorded here.

## Event-change and automation-activation execution verified (2026-12-23)

- Drafted and executed **event-change** `act-event-1` for `calendar-service`
  (authority `edit`, target `event:synthetic-event-2`, proposed effect “Move
  synthetic event to Friday”). Guardian returned `review-required` with exact
  approval `approval-5b781db56923410faa1d1b4549520e1d`; approved the exact
  request, re-reviewed authorised, then executed through canonical
  `OperationRuntime`: receipt `operation-d8028e63fa814cbb8c565586dcdb0215`,
  result `synthetic-event-2@2`, destination canonical resource metadata
  `{'act01.kind':'event-change','act01.effect':'Move synthetic event to Friday'}`
  at revision 2. Audit `operation.committed`,
  `organisation_action.executed`. Evidence:
  `16-act-event-automation-panel.png`, `trust.organisation-actions.json`,
  `info.resources.json`, `audit-actions.txt`.
- Drafted and executed **automation-activation** `act-automation-1` for
  `automation-service` (authority `edit`, target
  `automation:synthetic-automation-2`, proposed effect “Activate synthetic
  automation”) with the same exact-approval → authorised → execute flow.
  Canonical `OperationRuntime` receipt
  `operation-630395b8da014c2795980c2d4dd5a144`, result
  `synthetic-automation-2@2`, destination canonical resource metadata
  `{'act01.kind':'automation-activation','act01.effect':'Activate synthetic automation'}`
  at revision 2. Audit `operation.committed`,
  `organisation_action.executed`.
- Remaining: `device-action` has only the read-only draft-only verification;
  its approved execution was not re-run (the attempted draft did not create a new
  action and the execute button target was already executed). Event/automation/
  device handlers write canonical resource-effect state in the disposable
  profile because no specialised Calendar/Automation/Device product owner exists.

## Device-action approved execution verified (2026-12-23)

- Created fresh `act-device-1` as `device-action` for `device-service`
  (authority `edit`, task `task-act-device-1`, conversation
  `conv-act-device-1`, target `device:synthetic-device-2`, proposed effect
  “Run synthetic device action”, revision `rev-1`, no shared policy).
- Guardian returned `review-required` with exact approval
  `approval-90c82c4115a34dc18a064a8f4504abce`; approved the exact request,
  re-reviewed to `authorised`, then clicked **Execute action**.
- Canonical `OperationRuntime` committed receipt
  `operation-3094a06f6c964efa85c7038c2442dc12`; result `synthetic-device-2@2`;
  canonical destination resource metadata recorded
  `{'act01.kind':'device-action','act01.effect':'Run synthetic device action'}`
  at revision 2. Audit `operation.committed`,
  `organisation_action.executed operation-3094a06f6c964efa85c7038c2442dc12`.
  Evidence: `17-device-action-executed.png`,
  `trust.organisation-actions.json`, `info.resources.json`,
  `audit-actions.txt`.
- All five ACT-01 action kinds now have verified real-UI draft → review →
  approval/authorisation → canonical OperationRuntime dispatch receipts:
  file-move (real Files), message-submission (real Thread), event-change,
  automation-activation and device-action (canonical resource-effect targets,
  since specialised Calendar/Automation/Device owning services are absent in the
  disposable profile). Read-only drafting and shared-policy reuse/refusal paths
  are also recorded above.
