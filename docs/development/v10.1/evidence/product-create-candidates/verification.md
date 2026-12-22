# Create brief and candidates — partial product verification

**Date:** 2026-12-22
**Request:** R-0017 / C-0015 (V10-REQ-00517, V10-REQ-00518)
**Surface:** `composer.create-candidates`

## Implemented / mounted

- `V10CreateCandidateService` projects canonical `ICreateCandidateService`
  (`rt.CreateWorkspace`).
- Authored `Views/Pages/Create/CreateWorkspace.cui` and
  `CreateWorkspaceCuiView` (`CuiRichParser` + `CuiSceneHost`).
- Mounted **Create** top-bar button + `create.workspace` host in the real
  production shell (`App.UnifiedWorkspaceHost` → `BrowseNativeWorkspace` +
  `BrowseWorkspace.cui`).
- Release build: **Build succeeded, 0 Error(s)**.

## Real UI verification (synthetic only)

Private Xvfb `:98`; disposable profile; source-built Release binary.

1. Clicked **Create** in the real Automations top bar. The authored CUI panel
   rendered with brief fields and candidate/action controls.
   Evidence: `create-panel.png`.
2. Clicked **Start brief / open workspace** with Frame, asset/timeline target
   `asset-1@rev-1`, source asset `asset-1` (image), output type `image`,
   constraints `synthetic-only; no real asset`, project revision `rev-1`.
   Canonical `platform.create-workspace.json` recorded workspace `create-ws-1`,
   conversation `conversation-frame-create-ws-1`, position
   `beside-selected-asset`, retained source assets, output type and constraints.
   Nothing real was generated, saved, applied or exported.
   Evidence: `create-brief.png`, `platform.create-workspace.json`.
3. Clicked **Generate candidate** with candidate `cand-1`, version `v1`,
   preview `image`, preview reference `synthetic://preview/1`, playback
   `play; pause`, render state `complete`, format `png`, editable native `yes`.
   Canonical candidate `cand-1` was created with preview/playback controls,
   version label and Compare/Select/Refine actions.
   Evidence: `create-candidate-generated.png`.

## Outstanding

- Alternative candidate creation, compare, select/inspect, refine, save/apply
  with exact project revision/review, report generation failure, export
  destination/settings and incomplete/partial-render flows were not exercised in
  this run.
- R-0017 remains `ACKNOWLEDGED`, not `READY_FOR_INTEGRATION`.

## Alternative, compare and select/inspect verified (2026-12-22)

- Real Automations UI, disposable profile, synthetic records only:
  - Changed candidate identity to `cand-2` / version `v2` and clicked **Create
    alternative**. Canonical created `cand-2` with
    `derivedFromCandidateId = null` (alternative path) and message
    `Alternative candidate v2 generated with preview/playback controls; existing
    candidates remain available.` Audit `create_workspace.alternative_created`.
    Evidence: `create-alternative-and-compare.png`.
  - Set inspected/current candidate identity to `cand-1`, leaving second compare
    id `cand-2`, and clicked **Compare candidates**. Audit
    `create_workspace.candidates_compared`. Both previews and candidate versions
    remained available.
  - Clicked **Select / inspect candidate** for `cand-1`: canonical
    `InspectedCandidateId = cand-1`, `CurrentCandidateId` remained `none`;
    message `Selected v1 (cand-1) as the inspected revision only; current
    candidate remains none.` Audit `create_workspace.candidate_selected`.
    Evidence: `create-candidate-selected-inspected.png`.
- Release build: `Build succeeded, 0 Error(s)`.

## Remaining R-0017 gaps

- **Refine candidate** click did not dispatch in this run; no refined candidate
  was created.
- **Apply or save candidate** with exact expected/resulting project revision and
  review reference, flattened/native output, **Report generation failure**,
  **Plan export** (destination/output settings separation) and **Complete export**
  (output or incomplete/partial render) were not exercised in real UI.
- R-0017 remains `ACKNOWLEDGED`, not `READY_FOR_INTEGRATION`.

## Save/apply, retained failure and export planning verified (2026-12-22)

- Real Automations UI, disposable profile, synthetic records only:
  - **Apply or save candidate** with mode `save`, expected project revision
    `rev-1`, resulting project revision `rev-2`, flattened `yes` (review default
    `no`), format `png`: canonical set `CurrentCandidateId = cand-1`,
    `ProjectRevision = rev-2`, `RetainedEditableNative = false`,
    `CommittedOutputFormat = png`; message
    `Save made v1 (cand-1) current through project revision rev-2 and review
    not-required; flattened/rendered output format png identified.` Audit
    `create_workspace.candidate_committed`.
    Evidence: `create-save-apply.png`.
  - **Report generation failure**: canonical retained failure
    `failureId = gen-req-1`, operation `generation`, requested version
    `v-failed`, reason `Synthetic generation failure retained for inspection`;
    message says the last valid candidate and revision request remain accessible.
    Audit `create_workspace.generation_failed`.
    Evidence: `create-generation-failed.png`.
  - **Plan export** with `export-1`, candidate `cand-1`, destination
    `synthetic-export://dest-1`, settings
    `resolution=1024x1024; format=png`, format `png`: canonical export state
    `planned`, `incomplete = false`, destination and output settings stored
    separately from format; message
    `Export export-1 planned for v1 with destination
    synthetic-export://dest-1, output settings and format png chosen
    separately.` Audit `create_workspace.export_planned`.
    Evidence: `create-export-planned.png`, `platform.create-workspace.json`.

