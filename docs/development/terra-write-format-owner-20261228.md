# Canonical retained document character formatting, 28 December 2026

Isolated branch `dot/terra-write-format-owner-20261228`, exact integrated base `d96b3bb495192d48dfa6991b1ccc80775b96f831`. This is one meaningful shared-editor migration prerequisite, not a claim of total Notes/Boards renderer retirement.

## Why this dependency matters

Generic native Write constructs `WritePage` → `WordWriteHavenScene` → the retained `WriteDocumentSurface` over `WriteDocumentEditor`. Native and web Boards use `BoardsCuiWorkspacePresentation` → `WriteRetainedSceneControl` → that same retained document surface over the selected page's exact `WriteDocumentEditor`. Browser Write also links those surface source files. `WriteDocumentSurface.KeyDown` previously used `ToggleCharacter`, while WordWriteHavenScene ribbon and overflow, browser Write and live Boards commands used `ToggleSelectionCharacter`. Both public entry points already lived in the shared editor, but contained overlapping mutation code and three separate run overlap/split loops (document range, local range, suggestion anchor).

The live retained surface Ctrl+B/I/U now uses the same canonical selection command as the toolbar and Boards. Both existing public `ToggleCharacter` and `ToggleSelectionCharacter` signatures remain; they delegate to one `ToggleCharacterCore`, one actual mark setter and one `RunsInRange` operation. The old private `SelectedFormattingRuns`, `ApplyCharacterFormatting`, `SplitRunsAt` and `OverlappingRuns` implementations have been removed; their actual callers (including Suggest review anchors) use the shared owner. Paragraph insertion, data formats, permissions, page scope, persistence, and renderer ownership are unchanged.

## Intentional semantic compatibility

- View prevents authored edits; Suggest uses the existing proposal/anchor/acceptance path, not direct character mutation. A collapsed caret changes transient next-input formatting via `SetRun`, not the previous text.
- A real document range decides a single value from all selected runs before creating one undo entry and splitting boundaries. It retains the original explicit face-weight behavior (setting `Bold` did not erase an explicit `FontWeight`). Mixed marks uniformly enable. The canonical local range also uniformly enables from the pre-image, but retains its existing selected-run weight reset and caret update.
- The original public compatibility `ToggleCharacter` with explicit *local* block selection continues to invert each run independently, as before. That is an intentional compatibility policy within the one owner, not a second implementation. Actual retained-surface keyboard commands use the canonical selection policy. The legacy `BoardsPage` toolbar currently selects a collapsed caret before calling the legacy method, so retains its current behavior.
- The shared run enumerator uses the exact overlap condition `offset < end && runEnd > start`. Observation initializes the same runs as before without splitting. Direct formatting still splits end then start inside its undoable mutation; accepted formatting suggestions retain their existing start-then-end splitting and anchor path. All existing calls use the same selected `NotesBlock` objects; no new data model, clones, extra store or serialization format.

## Remaining route distinction

`NotesPage`, `NotesWorkspaceView` and `WriteAppHost` retain public ABI and actual tracked test dependents (not the generic live Write route). `WriteAppHost` already wraps the current `WritePage` and is not an independent rich text engine. The reachable legacy `MainView`/Android `BoardsPage` has its own block renderer, including freeform pages, native attachment pickers, live components and embeds. Its text path already calls the shared editor but flattens display to a native TextBox; replacing the entire mixed notebook renderer with a plain retained text surface would discard or obscure these distinct features. The current native/web Boards route already uses the shared retained surface and exact page-scoped editor. Do not delete the old public renderer or legacy persisted data until their supported host parity and lossless migration are demonstrated.

## Verification pending

Guarded exact Release build and actual disposable Write/Boards retained-surface interaction. Verify mixed marked text (keyboard and toolbar), caret next-input behavior, range edits with Undo/Redo, Suggest/View admission where feasible, and real save/cold-reopen with exact text/markup receipts. Do not claim a tested legacy ABI local-range, Android/Web, or full notebook parity merely from compilation. Existing tests are not removed, weakened, added or run.
