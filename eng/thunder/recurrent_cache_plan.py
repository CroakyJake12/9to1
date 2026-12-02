"""CPU-side native qwen4exp recurrent cache layout and allocation receipt audit.

The input row byte sizes are measured/derived from the native allocator, not
estimated from parameter count. See llama-memory-hybrid-idx.cpp (K/V plus
indexer K), llama-memory-recurrent.cpp (F32 R/S and separate PLE history).
This checks payload only, not allocator padding, graph scratch, expert cache,
weights, or actual admission. No GPU, model load, or service operation.
"""
import argparse
import json
from collections import defaultdict
from pathlib import Path


def integer(value, name, minimum=1):
    if type(value) is not int or value < minimum:
        raise ValueError(f"{name} must be an integer >= {minimum}")
    return value


def cache_plan(spec):
    layers = spec["layers"]
    if not isinstance(layers, list) or not layers:
        raise ValueError("missing native layer layout")
    start = integer(spec["core_start"], "core_start", 0)
    end = integer(spec["core_end"], "core_end")
    depth = integer(spec["depth"], "depth")
    if not start < end <= len(layers):
        raise ValueError("invalid half-open core interval")
    cells = integer(spec["kv_cells"], "kv_cells")
    streams = integer(spec["kv_streams"], "kv_streams")
    seqs = integer(spec["sequence_capacity"], "sequence_capacity")
    if streams not in (1, seqs):
        raise ValueError("native KV stream count must be 1 or sequence capacity")
    rollback = integer(spec["rollback_slots"], "rollback_slots", 0)
    rec_rows = seqs * (1 + rollback)
    base = []
    for layer, entry in enumerate(layers):
        kind = entry["kind"]
        rows = entry["row_bytes"]
        device = entry["device"]
        if not isinstance(device, str) or not device.strip():
            raise ValueError("missing cache placement")
        if kind == "qsa":
            expected = {"k", "v", "indexer_k"}
            multiplier = cells * streams
        elif kind == "gdn":
            expected = {"r", "s"}
            multiplier = rec_rows
            if "ple" in rows:
                if layer >= start:
                    raise ValueError("PLE must execute in the prelude, not core/coda")
                expected.add("ple")
        else:
            raise ValueError(f"unknown qwen4exp cache family: {kind}")
        if set(rows) != expected:
            raise ValueError(f"layer {layer}: expected {sorted(expected)}")
        for family in sorted(expected):
            nbytes = integer(rows[family], f"{layer}.{family}") * multiplier
            base.append({"layer": layer, "family": family, "device": device,
                         "nbytes": nbytes})
    # One logical storage owner per (physical weight layer, pass, state family).
    # Prelude and coda run once; only the half-open core repeats.
    entries = [dict(item, pass_index=0) for item in base]
    for p in range(1, depth):
        entries.extend(dict(item, pass_index=p) for item in base
                       if start <= item["layer"] < end)
    totals = defaultdict(int)
    baseline = defaultdict(int)
    for item in entries:
        totals[item["device"]] += item["nbytes"]
        if item["pass_index"] == 0:
            baseline[item["device"]] += item["nbytes"]
    return {"depth": depth, "core_start": start, "core_end": end,
            "entries": entries, "payload_by_device": dict(totals),
            "extra_payload_by_device": {d: n - baseline[d] for d, n in totals.items()},
            "qualification": "payload only; no physical allocation/admission verified"}


def audit_allocations(plan, trace):
    """Audit actual native storage ranges, with canonical backing-buffer IDs.

    Buffer IDs must identify underlying storage, not tensor/view object IDs.
    Separate devices/buffers have separate address spaces. Extra unrelated
    allocations are excluded from the input; every planned owner is required.
    """
    def key(row):
        return (integer(row["pass_index"], "pass_index", 0),
                integer(row["layer"], "layer", 0), row["family"])
    expected = {key(row): row for row in plan["entries"]}
    seen = set()
    ranges = defaultdict(list)
    for row in trace:
        k = key(row)
        if k in seen or k not in expected:
            raise ValueError(f"duplicate or unexpected state owner: {k}")
        seen.add(k)
        want = expected[k]
        if row["device"] != want["device"]:
            raise ValueError(f"placement mismatch: {k}")
        buf = row["buffer"]
        if not isinstance(buf, str) or not buf.strip():
            raise ValueError(f"missing canonical backing buffer: {k}")
        offset = integer(row["offset"], "offset", 0)
        size = integer(row["nbytes"], "nbytes")
        if size < want["nbytes"]:
            raise ValueError(f"undersized state allocation: {k}")
        ranges[(row["device"], buf)].append((offset, offset + size, k))
    if seen != set(expected):
        raise ValueError(f"missing state owners: {sorted(set(expected) - seen)}")
    for group in ranges.values():
        group.sort()
        for left, right in zip(group, group[1:]):
            if left[1] > right[0]:
                raise ValueError(f"aliased mutable cache: {left[2]} and {right[2]}")
    return {"state_owners": len(seen),
            "qualification": "reported storage ranges disjoint; native parity unverified"}


def require_resume_depth(cached_depth, requested_depth):
    """Do not activate previously unfilled deep-pass histories mid-request."""
    if integer(cached_depth, "cached_depth") != integer(requested_depth, "requested_depth"):
        raise ValueError("depth change requires cache reset and prompt replay")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("layout", type=Path)
    parser.add_argument("--allocation-trace", type=Path)
    args = parser.parse_args()
    plan = cache_plan(json.loads(args.layout.read_text()))
    if args.allocation_trace:
        plan["allocation_audit"] = audit_allocations(
            plan, json.loads(args.allocation_trace.read_text()))
    print(json.dumps(plan, indent=2, sort_keys=True))


if __name__ == "__main__":
    main()
