# Dulche Phase 2 — Operation Fluid Inference / Collaborative Intelligence (2026-12-09)

Status: substantial integrated candidate on branch
`private/dulche-basalt-flexible-inference-20261209` (baseline `b487ac147` preserved).
No GPU/CUDA activity, model download/load, live-service change, driver/broker change,
sudo, push or merge was performed. This does **not** claim the full Dulche
specification complete; precise gaps are listed below.

References checked: root `AGENTS.md`, V7 draft excerpts supplied with the
assignment (s4.C.b.i.1–12, s13.A–E, s4.C.a.ii.6.d–f, s4.B.a.ii.3.2.a), Atlas v4 /
runtime-architecture and spaces excerpts, SPUI-155–163 (Assistants/Teams).
**Atlas V7.7.2 named in the directive was not found in this tree** (latest
registers present: Atlas v5.2 / v4). No new visual specification was invented;
all UI work uses the existing CUI Dulche profile surface.

## Implemented

1. **Basalt preferred automatic Thunder-segment backend**
   - `InferenceEngineDispatcher`: uncalibrated automatic ordering is now
     Basalt → llama.cpp → Strata. Basalt appears only when its verified support
     row passes compatibility (v2 Basalt pack, `BASALT_MODELS` registration,
     centralized topology, Blackwell sm_120/sm_121, enabled pinned profile), so
     ordering alone can never select an unqualified build. Explicit manual
     selection, Engines.PreferredEngines, measured calibration ordering
     (`InferenceCalibrationCache.TryOrder`), Strata/Lightning/Volta paths are
     unchanged. Basalt remains an internal Thunder backend label, not a public
     engine replacement.
   - `BasaltCandidateProfile` gains optional `ConcurrencyPolicy` and
     `RequestsPerEndpointCap`; the factory passes them to the planner and
     refuses (typed `OutOfMemory` engine error, zero slots) when admission is
     not granted instead of launching a server that claims unsupported slots.
   - `InferenceSpeedOptimiser` (s13.C.10): pure measured-profile selection —
     same model/artifact/hardware/context/quantisation only, speculative only
     with exact verification, quality-checked + error-free + finite worst
     accepted-token rate required, slot cap honoured, baseline always retained
     as rollback (`RollbackConfiguration`).

2. **Dynamic workers (backend-independent)**
   - Canonical `AgentConcurrencyPolicy`/`AgentConcurrencyPlanner`
     (`InferenceEngines/AgentConcurrencyPolicy.cs`): Single/Fixed/Dynamic,
     owner maximum, optional minimum workers, hard guaranteed
     `MinimumWorkerContextTokens` floor (never shrunk/rounded), separate
     requests-per-endpoint cap. Budget derives from actually admitted device
     memory minus resident weights/headroom/512MiB reserve and a
     producer-measured KV bytes/token; devices are never summed unless a
     backend names a pooled set it demonstrably supports. If even one worker
     at the floor cannot fit (or Fixed/minimum counts cannot be met), the plan
     refuses with zero slots and an actionable reason — queue/reject, no silent
     shrink. Requested vs confirmed values are separate fields
     (`Requested` vs `ConfirmedSlots`/`GuaranteedContextTokensPerWorker`,
     `LimitingFactor`).
   - `BasaltConcurrencyPolicy` refactored onto the shared planner for explicit
     policies; legacy no-policy path keeps the conservative single slot only
     when no measured KV budget exists, and the measured-insufficient case now
     returns a zero-slot refused plan (the old `Math.Max(1, slotsByKv)` defect
     is fixed and regression-tested). Cross-device VRAM aggregation removed
     (best single admitted Blackwell device, centralized topology).
   - `BasaltAdmissionController`: live `Snapshot()` (active vs queued agents
     distinct from slots), and `ResizeAsync` drain semantics — grants pause,
     active leases finish naturally, queued work is preserved across the swap,
     cancellation restores the current plan. Interactive reserve/FIFO fairness
     unchanged. Shared model residency with private per-agent state is the
     existing Basalt worker/session design (phase 1); slot changes do not
     destroy conversations.
   - Python mirror `eng/dulche/service/agent_concurrency.py` with identical
     semantics and profile-settings keys; `controller.edit_profile` validates
     those keys on save (400 with actionable message), so persistence through
     the existing profile service is enforced on both stacks.
   - CUI (existing Dulche Performance → Current profile surface only):
     agent-concurrency mode/maximum/minimum-workers/minimum-context/
     context-per-worker/requests-per-endpoint fields in `Dulche.cui`, panel
     mounts, profile-draft persistence (requested draft kept separate from the
     saved baseline status line), enablement gating, and save-time validation
     writing the canonical settings keys. Empty fields preserve the legacy
     single-worker profile.

