# Intended GPU architecture — owner requirement, 28 November 2026

This feature is intentional and must survive subsequent agent work. The VM
boundary and Volta Forever are maintained compatibility choices for Tesla V100.
Do not remove these choices because modern CUDA has a different native support
matrix, or mark a selected device as qualified from discovery alone.

Authority: owner request in the 28 November implementation session, incorporated
into both native V6 documents at **s2.B.c.iv.7–11**:

- [9to1 Specification V6](https://docs.google.com/document/d/1nOsqSQ408b48t2o1WKHJwui0mVYyWcXIzdeJLEZKKPI/edit)
- [9to1 Specification Latest](https://docs.google.com/document/d/1xI-XpVkjZ3gc4gJEttb6JPE3_-sJEc8ANzxIeRc3A-s/edit)

## s2.B.c.iv.7 — GPU connection modes

Inference Settings will let the user select the connected GPUs available to
inference and assign each one of two connection modes: **Modern Generation**,
using the appropriate supported native backend; or **Tesla V100**, described as
**Isolated in a VM; uses Volta Forever for maximum compatibility**. Multiple GPUs
may be selected together. Settings will persist stable physical device identities
and show connection, compatibility and qualification status, with per-device
memory limits and explicit allocation. Selecting a mode or detecting a device
alone will not mark it ready.

## s2.B.c.iv.8 — Intended V100 compatibility route

Tesla V100 inference through an isolated VM and Volta Forever is a maintained
product feature. The VM boundary and compatibility layer will be retained as an
intentional architecture choice, documented beside the source for future agents.
The managed runtime will verify the selected physical GPU, supported guest driver
and pinned compatibility build, own startup and cleanup, and surface setup or
connection failures. Unsupported kernels will remain explicit failures;
compatibility checks must not be removed to make startup appear successful.
Maximum compatibility is the design aim, not a guarantee that every CUDA operation
is supported.

## s2.B.c.iv.9 — Mixed-generation multi-GPU execution

Thunder will support qualified execution across selected modern GPUs and
VM-isolated Tesla V100 GPUs within one inference workload. A model-bound transport
will carry the required activations, routing and results across the VM boundary
while placement assigns each expert or tensor partition one execution owner.
The runtime will report actual per-device residency, memory reserves and work
performed, preserve exact model and adapter identity, and avoid double counting
or presenting separate VRAM allocations as one contiguous allocation. First-use
Optimise will compare eligible placements and transport costs. Disconnect,
cancellation or worker failure will stop or recover the affected request visibly
while preserving the last qualified configuration.

## s2.B.c.iv.10 — Maintained and pinned Volta Forever source

9to1 will retain a maintained fork or vendored source checkout of Volta Forever
with an immutable revision pin, upstream provenance, licence and attribution
notices, local patch history, build instructions and a reproducible artifact
manifest. The initial pinned source is nbald/volta-forever v0.1.6 at
3acad54248ed0954a6bf7a8dcd51202dda0cc1ed. The separately tested v0.1.6 Linux x86-64
tar.gz release has SHA-256
5fd641fc8cdb0f83584206e5c0c799b977bbf9692d9cb63608ac5a71d45f75e6;
source and binary identities must be recorded separately, with their build
relationship verified. This requirement and the known compatibility limits will
live alongside the source. Updates will use explicit pins, invalidate affected
qualification evidence and retain a rollback path.

## s2.B.c.iv.11 — Engine and multi-GPU qualification

Before a configuration is marked ready, qualify the actual Thunder engine and
full model generation on the V100 route, then on the selected mixed-generation
arrangement. Compare numerical outputs and greedy generation against a qualified
reference using the same model, quantisation and adapter; test supported context
lengths, batching, cancellation, worker loss, reconnection and resource limits.
Measure uncached prefill, decode throughput, latency and memory separately and
record physical devices, software revisions and relevant settings. A standalone
CUDA or matrix test establishes only the operations tested; it does not prove
full-model correctness, multi-GPU execution or a speed improvement.

## Implementation and acceptance

See [README.md](README.md) for source provenance and reproducible verification,
and [the implementation record](../../../../docs/development/gpu-connections-20261128.md)
for current capability and remaining acceptance work. Requirement text describes
the intended completed product; the implementation record describes observed
capability. Keep both distinctions explicit.
