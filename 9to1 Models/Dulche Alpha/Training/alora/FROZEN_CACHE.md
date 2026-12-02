# Optional immutable frozen matrix residency

This is a reusable source feature of the canonical ALORA paging backend.
It is **disabled by default**: the existing training runner and frozen imported
donor are unchanged. It grants no resource lease, permit or model promotion.

- An admitted caller explicitly creates `FrozenMatrixCache(store, device=..., dtype=..., allowance=...)` and enters `frozen_cache_scope(cache)` around forward.
  The existing custom autograd pager uses a weak reference for backward, so
  it does not save a weight tensor or extend the cache's lifetime. With no
  cache, or a fully closed cache, the original verified materializer is used.
- Allowance is a live **additional payload budget in bytes**, supplied by the
  resource owner; it is not total or free VRAM. Reserve separately for all
  concurrently admitted transient materialization, activation, gradients,
  optimizer, contexts, workspaces, allocator slack and transfers. No default
  nonzero allowance is introduced. A shrink evicts eligible least-recently
  used entries; borrowed or unsettled entries are not evicted. If live
  payload exceeds the new budget, further admission is refused.
- Cache identity is the exact admitted store object/source digest, immutable
  matrix reference (tensor/expert/row range/shape/quantization), logical
  device and compute dtype in that process. Only immutable base slices are
  cached; mutable adapters/optimizer weights are never cached. A merged
  artifact or changed store requires a fresh cache after safe release.
  Never share this cache between processes, tenants or isolated GPUs.
- The existing store still verifies the original encoded bytes and stable
  shard identity on each hit, without re-dequantizing, copying a mapped
  encoded slice or transferring the decoded matrix again. Misses use the
  existing materializer and finite/shape checks. The exact existing slice
  content pins remain in place. This is not a new full-file attestation.
- CUDA stream retirement is a source implementation only. Actual GPU parity,
  event failure/retirement, multi-stream ownership, allocator/physical
  telemetry, safe release and pressure qualification are outstanding.
  Keep the cache disabled for live CUDA until reviewed qualification and
  controller integration. Use the same stream throughout a borrowed matrix
  operation. Do not bypass existing compute fences, thermal/RAM/disk guards,
  VM isolation or admission. Close only after operations settle; if close
  refuses, retain ownership and release safely through the existing supervisor.
- Stats are payload bytes, hits, misses, evictions, bypasses, live entries and
  pending completion entries; payload is not reserved or physically allocated
  VRAM. The GGUF store also counts exact encoded verification reads. Feed
  these through the existing Train resource monitor when the owner wires
  qualified runner admission; do not represent two physical GPUs as one heap.

CPU test command (from Training): `CUDA_VISIBLE_DEVICES='' python -B -m unittest -v alora.test_frozen_cache alora.test_gguf_store alora.test_paging`.
Use the existing CPU test artifact root and dependencies for the complete suite.
GPU forward/gradient and checkpoint/resume parity, data-matched update
throughput, automatic budget selection, pinned asynchronous transfer/prefetch,
qualified accelerated convolution/GDN fallback, durable tuning identity,
reload and separately qualified V100 placement remain acceptance work.
No performance claim is made from these source-level changes.
