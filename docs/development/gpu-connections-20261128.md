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
| Backend tests and independent review | Passed 122 focused tests; independent 29-test subset and review passed; actual fence reads are bound to the expected owner, and baseline/final-answer evidence is checked |
| Actual native Flash full-model generation | Passed one bounded fixture after guest RAM increase to 8 GiB: all 8 generated token IDs exactly match RTX reference using identical 0.1.67 engine binary; initial 1700 MiB rejection retained |
| Native Thunder across modern GPU and VM V100 | Not implemented or qualified; native same-process CUDA helpers do not provide a VM transport |
| Mixed Inkling CUDA/RPC via VF | Passed one exact completed-answer comparison: final READY, identical full response and 34 completion tokens, dual allocations observed, both releases verified. Experimental fixed recipe only |
| Live service/native preview rollout | Service f5c710f51 deployed and HTTP 200; production combined guard and experimental manifest installed. Desktop 3b4531 immutable publish/approval passed; activation refused by existing cached Spaces close/save failure, original process preserved |

The initial full-model startup trial used a read-only SSHFS file share over the existing pinned
SSH session, avoiding a second copy of the approximately 94 GB model in the small
VM disk. It cleaned up the owned engine process and mount. No compatibility
refusal was suppressed and no thermal policy was relaxed. That initial 2.5 GiB trial stopped at its memory limit before generation; it is
not the later successful 8 GiB parity fixture and does not establish throughput.

## Remaining acceptance work

Extend the successful short base-model greedy comparison to the actual ALORA
adapter, numerical outputs, supported contexts and request lifecycle cases. Extend the completed fixed Inkling mixed-device fixture to actual per-device work
profiling, representative context/batch limits, cancellation, worker loss,
reconnect and resource-pressure behavior. Keep exact model/engine/dependency
identities and scoped evidence; primitive/kernel passes and one completed
fixture cannot set generic runtime readiness. Native Thunder cross-VM expert
transport remains an explicit implementation requirement. The
[native transport feasibility record](native-thunder-vm-transport-20261128.md)
pins the relevant production interfaces, all three routing layouts and the
remaining implementation gates.

Use the immutable deployment/lifecycle tools for the service and desktop.
Preserve live user state and the last qualified runtime if a candidate fails.
The adjacent README documents source builds, dependency updates and rollback.

## Initial service deployment

Source and UI commits 790c39312 and 3b4531dcd are pushed. Backend commit
f8dd20f01 installed immutable service release
2ac82f426eba4f5341627f8eb32e8f0730796dfd5308b4e712a7f483e03a6410.
At that initial checkpoint the live API reported both physical devices and
connection choices, with VF setup/qualification requirements. Automatic
selection was retained until the explicit revision 1 save recorded below.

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
The owned guest engine process and temporary read-only mount were removed after the test;
V100 application memory returned to 0 MiB. See the source-adjacent
[native generation comparison](../../eng/dulche/vendor/volta-forever/evidence/2026-11-28-native-generation.json).

This is a deliberately bounded correctness fixture. Its small expert cache,
two CPU workers and SSHFS file access expose heavy model I/O; those timings
must not be represented as a speed improvement or a production benchmark.
Native Thunder cross-VM execution and broad context/adapter qualification remain
separate requirements.

## Completed mixed-device fixture and production integration

Backend commit f5c710f51 is deployed as immutable service release
022d837451cc6920e0f97d7ebc5a3c664fed2a7518d41f9f8962dfa0d6a3e5cb.
The fixed Inkling-2-Mini UD-Q4_K_XL model, SHA-256
e64276656f072e9b2197a61723667cbdb71da66a716ffd966e572c21088f3cd3,
was tested with the existing CUDA/RPC build and identical placement/dependencies
with and without VF. Both generated the final answer `READY`, identical reasoning
and 34 completion tokens, with finish reason `stop`, observed dual allocations
and verified host/guest release. The configured context capacity was 32768; the
short prompt does not qualify that entire context range.

| Single-fixture measurement | Baseline | Volta Forever |
| --- | ---: | ---: |
| Verified HTTP readiness | 26.606 s | 27.502 s |
| Completion request | 0.978 s | 0.999 s |
| Completion tokens | 34 | 34 |