3. **Collaborative intelligence**
   - `CollaborativeConversation` in `Dulche.Runtime.Agents`: one shared durable
     conversation with stable participant identities (independent of model
     slot/session), distinct instructions/memory scope/role/tool permissions,
     immutable coordinator-stamped authorship, directed delivery (user→agent,
     agent→agent only when the sender is authorised to message agents),
     parallel event-driven dispatch through a caller executor, relevance
     decline (no fabricated replies), bounded rounds + repeated-content
     no-progress stop, per-participant cancellation that preserves siblings,
     tool-permission intersection (never widening), private notes that never
     enter another participant's context, automatic vs designated-leader
     coordination with leader-only assignment enforcement, assignment records
     referencing canonical task IDs, and snapshot/restore preserving roster,
     messages, assignments and private scopes.
   - `Show Assistant-Assistant Chat` projection with exactly All/Relevant/None:
     presentation only; user-directed attributed messages, assignments,
     approvals/safety events remain visible per mode and the full audit log is
     retained in `Messages` in every mode.
   - Scope boundary (honest): this coordinator is the canonical routing/policy
     layer. Follow-up (same branch): `CollaborativeConversation` moved to
     `Haven.Application` (its canonical owner layer — Dulche.Runtime references
     Haven.Application, not the reverse) and wired into `ChatSessionService`
     via `SendCollaborativeAsync` (`Chat/ChatSessionService.Collaborative.cs`):
     directed/broadcast turns execute through the SAME ollama client and
     conversation repository as ordinary chat, each participant's request built
     only from its eligible context + own private notes, every committed
     message persisted in order with participant attribution metadata
     (`authorParticipantId`, kind, directed set, relevance, sequence).
     Integration tests in `Haven.Core.Tests` (`ChatSessionToolLoopTests.Collaborative`)
     prove directed-only delivery, broadcast attribution and private-note
     isolation through the real service. The Spaces surface now consumes this
     API (controller -> backend admission -> executor -> service, page
     "Send to team" dispatch, roster factory seam — see Implemented item 3
     follow-ups). Follow-ups since shipped: persistent Teams roster store +
     editing UI, and tool execution inside collaborative turns (canonical
     availability plan intersected per participant, same runtimes/safety/
     approvals/checkpoints as ordinary chat — see follow-up below). Still
     future work: procedure-graph supervisor wiring onto assignments, and
     Spaces composition passing workspace/capability tool context (today it
     forwards the conversation grant only, so offered tools stay empty and
     turns remain text there). No competing state owner was introduced.

## Verification (CPU-only, this worktree, guarded serial SDK)

Exact pattern: `flock ~/.local/state/9to1-sdk.lock python3 -B
eng/development/guarded_lowmem_build.py --floor-mib 1100 --log <log> -- ~/.dotnet/dotnet test …`

- Filtered `Dulche.Runtime.Tests` (Basalt | InferenceEngine | InferenceCalibration
  | Collaborative | SpeedOptimisation): **91 passed, 0 failed**.
- Full `Dulche.Runtime.Tests`: **233 passed, 4 failed** — the same four
  pre-existing environment-gated Thunder acceptance failures (`DULCHE_THUNDER_ACCEPTANCE_*`
  unset, failing before product code), unchanged from baseline.
- `Haven.Desktop` build (net10.0): **succeeded** after initialising the
  previously uninitialised `framework/CUI/vendor/Avalonia/external/XamlX` +
  `Avalonia.DBus` submodules (environment gap, not a code change).
- `Haven.Desktop.Tests` filtered `HomeDulche`: **70 passed, 0 failed** (46s) —
  panel construction, drafts and profile flows still work with the new fields.
- Python: `test_agent_concurrency` **6/6 pass**; `controller.py` +
  `agent_concurrency.py` compile and import cleanly.

Covered behaviour includes: Basalt preferred when compatible/verified and
never when incompatible; manual Basalt without substitution; impossible-floor
refusal (no shrink, no device summing); requests-per-endpoint limiting factor;
admission drain/resize preserving queued work; same-model multi-participant
attribution with declines; directed-only delivery; private-note isolation;
no-progress stop; All/Relevant/None visibility with audit retention; leader
assignment authority; snapshot/restore identity stability; scoped cancellation
with tool intersection; Optimise Speeds selection/rejection/rollback.

