# Dulche flexible inference — Basalt candidate (2026-12-09)

Status: source reference and integration design only. No runtime activation, benchmark, build or model download is authorised in this pass. Keep the active Strata development swarm and current integration branch unchanged. Benchmark at a suitable checkpoint after owner coordination.

## Donor custody
- Basalt upstream: https://github.com/jesdga95/basalt.git
- Candidate tag v0.7.2; peeled commit c696074aa19b348df8efcdf2ce5da31f3a61293e. The gitlink pins that exact original source; initialise it with git submodule update --init --recursive -- <path> in the candidate checkout. Preserve LICENSE and THIRD_PARTY_LICENSES; verify dependencies, model licences and redistribution obligations before packaging. If upstream code changes are required, maintain a fork in accordance with AGENTS.md. Do not ship a binary-only dependency.

## Integration boundary
- Extend the canonical Dulche dispatcher, managed factory and shared compute system; do not create competing schedulers, model registries or thermal policies.
- Basalt is a Thunder backend candidate for supported model architectures, artifact formats, hardware and required features. Initially gate selection to this branch and explicit candidate profiles; keep Strata available for other profiles. Keep Lightning and Volta compatibility modes unchanged.
- Discover model architecture, file format, quantisation, context limits, modality, tool protocol, available kernels, device capability, VRAM/RAM and supported speculative drafters. A model name alone is insufficient. Unsupported combinations report the reason. No silent model, device, provider or local/cloud switch.
- Use one canonical adapter contract for health, lifecycle, streaming, cancellation, token accounting, errors, model leases, and actual execution reporting. Basalt's OpenAI/Anthropic server interfaces are transport options, not a separate application-facing provider. Audit Strata-specific assumptions in ManagedInferenceEngineFactories.cs, ManagedInferenceEngineRequestSource.cs, StrataRawModelProvider.cs and StrataNativeWorker.cs before choosing the adapter design. Preserve shared scheduler admission and process ownership.
- Build a capability-based backend selection mechanism with measured profiles. Reuse a model instance across requests; tune batch admission, prefill, KV/cache precision, expert residency and speculative decoding subject to memory, quality, context and latency constraints. Keep validated tuning profiles keyed by backend revision, exact model artifact, device and workload; invalidate when inputs change. New architectures still require a compatible implementation; unknown models use an authorised compatible generic backend or report unsupported.
- Parallelise independent agent requests and preserve dependent tasks, interactive priority, cancellation, fairness and long-context admission. Never treat speculative draft tokens as delivered tokens. Do not assume the V100 can run Basalt; retain its separate compatible path. Do not allocate a device until canonical compute admission succeeds.

## Deferred checkpoint acceptance
- Stage a source-built candidate with reproducible donor/model pins and explicit rollback. Do not modify the live server, its ports or worker settings until the checkpoint is approved.
- Compare Strata and Basalt on the same model, comparable quality/quantisation, hardware, prompts and context. Record effective context, accepted output tokens/s, total wall-clock time including prefill, TTFT, per-stream throughput, aggregate throughput, p50/p95 latency, peak memory, thermals, tool-call correctness and task quality. Report draft acceptance separately.
- Benchmark 1, 2, 4 and 8 concurrent real coding/agent requests; include 8K, 32K and 64K contexts where admitted. Measure actual completed work, not only synthetic code or prefill. Reject OOM, regressions, unapproved fallbacks, thermal violations, tool corruption and starvation. Verify recovery and rollback before merging.

This branch records a donor pin and design only; no adapter implementation or performance qualification has been completed.

## Implementation status (2026-12-09, same branch)

The inactive-by-default Basalt adapter described above has now been implemented
in source (capability-based selection, canonical factory/scheduler/lifecycle,
streaming/tools/usage contracts, adaptive concurrency, and CPU-runnable
comparative benchmark tooling) and CPU-verified. No live GPU benchmark or
performance qualification has been performed; the deferred checkpoint
acceptance above still applies in full. See
`docs/development/dulche-basalt-handoff-20261209.md` for the implementation
record, limitations and next steps.
