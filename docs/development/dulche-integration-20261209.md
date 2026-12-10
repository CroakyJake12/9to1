# Dulche integration — managed Basalt path, Phase-2 merge, dual-endpoint prep (2026-12-09)

Branch: `private/dulche-basalt-qualification-20261209`, starting point
`f1d7217bb`. Isolated candidate qualification branch: **no push, no merge to
main, no deployment, no live default change, no sudo.** The live
`dulche-backend.service` and desktop workload were not reconfigured; all GPU
exercise ran through an isolated daemon instance (separate state/socket,
same canonical service code) with harness custody preflight before every
load, and the GPU returned to desktop-only afterwards (no leaked processes).

Evidence root: `~/.local/state/9to1-basalt-qualification-20261209/managed-exercise-20261209/`
(`receipt-exercise.json`, `receipt-measure.json`, `receipt-measure2.json`,
`receipt-measure3.json`, `benchmark-managed-corrected.json`, daemon logs).

## Hard floor preserved

Every tested/proposed configuration guarantees **≥65,536 tokens per worker**.
Qualified RTX settings intact: 8 workers × 65536, DFlash2 donor-default draft,
NVFP4 weights, int8 KV, `ple-io ram`, source-built donor v0.7.2
(`79f7d7d5…`, submodule `c696074aa`), pinned pack `09bc931b…`. Nothing was
lowered for benchmarks. Basalt is Blackwell-only (sm_120); the Volta V100
keeps its own llama.cpp/Strata path and is never claimed to run Basalt.

## P2 — Phase-2 merge (committed, reviewed, compatible)

Merged `private/dulche-basalt-flexible-inference-20261209` (`bcc375563`,
shared base `ac65d7c88`, no conflicts) into this branch. That brings the
committed Phase-2 completion work: persistent Teams roster store + editing
UI, collaborative tool execution with per-participant permission
intersection, assignment supervisor, procedure-graph sequencing + Spaces
callers, per-session drain/apply transactions, relevance classification.
Verified on the integrated branch: Haven.Core collaborative/tool-loop 35/35,
Spaces collaborative 10/10, Desktop AssistantTeam+HomeDulche 78/78,
Dulche.Runtime Basalt 33/33, Python admission 20/20. Atlas V7.7.2 was not
found in this tree (latest registers: Atlas v5.2/v4) — recorded, not invented.

## P0 — real managed candidate path (Python service, exercised end-to-end)

Implemented the Basalt engine spec in the canonical Python Dulche service
(`eng/dulche/service/`):

- **Verified installation** (`engine_profiles.find/register_basalt_installation`):
  owner-socket registration hashes the exact pinned server + NVFP4 pack,
  writes a private fingerprint receipt + pointer; loads fail closed on any
  drift and re-verify the server digest at launch. Serving Python path
  (pinned donor packages) is validated at registration and set as unit
  `PYTHONPATH` — the exercise caught that without it the donor serves health
  but dies on first tokenize.
- **EngineManager Basalt branch**: protected 8×65536 profile (context/precision
  not overridable), ownership by exact launcher shape
  (`python3 -m serve.server --engine-bin <pinned> --config <owned>`),
  observation requires donor `/props` `total_slots=8` and `n_ctx=65536`.
- **Exclusive GPU custody** at launch: physical flock + device claim +
  fresh pinned-UUID/thermal probe (<75 °C, fail-closed) + no competing
  Dulche unit + free port 18762 + 20 GiB RAM floor.
- **Admission/calibration**: candidate profile carries measured planner
  inputs (KV 12902 B/tok, weights 2.42 GB, headroom 1.24 GB, backend cap 8);
  controller derives confirmed slots at load (exercised: **8 confirmed,
  limiting factor requests-per-endpoint, guaranteed 65536/worker**).
- **Lifecycle**: existing controller machinery — bounded recovery
  (kill −9 recovered in 30 s, attempt 1/3), manual user-stop precedence
  (suspend → load refused 409 → resume reloads), drain/apply, pressure.

Exercised through the isolated daemon API: register → profile → load →
chat QA/code (200, server usage recorded) → tool call (200, tool_calls) →
mid-stream cancel + stop (200, next request healthy) → kill/recovery →
suspend/resume precedence → unload (port free, GPU back to desktop-only,
zero leaked Basalt processes). This is the managed path, not standalone
donor acceptance (which remains separately recorded in the optimisation
handoff).

### Qualified measurements on the managed instance (accepted tokens / wall)

Definitions kept separate; nothing summed across unlike workloads.