## Gaps / NOT VERIFIED (do not claim complete)

- **Live GPU qualification**: no Basalt build/pack was executed; sm_120 build,
  pack load, tool probe on a real model, thermals/memory, and Strata-vs-Basalt
  comparable benchmarks (1/2/4/8 concurrency, 8K/32K/64K) remain the deferred
  approved-checkpoint plan from the phase-1 handoff.
- **Production Basalt pack/server producers**: composition still fail-closed
  requires genuine `IOriginalBasaltModelSource`/`IOriginalBasaltWorkerSource`
  owners, which do not exist in the host yet; until composed, Basalt cannot be
  selected in the live managed service (intended). Recorded as an explicit
  PHASE-2 BLOCKER code follow-up in `ManagedDulcheInferenceComposition`
  (exact unblock steps: pinned donor build + digest/registrations, a
  `BasaltNativeArtifactSource` mirroring Strata's verified-installation
  pattern, DI registration of both owners + enabled profile). Deliberately
  not faked with a filesystem-scanning source, which would treat paths as
  permission.
- **Python service admission**: follow-up consumed the planner in the live path:
  `Controller._agent_concurrency_plan` derives confirmed slots at load time from
  the persisted profile policy (merged effective settings), the service's last
  polled GPU observations for the model's devices, and the profile's measured
  KV/weight/headroom inputs; `change()` refuses policy-bearing loads with
  Fault(422) before any transition starts when admission is refused, stores
  `agent_concurrency_confirmed` on the model prefs, and `capacity()` (the
  scheduler dispatch check in jobs.py) returns min(legacy, confirmed) — 0
  fails closed. Legacy profiles without policy keys are untouched. Remaining:
  Basalt has no engine spec in the Python service, and device observations are
  the poll cache (≤ poll interval old), not a fresh probe at load.
- **Collaborative UI/persistence**: the Spaces surface now calls the
  collaborative path (see above: toolbar "Send to team" -> page dispatch ->
  controller -> backend admission -> executor -> `SendCollaborativeAsync`).
  Remaining: none outstanding in this area. (Persistent
  store, production factory wiring, roster editing UI, in-turn tool
  execution, single-assignment supervision and multi-step procedure
  sequencing shipped — see follow-ups below; leader absence degrades to
  automatic coordination.)
  Atlas V7.7.2 was
  not available to design against.
- **Profile apply/preview/recovery (s4.C.b.i.4–6, s4.C.b.i.12 full flow)**:
  the CUI fields persist requested values through the existing profile save;
  the read-only preview (`Preview agent concurrency` ->
  `GET .../agent-preview` -> `preview_agent_concurrency`, requested vs
  confirmed, never loads or saves) and the per-session apply flow now shipped
  (below) cover preview + apply + retry/restore with confirmed-allocation
  readback (`agent_apply_status`), including the drain transaction for
  reloads shipped below: switching a loaded model with active sessions marks
  it draining (`capacity()` = 0, queued work preserved), waits for sessions
  to finish naturally up to `drain_timeout_seconds`, then swaps; drained
  sessions are recorded under the previous allocation and a timeout refuses
  with the previous allocation retained. In-place re-apply on the
  already-active profile still updates the confirmed allocation directly.

## Next steps (approved checkpoint)

1. Build pinned Basalt donor (v0.7.2, `c696074a`) for sm_120; verify `/props`
   version, one-message smoke, tool probe, cancellation.
2. Produce genuine Basalt pack/server artifact owners (mirroring Strata's
   verified-installation pattern) and compose them; only then does automatic
   Basalt preference activate in the live managed runtime.
3. Run `eng/dulche/basalt-benchmark` Strata-vs-Basalt comparisons; promote via
   measured calibration profiles only, with rollback.
4. Surface whole-procedure execution in Spaces/UI. (Model Hub per-session
   application state, the persistent Teams store and its roster editing UI,
   in-turn tool execution, single-assignment supervision and multi-step
   procedure sequencing shipped — see follow-ups below.)


## Follow-up verification (wiring pass)

