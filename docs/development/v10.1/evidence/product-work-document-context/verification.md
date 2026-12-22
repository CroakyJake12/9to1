# Work selected document content context — product verification

**Date:** 2026-12-22
**Request:** R-0018 / `work.selected-document-content`
**Surface:** `work.selected-document-content`

## Implemented / mounted

- `V10WorkDocumentContextService` projects canonical `IWorkDocumentContextService`
  (`rt.WorkDocumentContexts`): Start/Open context, ProposeEdit,
  InspectAtOriginalLocation and ContinueInSpaces.
- Authored `Views/Pages/Work/WorkDocumentContext.cui` and
  `WorkDocumentContextCuiView` (`CuiRichParser` + `CuiSceneHost`).
- Mounted **Work** top-bar button + `work.document` host in the real production
  shell (`App.UnifiedWorkspaceHost` → `BrowseNativeWorkspace` +
  `BrowseWorkspace.cui`).
- Release build: **Build succeeded, 0 Error(s)** (`/tmp/opencode/build-product-r0018b.log`).

## Real UI verification (synthetic only)

Private Xvfb `:98`; disposable profile
`/tmp/opencode/haven-r0010-profile`; source-built Release binary; synthetic
records only. No real document, editor, Spaces conversation or file was changed.

1. Clicked **Work** in the real Automations top bar. The authored CUI panel
   rendered with synthetic-only start/selection/proposed-edit controls.
   Evidence: `01-panel-start-form.png`.
2. Clicked **Start document context** with defaults: context `work-ctx-1`,
   app `write`, document `doc-1` “Synthetic document” `rev-1` markdown, content
   “Synthetic paragraph with selected synthetic text for non-destructive editing.”,
   selection kind `text`, identity `sel-1`, label “Synthetic selection”,
   revision `rev-1`, excerpt “selected synthetic text”.
   Canonical `platform.work-document-context.json` recorded `work-ctx-1` with
   conversation `conversation-write-work-ctx-1` positioned
   `beside-active-item` and retained document/selection context pills. Audit:
   `work_document_context.started`.
   Evidence: `02-context-started-pills.png`, `platform.work-document-context.json`,
   `audit-actions.txt`.
3. Clicked **Propose edit** with edit `edit-1`, description “Tighten synthetic
   sentence”, original `selected synthetic text`, proposed
   `refined synthetic text`.
   Canonical `proposedEdits[0]` recorded state `proposed`, difference
   `- selected synthetic text` / `+ refined synthetic text`, message “Proposed
   edit edit-1 appears in the Write editor and difference view, preserving
   surrounding content and markdown formatting.” Surrounding content preserved
   `true`, formatting preserved `true`; the canonical document content remained
   the original text (non-destructive). Audit:
   `work_document_context.edit_proposed`.
   Evidence: `03-proposed-edit-editor-difference.png`.
4. Clicked **Inspect original location**. UI reported inspection of `edit-1` at
   `doc-1:text:sel-1@rev-1`, selection `Synthetic selection@rev-1`, with
   continuation in Spaces available. Audit:
   `work_document_context.original_location_inspected`.
   Evidence: `04-inspect-original-location.png`.
5. Clicked **Continue in Spaces**. UI reported continuation of the same
   conversation `conversation-write-work-ctx-1` in Spaces with the Work
   document pills and proposed edits retained (2 pills). Audit:
   `work_document_context.continued_in_spaces`.
   Evidence: `05-continued-in-spaces.png`.
6. Clicked **Open context** to re-open the persisted `work-ctx-1`. UI showed
   the persisted Write context, document `doc-1@rev-1` markdown, selection
   `Synthetic selection@rev-1`, 1 proposed edit and the retained non-destructive
   edit message.
   Evidence: `06-opened-persisted-context.png`.

## Notes

- The disposable profile exercised the Write app with a `text` selection; the
  canonical service validates the same context/pill path for Present, Boards,
  Canvas, Flow, Decks, Forms and for slide, objects, range and cards selection
  kinds.
- No Connect/Planner or other cross-request blocker is involved in this request.
