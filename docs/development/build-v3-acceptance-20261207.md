# Build V3 acceptance, 7 December 2026

First workspace slice on the isolated Operation Live branch. This is not V3 acceptance. No merge, deployment, or changes to the default Haven shell.

## Implemented and checked in the workbench

- Compact toolbar with Code / Split / Test, an Explorer toggle, and contextual access to unchanged project, draft and agent tools. No claim of connected Test: Split and Test explicitly show that their actual target surface is disconnected. The static CUI draft renderer is separate and identified as such.
- Editor gets the main area; Explorer is 232 logical pixels where space permits and collapses when necessary. Diagnostics occupy the bottom width. Corrected the squeezed file/title row found at 720 pixels.
- Reused the existing native TextBox code presentation for the line-number gutter and supported C# lexical colours. It does not own or replace the Build editor buffer, source identity, selection or reviewed write path.
- Focused workbench tests passed 2/2 in Professional and Glow at 1440×900 and 720×650. They drove Code / Split / Test, kept the same editor and exact draft, confirmed the Test surface was not connected, and verified the separate static draft renderer kept the previous valid scene. Tests emitted screenshots for each mode. No source write or process was implied by a mode change.

## Haven file-tab follow-up

Normal manual-project source open now routes to one Haven tab per exact project and file. The nested strip is suppressed when the original Haven document navigation callback is installed. Each document view keeps a single live file draft and uses the existing unsaved-close veto. Legacy whole-project nested-tab recovery metadata is deliberately left untouched; crash-recovery migration, Task-backed file routes, and cross-tab diagnostic line targeting are outstanding.

The Build routing cohort passed 41 checks. The targeted address and two independent manual workbench tests passed 2/2 with actual Home read custody and disposable files. They test the navigation intent and draft isolation, not pointer-driven acceptance on the actual Haven tab strip.

## Owner demonstrations

| ID | State | Evidence or remaining blocker |
| --- | --- | --- |
| D01 | Blocked | Shell file addresses and per-file workbench ownership implemented. Focused tests distinguish two same-named addresses and keep two live drafts separate; headless routing uses the genuine originating settlement. Still need direct Haven window tab-switch and safe-close acceptance. |
| D02 | Blocked | Scoped first-open capture and exact inline Home READ implemented and compiled. Need direct mounted Explorer/file navigation verification; full expandable tree not implemented. |
| D03 | Blocked | Mode and draft preservation checked; a running Test surface has not been connected to this Build workspace. |
| D04 | Blocked | Needs a connected native Test target and source-mapped Inspect. |
| D05 | Blocked | Earlier CUI pilot verified limited property updates; this is not its V3 Test integration or verified saved Undo. |
| D06 | Blocked | Shared Floating AI exists, but the production authenticated factory and full conversation/attachment adapter are not mounted here. |
| D07 | Blocked | Compact layout checked; docked AI plus Properties and supported resizers are not integrated. |
| D08 | Blocked | Earlier pilot reported actual last-good CUI outcomes. No V3 Problems-to-source and Test diagnostic demonstration as a complete flow. |
| D09 | Blocked | Representative actual workbench renders reviewed; full Haven shell, supported light appearance and single-tab acceptance are outstanding. |
| D10 | Blocked | Owner HTML Code, Split, Test and AI placements inspected; current real workbench cannot yet show a connected Test and docked AI. |