- `Haven.Core.Tests` filtered `Collaborative`: **2 passed** (directed turn
  reaches only the named participant and persists attribution; broadcast keeps
  private notes inside the owner's request only).
- `Haven.Core.Tests` filtered `ChatSessionToolLoopTests`: **26 passed**
  (no regression in the ordinary chat path).
- `Dulche.Runtime.Tests` filtered (Basalt | InferenceEngine | InferenceCalibration
  | Collaborative | SpeedOptimisation): **91 passed, 0 failed** after the
  coordinator move to `Haven.Application`.


## Follow-up verification (Python live admission)

- `test_agent_concurrency_admission` (real Controller + fake engine): **3 passed**
  — impossible floor (minimum 4 workers, budget admits 3 at the guaranteed
  context) refuses load with 422 before any transition and never shrinks
  context; missing measured KV cost refuses policy-bearing loads; feasible
  profile confirms 3 slots (requests-per-endpoint limiting) consumed by
  `capacity()`, and switching to a legacy profile clears the confirmed plan.
- `test_agent_concurrency`: **6 passed**. Existing `test_controller_transition_admission`
  + `test_inference_management`: **41 passed**, no regressions.

## Follow-up verification (Spaces collaborative surface + preview)

- `HavenOS.Spaces.Tests` filtered `Collaborative`: **26 passed** — controller
  directed turn forwards the trimmed draft/model/direction and refreshes
  attributed messages; foreign-conversation turn refused before the backend
  with draft retained; backend admission refuses mismatched conversation,
  stale branch and safety lock (`chat.collaborative-send`) before the executor.
- `Haven.Desktop` build (net10.0): **succeeded** with page dispatch, executor
  and preview wiring.
- `Haven.Desktop.Tests` filtered `HomeDulche`: **70 passed** (panel/drafts/
  preview button construction intact).
- Python `test_agent_concurrency` + `test_agent_concurrency_admission`:
  **12 passed** — including preview requested-vs-confirmed, impossible-floor
  refusal reported without loading, and legacy-profile preview.

## Follow-up verification (roster factory)

- `ChatSpaceCollaborativeRoster` mapping tests (`Haven.Desktop.Tests` filtered
  `ChatSpaceCollaborativeRoster`): **4 passed** — enabled/non-archived
  Assistants only (Specialists/disabled/archived excluded), stable
  `namespace:definition` participant ids, per-assistant private memory scopes,
  instruction fallback (instructions -> purpose -> description), async factory
  resolving through the canonical bridge at send time, empty eligible set -> null.
- `ChatSpacePageAcceptanceTests` (4 tests) fail in this worktree with
  `CUIR053 Invalid CUI CellGap` **both with and without** the new
  "Send to team" button (verified by temporary removal) — pre-existing scene
  load failure unrelated to phase-2 wiring; recorded here, not hidden.

## Follow-up verification (bridge exposure + page test)

- `Haven.Desktop.Tests` filtered `ChatSpaceCollaborativeRoster|Send_to_team|ChatSpacePageAcceptance`:
  **6 passed, 3 failed**. Passed includes the new page-level test
  `Send_to_team_builds_roster_from_canonical_catalogue_and_reaches_controller`
  (rendered "Send to team" button -> roster factory over a fake canonical
  bridge -> `ChatSpaceController.SendCollaborativeAsync` -> attributed
  messages in state) and the roster mapper tests (4). The 3 failures are
  pre-existing `ChatSpacePageAcceptanceTests` scene issues now unmasked by
  the CellGap fix below (composer-input automation id not found; styled
  `Name` set on reactivation) — they failed before phase-2 wiring with
  CUIR053 and still fail for unrelated framework reasons; not hidden.
- Framework fix: `CuiLayoutProperties` CellGap now handles native
  `WrapPanel` (`ItemSpacing`/`LineSpacing`), and the single-child
  `composer-mount` container no longer authors a meaningless `CellGap`
  that was applied to the mounted composer view. This unblocks Chat Space
  scene load (previously CUIR053 for every page test).

## Follow-up verification (GPU checkpoint readiness package)

- `eng/dulche/basalt-benchmark/check_provenance.py` against this tree: **exit 0**
  — gitlink/submodule at pinned `c696074a` / tag `v0.7.2`, donor tree clean,
  MIT + THIRD_PARTY_LICENSES present, donor `models.json` and the C#
  `BasaltDonorCatalog`/`BasaltDonorPin` mirror agree on all 12 models.
- Benchmark receipt validation: `validate_receipt`/`validate_comparable` in
  `basalt_benchmark.py`; `--compare` now refuses invalid or incomparable
  receipts (exit 2, no ranking) instead of printing a side-by-side.
  `test_provenance` + `test_basalt_benchmark`: **17 passed**.
- Fake-producer composition gates (`BasaltCompositionTests`, Dulche.Runtime.Tests):
  **4 passed** — partial Basalt composition (either source alone, sources
  without profile, profile alone) is a configuration error; disabled or
  wrongly-pinned profiles never register; complete fake composition retains
  the exact owners. (`Haven.Infrastructure.Tests` currently does not compile
  in this worktree due to a pre-existing `StudyTopicRepositoryTests`
  `TestContext` break, unrelated to this change — tests live in
  Dulche.Runtime.Tests which references the same assemblies.)
- Runbook: `eng/dulche/basalt-benchmark/QUALIFICATION.md` — pinned build
  commands from the donor docs, per-pack licence gate, attestation records,
  checkpoint benchmark/promotion rules. **No donor build, pack download or
  sm_120 execution was performed; GPU qualification remains DEFERRED to an
  approved checkpoint.**

## Follow-up verification (Model Hub per-session apply flow)

- Python service (`controller.py`, daemon routes): `apply_agent_concurrency`
  derives the confirmed plan exactly as a load would and records a durable,
  bounded (last 20) attempt per model — requested plan, confirmed allocation,
  previous allocation, and a per-session outcome (`confirmed` /
  `refused_retained`) for every active run on the model. A refused plan
  (impossible floor included) changes nothing: sessions and the stored
  confirmed allocation keep the previous values. `retry_agent_apply`
  re-derives under current observations (idempotent on the latest succeeded
  attempt, `retry_of` linking otherwise); `restore_agent_apply` re-applies
  the previous profile as a recorded `restored` attempt (toggle-capable);
  `agent_apply_status` reads back attempts + confirmed + capacity. Routes:
  `POST …/profiles/{pid}/agent-apply`, `GET …/agent-apply(-status)`,
  `POST …/agent-apply-retry`, `POST …/agent-apply-restore` (mutations 503
  while draining).
- CUI (existing Dulche Performance → Current profile surface): Apply / Retry /
  Restore buttons + `agent-apply-status` text; retry posts the last attempt
  id the panel recorded; enablement follows the loaded-profiles gating;
  `DescribeAgentApply` formats requested-vs-confirmed plus per-session
  outcomes including retained allocations.
- Tests: `test_agent_concurrency_admission` **12/12** (6 new: feasible apply
  confirms sessions+prefs+status and idempotent retry; impossible-floor apply
  refused with previous allocation retained; retry refused-again then succeeds
  after resources improve with `retry_of`; restore returns to the previous
  profile clearing the confirmed plan; legacy apply clears confirmed; bounded
  attempts and 404s). Adjacent `test_agent_concurrency` +
  `test_controller_transition_admission` + `test_inference_management`:
  **47/47**. `Haven.Desktop.Tests` filtered `HomeDulche`: **71/71** (new panel
  test drives Apply → Retry with tracked attempt id → Restore through the
  real buttons against the handled routes).
- Fixture race fixed in passing: the admission fixture's `resources()` now
  serves the GPU observation `observe_gpu` installs, so the controller
  monitor's poll cannot overwrite it mid-test (pre-existing race, exposed by
  re-deriving plans after a load).

