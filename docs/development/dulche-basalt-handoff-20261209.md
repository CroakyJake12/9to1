# Dulche Basalt fluid inference — implementation handoff (2026-12-09)

Status: source-complete candidate on branch
`private/dulche-basalt-flexible-inference-20261209`, inactive by default.
No GPU workload, model load, live-server change, push or merge was performed.
Live GPU qualification remains deferred to an approved checkpoint.

## What was implemented

Donor custody

- Initialised the pinned gitlink `9to1 Models/Dulche Alpha/InferenceEngines/NativeBasalt/Source/basalt`
  at `c696074aa19b348df8efcdf2ce5da31f3a61293e` (tag `v0.7.2`, verified with
  `git submodule status` / `git describe`). No donor source file is modified;
  the adapter lives outside the donor (`InferenceEngines/Basalt/`), so per
  AGENTS.md this is the original source without a fork. Any future in-donor
  change requires a maintained fork, source-pinned the same way.
- Licence audit at the pin: donor MIT (Jesús Gulfo 2026); `THIRD_PARTY_LICENSES`
  covers Strata/ggml/llama.cpp (MIT), Project Maya (MIT) and CUDA/Python terms.
  Model-pack licences are per-pack (HF cards) and must be verified before any
  weight use; nothing was downloaded. See
  `InferenceEngines/NativeBasalt/DONOR-PROVENANCE.md`.

Capability-based selection (canonical dispatcher, no model-name hardcoding)

- `InferenceEngine.Basalt = 3` added; dispatcher registration, settings
  preferences, calibration measurement and the managed adapter creator accept it.
