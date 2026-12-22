# Editable outputs, evidence links and multi-item change review — product verification

**Date:** 2026-12-22
**Request:** R-0019 / `composer.editable-outputs-review`
**Surface:** `work.editable-outputs-review`

## Implemented / mounted

- `V10EditableOutputService` projects canonical `IEditableOutputService`
  (`rt.EditableOutputs`): open editable result, open output card, link claim,
  start/open change set and record change item result.
- Authored `Views/Pages/Outputs/EditableOutputs.cui` and
  `EditableOutputsCuiView` (`CuiRichParser` + `CuiSceneHost`).
- Mounted **Outputs** top-bar button + `editable.outputs` host in the real
  production shell (`App.UnifiedWorkspaceHost` → `BrowseNativeWorkspace` +
  `BrowseWorkspace.cui`).
- Release build: **Build succeeded, 0 Error(s)** (`/tmp/opencode/build-product-r0019a.log`).

## Real UI verification (synthetic only)

Private Xvfb `:98`; disposable profile
`/tmp/opencode/haven-r0010-profile`; source-built Release binary; synthetic
records only. No real document, export, shared version or task item was changed.

1. Clicked **Outputs** in the real Automations top bar. The authored CUI panel
   rendered with editable-result, claim-link and multi-item change controls.
   Evidence: `01-panel-form.png`.
2. Clicked **Open editable result** with synthetic defaults: output `output-1`,
   task `task-1`, native app `write`, title “Synthetic report”, saved native
   item `synthetic://write/report-1` markdown; objects `obj-1` heading
   “Overview”, `obj-2` paragraph “Summary claim”; section `sec-1` “Summary”
   `[obj-1,obj-2]`; relationship `rel-1` contains `obj-1→obj-2`; preview
   `synthetic://preview/report-1` png, exported file
   `synthetic://export/report-1.pdf` pdf, shared version
   `synthetic://shared/report-1` json.
   Canonical `platform.editable-outputs.json` recorded `output-1` with
   `openedInNativeApp = true`, message “Opened requested editable result
   Synthetic report in native app write with 1 section(s), 2 object(s) and
   1 relationship(s) intact; the saved native item is distinct from
   preview/exported file/shared version.” Card artifacts distinguish
   `saved-native-item` (editable true), `preview`, `exported-file` and
   `shared-version` with distinct references/formats and messages. Audit
   `editable_output.opened_in_native_app`.
   Evidence: `02-opened-output-card.png`, `platform.editable-outputs.json`,
   `audit-actions.txt`.
3. Clicked **Link claim** for source-backed `claim-1` “Revenue grew 12% in the
   synthetic report” → target `synthetic://source/finance-1`, status `linked`.
   Canonical claim message: “Source-backed claim 'Revenue grew 12% in the
   synthetic report' links to source synthetic://source/finance-1.” Audit
   `editable_output.claim_linked`.
   Evidence: `03-source-claim-linked.png`.
4. Clicked **Link claim** for `claim-2` calculation “Total derived from
   synthetic sheet” → evidence `synthetic://calculation/sheet-1`, status
   `linked`. Canonical claim message links the calculation to its evidence.
   Evidence: `04-calculation-claim-linked.png`.
5. Clicked **Link claim** for `claim-3` layout-check “Layout fits synthetic
   page” → status `outstanding-limitation`, limitation “Synthetic layout check
   has not yet measured page overflow”. Canonical claim message: “Layout check
   claim 'Layout fits synthetic page' shows outstanding limitation: Synthetic
   layout check has not yet measured page overflow.” Evidence:
   `05-layout-check-limitation.png`.
6. Attempted a source-backed `claim-4` without a source target. The UI refused
   it: “outputs.link-claim could not complete: A source-backed claim must link
   to its source; an outstanding limitation cannot replace source evidence.”
   Canonical claim count stayed 3 and no audit entry was written.
   Evidence: `06-source-claim-refused.png`, `audit-actions.txt`.
7. Clicked **Start change task** with change set `change-1`, task `task-1`,
   title “Synthetic related changes” and three related items: `item-1` note
   “Update intro” → `synthetic://doc/1`, `item-2` field “Update total” →
   `synthetic://sheet/1!B2`, `item-3` layout “Adjust layout” →
   `synthetic://slides/1`. Canonical `change-1` listed all 3 separately as
   `pending`. Audit `editable_output.change_set_started`.
   Evidence: `07-changes-started.png`.
8. Recorded `item-1` completed with result `synthetic://doc/1/rev-2`.
   Canonical `change-1` showed 1 completed, 2 pending; `item-1` message
   “Change item item-1 completed with result synthetic://doc/1/rev-2; 1
   completed change(s) remain available.” Audit
   `editable_output.change_item_recorded`.
   Evidence: `08-item1-completed.png`.
9. Recorded `item-2` failed with failure reason “Synthetic target
   unavailable”. Canonical `change-1` showed 1 completed, 1 failed, 1 pending,
   and `item-1` remained completed with its result reference available. Item
   messages: `item-2` failed with “1 completed change(s) remain available.”;
   set message “Task task-1 has 1 failed change item(s); 1 completed change(s)
   remain available.”
   Evidence: `09-item2-failed-completed-retained.png`.
10. Recorded `item-2` retry as completed with result
    `synthetic://sheet/1/rev-2`. Canonical `change-1` showed 2 completed,
    0 failed, 1 pending; `item-2` failure reason cleared.
    Evidence: `10-item2-retried-completed.png`.
11. Recorded `item-3` completed with result `synthetic://slides/1/rev-2`.
    Canonical `change-1` completed all 3 items: set state `completed` (message
    “Task task-1 completed all 3 related change item(s); each remains listed
    separately.”), each item retaining its own result reference. Audit
    `editable_output.change_item_recorded`.
    Evidence: `11-item3-completed.png`.
12. Clicked **Open change task** to reopen persisted `change-1`: UI showed
    state `completed`, completed 3, failed 0, pending 0 with items listed
    separately.
    Evidence: `12-change-task-opened.png`.
13. Clicked **Open output card** to reopen persisted `output-1`: the card
    listed all four distinguished artifacts and all three claims
    (`claim-1` source linked, `claim-2` calculation linked, `claim-3`
    layout-check outstanding-limitation with its limitation text).
    Evidence: `13-output-card-reopened-claims.png`.

## Notes

- No real document, file, export, shared version or task item was created or
  changed; all references are synthetic.
- The disposable profile verified the Write native app; the canonical service
  accepts the same native structure and representation path for other apps.
