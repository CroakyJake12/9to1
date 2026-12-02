"""Bounded, read-only projection of Dulche's owner status response.

The source contract is Controller.status(), HostSampler.sample() and
Engines.resources().  This module performs no service, model, file or hardware
operations.  It deliberately does not export request objectives, completed
steps, model paths, keys, recovery errors, or the raw status object.

GET /v1/status currently has no request timing or context-used counters.  Null
throughput means unavailable; it must not be displayed as a zero-speed model.
Swarm/benchmark receipts are separate evidence and are not a substitute for
current-request telemetry.
"""

import math
import re
import time


SCHEMA = "haven-resource-snapshot-v1"
MAX_MODELS = 64
MAX_GPUS = 32
MAX_REQUESTS = 32
MAX_LABEL = 128
MAX_NUMBER = 2**53 - 1
_LABEL = re.compile(r"[A-Za-z0-9][A-Za-z0-9 ._()+-]{0,127}\Z")
_IDENTIFIER = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]{0,127}\Z")
_GPU_UUID = re.compile(r"GPU-[0-9a-fA-F-]{8,64}\Z")
_PHASES = frozenset({"starting", "ready", "upgrading", "draining", "stopping", "stopped", "degraded"})
_POLICIES = frozenset({"always", "resources", "active", "never"})
_MODEL_STATES = frozenset({"loaded", "unloaded", "loading", "unloading", "suspended",
                           "suspending", "resuming", "recovering", "waiting_for_resources", "failed"})
_REQUEST_STATES = frozenset({"queued", "running", "completed", "failed", "stopped",
                             "interrupted", "review", "checkpointed", "needs_review",
                             "waiting", "blocked", "paused", "cancelled"})
_TERMINAL_REQUEST_STATES = frozenset({"completed", "failed", "stopped", "interrupted", "cancelled"})


def _number(value, *, minimum=0, maximum=MAX_NUMBER, integer=False):
    if type(value) not in (int, float) or (integer and type(value) is not int):
        return None
    # Bound before float conversion so arbitrarily large JSON integers cannot
    # raise OverflowError in isfinite().  bool is intentionally not a number.
    if not minimum <= value <= maximum or not math.isfinite(value):
        return None
    return value


def _bool(value):
    return value if type(value) is bool else None


def _enum(value, values):
    return value if type(value) is str and value in values else None


def _label(value, pattern=_LABEL):
    # Reject paths, URLs, controls and oversized labels rather than emitting a
    # prefix of an unknown field.  Do not stringify arbitrary payload objects.
    if type(value) is str and len(value) <= MAX_LABEL and pattern.fullmatch(value):
        return value
    return None


def _object(value):
    return value if type(value) is dict else {}


def _rows(value, maximum):
    # This bounds diagnostic output, not the runtime's model/device/request
    # capacity. Coverage describes only the delivered sample, never the queue.
    if type(value) is not list:
        return [], False, {
            "state": "unavailable" if value is None else "malformed",
            "reported": None, "inspected": 0, "invalid": 0,
            "omitted_unexamined": None, "projection_limit": maximum,
        }
    reported = len(value)
    inspected = min(reported, maximum)
    rows = [row for row in value[:inspected] if type(row) is dict]
    invalid = inspected - len(rows)
    omitted = reported - inspected
    return rows, omitted > 0, {
        "state": "partial" if invalid or omitted else "complete_sample",
        "reported": reported, "inspected": inspected, "invalid": invalid,
        "omitted_unexamined": omitted, "projection_limit": maximum,
    }


def _identity_coverage(coverage, identities, *, unidentified, states=None):
    """Describe semantic gaps in the inspected, structurally valid rows.

    Missing optional readings do not invalidate a row. Duplicate identities
    count every affected row; they do not establish separate instances.
    No claim is made about unexamined rows.
    """
    if coverage["reported"] is None:
        coverage.update(unidentified_rows=None, duplicate_identity_rows=None,
                        unknown_state_rows=None)
        return set()
    counts = {}
    for identity in identities:
        if identity is not None:
            counts[identity] = counts.get(identity, 0) + 1
    duplicates = {identity for identity, count in counts.items() if count > 1}
    duplicate_rows = sum(identity in duplicates for identity in identities)
    unknown_states = None if states is None else sum(state is None for state in states)
    coverage.update(unidentified_rows=sum(unidentified),
                    duplicate_identity_rows=duplicate_rows,
                    unknown_state_rows=unknown_states)
    if coverage["unidentified_rows"] or duplicate_rows or unknown_states:
        coverage["state"] = "partial"
    return duplicates


