# ALORA dedicated compute layer (Round 3)

Isolated branch: `alora/round3-compute-20261201`
Worktree: `/home/jacob/Documents/GitHub/9to1-worktrees/alora-round3-compute-20261201`

This package is a backend, not a second trainer. It never starts a training
job, allocates GPU memory, imports Torch at module import, or takes over the
trainer's single-owner compute permit/checkpoint custody. The running ALORA
trainer remains the only GPU owner.

## Modules

| Module | Purpose |
|---|---|
| `capabilities.py` | Read-only GPU/CPU/RAM/storage discovery; explicit safe admission. |
| `residency.py` | Deterministic layer/expert residency plan from the admitted profile and selected experts only. |
| `prefetch.py` | Bounded asynchronous double-buffered prefetch; no duplicate in-flight loads, LRU eviction, measured stats. |
| `profile_step.py` | Whole-step wall/token/disk/VRAM/power/temp metrics; no allocation. |
| `backend.py` | Extensible `sm120` / `volta` / `cpu` backend selection with safe fallback. |
| `bench_compute_layer.py` | Synthetic I/O microbenchmark and read-only live-process profiler. |
| `test_compute_layer.py` | 16 CPU-only contract tests. |

## Contract

- Frozen base and router are never made trainable; only selected ALORA experts
  receive adapter updates.
- The plan never includes an unselected expert or a frozen base tensor.
- Prefetch is bounded by both in-flight count and resident bytes.
- A CPU fallback is explicit and reported, never silent.
- No speedup is claimed from a microbenchmark.
- The trainer's `training.lock`, thermal guard, VRAM fraction, RAM floor and
  checkpoint receipts are unchanged.

## Measured so far

**Synthetic I/O microbenchmark** (`--micro`, 64 × 1 MiB chunks, 2 ms simulated
I/O, 4 workers):

- serial: 0.15165 s, 422.0 MiB/s
- prefetch: 0.04022 s, 1591.3 MiB/s
- micro speedup: 3.77×

This is **not** a training result. It only proves the scheduler overlaps
independent I/O; it does not prove a full optimizer step is faster.

**Live baseline** (read-only profile of the actual trainer): recorded in
`BENCHMARK.md` when a step is running. The previous Round 1 observation was
5–6% GPU usage and ~433 MiB/s reads, and the cloud cache v1.7 microbench gain
regressed end-to-end (662 s → 768 s). Those are the reasons a microbenchmark is
not promotable here.

## Promotion gate (not yet met)

Promote the layer into the trainer only after all of the following on the same
data order, checkpoint, base and hardware:

1. Full optimizer step (forward + backward + AdamW + checkpoint publish),
   warmed and cold, repeated at least twice.
2. Adapter/optimizer/RNG/cursor parity with the baseline at the same update.
3. Numerical forward/backward/loss/gradient parity within the existing
   tolerance; no reduced context or precision.
4. Held-out quality guard unchanged (no tuning against held-out answers).
5. Measured end-to-end tokens/s or wall-time/update improvement, with peak
   VRAM/RAM, disk reads, power and temperature recorded.
6. No quality regression; otherwise roll back to the baseline trainer and keep
   the checkpoint at the safe boundary.

Until then: **not promoted**, no default change, no live inference change.

## Reproduce

```bash
cd "9to1 Models/Dulche Alpha/Training/alora"
python3 -m unittest compute_layer.test_compute_layer -v
python3 -m compute_layer.bench_compute_layer --micro
python3 -m compute_layer.bench_compute_layer --process <trainer-pid> --seconds 10
```