These one-shot measurements establish no speed improvement. The earlier v3
eight-token reasoning-only prefixes remain retained but were rejected as final
answer acceptance. The v4 harness binds the actual baseline recipe before
launch, requires the expected nonempty final answer and stop reason, and refuses
changed output, missing dual allocations or unverified cleanup.

The [public comparison receipt](../../eng/dulche/vendor/volta-forever/evidence/2026-11-28-mixed-inkling-generation.json)
retains exact source/model/build/output hashes and limited scope. The private
production source uses the same fingerprint, a private exact guest CUDA 12
dependency snapshot, and the separately verified production guard. Its former
manifest was backed up and the existing 86400-second lifetime bound preserved.
The new combined guard retains both independent RTX and V100 guards, their
unchanged policies, a systemd watchdog, and exact default-state shutdown helpers.
The original guard processes remain active.

The API exposes `mixed_gpu.experimental_ready=true` for this recipe while
`mixed_gpu.ready=false` and `native_thunder.ready=false` remain explicit. Selection
is persisted separately from these qualification claims. No host driver or
global CUDA installation was changed.

The V100 RAM profile is also retained by commit 3c946069f. Its 23 focused tests
and live read-only registration check passed. This preserves the 8 GiB VM
configuration on the validated recovery path; it does not rearm the completed
thermal cold-start window or claim automatic coldboot under an external guard.

## Desktop activation boundary

The new self-contained desktop candidate uses UI commit 3b4531dcd and passed its
immutable runtime approval. The original process refused its normal managed
close because of the existing saved-Chat-in-Space error. Its failed shutdown
task remains cached, so another normal close does not start a fresh save attempt.
No forced exit or original-profile edits were performed.

A persisted-profile backup completed: 57 SQLite databases were copied through
the online backup API, reopened and quick-checked; 295 file/link entries
(108290209 bytes) had their saved hashes verified. Each database backup is
transaction-consistent, not one atomic cross-database snapshot. Unknown
in-memory drafts and external symlink targets are not covered. The managed
preview recovery gate still requires a decision before terminating the running
original process. The immutable candidate and exact recovery evidence remain
ready for that handoff.

## Explicit selection and legacy registration migration

The live GET/POST settings round trip now persists revision 1 with both physical
devices enabled: RTX 5080 as `modern`, V100 as `tesla-v100-vm`. Both are available,
and the setting applies at the next model start. The experimental fixture status
is separate from broad qualification. The previous automatic view and the exact
installed selection are retained privately for review.

The older suspended ALORA registration used an ordinal without an explicit UUID.
To preserve admission under saved selections, its text/vision environments now
pin the RTX UUID through a separate immutable config and copied launcher. Only
the four source/launcher registration paths/hashes and an exact ExecStart
drop-in changed. The original source, launcher, registry and unit files were
backed up. Apply held the shared physical/lifecycle locks, rechecked idle
ownership and used a hash-bound registry replacement; no model or app was
started, stopped or restarted by that migration. The qualified CPU vision reader
remains CPU-only. Its independent 70 GiB free-disk launch floor is preserved;
approximately 60.5 GiB was free at inspection, so that older registration still
has its pre-existing disk gate. The newer RTX-only registration already carried
the required physical identity.

## Final public API acceptance

After installing the scoped production manifest and saving GPU revision 1, one
bounded request exercised the normal Dulche API: resume the previously
suspended pooled model, generate a completed final answer, then suspend it
again. The actual launch record retained revision 1 and exactly the two saved
physical UUIDs. Model readiness took 27.570 seconds; the broker returned `READY`
with finish reason `stop` and two completion tokens. This broker response is a
separate integration check from the direct 34-token baseline/VF equality fixture.

The final state is suspended, both physical release checks passed, all retained
and combined guards remain verified, and the previously loaded CPU model is
still loaded. See the [public production receipt](../../eng/dulche/vendor/volta-forever/evidence/2026-11-28-production-acceptance.json).
The GPU source/service/settings work is active. The desktop candidate remains
prepared and blocked at the original app's close decision described above.