## Follow-up verification (persistent Assistant Teams roster store)

- Domain + contract (`Haven.Application/Chat/AssistantTeam.cs`): `AssistantTeam`
  (stable `namespace:definition` participant references, optional conversation
  binding, coordination mode + designated leader, Assistant–Assistant
  visibility, maximum rounds, store-assigned revision/timestamps) with
  validated `Create`/`Validate`; `IAssistantTeamStore` with list/get/
  find-by-conversation/save/delete and a single-binding-per-conversation rule.
- Store (`Haven.Infrastructure/Persistence/FileSystem/AssistantTeamStore.cs`,
  registered in `AddHavenInfrastructure`): atomic temp-file writes under
  `IAppPaths.DataDirectory/assistant-teams.json`, re-reads under a gate on
  every operation, revision increments with creation instant preserved, and
  corrupt JSON quarantined (`…corrupt.<ts>.json`) with an explicit error
  instead of a silent empty roster.
- Production wiring: `ChatSpaceCollaborativeRoster.Build(…, team)` resolves
  eligible team members in team order (designated leader ineligible →
  automatic; no eligible member → null, never widened) and
  `Factory(bridge, teamStore)` resolves the bound team at send time;
  `MainView.Spaces.OpenChatSpacePageAsync` now resolves `IAssistantTeamStore`
  from composition and passes the store-backed factory, falling back to the
  catalogue-wide factory when no store/binding exists. The existing
  catalogue-only `Build`/`Factory(bridge)` are unchanged.
