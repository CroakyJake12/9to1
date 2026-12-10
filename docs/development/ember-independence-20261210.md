# Ember independence integration — 2026-12-10

Branch: `private/ember-independence-20261210`, worktree
`~/Documents/GitHub/9to1-worktrees/ember-independence-20261210`, base `fe6662af2`
(privately qualified managed Basalt + collaborative/procedure tests; **not** live
acceptance, not a release). Private integration candidate only: no push, no merge,
no production promotion, no main edits. Worked only in this worktree. Other lanes
(Qwen Haven/framework, Spaces, Stacks workers; Elliot; other Ember performance/V100)
were read read-only and not interfered with.

## Source register (verified this session)

- Spec: `docs/specification/9to1 Spec (Latest v7 Draft).md`
  SHA-256 `ff7d26ed6587a29ec58af385026b27d39ae59e8ab3032db88779051d389f6faf` — matches
  `~/.local/state/9to1-ember-independence-20261210/SOURCE-REGISTER.md`. Labelled in the
  draft itself as the owner's working draft; approval status unconfirmed in-tree.
  Clauses implemented below are therefore treated as the owner's explicitly directed
  alignment target (assignment 2026-12-10), with open details recorded, not invented.
- Atlas: `~/Downloads/9to1_Atlas_V7_7_2.html`
  SHA-256 `8c57d0ab952fc7bdf8f964444ba5834fcdb2df2155ee1434216ebd529f32a53b` — matches
  register. Title "9to1 Interface Atlas V7 — Editable". Saved state is the embedded
  `ae-state` JSON (schemaVersion 1, revision 188, project `9to1-atlas-editor-v772`);
  default route `home-apps` when no hash is present. Later scripts override earlier
  renderers per the register. Excerpts read selectively under
  `~/.local/state/9to1-ember-independence-20261210/atlas-excerpts/` (v7-extension,
  agent-runtime/controls/spaces, inference-topology, profile-resource-monitor,
  v5-build). Render attempt of the original file: see Verification.

## Requirement map (summary)

Exact clause text is in `spec-excerpts.md` (72 clauses, original line numbers preserved).
Implemented seams map to:

