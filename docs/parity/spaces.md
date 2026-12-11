# Spaces Parity Record

Reconciled 2026-12-11 against Specification V8 (`3f56f8c5…`) and Atlas V8
(`0c604f26…`), 37 Spaces screens. Canonical counted checklist with native
evidence lives in `docs/development/ember-v8-consolidation-20261210.md`
(§ Spaces Atlas parity); this file is the short record. Native-verified
count there (2026-12-10 tour): 14/37, Research and Shopping dedicated
surfaces since implemented + native-verified, Assumptions Bank implemented
in the task-record widget + mounted-test verified.

## Platform-Neutral Spaces Model

- STATUS: PARTIAL (see ledger for per-screen counts)
- SCOPE: `9to1 Workspace/Spaces/` and Haven.Desktop Spaces/Chat/Tasks pages.
- IMPLEMENTED: `SpacesModel` defines separate stable scopes for Chat, Study, Tasks, and each custom Space. It creates and enumerates custom Spaces through the existing `Haven.Application.SpaceRegistry`; it does not create a second store or duplicate existing product surfaces.
- SIDEBAR: typed `SpacesSidebarDestination` entries expose the three built-in descriptors followed by active custom Spaces.
- INTEGRATION: `SpacesContext`, `SpacesAction`, and `ISpacesActionHost` are platform-neutral contracts. `SpacesNavigationActionHost` adapts an action to the existing navigation host while preserving the registered Space record and current routing owner.

## Atlas secondary surfaces (2026-12-11, selective Gemini reconciliation)

Commits `3d9be6879` + `e05ccff1b` (branch `private/gemini-spaces-atlas-20261210`)
reconciled selectively, not cherry-picked blindly:

- Integrated: 7 authored CUI surfaces in `9to1 Workspace/Spaces/UI/Atlas/`
  (Subagents, SubagentDetail, WorkLog, GeneratedFiles, ExportRecovery,
  PresentWorking, CanvasWorking), projections in
  `SpacesAtlasSurfaceModels.cs` (`FromTasksThread`, `FromObservedOutputs` —
  only `Observed == true` outputs become file receipts), fail-closed
  bindings (`SpacesAtlasSurfaceCuiBindings.cs`: unbound dispatch throws),
  host page `SpacesAtlasSurfacePage`, canonical address routes
  `9to1://spaces/atlas/{id}` restored by `SpacesBrowseAppContentSession`
  (`…AtlasRoutes.cs`), Assistant publish clears competing routes and
  notifies navigation. The Gemini refusal-path change was NOT adopted: the
  current selection-revert desync fix (native-verified 2026-12-10) is kept.
- Excluded: Gemini's `SpacesAssumptions.cui`/bindings/model. The canonical
  Assumptions Bank is the per-task tab in `SpaceTaskWidget`
  (`SpaceTaskWidgetPage.Assumptions.cs`, mounted test
  `SpaceTaskWidgetAssumptionsTests`); a second bank would duplicate it.
  `spaces-assumptions` therefore fails closed in atlas-route parsing.
- Remaining: populated native pixels for subagents/generated-files/work-log/
  export-recovery/present/canvas working states need a live task run
  (Root/live lane, worker3); Export Recovery actions dispatch only when a
  caller supplies a real dispatch (none fabricated); in-task navigation
  entry to these surfaces from `SpaceTaskWidgetPage` is follow-up work.

## Verification

- `SpacesAtlasSurfacesTests` (HavenOS.Spaces.Tests): PASS — 7 surfaces
  compile/render with zero diagnostics; unobserved outputs filtered;
  export-recovery dispatch fail-closed when unbound. Guarded run 2026-12-11.
- `SpacesAtlasHostRoutingTests` (Haven.Desktop.Tests): PASS — all 7
  canonical route ids round-trip, unknown ids fail closed, all 7 host
  pages mount real CUI trees and fail closed when unbound. Guarded 2026-12-11.
- No native desktop pixels, live Dulche run, package or product-acceptance
  claim is made for the seven surfaces above.
