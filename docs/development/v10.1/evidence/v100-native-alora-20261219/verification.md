# Native V100 production deployment and ALORA migration — 2026-12-19

**Status:** ACTIVE — both GPUs are natively available; ALORA is loaded on the V100 with the existing trained adapter, model identity, vision and tool calling preserved. Full Unreal Engine graphics-scene concurrency remains owner/UE6-gated and is not claimed.

## 1. Native configuration

| Device | PCI | Driver | State |
| --- | --- | --- | --- |
| RTX 5080 | `0000:01:00.0` | stock `nvidia` 595.99.02 | Available; no ALORA process on RTX; ALORA RTX unit inactive |
| Tesla V100-PCIE-16GB | `0000:05:00.0` | persistent signed `nvidia_rs` | Native host CUDA; bound persistently alongside RTX |

- Persistent boot/control services: `v100-native-bind.service` and `v100-native-telemetry.service` are active and enabled (system); `alora-mm-thunder-v100-20261218.service` and its independent `alora-mm-thunder-v100-guard-20261218.service` are active and enabled (user).
- Power/thermal/host-RAM guard is healthy: 165 W enforced limit, 75 °C warning / 80 °C stop, 8 GiB host `MemAvailable` floor. Telemetry is live at `127.0.0.1:19109`, not simulated; core temperature 31–38 °C during tests. Field 82 mirrors core temperature on this V100 and is not claimed as independent HBM telemetry.
- Stock HBM clock `v100_hbm_ndiv=0`; actual memory clock 877 MHz. The earlier 250 W / ndiv 82 draft installer was superseded by the canonical `tools/compute/` configuration and was not deployed.
- RTX memory during tests: about 3.5 GiB of 16 GiB used; 36 °C idle, 53 °C during the concurrent CUDA workload.

## 2. Preserved ALORA identity and migration

| Item | Value |
| --- | --- |
| Endpoint / model id | `qwen3.8-flash-next-alora-multimodal-rtx-20261128` (preserved) |
| Backend | native V100 `engine-v100b/strata` via Thunder/Dulche |
| GPU | `Tesla V100` / `physical_devices: ["v100"]` |
| Fixed adapter | `alora-multimodal-0dca10a9cb13` |
| Runtime selected-expert sidecar | `/home/jacob/.local/state/alora-mm-thunder-20261126/selected-experts.f32` |
| Base model | Qwen3.8-Flash-Next UD-IQ4_XS (unchanged) |
| Context | 524,288 tokens |
| Capabilities | `text`, `streaming`, `vision`, `tools`, `usage` |
| Port | `127.0.0.1:18501`; Dulche exposes it through `127.0.0.1:18740/v1` |
| Service memory | about 64.7 GiB current / 68 GiB high / 72 GiB max (host expert residency); V100 VRAM about 15.6 GiB of 16 GiB |

The previous RTX ALORA unit was stopped and remains inactive. RTX is on stock `nvidia`, and the V100 is on `nvidia_rs`. The V100 ALORA launcher verifies the model, packed experts, trained adapter, engine executable, vision reader and control runtime hashes before start.

## 3. Actual runtime verification

All requests went through the existing Dulche gateway (`18740/v1`) to the V100 service on port 18501. Raw response/timing files are retained alongside this report; see `verification.json` for exact fields.

| Workflow | Actual result | Measured timing |
| --- | --- | --- |
| Text | `V100 TEXT OK` | 27.6 decode tok/s; 47.2 prefill tok/s; 42 predicted tokens in 1.523 s; 2.85 s wall |
| Tool call emission | `get_surface_status({"surface":"files.search"})` emitted as a function call | 29.2 decode tok/s; 52.3 prefill tok/s |
| Tool-result continuation | `V10-ADD-032`, implementation complete, UI accepted | 25.9 decode tok/s; 67.0 prefill tok/s |
| Multimodal vision | Actual screenshot accepted and described (Files window, top toolbar, sidebar, search, folder list, Details panel) | 22.7 decode tok/s; 42.9 prefill tok/s; 125 prompt tokens (including 87 image tokens), 369 predicted |
| Concurrent RTX CUDA workload + V100 inference | RTX vector triad ran at 100% GPU, 251 W, 53 °C; V100 returned `V100 CONCURRENT OK` | RTX 6.924 s; V100 25.7 decode tok/s vs 27.6 tok/s standalone (~7% drop); V100 35 °C, 39 W, 165 W limit |

