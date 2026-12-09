# Dulche Basalt donor — provenance and custody

Upstream: https://github.com/jesdga95/basalt.git
Pinned tag: `v0.7.2`
Peeled commit: `c696074aa19b348df8efcdf2ce5da31f3a61293e` ("gitlink pins that exact original source")

The pinned source lives in the `dulche-basalt-upstream` gitlink at
`Source/basalt` (initialised with
`git submodule update --init --recursive -- "9to1 Models/Dulche Alpha/InferenceEngines/NativeBasalt/Source/basalt"`).
The pinned tree was inspected in this worktree at the commit above; `git describe`
reported `v0.7.2`. **No donor source file is modified by the 9to1 Basalt adapter.**
All Dulche-side integration code lives outside the donor tree in
`InferenceEngines/Basalt/*.cs` and talks to the donor through its supported
OpenAI-compatible server surface only. Per AGENTS.md donor rules this is therefore
the original source without a fork: an adapter outside the donor source is not a
modification. If a future defect fix or Dulche interface change must be made inside
donor code, it must be maintained in a Dependabot-style fork of the donor, source-pinned
the same way, and built from that maintained fork — never patched in place here.

## Licence audit (inspected at the pinned commit, 2026-12-09)

- `Source/basalt/LICENSE`: MIT, `Copyright (c) 2026 Jesús Gulfo`. Distribution,
  modification and sublicensing are permitted with the notice preserved.
- `Source/basalt/THIRD_PARTY_LICENSES` (38 KB): credits and licence texts for
  Strata (MIT), Project Maya v1.1.17 via Strata (MIT), ggml/llama.cpp (MIT),
  NVIDIA CUDA / cuBLAS runtime terms, and Python server dependencies
  (`requirements.txt`: numpy, jinja2, markupsafe, regex, pyyaml, tqdm, pillow,
  pypdf, psutil — each under its own permissive licence).
- Model packs are **not** in this repository. Pack licences (Qwen, DeepSeek,
  Tencent, Thinking Machines, Baidu, Google, Zhipu model cards) must be verified
  per pack on the Hugging Face cards before any redistribution or checkpoint use;
  this integration neither downloads nor ships weights.

Packaging rule: any distribution that includes Basalt must ship the pinned
`LICENSE` and `THIRD_PARTY_LICENSES` texts with it. A binary-only dependency is
never acceptable (AGENTS.md).

## What the pinned donor actually provides (v0.7.2)

From the donor README / docs at the pinned commit:

- Models: Qwen3.8-Flash-Next, DeepSeek-V4.1-Flash, Qwen3.8-27B, Qwen4-35B-A3B,
  Qwen3.6-35B-A3B, Hy4-flash, Inkling 2 Mini, ERNIE-5.5-Flash, Gemma 4,
  GLM-5.3-Flash. Their `docs/models/models.json` rows (context 262144–1048576,
  modalities, max GPUs, experts-in-RAM) are mirrored as capability data in
  `BasaltDonorCatalog` — selection is capability-based, never keyed to one model.
- Hardware: NVIDIA Blackwell main kernels only — sm_120 (Linux/Windows x64) and
  sm_121 (integrated Arm64, DGX Spark / RTX Spark). CUDA 13, CMake 3.24+,
  Ninja, GCC 13+ (Linux), Python 3.12+. An sm_89 card may be a secondary peer
  only in a `PEER_ADA=ON` build; it is never a main device. **The Tesla V100
  (sm_70) cannot run Basalt** and remains on the separate Volta Forever path.
- Crates/build: `cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DBASALT_MODELS=<ids>`
  is required (`all`, or ids such as `qwen4exp`, `deepseek41`, `qwen35`,
  `qwen35moe`, `gemma4`, …). A pack whose architecture was not compiled into the
  build fails at load with a naming message — the Dulche factory mirrors this as
  the `NativeRegistration` (BASALT_MODELS id) compatibility requirement.
- Server: `basalt serve --config basalt_config.json` (config `version: 2`),
  loopback by default, OpenAI + Anthropic APIs, SSE streaming with
  `stream_options.include_usage`, typed `tool_calls`, per-request `timings`,
  cached-token accounting in `usage.prompt_tokens_details`, session affinity
  headers / `session_id` for slot-local KV reuse, cancellation on client
  disconnect, `--max-running N` (default 1 in 0.7.2, ceiling 64) for concurrent
  slots drawn from the elastic KV pool, and per-model speculative drafters
  (MTP/DFlash/DSpark/…) whose accepted tokens are what server `usage` reports.

## Dulche integration boundary

- The Dulche adapter (`InferenceEngines/Basalt/`) owns exactly one thing: launching
  (or verifying) the pinned donor server on loopback and translating Dulche's
  canonical requests onto its OpenAI surface. It introduces no second scheduler,
  registry, tool executor or settings store: dispatcher, coordinator, frame/context
  and compute admission remain the canonical Dulche owners.
- Inactive by default: `BasaltCandidateProfile.Inactive` registers nothing; the
  factory and support builder refuse any profile that is not explicitly enabled
  for the pinned commit above. Where a verified Basalt build is composed, the
  dispatcher now prefers Basalt automatically among compatible engines
  (phase-2 directive); a measured calibration profile (same
  model/artifact/hardware/runtime/context, recorded from real accepted-token
  generations) can still rank every compatible engine by actual cost.
- No silent quality change: model, pack quantization, temperature and reasoning
  effort are forwarded unchanged; unmappable settings refuse explicitly.
  Speculative draft proposals are never counted as delivered tokens.
- No GPU device is touched by building or testing this integration on CPU:
  donor builds require CUDA 13 + sm_120/sm_121 and are an approved-checkpoint
  activity, as is any live benchmark (see `eng/dulche/basalt-benchmark/`).
