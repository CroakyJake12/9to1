"""Flash-Next native Strata full-resident cache payload accounting.

Source reviewed: strata-alora-mm-serving-20261126 e71ae4159960:
geometry.hpp, kernels/qsa.hpp, kernels/kv_q8.hpp, kernels/ngram.hpp,
core/session.cpp, core/layer.cpp. This is NOT the donor llama.cpp KV layout.
Only the fixed compiled Flash geometry and full-resident FP16/INT8 path are
represented. Elastic/streamed KV, verify rollback, graph scratch, cache arena
alignment, shared immutable RoPE and weights are not priced here. This
lower-bound receipt is not an admission decision or a recurrent runtime.
"""
import argparse
import json
from collections import defaultdict
from pathlib import Path
from recurrent_cache_plan import integer, audit_allocations

N_LAYERS = 48
QSA_INTERVAL = 4
KV_HEADS = 2
HEAD_DIM = 256
Q8_GROUP = 64
PAGE_CELLS = 4
INDEX_DIM = 128
INDEX_BLOCK = 4
QUERY_HEADS = 24
GDN_STATE_DIM = 128
GDN_V_HEADS = 48
GDN_CONV_CHANNELS = 10240
GDN_CONV_KERNEL = 4
PLE_HISTORY = 9 * 10240 * 4


def native_plan(context, depth, core_start, core_end, device, kv):
    context = integer(context, "context")
    depth = integer(depth, "depth")
    start = integer(core_start, "core_start", 0)
    end = integer(core_end, "core_end")
    # Require the actual PLE prelude (native layer-1 module) to run once.
    if not 2 <= start < end <= N_LAYERS:
        raise ValueError("core must follow the PLE prelude and stay in trunk")
    if kv not in ("int8", "fp16"):
        raise ValueError("only native fully resident INT8/FP16 accounting supported")
    if not isinstance(device, str) or not device.strip() or device == "HOST":
        raise ValueError("explicit non-host device placement required")
    pages = (context + PAGE_CELLS - 1) // PAGE_CELLS
    rows = pages * PAGE_CELLS * KV_HEADS
    if kv == "int8":
        qsa = {"k_q": rows * HEAD_DIM, "v_q": rows * HEAD_DIM,
               "k_scale": rows * (HEAD_DIM // Q8_GROUP) * 2,
               "v_scale": rows * (HEAD_DIM // Q8_GROUP) * 2}
    else:
        qsa = {"k_pool": rows * HEAD_DIM * 2, "v_pool": rows * HEAD_DIM * 2}
    qsa.update({"page_table": pages * 4,
                "idx_tail": (INDEX_BLOCK - 1) * INDEX_DIM * 4,
                "idx_dead": INDEX_DIM * 4,
                "idx_pooled": (context // INDEX_BLOCK + 2) * INDEX_DIM * 4,
                "idx_block_pos": 4, "step": 4 * 4, "attention_status": 4,
                "pos_dev": QUERY_HEADS * 4})
    gdn = {"gdn_state": GDN_STATE_DIM ** 2 * GDN_V_HEADS * 4,
           "gdn_conv": GDN_CONV_CHANNELS * (GDN_CONV_KERNEL - 1) * 4}
    entries = []

    def add(layer, p, family, nbytes, placement):
        entries.append({"layer": layer, "pass_index": p, "family": family,
                        "device": placement, "nbytes": nbytes})

    def layer_state(layer, p):
        if (layer + 1) % QSA_INTERVAL == 0:
            for family, nbytes in qsa.items():
                add(layer, p, family, nbytes, device)
            # These fixed-address sources are captured by per-layer CUDA graphs.
            add(layer, p, "host_step", 5 * 4, "HOST")
            add(layer, p, "host_pos", QUERY_HEADS * 4, "HOST")
        else:
            for family, nbytes in gdn.items():
                add(layer, p, family, nbytes, device)

    for layer in range(N_LAYERS):
        layer_state(layer, 0)
    add(1, 0, "ple_hist", PLE_HISTORY, device)
    add(1, 0, "ple_token_history", 3 * 4, "HOST")
    for p in range(1, depth):
        for layer in range(start, end):
            layer_state(layer, p)
    total = defaultdict(int)
    extra = defaultdict(int)
    for item in entries:
        total[item["device"]] += item["nbytes"]
        extra[item["device"]] += item["nbytes"] if item["pass_index"] else 0
    return {"backend": "strata-native-flash-full-resident",
            "context": context, "depth": depth, "core_start": start, "core_end": end,
            "kv": kv, "entries": entries, "payload_by_device": dict(total),
            "extra_payload_by_device": dict(extra),
            "qualification": "lower bound only; physical admission and parity unverified"}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--context", required=True, type=int)
    parser.add_argument("--depth", required=True, type=int)
    parser.add_argument("--core-start", required=True, type=int)
    parser.add_argument("--core-end", required=True, type=int)
    parser.add_argument("--device", required=True)
    parser.add_argument("--kv", required=True, choices=("int8", "fp16"))
    parser.add_argument("--allocation-trace", type=Path)
    args = parser.parse_args()
    plan = native_plan(args.context, args.depth, args.core_start, args.core_end,
                       args.device, args.kv)
    if args.allocation_trace:
        plan["allocation_audit"] = audit_allocations(
            plan, json.loads(args.allocation_trace.read_text()))
    print(json.dumps(plan, indent=2, sort_keys=True))


if __name__ == "__main__":
    main()