| Measure | Result | Note |
|---|---|---|
| Single-stream pooled decode (donor predicted_ms, corrected fixtures c1) | **335 tok/s** | reproduces ≥325 baseline on managed instance |
| True-parallel short decode, wall aggregate (median of 2) | c1 386 · c2 384 · c4 406 · c8 **447 tok/s** | early-stop prompts (~290 tok/req); optimisation lane's saturating screen measured 713 standalone on same binary/config |
| Sustained concurrent 8 workers × 3 rounds | 11,361 accepted / 25.8 s = **440 tok/s**, 0 errors |  |
| Corrected fixture benchmark (11 fixtures incl. 60k needle), strict | **11/11 checker pass, 0 errors at c1/c2/c4/c8** | exit 0; wall aggregate 155–181 tok/s is prefill-heavy mixed workload, not decode |
| Concurrent long-context 8×~60k needles | **8/8 correct**, prompt+completion ≤59,754 ≤65536, wall 29.5 s | server-reported prompt_tokens 59,636 each |
| Greedy repeats (same prompt ×3) | **not identical** | donor nondeterminism on split experts, as previously recorded; no equivalence claim |

Owner aim >1000 aggregate tok/s is **not** reached on the RTX alone and is
not claimed; it depends on the blocked V100 lane below. No unrelated test
speeds were added together.

## P0 — C# managed composition

`IBasaltVerifiedInstallationSource` now has a genuine Home-approved
implementation mirroring Strata custody (`HomeApprovedBasaltDeveloperArtifactSource`:
explicit tuple capture, per-action Home Accept session-trust only, same-admission
revalidation after every await, claimed attestation demanded current).
`AddHavenApprovedDeveloperBasaltArtifacts` composes it plus the enabled pinned
candidate profile (8 slots, KV 12902, dynamic 12 @65536 floor, endpoint cap 8).
DI passes the Basalt triple into `ManagedDulcheInferenceComposition` only when
that registration happened; default hosts keep Basalt inactive fail-closed.
Console gains `basalt-select` + resolver/policy + Basalt engine choice.
Worker config now pins the qualified `kv int8` + `ple-io ram`, and the serve
`PYTHONPATH` is applied as explicit environment. Tests: Infrastructure Basalt
8/8, Runtime Basalt 33/33, Desktop build succeeds. (Also fixed a pre-existing
xUnit-v2/v3 compile break in StudyTopicRepositoryTests that blocked the
Infrastructure test assembly; separate commit.)

Not done / gated: no `basalt-select` has been run against a live Home in this
session and no C# managed load was exercised on GPU — the exercised managed
path is the Python service above. Production activation remains gated on a
reviewed Home-approved selection + evidence.

## P1 — V100 coordination (blocked, prepared around)

Live state verified read-only: V100 `0000:05:00.0` on `vfio-pci`, lab QEMU
running, monitor reporting native sensor unavailable / no compute admitted;
experimental-driver HBM telemetry still unimplemented (lab session 13).
This lane touched none of it. Explicit handoff written:
`docs/development/v100-coordination-handoff-20261209.md` requesting exclusive
authorised guest custody + genuine HBM/core/power (165 W, 75/80 °C,
fail-closed stale/invalid) + workload admission from the Native Compute
owner. No V100 load was launched and V100 is not claimed ready.

Prepared while waiting (backend-independent, CPU-tested, labelled fake):
`plan_endpoints` in `agent_concurrency.py` plans each endpoint from its own
device observations only (never summed unless explicitly pooled; one
endpoint's refusal cannot change another's), and
`Controller.endpoint_topology` (`GET /v1/inference/topology`) reports
separate endpoints truthfully — exercised live: Basalt endpoint loaded
8@65536 while the V100 endpoint reported blocked with the sensor reason.
Stable per-agent identities/permissions remain the scheduler's jobs-level
admission (capacity = min(legacy, confirmed)); no silent substitution exists
in either path (manual Basalt selection cannot fall back).

## Strata comparison — NOT RUN, blocker updated

No safely admittable Strata comparison was run: the canonical Strata (PRIMARY)
load requires the fresh healthy RTX thermal guard, whose unit is inactive and
whose status file carries no RTX 5080 reading; starting it is another owner's
service and out of custody here. NVFP4 (Basalt) vs UD-IQ4_XS GGUF (Strata)
is also a different quantization, so quality numbers would not be equivalent
regardless. Recorded as blocker, not inferred.

## Remaining gaps (honest)

- V100: blocked on Native Compute custody/HBM telemetry ( above). Combined
  RTX+V100 >1000 tok/s aim therefore unmeasured.
- C# Home-approved selection not yet exercised live (no Home Accept run);
  Python managed path is the exercised one.
- Greedy nondeterminism unresolved (donor property; quality checkers pass,
  bitwise identity does not). Cold-start `expert-profile-save` benefit
  unmeasured.
- Elastic-KV loan warnings under 8×64k prefill (donor): admission held in
  both lanes; monitor upstream.
- Atlas V7.7.2 not present in tree; UI work stays on existing CUI surfaces.
- Production switchover: gated, not attempted. No deployment this run.
