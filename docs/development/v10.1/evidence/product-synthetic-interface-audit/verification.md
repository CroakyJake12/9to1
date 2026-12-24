# Synthetic-interface audit and integration (product/v10.1-production)

Date: 2026-12-24.

## Integrated remediation

- Cherry-picked interface-engineering Wave 1-3 remediation `d4258dbaa` cleanly as
  `554e8cb19`. It replaces the twelve top-bar synthetic panel toggles with a
  customer-facing Workspace tools menu, replaces the R-0018 Work document-context
  raw-ID form with an active-document Document assistant, and converts the ten
  synthetic intermediate panels (Organise, Task activity, Computer use, Creative
  candidates, Editable outputs, Experiments, Task inventory, Development agent,
  Action review, Integrations) to customer-facing companion drawers over the same
  canonical `V10*Service` owners.
- Product follow-up fixes on top of that integration:
  - `CaptureActiveWorkDocument` now unwraps the retained
    `IBrowseNativeAppContentSession.OriginalNativeView` instead of testing for a
    concrete inner session type, so the active Write document (title/revision/
    content) is supplied to R-0018.
  - Whole-view/blank-document snapshots are normalized into the canonical
    service's accepted text selection contract and the original-passage field is
    populated from real document state/title fallback instead of rejecting the
    active document.
  - Remaining customer-visible "synthetic sample" wording in the Spaces layout
    preview was replaced with plain product copy while preserving the isolated
    preview behavior.

## Verified on product branch

- Guarded Release build of `Haven.Desktop.csproj`: 0 errors.
- `SpaceLayoutEditorAdapterTests`: 11 passed, 0 failed.
- Real desktop X11 (:98, 1440x920) on fresh mode-700 profile:
  - Clean top bar shows only Apps, primary navigation, Ask/Contextual agent,
    Choose model and standard chrome; Workspace tools menu contains customer
    labels (`Document assistant`, `Organise assistant`, `Task activity`,
    `Task inventory`, `Editable outputs`, `Action review`, ...).
  - Opened Write > Blank document, opened Document assistant from Workspace tools:
    it showed attached context `Write · Untitled document v1 · Whole document`
    directly from the active editor; clicking `Start review beside document`
    succeeded and showed the review/propose-edit UI and `Continue in Spaces`
    without raw synthetic ID fields. Screenshots: `workspace-tools-menu.png`,
    `document-assistant-active-write.png`.

## Outstanding remediation recorded in shared register

- `D-0072` (spaces.builder-task-widgets): customer-facing Space Builder and Task
  widgets still expose internal terminology (`V10 canonical Action Log`,
  `Canonical context sources/IDs`, `Harness Logic`, etc.); needs product-language
  pass preserving bindings/actions.
- `D-0073` (spaces.workspace-tools): some companion drawers still use free-text
  reference fields/title fallbacks instead of populated active-app selections
  (Create app/output type text fields, Experiments trial/run references, Actions
  action reference, Work blank-document title fallback).

## Scope notes

The imported interface remediation is customer-facing UI integration; native
backend flows remain owned by the canonical V10 services. Full independent QA
screenshots and Atlas visual acceptance remain pending QA review.