def _memory(total, used=None, free=None):
    total = _number(total, minimum=1, integer=True)
    used = _number(used, integer=True)
    free = _number(free, integer=True)
    if total is not None:
        if used is not None and used > total:
            used = None
        if free is not None and free > total:
            free = None
    if total is not None and used is not None and free is not None and used + free != total:
        used = free = None
    return {"total_mib": total, "used_mib": used, "free_mib": free}


def _freshness(sample_at, observed_at, threshold):
    sample_at = _number(sample_at)
    if sample_at is None or observed_at is None:
        return {"sample_at": sample_at, "age_seconds": None, "state": "unknown"}
    age = observed_at - sample_at
    if age < 0:
        return {"sample_at": sample_at, "age_seconds": None, "state": "clock_skew"}
    return {"sample_at": sample_at, "age_seconds": age,
            "state": "stale" if age > threshold else "fresh"}


def _request_projection(row):
    return {"model": _label(row.get("model"), _IDENTIFIER),
            "state": _enum(row.get("state"), _REQUEST_STATES),
            "updated_at": _number(row.get("updated"))}


def _request_scope(model, requests):
    if model is None:
        return {"scope": "unavailable", "state": None, "updated_at": None}
    matching = [row for row in requests if row["model"] == model]
    # A positive current observation takes precedence over retained history.
    # Absence in the bounded recent sample cannot establish global idleness.
    for state, scope in (("running", "current_request"), ("queued", "queued_request")):
        current = [row for row in matching if row["state"] == state]
        if current:
            row = max(current, key=lambda r: r["updated_at"] or 0)
            return {"scope": scope, "state": state, "updated_at": row["updated_at"]}
    retained = [row for row in matching if row["state"] in {
        "review", "checkpointed", "needs_review", "waiting", "blocked", "paused"}]
    if retained:
        row = max(retained, key=lambda r: r["updated_at"] or 0)
        return {"scope": "retained_request", "state": row["state"], "updated_at": row["updated_at"]}
    terminal = [row for row in matching if row["state"] in _TERMINAL_REQUEST_STATES]
    if terminal:
        row = max(terminal, key=lambda r: r["updated_at"] or 0)
        return {"scope": "last_request", "state": row["state"], "updated_at": row["updated_at"]}
    return {"scope": "unavailable", "state": None, "updated_at": None}