- Tests (`AssistantTeamStoreTests`, `Haven.Desktop.Tests`): **5 new passed** —
  save→reopen identical team (revision, binding, leader, visibility, rounds),
  second binding to same conversation refused + invalid teams refused +
  delete persists, corrupt file quarantined/reported, store-backed factory
  uses bound team and degrades missing leader to automatic (unbound
  conversation falls back to catalogue), and `AddHavenInfrastructure`
  resolves the store over `IAppPaths` with disk persistence. Combined with
  existing roster tests: **9/9**; page Send-to-team regression **1/1**;
  `Haven.Core.Tests` collaborative/chat-loop **26/26**.

## Follow-up verification (Teams roster editing UI)

- `AssistantTeamsPanel` (`Views/Pages/Chat/AssistantTeamsPanel.cs` +
  `AssistantTeams.cui`, embedded as `Haven.Desktop.Chat.AssistantTeams.cui`):
  CUI editor over `IAssistantTeamStore` — saved-team selector, refresh/new/
  delete, name, per-line participant identities with the eligible catalogue
  shown from the canonical bridge, leader, coordination mode, visibility,
  maximum rounds, conversation binding (Guid field + "Bind to this
  conversation"), save with in-place validation/binding-conflict reporting
  (nothing partial is written). Mounted into the Chat Space sidebar via the
  authored `team-editor-mount` slot; `ChatSpacePage` accepts an optional
  panel (disposed with the page) and `MainView.Spaces` constructs it from
  the same composed store the roster factory resolves, so edited teams are
  exactly what "Send to team" uses. Known bound: the panel's bound
  conversation is the page's initial conversation (`SetConversationId`);
  the Guid field remains editable for any other conversation.
- Tests (`AssistantTeamsPanelTests`, Avalonia): **2 new passed** — full
  create→bind→edit→delete cycle through the rendered controls with reopen
  through a fresh real store instance proving revision/timestamp/binding
  persistence; invalid leader and duplicate conversation binding reported
  in place with nothing written. Combined team suites **11/11**.
  `ChatSpacePageAcceptance` unchanged: same 3 pre-existing failures
  (composer automation id / styled `Name` on reactivation), Send-to-team
  page test still passes with the unbound mount slot present.

## Follow-up verification (tool execution inside collaborative turns)

- `ChatSessionService.SendCollaborativeAsync` now accepts optional tool
  context (workspace root, selected capabilities, file/command/browser
  permissions). When supplied, offered definitions come from the canonical
  `ToolAvailabilityPlan` (same planner/permissions as ordinary chat,
  restricted to the model) intersected per participant with
  `EffectiveToolPermissions` (participant ∩ conversation grant); a
  participant offered nothing keeps the plain text turn, so existing
  grant-only callers are unchanged. Calls execute through the same
  canonical runtimes (workspace/computer/browser/automation/MCP/calendar/
  plugin) behind `safety.EnsureMayActAsync("chat.collaborative-tool.…")`,
  conversation approval policy where composed, and workspace checkpoints
  before file mutations; calls outside the offered set are refused before
  dispatch. Per-participant calls are bounded by the generation action
  limit (default 24, clamped 1–100) on top of the coordinator's round
  bound. Executed activities persist as `toolActivities` in the attributed
  reply metadata alongside participant attribution. Honest boundary:
  collaborative tools run as ordinary conversation tools — no canonical
  agentic-task custody is fabricated for a turn, and the Spaces executor
  does not yet pass workspace/capability context (grant only), so Spaces
  turns stay text until that composition supplies it. Procedure-graph
  supervisor wiring onto assignments remains future work.
- Tests (`ChatSessionToolLoopTests.Collaborative`, real service + fake
  ollama + real workspace runtime): **5/5** — existing text turns unchanged
  (2), plus permitted participant executes `write_file` for real
  (file written under the workspace root, offered set recorded, activity
  `Wrote a file` succeeded in attributed metadata; unpermitted participant
  gets text only), participant without permission gets no offered tools
  and no execution/file, and an always-calling model stops at the action
  limit of 2 with both activities attributed. Full tool-loop suite
  **29/29**; Desktop Send-to-team regression **1/1**.

- Spaces composition now forwards tool context: the collaborative request
  carries the conversation tool grant (union of roster permissions; the
  coordinator still intersects per participant), workspace root (null on
  this surface today, as ordinary sends) and thread action mode; the
  Desktop executor resolves capabilities exactly as ordinary sends and
  passes grant/workspace/capabilities/preference permissions into both
  `SendCollaborativeAsync` and `ExecuteAssignmentAsync`. The Chat Space
  toolbar gained "Run next assignment" (`chat.execute-assignment` ->
  controller `ExecuteNextAssignmentAsync`: oldest waiting assignment, same
  gates/queue as a collaborative send, status + refresh from canonical
  state); backend/executor assignment methods follow the same two-phase
  admission as collaborative sends and refuse explicitly by default.
- Tests: Spaces controller **8/8** (oldest-assignment forwarding with grant
  union + completion refresh; no waiting assignment → null without backend
  call); backend acceptance assignment admission (fresh records/model,
  `chat.collaborative-assignment` ×2, grant forwarded); Desktop executor
  integration **2/2** (real service + workspace runtime through
  `HavenChatSpaceTurnExecutor`: assignment and collaborative send both
  execute `write_file` with attributed metadata). Page acceptance unchanged
  (same 3 pre-existing failures; Send-to-team still passes).


## Follow-up verification (procedure supervisor over collaborative assignments)

- Coordinator (`CollaborativeConversation`): assignments now carry supervisor
  records (`CollaborativeAssignmentRecord`: Assigned → Running → Completed /
  Declined). `BeginAssignmentExecution` is idempotent from Running and
  refuses Completed; `CompleteAssignmentExecution` requires Running plus the
  assignee's own task reply message as evidence (completion cannot be forged
  by supervisor or another participant); `DeclineAssignmentExecution` records
  the reason and may be retried by beginning again. `AppendAssignmentReply`
  stamps the reply as a `TaskResult` directed back to the assigner;
  `AssignmentRequest` builds the run request from the latest assignment
  message with the usual eligibility/intersection rules. Snapshot/restore
  preserves assignment state, deriving Completed from an existing TaskResult
  evidence message. (A message-id/sequence collision found by the new tests
  in the AssignTask restructure was fixed: `NextId()` must be evaluated
  before `++_sequence`.)
