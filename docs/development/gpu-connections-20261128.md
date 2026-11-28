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
| Backend tests and independent review | In progress at this checkpoint |
| Actual native Flash full-model generation | Session loaded and prompt kernels began; bounded guest process hit its 1700 MiB cgroup limit before a generated reply |
| Native Thunder across modern GPU and VM V100 | Not qualified; native same-process CUDA helpers do not provide a VM transport |
| Mixed Inkling CUDA/RPC via VF | Candidate runtime integration; exact model qualification still required |
| Live service/native preview rollout | Pending integration and managed lifecycle validation |

The full-model trial used a read-only SSHFS file share over the existing pinned
SSH session, avoiding a second copy of the approximately 94 GB model in the small
VM disk. It cleaned up the owned engine process and mount. No compatibility
refusal was suppressed and no thermal policy was relaxed. This trial is neither a
numerical full-model parity result nor a throughput comparison.

## Remaining acceptance work

Complete full-model generation and greedy/numerical reference comparisons on an
adequately resourced VM. Qualify the selected mixed-device route with exact
model/engine/dependency identities, actual per-device work, context/batch limits,
cancellation, worker loss, reconnect and resource-pressure behavior. Persist the
result as scoped evidence; primitive/kernel passes cannot set generic runtime
readiness. Native Thunder cross-VM expert transport remains an explicit
implementation requirement.

Use the immutable deployment/lifecycle tools for the service and desktop.
Preserve live user state and the last qualified runtime if a candidate fails.
The adjacent README documents source builds, dependency updates and rollback.