- Compatibility now additionally requires, for Basalt only: version-2 `Basalt`
  pack format, a `NativeRegistration` present in the producing build's
  `BASALT_MODELS` set, centralized topology, at least one Blackwell main device
  (sm_120 x64 or sm_121 Arm64 — V100 sm_70 and sm_89-only hosts always fail with
  `basalt.compute`), donor context ceilings (generic 1M plus per-model catalog
  caps from the donor's `models.json`, mirrored in `BasaltDonorCatalog`), and
  catalog modality gates (e.g. Vision on ERNIE-5.5-Flash fails).
- Automatic ordering is unchanged unless measured: llama.cpp default, Strata
  next, Basalt last (uncalibrated). A measured calibration profile (same
  model/artifact/hardware/runtime/context/settings, recorded only from real
  accepted-token generations) can rank Basalt first only through the existing
  `InferenceCalibrationCache.TryOrder` path. Manual selection never substitutes
  another engine without the existing post-failure permission flow.
- Composition (`ManagedDulcheInferenceComposition`) registers the Basalt factory
  only when genuine pack/server owners **and** an enabled pinned profile are
  composed together; partial composition is a configuration error. With no
  Basalt arguments (the live default) nothing registers: inactive by default.
  The host observation source still owns producing the Basalt support row (via
  `BasaltEngineSupport`) from a verified build; until it does, selection fails
  closed. That host wiring is checkpoint work, not done here.

Adapter (`InferenceEngines/Basalt/`)

- `BasaltServerWorker`: owned mode launches the hash-verified pinned server
  (`basalt serve --config <generated v2 config>`, loopback only, allow-listed
  environment, HOME redirected to a private temp dir, `--max-running` from the
  concurrency plan, stderr tail bounded) or external mode verifies an existing
  keyless loopback server. API-key servers are refused; no credential is sent.
  Health/model/version verification requires the SAME canonical model alias and
  the pinned donor version before any capability is advertised.
- Requests forward messages unchanged (donor slot/prefix/KV reuse and session
  affinity via `X-Session-Id` from the canonical context id), the caller's
  temperature, and effort 1:1 (`low/medium/high/max`); no `max_tokens` is
  invented and no quantization/model is ever substituted. Unmappable settings
  refuse explicitly. Remote image URLs are refused (inline base64 only, the
  existing Dulche convention); vision only after the server's own modality
  report and the catalog agree.
- Streaming parses SSE content deltas; reasoning deltas set TTFT but are never
  yielded as content. Usage accounting uses server-reported accepted completion
  tokens only (draft proposals inside the donor are never counted), with cached
  prompt tokens reducing prefill accounting. Calibration readings are issued
  only at the canonical default settings (medium, 0.7) with an observed hardware
  fingerprint, exactly like Strata.
- Tools: non-streaming OpenAI `tool_calls` validated by `BasaltToolCodec`
  (known names, fresh non-reused ids, object arguments within byte/depth/count
  bounds, required fields present) before Dulche governance sees them; Tools is
  advertised only after the same-worker correlated nonce probe and an
  independent build inventory, mirroring Strata.
- Cancellation aborts the HTTP request (donor treats disconnect as cancel);
  worker close joins all tracked drivers, kills the owned process tree, and
  removes the generated config directory. The factory owns exactly-one close of
  the held pack + server leases via a custody lease (worker never disposes the
  pack lease); all failure paths join adapter/worker/model/server cleanup
  through the canonical original-scope helpers.
- Adaptive concurrency: `BasaltConcurrencyPolicy` computes slots from observed
  Blackwell VRAM, model minimum, a 512 MiB reserve and a producer-measured KV
  bytes/token — missing inputs stay at one slot, and single-slot donor models
  (ERNIE, GLM) never widen. `BasaltAdmissionController` enforces the plan in the
  managed layer: FIFO within class, interactive before background, background
  capped at Slots-1 while interactive work is present (reserve by background
  count), oversize context estimates refused immediately, cancelled waiters
  forgotten. The donor server enforces the same slot count via `--max-running`.

Benchmark tooling (`eng/dulche/basalt-benchmark/`)

- Stdlib-only driver for any OpenAI-compatible loopback endpoint: 1/2/4/8
  concurrency, real coding/reasoning/tool/long-context fixtures with
  deterministic checkers, TTFT (content + reasoning), accepted tok/s per stream
  and aggregate (batch wall clock incl. prefill), p50/p95, finish reasons,
  errors, checker pass rates, verbatim `timings`, best-effort `nvidia-smi`
  temperature/memory samples (explicit nulls when unavailable), JSON receipt,
  `--strict`, `--dry-run`, and `--compare` for two-engine receipts. Loopback
  only unless `--allow-remote`; credential-bearing URLs refused.

## Verification (CPU-only, this worktree)

Exact commands (all run in this worktree, serial SDK lock
`~/.local/state/9to1-sdk.lock` + `eng/development/guarded_lowmem_build.py`
floor 1100 MiB, `~/.dotnet/dotnet` SDK 10.0.301):

- `dotnet build "9to1 Models/Dulche Alpha/Dulche.Runtime.csproj" -c Release -m:1`
  — PASS (exit 0).
- `dotnet test "9to1 Models/Dulche Alpha/Tests/Dulche.Runtime.Tests.csproj"
  --filter "FullyQualifiedName~Basalt|FullyQualifiedName~InferenceEngine|FullyQualifiedName~InferenceCalibration"`
  — PASS, 67/67 (815 ms).
- Same test project unfiltered — 209 passed, 4 failed. All 4 failures are
  pre-existing environment-gated acceptance tests
  (`ThunderCandidateAcceptanceTests` x2, `ManagedProvider...Verified_*` x2)
  asserting `DULCHE_THUNDER_ACCEPTANCE_BINARY`/`_SHA256` are set; neither env
  var is set in this environment, so they fail at the env assertion on any
  tree (verified: failure is `Assert.False(string.IsNullOrWhiteSpace(binary))`
  before any product code runs). No other suite regressed; Strata and
  Lightning/Volta paths are untouched (one additive Basalt branch in shared
  request-source settings/tools checks, default off).
- `python3 -m unittest discover` in `eng/dulche/basalt-benchmark` — PASS, 10/10
  (fake SSE server; no GPU/model/network).
- `git submodule status` for the donor: clean at the pinned commit above.
- `git diff --check`: clean (no whitespace errors).

Defects found and fixed during line-by-line review before commit: stream
channel never completed on success (consumer hang), background-admission
reserve counted total active instead of background count, owned-launch argv
duplicated the executable when no interpreter was configured, remote image
URLs would have been fetched by the loopback server (now refused), factory
model-lease double-dispose (now exactly-once custody lease), support builder
omitted `NativeRegistrations`, and a 5th primary-constructor parameter broke
reflection-based custody tests (restored four-argument constructor with an
init-only Basalt marker). One hung prior-session test process tree in this
worktree was terminated (leaf testhost only; flock/guarded wrappers exited
cleanly) to release the serial SDK lock — the live inference swarm was not
touched.

Headline gates:

- `dotnet build Dulche.Runtime.csproj` (guarded, serial SDK lock,
  `~/.dotnet/dotnet` = SDK 10.0.301): PASS (build5).
- `dotnet test Dulche.Runtime.Tests` filtered to Basalt + InferenceEngine +
  InferenceCalibration (guarded): **67 passed, 0 failed** (test7).
- Full `Dulche.Runtime.Tests` suite (guarded): **209 passed, 4 failed** — all
  four failures are pre-existing environment-gated acceptance tests that assert
  `DULCHE_THUNDER_ACCEPTANCE_BINARY`/`_SHA256` are set
  (`ThunderCandidateAcceptanceTests` x2,
  `ManagedProviderDulcheAdapterOriginalTests.Verified_*` x2); the variables are
  unset in this environment and the assertions fail before any product code.
  They are unrelated to this change (verified by reading the failing asserts).
- `python3 -m unittest discover` in `eng/dulche/basalt-benchmark` (fake SSE
  server): **10 tests PASS**; `--dry-run` validated separately.
- During development, full-suite runs also exposed and fixed: a reflection
  constructor-signature break in `ManagedInferenceEngineRequestSource` (now an
  init-only marker, original 4-arg construction preserved), an admission
  reserve-counting flaw (background allowance now counts background slots, not
  cumulative active work), an owned-launch argv duplication, remote-image-URL
  passthrough, and a factory model double-close path. Each fix is covered by
  the suites above. One hung test process from an earlier development pass in
  this worktree was terminated (leaf testhost only; guarded/flock wrappers
  exited cleanly) to release the serial SDK lock; no live inference workload
  was touched.
- No CUDA, GPU workload, model download/load, driver experiment, broker,
  runtime-service or shared-configuration change was performed. `git submodule
  status` for the donor remains the pinned commit with a clean tree.

## Limitations / not verified

- Live Basalt execution (sm_120/sm_121 build, pack load, tool probe on a real
  model, cancellation against the donor, thermal/memory behaviour) is NOT
  verified. R595-class ABI conformance is not physical CUDA proof.
- `/props` version string format, multi-GPU placement modes (`gpu-mode`
  peer/split), `PEER_ADA` sm_89 peer builds, and video input are fail-closed
  or unimplemented in this pass; the owned launcher uses donor defaults beyond
  gpu indices / max-context / max-running.
- Interpreter-launcher digest covers the launcher only; a trusted producer must
  also vouch for the Python environment beside it.
- Priority plumbing reaches the worker as interactive (user-facing) vs
  background (probe/internal); finer per-request priority from the managed
  adapter is future work. The reserve logic is fully tested at controller level.
- Host observation/composition wiring for a production Basalt build (support
  row production, pack/server producers) is checkpoint work; until composed,
  Basalt cannot be selected in the live service (intended).

## Next steps (approved checkpoint)

1. Build pinned donor with CUDA 13 for the checkpoint host's `BASALT_MODELS`
   set; verify `/props` version format and one-message smoke on sm_120.
2. Stage Strata and Basalt candidates with identical model/quality settings;
   run `basalt_benchmark.py` at 1/2/4/8 (incl. 32K fixture; add 8K/64K variants)
   per engine; compare receipts, checker failures and errors before any
   measured-profile promotion.
3. Promote Basalt in selection only via measured calibration profiles keyed by
   backend revision + exact artifact + device; keep rollback to the previous
   profile. Do not merge to main or deploy from this branch without Owner
   checkpoint approval.
