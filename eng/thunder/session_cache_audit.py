"""Offline audit of native request-scoped mutable cache allocation receipts.

Use a native planner's entries for each live session. All allocations in a
snapshot must come from one process instance; buffer IDs are canonical backing
allocations, not views. Native code must supply the observations. This cannot
prove CUDA pointer ownership or token parity, schedule requests, or admit GPU
work. Immutable weights and explicitly shared read-only tables are excluded.
"""
import argparse
import json
from pathlib import Path


def _text(value, name):
    if not isinstance(value, str) or not value.strip():
        raise ValueError(f"missing {name}")
    return value


def _int(value, name, minimum=0):
    if type(value) is not int or value < minimum:
        raise ValueError(f"invalid {name}")
    return value


def _key(row):
    return (_int(row["layer"], "layer"), _int(row["pass_index"], "pass_index"),
            _text(row["family"], "family"))


def audit_snapshot(snapshot):
    """Check planned owners, buffer bounds and cross-request disjointness.

    Buffer identities are global within this process snapshot, not per request.
    A buffer may contain disjoint regions for several requests. Reused IDs on
    different devices, duplicate owners and unregistered buffers are refused.
    The producer must enumerate all live sessions and canonical allocations;
    partial or fabricated traces are not a native qualification receipt.
    """
    _text(snapshot["process_instance"], "process_instance")
    buffers = {}
    for buf in snapshot["buffers"]:
        bid = _text(buf["buffer"], "buffer")
        if bid in buffers:
            raise ValueError(f"duplicate canonical buffer: {bid}")
        buffers[bid] = (_text(buf["device"], "device"),
                        _int(buf["capacity"], "capacity", 1))
    sessions = set()
    requests = set()
    ranges = {}
    owner_count = 0
    for session in snapshot["sessions"]:
        sid = _text(session["session_id"], "session_id")
        rid = _text(session["request_id"], "request_id")
        if sid in sessions or rid in requests:
            raise ValueError("duplicate live session or request")
        sessions.add(sid)
        requests.add(rid)
        expected = {}
        for row in session["plan"]["entries"]:
            key = _key(row)
            if key in expected:
                raise ValueError(f"duplicate planned owner: {sid}/{key}")
            expected[key] = (_text(row["device"], "device"),
                             _int(row["nbytes"], "nbytes", 1))
        if not expected:
            raise ValueError(f"empty cache plan: {sid}")
        seen = set()
        for row in session["allocations"]:
            key = _key(row)
            if key in seen or key not in expected:
                raise ValueError(f"unexpected or duplicate owner: {sid}/{key}")
            seen.add(key)
            bid = _text(row["buffer"], "buffer")
            if bid not in buffers:
                raise ValueError(f"unknown canonical buffer: {bid}")
            device, capacity = buffers[bid]
            want_device, want_size = expected[key]
            if row["device"] != device or device != want_device:
                raise ValueError(f"placement mismatch: {sid}/{key}")
            offset = _int(row["offset"], "offset")
            size = _int(row["nbytes"], "nbytes", 1)
            if size < want_size or offset + size > capacity:
                raise ValueError(f"undersized or out-of-bounds allocation: {sid}/{key}")
            ranges.setdefault(bid, []).append((offset, offset + size, sid, key))
        if seen != set(expected):
            raise ValueError(f"missing state owners: {sid}")
        owner_count += len(seen)
    if not sessions:
        raise ValueError("no live cache sessions to audit")
    for bid, group in ranges.items():
        group.sort()
        for left, right in zip(group, group[1:]):
            if left[1] > right[0]:
                raise ValueError(f"aliased mutable cache in {bid}: {left[2:]} and {right[2:]}")
    return {"process_instance": snapshot["process_instance"],
            "sessions": len(sessions), "state_owners": owner_count,
            "referenced_buffers": len(ranges),
            "qualification": "reported ranges disjoint and in bounds; native ownership/parity unverified"}


def require_resume_identity(cached, requested):
    """Only exact request-owned cache identity can resume without re-prefill.

    All fields must be observed identities, not model display names. This
    conservative check does not authorize cross-request prefix sharing, or
    restore from disk across process instances. Native position and sampler
    state must still be restored/validated by the serving engine.
    """
    fields = ("process_instance", "session_id", "request_id", "security_scope",
              "model_digest", "tokenizer_digest", "adapter_digest", "cache_layout_digest",
              "context_config_digest", "token_history_digest", "sampler_state_digest")
    for field in fields:
        left = _text(cached[field], field)
        right = _text(requested[field], field)
        if field.endswith("_digest"):
            for value in (left, right):
                if len(value) != 64 or any(c not in "0123456789abcdef" for c in value):
                    raise ValueError(f"invalid SHA-256 identity: {field}")
        if left != right:
            raise ValueError(f"cache identity changed: {field}; reset/re-prefill required")
    for field, minimum in (("depth", 1), ("position", 0), ("allocation_epoch", 0)):
        if _int(cached[field], field, minimum) != _int(requested[field], field, minimum):
            raise ValueError(f"cache identity changed: {field}; reset/re-prefill required")


def _unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"duplicate JSON member: {key}")
        result[key] = value
    return result


def _reject_constant(value):
    raise ValueError(f"nonfinite JSON constant: {value}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("snapshot", type=Path)
    args = parser.parse_args()
    snapshot = json.loads(args.snapshot.read_text(), object_pairs_hook=_unique,
                          parse_constant=_reject_constant)
    print(json.dumps(audit_snapshot(snapshot), indent=2, sort_keys=True))


if __name__ == "__main__":
    main()
