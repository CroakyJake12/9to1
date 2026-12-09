# Basalt qualification harness (owned lifecycle)

Durable harness-level owner for the approved RTX 5080 Basalt qualification
lane (2026-12-09). Replaces manual Elliot-controlled inference sessions for
this checkpoint: the harness owns the donor server process group, re-verifies
the physical GPU (`GPU-6cc11d2c-f0b1-4c95-d8f6-bfc3832655c2`, PCI
`0000:01:00.0`) and a free loopback port 18762 before **every** load, fails
closed on competing compute processes, bounds restarts (4, backoff, explicit
stop authoritative), guarantees process-group cleanup, and samples GPU
telemetry to JSONL.

Scope honesty: a passing run here qualifies the **standalone pinned donor**
(prebuilt release = exploratory only; source build required for production
acceptance). It is not Dulche integration evidence — the managed composition
path (`ManagedDulcheInferenceComposition`) still needs genuine
`BasaltNativeArtifactSource` producers, which are implemented separately on
this branch and CPU-tested; no fake endpoint or discovery result is claimed
as hardware qualification.

## Run

```sh
python3 qualification_harness.py --phase preflight --evidence-dir <dir>
python3 qualification_harness.py --phase all --evidence-dir <dir> \
  --server-bin <basalt-release>/bin/basalt \
  --pack <qualification>/Qwen4-35B-A3B-NVFP4.basalt \
  --cuda-lib-dir <extracted-cuda-13>/lib64 \
  --max-context 8192 --max-running 1
```

Then drive the comparative benchmark against the same owned server (restart
through the harness with `--max-running 8` for concurrency levels):

```sh
python3 ../basalt-benchmark/basalt_benchmark.py \
  --base-url http://127.0.0.1:18762 --model Qwen4-35B-A3B \
  --engine-label basalt --concurrency 1,2,4,8 --strict \
  --output <evidence>/basalt-benchmark.json
```

Phases: `smoke` (greedy deterministic), `draft-equiv` (same pack/config,
greedy, `spec` on vs `spec: 0` off — byte-identical output and
`drafts_offered` must actually drop), `tools` (typed tool call),
`cancel` (mid-stream abort, next request healthy), `lifecycle` (stable
`X-Session-Id` across an owned restart; history replayed client-side —
server KV is in-memory and the receipt records whether cached tokens
survived, so no KV-preservation claim is invented).

CPU-only self-check: `python3 -m py_compile qualification_harness.py` and
`--phase preflight` (no server start, no GPU load).
