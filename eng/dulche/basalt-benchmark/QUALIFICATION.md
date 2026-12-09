# Basalt GPU qualification runbook (checkpoint package, NOT EXECUTED here)

Status: **reproducible instructions + CPU-only checks only.** No donor build,
model download, pack load, or GPU execution has been performed for this
package, and none may be performed without an approved checkpoint on a
qualified sm_120/sm_121 host. Actual sm_120 execution remains **DEFERRED**.

Pin (verified by `check_provenance.py`): tag `v0.7.2`, commit
`c696074aa19b348df8efcdf2ce5da31f3a61293e`, upstream
https://github.com/jesdga95/basalt.git — see
`9to1 Models/Dulche Alpha/InferenceEngines/NativeBasalt/DONOR-PROVENANCE.md`.

## 1. Provenance gate (CPU-only, run first, every time)

```sh
git submodule update --init --recursive -- \
  "9to1 Models/Dulche Alpha/InferenceEngines/NativeBasalt/Source/basalt"
python3 eng/dulche/basalt-benchmark/check_provenance.py
python3 -m unittest discover -s eng/dulche/basalt-benchmark   # provenance + fake-server tests
```

Expected: exit 0 — gitlink == pinned commit, donor tree unmodified, MIT +
THIRD_PARTY_LICENSES present, donor `docs/models/models.json` and the C#
`BasaltDonorCatalog` mirror agree on all 12 models (context, modalities,
max GPUs, experts-in-RAM), and `BasaltDonorPin` constants match. Any drift
fails closed: stop and resolve provenance before building anything.

## 2. Build (checkpoint host only)

Requirements (donor README/platforms): Linux x86-64 AVX2 or Linux Arm64,
NVIDIA Blackwell **sm_120** (x64) or **sm_121** (Arm64 integrated), CUDA 13,
CMake 3.24+, Ninja, GCC 13+ (Linux), Python 3.12+. Driver R580+ on Linux
(CUDA 13.0.2 minimum 580.95.05). The V100 (sm_70) and sm_89-only hosts can
never run Basalt main kernels — they stay on Volta Forever / peer paths.

```sh
cd "9to1 Models/Dulche Alpha/InferenceEngines/NativeBasalt/Source/basalt"
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release \
  -DBASALT_MODELS="qwen4exp;deepseek41;qwen35;qwen35moe;hy4flash;inkling2;ernie55;gemma4;glm5next"
cmake --build build -j <n>
pip install -r requirements.txt
```

- `BASALT_MODELS` ids must cover exactly the packs to be qualified; a pack
  whose architecture was not compiled in fails at load naming the built set.
  The C# compatibility registry mirrors this as the `NativeRegistration`
  requirement, so the build's model set must be recorded with the candidate.
- Record attestation before any run: SHA-256 of `bin/basalt`, the `serve/`
  tree digest, `BASALT_MODELS` value, CUDA/driver versions, host
  fingerprint. The Dulche factory's runtime fingerprint already binds the
  bundled-server digest; a different binary must never reuse measurements.
- Optional donor CPU tests at the checkpoint: `-DBUILD_TESTING=ON` +
  `ctest --test-dir build` (kernel parity tests need the GPU and stay
  checkpoint-only).

## 3. Pack licence gate (before any weight use)

Packs are not in this repo. For each candidate pack (URLs in donor
`models.json`, e.g. `jesdga/Qwen3.8-Flash-Next-Basalt`), record from its
Hugging Face card: licence name/version, redistribution terms, gated
access requirements, and the exact artifact filename + SHA-256 to be
staged. No pack is downloaded, redistributed or benchmarked until its
licence permits the intended checkpoint use; the per-pack check is signed
off in the checkpoint record, not assumed from the donor's MIT licence.

## 4. Smoke and protocol checks (checkpoint host only)

1. Stage one pack, generate a version-2 loopback config (the shape
   `BasaltServerWorker` generates: `models[{model, alias, gpu, max-context, max-running}]`,
   `server{host: 127.0.0.1, port}`), launch `bin/basalt serve`.
2. Verify `/props` (or models endpoint) reports the pinned version
   `0.7.2` and the exact model alias — Dulche refuses to advertise any
   capability otherwise.
3. One short streaming completion + one structured tool call against the
   live donor; confirm accepted-token usage accounting, cancellation on
   disconnect, and that draft/speculative tokens are never counted as
   delivered output.

## 5. Benchmarks and promotion (checkpoint host only)

```sh
python3 eng/dulche/basalt-benchmark/basalt_benchmark.py \
  --base-url http://127.0.0.1:<port> --model <alias> --engine-label basalt \
  --concurrency 1,2,4,8 --strict --output receipt-basalt.json
# identical settings against Strata, then:
python3 eng/dulche/basalt-benchmark/basalt_benchmark.py \
  --compare receipt-strata.json receipt-basalt.json
python3 eng/dulche/basalt-benchmark/check_provenance.py \
  --receipt receipt-basalt.json --compare receipt-strata.json receipt-basalt.json
```

Promotion rules (no exceptions):
- Receipts must validate (`validate_receipt`) and be comparable
  (`validate_comparable`: same model, sampling, fixture sets) — the CLI
  refuses incomparable rankings with exit 2.
- Comparable quality only: same model/quantisation/context; checker
  failures, errors, OOM, thermal violations or unverified speculation
  disqualify a candidate (`--strict`).
- Basalt may be ranked first in automatic selection only via a measured
  calibration profile keyed by backend revision + exact artifact + device;
  the prior Strata/llama configuration remains the rollback.
- Record per-level wall clock incl. prefill, TTFT, per-stream and
  aggregate accepted tok/s, p50/p95, peak memory/thermals (sampler nulls
  stay null), checker pass rates and verbatim `timings`.

## Explicitly deferred

Everything in sections 2–5 is **NOT RUN** by writing this package:
no donor compilation, CUDA/GPU execution on sm_120/sm_121, pack download,
live-server launch, or benchmark measurement has occurred. GPU
qualification, thermal/memory behaviour, multi-GPU placement modes,
PEER_ADA sm_89 peers and video input remain checkpoint work subject to
owner approval, per `docs/development/dulche-basalt-handoff-20261209.md`.
