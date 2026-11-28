# GPU connection settings and pinned Volta Forever — 28 November 2026

## Owner authority and intent

The owner requested immediate implementation of V100 CUDA 13 compatibility,
a maintained fork/source pin in 9to1, multiple selectable GPUs, and two
connection modes in Inference Settings. The VM boundary and Volta Forever
are intentional architecture, recorded in V6 s2.B.c.iv.7–11 in both specification
documents and in [the source-adjacent requirement](../../eng/dulche/vendor/volta-forever/SPEC.md).
This record reports observed implementation and does not supersede those requirements.

## Source preservation

- Fork: https://github.com/CroakyJake12/volta-forever, branch 9to1-v0.1.6.
- Immutable source: v0.1.6 at 3acad54248ed0954a6bf7a8dcd51202dda0cc1ed.
- Complete unchanged source, licences, notices and executable-bit manifest are
  in eng/dulche/vendor/volta-forever/source and source-files.json.
- eng/dulche/vendor/volta-forever.lock.json records distinct source and binary
  identities. The pinned upstream release VERSION identifies 0.1.6 3acad54;
  its SHA-256 is 5fd641fc8cdb0f83584206e5c0c799b977bbf9692d9cb63608ac5a71d45f75e6.
- Verification of all 656 source entries and 54 extracted release entries
  passed on the development host. The release was not locally rebuilt.
- Public evidence receipts replace local home paths and physical GPU UUIDs with
  placeholders/digests. Full original receipts remain on the qualification host.

## Desktop and service implementation

The CUI route is **Atlas → My models → model Details → Performance →
Inference Settings · Connected GPUs**. Users can select multiple physical
devices and choose **Modern Generation** or **Tesla V100**, with the V100
description **Isolated in a VM; uses Volta Forever for maximum compatibility**.

The existing Dulche service owns GET/POST /inference/gpus. Settings use stable
physical UUIDs, exact revisions and idle-only admission. Polling preserves dirty
drafts; a rejected or stale save cannot acknowledge a different selection.
Runtime admission enforces selections at the next model start. Availability and
native/mixed qualification are shown separately from selection.

The V100 worker recipe verifies the immutable VF payload inside the existing
isolated guest, rather than altering the host's CUDA installation. Existing
power/cooling, memory, driver, process ownership and model identity checks remain
authoritative. Qualification must bind the exact model, adapter, engine,
physical devices, dependency builds and placement configuration.

## Validation checkpoint

| Gate | Observed result |
| --- | --- |
| Vendored source and extracted release integrity | Passed: 656 source entries, 54 release entries |
| Simple CUDA 13 kernel | Passed on V100 through VF; same executable without VF refused |
| FP32 and BF16-input GEMM | Passed exact expected outputs on V100 through VF |
| Actual production ALORA CUDA 13 kernels | Passed 24 FP64-reference parity comparisons, including production 2560×640/top-10 geometry, row mapping, unselected outputs and counters |
| Native ALORA kernel maximum absolute error | 2.68220901e-7; tiled/direct outputs bitwise equal |
| Desktop build and CUI interactions | Passed 6 cases; guarded serial net10.0 build |
| Backend tests and independent review | Passed 112 focused tests; reviewed UUID admission, dependency hashes, scoped qualification and VM process ownership |
| Actual native Flash full-model generation | Passed one bounded fixture after guest RAM increase to 8 GiB: all 8 generated token IDs exactly match RTX reference using identical 0.1.67 engine binary; initial 1700 MiB rejection retained |
| Native Thunder across modern GPU and VM V100 | Not qualified; native same-process CUDA helpers do not provide a VM transport |
| Mixed Inkling CUDA/RPC via VF | Candidate runtime integration; exact model qualification still required |
| Live service/native preview rollout | Service deployed at f8dd20f01; live status and GPU settings HTTP 200. Desktop 3b4531 immutable publish/approval passed; activation refused by existing cached Spaces close/save failure, original process preserved |

The initial full-model startup trial used a read-only SSHFS file share over the existing pinned
SSH session, avoiding a second copy of the approximately 94 GB model in the small
VM disk. It cleaned up the owned engine process and mount. No compatibility
refusal was suppressed and no thermal policy was relaxed. This trial is neither a
numerical full-model parity result nor a throughput comparison.

## Remaining acceptance work

Extend the successful short base-model greedy comparison to the actual ALORA
adapter, numerical outputs, supported contexts and request lifecycle cases. Qualify the selected mixed-device route with exact
model/engine/dependency identities, actual per-device work, context/batch limits,
cancellation, worker loss, reconnect and resource-pressure behavior. Persist the
result as scoped evidence; primitive/kernel passes cannot set generic runtime
readiness. Native Thunder cross-VM expert transport remains an explicit
implementation requirement.

Use the immutable deployment/lifecycle tools for the service and desktop.
Preserve live user state and the last qualified runtime if a candidate fails.
The adjacent README documents source builds, dependency updates and rollback.

## Integrated service checkpoint

Source and UI commits 790c39312 and 3b4531dcd are pushed. Backend commit
f8dd20f01 installed immutable service release
2ac82f426eba4f5341627f8eb32e8f0730796dfd5308b4e712a7f483e03a6410.
The live API reports both physical devices, both connection choices and explicit
VF setup/qualification requirements; it preserves automatic selections until
the user saves an explicit configuration.

The guarded RTX reference run for the same Flash model and CUDA 13 engine
completed eight greedy output tokens successfully. The bounded two-worker,
small-cache, file-streaming trial is a correctness reference, not a production
throughput comparison.

## Native generation result and VM resources

The V100 guest was enlarged from 2.5 GiB to 8 GiB with an exact RAM-only QEMU override
and 10 GiB QEMU cgroup limit, swap disabled. The dedicated VM retained its disk,
ports, physical UUID and R580 driver. A fresh independent guard observed the same
active-cooling policy before the former guard retired; the cold-start window
lasted 12.5 seconds within its 240-second bound. After rearm the 165 W limit and fresh
core/HBM telemetry were verified. The original failed import preflight and the
successful transition receipt are retained on the host.

The official Strata CUDA 13 engine 0.1.67, SHA256
46ea34650f416bb4ebbc4e93d07d0e08a57ecfcf86711454e6c92150fb56ca90,
then completed the same 17-token prompt and 8-token greedy continuation on the
VM V100 and the RTX 5080. All 8 output token IDs matched exactly. This was the
Qwen3.8-Flash-Next UD-IQ4_XS base model, context 256, without the ALORA adapter.
The guest engine and temporary read-only mount were removed after the test;
V100 application memory returned to 0 MiB. See the source-adjacent
[native generation comparison](../../eng/dulche/vendor/volta-forever/evidence/2026-11-28-native-generation.json).

This is a deliberately bounded correctness fixture. Its small expert cache,
two CPU workers and SSHFS file access expose heavy model I/O; those timings
must not be represented as a speed improvement or a production benchmark.
Native Thunder cross-VM execution and broad context/adapter qualification remain
separate requirements.