- Service (`ChatSessionService.ExecuteAssignmentAsync`): safety-gates,
  begins the assignment, executes it through the same extracted participant
  executor as collaborative turns (eligible context incl. the assignment,
  private notes confined, per-participant tool intersection, bounded tool
  loop), appends + persists the reply attributed with task/tool metadata,
  then completes only with that reply id as evidence; an empty reply records
  a decline and persists nothing. The turn path was refactored onto the same
  executor/tool-context/persist helpers with no behaviour change.
- Tests: coordinator lifecycle **10/10** (`Dulche.Runtime.Tests`, incl.
  evidence-bound completion, forged-completion refusal, decline/retry,
  snapshot restore); service supervisor **3 new** in
  `ChatSessionToolLoopTests` (tool execution completes with attributed
  evidence + re-execution refused; decline persists nothing; unknown
  assignment refused). Combined collaborative+supervisor **8/8**; full
  tool-loop suite **32/32**. Remaining: multi-step graph sequencing over
  assignments and a Spaces/UI caller for `ExecuteAssignmentAsync`.

## Follow-up verification (drain transaction for profile reloads)

- Python apply flow (`controller.apply_agent_concurrency`, daemon
  `drain_timeout_seconds` body field): prepare → drain → commit under a
  dedicated apply lock. Switching a loaded model with active sessions sets
  `agent_draining` (capacity() returns 0 — no new dispatch, queued work
  preserved), polls without holding the state lock until sessions finish
  naturally or the timeout (default 30s, validated 0–120) expires, then
  commits through the existing load/switch transition. Drained sessions are
  recorded `drained` under the previous allocation; timeout refuses with
  `limiting_factor=drain-timeout`, marker cleared and previous allocation/
  profile retained (rollback is simply never committing). Expired markers
  (apply died mid-drain) stop blocking admission after timeout + 60s.
  Attempts carry a `drain` block (required/drained/timeout/waited), and
  `agent_apply_status` exposes the live marker.
