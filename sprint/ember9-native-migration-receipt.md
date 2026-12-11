# Ember 9 native migration receipt — SDK lane 4 (2026-12-11)

Owner order: native SDK scheduler + authorised direct Ember/OpenCode Go provider.
Worktree: `~/Documents/GitHub/9to1-worktrees/native-sdk3-cloud-gateway-20261211`
branch `private/native-sdk3-cloud-gateway-20261211`, base `1601c2eb3`.
Specification V8 (`docs/specification/owner-references/2026-12-10-v8/README.md`,
Spec SHA-256 `3f56f8c5…a6d3`) and root `AGENTS.md` applied. Dedicated lane 4 used for
every build/test (`run-sdk-lane.sh 4`, ≥24 GiB admission, 8 GiB guard); never queued
behind the legacy global lock. Pinned `XamlX`/`Avalonia.DBus` submodules initialised.

## Preserved worker progress (no stomping)

Ember8 commits cherry-picked cleanly onto this branch (their worktree untouched):
`c795b963d` length-truncated reply retry, `92ba5790b` 600s/1200s SDK-lock wait bounds.
The scheduler keeps those bounds; deferral replaces serial-lock starvation.

## 1. Native SDK scheduler (implemented + tested)

Canonical broker shared by the native agent host and shell lanes:

- C#: `9to1 Workspace/Dev/Autonomous/DeveloperSdkLaneScheduler.cs`, integrated into
  `DeveloperGuardedCommandRunner.VerifyAsync` (real build runner; `NativeAgent.Host`
  includes `Autonomous/*.cs` and builds clean). Options on
  `DeveloperAutonomousMissionOptions` (`SdkLaneMaxSlots`, `SdkLanePriority`,
  `SdkLaneStateDirectory`, `SdkLaneGuardMiB`, `SdkLaneReservePerSlotMiB`).
- Python: `eng/development/sdk_lane_broker.py` (`run`/`status`), same on-disk protocol.
- Protocol in `~/.local/state/9to1-sdk-lanes/` (override `NINETOONE_SDK_LANE_STATE_DIR`):
  short broker flock serialises admission only; `lane-<n>.lock` slot flocks (n=1..8) and
  `tree-<sha256>.lock` per-worktree flocks are held close-on-exec for the operation only;
  `tickets/*.json` carry `{id, tree_key, tree_root, pid, priority, enqueued_unix_ms,
  slot, detail}` and are pruned when the holder pid dies.
- Bounds: max 8 concurrent lanes, one admitted operation per worktree, live
  MemAvailable ≥ guard (default 8192 MiB) + reserve (default 4096 MiB) × (active+1).
- Fairness: effective priority = base + aging (+1/60s, cap +3); FIFO within band;
  `Priority` (owner lane 4) jumps the queue. Blocked tickets are skipped with a recorded
  reason, never silently dropped.
- Transition: legacy global lock is honoured only when its holder's cwd is inside the
  requester's tree (drain/migrate); it is never unlinked or taken globally. Custom
  `SdkLockPath` keeps legacy per-file semantics exactly (existing reliability tests pass
  unmodified, including invalid-parent IOException).
- Deferral ≠ failure: timeout/cancellation removes the ticket and returns the existing
  transient 124 receipt with `[SDK SCHEDULER] Deferred: …`; mission engine records
  “Verification DEFERRED” and treats it as transient/retryable. No process starts
  without admission.

Evidence (lane 4): `DeveloperSdkLaneSchedulerTests` + guarded-runner reliability =
**14/14 passed**; mission reliability + failed-verification cache = **45/45 passed**;
`NativeAgent.Host` build succeeded. Broker cross-process check: same-tree second run
deferred with exit 75, different-tree run admitted concurrently (lane 2), state empty
after release. Dashboard visibility: `sdk_lane_broker.py status` emits JSON of
admitted/waiting tickets, slots and measured MemAvailable for worker9.

## 2. Direct OpenCode Go provider (implemented + tested; live key pending)

