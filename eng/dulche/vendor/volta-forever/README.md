# Volta Forever in 9to1

The **Tesla V100** connection mode is an intentional maintained feature. It runs
the compatibility layer inside the isolated GPU VM. See [SPEC.md](SPEC.md) for
owner-authorised V6 requirements s2.B.c.iv.7–11, including mixed modern/V100
execution and its qualification gates.

## Provenance and immutable identity

| Item | Pinned identity |
| --- | --- |
| Upstream | https://github.com/nbald/volta-forever |
| Maintained fork | https://github.com/CroakyJake12/volta-forever |
| Fork branch | 9to1-v0.1.6 |
| Source tag and commit | v0.1.6, 3acad54248ed0954a6bf7a8dcd51202dda0cc1ed |
| Local source | source/, exact archive of the source commit, no local patches |
| Source archive SHA-256 | 6cef50b1d9ca4198f0955ae47cb0120200a2dbd663b355f58b87a343be6f6f38 |
| Tested binary | volta-forever-0.1.6-linux-x86_64.tar.gz |
| Binary archive SHA-256 | 5fd641fc8cdb0f83584206e5c0c799b977bbf9692d9cb63608ac5a71d45f75e6 |
| Release VERSION | 0.1.6 3acad54 |

[The machine-readable lock](../volta-forever.lock.json) retains separate source
and release hashes, file digests, symlink targets, licence details, requirement
IDs and scoped evidence. source-files.json also records executable bits. The
upstream release's VERSION names the pinned source commit prefix. The tested
binary was downloaded and verified, **not rebuilt locally**, so that provenance
is not a claim of a bit-for-bit reproduced release build.

Source licence and attribution are retained without alteration:
[source/LICENSE](source/LICENSE), [source/NOTICE](source/NOTICE), and
[source/crates/vf-tables/LICENSE](source/crates/vf-tables/LICENSE). Most source is
Apache-2.0; instruction tables are LGPL-2.1-only. NVIDIA libraries remain outside
this source directory and are installed from their authorised distribution.

## Verify and build

From the 9to1 root, verify the vendored files before using them:

~~~sh
python3 eng/dulche/vendor/volta-forever/verify.py
python3 eng/dulche/vendor/volta-forever/verify.py --release-root /absolute/path/to/volta-forever-0.1.6-linux-x86_64
~~~

The verifier checks exact file sets, hashes, symlink targets and source executable
bits. The Dulche deployment path also verifies the pin before packaging the
service lock. Runtime VM admission checks the installed release payload before
launching the managed worker.

For a source build, first read the retained
[source/AGENTS.md](source/AGENTS.md),
[source/INSTALL.md](source/INSTALL.md),
[source/LIMITS.md](source/LIMITS.md), and
[source/docs/guides/strata.md](source/docs/guides/strata.md).
Build in a separate worktree or copy so generated output cannot change the pin.
Upstream requires Rust 1.88+ and GCC. Its documented commands are:

~~~sh
scripts/build.sh
scripts/fetch-all.sh redist
scripts/build-forwarders.sh
scripts/vf doctor
cargo test --workspace
~~~

The physical V100 suite is tests/gpu/run.sh; scripts/package.sh creates a release
archive. Record compiler/toolkit identities, fetched library versions and hashes,
command results and generated artifact hashes in a new receipt. Never relabel a
locally built binary as the pinned upstream artifact.

## Runtime boundary

The service-owned inference settings API is GET/POST /inference/gpus. It
persists physical GPU UUIDs, an enabled flag and modern or tesla-v100-vm
connection mode. A revision is required for writes. Selection is intent;
availability and full-engine qualification are separate observations. Saving
while requests or maintenance own the engine is refused.

The modern card runs on its existing native backend. The V100 remains in its
isolated R580 guest and uses a process-local VF wrapper. The host driver and
global CUDA environment are not changed. Existing cooling, power, freshness,
memory and model-identity checks remain authoritative.

The existing pooled Inkling backend uses its own CUDA/RPC transport. A native
Thunder helper that assumes same-process CUDA device ordinals cannot address a
VFIO GPU across a VM. Neither that helper nor a passing ALORA kernel test is a
completed Thunder VM transport. The implementation record describes which route
is wired and which full-model and mixed-device gates are still open.

## Evidence and upgrades

Receipts in evidence/ state exactly the tested operations, physical GPU,
driver/runtime and source/build identity. The initial simple CUDA and matrix
tests passed. The actual production ALORA selected-expert CUDA 13 kernels also
passed an independent FP64 CPU comparison on the V100. A subsequent bounded base-model trial also matched all eight greedy output
token IDs on the V100 and RTX reference. See evidence/2026-11-28-native-generation.json
for its exact engine and context. These checks do not establish broad model/adapter
qualification, generic multi-GPU support, or an inference speed improvement.

The fixed Inkling CUDA/RPC route also completed a baseline-versus-VF comparison
across the RTX 5080 and VM V100. Both returned the final answer `READY`, the same
reasoning text and 34 completion tokens, with attributable dual allocations and
verified process/device release. See
[evidence/2026-11-28-mixed-inkling-generation.json](evidence/2026-11-28-mixed-inkling-generation.json).
Its exact recipe is admitted experimentally. The API exposes
`mixed_gpu.experimental_ready`, while broad `mixed_gpu.ready` and
`native_thunder.ready` remain false. Representative contexts, batching,
cancellation, worker loss/reconnection and native Thunder transport are separate
gates. The earlier eight-token reasoning-only prefix was retained as failed
acceptance evidence and does not grant admission.

The normal Dulche public API subsequently loaded that exact production recipe
with both physical devices selected at revision 1, generated a completed answer,
and restored its previous suspended state with verified release. The unrelated
CPU model remained loaded. See
[evidence/2026-11-28-production-acceptance.json](evidence/2026-11-28-production-acceptance.json)
for that separate integration check. The immutable desktop candidate still
awaits resolution of the running original app's existing close/save failure.

An upgrade requires all of the following:

1. Fetch an explicit upstream commit into the maintained fork; retain the old
   branch/commit and artifact for rollback.
2. Replace the vendored tree from that commit, retain notices, and record every
   local patch. Update source manifest, lock, donor register and artifact hashes
   together. Do not deploy a moving branch or latest URL.
3. Rebuild or independently verify the chosen artifact. Record how source and
   binary identities relate rather than assuming they match.
4. Invalidate affected qualification receipts and rerun the actual model and
   adapter on the V100 and selected mixed-GPU arrangement. Include error,
   cancellation, worker-loss, reconnect, resource and numerical comparisons.
5. Publish a new managed service release only after focused tests and admission
   checks pass. Retain the last qualified configuration for rollback.

Do not suppress unsupported-kernel refusals, remove the VM boundary or advertise
successful native/mixed qualification to make a setup screen appear complete.
