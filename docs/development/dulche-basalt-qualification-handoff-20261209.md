# Dulche Basalt physical qualification — handoff (2026-12-09)

Branch: `private/dulche-basalt-qualification-20261209` (isolated lane, based on
committed Phase 2 tip `ac65d7c88`; not merged, not pushed, no deployment or
default switch). Qualification state (artifacts, receipts, evidence, logs):
`~/.local/state/9to1-basalt-qualification-20261209/`.

Scope honesty: the GPU runs below are **standalone donor qualification**
(pinned prebuilt release exploratory + one source-built smoke), **not**
Dulche integration evidence and **not** source-build production acceptance
for the managed runtime. No fake endpoint or discovery result is claimed as
hardware qualification; every number comes from the real NVFP4 pack on the
verified RTX 5080 (`GPU-6cc11d2c-f0b1-4c95-d8f6-bfc3832655c2`, PCI
`0000:01:00.0`, loopback `127.0.0.1:18762`).

## Artifacts (verified before any execution)

- Basalt release v0.7.2: SHA256 `2fea0afddfc95f6860628905c8001d6bb1e65e4514ff6e923c8cc241346aa04d`
  **matches** the assignment pin. Upstream commit
  `c696074aa19b348df8efcdf2ce5da31f3a61293e` (donor submodule, clean).
  Licence MIT; binary SHA256s in state `artifacts/release-binary-sha256.txt`.
- Model `Qwen4-35B-A3B-NVFP4.basalt` (34,384,266,513 bytes): SHA256
  `09bc931b1a7b8e2544fcc2b9d8c567f72e778fd4b4cbad0d7c21f7a74e3d07c0`
  **matches the assignment pin exactly**. Discrepancy recorded: the HF
  README at the same revision states a different digest (`82d6bdee…`);
  the downloaded bytes match the owner pin, so the pin governs. Licence
  Apache-2.0 (HF card). Receipts: state `downloads/RECEIPTS.md`.
- CUDA 13.0.2 toolkit: official runfile extracted **user-space only** to the
  qualification directory (no sudo, no system package/driver change);
  provides `libcudart.so.13`/`libcublas.so.13` + `nvcc` V13.0.88. Driver
  595.99.02 (CUDA 13.2 capable) already present.
- Pinned source build: **succeeded** — `cmake -DBASALT_MODELS=qwen4exp`
  (444/444 targets) with the extracted toolkit; source-built `basalt`
  SHA256 `79f7d7d5078d0fe10f1b35692e2b4c28f86d7dca8e3feb2a16852a752c22fa84`
  (distinct from prebuilt `d3858c84…`, as expected), `--version` = v0.7.2,
  and a source-built smoke load passed (below). Donor tree left clean.

## Safety / harness ownership (all loads)

Every load went through `eng/dulche/basalt-qualification/qualification_harness.py`,
which re-verifies GPU UUID+PCI, a free port 18762, and absence of competing
compute processes **before each start** (only display-only
gnome-remote-desktop allowlisted) and fails closed otherwise; launches in
its own session/process group with `CUDA_VISIBLE_DEVICES` pinned; bounds
restarts (4, backoff, explicit stop authoritative); samples telemetry to
JSONL; and always terminates the group (SIGTERM→SIGKILL) with a post-stop
GPU-process check. No leaked Basalt process was observed after any run.
Peak GPU temperature in benchmarks: **65 °C**; memory plateau ~15.0 GiB used
of 16,303 MiB under load (weights 11.3 GiB VRAM + 8.3 GiB RAM experts,
int8 KV). No other workload, service, V100/VFIO path, or system config was
touched; no sudo was used.

## Measured results (real pack, greedy unless stated)

