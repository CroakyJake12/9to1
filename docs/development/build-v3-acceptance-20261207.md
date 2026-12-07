# Build V3 acceptance, 7 December 2026

First workspace slice on the isolated Operation Live branch. This is not V3 acceptance. No merge, deployment, or changes to the default Haven shell.

## Implemented and checked in the workbench

- Compact toolbar with Code / Split / Test, an Explorer toggle, and contextual access to unchanged project, draft and agent tools. No claim of connected Test: Split and Test explicitly show that their actual target surface is disconnected. The static CUI draft renderer is separate and identified as such.
- Editor gets the main area; Explorer is 232 logical pixels where space permits and collapses when necessary. Diagnostics occupy the bottom width. Corrected the squeezed file/title row found at 720 pixels.
- Reused the existing native TextBox code presentation for the line-number gutter and supported C# lexical colours. It does not own or replace the Build editor buffer, source identity, selection or reviewed write path.
- Focused workbench tests passed 2/2 in Professional and Glow at 1440×900 and 720×650. They drove Code / Split / Test, kept the same editor and exact draft, confirmed the Test surface was not connected, and verified the separate static draft renderer kept the previous valid scene. Tests emitted screenshots for each mode. No source write or process was implied by a mode change.

## Owner demonstrations

| ID | State | Evidence or remaining blocker |
| --- | --- | --- |
| D01 | Blocked | Native Haven document routing must share the existing project-owned draft/session authority. Existing source tabs remain available until then. |
| D02 | Blocked | Canonical project-tree capture works on explicit request. Automatic capture must present the exact Home READ after the workbench mounts; expandable tree interaction not verified. |
| D03 | Blocked | Mode and draft preservation checked; a running Test surface has not been connected to this Build workspace. |
| D04 | Blocked | Needs a connected native Test target and source-mapped Inspect. |
| D05 | Blocked | Earlier CUI pilot verified limited property updates; this is not its V3 Test integration or verified saved Undo. |
| D06 | Blocked | Shared Floating AI exists, but the production authenticated factory and full conversation/attachment adapter are not mounted here. |
| D07 | Blocked | Compact layout checked; docked AI plus Properties and supported resizers are not integrated. |
| D08 | Blocked | Earlier pilot reported actual last-good CUI outcomes. No V3 Problems-to-source and Test diagnostic demonstration as a complete flow. |
| D09 | Blocked | Representative actual workbench renders reviewed; full Haven shell, supported light appearance and single-tab acceptance are outstanding. |
| D10 | Blocked | Owner HTML Code, Split, Test and AI placements inspected; current real workbench cannot yet show a connected Test and docked AI. |