- `9to1 Workspace/shared/src/Haven.Infrastructure/Providers/OpenCodeGoModelProvider.cs`
  (`opencode-go`, OpenAI-compatible, `IsLocal=false`), registered in DI and wrapped by
  the canonical Dulche `ManagedProviderDulcheAdapter`. Setup: `docs/development/opencode-go-provider.md`.
- Authorised route only: `https://opencode.ai/zen/go/v1/` (official; `/inference/go/v1/`
  also accepted). Pay-per-use Zen base is refused — no paid fallback, no spoofing.
  Free-route models (incl. `muse-ember-1.1-free`) only as entitled by the key.
- Credentials only via canonical `IProviderSecretStore` (`opencode-go`/`api-key`).
  No environment/client-DB extraction (verified: none read). No key → health reports
  the precise `SetupBlockerMessage`, models list empty, zero network calls.
- Real cancellation (caller token), provider-confirmed usage capture into
  `ProviderUsageCaptureBuffer`, honest cloud status (no fake GPU/residency), and the
  relay-required stable `x-opencode-session` header (`OpenCodeGoSessionHeaderHandler`).

Evidence (lane 4): `OpenCodeGoModelProviderTests` + OpenAI error paths = **9/9 passed**
(no-key blocker, paid-Zen refusal, Go endpoint + bearer + usage, models, cancellation,
session header). Harmless live probes (no key material used): `GET /zen/go/v1/models`
→ 200 with 37 models incl. `muse-ember-1.1-free`; unauthenticated chat → 401
`authentication_error`; without session header → 400 `MissingSessionID`.

**Precise blocker:** no authorised OpenCode Go key is configured on this workstation
(`OPENCODE_API_KEY` unset; no `opencode-go` secret in the canonical store). Live
completion and the disposable native cloud mission are therefore **NOT VERIFIED /
deferred**, and no Ember session migration was attempted (transfer remains
one-at-a-time after the route is proven, per owner order). To unblock: subscribe at
https://opencode.ai/auth, store the key via
`IProviderSecretStore.SetAsync("opencode-go", "api-key", key)`, enable the provider —
steps in `docs/development/opencode-go-provider.md`.

## Owner bridge addendum (1348, same day)

Live broker patch (`~/.local/state/9to1-sdk-lanes/broker-live/sdk_lane_broker.py`)
reviewed and integrated into `eng/development/sdk_lane_broker.py`. Remaining diff vs
live is formatting/comments only; semantics identical. Live fixes integrated:

1. Memory unavailable fails **closed** (defer), never admits unmeasured.
2. Transitional slot holders counted: admission probes real `lane-<n>.lock` flocks
   (shell lanes hold slots without tickets) and a held legacy lock counts one active
   lane — parity with C# `0a345ef32` (CroakyJake12, preserved above).
3. Other waiting tickets reserved in memory only; owners publish their own flocked
   admission (fixes stranded admission loop).

All Ember 9 builds from this point routed through the live broker
(`--priority 1 --timeout 5 --child-timeout 900 --floor-mib 8192`), no nested legacy
flock/guarded wrapper. Evidence: Dev scheduler+runner tests **16/16** (incl. new
`ShellBrokerAndNativeSchedulerExcludeSameTree`: shell-held tree defers native, other
tree admits; native-held tree makes shell broker exit 75), Python broker tests **4/4**
(`eng/development/tests/test_sdk_lane_broker.py`: fail-closed memory, transitional
holder counted, in-memory reservation, cross-process same-tree 75), `NativeAgent.Host`
build succeeded, Dev app-surface tests **8/8** — all via the live broker.
Scheduler deployment and the four Qwen mission histories untouched; OpenCode inference
unchanged (no key setup attempted, per owner decision). No public release.

## Deferred / not verified

- Live entitled completion + disposable native cloud mission (needs key above).
- Per-model capability inference from live `/models` metadata (base inference retained).
- Responses-native and Anthropic-messages-native Go models rely on the Zen console
  translation to chat completions (official docs); native-protocol variants not built.
- Legacy global-lock retirement: protocol ready; retire only after holders drain/migrate.
- Qwen continuity remains Ember8's lane (`c795b963d` preserved here); no duplicate work.
- Original worktrees, uncommitted changes and logs elsewhere untouched; nothing published.
