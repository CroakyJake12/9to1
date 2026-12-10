# Dulche Basalt optimisation — handoff (2026-12-09, owner follow-up)

Branch: `private/dulche-basalt-qualification-20261209`, base `524b77745`
(qualification evidence). Not merged, not pushed, no deployment, no live
default change, no system change, no sudo. Evidence:
`~/.local/state/9to1-basalt-qualification-20261209/evidence-opt-20261209/`
(per-configuration `receipt-optimisation.json` + `summary-all.json` +
`audit-prior.json`); prior evidence under `evidence/` is preserved
unmodified. All GPU runs used the harness-owned driver
(`eng/dulche/basalt-qualification/qualification_harness.py`, GPU UUID +
PCI + port re-verified before every load, owned process group, cleanup
checked; no leaked Basalt process after any run; peak observed 66 °C in
prior runs, this lane's runs stayed within donor limits).

Scope honesty: standalone **donor-only** optimisation on the pinned NVFP4
pack with the **source-built** binary (SHA256 `79f7d7d5…`, identical in
`artifacts/source-build/bin` and the donor tree `bin/`; the artifacts copy
alone cannot serve — it needs the donor tree's `serve/` package, recorded
in `baseline-*-failed-srcbin`). This is not Dulche integration and
activates nothing. Verified pack/CUDA/binaries were reused; nothing was
redownloaded. Donor source (submodule `c696074aa`, v0.7.2) is untouched —
optimisation is configuration-only.

## Hard floor

Every configuration tested or proposed here guarantees **≥65,536 tokens
per worker** (prompt + output + overhead). The harness now refuses
`max-context < 65536` (`MIN_PER_WORKER_CONTEXT`, unit-tested). Donor
semantics confirmed in source/docs and in server logs:

- `max-context` is per slot: "Every slot reaches it. The KV cache grows
  with it" (donor batching/configuration docs). The server log prints
  `slots 8 × up to 65536 ctx, others queue`.
- The elastic KV pool is separate: `kv 0.1/6.3GiB cuda0 elastic slots=8
  ceiling=524288` at 65536×8 — the ceiling is the pooled total
  (524,288 = 8 × 65,536 exactly here), lent from the expert cache tail.
  At 262144×8 the ceiling was 743,680–748,544 pooled tokens, i.e. **not**
  8 × 262144 simultaneously; a single slot can still reach 262144 by
  borrowing unused pool. Admission backs a whole prompt before reading,
  then queues or swap-preempts rather than shrinking a worker's window
  (donor continuous-batching docs). `fit-max-tokens` was **not** used.
- `kv-pool: false` made no measurable difference at 65536×8 on this model
  (identical engine sizing lines; donor docs anticipate the elastic base
  covering this size). Pooled ceiling, not the flag, governs.
- Maximum admitted workers at the floor: **8** (slots granted 8, ceiling
  524,288). A 9th worker queues; nothing shrinks.

Measured admission edge (winner config, `ple-ram-edge64k` receipt):
8 simultaneous requests with ~63,978–63,984 actual prompt tokens each
(512,190 total vs the 524,288 ceiling) all admitted, all
prompt+completion ≤ 64,105 ≤ 65,536, 0 errors, wall 21.7 s. At ~60k per
worker (`baseline-norepro`/`ple-ram` receipts) 8/8 admitted, wall
20.0–20.4 s. Prefill beside windows chunks at 8,192 tokens; "elastic KV:
a prompt's loan is still out" warnings appear during the 8×64k run while
admission still succeeds — recorded, worth upstream monitoring.

## P0 audit of the prior benchmark (what was wrong)

Recomputed from the preserved receipts (`evidence-opt-20261209/audit-prior.json`):

1. **Task replication**: at every level the old driver submitted all 11
   fixtures with a client thread cap of 1/2/4/8 — "concurrency" was a
   client cap over a fixed mixed batch, not N simultaneous requests.
2. **Giant prefills in every batch**: the "64K" fixture actually
   tokenised to 110,065 tokens (chars/4 sizing undersizes ~1.68×), plus
   54,757 and 13,497. At prior c1 (262k ctx) prompt processing summed
   11.83 s of the 20.9 s wall; decode-only aggregate was **312.4 tok/s**
   while the reported wall aggregate was 122.9. Interleaved giant
   prefills beside decode are the main driver of the apparent
   concurrency regression (expert-cache/KV-loan thrash), not decode
   batching itself.
3. **Arithmetic fixture doubly broken**: 512-token cap hit during
   reasoning (finish `length`), and its checker expected "96" — the
   correct answer is 200 km / (13/6 h) = **92.31 km/h** (model output,
   this lane: `ANSWER: 92.31`). Old fixtures/results preserved
   untouched; corrected fixture in `fixtures-optimisation.jsonl`
   (max_tokens 2048, checker `ANSWER:` + `92.3`).
4. **Actual token counts** (server-reported): old "8K/32K/64K" classes =
   13,497 / 54,757 / 110,065. Corrected classes use measured densities:
   benchmark filler 2.38 chars/token (60k target → 57,707 actual);
   optimisation-driver filler 2.165 chars/token (60k → 59,933 actual;
   an early 2.38 assumption produced 65,956-token prompts, correctly
   rejected HTTP 400 with the donor's explicit room error — preserved in
   `baseline-norepro-full-v1-nearfloor400`).

## Corrected measurements (650–713 aggregate at c8; see receipts)

Identical workloads, warmup discarded, repeats=2 (medians), accepted
tokens = server `usage.completion_tokens`; prefill (`prompt_ms`) reported
separately from decode (`predicted_ms`). Short-decode screen = 4 greedy
prompts (code×3 + prose) after warmup.

| Arm (all 65536/worker, int8 KV) | Pooled decode tok/s | Notes |
|---|---|---|
| baseline reproducible | 314.3 | prior defaults |
| baseline no-reproducible | 322.7 | within noise of above |
| **+ ple-io ram (winner base)** | **325.0** (2nd sample 313.3) | task pooled decode 345.9 |
| drafter mtp | 296.7 | worse; keep DFlash2 default |
| spec 0 (draft off control) | 170.1 | drafting ≈ ×1.9 pooled |
| spec 6 / spec 12 | 319.0 / 321.9 | window size neutral |
| adapt-every 0 | 178.8, hit 53.5% | **adaptive tier is load-bearing; never disable** |
| diag-tier-frozen | 306.1 | small cost; still not identical greedy (below) |
| adapt-swaps 384 / adapt-decay 0.7 | 314.3 / 326.1 | neutral |
| pool-affinity p-cores / all | 314.2 / 318.0 | neutral (auto=23 workers keep) |
| pool-workers 31 | 246.0 | **harmful** (oversubscription) |
| ple-inflight 1024 | 314.6 | neutral |
| prefill-cpu-share 0.0 | decode neutral; 60k prefill 17,760 vs 18,369 tok/s | no gain; keep default 0.6 |
| max-running 2 | 341.2 | single-stream best; aggregate worse (below) |
| max-running 4 | 336.7 | single-stream good |
| ctx 262144 (run8) | 309.1, ceiling 743,680 | similar speed; weaker simultaneous claim — not proposed |
| kv-pool off (run8) | 320.0 | no-op at this size (above) |

Repeat noise is ±5–10% per prompt (nondeterministic greedy content), so
±3% deltas (reproducible, ple-ram, spec window) are **neutral-to-slightly
positive, not proven gains**. The large, proven effects are: drafting on
(×1.9), adaptive tier on (×1.8 vs off), pool-workers ≠ 31, and slot count
(below). Expert cache at load: ~5,356–5,502 slots (8.8–9.0 GiB) at
65536×8; RAM experts page-locked (17.2 GiB), PCIe share 0% (misses run on
CPU, AVX-2 — this CPU has no AVX-512), GPU util mean ~82% in prior
telemetry. Concurrency cost is therefore the documented MoE union effect:
more slots → wider expert union → lower hit% (93% solo → 62–76% worst
requests at c8 in prior logs) → CPU expert compute bound.

True-parallel short decode (N distinct greedy 512-token requests at once,
median of 2 rounds), winner family (run8): **c1 264–333, c2 361–446,
c4 572–608, c8 650–713 aggregate wall tok/s** (baseline-norepro
263.8/360.6/572.2/650.2; ple-ram 332.9/429.9/588.7/713.0). Per-stream
decode falls (~285 → ~95 tok/s at c8) but aggregate rises — the opposite
of the prior mixed-prefill batch. Queueing 8 tasks through 2 client
workers on the run8 server gave 443 tok/s (wall 9.25 s vs 6.3 s parallel),
so throughput-aware serialization does **not** help short decode here.

Slot-count trade (measured): max-running 2 raises single-stream
(screen 341.2, conc1 330.4, task pooled 343.3) by ~5–8% but cuts c8
aggregate to 372.8 (server queues to 2; near-floor 8×60k wall 25.1 s vs
20.0 s at run8). max-running 4 is intermediate (c4 607.9, c8 445.1,
near-floor8 wall 23.2 s). **Proposed: max-running 8** — it meets the
aggregate target and admits 8 at the floor; Dulche may still choose fewer
*concurrent* workers per load for latency, never below the floor.

Long-context: single 60k prefill ≈ 18.4k tok/s (3.26 s); 8×60k admitted
simultaneously wall ≈ 20 s (prefills chunk beside each other). Task
fixtures sequential on winner-adjacent arms: **11/11 checker pass, 0
errors** (baseline-norepro and ple-ram-full), including the corrected
arithmetic and the 57,707-token near-floor needle inside the 65536 window.

Quality gates on the winning configuration family (baseline-norepro
full receipt + `baseline-norepro-qual2` rerun after hardening
`phase_cancel` with recorded retries — the first cancel attempt failed
because the model refused a counting prompt and finished in 2.5 s before
the abort, not a server defect): tools PASS, cancellation PASS (actual
mid-stream abort, next request healthy), lifecycle PASS (stable session
across owned restart, history replayed client-side; server KV does not
survive restart — recorded, not claimed).

Greedy repeat controls (3× same prompt, same load): **not identical in
any arm** — draft on (norepro), draft on (reproducible), and draft off
(spec0: lengths 177/198/183) all diverge. Nondeterminism is a donor
property of this split VRAM/RAM expert configuration, not caused by the
draft toggle and not cured by `reproducible`. No draft-equivalence or
bitwise claim is made anywhere in this lane.

Targets (owner aims, not promises): single-stream pooled decode
**325 tok/s > 300** (wall incl. short prefill 264–333 by workload —
reported separately, not conflated); aggregate short-decode **650–713
tok/s at c8**, inside the 500–1000 band. Prior real baseline for the
comparable decode-only metric at c1 was already 312; the improvement
claimed here is aggregate scaling under the floor plus admission
evidence, with the prior wall numbers explained by their workload mix.

## Candidate configuration (validated, NOT activated)

`eng/dulche/basalt-qualification/candidate-calibration-20261209.json`:
max-context **65536** per worker, max-running **8**, kv **int8**
(unchanged), ple-io **ram**, DFlash2 default draft (spec 8),
reproducible **false** for this measured arm (delta within noise;
reproducible=true remains the prior setting if Dulche prefers it).
Measured admission inputs for the canonical planner
(`eng/dulche/service/agent_concurrency.py`): kv 12,902 bytes/token
(524,288-token ceiling / 6.3 GiB), non-lendable weight footprint
≈2.25 GiB, headroom ≈1.19 GiB (donor 700 MiB reserve + post-load
allocations). CPU-only test (`test_optimisation.py`, 12/12 pass) proves
the planner admits **8 workers at the 65536 floor under the donor
backend cap**, refuses any below-floor policy, and refuses without a
measured KV cost. Production activation remains gated: there is still no
Basalt engine spec in `eng/dulche/service`, no composed verified
installation source + enabled profile, and no live default change.

## Strata comparison (P2) — NOT RUN, precise blocker

Read-only check this lane: no Strata process running and no
safely-admittable staged Strata candidate (binary + model + canonical
owner path) exists in `~/.local/state/strata` / `~/strata-run` for this
lane; staging one through its canonical Home-approved load would disturb
live paths, which this assignment forbids. NVFP4 (Basalt pack) vs GGUF
(Strata) is also a different quantization, so quality numbers would not
be equivalent in any case. Recorded as a blocker, not inferred.

## Remaining blockers / next steps

1. Greedy nondeterminism (donor, split experts): upstream issue;
   `expert-profile-save` cold-start benefit was **not** tried (steady-state
   warmup already adapts; measure cold TTFT separately if wanted).
2. Managed activation: add the Basalt engine spec to the Python service
   and compose a genuine verified-installation source + pinned profile
   (candidate calibration above is the input). Keep fail-closed until then.
3. Strata same-hardware comparison in a future approved window under the
   same 65536/worker floor, with format mismatch labelled.
4. Elastic-KV loan warnings under 8×64k prefill: monitor; admission held.
5. Re-run noise: config deltas ≤3% should be re-measured with more repeats
   before being treated as gains (ple-ram adopted on donor guidance +
   never-worse evidence + abundant RAM, 10.73 GiB table locked).

## Reproduce

```sh
STATE=~/.local/state/9to1-basalt-qualification-20261209
WT=/home/jacob/Documents/GitHub/9to1-worktrees/dulche-basalt-qualification-20261209
PYTHONPATH=/home/jacob/venv-strata/lib/python3.12/site-packages \
python3 $WT/eng/dulche/basalt-qualification/optimisation_driver.py \
  --configs ple-ram-full --tests screen,task,concurrency,nearfloor,greedy,qual \
  --evidence-root $STATE/evidence-opt-20261209
python3 -m unittest discover -s $WT/eng/dulche/basalt-qualification -v  # CPU-only
```
