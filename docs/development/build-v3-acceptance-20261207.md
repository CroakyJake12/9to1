# Build V3 acceptance, 7 December 2026

Incremental evidence on the isolated Operation Live branch. This is not general V3 acceptance. No merge, deployment, or changes to the default Haven shell.

## Implemented and checked in the workbench

- Compact toolbar with Code / Split / Test, an Explorer toggle, and contextual access to unchanged project, draft and agent tools. Split and Test now connect to the real isolated DeveloperLanding target when eligible; other targets still show disconnected. Static CUI draft rendering is separate and labelled.
- Editor gets the main area; Explorer is 232 logical pixels where space permits and collapses when necessary. Diagnostics occupy the bottom width. Corrected the squeezed file/title row found at 720 pixels.
- Reused the existing native TextBox code presentation for the line-number gutter and supported C# lexical colours. It does not own or replace the Build editor buffer, source identity, selection or reviewed write path.
- Focused workbench tests passed 2/2 in Professional and Glow at 1440×900 and 720×650. They drove Code / Split / Test, kept the same editor and exact draft, confirmed the Test surface was not connected, and verified the separate static draft renderer kept the previous valid scene. Tests emitted screenshots for each mode. No source write or process was implied by a mode change.

## Haven file-tab follow-up

Normal manual-project source open now routes to one Haven tab per exact project and file. The nested strip is suppressed when the original Haven document navigation callback is installed. Each document view keeps a single live file draft and uses the existing unsaved-close veto. Legacy whole-project nested-tab recovery metadata is deliberately left untouched; crash-recovery migration, Task-backed file routes, and cross-tab diagnostic line targeting are outstanding.

The Build routing cohort passed 41 checks. The targeted address and two independent manual workbench tests passed 2/2 with actual Home read custody and disposable files. They test the navigation intent and draft isolation, not pointer-driven acceptance on the actual Haven tab strip.

## Latest native Linux evidence

- The private pilot showed all captured folder levels at once, supported branch collapse and Expand all, and opened a nested source document and its tree with one exact read.
- The real, private DeveloperLanding application accepted pointer navigation inside Split and retained its selected page across Code → Split. A watched property change reached the native window without a process restart; measured 407.9 ms from external save to visible pixels in that run (62.10 ms internally from detection to apply). No performance goal is inferred from one run.
- Confirmed actual self-edit: changed one Background literal through Build's editor, reviewed and saved it through the existing Home WRITE flow, independently verified all other source bytes identical, and observed the running Split view render the new colour in the same process. The disposable source was restored afterward. This only proves the supported pilot target and property subset; it does not connect Games or an arbitrary target.
- The static draft preview has a full default canvas and optional Components and Details. Real opened draft changed through the Text property inspector and rendered on Refresh; native Undo restored the original source draft and on-disk bytes never changed. Filename and content search were inspected separately and the native tree remained visible.
- In the refreshed private Linux stage, approved the exact registered folder once, then restarted Haven. The new process restored the open project and source tabs without another prompt. Saving an edited disposable file produced just one distinct WRITE approval, did not modify the file before approval, then saved and reopened exactly the proposed bytes without a READ prompt. This is a human folder-read grant, not permission to write, run commands or give AI file access.
- The Build review panel itself was edited and saved through Build. Its diff was matched byte-for-byte before checkpointing; rendered acceptance of the new review styling is a separate check.
- Known limits: no integrated live Games target, arbitrary debugger or inspected live-element source mapping. Old stages and grants may need one fresh approval for the new read scope.

## Owner demonstrations

| ID | State | Evidence or remaining blocker |
| --- | --- | --- |
| D01 | Blocked | Shell file addresses and per-file workbench ownership implemented. Focused tests distinguish two same-named addresses and keep two live drafts separate; headless routing uses the genuine originating settlement. Still need direct Haven window tab-switch and safe-close acceptance. |
| D02 | Verified for manual pilot | Native nested rows, collapse / Expand all and the file tab from its row; the selected source and project tree share one exact read. |
| D03 | Partial | Real isolated DeveloperLanding connected and retained navigation state across Code → Split; general target attachment not implemented. |
| D04 | Blocked | Needs a connected native Test target and source-mapped Inspect. |
| D05 | Partial | Native Build source save reached the isolated Test surface; static draft inspection and Undo separately proven. Saved Undo and general live visual edits remain open. |
| D06 | Blocked | Shared Floating AI exists, but the production authenticated factory and full conversation/attachment adapter are not mounted here. |
| D07 | Blocked | Compact layout checked; docked AI plus Properties and supported resizers are not integrated. |
| D08 | Blocked | Earlier pilot reported actual last-good CUI outcomes. No V3 Problems-to-source and Test diagnostic demonstration as a complete flow. |
| D09 | Blocked | Representative actual workbench renders reviewed; full Haven shell, supported light appearance and single-tab acceptance are outstanding. |
| D10 | Blocked | Owner HTML Code, Split, Test and AI placements inspected; real Test pilot is connected; docked AI is still missing. |