The vision limit was increased from 80 to 512 in a V100-local `vision_reader_512.py`, the server configuration, launcher pins and managed-serving registration. The 87-token screenshot was rejected under the migrated 80-token copy and succeeded after the fix; this prevents a silent multimodal regression on future restarts.

## 4. Persistent ALORA worker recovery

- Persistent instance: `35900d9cc67141fc8043aac6fb1679e1`; durable SQLite state remains at `/home/jacob/.local/state/9to1/alora/worker.sqlite3`.
- The worker and model were stopped/restarted during the V100 migration; the existing `alora-files-sharing-reaccept-20261218` task resumed from its persisted conversation and continued on the V100 (observed at step 99, using real `desktop_screenshot` / `desktop_crop` against the V100 multimodal endpoint).
- The RTX service was not left as a competing ALORA owner. RTX remains free for the RTX graphics workload.

## 5. Acceptance checklist

| # | Criterion | Verdict | Evidence |
| --- | --- | --- | --- |
| 1 | Both GPUs simultaneously available through native host CUDA | **PASS** | `lspci` drivers `nvidia` / `nvidia_rs`; actual RTX CUDA kernel and V100 ALORA CUDA inference |
| 2 | Real CUDA computation on both devices | **PASS** | RTX vector triad (`device=NVIDIA GeForce RTX 5080`); V100 text/tool/vision generation |
| 3 | ALORA loaded with correct trained adapter | **PASS** | Fixed adapter `alora-multimodal-0dca10a9cb13`; registry/service pin |
| 4 | Actual ALORA generation executing on V100 | **PASS** | V100 service process and successful responses/timings through the preserved model id |
| 5 | Text, multimodal and tool-calling workflows | **PASS** | Text answer, emitted tool call, tool-result continuation and actual screenshot vision response |
| 6 | Persistent ALORA agent recovery and continuation | **PASS** | Worker resumed persisted task after service/config restarts and advanced on V100 |
| 7 | Throughput, latency, VRAM, RAM, GPU utilisation, temperature, power | **PASS** | Table above; telemetry and guard status in `verification.json` |
| 8 | RTX 5080 remains available for Unreal Engine | **PASS** | RTX on stock `nvidia`; ALORA RTX unit inactive; RTX memory about 3.5 GiB used by desktop, no ALORA compute |
| 9 | Concurrent representative RTX graphics workload and V100 inference | **PARTIAL** | Representative RTX CUDA workload at 100% / 251 W / 53 °C ran concurrently with V100 inference at 25.7 tok/s vs 27.6 baseline. A full Unreal Engine graphics scene was not run; UE6 remains owner/licence/platform-gated. |
| 10 | Persistent configuration, restart recovery and rollback procedure | **PASS** | Enabled bind/telemetry/guard/V100 services; restart recovered ALORA; rollback is `/usr/local/lib/9to1-v100/v100_persist_rollback.sh` (returns V100 to VFIO and disables native services, leaving RTX untouched) |

## 6. Rollback

```sh
sudo /usr/local/lib/9to1-v100/v100_persist_rollback.sh
```

This disables the native V100 bind/telemetry integration, prevents the V100 native ALORA service from starting, unbinds `nvidia_rs`, returns `0000:05:00.0` to `vfio-pci`, and leaves RTX on stock `nvidia`. The preserved ALORA adapter, base model, task SQLite state and V100 configuration remain on disk for inspection and later re-admission. Stop the ALORA V100 user unit first if a running client must be released cleanly.

## 7. Remaining limits

- Full Unreal Engine concurrent graphics acceptance was not run; the concurrent test used a representative RTX CUDA workload and measured V100 inference.
- Independent HBM temperature is not available; field 82 mirrors core temperature on this V100, and no independent HBM claim is made.
- The preserved model identifier still contains `rtx-20261128` for client compatibility even though the backend now runs on the V100.
- The Dulche gateway indicates `gpu: Tesla V100`; the RTX desktop remains on stock `nvidia` for foreground workloads.
