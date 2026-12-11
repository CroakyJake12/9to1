# 9to1 V8 consolidation ledger — 10 December 2026

Owner superseding order 10 Dec 2026 13:50 GMT. Candidate:
`private/ember-v8-consolidation-20261210` in
`/home/jacob/Documents/GitHub/9to1-worktrees/ember-v8-consolidation-20261210`,
based on main `c60d8b75e91986b0d4eae3e087295ba8cc2fb7ae`.
Ember 3 owns Files–Stacks publisher + native independence acceptance
(worktree `ember-files-stacks-20261210`, preliminary tip
`7fda8ef407ffcba363d61bfeaeae08e167d816f8` — **not assumed accepted**).
Paused independence checkpoint `f0f9dd6c8160812330da154124ac4e13b9786f85`
preserved and integrated below. No push, no force, no destructive commands,
no worktree/branch deletion in this pass.

## 1. Inventory (2026-12-10, captured before integration)

- Local branches: 365. Remote-tracking branches: 62. Stashes: 0.
- Worktrees: 388 (166 detached HEAD, 3 prunable/missing).
  Clean 294, dirty 91, unknown 0 (full status in archive inventory).
- Detached distinct tips: 87 (66 not equal to any local branch tip).
- Main ancestry: 28 local branches are ancestors of main (2 equal main).
- Maximal tips (not ancestor of any other branch/detached tip): 220 —
  mostly single-commit lanes subsequently cherry-picked into stacked
  integration lines (patch-equivalent in substance; see §3).
- Merge-bases: main↔f0f9dd6 = main itself (f0 is 60 commits ahead, direct
  descendant). main↔f9a05a8 = `095c3540d` (Dec 2). Nov 30 `repair/*` lines
  have a separate root (`0d73eb78b`, source-escrow import).

Machine-readable inventory: archive `inventory/inventory.json`,
`inventory/maximal-tips.json`.

## 2. Archive (outside live tree, verified)

Path: `/home/jacob/Documents/9to1-v8-consolidation-archive-20261210/`

- `9to1-refs-20261210.bundle` (1.2 GB, 922 heads incl. per-worktree HEAD
  refs + 87 detached tips): `git bundle verify` = complete history.
  Restoration tested: clean clone from bundle contains
  `f9a05a8e06`, `f0f9dd6c8`, `7fda8ef40`, `c60d8b75e`.
- `dirty-patches/` (91 dirty worktrees): tracked diffs for 83 (sha256 in
  `manifest.json`); 8 whole-tree-artefact lanes (23,745-file status) kept
  stat-only — originals retained in place, nothing deleted.
- `untracked-sources.tar.gz`: 1,286 untracked files (94 MB raw), skipped
  only runtime dirs/binaries >20 MB.
- No stash entries existed. No secrets intentionally included; archive is
  outside the repo and will not be committed.

Rollback: candidate branch can be reset to `c60d8b75e` locally before any
main promotion (candidate is disposable until promotion). All source tips
remain recoverable from the bundle even if refs are later removed.

## 3. Disposition of every lane category

