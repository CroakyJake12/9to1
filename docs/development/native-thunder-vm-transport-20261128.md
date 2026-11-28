# Native Thunder transport to the V100 VM — feasibility record

**Status: NOT IMPLEMENTED. No native cross-VM full-model qualification or proven
inference speedup is claimed.** This records a bounded next implementation
candidate: execute the existing ALORA selected-expert replacement on the V100,
while the native base-model engine remains on the host. The separate
llama.cpp/Inkling CUDA/RPC experiment does not implement this native interface.

## Source identity and existing evidence

Inspected checkout: `strata-alora-mm-serving-20261126`, branch
`thunder/alora-mm-serving-20261126`, HEAD
`e71ae41599601632f67f02a94615ccf808c88b4a`.

The inspected working tree is not identical to that commit:
`engine/include/strata/core/alora_merged.hpp` has an uncommitted
`alora_merged_apply_rows` declaration and non-CUDA stub. Its SHA below
matches the header used in the recorded kernel test. The five other implementation
and test paths listed here had no scoped working-tree modifications at inspection.

| Path relative to that checkout | Relevant behavior |
| --- | --- |
| `engine/include/strata/core/alora_merged.hpp` | Public load, apply, mapped-row apply, unload and report interfaces; explicitly one CUDA device / serial serving. |
| `engine/src/kernels/cuda/alora_merged.cu` | Actual FP32 replacement kernel, bounded sidecar loader, device allocations, routing and execution counters. |
| `engine/src/core/verify.cpp` | Decode/verification replacement immediately before native router weighting and combine. |
| `engine/src/prefill/prefill.cpp` | Group-mapped prefill and layer-major expert-row replacement, before combine or scatter. |
| `engine/src/program/generate.cpp` | Sidecar loading before native weights and expert-cache sizing. |
| `engine/tests/cuda/alora_merged_parity.cpp` | Production-kernel parity entry point. |

The [preserved kernel receipt](../../eng/dulche/vendor/volta-forever/evidence/2026-11-28-native-alora-kernel.json)
records an unchanged production CUDA translation unit and test compiled with
CUDA 13.0.88, `compute_75` PTX, and shared cudart. It ran successfully
inside the isolated V100 VM through pinned Volta Forever v0.1.6. There were
24 FP64-reference comparisons, including real 2560/640 reduction sizes, top-10
routing, all three layouts, tile-boundary cases, counters, and unchanged
unselected outputs. Exit code was 0; maximum absolute error was
`2.68220901e-7`. The bounded test took approximately 0.425 seconds;
that is not an inference-throughput measurement.

Reproduction identities from that receipt:

| Artifact | SHA-256 |
| --- | --- |
| Production CUDA source | `b16f6d58ed723cc23f8dadc77a1df5b9ace091744c8502ae16ecea2e82389935` |
| Parity test source | `0e49a5cfb04bfcb6de6cd046a08f1c1ea0b3696deaebb1aa2943f2309994c605` |
| Working-tree public header | `15f29c43e03c9561c87ab443b4ef2bf3c2653d38523d8b3da6927e25a59a860d` |
| Tested executable | `3004f06ef1dd516bcfaa2480a2632417bd2cb6300d833e7aa3134cbf675cedd2` |

The receipt establishes compatibility and numerical behavior of this selected
FP32 kernel with synthetic inputs. It does not establish execution of the trained
sidecar through a VM transport, quantized base-model kernels, full-model output
parity, or general CUDA 13 support.

## Bounded architecture candidate

The existing loader owns exactly one selected expert per each of 48 layers.
Its three FP32 matrices per expert require
`48 × 3 × 2560 × 640 × 4 = 943,718,400 bytes` (900 MiB), plus
80 KiB projection scratch and small counters. A guest worker could retain this
sidecar without copying the roughly 90 GB base model into the VM. This is an
architecture inference from the loader, not a measured remote implementation.

