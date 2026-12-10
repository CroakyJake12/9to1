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
| s4.C.a.ii.6.f (procedure recovery) | Lossless `CollaborativeConversation` snapshot/restore of assignment records | Implemented (C# tests NOT VERIFIED — SDK lock held, see below) |
| s4.C.b.i.5–6 (Application state Partial result) | Python `partial_result` rollup + C# `DescribeAgentApply` surfacing | Python verified fake-engine CPU; C# presentation test NOT VERIFIED (SDK lock) |
| s4.C.b.i.9 (requested reasoning 0–100 step 10) | `ReasoningScale.SnapRequestedPercentage` + `TryMapRequestedToEffectiveOrdinal` | Implemented pure mapper (C# tests NOT VERIFIED — SDK lock); picker slider wiring remains (below) |
| s2.A.vi–xvii, s4.C.b.i.1–3,7,10,12, s13.C.7–21, s4.B, s3.C.a | Audited; canonical owners identified | Recorded residuals below; no policy invented |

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
- **C# automated technical checks: NOT VERIFIED.** The serial SDK lock
  (`~/.local/state/9to1-sdk.lock`) was held for the whole session by another worker's
  live Haven custody (PIDs 1051659/1051684/1051693/1051695, `run-owned-stacks-stock`,
  elapsed >5.5 h at check). Per `docs/development/workflow.md` the lock + guarded
  build are mandatory; bypassing them would break serialisation and interfere with
  that worker. Intended commands once the lock frees (run serially, guarded):
  - `Haven.Core.Tests` filter `Snapshot_restore_preserves|Legacy_snapshot_without|Restore_refuses_completed|Supervisor_`
  - `Haven.Core.Tests` filter `ReasoningScale`
  - `Haven.Desktop.Tests` filter `HomeDulchePresentationTests.Agent_concurrency_apply`
  Code was reviewed by eye against existing APIs; that is not a compile pass.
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
3. **Fallback Groups (s13.C.12–13,19–20):** no named groups, permanent Default,
   role templates, takeover flag, VRAM arbitration or persistent substitution/failback
   in code. Existing global fallback order (`ModelGovernance`) is not equivalent.
   Authoritative store is undecided in the draft (Home routes vs Dulche profiles).
4. **Implementation Procedure (s4.C.a.ii.6.d–f):** no `ImplementationProcedure`
   authoring type, node kinds, repeat/exit, or Dulche-supervisor enforcement yet.
   Current procedure graph is acyclic, sequential, in-process (`ChatSessionService`);
   assignment records now survive restart (commit 2), graph topology/iteration and
   revisions do not. Do not add a second scheduler — extend `jobs.Scheduler`/`Swarm`.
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
without resolving residuals 1–4 ownership. Exact commits: see `git log` on
`private/ember-independence-20261210` from `fe6662af2`. Before any merge: free/obtain
the serial SDK lock, run the three guarded test filters above, then exercise the
Dulche agent-apply status and a collaborative turn → snapshot → restart → resume
workflow in an isolated candidate, recording the seven s2.A.xvi checks with
PASS/FAIL/NOT VERIFIED per criterion. Request coordination (not action here) if a
GPU-dependent acceptance needs the Volta/RTX owner.
