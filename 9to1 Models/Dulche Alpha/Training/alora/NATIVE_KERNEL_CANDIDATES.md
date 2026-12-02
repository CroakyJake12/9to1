# Native Torch kernel candidates

Optional CPU-only source paths for the exact inspected Qwen4Exp native model. No third-party extension, hub download, dependency or GPU permission change. Default remains the existing reference. This is a candidate, not a claim of accelerated GPU execution.

`load_text_model(..., kernel_candidates=("causal_conv_left_pad", "gated_delta_joint_solve"))` opts in to one or both paths. The loader refuses this option on CUDA until the physical qualification, memory admission and supervisor policy are reviewed. Native implementation file SHA256 must match the pinned inspected source. Bind only private no-cache layer instances, with native fallback for cache, unrecognized kwargs and accelerate hooks. The selected options and bound layer count become part of the existing backend manifest/checkpoint identity; do not resume a checkpoint under a different identity. No production runner option yet.

- Causal grouped convolution: explicitly left-pad and avoid the unused right output tail; additional padding allocation can offset the benefit.
- Gated delta: one batched triangular solve over joined right-hand sides, preserving the sequential chunk-state recurrence. Additional concatenation/layout and autograd memory can offset the benefit.
- No claim of speedup until matched physical measurements; no optional extension admitted. Do not relax the existing reference policy.

CPU fixture: `OMP_NUM_THREADS=1 CUDA_VISIBLE_DEVICES='' python -B -m unittest -v alora.test_native_kernel_candidates`. For release, test actual pinned native tiny graph and reference output/input/adapter gradient parity, source/option identity and checkpoint/resume, padding/long context/memory pressure, stop/fallback, actual per-device CUDA capability/precision and existing thermal/RAM/VRAM guards. Only after owner receipt of the first converged build and coordinated admission, compare matched step wall time and peak transient memory, including backward. Keep default off until evidence and review. Heterogeneous execution is a separate gate.
