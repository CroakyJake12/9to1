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

## Actual combined builds and interaction evidence

**Review status: representative interactions verified; corrections still required. Not a whole-product acceptance or release.**

Source revision `dbf907ece65061f3f89d64f332a2ee564e8ab848` built with generic desktop Release net10.0, local-only NuGet restore and exact pinned local XamlX/DBus archive dependencies, serial SDK lock, `-m:1`, no shared compilation, 8 GiB available-memory floor. Exit 0, 166.5s, min available 32,184 MiB, peak process-tree RSS 821 MiB, one known WebRtcVadSharp platform warning, zero errors.

Actual private app interactions at 1280×800, mode-700 disposable local HOME/XDG/HAVEN_DATA_DIR; no live display, live profile, external account, model download or provider inference. Genuine screenshot evidence is retained at `~/.local/state/9to1-operations/terra-integration-evidence-20261228/dbf907ece/` with build guard receipt and SHA256 manifest. Both the source-build native receipt and 20/20 source-input size/hash matches were checked. The native ink bridge (SHA256 `528e0df0fed673d106c214c197960777b9452686a25d45056415bf803d3494e7`, required exports and no missing linked dependencies) was copied only to the synthetic test profile and supplied through that private process LD_LIBRARY_PATH. This is **not** release or installed native-library packaging verification.

| Actual first-pass scenario | Observed result | Screenshot names in first evidence directory |
|---|---|---|
| Home default/outline hover and tooltip | Briefing's row background RGB(35,36,38)→(52,53,55); edit outline RGB(37,99,235), unchanged inner surface; tooltip RGB(50,51,53). No duplicate profile ellipsis alongside standard profile access. | `home_idle.png`, `home_default_hover.png`, `home_outline_hover.png`, `home_tooltip.png` |
| Files sidebar and folder presentation | Recent and Boards rows show the same localized hover RGB(52,53,55), normal RGB(35,36,38). Blue swatch retains the Boards app mark and selection across sidebar/list/details, including grid. | `files_idle.png`, `files_hover_recent.png`, `files_hover_folder.png`, `files_blue.png`, `files_grid_blue.png` |
| Spaces Options + upstream presentation dropdown | Untouched collapsed Permissions hides footer; expanded shows disabled Save; a pending Just chat choice remains visible when collapsed; Cancel discards without saving. Presentation radio menu opens and actual Prefer text selection changes. Found missing downward chevron in the updated external main trigger. | `spaces_options_clean.png`, `spaces_dropdown.png`, `spaces_dropdown_selected.png`, `spaces_options_expanded.png`, `spaces_permissions_dirty_collapsed.png`, `spaces_permissions_cancelled.png` |
| Planner | Date tile body opened Tue 8 Dec Day view; selected local Haven calendar remained On; editor preselected local calendar/title focus, blocked background click; synthetic event saved at 09–10. | `planner_date.png`, `planner_selected_calendar.png`, `planner_editor.png`, `planner_background_blocked.png`, `planner_saved.png` |
| Boards | Actual synthetic board created via regular scoped Allow once after Details; sidebar and toolbar semantic-icon insertion menus, Paragraph adds second block; ordinary scoped synthetic save. | `boards_create_details.png`, `boards_sidebar_menu.png`, `boards_toolbar_menu.png`, `boards_paragraph.png`, `boards_save_details.png`, `boards_saved.png` |
| Write | Actual advanced colour disclosure correction rendered spectrum and hex controls below the heading, blue swatch coloured synthetic selected text. Pen tools replaced normal toolbar, mouse stroke rendered, Done restored formatting while retaining stroke. Synthetic document saved locally v1. | `write_colour_collapsed.png`, `write_colour_expanded.png`, `write_colour_applied.png`, `write_pen_settled.png`, `write_stroke.png`, `write_done_settled.png`, `write_save_result.png` |

First app closed normally (exit 0). No actual permission policy changes, no standing grant. Test-only board create/save went through existing scoped Home approvals.

### Final source and cold reopen verification

Pinned external committed baseline `5dbf00da184a91c507b9fef2d1b2c4e39359881e` (live Spaces Team chat navigation) merged without overlap/conflicts as `08fbb9679d99fe473b26dc48d823d51290c366af`. One actual observed combined regression fixed on `b7d06765defdc3684dc567e1854ca99946a7cd80`: Presentation menu trigger now uses existing semantic `icon:layout` and 16px size, allowing the shared native template to render its real right-hand downward path. No decorative character, label alteration, radio policy or menu event changes. Existing compact 36px control retained.

Final exact source generic Release net10.0 guarded rebuild exited 0 in 173.7s, min available 31,983 MiB, peak process-tree RSS 799 MiB, same known one warning, zero errors. No code-test suite run. Final evidence `~/.local/state/9to1-operations/terra-integration-evidence-20261228/b7d06765d/`, SHA256 manifest, build and native receipts.

Cold reopened **same disposable profile, fresh process and distinct private display**:
- Board opened with the two saved Paragraph blocks and original synthetic title, tabs restored (`final_cold_open.png`).
- Planner retained synthetic Dec 8 09–10 event (`final_planner_cold.png`).
- Files blue Boards colour and app mark retained in sidebar/list, final hover remained localized; reset returned the original yellow marked artwork and showed Folder colour reset (`final_files_cold.png`, `final_files_hover.png`, `final_files_reset.png`).
- Write retained saved blue text and actual visible native stroke, with saved/autosave status (`final_write_cold.png`). This verifies one local document cold reopen with the matched test-only native library, not export, stylus latency or installed packaging.
- Final Spaces opened with new Team chat navigation visible, no model available by deliberate isolation. Options clean footer absent. Presentation selector now visibly has both canonical layout icon and real right-side down chevron; actual five radio-row menu opened, Always visual selected and checked, full label fit the compact row. Expanded Permissions footer with Save disabled preserved (`final_spaces.png`, `final_options_chevron.png`, `final_dropdown_open.png`, `final_dropdown_selected.png`, `final_dropdown_checked.png`, `final_options_footer.png`).
- Final Home Default fill/Outline and neutral tooltip remained consistent (`final_home_default.png`, `final_home_outline.png`, `final_home_tooltip.png`).
- Final app closed normally, exit 0.

### Open work / limitations

The preceding exact source builds and specified actual flows are verified, not all owner defects or all applications. Existing owner-profile sidebar/width failure remains unreproduced (isolated cold save passed in Haven's own candidate); global dropdown/menu icons and layout settings, wider legacy surface modernization, accessibility/keyboard/high-contrast and responsive/theme breadth, general additional Files root and file icons/modals, and safe separate trusted human/native permission provenance remain open. No permission bypass was introduced. Broader Browse Google Chromium and measured Firefox performance/scaling; Spaces response progress/typography/indentation, regeneration crash, full-thinking/reading status and remaining panels; Write letter/custom bullets, image/media handling, all resize corners, export/roundtrip, stylus/latency, source-only missing-native-library status in missing-library conditions, packaging/standalone startup, shared Boards/Write formatting; Canvas picker, infinite canvas, eraser/overlap/latency/close errors and true shipment; complete Planner and Boards audit remain outstanding. The newly carried external Team chat destination is visible, not independently flow-tested. No whole-product 90/100 approval or completeness claim. No install, promotion, main merge, push or deployment.
