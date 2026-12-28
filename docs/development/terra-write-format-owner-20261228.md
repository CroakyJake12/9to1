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

## Exact-source build and real desktop interaction

Built source revision `d31c3344bfe2b1f54fc97c54cabe5b60eac57975` via the guarded, serial Release Desktop build (`net10.0`, `-m:1`, disabled shared compilation). Exit 0, zero errors, one existing WebRtcVad AnyCPU/native x64 warning. Guard receipt: 172.3 seconds, minimum available 32431 MiB, floor 8192 MiB, peak guarded process-tree RSS 831 MiB. No automated suites added, changed or run.

Actual generic Linux Haven apphost launched with private HOME/XDG/profile/DBus, local onboarding without model download and two unique private Xvfb displays (`:27733`, `:27734`), normal shell navigation. First and cold-launch process exit codes both 0. No real user documents, installed application, credentials or profile used. Route receipts report `UnifiedWorkspaceHost` and the actual `WriteBrowseAppContentFactory` / `WriteBrowseAppContentSession` / `WritePage` and `BoardsBrowseAppContentFactory` / `BoardsWritableRichDocumentBrowseAppContentSession` / compiled `Boards.cui` dispatcher; both receipts use the same native Haven module MVID `6a626c17-838d-4501-a45a-2ca9848f068a`.

Verified manually from actual rendered controls:

- **Write**: selected a word and used Ctrl+B; used Lato Medium (explicit 500 weight) for a different word; selected both paragraphs with Ctrl+A and applied Ctrl+U, then Undo, Redo, and removed underline by clicking the toolbar. With mixed existing marks, the ribbon Bold enabled all selected runs; Undo restored original mixed marks. At the collapsed caret Ctrl+I followed by typing `!` applied italic only to next input while preserving its bold. View mode refused attempted formatting and typing. Suggest mode Ctrl+I created a visible pending proposal on `Beta`; actual Review Accept accepted it. The ordinary library Save produced document version 1. After cold restart, the restored Write tab rendered the two paragraphs, bold and italic runs and explicit face, with saved status.
- **Boards**: created a real new synthetic board through the actual Boards catalogue, reviewed the normal exact-scope create approval and allowed once. Typed two paragraphs, selected only `Alpha` and used Ctrl+B. Ctrl+A selected the current paragraph `Board Beta` (this host's existing local selection scope), clicked the toolbar Underline, Ctrl+Z removed that mark, Ctrl+Y restored it. Save used normal exact selected Files revision consent (Allow once, after inspecting Details), creating a new file revision and leaving the original blank revision intact. After cold restart, the restored Boards tab rendered both paragraphs including bold `Alpha` and underlined `Board Beta`, with saved status.
- **Lossless evidence**: read the actual synthetic files, not an alternate model or fixture serializer. The Write JSON had exact `Alpha Beta` and `Gamma Delta!`, two original paragraphs, exactly these runs: `Alpha ` default marks/Montserrat; `Beta` italic/Lato/500; `Gamma ` default marks/Montserrat; `Delta` bold/Montserrat; `!` bold+italic/Montserrat; all underline false; one accepted italic proposal anchored to `Beta`. Synthetic Board revision JSON retained two Flow blocks in `richNotes.sections[0].pages[0].blocks` (order 0/1): `Board ` plain + `Alpha` bold; `Board Beta` underline only. Board layout, IDs and other marks remain in the existing package. Both documents and the prior blank Board revision were byte-identical before and after actual cold reopen/normal close.

Most important evidence is retained locally under `~/.local/state/9to1-operations/terra-write-format-owner-evidence-20261228/`, a private synthetic evidence root:

| Evidence | Relative path |
|---|---|
| Build and guard | `d31c3344b-build.log`, `d31c3344b-build.log.guard.json` |
| Mounted Write route | `route/route-owner-receipt-83834db71baa462ba3183d7b54a4253c.json` |
| Mounted Boards route | `route/route-owner-receipt-9e1e01df83d649fd9fc3b8d5ee9c2edc.json` |
| Write mixed keyboard, toolbar, Undo/Redo, caret | `shots/write-keyboard-bold.png`, `shots/write-font-weights.png`, `shots/write-range-keyboard-underline.png`, `shots/write-range-undo.png`, `shots/write-range-redo.png`, `shots/write-toolbar-underline-off.png`, `shots/write-mixed-bold-uniform.png`, `shots/write-mixed-bold-restored.png`, `shots/write-caret-italic.png` |
| Write admission, acceptance and persistence | `shots/write-view-denied.png`, `shots/write-format-proposal.png`, `shots/write-proposal-accepted.png`, `shots/write-saved.png`, `shots/write-cold.png` |
| Boards keyboard, toolbar, Undo/Redo, approval/save and cold | `shots/boards-keyboard-bold.png`, `shots/boards-toolbar-underline.png`, `shots/boards-range-undo.png`, `shots/boards-range-redo.png`, `shots/boards-save-details.png`, `shots/boards-saved.png`, `shots/boards-cold.png` |
| Normal process exit | `first-exit-code`, `cold-exit-code` (both 0) |

Exact SHA-256 before and after cold reopen:

- Saved Write: `ba313fcd8619fe5b9bb9de311d916c89883e9f1bdff063a19b0b6d84e5f361f9`, `haven/Notes/Documents/fca99a4d-97e9-4da9-b9cb-008c6d6b180a/current.haven-notes.json`.
- Saved Board revision: `021fedc6e3bb1f67d709dd62494a879c4c4837bbfd1ca961a026126d28396fe3`, `home/Documents/9to1/Boards/.9to1-board-2bfe8d3d0f174a77bf1eb55cc69bda92.content`.
- Original blank Board revision: `a0d254bd41e67b78dedd247e7decf96b22ba0f197d1b9b1eb5664bfe503b1960`, `home/Documents/9to1/Boards/.9to1-board-da2d7200b03f4cfea3cab390dcc726c5.content`.

This is native interaction and exact persistence verification of the canonical owner on the shipped generic desktop routes; it is not a full visual redesign audit, Android/Web runtime verification, old public compatibility local-range execution, entire notebook migration or portable packaging verification. Those remaining renderer dependencies need their own feature-equivalence proof before retirement. No deployment, main merge, user data conversion, permission bypass or provider calls.