- Tests (`test_agent_concurrency_admission`, real Controller): **14/14** —
  mid-drain admission blocked at the previous allocation/profile, swap only
  after the last session finishes (sessions recorded drained, new plan
  confirmed), drain timeout refuses with previous allocation retained and
  marker cleared, invalid timeout 400; retry/restore/legacy switch paths
  updated to drain semantics. Adjacent suites **47/47**.

## Follow-up verification (multi-step procedure-graph sequencing)

- Graph types (`CollaborativeConversation.cs`): `CollaborativeProcedureGraph`
  / `CollaborativeProcedureStep` with structural validation (non-empty,
  distinct step ids, known dependencies, acyclic — stable topological order);
  assignment state gained `Blocked` with `BlockAssignmentExecution`
  (Assigned-only; Completed is terminal and cannot be blocked or completed
  from Blocked without a begun execution).
- Sequencer (`ChatSessionService.ExecuteProcedureAsync`): preflights that
  every step's assignment exists before anything executes, then runs steps
  in dependency order through the existing single-assignment supervisor —
  each step completes only on its assignee's attributed reply evidence
  (tool activities included where applicable). The first non-completed step
  stops the sequence and every not-yet-executed step is recorded Blocked
  with the stopping step as its reason. Outcome reports per-step states,
  reply ids, activities, stopped-at step and reason.
- Tests: coordinator **12/12** (diamond topo order, duplicate/unknown/
  cyclic/empty graph refusal, blocked lifecycle); service sequencing
  **3 new** (s1 tool write → s2 text → s3 verify all Completed with
  per-step evidence and persisted attributed replies; declined middle step
  blocks downstream with only the completed step persisted; missing
  assignment preflight executes nothing). Combined
  collaborative+supervisor **11/11**; full tool-loop suite **35/35**.
  Remaining: a Spaces/UI caller for whole-procedure execution.

## Follow-up verification (Spaces/UI caller for whole-procedure execution)

- Chain: `IChatSpaceBackend.ExecuteProcedureAsync` / `IChatSpaceTurnExecutor.ExecuteProcedureAsync`
  (explicit-refusal defaults) -> `HavenChatSpaceBackend` two-phase admission
  (membership/branch/safety `chat.collaborative-procedure`/eligible model/policy rechecked
  after awaits) -> `HavenChatSpaceTurnExecutor` forwarding grant/workspace/root/resolved
  capabilities/preference permissions -> `ChatSessionService.ExecuteProcedureAsync`.
  Controller `ExecuteProcedureAsync` applies the same gates/turn queue as collaborative
  sends, and `ExecuteWaitingProcedureAsync` builds a linear procedure from all waiting
  assignments (oldest first, each step depending on the previous; explicit no-op status
  when none wait). Chat Space toolbar gained **Run procedure**
  (`chat.execute-procedure`) with bindings availability (conversation open, not
  safety-locked, not sending; no draft required).
- Tests: Spaces controller/backend **12/12** collaborative+assignment+procedure (linear
  graph built from waiting assignments with grant union forwarded and completion refresh,
  explicit graph forwarded verbatim with stopped status, no-waiting explicit no-op,
  backend fresh-record admission with `chat.collaborative-procedure` x2); Desktop
  executor integration **3/3** (procedure through the real service: s1 workspace tool
  write completed with evidence, s2 text step completed, both replies persisted
  attributed). Page acceptance unchanged (same 3 pre-existing failures).

## Follow-up verification (relevance classification heuristics)

- `CollaborativeRelevanceClassifier` (pure, deterministic, CPU-only) assesses
  participant/trigger relevance with ordered explainable rules — assignment,
  directed, mention (id or display name), user broadcast, then topical token
  overlap against role/name/instructions/responsibility (stopword-filtered);
  anything else is irrelevant with score 0. Coordinator dispatch applies it to
  agent-authored @all broadcasts only (user broadcasts, directed messages and
  assignments are never gated): non-matching participants are not dispatched
  at all, which also saves the model call. The chat bridge applies the same
  classifier before any model/tool execution (irrelevant triggers decline
  without a call) and stamps passing replies `Relevant` for the
  Assistant–Assistant visibility projection (previously always false).
- Tests: coordinator **14/14** (rule-by-rule classifier table incl. topical
  overlap scoring and stopword-only misses; round-2 agent broadcast dispatches
  only the topical match); full tool-loop **35/35** (broadcast replies now
  persist `"relevant":true`); Spaces collaborative+procedure **12/12**
  unchanged.
