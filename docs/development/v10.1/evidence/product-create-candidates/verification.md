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