def project_status(status, *, observed_at=None, stale_after_seconds=15.0):
    """Return a safe JSON-compatible observation without changing *status*.

    ``observed_at`` and resource ``sample_at`` are Unix seconds.  Pass an
    explicit observed_at for deterministic projections; the default records
    the local call time.  A future resource timestamp is clock_skew, never
    fresh.  Invalid numeric readings remain null.  Labels are bounded and
    restricted, and unknown payload fields never enter the result.

    Service/request state is the response observation.  Hardware freshness is
    reported independently because a responsive daemon may retain an old
    resource sample.  Request counts cover at most 32 recent records and must
    not be treated as the complete queue or a measured inference rate.
    """
    threshold = _number(stale_after_seconds, minimum=0.001, maximum=86400)
    if threshold is None:
        raise ValueError("stale_after_seconds must be finite and between 0.001 and 86400")
    now = _number(time.time() if observed_at is None else observed_at)
    raw = _object(status)
    valid = type(raw.get("version")) is int and raw.get("version") == 1 and raw.get("service") == "Dulche"
    raw = raw if valid else {}
    resources = _object(raw.get("resources"))
    freshness = _freshness(resources.get("sample_at"), now, threshold)
    models, models_truncated, model_coverage = _rows(raw.get("models"), MAX_MODELS)
    gpus, gpus_truncated, gpu_coverage = _rows(resources.get("gpus"), MAX_GPUS)
    agents, requests_truncated, request_coverage = _rows(raw.get("agents"), MAX_REQUESTS)
    requests = [_request_projection(row) for row in agents]

    total = _number(resources.get("total_ram_mib"), minimum=1, integer=True)
    available = _number(resources.get("available_ram_mib"), integer=True)
    if total is not None and available is not None and available > total:
        available = None
    ram_used = total - available if total is not None and available is not None else None
    gpu_rows = []
    for row in gpus:
        gpu_rows.append({"name": _label(row.get("name")), "uuid": _label(row.get("uuid"), _GPU_UUID),
                         "memory": _memory(row.get("total_mib"), row.get("used_mib"), row.get("free_mib")),
                         "temperature_c": _number(row.get("temperature_c"), minimum=-100, maximum=250),
                         "hbm_temperature_c": _number(row.get("hbm_temperature_c"), minimum=-100, maximum=250),
                         "utilization_pct": _number(row.get("utilization"), maximum=100)})
    gpu_ids = [row["uuid"].lower() if row["uuid"] else None for row in gpu_rows]
    duplicate_gpus = _identity_coverage(
        gpu_coverage, gpu_ids,
        unidentified=[row["uuid"] is None and row["name"] is None for row in gpu_rows])
    for row, identity in zip(gpu_rows, gpu_ids):
        row["identity_ambiguous"] = identity in duplicate_gpus

    model_ids = [_label(row.get("id"), _IDENTIFIER) for row in models]
    model_states = [_enum(row.get("state"), _MODEL_STATES) for row in models]
    duplicate_models = _identity_coverage(
        model_coverage, model_ids,
        unidentified=[identity is None for identity in model_ids], states=model_states)
    # Several requests for one model are legitimate. Request identity is
    # deliberately not exported, so duplicate-request identity is unknown.
    _identity_coverage(
        request_coverage, [None] * len(requests),
        unidentified=[row["model"] is None for row in requests],
        states=[row["state"] for row in requests])
    request_coverage["duplicate_identity_rows"] = None
    model_rows = []
    for row, model, state in zip(models, model_ids, model_states):
        model_rows.append({"id": model, "name": _label(row.get("name")),
                           "state": state,
                           "identity_ambiguous": model in duplicate_models,
                           "manual_suspended": _bool(row.get("manual_suspended")),
                           "pressure_suspended": _bool(row.get("pressure_suspended")),
                           "context_limit_tokens": _number(row.get("context"), minimum=1, integer=True),
                           "context_used_tokens": None,
                           "request": _request_scope(None if model in duplicate_models else model, requests),
                           "generation_tokens_per_second": None,
                           "prefill_tokens_per_second": None,
                           "throughput_availability": "not_exposed_by_status"})

    request_counts_available = request_coverage["reported"] is not None

    return {"schema": SCHEMA, "source": "dulche-status-v1", "observed_at": now,
            "status_valid": valid, "freshness": freshness,
            "service": {"phase": _enum(raw.get("phase"), _PHASES),
                        "accepting": _bool(raw.get("accepting")),
                        "stop_all": _bool(raw.get("stop_all")),
                        "residency_policy": _enum(raw.get("policy"), _POLICIES)},
            "host": {"cpu_busy_pct": _number(resources.get("cpu_busy_pct"), maximum=100),
                     "cpu_load_1m": _number(resources.get("cpu_load_1m")),
                     "ram": {"total_mib": total, "available_mib": available, "used_mib": ram_used},
                     "swap_used_mib": _number(resources.get("swap_used_mib"), integer=True),
                     "disk_free_bytes": _number(resources.get("disk_free_bytes"), integer=True)},
            "gpus": gpu_rows, "gpus_truncated": gpus_truncated,
            "collection_coverage": {"gpus": gpu_coverage, "models": model_coverage,
                                    "recent_requests": request_coverage},
            "models": model_rows, "models_truncated": models_truncated,
            "recent_requests": {"sampled": len(requests), "truncated": requests_truncated,
                                "counts_available": request_counts_available,
                                "counts": {state: (sum(row["state"] == state for row in requests)
                                                   if request_counts_available else None)
                                           for state in sorted(_REQUEST_STATES)},
                                "unknown_states": (sum(row["state"] is None for row in requests)
                                                   if request_counts_available else None),
                                "complete_queue": False}}
