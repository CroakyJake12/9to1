"""Read-only diagnostics of sealed Q45LOOP1 adapter history; no GPU, training, or data labels."""
import argparse
import hashlib
import json
import math
import struct
import zipfile
from pathlib import Path

ROUND2 = "8f3c9db131d5f240b0801e46606bee6727c6a69294cff0d6be0d7b0b3485f529"
HEADER = struct.Struct("<8sIIII64s")
NAMES = ("g_state", "g_delta", "entry_a", "entry_b")

def require(ok, message):
    if not ok:
        raise ValueError(message)

def sha(data):
    return hashlib.sha256(data).hexdigest()

def strict_json(raw):
    def pairs(items):
        result = {}
        for k, v in items:
            require(k not in result, "duplicate JSON key")
            result[k] = v
        return result
    def bad(_):
        raise ValueError("nonfinite JSON")
    return json.loads(raw, object_pairs_hook=pairs, parse_constant=bad)

def canonical_sha(data):
    return sha(json.dumps(data, sort_keys=True, separators=(",", ":"), allow_nan=False).encode())

def read_artifact(path, digest, size):
    p = Path(path)
    require(p.is_absolute() and p.resolve(strict=True) == p and p.is_file(), "noncanonical artifact")
    require(type(size) is int and size > 0 and p.stat().st_size == size, "artifact size mismatch")
    raw = p.read_bytes()
    require(len(raw) == size and sha(raw) == digest, "artifact digest mismatch")
    return raw

def unpack_native(raw):
    require(len(raw) >= HEADER.size, "short header")
    magic, width, hc, rank, passes, anchor = HEADER.unpack_from(raw)
    require(magic == b"Q45LOOP1" and width == 10240 and hc == 4 and 1 <= rank <= 32 and 2 <= passes <= 4, "unsupported native geometry")
    require(anchor == ROUND2.encode(), "wrong Round2 binding")
    shapes = ((passes-1,hc), (passes-1,hc), (rank,2*width), (width,rank))
    pos = HEADER.size
    out = {}
    for name, shape in zip(NAMES, shapes):
        size = math.prod(shape)*4
        data = raw[pos:pos+size]
        require(len(data)==size, "truncated tensor")
        vals = tuple(x[0] for x in struct.iter_unpack("<f", data))
        require(all(map(math.isfinite, vals)), "nonfinite tensor")
        out[name] = (shape, data, vals)
        pos += size
    require(pos == len(raw), "trailing bytes")
    return out, (width, hc, rank, passes)

def decode_meta(x):
    if not isinstance(x, dict):
        return x
    if set(x) == {"map"}:
        result = {}
        for k,v in x["map"]:
            require(k not in result, "duplicate snapshot mapping key")
            result[k] = decode_meta(v)
        return result
    if set(x) == {"list"}:
        return [decode_meta(v) for v in x["list"]]
    if set(x) == {"tuple"}:
        return tuple(decode_meta(v) for v in x["tuple"])
    if set(x) == {"tensor"}:
        require(type(x["tensor"]) is int and x["tensor"] >= 0, "invalid tensor index")
        return x
    raise ValueError("unsupported snapshot encoding")

def inspect_receipt(receipt, expected_identity=None):
    import io
    require(receipt["schema"] == 1, "receipt schema")
    ck = receipt["checkpoint"]
    ckraw = read_artifact(receipt["path"], ck["sha256"], ck["size_bytes"])
    ad = receipt["adapter"]
    require(ad["round2_checkpoint_sha256"] == ROUND2, "wrong receipt anchor")
    adraw = read_artifact(ad["path"], ad["sha256"], ad["size_bytes"])
    tensors, geometry = unpack_native(adraw)
    with zipfile.ZipFile(io.BytesIO(ckraw)) as z:
        members = z.namelist()
        require(len(members) == len(set(members)), "duplicate archive member")
        require(z.testzip() is None, "checkpoint CRC failed")
        snapshot = strict_json(z.read("snapshot.json"))
        m = decode_meta(snapshot["snapshot"])
        require(m["kind"] == "frozen-round2-loop-training" and m["purpose"] == "real_training" and m["failed"] is False, "checkpoint is not a successful training snapshot")
        ident = m["identity"]
        require(ident["round2_checkpoint_sha256"] == ROUND2 and ident["round2_steps"] == 502, "wrong training anchor")
        require(canonical_sha(ident) == receipt["identity_sha256"], "identity digest differs")
        if expected_identity is not None:
            require(ident == expected_identity, "cross-run identity mismatch")
        cfg = ident["config"]
        require((cfg["hidden_size"]*cfg["hc_count"],cfg["hc_count"],cfg["rank"],cfg["max_passes"]) == geometry, "config/adapter geometry mismatch")
        step = m["completed_updates"]
        require(type(step) is int and step >= 0 and step == receipt["completed_updates"] == m["sampler_cursor"], "update/cursor mismatch")
        schedule = ident["depth_schedule"]
        require(bool(schedule) and all(type(d) is int and 2 <= d <= geometry[-1] for d in schedule), "invalid depth schedule")
        counts = {str(d):0 for d in sorted(set(schedule))}
        for i in range(step):
            counts[str(schedule[i%len(schedule)])] += 1
        require(m["depth_updates"] == counts and sorted(receipt["trained_depths"]) == sorted(int(k) for k,v in counts.items() if v), "depth counts mismatch")
        timings = m["update_seconds"]
        require(len(timings) == step and all(type(v) in (float,int) and math.isfinite(v) and v > 0 for v in timings), "invalid update history")
        require(set(m["adapter"]) == set(NAMES), "unexpected adapter parameter set")
        refs = []
        for name, (shape, data, vals) in tensors.items():
            index = m["adapter"][name]["tensor"]
            require(index < len(snapshot["tensors"]), "bad tensor index")
            refs.append(index)
            descriptor = snapshot["tensors"][index]
            require(descriptor["dtype"] == "float32" and descriptor["shape"] == list(shape) and descriptor["bytes"] == len(data), "snapshot tensor descriptor differs")
            require(z.read(f"tensors/{index:05d}.bin") == data, "native export and snapshot tensor differ")
        require(len(set(refs)) == len(NAMES), "aliased adapter refs")
    return {"step":step,"identity":ident,"checkpoint_sha256":ck["sha256"],"adapter_sha256":ad["sha256"],"tensors":tensors,"timings":timings,"depth_counts":counts}