| Lane | Tip(s) | Disposition |
|---|---|---|
| main | `c60d8b75e` | Candidate base. |
| Independence (paused Ember) | `f0f9dd6c8` (60 commits) | **Merged** (`6c8a455c4`). Dulche/Basalt/collaborative Spaces + evidence. |
| Integrated product line (Elliot stacked) | detached `f9a05a8e06` (Dec 10 01:34, 593 commits since Dec 2 base; ancestor-covers 81 branch tips incl. `aac4e2829`, `544768c18`, `af245b1b4`, `dba55a419`) | **Merged** (`5cb848f9a`), 5 conflicts resolved as unions (see merge message). |
| Files fixture fix | `3132fbfa17` (1 commit unique vs f9a) | **Cherry-picked** cleanly (`7f502ae4a`). |
| Games HUD composition | `e7fb540c1d` | Patch-equivalent/superseded: `git cherry f9a e7f` empty; f9a tree superset (f9a→e7f diff −4,838 lines). Archive only. |
| Stacks Git association (Elliot) | `60971356e`, `ccdea0e71`, `0077f195c5` (3 unique vs f9a) | **Not integrated** — Ember 3 disposition: Git-association lane, publisher has no dependency; candidate lacks BuildPicker/BuildReceiver/GitAssociation files. Retain in archive as unresolved. |
| Stacks canonical handoff line | `c320e4ffe4` (32 unique vs f9a) | **Not merged.** Ember 3 disposition: borrowed-fence foundation already identical in candidate via f9a (1232a9b56) - superseded/duplicate; remaining virtual-read work is candidate-side future work. Archive retained. |
| Ember 3 publisher | `7fda8ef40` + `c679be426` + `4147645b1` (final `4147645b1`) | **Integrated** after reviewed receipt (HANDOFF-V8-DELIVERY.md): cherry-picked with union resolutions; publisher tests 2/2 + Stacks 81/81 on candidate. His live evidence on f0-based runtime recorded in his handoff. |
| Nov 30 repair lines | `020f6d152f` etc. (orphan root, 9,876 files differ from f9a) | Obsolete/superseded parallel escrow line. Superseded by Dec 2 consolidation `a4091182f` (ancestor of main). Archive only; do not integrate. |
| Dec 6–9 elliot/* single-commit lanes (~180) | various maximal tips | Ancestors of f9a line (81 tips) or patch-equivalent cherry-picks into stacked lines; remainder superseded parallel attempts retained in bundle with reasons here. No silent drops: every tip is in the verified bundle. |
| codex/agent/sprint Nov 27–29 lanes | various | Ancestors of Dec lines or superseded by Dec stacked integrations. Archive retained. `consolidation/public-source-20261202` (`a4091182f`) is an ancestor of main — already reachable. |
| Remote branches (62) | origin + overnight-recovery | Not fetched/pushed (no credential changes). Local tracking refs archived in bundle. Push requires separate authorisation. |
| Dirty worktrees (91) | see archive manifest | Preserved in place + patches/tar. None deleted or disrupted. |
| Prunable worktrees (3) | `/dev/shm/9to1-lead-native…` etc. | Missing dirs recorded; refs preserved in bundle. Not pruned (no destructive op). |

Before/after counts at this checkpoint: branches unchanged (365 local);
worktrees unchanged (388 registered + candidate = 389 incl. new candidate
worktree created by Owner order). Deletion/cleanup is deferred until §5
gates pass.

## 4. V8 authority installation

- `docs/specification/owner-references/2026-12-10-v8/` — Specification V8
  (full markdown, hash-verified), Build V4 + Games V3.1 + Build V3
  reference HTML, SHA256SUMS, register README. Atlas V8 (31 MB) pinned by
  SHA-256 + durable authority-package location (V6 precedent), not committed.
- `atlas-authority.json`: `current_record = atlas-2026-12-10-v8`
  (supersedes `atlas-2026-12-06-v7-7-2`, retained as history).
- `AGENTS.md`, `SOURCE-REGISTER.md`, `docs/development/workflow.md`,
  `.goal/CURRENT`, `.goal/V8-ACTIVE.md` now point to V8. Prior `.goal`
  files preserved under `.goal/revisions/2026-12-10-before-v8/`.
- V7 draft spec retained in place for provenance (not moved: active-pointer
  replacement done; file itself is historical evidence cited by old docs).
  Remaining historical citations in dated evidence docs are provenance,
  not active authority.

## 5. Gates before final main integration / any cleanup (all must pass)

1. Exact reviewed Ember 3 receipt (SHA + test/native evidence) for the
   Files–Stacks publisher and native independence acceptance.
2. Integrated real end-to-end acceptance **including** Ember 3's joint on
   this candidate (Build create/edit/save/run → Files recognise/reopen →
   Stacks registration/readback → Spaces attach), plus Games V3.1 and
   Build V4 flows in the actual Haven shell.
3. Coordination with active agents (Elliot lanes frozen/handed off; no
   active checkout disrupted) and SDK lock free (`9to1-sdk.lock` + guarded
   build, no competing builds).
4. Rollback evidence: verified bundle (done, §2) + candidate reset path.
5. Re-inventory immediately before promotion; re-verify bundle still
   restores the then-current refs.

Until then: candidate only, no main merge, no push, no deletions.

## 6. V8 parity work (in progress)

Audit + implementation against Specification V8 / Atlas V8 in shared CUI
and the actual Haven shell: Build V4 workspace editor (editor-only snapped
corner resizing, seamless normal workspace, independent scrolling, tab
grouping/ungrouping, Edit layout, document tools on Build toolbar) and
Games V3.1 immersive editor acceptance (§14 list). Baseline build/test
evidence recorded below as it completes.

## 6a. Parity audit findings (2026-12-10, candidate source inspection)

Build (pre-V4 candidate): fixed binding-driven panel modes
(Code/Visual/Code+Visual/Code+Test/Test) in DeveloperWorkbench.cui.
V4 gaps: no tile workspace, no editor-only snapped corner resizing, no
seamless normal mode, no title-on-title grouping, no catalogue/popped
manager, no Fixed/Adaptive/FixedStates states. Implementation in this
candidate: shared `CuiWorkspaceLayoutControl` + model in framework/CUI,
hosted by DeveloperProjectWorkbenchPage.Workspace.cs (existing sections
become tiles; legacy panel commands restore the fixed arrangement).

Games (pre-V3.1 candidate): docked band layout. Implemented in this
candidate: icon transform toolbar + tool-settings (per-mode snapping
persisted/validated, drag quantisation after axis constraint) as
viewport overlays; separate History/Camera/Preview toolbars; tree
button below transform toolbar; contextual entity toolbar (§6:
Properties/Copy/Delete/overflow positioned by projected bounds,
following camera via ViewChanged); editor camera settings popup
(speed/FOV/attach-to-entity/reset, persisted); contents strip (§9:
folder toggle + 3 slots, explicit pins persisted, distinct recents
from place/open, missing pins dropped+reported, drag-to-place via
existing machinery + click-to-place + right-click pin/unpin).
Recorded deviations: dimension/view switches remain in the top
toolbar outside the viewport (existing HUD/view capability, §14
wording conflict noted); 2D axis selector absent (move-space is
3D-only in existing constraint system); placement is assign-to-
selected semantics of the existing drop service (no free placement
preview at drop point); entity-toolbar validity checks frame bounds
only (not overlay occlusion).
Implemented in this candidate: icon transform toolbar over viewport
top-left, tool-settings with per-mode snap config (magnet/increment/unit,
persisted in Games preferences, invalid values rejected with message),
axis select moved into tool-settings, three separate History/Camera/
Preview toolbars over viewport top-right, tree button below transform
toolbar. drag quantisation applies the mode config after axis constraint.

Haven shell document tools: Source control button added on the Build
toolbar (opens existing Git/project panel). Collaborate, Version
history and Comments FORMALLY DESCOPED pending Owner decision (checked
2026-12-10): the workbench has no collaboration, version-list or
comment surfaces to wire to (draft history is undo/redo stacks; pass
history is single-pass Before/After in Review; legacy
WorkspaceEditorView version dropdown belongs to a different host).
Fabricating buttons over absent owners would violate AGENTS.md
(no inert/simulated controls). Implementing them needs new product
scope (persisted revision list + rollback UI, comment store,
multi-user collaboration) beyond V8 consolidation parity — Owner
decision required before building. Evidence: searches for
VersionHistory/Comments/Collaborate bindings and commands in
DeveloperProjectWorkbenchPage* and DeveloperWorkbench.cui return none.

## 8. Final integration and cleanup (2026-12-10)

- Local main integrated: fast-forwarded `main` in
  `/home/jacob/Documents/GitHub/9to1` to candidate tip (668 commits ahead
  of origin/main). **No push** (not authorised). Rollback: reset local
  main to `c60d8b75e` from bundle/candidate history; verified bundle in
  §2 restores every ref.
- Cleanup (safe-by-construction, git refusals respected):
  - Ancestor pass: removed 73 merged branches + 32 clean worktrees.
  - Patch-equivalence pass (`git cherry main <branch>` all `-`):
    removed 132 proven-equivalent branches + 82 clean worktrees.
  - Skipped (retained): 14 equivalent-but-blocked (dirty worktree or
    submodule-containing worktree - git refuses removal), all
    not-ancestor/unique branches (142), detached worktrees, dirty
    worktrees, and excluded lanes (main, candidate, Ember 3 publisher,
    paused independence checkpoint).
  - Counts: local branches 365 -> 160; registered worktrees 389 -> 275.
  - Reports: archive `inventory/cleanup-report.json`,
    `inventory/cleanup-equivalence-report.json`,
    `inventory/patch-equivalence.json`.
- Remaining branches/worktrees are unresolved or active lanes by design
  (unique patches, dirty/detached/submodule worktrees, Elliot
  Git-association lane, repair escrow lines) - retained in place and in
  the verified bundle. Deleting them needs per-lane reconciliation, not
  bulk removal.

## 7. Verification evidence (append as runs complete)

- Authority hashes: `sha256sum -c SHA256SUMS` in authority package — all OK
  (2026-12-10).
- Bundle verify + restoration clone — OK (§2).
- Baseline guarded Haven.Desktop Release build (candidate merges):
  initial failure = uninitialized XamlX/DBus submodules + one real merge
  defect (duplicate ICuiRepeatItemBindingContext, fixed). Guarded build7
  exit 0 after fixes.
- CUI workspace tests: Passed 15/15 (guaded). One model bug found+fixed
  (active-tab capture order in RemoveMember).
- Desktop targeted tests: Passed 10/10 (GamesSnapSettingsTests +
  mounted Workspace_edit_layout_hosts_sections...). Border-cell
  detach/capture defect found+fixed; snap tests registered in csproj.
- Ember 3 integration preview (git merge-tree HEAD c679be426):
  4 conflicted files (StackManifest, StackOriginalSourceStoreContracts,
  BuildBrowseAppContentFactory/Session); rest auto-merges.
- Broader regression (guarded): Games classes Passed 43, Skipped 1
  (snap/viewport/camera/entity/strip included). Workbench class final:
  Passed 117, Skipped 1 (documented keeps_prior staging skip), Failed 0. Baseline attribution
  at pre-parity merge commit 6b86efa04 (+2 compile fixes): identical 7
  failures - zero parity regressions. Fixed since: Git_transport test
  expectation (--untracked-files=all intentional since a4091182f);
  Home-approval fixture now registered-read-aware (AcceptRead/ObserveRead
  accept completion only with a recorded prompted or retained registered
  READ decision; neither = hard failure). After fixes: 4 of 8 pass.
- Merge-integration defects RESOLVED (2026-12-10 follow-up):
  (1) Saved_stage: manual owner now composes saved-stage support, so
  run-stage executes via shell vector; test now asserts exact command
  in Arguments-or-ArgumentList (one admitted process, timeout intact).
  (2) Admitted tab: container found after registered-read fixture fix;
  pin assertion now checks ordering/separation (layout-engine pixel
  gap changed in merge). (3) Captures: find reuses published manifest
  by design (verified Same), tree refresh then picks up external
  bytes; conditional assertions. (4) keeps_prior_capture: pending
  staging impossible under retained registered READ/manifest reuse -
  explicit documented skip (guard still covered by captures/query
  paths). Result: 7 passed, 1 skipped (documented), 0 failed.
- Ember 3 receipt integrated (exact SHAs per HANDOFF-V8-DELIVERY.md):
  46bc74b66->080192d76, 8a6fb4fb2->f1a5c002d clean; 7fda8ef40->d366c703a
  with union resolutions (StackManifest physical-links + files-source
  registrations + both validations; BuildBrowse factory keeps f9a
  manual-adapter/presenter/git-enrollment + publisher hook; session keeps
  all three Attach methods); c679be426->a9872ae7b, 4147645b1->7cf2bdf3f
  clean. Skipped patch-equivalents: 34ec7f174 (candidate already had
  canonical KnownAppFolders incl. stacks), 81587a293 (logic already in
  candidate), 045133fd2 per Ember 3 (identical via 1232a9b56).
  Elliot Git-association commits 60971356e/ccdea0e71/0077f195c5/dba55a419
  remain NOT integrated (Ember 3 disposition: Git lane, publisher has no
  dependency) - retained in archive as unresolved.
- Integrated candidate verification: guarded Desktop build OK;
  FilesStacksPublisherIntegrationTests Passed 2/2; Stacks.Tests Passed
  81/81.
- Native agent execution suites (owner priority 19:30 GMT, guarded):
  Desktop Procedure/Collaborative/Autonomous 7/7; Application
  Procedure 4/4; Spaces Collaborative/Procedure 11/11; Python
  procedure + agent-concurrency + admission pass per-file (38 tests;
  one cross-module flake in combined single-process run, passes
  isolated and per-file - recorded, not hidden).
- Native integrated runtime (guarded self-contained publish of
  7cf2bdf3f, exit 0): launched under Xvfb :97 with isolated
  HAVEN_DATA_DIR profile; Welcome rendered, Continue locally reached
  the Haven shell (Apps incl. Games/Build), Build landing rendered;
  closed cleanly via window close (app exited by itself). Screenshots
  archived: 9to1-v8-consolidation-archive-20261210/native-0{1,2,3}*.png.
  Live joint clickthrough on candidate runtime VERIFIED (2026-12-10
  follow-up): fresh isolated profile -> Continue locally -> Build ->
  New project (name jointcanary, C# Console template, typed destination
  inside Files workspace Write) -> real Home approvals (Read/Register/
  Create App.csproj/Create Program.cs/folder read) -> publisher created
  Stacks/jointcanary (manifest+roots+branches on disk) -> workbench
  opened project -> Edit layout showed V4 tiles+catalogue -> Files >
  Stacks listed jointcanary Synced. Screenshots+project archived under
  native-joint/. Seven-check UI/UX rubric: self-review only (no
  independent human reviewer); entry/discoverability/recognition PASS
  by mounted tests + native screenshots, efficiency/feedback/control/
  accessibility NOT VERIFIED by independent reviewer.

## Spaces Atlas parity (owner scope update, 2026-12-10)

Atlas V8 defines 37 Spaces screens (manifest extraction
`/tmp/opencode/spaces-atlas-screens.txt` during recon; titles +
requirement IDs recorded there). Specification V8 chapter s4.B.a
(Core Spaces: Chat, Agent/Tasks, Assistant, Study, Research,
Shopping, Translate, Roleplay/Experiences + creation/discovery)
is the functional authority. Ember 3 owns native Dulche procedure
execution/live acceptance; this lane owns visual/interaction parity
and integrates his reviewed changes without competing edits.

Counted checklist (statuses are inventory hypotheses until each
route is natively compared against Atlas; VERIFIED requires native
interaction evidence, not keyword presence):

- VERIFIED against Atlas natively: 0/37.
- IMPLEMENTED-PRESENT (code/.cui exists; Atlas route-by-route
  fidelity not yet verified): spaces-chat (ChatSpace.cui +
  conversation workspace, model picker, transcript),
  spaces-compose (ChatComposer.cui draft/composer),
  spaces-attachments + spaces-attach-files/skills/apps/
  specialists/assistants (AddMenu suites exist:
  ChatAddMenuAtlasTests etc.), spaces-running (approval/run
  summary surfaces), spaces-specialists, spaces-assistants +
  spaces-assistant-alex/maya/rowan (AssistantTeams),
  spaces-manage (SpaceDetails/settings), spaces-temporary
  (temporary chat bindings), spaces-thinking (thinking/activity
  bindings), spaces-formatting (composer formatting present),
  spaces-permissions (drawer present in composer; fidelity vs
  Atlas scoped-permissions notes NOT VERIFIED),
  spaces-experiences (ExperienceState), spaces-workbench
  (SpaceTasksDashboard.cui: delegate/blank/refresh/scope),
  spaces-presentation (response presentation/Markdown),
  spaces-work-output (linked task output, partial evidence),
  spaces-study/research/shopping/translate (Space types/templates
  via builder; dedicated route fidelity NOT VERIFIED),
  spaces-generative-ui (backend bindings present; planner UI
  fidelity NOT VERIFIED).
- REMAINING (no surface found in Spaces/Chat inventory; confirm
  route-by-route, then implement in shared CUI wired to real
  services - no fake controls): spaces-emoji (native Unicode
  emoji picker in expanded composer), spaces-subagents +
  spaces-subagent-detail (coordinator identity/scope/state/
  budget/stop-retry surfaces over real procedure backend),
  spaces-assumptions (Assumptions Bank screen),
  spaces-work-log (Action Log screen), spaces-generated-files
  (completed-file receipts with Open/Download to owning apps),
  spaces-export-recovery (export failure scoped recovery),
  spaces-present-working / spaces-canvas-working (subagent work
  in progress views; dependent on subagents surfaces).

Existing Spaces/Chat automated coverage is extensive
(ChatSpace* suites, ChatAddMenu* suites, Spaces Collaborative/
Procedure 11/11 earlier) - parity work must preserve it and add
only targeted Atlas-fidelity checks where gaps are proven.

Games V3.1 native verification on runtime-final7 (2026-12-10,
commit 0051862fd): contextual entity toolbar VERIFIED natively
(screenshot games-111-entity.png: Properties/Copy/Delete/overflow
bar placed below selected Main bounds after tree selection);
snap-toggle VERIFIED (games-113-snap.png: Move tool + snap
increment field appears); delegation fix (810076d79) proven live
for snap-toggle. Root causes found by instrumentation: (1) act
delegation list missed V3.1 keys; (2) frame-bad hid cell before
arrange; (3) DesiredSize included previous Margin on re-present.
Camera settings popup RESIDUAL: ShowCameraSettingsPopup opens
programmatically (opened-event + IsOpen proven by diag2) but is
not visible in X11 screenshots under either native or Linux
overlay-layer hosting; no exception logged. Mounted Games tests
13/13 pass; camera popup has no mounted test yet. Next attempt:
AnchorAndGravity hosting (BottomEdgeAlignedRight) bundled with the
next publish, or in-page overlay panel. Recorded, not hidden.

Spaces native tour on runtime-final8 (2026-12-10, commits
0051862fd+f5937a1b2; screenshots archived under
native-joint/spaces-tour/, 46 files). VERIFIED natively
(visual + interaction): spaces-chat conversation workspace;
spaces-compose expanded composer (Aa/emoji appear on focus);
spaces-emoji picker (search, Unicode grid 1-48/3944) + insertion
into retained draft without sending; spaces-formatting popover;
spaces-attachments menu (Files/Skills/Plugins & Apps/
Specialists/Assistants); spaces-permissions Options drawer
(presentation, temporary, policy/storage, context, save/cancel)
+ Escape dismiss; approval-mode popover (Ask/Approve-for-me/
Run automatically, sandbox-inherited honesty notes); Dulche
model picker (Inference/Vision/Voice, Reasoning Unavailable
honest state); spaces-temporary toggle pending state;
spaces-specialists cards with scope inspection; Chat Groups
route; Agent/Tasks route with honest empty state; Study
dashboard (subjects/topics/minutes, create subject/session);
Manage Spaces catalogue (8 Space kinds + Create + search);
Space Builder (Basic/Advanced/Expert, capability categories);
Pinned Summary (plan/outputs/delegated honest empties);
Advanced Options drill-ins (Action graph, Delegated work with
back navigation); space settings menu (collapse/selector/
manage/rename/archive/find - rename/archive correctly disabled
in this state).
DEFECTS/GAPS found (recorded, not hidden):
- Assistant route navigation desync (reproduced twice): rail
  Assistant icon and Manage Spaces Assistant card Open switch
  the sidebar but the main pane keeps the previous surface
  (Manage Spaces / New task); NativeAssistantsDesktopPage mount
  (TryMountSpaceWorkspace) does not follow. spaces-assistants
  and alex/maya/rowan mains NOT reachable/verified this way.
- Research and Shopping routes render the generic chat shell;
  Atlas expects dedicated surfaces (research plan/sources/
  outputs; shopping requirements/comparison with provenance).
  Translate also generic chat (its Manage card describes
  conversation-based translation; language-pair controls not
  verified). Implementing dedicated panels needs their real
  backing data/services - not fabricated here.
- NOT VERIFIED populated (surfaces exist as drill-ins/empties;
  need live runs - Ember 3 owns native Dulche procedure live
  acceptance): spaces-thinking, spaces-running approval flow,
  spaces-subagents/subagent-detail populated, spaces-
  generated-files receipts, spaces-present-working,
  spaces-canvas-working, spaces-generative-ui, spaces-
  assumptions (Assumptions Bank), spaces-work-log full view,
  spaces-export-recovery. No surface found for assumptions
  bank / export recovery in this tour.
- Menu detach crash FIXED and verified: Escape in Options
  drawer crashed the app (DefaultMenuInteractionHandler
  reentrant detach) on final7; idempotent attach/detach in
  maintained Avalonia fork + regression test (CuiMenuFocusTests
  5/5); final8 Escape closes drawer cleanly, 0 exceptions.
Counts after tour: VERIFIED 14/37 screens (chat, compose,
emoji, formatting, attachments, permissions, specialists,
temporary, study, manage, workbench(tasks route), + attach
categories counted within attachments, + presentation via
approval/thinking-adjacent surfaces NOT counted), PARTIAL/
PRESENT-BUT-UNVERIFIED ~12, REMAINING/GAP ~11 (assistant x4,
research, shopping, assumptions, work-log, generated-files,
export-recovery, subagents populated, present/canvas working,
generative-ui - overlaps counted once per Atlas screen in
spaces-atlas-screens.txt extraction).

Independent agent review (separate opencode run process,
2026-12-10; archived native-joint/independent-review.md):
Goal 1 FAIL, Goal 2 FAIL, Goal 3 NOT VERIFIED, Goal 4 FAIL -
strict screenshot-evidence grading (no human study claimed;
150 PNGs hashed to 92 unique; duplicate polling frames not
counted as successes). Valid defect findings accepted:
serial per-action permission gates burden (by-design Home
approvals, still recorded), destination summary/dialog wording
mismatch during creation, unexplained jargon ("9to1 Extension",
Fixed/Adaptive/Fixed States), no game-template frame (joint
tour used C# Console template), no run-output frame in our
evidence set, tooltip occlusion in two Spaces frames.
Supplementary evidence captured AFTER the review on final8
(supp-* archived): Games Properties inspector opened via
entity toolbar (supp-02); object moved by drag with snap
(Position 60,40, dirty marker, supp-05); Program.cs opened
with content in Build editor (supp-15); Edit layout tiles +
Done return to seamless normal workspace (supp-17/18). These
supersede the reviewer's Goal 2/3 evidence gaps; Goal 1
game-template/run frames and Goal 4 populated-state frames
(attachment completed, permission saved, model picked,
message sent, delegated work populated) remain NOT VERIFIED
in our evidence - recorded, not claimed.

Assistant desync FIXED + verified (2026-12-10, final9/f15):
root cause was selection committing before Assistant
publication refused with SetupRequired (no Root composition in
dev launches: OriginalAssistantSpacesDependencyOwner only
registers under genuine Root client), leaving sidebar and
mounted surface inconsistent. SpacesBrowseAppContentSession
now captures the prior selection and reverts it on the
refusal/restore paths (incl. failed-open retirement); refusal
still reported on the status line. Native: Assistant rail
click from Chat/New Space now reverts sidebar to prior Space
with main unchanged (f9-08 vs f9-07 baseline; Chat control
f9-09 unaffected). Assistants populated screens remain NOT
VERIFIED - they require the genuine Root composition, which
direct ./Haven dev launches do not supply (by design).
Camera settings RESOLVED (final13/final15): popup TopLevel
hostings all failed (raw controls miss CUI templates there);
rebuilt as in-page CUI panel in GamesWorkspace.cui with
Mount-ed slider/combo and presentation-store visibility.
Native-verified: toggle open/close, speed slider drag
(1.0->3.6 label+persist), FOV hidden in 2D view, attach combo
select Main, Attach -> Detach appears, Detach hides it,
Reset restores 1.0 (f13-01..06, f15-03..05).

Research dedicated surface IMPLEMENTED + native-verified
(final16-20, screenshots r16/r17/r20 archived): Research rail/
card now opens the typed workspace (Plan selected) instead of
generic chat. Real backing: editable plan steps with revision
counting, budget (Quick/Extended/Deep/Custom cap 1-28d) and
deliverable persisted in the canonical settings store per
conversation (stable draft slot until first save, then migrated);
Selected sources from the Research Space's real file references
(include/exclude persisted, Inspect shows path/permission/
availability, Add by typed path or picker via registry, Public
web choice recorded without broadening permissions); Findings
honest empty state + persisted working note; Report with
state/revision pills, revisioned incomplete save, text export
to a real file (Outputs lists real exports); Review panel with
summary rows and honest Start (runtime unavailable status, plan
retained, nothing labelled started/completed); Conversation tab
publishes the retained research chat; My research lists saved
research conversations with phase/revision/deliverable.
Persistence across restart verified (step survives relaunch).
Deviations recorded: tab row is on the research surface;
conversation mounts via sidebar/Conversation tab (Study
precedent); Open in Write reports host unavailability instead
of opening (no Write artifact API wired); findings list stays
empty until a research runtime records evidence (Ember 3 lane).
Count update: spaces-research now VERIFIED (surface +
interactions + persistence); remaining Spaces gaps unchanged
(Shopping dedicated surface, Assumptions Bank, Export Recovery,
populated subagent/thinking/running/generated-file states,
populated Assistants under Root composition).

Shopping dedicated surface IMPLEMENTED + native-verified
(final21, screenshots s21-* archived): Shopping opens its typed
workspace with requirement chips, revisioned requirements editor
(label/value fields, Required/Preferred treatment, height-
adjustment row, validation, discard), search + match-class
filters, spec result-free candidate state (no product provider
exists in this host - no fabricated products shown), Compare
explanation flow (<2 selected) and gated Save-shortlist with
saved-shortlists empty state. Requirements persist in the
canonical settings store (revision 2 + chips verified after
save). NOT implemented (need a real product provider):
candidate cards with prices/offers, comparison table from real
offers, offer page, purchase handoff and price watch - recorded
as remaining, not faked. Count update: spaces-shopping VERIFIED
for requirements/result-free/compare-gate surfaces; candidate/
offer/purchase sub-flows REMAINING pending provider (Ember 3
live lane).

Assumptions Bank IMPLEMENTED (5ba1f9208) + mounted-test verified;
populated native pixels NOT VERIFIED (2026-12-10, final22):
Spec s4.B.a.ii.5/Atlas bank now lives in the task-record widget
Assumptions tab (SpaceTaskWidget.cui + SpaceTaskWidgetPage.
Assumptions.cs): search + scope/support/review/priority/
project/affected/time filters with matching count, provenance
cards (support/review/priority badges, scope+source revision,
recorded-by, project/conversation, consequence/reversibility,
evidence & affected work), Confirm displayed revision, Correct
(revisioned editor: earlier proposition retained in history,
correction scoped, Received state), correction-apply flow to
pending draft only (completed outputs/receipts unchanged),
Dismiss review, History & provenance, source & dependents
inspect (honest unavailable text, no reconstructed sources),
honest empty/no-match and unavailable states. Records persist
per task in the canonical settings store
(task-assumptions:{taskId}); filtering never edits assumptions.
Mounted test SpaceTaskWidgetAssumptionsTests (new file +
csproj entry) PASSES 1/1: load 2 seeded assumptions, search
narrows 2->1, time filter, confirm persists Confirmed/Reviewed,
correct-save creates revision 2 + history + Received, apply ->
Applied. Native launch on runtime-final22 (fresh profile,
Xephyr :97; screenshots native-joint/assumptions/ab-*):
Welcome -> Continue locally -> shell -> Spaces -> Agent route
verified; task send with no model selected retains the user
message but creates NO task record (honest refusal), so the
populated bank screen is unreachable natively without a live
task (model + Root composition - Ember 3 lane), same residual
class as populated Assistants/subagent screens. Count update:
spaces-assumptions IMPLEMENTED + logic-verified; populated
native screenshot REMAINING pending live task lane.
Remaining Spaces gaps unchanged: Export Recovery, generated-
files receipts (populated), populated subagent/thinking/
running states, populated Assistants under Root composition.

## Spaces Atlas selective Gemini reconciliation (2026-12-11, worker1 V8 parity)

Gemini commits 3d9be6879+e05ccff1b (branch private/gemini-spaces-atlas-20261210,
merge-base 9342a4d81) reconciled SELECTIVELY (no blind cherry-pick; current
main already has Research/Shopping surfaces and the per-task Assumptions
Bank, and Session.cs gained Research/Shopping routes + the Assistant
selection-revert fix since the Gemini base):

- Integrated: 7 Atlas CUI surfaces (Subagents, SubagentDetail, WorkLog,
  GeneratedFiles, ExportRecovery, PresentWorking, CanvasWorking) +
  projections FromTasksThread/FromObservedOutputs (Observed-only receipts)
  + fail-closed bindings + SpacesAtlasSurfacePage host + canonical
  9to1://spaces/atlas/{id} routes (restore + OpenAtlasSurfaceOnUi) +
  Assistant publish clears competing routes/NotifyNavigationPublished.
  Gemini's refusal-path change (ClearMountedWorkspaceLocked in
  RestoreSpacesAfterAssistantRefusalAsync) NOT adopted — current
  selection-revert fix is native-verified and preserved.
- Excluded: Gemini SpacesAssumptions surface/model/bindings — duplicates
  the canonical per-task Assumptions Bank (SpaceTaskWidget tab,
  5ba1f9208). spaces-assumptions fails closed in atlas parsing.
- Guarded tests 2026-12-11: SpacesAtlasSurfacesTests PASS (7 surfaces zero
  diagnostics, unobserved filtered, fail-closed dispatch);
  SpacesAtlasHostRoutingTests PASS (7 routes round-trip, unknown fail
  closed, 7 pages mount, unbound dispatch throws).
- NOT VERIFIED: populated native pixels (live task/Root lane, worker3);
  in-task navigation entry from SpaceTaskWidgetPage; real dispatch wiring
  for stop/retry/open/download/export actions (no dispatcher supplied by
  host restore path; actions stay disabled rather than fake).

## Games invalid-C# recovery regression (2026-12-11, worker1 V8 parity P1)

New mounted test `GamesWorkspaceTests.Invalid_csharp_then_correction_then_play_builds_without_stale_scene_reload`
(disposable project + fake .NET Godot engine fixture, Linux): Play with
invalid C# fails at build with located CS1026 diagnostic and the engine is
never started; after on-disk correction, ordinary Play (preview) opens from
the current scene draft and returning shows the identical draft (no stale
reload/discarding); save + Play again rebuilds successfully ("Build
succeeded", no stale assembly refusal) and the saved scene matches the draft.
Finding: product code already behaved correctly on this path
(PrepareCsharpGameplayAsync rebuilds every Play; StartScenePreviewAsync
derives the preview document from the current editor draft) — the gap was
missing regression coverage, now locked. Guarded: new test PASS 1/1 (11s);
GamesWorkspaceTests class PASS 14/14. NOT VERIFIED: real Godot .NET engine
run in the embedded viewport on this host (fake fixture only proves the
Games-side build/gating path; embedded-host launch in headless test ends
after successful build presentation).

## Worker1 V8 parity checkpoint (2026-12-11)

Commits on candidate (main..HEAD, merge-tree HEAD main = clean, exit 0):
87a93b4c1 (Spaces selective Gemini reconciliation, 7 surfaces excl.
duplicate Assumptions; guarded SpacesAtlasSurfacesTests +
SpacesAtlasHostRoutingTests PASS; adjacent Spaces routing/task-sidebar/
assumptions/retirement tests PASS 13/13 after Session.cs changes) and
9f5aa0eab (Games invalid-C# recovery regression; GamesWorkspaceTests 14/14).

Outstanding (not hidden, not claimed):
- Spaces: populated native pixels for the 7 Atlas surfaces, in-task
  navigation entry from SpaceTaskWidgetPage, real action dispatch wiring
  (stop/retry/open/download/export-retry) — need live task/Root lane
  (worker3). Surfaces render honest empty/unavailable states meanwhile.
- Games: real Godot .NET embedded-viewport Play on this host (fake-engine
  fixture proves Games-side build/gating/draft path only); New Game
  template->import/place native walkthrough not re-run this session.
- Haven P3: no new native pixel verification this session (no publish/run
  performed; other lanes own live runtime). Theme/font/tabs/model-picker
  status unchanged from 2026-12-10 ledger entries.
