# Write owner defects: isolated candidate, 28 December 2026

This record is a development handoff, not acceptance. The candidate lives on `dot/terra-write-20261228`. Do not merge it automatically into another active worktree. Reconcile its changes with other workers and repeat the real, rendered workflows on the resulting revision.

## Candidate scope

- Selected-object bottom-right resize handle: widened hit testing beyond the object body and start from visible scaled dimensions. A click without a drag does not resize. Other corners remain unimplemented.
- Drawing controls replace the centre formatting group rather than appearing as a second toolbar; pen input latency remains open.
- Colour swatches remain immediate; the spectrum and hex controls are under an expandable Advanced colour heading. Font results are paged to limit per-open UI construction.
- Media actions are collected into an options panel with guarded current-object identity, retained property edits, and no implicit replacement of an unknown imported wrapping mode.
- Context-menu actions have text headings. Named styles expose underline, strikethrough and paragraph alignment with inherited-format rebasing. Layout's custom-column editor starts with existing column ratios, or 1:1 for a single-column document.

The owner requires a rendered app, ordinary interaction and persistence/exports checks. The generic Haven Desktop build of `40bf96d3f` completed successfully. The subsequent `7d56c4ed1` colour disclosure correction and `edb0c6441` concise missing-native-library status have not been rebuilt or tested. The standalone Write output did not start due to an Avalonia assembly mismatch; a separate launch of its Write-targeted Haven dependency reached a Home/Files-owner startup refusal. Do not bypass either gate or patch built binaries.

## Open: lettered numbering and custom bullets

These are **not implemented**. `Haven.Core/Notes/NotesEnums.cs` defines only bulleted, decimal-numbered and checklist kinds. `Haven.Core/Notes/NotesBlock.cs` contains both `NotesListData` and `NotesListMarker`, and both must retain their semantics. A complete change must account for:

- `Haven.Application/Write/WriteDocumentEditor.cs`, the Write list menu in `WordWriteHavenScene.ModernRibbon.cs`, and `WriteDocumentSurface.cs` rendering and editing.
- `WriteClipboardHtml.cs` HTML list reading/writing, including ordered-list type, start, values and nesting.
- `Haven.Infrastructure/Persistence/FileSystem/NotesDocxFormatService.cs` numbering definitions, per-level imports, start values and native DOCX exports.
- `NotesImportExportService.cs` text/HTML/Markdown exports and their actual import behaviour. Current HTML import stores a fallback widget; Markdown import recognises only basic bullet lines. Do not claim lossless roundtrip without fixing or expressly reporting those limits.
- Existing `.9to1w` serialization and older-document compatibility, with real cold-reopen, clipboard, import and export checks.

A menu-only option would silently change or lose formatting in other pathways and is therefore not an acceptable fix.

## Rendered candidate evidence and remaining gaps

All interaction below used the actual generic Haven Desktop built from `40bf96d3f`, a private Xvfb display, fresh disposable profile and ordinary local-only onboarding; it did not touch the user's live profile. The first disposable session reached Write through Apps and created a new document. Font search selected Lato; selecting a palette swatch visibly coloured selected text; context-menu groups appeared; and applying a named style visibly underlined the selected sample. Screenshots are under `/tmp/9to1-terra-write-generic-ui-20261228/` while that machine retains them. This is interaction evidence, not a complete audit or persistence proof.

The colour interaction exposed a real defect in `40bf96d3f`: the expanded spectrum appeared above its disclosure. `7d56c4ed1` corrects the source ordering, but the correction is not compiled or visually verified. The current candidate also has a compact source-only error status change `edb0c6441`; it requires rebuilding and a real missing-library error interaction.

In a second isolated session, the drawing controls actually replaced the centre formatting toolbar, a mouse stroke rendered, and Done restored the formatting toolbar while leaving that stroke visible. Screenshots `pen.png`, `stroke.png` and `done.png` are under `/tmp/9to1-terra-write-ink-ui-20261228/`. No stylus or latency measurements were made; this does not establish that slow pen mode is fixed. The generic build lacked its native Rnote bridge, so this one disposable run used `LD_LIBRARY_PATH` pointing to an existing independently validated source-build artifact, SHA-256 `528e0df0fed673d106c214c197960777b9452686a25d45056415bf803d3494e7`. All 20 recorded receipt inputs matched this branch and `ldd` showed no missing providers. This is not proof of correct release packaging.

The image workflow reached the native file picker using a disposable test image, but the private session ended before successful insertion was observed. GTK emitted model and private-DBus/dconf errors; the cause of termination is unconfirmed. Image insertion, actual resize/crop/metadata, custom-column application, saving and cold reopening remain unverified. Other resize corners remain unimplemented. The standalone startup mismatch, lettered numbering and custom bullets, layout/style editor completeness, crash-guard regression, full app audit, and genuine pen speed remain open. No score or fully-verified claim is warranted.

Evidence copies and SHA-256 manifest are retained outside the repository at `/home/jacob/.local/state/9to1-operations/terra-write-20261228-evidence/`. Exact files: `generic/font-search.png`, `generic/colour.png`, `generic/colour-expanded.png`, `generic/colour-applied.png`, `generic/context.png`, `generic/style-applied.png`, `generic/columns.png`, `ink/pen.png`, `ink/stroke.png`, `ink/done.png`, and `ink/image-inserted.png`. The last image only shows the still-open image picker, not a successful insertion. The image options/toolbox and a real cold reopen remain unverified.
