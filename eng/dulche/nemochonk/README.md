# Mistral 5 Nano in Thunder on Linux

Use the local GSQ-RCO IQ3_S pack with the Strata 0.1.96 CUDA 13 NemoChonk engine.
This registration targets the existing Dulche Linux machine profile for the RTX 5080.
No weights, credentials, runtime or adapter are included. The installed Basalt NVFP4 path
cannot consume this file. An IQ3_S registration does not qualify a different quantisation.

## One-time setup

Install the matching Strata control, CUDA engine, tokenizer-serve directory and complete
NemoChonk-Nano-95B-A7B-Preview-GSQ-RCO-IQ3_S.gguf together with the usual
Dulche service and its pinned thermal runtime. From the checkout run

```sh
python3 -B eng/dulche/nemochonk/install.py --check
python3 -B eng/dulche/nemochonk/install.py
```

For a different directory, supply `--pack /absolute/path/to/…IQ3_S.gguf` to both commands.
The check hashes the pack and the required engine and tokenizer files. Registration uses
the same checks, private per-user files and Dulche's managed-serving registry. The previous
registry is retained next to the new profile. Keep the entire directory private.
A replacement requires `--replace`, an unloaded profile and a stopped verified guard.
No unit is enabled on login. The loopback port is 19063. Only Dulche should start the unit.

Choose **Mistral 5 Nano · IQ3_S** in 9to1. The on-demand profile uses a 32,768-token
window and the pack's prefix cache. The launcher uses the RTX UUID and exclusive
lifetime lease, requires real thermal data, refuses other compute jobs and requires
at least 52 GiB available system RAM and 9 GiB free GPU memory. It budgets 36 GiB for
host experts and sets the whole-card cap from current usage plus 6 GiB, bounded by the
board size less 3.5 GiB. Driver allocations and changes in desktop usage can vary.
The independent guard, service memory limit and no-swap setting stay in force.

## Local tuning, 28 December 2026

On a Core i9-14900K and RTX 5080, three 144-token text generations per setting through
Dulche used two alternating prose prompts, temperature zero and reasoning disabled.
Throughput is total generated tokens divided by the engine's combined decode time.
The samples are short. They do not predict long-context or tool execution speed.

| CPU expert threads | Tokens/s |
| --- | ---: |
| Automatic | 46.9 |
| 4 | 45.7 |
| 8 | 62.1 |
| 12 | 65.2 |
| 16 | 67.5 |
| 20 | 67.6 |

The default is **16**. Four more threads added less than 0.3% in this sample.
NCX schedules expert work across CPU and GPU while serving a single decoding slot.
Two simultaneous requests each generated 144 tokens, with 56.1 tokens/s combined
over 5.14 seconds including queue time. Their first tokens arrived after 0.60 and
2.98 seconds. Multiple function calls in one turn are supported. All actual tool
execution still goes through the application’s approval and scheduling rules.