| Spec clause | Seam | Status |
|---|---|---|
| s4.C.a.ii.6.f (procedure recovery) | Lossless `CollaborativeConversation` snapshot/restore of assignment records | Implemented; C# verified 9/9 after lock fix (below) |
| s4.C.b.i.5–6 (Application state Partial result) | Python `partial_result` rollup + C# `DescribeAgentApply` surfacing | Python verified fake-engine CPU; C# presentation verified 2/2 after lock fix |
| s4.C.b.i.9 (requested reasoning 0–100 step 10) | `ReasoningScale.SnapRequestedPercentage` + `TryMapRequestedToEffectiveOrdinal` | Implemented pure mapper (C# verified 49/49 after lock fix); picker slider wiring remains (below) |
| s2.A.vi–xvii, s4.C.b.i.1–3,7,10,12, s13.C.7–21, s4.B, s3.C.a | Audited; canonical owners identified | Recorded residuals below; no policy invented |
| s13.C.20 (Fallback Groups) | `FallbackGroupCatalogue` in ModelGovernance (permanent Default, role templates, scoped resolution) | Implemented core (9/9 tests); store/UI + s13.C.19 substitution/failback remain |
| SDK lock lifecycle (owner 09:24) | workflow.md rule + guarded runner close-on-exec/`--close` + repaired Stacks launcher | Implemented + two-worktree proof; see lock-fix section |

## Implemented commits

1. `ae88e0cf7` — Surface Partial result for mixed agent-apply session outcomes
   (`eng/dulche/service/controller.py`, `test_agent_concurrency_admission.py`).
   s4.C.b.i.5 vocabulary: admitted apply + any `refused_retained` session ⇒
   `partial_result=true`; refused ⇒ false; drained sessions are not partial failures.
   Attempt `state` values unchanged (no silent substitution, no retry-loop change).

2. Lossless procedure snapshot/restore (C#) —
   `Haven.Application/Chat/CollaborativeConversation.cs` +
   `Haven.Core.Tests/ChatSessionToolLoopTests.Collaborative.cs`.
   `CollaborativeConversationSnapshot` gains optional verbatim
   `AssignmentRecords` (state incl. Running/Declined/Blocked, author, description,
   sequence, evidence message id, decline/block reason). `Snapshot()` emits them;
   `Restore` uses them verbatim and refuses Completed-without-evidence, unknown
   participants and duplicates. Legacy snapshots (records null) still restore by
   message derivation. This closes the concrete s4.C.a.ii.6.f hole: previously
   Declined/Blocked/Running records were resurrected as Assigned on restart,
   inviting replay of blocked downstream steps.

3. Requested reasoning scale (C#, core) —
   `Haven.Core/DomainLogic/ReasoningScale.cs` + `ReasoningScaleTests.cs`.
   Pure s4.C.b.i.9 mapper: snap 0–100 step 10; map onto advertised tier ordinals
   (0 = lowest supported, 100 = highest; one level = fixed; colliding/unusable
   scales = unavailable, never invented). Existing 25–100 four-step
   `EffortLevel` scale is unchanged. No picker UI change in this commit.

4. C# surfacing of Partial result — `HomeDulchePanel.Management.cs`
   (`DescribeAgentApply`: service flag, with derivation for pre-flag attempts) +
   `HomeDulchePresentationTests` partial fixture test.

## Verification (honest scopes)

Evidence stage labels per AGENTS.md. Nothing below is live acceptance.

- **Python automated technical check (fake engine, CPU, `CUDA_VISIBLE_DEVICES=-1`):**
  `python3 -m unittest test_agent_concurrency_admission` — 15 tests OK, including the
  new beyond-confirmed-slots partial case. Simulated/fake-engine only; no GPU load.
- **C# automated technical checks: VERIFIED 2026-12-10 after the owner lock fix
  (below),** run serially under `flock --close` + guarded lowmem build while a real
  repaired-launcher Haven preview stayed alive:
  - `Haven.Core.Tests` snapshot/supervisor filters — 9/9 passed.
  - `Haven.Core.Tests` `ReasoningScale` — 49/49 passed.
  - `Haven.Desktop.Tests` `Agent_concurrency_apply` — 2/2 passed (required first
    initialising this worktree's pinned XamlX/Avalonia.DBus submodules; checkout was
    incomplete, unrelated to these changes).
  - `HavenOS.Dev.Tests` guarded-runner reliability + disk precision — 17/17 passed
    (required the missing `InternalsVisibleTo` grant added this pass).
  - `Haven.Application.Tests` `FallbackGroupsTests` — 9/9 passed.
  - Python `test_guarded_lowmem_build` — 8/8 passed (incl. new fd non-inheritance).

## Owner lock fix — SDK lock starvation (2026-12-10 09:24)

Cause: the generated Stacks launcher
`~/.local/state/9to1-independence/stacks-d031-native-prep.0SfMcjbo/run-owned-stacks-stock`
took the global SDK lock on bash fd 8, verified the stage read-only, then launched
Xvfb/Haven without releasing it; fd 8 was inherited for the preview's whole life
(~7 h), starving every serial guarded build. The owner stopped only that stale
service; no other Stacks/Qwen/Elliot work was touched, and the lock file was not
deleted or bypassed.

Fix, canonical (this branch): `docs/development/workflow.md` gains "SDK lock
lifecycle" (lock scopes only genuine shared build mutation; `flock --close`;
explicit unlock+close before preview; per-profile lock owns preview custody);
`eng/development/guarded_lowmem_build.py` documents it and passes `close_fds=True`
with a no-inheritance unit test; `local-swarm/harness.py` uses `flock --close`;
`DeveloperGuardedCommandRunner` sets FD_CLOEXEC on its lease descriptor, with
reliability tests for release-after-verify and child non-inheritance. Memory floor,
disk reserve, resource admission and per-worktree locks unchanged.

Fix, generated launcher (service already stopped; Elliot note `LOCKFIX-0924.md` in
the prep dir): after stage payload verification, `flock -u 8` + `exec 8<&-` release
the SDK lock before Xvfb/Haven; fd 9 per-profile custody unchanged. Backup
`.pre-0924.bak` (sha256 4d5f05a8…cffe), diff recorded, `PREPARED.sha256` pin
updated and verified. `publish-stacks-stock` in the same dir already unlocked
before staging (precedent); `run-format-recipe` reviewed — bounded genuine build,
no preview, scope correct.

Two-worktree proof (`/tmp/opencode/lockfix-0924/`, 10/10): old-style preview
starves a genuine guarded build (bug reproduced); fixed preview stays alive while
worktree B's guarded dotnet build acquires the SDK lock and completes; competing
genuine builds still serialise; lock releases on holder kill and on guarded-build
failure; duplicate-profile preview still exits 75, different profile allowed.

Actual CUI workflow acceptance on the repaired launcher (stock d031 Haven, isolated
profile `/tmp/9to1-stacks-d031.lockfix0924`, Xvfb :238): Welcome → Continue locally
→ Continue without downloading → Apps → Spaces (New chat) by real xdotool clicks,
screenshots inspected; SDK lock stayed free and the preview survived all guarded
C# test runs above. Window-close did not drain the host, so the disposable preview
was terminated by scoped SIGTERM to its own Haven PID (app.exit 143 recorded;
not claimed as clean shutdown). Criteria: Entry/Discoverability/Recognition/
Workflow/Feedback PASS for this navigation goal by self-review (agent tester, not
an independent human); Control/recovery PARTIAL (close did not drain — recorded
defect, pre-existing app behaviour, not introduced here); Accessibility/
Responsiveness NOT VERIFIED beyond rendering + click response.
- **Atlas render (visual check only):** headless Firefox `--screenshot` timed out
  (exit 124, 300 s, no PNG — the 31 MB page never settles under Firefox headless).
  Staged Chromium (read-only use of the Elliot stage binary, CPU-only,
  isolated profiles under `/tmp/opencode/atlas-render/`) rendered successfully:
  default route `home-apps` = "Haven · Apps", Screen 2 of 390, Professional/Dark,
  editor chrome overlay present ("Changes are pending a browser recovery save"),
  content shows Haven Apps with the "Dulche Tekton 80%" model pill; and
  `#v7-procedure` = "Model Hub · Implementation Procedure", Screen 384 of 390,
  showing Coordinator · Qwen 4 → Swarm worker 1–4, Review at checkpoint,
  Fallback group, and Node settings (Fallback chain / Checkpoint) — matching the
  s4.C.a.ii.6.e example visually. Screenshots verify at most a visual condition —
  never interaction or functionality (s2.A.xvii). Pixel paths:
  `/tmp/opencode/atlas-render/final-chrome.png`, `v7-procedure.png` (session-local,
  not committed).
- **End-to-end / seven UI-UX checks (s2.A.xvi):** NOT APPLICABLE to the Python/core
  seams (no changed workspace surface was shipped to a running app this session);
  NOT RUN for picker/Dulche UI because the candidate was not built or launched
  (SDK lock held by another lane; launching would also contend with their live
  Haven). Usability/Product Fit/Functionality/Integration/Separation/User Fit/
  Refinement are therefore all recorded NOT VERIFIED for UI, not passed.
  Montserrat default was verified in source for any future UI work:
  `CuiNativeHost`/`CuiCustomTheme.CreateDefault()` use Montserrat; new CUI must
  inherit `<Theme Name="user_preference">` and set no independent font.

## Continuation — owner-next-0955 P0/P1 (2026-12-10, from `71ee461d7`)

**P0 implemented (`2b1a7b708`): durable executable Implementation Procedure**
in the canonical Dulche supervisor (`eng/dulche/service/procedure.py`),
extending — not duplicating — `jobs.Scheduler`/`Swarm`. There is no second
scheduler: every unit is admitted as an ordinary Scheduler run
(`kind="procedure"`) via `jobs.prepare`/`create` with a stable idempotency
key, so model admission, recipe pinning/storage floors, cancellation and
step-level recovery remain the Scheduler's. The supervisor owns only graph
state in a durable `procedures` SQLite table beside `swarms`: authored
revisions, the effective graph, node iterations, attempt intents (saved
before admission, reconciled by key after a crash), evidence receipts and
task-scoped fallback bindings. Node kinds: `execute`, parallel `swarm`
(with all/any/quorum join), `review` (completion requires a parsed pass
verdict; a failed verdict is retained evidence, never success),
evidence-gated `checkpoint`, `join`, and explicit `repeat` with inspectable
exit conditions plus mandatory `max_iterations` and bounded no-progress
over persisted iteration evidence hashes. Admission validates typed
connections, acyclicity outside controlled repeats (nested repeats are
rejected in this pass), reachable start/exit paths, required
model/profile/role/fallback-group bindings, takeover flags,
`when_to_load` eligibility, registered recipes inside the authorised
workspace, and controller profile existence. Revisions apply at safe
boundaries: completed nodes keep their evidence and are never replayed,
active attempts finish under their admitted definition, pending work adopts
the new definition, removed completed nodes retire with evidence retained.
Stop/resume go through Scheduler stop/resume of the same run (continues at
the saved step); dispatched recipes that fail or need review become
`blocked_review` and are never auto-replayed. Worker refill keeps the
assignment identity and records each attempt's profile. Substitution and
failback follow s13.C.19: the effective profile is persisted per
(binding, authored reference, group), higher-priority candidates are
probed with a bounded readiness check before the next load, and the
authored graph is never rewritten. Controller now starts, checkpoints and
closes the supervisor beside Swarm; daemon exposes `procedures` beside
`swarms`. The simulated engine in tests is labelled simulated — no model,
GPU or network is contacted; Scheduler, SQLite, threads and the recipe
subprocess are real.

Evidence (CPU, `CUDA_VISIBLE_DEVICES=-1`, this branch):
- Python `test_procedure` — **11/11**: admission rejections; parallel swarm
  join + checkpoint + handoff to completion; real recipe subprocess writes
  the disposable project's report file with receipt evidence; repeat until
  review passes with per-iteration evidence retained; bounded no-progress
  and max-iterations block downstream without success; stop→resume completes
  without replaying the completed node; supervisor-restart reconciliation
  by idempotency key dispatches no second model call; substitution then
  failback inside a loop (authored graph unchanged); takeover-disabled
  member skipped and exhausted group unresolved (never another group);
  worker refill under one assignment identity; revision retains completed
  evidence and runs newly added future work.
- Python regressions: `test_swarm` **48/48**, swarm auto-resume/stop
  settlement + procedure **30/30** combined run,
  `test_agent_concurrency_admission` + `test_task_schedules` **42/42**.
- C# compatibility (guarded serial runs): collaborative tool-loop suite
  **38/38**, Desktop collaborative executor **3/3** — existing snapshots,
  the acyclic C# procedure graph and its sequential supervision are
  unchanged and still pass. The C# graph remains the Spaces-side
  coordinator projection; engine-level enforcement of the full procedure
  graph (parallel/repeat/review semantics) is the Dulche supervisor above,
  per s4.C.a.ii.6.e ("Dulche's durable execution supervisor enforces…").

**P1 implemented (`c43870570`): fallback-group persistence + takeover +
scoped bindings.** `FallbackGroup` gains explicit takeover opt-in (null =
unrestricted, preserving prior behaviour); resolution enforces it for
fallback members only. `FallbackBinding` is the pure s13.C.19 record
(resolve / probe-failback / advance-after-failure) scoped per binding key +
authored reference + group. Persistence extends the existing canonical
ModelGovernance settings-store family — `IFallbackGroupStore` /
`VersionedModelFallbackGroupStore` (`models.fallback-groups.v1`), DI-bound
beside the fallback-order store; no parallel store was invented, and the
permanent Default group survives malformed entries. Verified guarded:
Application `FallbackGroups` **11/11**, Infrastructure
`ModelGovernanceStores` **6/6**.

**Not verified / still blocked (unchanged owners):** the seven s2.A.xvi
UI/UX checks for a live Build+Files+Stacks+Spaces journey remain
**NOT VERIFIED** — no UI surface changed in this pass, and the live
roundtrip still needs Elliot's Files→Stacks publisher: read-only check
this session shows `CreateStackAsync` exists only as contract declarations
on Elliot's `private/stacks-git-association-0rsKeM3i` tip `0077f195c`
(75 Application/Infrastructure files diverge from this branch), so no
implementation was merged or cherry-picked here. Picker reasoning-slider
wiring (s4.C.b.i.9) and context-token Application-state (s4.C.b.i.4–6)
remain with the Home/Haven lane per residual 1–2 below; C# Home-approved
Basalt live selection and V100 remain gated on their owners. No GPU was
used by this lane; no main/push/production change.

## Live isolated-candidate journey (2026-12-10, from `9c54469e1`)

An isolated candidate was built from this branch and driven through the
actual Haven UI with real pointer/keyboard input (xdotool on the native
display; screenshots under `/tmp/opencode/procedure-candidate/shot-*.png`,
session-local evidence, not committed):

- **Build:** guarded publish under `flock --close` + `guarded_lowmem_build.py`
  (exit 0, 130 s, receipt `/tmp/opencode/procedure-candidate/publish.log.guard.json`),
  self-contained linux-x64 to a fresh runtime dir, frozen read-only.
  Source `9c54469e1`; `Haven` sha256 `87e38bef…2098d`, `Haven.dll` sha256
  `fd6ff63a…ceba` (`runtime.sha256`). `live_preview.py prepare` was **not**
  used: it requires a coordinator admission receipt the guard does not
  supply, and no admission was manufactured. The candidate was launched
  directly with an isolated profile (`HAVEN_DATA_DIR=/tmp/opencode/procedure-candidate/profile`,
  `CUDA_VISIBLE_DEVICES=-1`), the repaired-launcher custody pattern.
- **Environment finding:** under bare Xvfb (no WM) the native folder picker
  never maps (its portal dialog opened on the host display instead); the
  journey therefore ran on the real desktop display with the same isolated
  profile. The first Xvfb instance's stale Home lease blocked a second
  instance until its exact PID was terminated — recorded, scoped to our
  own launched processes only.
- **Journey (all steps through the UI):** Welcome → Continue locally → Apps
  → Files → *Choose an empty folder* (native picker) →
  `/tmp/opencode/procedure-candidate/workspace` registered (8 app folders
  created, Files shows them Synced) → Build → New project: name
  `DisposableJourney`, destination picker-chosen, template `C# Console` →
  Create project → real Home permission requests accepted once each
  (`dev.project.source.read`, `dev.project.setup.commit`, per-file reads;
  permissions window showed 0 pending after each) → project registered and
  opened, `App.csproj` + `Program.cs` written into the workspace →
  Refresh project/Project files ("2 entries in this folder", "Project files
  refreshed") → Search/Go-to-file `Program.cs` ("1 matches · page 1 of 1").
- **Concrete blocker found in this candidate:** explorer and search-result
  Repeat rows do not render (status texts update; row buttons are invisible
  and absent from the keyboard tab order in both panels), and
  Next-matching-file only re-triggers read approvals without opening the
  document (`0 / 8 open documents` throughout). The edit → save → test
  steps therefore could not be performed through the UI. Files also does
  not surface the Build project folder in the workspace root (8 app
  folders only, before and after refresh) — the Files→Stacks/Build
  publisher joint remains Elliot-lane territory, now also observed live.

Seven s2.A.xvi checks for this journey (agent self-review, not independent
human acceptance): (1) Usability **FAIL** — setup/create flows discoverable,
but opening a project file was not achievable; (2) Product Fit **FAIL** —
creation conforms, the required edit workflow does not complete;
(3) Functionality **FAIL** — real persistence for workspace/project/search,
no edit/save/test; (4) Integration **FAIL** — Build↔Files-workspace
prerequisite and Home permissions genuinely integrated, Files does not
surface the Build project (publisher missing); (5) Separation/Authenticity
**PASS** — honest refusals, real approvals and pending counts, no fake
success states observed; (6) User Fit **FAIL** — a developer cannot close
the edit/test loop in this candidate; (7) Refinement **FAIL** — generally
coherent presentation, but invisible explorer/search rows are a visible
functional defect. Stacks and Spaces were not exercised in this journey:
Stacks still needs Elliot's publisher commits (coordination request
above); Spaces was verified only to the extent of prior sessions.

### Diagnosis and fix (`9eb9a95cf`), candidate rerun

The invisible rows were reproduced in a mounted workbench test
(`Mounted_workbench_renders_explorer_and_file_navigation_rows_after_real_reads`:
binding had 1 row, visual tree 0 entry buttons — FAIL before, PASS after).
Root cause: `DeveloperProjectWorkbenchPage` never implemented
`ICuiRepeatItemBindingContext` (unlike the canonical
`DeveloperSavedProjectsPage`). The CUI Repeat resolves item keys/properties
via the host provider, the item's own `ICuiBindingContext`, or dictionaries;
the workbench's plain-record row types are none of those, so key resolution
failed on refresh (retained as a runtime diagnostic) and rows silently
never materialized while sibling status texts updated. Framework-side pins
in `CuiRepeatContainerLayoutTests` (post-load arrival, Container-rooted
items, scrolling ancestors, hidden-then-shown branches — 8/8) show the
framework Repeat composition itself is correct. Fix: canonical per-type
`TryGetItemValue` switch on the page. Suites: source-observation/navigation
6/6. Pre-existing unrelated failure unchanged:
`Admitted_manual_document_renders_a_selectable_tab…` (ScrollViewer extent
assert, fails identically before this change).

**Rerun journey (candidate `9eb9a95cf`, Haven.dll sha256 `16e6e7d3…afa4a`,
same isolated profile):** Project files now render (`App.csproj`,
`Program.cs` rows) → open `Program.cs` (1/8 documents, after scoped read
approval) → edit in the real editor to
`Console.WriteLine("DISPOSABLE-EDITED-V2");` → Review edit shows exact
before/after → Apply reviewed → Home write approval
(`dev.project.source.edit`, expected-revision bound) → disk file verified
by `cat` and UI status "Reviewed edit applied and verified (post-write
revision 839d77e3…); unrelated content preserved". Terminal `dotnet run`
and Tests-panel commands were dispatched through the UI with approvals
completing, but produced no visible output and no `bin/obj` artifacts in
the project folder — the run/test step remains **NOT VERIFIED** (process
owner staging/output not observable in this composition; an unsaved
editor draft also still shows a trailing `;dotnet` fragment from a
misdirected typing, while the saved file is correct).

Updated seven checks for the rerun (agent self-review): (1) Usability
**PARTIAL PASS** — open/edit/review/apply all discoverable and keyboard
operable; (2) Product Fit **PASS** for create/open/edit/save, test step
unverified; (3) Functionality **PASS** for the edit/save loop (disk-verified),
**NOT VERIFIED** for test output; (4) Integration **PASS** for
Build↔Files-workspace prerequisite and Home permissions, Files still does
not surface the Build project folder (publisher missing — Elliot lane);
(5) Separation/Authenticity **PASS**; (6) User Fit **PARTIAL PASS** —
developer can create/edit/save/review natively, test loop inconclusive;
(7) Refinement **PARTIAL PASS** — rows render and align; remaining defects:
misdirected-typing draft divergence, no visible terminal output.

### Terminal/Tests execution diagnosis (`e82056523`) and candidate rerun

Why approvals completed with no artifacts in the previous rerun: on a manual
(no-AI) page, `dev.run-command`/`dev.run-tests` dispatch reaches
`DispatchManualAsync`, which throws "This operation requires a current
authorized Build Task/execution authority; not available in a manual no-AI
open" (`DeveloperProjectWorkbenchPage.cs:1099`). Availability was already
correctly gated in code (`IsActionAvailable` manual switch excludes both),
but the template buttons (`DeveloperWorkbench.cui` dev-terminal-run /
dev-test-run) had **no `Interactive` binding**, so they rendered enabled,
accepted activation, and silently did nothing user-visible — while
unrelated editor-focus read approvals completed in the background. The
manual process owner (`DeveloperManualProjectProcessOwner`) supports only
declared routes (run targets via `CaptureOriginalManualExecutionAsync`,
saved stages, Git inspection); no Home/Files admission contract exists for
arbitrary explicit commands.

Fix (this branch): `CanRunCommand`/`CanRunTests` bindings
(= `IsActionAvailable`) and `Interactive` gates on both buttons. Mounted
regression `Manual_workbench_reports_explicit_terminal_and_test_commands_unavailable`
failed before (buttons effectively enabled) and passes after (2/2 with the
explorer-rows test). Rerun on candidate `e82056523` (Haven.dll sha256
`09695162…6760c1a`, same isolated profile): rows render, `Program.cs`
reopens showing the persisted `DISPOSABLE-EDITED-V2` text (edit survives
rebuild), and the manual Terminal/Tests buttons now report their true
unavailable state instead of fake-enabled. The declared run-target route
was not completed in this rerun: the template project declares no run
configuration (`Run target` stays unavailable) and the run-target
creation/selection flow was not located in this session's remaining steps.

Precise owner handoff for the remaining test step: generic explicit-command
execution in manual pages needs a Home/Files manual-execution admission
contract for arbitrary commands (analogous to
`CaptureOriginalManualExecutionAsync` for declared configurations) —
Home/Files lane. Until then, manual test execution must go through a
declared run target or saved stage. Updated checks: Functionality remains
PARTIAL (edit/save verified; test execution NOT VERIFIED), Refinement
improves (no fake-enabled run buttons), Separation/Authenticity PASS.

### Declared run-target route (mounted proof + live gap)

New mounted test `Manual_console_run_target_reviews_saves_then_runs_real_command`
passes end-to-end against the genuine Home/Files fixture: New target →
exact command/timeout → Review declaration → Save (no execution on save —
artifact absent) → Run target with separate execution admission →
`ProcessSucceeded`, ProcessOutput contains the command output, and the
command's file artifact exists on disk. So the declared-target manual
execution route itself works.

The live candidate run of the saved `run` target
(`/home/jacob/.dotnet/dotnet run`) still did not prove success ("No
original process result…", retained causes not surfaced in the UI beyond
that status line, no `bin/obj`). Discriminators not completed live:
absolute-path executable parsing in `WorkspaceToolProcessRequestFactory`,
PATH-less spawn environment, or physical outcome validation in the product
composition vs the fixture rig. A second printf target creation attempt in
the live UI was abandoned after synthetic-input navigation repeatedly
landed in the stage editor (nothing was saved). Owner handoff: surface
`OriginalErrors` text for manual runs in the Output panel (observability),
and confirm the product-composition physical invocation path for declared
targets against the fixture rig (Home/Files process owners). Seven checks:
Functionality remains PARTIAL (declared route mounted-verified, live run
unproven), Integration PARTIAL (Files publisher still missing).

**Error surfacing fix (`4c98fd277`) + mounted proof:** manual-run publish now
appends retained `OriginalErrors` to `ProcessOutput` under `[retained errors]`
(previously invisible beyond the generic status line). The mounted
`Manual_console_run_target_reviews_saves_then_runs_real_command` test passes
end-to-end in the Home/Files fixture (review → save without executing →
separate execution approval → `ProcessSucceeded`, real output, real file
artifact), so the declared-target route itself is sound; the live absolute-
path `dotnet run` failure is composition/command-specific and its retained
cause now has a UI surface to read on the next live run. Live rerun of the
run step in this session was abandoned after repeated synthetic-input focus
races with other desktop windows (nothing further was saved or altered;
project file on disk still contains the verified edited line). Seven checks
unchanged from the previous section except Refinement/Functionality note the
new error surfacing; live test execution remains NOT VERIFIED pending a
rerun that reads the retained cause.

**Live rerun completed (candidate built from `4c98fd277`, same isolated
profile):** clean launch → reopen `DisposableJourney` fresh from the saved
projects list → Tasks panel → select declared `run — console` target →
Run target → exact Home console-run approval accepted once → process
exited 0 with stdout `DISPOSABLE-EDITED-V2` in the Output panel ("Original
manual console process exited 0 and its owners closed" / "The exact saved
console target completed through Home/Files manual admission") and real
`bin/Debug/net10.0/App.dll` + `obj/` artifacts on disk. The earlier live
failure was synthetic-input misses on the approval (request stayed pending
while unrelated completions were misread), not a product execution defect;
the mounted fixture proof and this live run now agree. Updated seven
checks: Functionality **PASS** for the create→open→edit→review→apply→save→
declared-run loop (disk- and artifact-verified); Integration remains
**PARTIAL** only for the Files↔Build publisher joint (Files app still does
not surface the Build project folder — Elliot lane, coordination request
already recorded); Usability/Product Fit/User Fit **PASS** for this
journey by agent self-review; Separation/Authenticity **PASS**; Refinement
**PARTIAL** (navigation via synthetic input on a shared desktop is fragile;
product keyboard paths themselves worked throughout).

**Nested repeat bodies implemented (procedure supervisor):** repeat nodes may
now appear in another repeat's body (direct-parent uniqueness retained,
containment cycles and depth > 8 rejected at admission). Iteration identity
is the dotted owner-counter path (`"1.2"` = outer 1, inner 2); an inner loop
restarts from iteration 1 on each outer advance with prior evidence retained
under its own keys, and Scheduler idempotency keys include the full path.
Tests: `test_nested_repeat_inner_loop_runs_fresh_each_outer_iteration`
(counts 4/4/2/2 across two outer passes, keys `{1.1,1.2,2.1,2.2}`) and
depth-limit rejection — `test_procedure` now 13/13; swarm/admission
regressions 34/34. Remaining open items and evidence status (no owner
contact/refusal evidence exists in this session — owners below are from the
assignment records, not refusals): Files→Stacks publisher (Elliot; contracts
only on `0077f195c` as of the read-only check), picker/context wiring
(Home/Haven lane), live-model procedure acceptance and VRAM arbitration
(Volta/GPU owner), CUI procedure authoring surface (Home/Build lane). None
is claimed blocked-by-refusal; each remains open with its named owner.

**VRAM arbitration conservative fallback (s13.C.13, procedure supervisor):**
on a VRAM-specific admission/load failure (marker-matched reason, no GPU touched),
the supervisor checkpoints (durable save), records the resident/protected
snapshot (residency-owned or suspended models are protected and excluded) and a
60-second notice intent in binding history, defers exactly one retry of the
same candidate, then deterministically skips to the next fitting candidate —
no decision model, no unload performed by this supervisor (residency remains
the controller/Swarm owners'), bounded (one defer per candidate per binding),
explicit stop wins. Wired at both admission failure and settled-run failure
(no recipe dispatch). Tests: defer-then-succeed same candidate, defer-
exhausted-then-skip with protected resident recorded, non-VRAM failures never
defer — `test_procedure` now 16/16. Full s13.C.13 arbitration with actual
eviction/restore still needs the GPU/Volta owner's residency machinery.

**Picker requested-reasoning wiring (s4.C.b.i.9):** the compact (and settings)
slider now uses the requested 0–100 step-10 scale: `CompactReasoningMaximum`
is 100, tick/small/large change are 10, Quick/Deep captions sit under the
compact slider, `TryGetReasoningSelection` snaps via
`ReasoningScale.SnapRequestedPercentage` and maps to the effective advertised
ordinal via `TryMapRequestedToEffectiveOrdinal` (unavailable when no level is
advertised; one level fixed), and the requested value is retained per role on
the surface (`_requestedReasoningByRole`, seeded from the effective level).
Mounted test `Compact_picker_reasoning_slider_uses_requested_scale_with_per_role_retention`
failed before (maximum was the ordinal count-1) and passes after; all 81
HomeModelPicker tests pass guarded. Boundary: retention is session-level on
the picker surface; cross-restart requested persistence would need a profile
field owned by the Home/Dulche profile lane (effective selection already
persists via the existing route commit).

**Publisher joint blocker evidence (rechecked this session, read-only):**
`IFilesService`/`IFilesOwningAppCreationRouter.CreateStackAsync` exist only as
contracts (`9to1 Workspace/Files/CUI/Contracts/HostedFilesContracts.cs:359,396`):
zero implementations in this tree, and likewise contracts-only on Elliot tips
`0077f195c` (stacks-git-association), `dba55a419` (connect-git-cold-native),
`c320e4ffe` (stacks-canonical-build-handoff). `StackEngine.CreateProjectAsync`
also has zero production callers in this tree (tests only). Files listing
source is the `DurableDriveProvider` store seeded at workspace setup with the
8 app folders (`NativeFilesWorkspaceService.cs:161-185`); Build project folders
created directly on disk are invisible to Files until registered through that
provider — the registration/publisher step Elliot's branches are implementing
("one-time Home and Files metadata owner" for Stacks Git association, 67 files
differing under Stacks/Files). No synchronous contact channel to Elliot exists
in this session and no refusal is claimed; per assignment instructions his
exact reviewed publisher commits must be coordinated before integration (not
cherry-picked), and a parallel registration path here would collide with that
metadata-owner design. Seven-check impact: Integration remains FAIL for the
Files↔Build/Stacks joint specifically (all other integration seams verified
live); other checks unchanged from the run section above.

**Procedure authoring slice (converter seam):** `ProcedureAuthoring.ToProcedureGraph`
(Haven.Application) converts a `CollaborativeProcedureGraph` over coordinator
assignments into the procedure.py graph format — execute/review kinds by
participant role, `model:profile` keys from participant bindings (or explicit
role bindings), instruction/acceptance from assignment text, typed
`depends_on` with handoff `inputs_from` — reusing topological validation plus
roster/assignment preflight, reporting every error without substituting.
Verified by `ProcedureAuthoringTests` (4/4) and a Python admission test
consuming the exact exported shape (procedure suite now 17/17). Panel seam
handoff (Home/Build lane): attach the editor beside the existing Chat Space
`chat.execute-procedure` action (`ChatSpacePage.cs:275`, currently builds a
linear graph from waiting assignments with no authoring surface); bindings
should edit `CollaborativeProcedureStep` rows (Description/Participant/
DependsOn) and surface `ProcedureGraphExport.Errors` verbatim. The full
s4.B.a.iii node-canvas editor remains Build-lane work; no second editor was
created here.

## Live third-party / other-lane state (read-only, this session)

- Recent branch tips after `fe6662af2` include Elliot Stacks work
  (`private/stacks-git-association-0rsKeM3i`, `private/connect-git-cold-native-*`,
  `review/stacks-owned-*`, Dec 9 16:00–23:18) — not merged here, not cherry-picked.
- Basalt qualification receipts are the Dec 9 record in
  `docs/development/dulche-integration-20261209.md` (managed Python path exercised;
  C# Home-approved selection not exercised live; production gated). Reused as
  evidence only; no hardware touched by this lane (other Ember owns V100).
- Build→Files manual save/read roundtrip and Spaces attach exist in-tree
  (`DeveloperManualSourceEditOwner`, `SpaceDevelopmentWorkspace`); the missing joint
  is Files→Stacks observation (`IFilesService.CreateStackAsync` has declarations in
  `HostedFilesContracts.cs` but no implementation/callers in this tree, and no
  `StackEngine` mention in Dev/Files/Spaces/Desktop). That publisher is Stacks/Files
  owner territory (Elliot lane) — deliberately not duplicated here.

## Residuals / unresolved conflicts (do not invent policy)

1. **Reasoning slider wiring (s4.C.b.i.9):** `ModelPicker.cui` slider still binds
   ordinal 0..N-1 (`CompactReasoningMaximum`/`Ordinal`,
   `HomeModelPickerCuiScene.Runtime.cs:13-24,86-88`); Vision route unavailable;
   per-role requested retention and Quick/Deep captions not wired. Mapper is ready
   in `ReasoningScale`; wiring needs the picker owner (Home/Haven lane) because the
   TwoWay binding + commit path (`CommitReasoningLevel`) changes saved semantics.
2. **Application state for context tokens (s4.C.b.i.4–6):** existing backend applies
   agent-concurrency (slots/guaranteed context), not profile context-token changes;
   sessions are `run_id`s; no badge/Inspect page/Attempts card; retry does not yet
   target only unresolved sessions. Vocabulary mapping recorded in commit 1/4;
   full context-token apply needs its own owner decision (see conflict 6).
3. **Fallback Groups (s13.C.12–13,19–20):** takeover opt-in, scoped
   `FallbackBinding` substitution/failback records and canonical-store
   persistence are implemented (continuation section above). Still missing:
   VRAM-aware arbitration (s13.C.13, needs the GPU/Volta owner), Model Hub
   group-editing UI (Home lane), and Mesh synchronisation of group
   definitions (s13.C.2 mechanics remain open). The global fallback order
   (`IModelFallbackOrderStore`) is not equivalent and remains in place.
4. **Implementation Procedure (s4.C.a.ii.6.d–f):** implemented in the Dulche
   supervisor (continuation section above): typed nodes, parallel swarm,
   joins, review checkpoints, explicit repeat/exit with bounded
   no-progress, durable state/revision/evidence, resume without replay,
   worker refill and cancellation/recovery, all over `jobs.Scheduler`.
   Remaining: nested repeat bodies (rejected at admission; flatten
   explicitly), CUI graph authoring surface in the Plan control (Home/Build
   lane; the durable graph API and daemon route exist), and live-model
   acceptance of a procedure run (needs GPU-owner coordination; tests use a
   labelled simulated engine). The C# `CollaborativeProcedureGraph` stays
   acyclic/sequential by design as the Spaces coordinator projection.
5. **Advanced Permission Options (s13.C.11):** Whitelist/Greylist/Blacklist lists do
   not exist; canonical owner is Home trust/grants. Granularity/scope vs grants is
   unspecified in the draft; gate wiring must go through Home permission flow.
6. **Open/conflicting V7 details (recorded, not resolved):** i.8 and i.11 absent;
   Assistant/Specialist placement open (i.10); superseded expanded picker layout
   still in tree vs i.1; Auto-context ≥128k feasibility algorithm unspecified
   (planner refuses unmeasured KV — claiming 128k would conflict); Mesh conflict/
   credential mechanics open (s13.C.2/C.21); Resource monitor (s4.C.b.i.12) telemetry
   (disk/power/context occupancy/freshness) absent from `engines.resources()` and
   avatar-menu owner not located in `Haven.Desktop`; FloatingAiBar vs unified
   composer exemption undecided (s4.B.a.i.3.a vs s8.C.a.i.3.a).
7. **C# Home-approved Basalt live selection** and **V100** remain gated/blocked on
   their owners (Dec 9 handoffs). No GPU was used by this lane.
8. **Build+Files+Stacks+Spaces live roundtrip** needs the Stacks publisher (Elliot)
   and a built candidate under SDK custody; scripted CPU tests in-tree do not
   constitute live acceptance.

## Elliot handoff

Receiver: Elliot (integration). Give this branch read-only review first; do not merge
without resolving residuals 1–2 ownership (Home/Haven lane) and the Stacks
publisher below. Exact commits: see `git log` on
`private/ember-independence-20261210` from `fe6662af2` (latest: `2b1a7b708`
procedure supervisor, `c43870570` fallback-group persistence). The guarded
test filters above have run and pass (see lock-fix and continuation
sections), and the repaired Stacks launcher no longer starves serial builds
(note left in its prep dir for your adoption in future launchers).

**Coordination requests (no action taken here):**
1. *Stacks publisher (blocks P2 live roundtrip):* please confirm the reviewed
   publisher/receipt commits for the Files→Stacks observation joint
   (`IFilesService.CreateStackAsync` has declarations only in this tree and
   on `0077f195c`). This lane will not cherry-pick or merge your Stacks
   branches (75+ files diverge); once you name the exact reviewed commits,
   the Build+Files+Stacks+Spaces disposable-project journey and the seven
   s2.A.xvi checks can run against an isolated candidate.
2. *Home/Haven lane (picker wiring):* the s4.C.b.i.9 slider and s4.C.b.i.4–6
   context-token application state need the picker owner's
   binding/commit-path decision (residuals 1–2); the pure mapper and the
   `partial_result` vocabulary are ready on this branch.

Before any merge: exercise the Dulche agent-apply status and a collaborative
turn → snapshot → restart → resume workflow in an isolated candidate built
from this branch, recording the seven s2.A.xvi checks with
PASS/FAIL/NOT VERIFIED per criterion. Request coordination (not action here)
if a GPU-dependent acceptance needs the Volta/RTX owner.
