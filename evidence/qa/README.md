# 06-write V8 QA evidence — Attempt 9 (2026-12-11)

Build: `e7db4d7b5` (private/full-v8-06-write-20261211), fresh self-contained
publish (`/tmp/opencode/write06/qa110-publish.log`), launched on private
Xephyr displays (:110 1920x1200, :111 800x1000) with disposable fakehome
profiles. No owner display, no real user data. Authorities re-verified:
Spec V8 + Atlas V8 SHA256SUMS OK, UI-HANDBOOK.sha256 OK.

Screenshots are xwd captures (BGRX decode shows rainbow striping on light
fills — capture artifact, labels remain legible). Filenames:
`<commit>_<route-state>_<viewport>.png`.

## Behaviourally verified natively (keyboard journeys, real persisted state)

- Clean-profile onboarding → shell → Write Start (`..._shell-apps_...`,
  `..._write-start-clean_...`): Blank document + Open/import + Recent empty
  state. No Templates section (none saved yet — correct empty state).
- Blank document → editor `Unsaved draft`, status explains recovery-only
  keeping (`..._editor-blank-unsaved_...`). Typed text → journal autosave
  `Unsaved draft (recovery copy kept)`, word/char count
  (`..._editor-typed-spell_...`).
- Spell-check: red underlines under `paragrapf` and `colour` (en_US active)
  (`..._spell-underlines-crop_...`).
- Hosted Ctrl+S: pressed with surface focused — no save form, status stayed
  `Unsaved draft (recovery copy kept)` (`..._hosted-ctrls-inert_...`).
  Behavioural confirmation of the lane04 MainView interception (source:
  MainView.axaml.cs ~4084, SaveCurrentCommand acts only for
  WorkspaceEditorPage; unchanged at lane04 fd8828cf1).
- First save: Save pill (keyboard) → Name and Destination form
  (`..._first-save-form_...`, `..._first-save-named_...`) → `Saved locally
  at 8:48 PM · v1`, title `QA evidence essay`
  (`..._first-save-saved-v1_...`).
- Views menu opens with checkmarks ✓Continuous/Pages/Book/✓Sections pane/
  Read aloud (`..._views-menu_...`). Pages and Book were switched via the
  Sections-pane footer buttons (keyboard Tab×34/Tab×35 from Section-row
  focus + Enter): single paper sheet `Page 1 of 1`
  (`..._editor-pages_...`) and true facing-page spread
  (`..._editor-book_...`). View persisted across restart (reopened in Book).
- Suggest: Suggest pill (Tab×4) → typing created 19 insertion proposals;
  Review pane auto-opened: count line `19 item(s) · Suggestions change the
  draft only when accepted.`, All changes filter, Previous/Next change,
  Accept all/Dismiss all (19), per-card Accept/Dismiss/Copy link
  (`..._suggest-review-pane_...`). Matches Atlas `writeReviewPanel`
  structure (count chip, filter, prev/next, suggestion + comment cards,
  caption). Visual parity observed; card-button activation NOT demonstrated
  synthetically (see defects).
- Restart → Write Start Recent lists `QA evidence essay · 8 words ·
  Updated 12/11/2026 9:01 PM` (`..._relaunch-recent_...`); reopened by
  keyboard; persisted JSON on disk contains both text blocks (verified by
  parsing the disposable profile's version file). Note: probe Enter keys
  during popup experiments created ~37 empty indented paragraphs before the
  text in this disposable document only — surface appeared empty after
  reopen because text sits below those empty blocks; content intact on disk.
- Bright (havenUiAppearance=1, copied disposable profile): Write Start
  legible dark-on-light (`..._write-start-bright_...`). Bright editor not
  captured (synthetic tab-switching unreliable this session).
- Compact 800x1000: Start collapses sidebar/status
  (`..._write-start-compact_...`); editor keeps Sections pane + pill
  (`..._editor-compact_...`). See defect C2.

## Defects / observations (visual unless stated)

- D1 (shared, behavioural): PopupMenu items (Views menu, File menu) are not
  keyboard-focusable in the hosted editor — 60 Tab steps produced zero pixel
  change inside the open Views menu; Enter probes at Tab×20–48 never
  activated Pages/Book/item; pointer click on `Pages` item dismissed the
  menu without switching. Source: items are Buttons in Haven.UI
  PopupMenu (overlay); HavenInputRouter.MoveFocus traverses all descendants
  including overlay, so exclusion cause is in shared router/rendering
  (lane04/08). Impact: File-menu journeys (Print preview, Document tools/
  templates) cannot be completed natively via synthetic input at HEAD.
  Workaround exists for view switching only (Sections footer buttons).
- D2 (shared layout, visual): Sections-pane footer (Continuous/Pages/Book
  buttons + counts caption) is invisible at normal viewport although the
  buttons work via keyboard (Tab×34/35 verified above). Write-side
  MinHeight workaround on the footer was tested in a fresh publish and did
  NOT fix it (reverted). Suspected CUI Grid Auto-row arrange under
  Responsive constrain (HavenLayoutEngine.ConstrainFlexibleTracks) —
  shared framework owner.
- C2 (Write-owned responsive, visual): at 800x1000 the editor header mode
  pills (Edit/Suggest/View) and toolbar right cluster
  (Properties/More/Views) are clipped off the right edge
  (`..._editor-compact_...`). Needs Atlas compact-header pattern decision;
  not fixed this attempt (no invented design).
- Toolbar single-row vs ribbon tabs conflict and other ledger items:
  unchanged from receipt parity ledger.

## Tests at HEAD e7db4d7b5 (fresh broker runs, Attempt 9)

- Desktop Write classes: 62/62 pass (`qa110-tests-desktop3.log`).
- Infrastructure WriteV8RuntimeTests: 11/11 pass (`qa110-tests-infra2.log`).
- Broad Infrastructure `~Write` filter: 137 pass, 2 failures in
  non-Write classes (TaskExecutionRepositoryTests,
  WorkspaceToolRuntimeTests — pre-existing, recorded in receipt).

## Not captured / not verified natively this attempt

- Print preview pane, Document tools pane + Templates section, Review-pane
  card button activation: blocked by D1 (popup keyboard/pointer) — headless
  router tests cover behaviour; visual parity NOT claimed.
- Bright editor, Pages/Book with visible text at page top (probe paragraphs
  pushed text down; spread/sheet rendering itself verified).