The host would retain base-model attention, routing, ordinary expert execution,
native combine, and the authoritative request lifetime. A versioned, bounded
transport would transfer selected FP32 input rows and explicit routing metadata
to the guest, then return complete unweighted expert rows for replacement.
Host CUDA pointers and streams cannot be sent as meaningful guest addresses.

All three existing layouts are required:

| Layout and call site | Input/output contract that must survive transport |
| --- | --- |
| Decode/verification: `verify.cpp` calls `alora_merged_apply` | `ids[T,K]`, no slot map, inputs `x[T,N]`; replace only the selected expert's `parts[t*K+k,N]` row before router weighting. |
| Group-mapped prefill: `prefill.cpp` calls `alora_merged_apply` | Preserve `ids` and `slot_dev`; destination is `slots[t*K+k]` in `Dm`, not the token-major ordinal. |
| Layer-major prefill: `replace_alora_group` calls `alora_merged_apply_rows` | One explicit expert and contiguous output group; `row_tokens` indexes original layer inputs. Preserve the group's output offset and replace before scatter. Unselected experts remain no-ops. |

A transport must not silently fall back to the unadapted base expert when a
selected replacement is required.

## Required ordering, identity and failure gates

- **Ordering:** wait for the producing host stream before staging input rows;
  use bounded buffers with explicit request/layer/layout identities; complete
  guest work before acknowledging results; enqueue verified result copies before
  the host combine/scatter consumes them. Cancellation must retire in-flight
  work before buffers are reused. The current global expert state and scratch
  are serial-serving state, not a thread-safe concurrent worker contract.
- **Bounds and numerical behavior:** preserve FP32 inputs and unweighted outputs,
  destination maps, selected-row counts and unchanged unselected rows. Validate
  framing, integer products, geometry, token/row limits and finite values before
  allocation or copying. Never accept truncated or partial replacement outputs.
- **Model/adapter identity:** retain sidecar and source-shard hashes, geometry,
  expert IDs, kernel/build hashes, VF payload/dependency/driver pins, and stable
  physical GPU identity across guest boots. The current loader only accepts
  48 layers, 512 experts, hidden size 2560 and FF size 640, with exactly one
  selected expert per layer. It pins base identity
  `4a6a3aa5010d91cb55ba0cf7668cbc4375fe81eaabf869e226821fca8a5dfc56`
  and adapter identity
  `146447802a4f720952f5124a0b622c9c71b088153f8645dd63b9270c40a8262d`
  for the 466-update multimodal release. Updating these identities requires new
  artifact review and qualification; changing a label cannot make a different
  adapter compatible.
- **Lifecycle and failure:** use the existing owned VM and authenticated transport
  boundary, independent thermal guards, physical lifetime claims and durable
  failed-release fences. Timeouts, worker loss, stale identities, malformed maps,
  CUDA errors or failed validation must propagate as request/runtime failure.
  Prove both sides released their allocations before clearing admission.
- **Existing refusals stay:** the native ALORA path explicitly rejects unsupported
  same-process peer GPU execution, FP16 expert outputs and extra down scales.
  This proposed VM worker does not justify removing those checks or presenting
  separate GPUs as one contiguous memory pool.

## Acceptance and performance limits

Before enabling a native VM route, compare complete model outputs against the
same local native model and trained sidecar. Cover all three layouts,
representative contexts, batching within the supported serial contract,
cancellation, worker loss/reconnect, identity changes and verified cleanup.
Record both physical GPUs' actual participation and end-to-end timing under the
unchanged guard policy.

The current engine materializes ordinary base expert outputs before replacing
the selected rows. Simply moving that later replacement to the V100 adds staging
and transport costs without eliminating the preceding base computation. Moving
the sidecar may release host VRAM, but neither acceleration nor a favorable
latency tradeoff has been demonstrated. Avoiding duplicate work or overlapping
execution would require additional scheduling changes and separate correctness
evidence. Preserve **NOT IMPLEMENTED / NOT QUALIFIED** for native cross-VM
Thunder until that implementation and acceptance evidence exist.
