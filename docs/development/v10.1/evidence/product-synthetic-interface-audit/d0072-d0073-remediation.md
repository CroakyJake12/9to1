# Synthetic-interface audit remediation: D-0072 and D-0073

Date: 2026-12-24. Product branch `product/v10.1-production`.

## D-0072: customer-facing terminology

Internal implementation wording was replaced with product language while preserving
all control IDs, actions and bindings:

- Space Builder (`Spaces/UI/Builder/SpaceBuilder.cui`, `SpaceBuilderController.cs`,
  `SpaceBuilderPage.cs`, `SpacesHavenScene.cs`): "Harness Logic / shared Space
  NodeEditor" becomes "Orchestration / flow editor"; "Canonical context sources",
  "Canonical IDs", "canonical capability catalog", "canonical version" and related
  status/accessible labels now use plain product wording.
- Task widget/dashboard (`SpaceTaskWidget.cui`, `SpaceTasksDashboard.cui`,
  `SpaceTaskWidgetPage.cs`, `SpaceTasksDashboardPage.Cui.cs`,
  `SpaceTaskWorkspaceService.cs`): "V10 canonical Action Log/Assumptions Bank",
  "Canonical task and run identities", "Canonical action graph", "Canonical Dev
  project" become "Recorded actions", "Recorded assumptions", "Task and run
  details", "Action plan" and "Development project".
- Other customer surfaces: Spaces Canvas/Present working accessible names,
  Spaces Organisation, Assistant Teams, Automation library, Home Files setup,
  Home Specialists, Files search summary.

## D-0073: real selections instead of free-text references

- Creative candidates: App and Output type are now CUI selects over the supported
  apps (`Frame`, `Wave`, `Motion`, `Sculpt`) and outputs (`Image`, `Audio`,
  `Video`, `3D model`). Starting a brief captures the real active tab title and
  current revision instead of hardcoded `active-target`/`active-source`/`rev-1`
  values.
- Experiments: added real `ListRecentTrialsAsync` (per-principal) and
  `ListRecentRunsAsync` reads to the canonical experiment/training contracts and
  services. The drawer now lists actual recorded trials and training runs in
  selects with Refresh, Open, Compare and Check actions plus honest empty states.
- Action review: added real per-principal `ListRecentActionsAsync` to the
  canonical organisation action service. The drawer lists actual recorded actions
  in a select with Refresh/Open and honest empty states.
- Work Document assistant: blank Write documents continue to use the real active
  document title as the required non-empty content/excerpt because the canonical
  `WorkDocumentContextService` contract requires non-empty document content; no
  fabricated identifier or fake passage is invented.

## Verified through the real product UI

- Guarded Release build of `Haven.Desktop.csproj`: exit 0.
- Real desktop X11 (`:98`, 1440x920), disposable mode-700 profiles:
  - Workspace tools menu and drawers render with customer labels; no raw IDs or
    free-text reference fields remain in Action review, Experiments or Creative
    candidates.
  - Creative candidates selects show supported apps/outputs; chose Wave + Audio,
    entered constraints, Start brief succeeded against the real active tab
    ("Data@current"), then Generate candidate / Add alternative / Compare created
    v1 and v2 and reported the comparison.
  - Experiments drawer loaded the real recent lists (empty on fresh profile) and
    showed honest empty states with enabled Refresh.
  - Action review drawer loaded recent actions (empty on fresh profile) with
    honest empty state and enabled Refresh.
- Screenshots: `create-brief-active-target.png`, `create-candidates-generated.png`,
  `experiments-empty-state.png`, `action-review-empty-state.png`.