def stats(current, origin, previous):
    require(len(current)==len(origin)==len(previous) and len(current)>0,"parameter length changed")
    n=len(current)
    rms=lambda xs: math.sqrt(math.fsum(v*v for v in xs)/n)
    return {"elements":n,"rms":rms(current),"rms_delta_from_initial":rms(x-y for x,y in zip(current,origin)),
            "rms_delta_from_previous":rms(x-y for x,y in zip(current,previous)),
            "max_abs":max(map(abs,current)), "changed_from_initial":sum(x!=y for x,y in zip(current,origin)),
            "changed_from_previous":sum(x!=y for x,y in zip(current,previous))}

def audit(receipt_paths, progress_path):
    require(bool(receipt_paths), "no checkpoints")
    expected=None
    initial=previous=None
    records=[]
    for p in sorted(receipt_paths):
        r = inspect_receipt(strict_json(Path(p).read_bytes()), expected)
        if expected is None:
            expected=r["identity"]
        require(r["step"]==len(records),"checkpoint series is missing, duplicated, or unordered")
        curr={k:v[2] for k,v in r["tensors"].items()}
        if initial is None:
            initial=curr
        groups={k:stats(curr[k],initial[k],(previous or initial)[k]) for k in NAMES}
        for k in ("g_state","g_delta"):
            groups[k]["max_abs_effective_gate"]=max(abs(math.tanh(x)) for x in curr[k])
        records.append({"step":r["step"],"checkpoint_sha256":r["checkpoint_sha256"],"adapter_sha256":r["adapter_sha256"],
                        "depth_counts":r["depth_counts"],"groups":groups})
        previous=curr
    events=[strict_json(line) for line in Path(progress_path).read_bytes().splitlines() if line.strip()]
    require(len(events)==len(records)-1,"progress/receipt history mismatch")
    clip=expected["optimizer"]["max_grad_norm"]
    require(type(clip) in (int,float) and math.isfinite(clip) and clip>0,"invalid clipping policy")
    rows=set()
    for i,e in enumerate(events,1):
        require(e["completed_updates"]==i and e["adapter_sha256"]==records[i]["adapter_sha256"],"event/adapter mismatch")
        require(e["depth"]==expected["depth_schedule"][(i-1)%len(expected["depth_schedule"])],"event depth mismatch")
        for k in ("loss","grad_norm","update_seconds"):
            require(type(e[k]) in (int,float) and math.isfinite(e[k]) and e[k]>=0,"invalid telemetry")
        require(e["update_seconds"]>0,"zero update time")
        require(type(e["row_index"]) is int and e["row_index"]>=0,"invalid row index")
        rows.add(e["row_index"])
        records[i]["telemetry"]={k:e[k] for k in ("depth","loss","grad_norm","update_seconds")}
        records[i]["telemetry"]["preclip_exceeds_configured_threshold"]=e["grad_norm"]>clip
    return {"schema":1,"kind":"sealed-loop-parameter-diagnostic-v1","round2_checkpoint_sha256":ROUND2,
            "identity_sha256":canonical_sha(expected),"updates":len(events),"unique_row_indices":len(rows),"configured_max_grad_norm":clip,
            "updates_above_preclip_threshold":sum(e["grad_norm"]>clip for e in events),
            "max_preclip_grad_norm":max((e["grad_norm"] for e in events),default=0),
            "records":records,"qualification":"parameter/receipt/telemetry audit only; different training rows, no quality inference or promotion"}

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("run",type=Path)
    args=parser.parse_args()
    report=audit(list((args.run/"receipts").glob("*.json")),args.run/"progress.jsonl")
    print(json.dumps(report,sort_keys=True,indent=2,allow_nan=False))

if __name__=="__main__":
    main()
