# V100 coordination handoff — Native Compute owner (2026-12-09)

From: Fluid Inference integration lane (`private/dulche-basalt-qualification-20261209`).
To: current Native Compute owner (nvdriver lab / Dulche V100 authority).
Status: **request only. Nothing below was touched, started, stopped or reconfigured
by this lane.** No sudo, no host driver change, no guard override, no thermal
exception was used or is requested.

## Verified live state at handoff (this lane, read-only)

- PCI `0000:05:00.0` Tesla V100-PCIE-16GB is bound to `vfio-pci`.
- QEMU lab VM `nvdriver-lab` was running (PID 597127) at assignment and at
  this lane's early verification, with the V100 passed through. At the
  lane's final check (later same evening) no QEMU process was present; the
  V100 remained bound to `vfio-pci` and the monitor remained active. This
  lane did not interact with, signal or stop the VM at any point — the
  change of state is recorded for the owner to attribute, not claimed.
- User monitor `9to1-v100-native-monitor` is running and reporting
  "native sensor unavailable; no compute admitted".
- Lab qualification record (`~/.local/state/9to1-nvdriver-lab/QUALIFICATION.md`,
  sessions 3–13): physical CUDA passed in the VM on the experimental driver
  (llama.cpp Qwen 0.5B 355 tok/s gen; Qwen4-35B-A3B partial offload coherent),
  power measured + cap enforcement verified, kill/restart recovery verified,
  max core temp observed 46 °C. **HBM (memory) temperature is NOT implemented
  on the experimental driver**: PMU-mediated TEMP copy-out class/record format
  still being identified (Therm group classes 0x22–0x25 located in session 13;
  group builders still deep). Stock guest did show real HBM temperature
  (28 °C idle → 42 °C FMA), so the sensor exists under the stock driver.
- Workstream D (native host dual-GPU) and E (deployment) are plans only; no
  host driver was installed by the lab.

## What this lane needs from the Native Compute owner

Exclusive, authorised, continuously monitored custody of the V100 for Dulche
benchmarking, specifically:

1. An authorised guest endpoint (or host-native endpoint) under your custody
   where this lane may run its own Volta-compatible backend workload without
   disturbing the lab VM, disk, driver, broker, monitor or power state —
   i.e. a handoff window, not a repurposing. This lane will not terminate
   the lab VM or reuse its disk/driver state.
2. Genuine continuously monitored HBM + core temperature and power, with the
   existing limits enforced fail-closed: 165 W max, 75 °C warm / 80 °C
   absolute, invalid or stale sensors refuse admission. If HBM telemetry is
   unavailable on the experimental driver, say so plainly and either (a) keep
   admission closed, or (b) confirm a separately qualified stock-driver
   isolated guest route under your ownership with the same safeguards
   verified end-to-end (fresh telemetry, thermal guard active, exclusive
   custody). Option (b) is acceptable only under your confirmation; this
   lane will not treat it as a bypass.
3. Workload admission confirmation: expected VRAM/context budget per worker
   on the V100 for the Volta backend lane (separate endpoint; ≥65536 tokens
   per worker is the owner floor and must not be shrunk).

## What this lane will do once custody is demonstrated

- Benchmark the compatible Volta backend (Strata/Thunder llama.cpp path,
  sm_70; Basalt is Blackwell-only and will never be pointed at the V100)
  with the same model quality and ≥65536 context/worker, measuring actual
  accepted output tokens over wall time, per-worker and aggregate.
- Run combined concurrent RTX (Basalt, managed) + V100 (Volta) sustained
  output through the backend-independent dual-endpoint planner already
  prepared on this branch (`plan_endpoints` + `endpoint_topology`), with
  independent per-device budgets and no silent model substitution.
- Protect the RTX baseline (qualified 8×65536 Basalt candidate) and system
  RAM; stop on any guard refusal.

## Until then

The V100 endpoint remains reported **blocked** in this lane's topology
("native sensor unavailable, no compute admitted"), no V100 load is
launched, and all independent RTX/Phase-2 work continues. Dual-endpoint
scheduling is prepared and CPU-tested with fake endpoints, labelled as such.