| Gate | Result | Evidence (state `evidence/`) |
|---|---|---|
| Single-worker smoke (prebuilt) | PASS | `all1/`: correct reply, TTFT 1.19 s, decode 87.1 tok/s (timings), clean stop. First attempt `smoke1/` “failed” only on a strict punctuation checker (model replied `QUAL-SMOKE-OK.`); checker fixed and documented. |
| Source-built smoke | PASS | `source-smoke/`: TTFT 0.67 s, 40 completion tokens, drafts 7/7. |
| Tool-call correctness | PASS | `all1/` tools: typed `get_weather{city:Oslo, units:metric}`, finish `tool_calls`. Benchmark tool fixtures pass at all levels. |
| Cancellation | PASS | `all1/`: mid-stream abort honoured; next request healthy. |
| Lifecycle / restart recovery | PASS (history replay) | `all1/`: stable `X-Session-Id` across owned restart; colour fact preserved via client-replayed history. **Server KV did not survive restart** (`cached_prompt_tokens=0` after restart) — recorded, not claimed otherwise. |
| Draft on/off equivalence (greedy, same pack/settings) | **FAIL** | `all1/` + `draft2/`: drafting toggles correctly (`draft_n` 61→0 / 52→0; decode 201.6 vs 85.6 tok/s, 177.3 vs 51.0 tok/s with `reproducible`), but greedy outputs are **not byte-identical**. |
| Determinism control (same config repeats) | **FAIL** | `det1/` (spec=8) and `det2-spec0/` (spec=0): back-to-back identical greedy prompts diverge **within one load, same config, drafting off**. Nondeterminism is therefore a donor property in this config (expert-placement rounding; placements varied 11.3–11.8 GiB across loads), **not** caused by the spec toggle. Do not promote any exact-equivalence claim from this evidence. |
| Concurrency benchmark 1/2/4/8 (262144 ctx, 8 slots granted) | DONE, aggregate regresses | `bench262k/`: 10/11 checker pass, 0 errors at every level. Aggregate accepted: **122.9 → 119.6 → 105.9 → 92.5 tok/s** (c1→c8); mean/stream 155.5 → 15.3 tok/s; p95 6.4 s → 25.1 s. Continuous batching does not help aggregate throughput on this 16 GB/RAM-expert config. |
| Context allocations 8K/32K/64K | DONE (admitted) | Actual prompt tokens: “8K” fixture 13,497; “32K” 54,757; “64K” 110,065 (chars/4 estimates undersize ~1.65×). All pass retrieval at 262144 ctx. At 65536 ctx (`bench64k/`) the 64K-class prompt was correctly rejected HTTP 400 — no silent shrink. Elastic slots granted: 8 in both runs. |
| Quality gate (benchmark checkers) | PARTIAL | 10/11 pass; `reasoning-arithmetic` fails at every level: reaches the 512-token cap (`finish_reason=length` at c1/c4/c8) before emitting its final ANSWER line (setup maths in the preview is correct). Recorded as a workload/verbosity failure, not hidden. |
| Strata same-hardware comparison | **NOT RUN** | No safely-admittable staged Strata candidate for this lane (canonical Home-approved load would disturb live paths); also NVFP4 pack vs GGUF is a different quantization — quality numbers would not be equivalent. Recorded as a blocker, not inferred. |
| Managed Dulche integration (candidate owner) | NOT QUALIFIED | Donor success ≠ integration. Producers implemented fail-closed (below); live composition still has no verified-installation source + enabled profile, so Basalt cannot be selected in the managed runtime yet (intended). |

Accepted-token accounting note: benchmark `aggregate_tokens_per_second`
uses server-reported `usage.completion_tokens` (accepted tokens, reasoning
included as reported); draft proposals are never counted as delivered.
Per-stream figures are means of per-request completion/wall; batch wall
includes prefill. Timings `predicted_per_second` are the donor's decode
figures and are reported separately where used.

## Code changes on this branch

- `BasaltNativeArtifactSource` (+ contracts/validator) in
  `Haven.Infrastructure/Providers/Basalt/`: genuine pack/server producers
  mirroring `StrataNativeArtifactSource` custody over an
  `IBasaltVerifiedInstallationSource` — same-admission checks, shared
  attempt pin, digest-verified held pack/server streams, exactly-once
  close, fail-closed `BASALT_VERIFIED_INSTALLATION_SOURCE_REQUIRED`
  without a composed installation source. No filesystem-scanning fallback.
  DI registers them lazily; `ManagedDulcheInferenceComposition` BLOCKER
  comment updated (producers exist; remaining blocker is host composition
  of installation source + enabled profile). Limitation vs Strata V2:
  ordinary held paths (donor loads pack by path), no fs-verity closure,
  `DemandCurrent` does not re-hash multi-GiB packs.
- `eng/dulche/basalt-qualification/`: durable harness-owned driver +
  README (phases: smoke, draft-equiv, determinism-control, tools, cancel,
  lifecycle, benchmark; donor-only labelling in every receipt).
- Benchmark fixtures: added 8K/64K needle tasks (actual token counts above).

CPU evidence (guarded serial SDK, this worktree): new
`BasaltNativeArtifactSourceTests` **4/4**; `Dulche.Runtime.Tests` Basalt
filter **81/81**; `basalt-benchmark` unit tests **10/10**. Pre-existing
unrelated breakage: `StudyTopicRepositoryTests.cs` (committed `a4091182f`)
does not compile in `Haven.Infrastructure.Tests` (MSTest `TestContext` in
an xUnit project); it was set aside and restored unchanged for the run
above and must be fixed separately — do not mistake it for a regression
from this branch.

## Blockers / next steps (no deployment until reviewed)

1. **Greedy nondeterminism (donor-level)**: investigate with upstream
   (placement pinning via expert profile, adaptive-tier flags for
   qwen4exp, deterministic prompt processing) before any
   draft-equivalence or calibration promotion. Until resolved, Dulche must
   not claim exact speculative equivalence from Basalt evidence.
2. **Aggregate concurrency regression** on 16 GB: profile expert-fetch
   contention; consider fewer slots / smaller `max-running` defaults for
   this card class. Do not promote concurrency profiles from these numbers.
3. **Strata comparison**: stage a safely-admitted Strata candidate through
   its canonical owner in a future approved window; compare only with
   matched-quality caveats (NVFP4 ≠ GGUF).
4. **Managed activation**: compose a genuine Basalt verified-installation
   source (Home-approved or system) + enabled pinned profile in the host;
   add the missing Basalt engine spec to the Python service
   (`eng/dulche/service` has none today). Keep inactive until then.
5. Fix the `reasoning-arithmetic` fixture expectations/cap with measured
   verbosity in mind (separate change; this run kept it unchanged).
