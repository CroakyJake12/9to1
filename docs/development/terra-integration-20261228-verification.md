# Terra isolated integration review — 28 December 2026

## Baseline and source receipts

- External committed main baseline: `2bd6d0f4c50d95b6080003379b62bbde5a2a63ad`.
- Haven finalized source candidate: `52016af7387521080ad3dc47985c6161319830d8`; finalized branch with evidence documentation: `3083ec6f85e782d4e0af4562c176bb64a18063b5`.
- Integrate in distinct branch `dot/terra-integration-20261228`. This is a review candidate, not a main merge or a release. Earlier individual-candidate interaction evidence is not evidence of this combined revision.

## Haven conflict review

Two files conflicted with external main:
- `framework/CUI/Runtime/CuiButtonFeedback.cs`: preserve the upstream canonical theme alpha, neutral/Glow accent outline, focus outline and Professional Text pointer reveal. The Haven explicit `HoverTint` mode has precedence: Default requests the theme-derived fill; Outline uses the focus/accent outline; None suppresses hover tint/outline and Text reveal. Keep the upstream implicit outline on actual content-bearing chromeless buttons, without broadly outlining empty click-away surfaces or giving implicit buttons a fill. High-contrast focus outline, disabled/pressed handling, template suppression, drag protection and keyboard access remain. Subscribe to the upstream resource keys so the decoration refreshes when the theme changes. A content-less click-away button is still focusable according to its original control semantics; no hit-target or command-routing changes.
- `framework/CUI/Themes/CuiThemeResourceApplier.cs`: retain external main's canonical hover tokens and new popup/opaque fallback tone. Keep the verified Haven Professional dark tooltip formula (3.5% neutral lift from Panel2 toward text); other dark themes use the upstream 12% deeper Panel neutral. Light and high-contrast paths and 7:1 tooltip foreground contrast are unchanged.

All other Haven changes merged without textual conflicts. No permission policy/broker changes. Integrated build and actual interaction verification are pending the shared SDK queue and further approved lane integration.

## Refreshed external baseline and Spaces integration

- New external committed baseline: `dea243e865814fb967ea0f87477fc0a41f6718eb` (parent `2bd6d0f4c50d95b6080003379b62bbde5a2a63ad`). Merge `092435d94403c01c6e87016715c30f271b4d1032` integrated both changed files without conflicts. The mixed-model collaboration and Strata loopback router files are byte-identical to that external committed baseline.
- Vetted Spaces branch: `1f80cca7734d19518727ae370df393882838b41d`; built source `c38614daca2b99c5efd58d3564b5cdf4304dda4a`. The earlier isolated Release build passed, and actual Options-footer collapse/expand, dirty draft and Cancel interactions were observed in a private no-provider profile. Evidence and limitations are recorded in `docs/development/v10.1/spaces-progress-handoff-20261228.md` and `evidence/spaces-options-20261228/`.
- One overlapping path, `9to1 Workspace/Spaces/UI/Chat/ChatComposer.cui`, merged cleanly: upstream presentation dropdown uses its compact 36px control and five radio/check bindings, while Spaces' independent footer visibility uses `Composer.ShowPermissionFooter`. Both bindings and host implementations are retained. No actual permission save or removal of a permission gate was part of the Spaces change.
- Safely carried bounded per-response public-stage timing progress and message typography changes. They compiled in the isolated candidate, but no real response was generated; progress disclosure, stage appearance, font size/indentation, regenerate-response crash, full-thinking disclosure and `Reading Response` status remain outstanding or unverified as specified in the Spaces handoff. No whole-product UI acceptance score yet.
- No integrated build or runtime test performed at this stage; wait for the coordinated SDK slot and remaining approved lane heads.

## Write integration

- Vetted branch head: `4abc2754fdea028907efa290d21be6b19063d760`; actual built and observed source: `40bf96d3f`. No overlapping changed paths with existing integration; all Write changes merged cleanly.
- Actual generic Haven disposable interaction on the isolated source confirmed text-colour swatch application, font selection, descriptive context-menu headings, named-style underline, pen tools replacing the formatting group, a mouse stroke and return to formatting. Native ink preview required a retained source-build bridge with receipt inputs/hash matching; it does not prove installed or release packaging. Evidence manifest and specific open items are recorded in `docs/development/write-owner-defects-20261228.md`.
- The later spectrum/disclosure ordering and concise missing-native-library status changes are source-only, and are carried as candidates requiring compilation and actual interaction on the combined revision. Image insertion/resize/crop/metadata, lettered numbering/custom bullets, other resize corners, custom-column application, persistence/cold reopen/export, native packaging and standalone startup mismatch, crash guard, stylus behavior/pen latency, and full Write visual audit remain open. The picker screenshot is not evidence of successful image insertion.
- No integrated build or native bridge changes made in this merge.

## Productivity integration

- Vetted branch head: `00b7695344c7674366bcb1bacf09a40edaca6092`; compiled and actual interaction source: `9a7a568f4bfcd18907632d1740010b99c4b01953`. No overlapping changed paths with existing review integration; clean merge.
- Actual disposable Planner verified date tile body activation, calendar selection without toggling visibility, local calendar/event save and cold reopen, page-contained editor focus cycle and background blocking, Escape and focus restoration. This is page-scoped, not shell-wide modality. Boards' two real insertion menus show semantic icons; choosing Paragraph inserted a second block. Other actions, display sizes and complete accessibility/visual audits remain pending.
- Canvas candidate includes shared AI strip offset and eraser icon geometry corrections, but missing native Rnote packaging and the private picker directory-path error blocked real workspace interaction. Infinite canvas, overlap, eraser, latency and close-error behavior are unverified; no claim of a working Canvas fix. Shared Boards/Write formatting foundation remains open.
- Original source, build receipt details, evidence links and proof limitations: `docs/development/terra-productivity-audit-2026-12-28.md`. No integrated build performed.

## Final Files and latest external baseline integration

- Current committed external baseline: `1dd97587cfc0612c8a49251544eb8a8c648b4232`. Refresh merge `f49d85303fc88939f6e88107271997df066d62f8` retained the Team Chat navigation/palette changes without conflicts.
- Vetted Files/Browse branch head: `edca2af2962c108a5470cda7fa154796b4ce6b8e`. One overlapping path, BrowseWorkspace.cui, combined the independent engine-choice cards and Haven's profile fallback. Both are retained. No textual conflicts.
- Isolated Files build and actual interaction: list/grid states, colour change preserving the app-mark artwork, cold restart and reset, disposable rename, Firefox chooser and local test-page click. Combined theme/Files sidebar explicit hover must still be verified. Remaining Files/Browse scope includes general additional root, full icon/modal consistency, ordinary-action permission provenance, Google Chromium, responsive scaling and measured Firefox performance.
- No global authorization changes. The Files presentation mutation retains original folder identity, actor and selection/revalidation fences.
