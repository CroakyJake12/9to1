# Dulche engine comparative benchmark

Reproducible, CPU-runnable benchmark driver for comparing Dulche inference engines
(Strata, Basalt, llama.cpp) behind OpenAI-compatible endpoints at an approved
checkpoint. It contains **no** engine code and starts **no** server: point it at an
already-running loopback endpoint per engine, with the same model alias, fixtures and
sampling settings, and it produces a JSON receipt per engine plus a `--compare`
side-by-side.

## Why this shape

The deferred checkpoint acceptance (docs/development/dulche-basalt-flexible-inference-20261209.md)
requires same-model, same-quality, same-hardware comparisons reporting TTFT, accepted
output tokens/s per stream and aggregate, wall clock including prefill, p50/p95
latency, peak memory/thermals where observable, tool-call correctness and task
quality — at 1/2/4/8 concurrent real coding/agent requests. This tool measures
exactly those fields and nothing it cannot observe:

- completion tokens come verbatim from server `usage` (accepted tokens only;
  speculative drafts are never counted as delivered output);
- TTFT is first content delta (first reasoning delta reported separately);
- quality is a deterministic checker per fixture (exact/contains, compilable
  Python, JSON keys, typed tool-call name + arguments), not eyeballing;
- GPU temperature/memory are sampled from `nvidia-smi` when present and recorded
  as explicit nulls when not — never estimated;
- draft/window diagnostics, if a server reports them inside `timings`, are stored
  verbatim for offline analysis; no acceptance rate is derived here.

## Usage

Validate fixtures and print the plan (no network):

```sh
python3 basalt_benchmark.py --dry-run
```

Run one engine (loopback by default; `--allow-remote` only at an approved checkpoint):

```sh
python3 basalt_benchmark.py \
  --base-url http://127.0.0.1:8080 --model <alias> --engine-label basalt \
  --concurrency 1,2,4,8 --output receipts/basalt.json --strict
```

Compare two receipts:

```sh
python3 basalt_benchmark.py --compare receipts/strata.json receipts/basalt.json
```

`--strict` exits 2 if any request errors/times out or any checker fails, so a
regression (OOM-shaped errors, tool corruption, quality loss) fails the checkpoint
instead of hiding inside an average.

## Fixtures

`fixtures.jsonl`: 9 tasks — coding (median3, safe CSV, JS debounce), reasoning
(arithmetic with exact answer, logic with named answer), JSON shape, two typed
tool-call tasks, and a 32K-class long-context needle retrieval (numbered filler +
embedded note; prompt size is a chars/4 estimate for sizing only — the receipt's
prompt_tokens are the server-reported measurement).

`fixtures-optimisation.jsonl` (2026-12-09 owner follow-up, originals preserved
for comparability): corrected arithmetic fixture (the original expected "96";
200 km / (13/6 h) = 92.31 km/h, and its 512-token cap truncated reasoning),
measured long-context densities via `chars_per_token` (2.38 for this filler;
the original classes actually tokenised to 13,497 / 54,757 / 110,065), and a
~60k-token near-floor needle sized to sit inside a guaranteed 65,536-token
per-worker window. Note the original driver submits every fixture at every
concurrency level with a client thread cap — see
`docs/development/dulche-basalt-optimisation-handoff-20261209.md` for the
corrected true-parallel protocol in `../basalt-qualification/optimisation_driver.py`.

## CPU-only self-test

```sh
python3 -m unittest discover -s . -v
```

10 tests against an in-process fake SSE server: statistics, checkers, fixture
validation/dry-run, end-to-end receipt shape at concurrency 1 and 2, and compare
mode. No GPU, CUDA, model weights or external network are used.

## Checkpoint procedure (deferred, owner-approved only)

1. Build the pinned Basalt donor (CUDA 13, sm_120/sm_121) and stage the candidate
   with its config; stage the Strata candidate the same way. Do not touch the live
   server, its ports, credentials or GPU bindings.
2. Run this tool per engine with identical `--model`, fixtures and sampling.
3. Compare receipts (`--compare`), inspect checker failures and error counts, and
   only then consider measured-profile promotion in Dulche selection.
