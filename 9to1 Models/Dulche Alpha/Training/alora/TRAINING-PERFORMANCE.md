# Training performance and verified F32 materialization

Production ALORA source, not an experiment launcher. The existing admitted
TrainingSession and CheckpointPublisher now emit host monotonic wall-stage
durations and exact non-padding input / shifted supervised-target token
counts for each successfully sealed update. The immutable checkpoint evidence
record includes the per-stage profile; its envelope includes the measured
snapshot publication/verification duration and rates through that verified
snapshot. This window includes row validation and snapshot work, but excludes
final evidence publication/readback, control delivery, model reload and job
startup. These rates are not inference decode tokens/sec, GPU kernel time, or
full-job throughput. Software-only arithmetic updates have null token rates.
Existing unprofiled checkpoints remain valid; checkpoint snapshot/optimizer/RNG,
cursor, source identity and admission requirements are unchanged.

Stage times include existing waits, transfers and synchronization where those
naturally occur. They are host observations, not attributed accelerator
execution times. No new CUDA synchronization, allocation, dependency, device
selection, automatic model promotion or scheduler is introduced.

The production GGUFWeightStore now reuses the already fingerprinted private
owned F32 source copy when dequantization returns exactly the same data address,
shape, dtype and strides. The original source copy and hash, file identity
checks, finite-value test, layout and byte limits, fingerprint pins, and
conservative fallback are retained. Quantized and other non-identical decodes
still use their original owned conversion. The store exposes cumulative
host_copy_elided_bytes; returned arrays are private and writable, never a
memory map or a shared decoded cache. This avoids a provably redundant host
copy; it is not a measured end-to-end speedup.

Defaults: the host profile and exact F32 copy optimization operate within
the already-admitted CPU/reference execution path without new configuration.
No GPU cache, asynchronous DMA, optional accelerated convolution/GDN, mixed
device or reduced full-shard-verification setting is enabled by these changes.
The existing workflow pins every production Python source. Requalify the
new exact source/deployment via normal review; never overwrite an active
pinned trainer or bypass source/resume identity. An existing sealed checkpoint
is not permission to silently resume on a different pinned backend.

Remaining qualification: same-data real GPU forward/backward/optimizer parity,
checkpoint/reload and controlled end-to-end timing; connect immutable profile
observations to Train's monitor with per-device allocation/reservation,
cache/transfer/phase statistics and explicit unavailable values. W1 owns
device allocation/cache/kernel contracts and separate RTX/V100 placement.
Persist tuned settings only against a qualified exact model/architecture,
hardware/driver/runtime fingerprint, with invalidation and reference fallback.
No unqualified GPU performance run is authorized before first converged build
receipt. Preserve the existing safety gates and approved fallback.