## Remaining R-0017 gaps

- **Refine candidate** did not dispatch to canonical in this run; no refined
  derived candidate was created.
- **Complete export** with output-reference / incomplete-partial-render state did
  not dispatch on repeated clicks; export remains `state = planned`,
  `incomplete = false`.
- R-0017 remains `ACKNOWLEDGED`, not `READY_FOR_INTEGRATION`.

## Complete export verified (2026-12-22)

- In the real Create CUI on the disposable profile, clicked **Complete export**
  for `export-1` (candidate `cand-1`, destination
  `synthetic-export://dest-1`, output reference
  `synthetic-export://dest-1/output.png`, partial render default `no`).
- Canonical `platform.create-workspace.json` export state:
  - `state = completed`
  - `incomplete = false`
  - `format = png`
  - `outputReference = synthetic-export://dest-1/output.png`
  - message: `Export export-1 completed in png at
    synthetic-export://dest-1 with output settings resolution=1024x1024,
    format=png.`
  - audit `create_workspace.export_finished`.
- Nothing was actually exported or written to a real file.
- Evidence: `create-export-completed.png`, `platform.create-workspace.json`,
  `audit-actions.txt`.
- Release build: `Build succeeded, 0 Error(s)`.

## Remaining R-0017 gaps

- **Refine candidate** did not dispatch to canonical on the attempts; no refined
  derived candidate from inspected `cand-1` exists.
- **Incomplete/partial render** export (`incomplete = true`) was not exercised;
  the verified export has `incomplete = false`.
- R-0017 remains `ACKNOWLEDGED`, not `READY_FOR_INTEGRATION`.

## Refine candidate verified (2026-12-22)

- Real Automations Create CUI on the disposable profile:
  - Inspected base candidate was `cand-1` (from the earlier Select/inspect).
  - Clicked **Refine candidate** with candidate `cand-3`, version `v1-refined`,
    instruction `Use a brighter synthetic background`, preview `image` /
    `synthetic://preview/1`, playback `play; pause`, render state `complete`,
    format `png`, editable native `yes`.
  - Canonical `platform.create-workspace.json` created `cand-3`, version
    `v1-refined`, `derivedFromCandidateId = cand-1`,
    `refineInstruction = Use a brighter synthetic background`; message
    `Refined selected version v1 into v1-refined; existing candidates remain
    available.` Existing candidates were retained.
  - Audit `create_workspace.candidate_refined`.
  - Evidence: `create-candidate-refined.png`, `platform.create-workspace.json`.
- Release build: `Build succeeded, 0 Error(s)`.

## Remaining R-0017 gap

- Incomplete/partial-render export (`incomplete = true`) was not exercised:
  attempts to change the export identity to a fresh export and set partial
  `yes` did not dispatch in this run. The canonical export remains a completed
  export with `incomplete = false`.
- R-0017 remains `ACKNOWLEDGED`, not `READY_FOR_INTEGRATION`.

## Incomplete/partial-render export verified — R-0017 flows complete (2026-12-22)

- In the open Create CUI on the disposable profile, set export identity to
  `export-2`, destination back to `synthetic-export://dest-1`, settings
  `resolution=1024x1024; format=png`, and **Partial render = yes**.
- Clicked **Plan export**: canonical export `export-2` planned for candidate
  `cand-1`; existing completed `export-1` retained.
- Clicked **Complete export**: canonical `export-2` state is **`incomplete`**
  with `incomplete = true`, format `png`, output reference
  `synthetic-export://dest-1/output.png`; message
  `Export export-2 is incomplete (partial render) in png at
  synthetic-export://dest-1; the partial render remains labelled incomplete.`
  Audit `create_workspace.export_finished`.
- Nothing was written to a real file or destination; all records are synthetic.
- Evidence: `create-export-partial-plan.png`,
  `create-export-partial-incomplete.png`, `platform.create-workspace.json`,
  `audit-actions.txt`.
- Release build: `Build succeeded, 0 Error(s)`.

R-0017 all product flows exercised in real UI: brief/open workspace,
generate candidate, alternative, compare, select/inspect, refine, save/apply
with exact project revision and flattened output, retained generation failure,
export planning with separate destination/settings, completed export, and
incomplete/partial-render export. Ready for main integration.
