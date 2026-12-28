# Write owner defects: isolated candidate, 28 December 2026

This record is a development handoff, not acceptance. The candidate lives on `dot/terra-write-20261228`. Do not merge it automatically into another active worktree. Reconcile its changes with other workers and repeat the real, rendered workflows on the resulting revision.

## Candidate scope

- Selected-object bottom-right resize handle: widened hit testing beyond the object body and start from visible scaled dimensions. A click without a drag does not resize. Other corners remain unimplemented.
- Drawing controls replace the centre formatting group rather than appearing as a second toolbar; pen input latency remains open.
- Colour swatches remain immediate; the spectrum and hex controls are under an expandable Advanced colour heading. Font results are paged to limit per-open UI construction.
- Media actions are collected into an options panel with guarded current-object identity, retained property edits, and no implicit replacement of an unknown imported wrapping mode.
- Context-menu actions have text headings. Named styles expose underline, strikethrough and paragraph alignment with inherited-format rebasing. Layout's custom-column editor starts with existing column ratios, or 1:1 for a single-column document.

The owner requires a rendered app, ordinary interaction and persistence/exports checks. `b8a0c75dd` alone compiled as part of the isolated standalone Write build; the resulting standalone app did not start due to an Avalonia assembly mismatch. All later commits await the queued normal Haven build and visual verification. A separate launch of that Write-targeted Haven dependency reached a Home/Files-owner startup refusal; do not bypass it or patch built binaries.

## Open: lettered numbering and custom bullets

These are **not implemented**. `Haven.Core/Notes/NotesEnums.cs` defines only bulleted, decimal-numbered and checklist kinds. `Haven.Core/Notes/NotesBlock.cs` contains both `NotesListData` and `NotesListMarker`, and both must retain their semantics. A complete change must account for:

- `Haven.Application/Write/WriteDocumentEditor.cs`, the Write list menu in `WordWriteHavenScene.ModernRibbon.cs`, and `WriteDocumentSurface.cs` rendering and editing.
- `WriteClipboardHtml.cs` HTML list reading/writing, including ordered-list type, start, values and nesting.
- `Haven.Infrastructure/Persistence/FileSystem/NotesDocxFormatService.cs` numbering definitions, per-level imports, start values and native DOCX exports.
- `NotesImportExportService.cs` text/HTML/Markdown exports and their actual import behaviour. Current HTML import stores a fallback widget; Markdown import recognises only basic bullet lines. Do not claim lossless roundtrip without fixing or expressly reporting those limits.
- Existing `.9to1w` serialization and older-document compatibility, with real cold-reopen, clipboard, import and export checks.

A menu-only option would silently change or lose formatting in other pathways and is therefore not an acceptable fix.
