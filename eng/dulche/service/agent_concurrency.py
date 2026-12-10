"""Backend-independent agent-concurrency policy for Dulche profiles (s4.C.b.i.12).

Mirrors the canonical C# ``AgentConcurrencyPlanner`` in Dulche.Runtime so the Python service
and the managed runtime plan identical admissions: Single/Fixed/Dynamic modes, a hard
guaranteed minimum context per worker that is never shrunk, an optional minimum worker count,
and a separate requests-per-endpoint cap. The budget derives from actually admitted device
memory and a producer-measured KV cost; unrelated devices are never summed unless the backend
names a pooled set it demonstrably supports. Without a measured KV cost, admission refuses
rather than inventing one.
"""

RESERVE_BYTES = 512 * 1024 * 1024
MAX_WORKERS = 4096
MODES = ("single", "fixed", "dynamic")

# Profile-settings keys (persisted with the profile, shown in Model Hub / Inference setup).
KEY_MODE = "agent_concurrency_mode"
KEY_MAX_WORKERS = "agent_maximum_workers"
KEY_MIN_WORKERS = "agent_minimum_workers"
KEY_MIN_CONTEXT = "agent_minimum_context_tokens"
KEY_CONTEXT = "agent_context_tokens"
KEY_REQUESTS_PER_ENDPOINT = "requests_per_endpoint"
# Measured planner inputs a profile must supply for guaranteed admission (from calibration /
# benchmark receipts for the exact artifact+hardware). Admission refuses without them rather
# than inventing a KV cost or weight residency from a model name.
KEY_KV_BYTES_PER_TOKEN = "agent_kv_bytes_per_token"
KEY_WEIGHT_RESIDENT_BYTES = "agent_weight_resident_bytes"
KEY_HEADROOM_BYTES = "agent_headroom_bytes"
CONCURRENCY_KEYS = frozenset(
    {KEY_MODE, KEY_MAX_WORKERS, KEY_MIN_WORKERS, KEY_MIN_CONTEXT, KEY_CONTEXT, KEY_REQUESTS_PER_ENDPOINT,
     KEY_KV_BYTES_PER_TOKEN, KEY_WEIGHT_RESIDENT_BYTES, KEY_HEADROOM_BYTES}
)


def _is_int(value):
    return type(value) is int and not isinstance(value, bool)


def validate_policy(policy):
    """Return an actionable error string, or None when the policy dict is well-formed."""
    if not isinstance(policy, dict):
        return "Agent concurrency policy must be an object."
    mode = policy.get("mode")
    if mode not in MODES:
        return f"Agent concurrency mode must be one of {', '.join(MODES)}."
    floor = policy.get("minimum_context_tokens_per_worker")
    if not _is_int(floor) or floor < 1:
        return "Minimum context per worker must be a positive whole-token value."
    requested = policy.get("context_tokens_per_worker")
    if requested is not None and (not _is_int(requested) or requested < 1):
        return "Context tokens per worker must be a positive whole-token value."
    if requested is not None and requested < floor:
        return "Context tokens per worker cannot be below the guaranteed minimum context floor."
    maximum = policy.get("maximum_workers")
    if not _is_int(maximum) or maximum < 1 or maximum > MAX_WORKERS:
        return f"Maximum workers must be between 1 and {MAX_WORKERS}."
    if mode == "single" and maximum != 1:
        return "Single mode admits exactly one worker; use fixed or dynamic for more."
    minimum = policy.get("minimum_workers")
    if minimum is not None and (not _is_int(minimum) or minimum < 1 or minimum > MAX_WORKERS):
        return f"Minimum workers must be between 1 and {MAX_WORKERS} when set."
    if minimum is not None and minimum > maximum:
        return "Minimum workers cannot exceed maximum workers."
    requests = policy.get("requests_per_endpoint")
    if requests is not None and (not _is_int(requests) or requests < 1 or requests > MAX_WORKERS):
        return f"Requests per endpoint must be between 1 and {MAX_WORKERS} when set."
    kv = policy.get("kv_bytes_per_token")
    if kv is not None and (not _is_int(kv) or kv <= 0):
        return "Measured KV bytes/token must be a positive whole number when supplied."
    for key, label in (("weight_resident_bytes", "Weight resident bytes"), ("headroom_bytes", "Headroom bytes")):
        value = policy.get(key)
        if value is not None and (not _is_int(value) or value < 0):
            return f"{label} must be a nonnegative whole number when supplied."
    return None


def policy_from_settings(settings):
    """Build a policy dict from persisted profile settings, or None when no concurrency keys
    are present (legacy single-worker profiles). Raises ValueError with an actionable message
    when the supplied keys are malformed — saving must refuse, never silently drop them."""
    if not any(key in settings for key in CONCURRENCY_KEYS):
        return None
    policy = {
        "mode": settings.get(KEY_MODE, "single"),
        "maximum_workers": settings.get(KEY_MAX_WORKERS, 1),
        "minimum_context_tokens_per_worker": settings.get(KEY_MIN_CONTEXT),
        "minimum_workers": settings.get(KEY_MIN_WORKERS),
        "context_tokens_per_worker": settings.get(KEY_CONTEXT),
        "requests_per_endpoint": settings.get(KEY_REQUESTS_PER_ENDPOINT),
        "kv_bytes_per_token": settings.get(KEY_KV_BYTES_PER_TOKEN),
        "weight_resident_bytes": settings.get(KEY_WEIGHT_RESIDENT_BYTES),
        "headroom_bytes": settings.get(KEY_HEADROOM_BYTES),
    }
    error = validate_policy(policy)
    if error:
        raise ValueError(error)
    return policy


def validate_profile_settings(settings):
    """Validate any agent-concurrency keys present in profile settings. Returns None, or an
    actionable error string. Unknown keys are left to their existing owners."""
    try:
        policy_from_settings(settings)
    except ValueError as exc:
        return str(exc)
    return None


def _device_budget(device):
    available = max(0, int(device.get("available_bytes") or 0))
    weights = max(0, int(device.get("resident_weight_bytes") or 0))
    headroom = max(0, int(device.get("headroom_bytes") or 0))
    return max(0, available - weights - headroom)


def plan_agent_concurrency(policy, devices, kv_bytes_per_token, backend_slot_cap=None,
                           pooled_device_ids=None, reserve_bytes=RESERVE_BYTES):
    """Plan confirmed admission. Returns a dict with requested/confirmed values kept separate:
    ``admitted``, ``confirmed_slots``, ``guaranteed_context_tokens_per_worker``,
    ``limiting_factor``, ``reason``, ``admitted_device_ids``, ``kv_budget_bytes``."""
    def refused(reason, limiting, budget=0, admitted=()):
        return {
            "requested": policy,
            "admitted": False,
            "confirmed_slots": 0,
            "guaranteed_context_tokens_per_worker": 0,
            "limiting_factor": limiting,
            "reason": reason,
            "admitted_device_ids": list(admitted),
            "kv_budget_bytes": budget,
        }

    error = validate_policy(policy)
    if error:
        return refused(f"Requested policy is invalid: {error}", "policy-validation")
    if not devices:
        return refused("No admitted device observation is available; refusing to claim a worker allocation.", "device-observation")
    if not _is_int(kv_bytes_per_token) or kv_bytes_per_token <= 0:
        return refused("No producer-measured KV bytes/token is available; refusing to invent a KV cost or guarantee context.", "kv-cost")

    if pooled_device_ids:
        by_id = {d.get("device_id"): d for d in devices}
        selected = [by_id.get(device_id) for device_id in pooled_device_ids]
        if any(d is None for d in selected):
            return refused("None of the named pooled devices has an actual observation.", "device-observation")
    else:
        selected = [max(devices, key=_device_budget)]
    admitted_ids = [d.get("device_id") for d in selected]
    kv_budget = max(0, sum(_device_budget(d) for d in selected) - reserve_bytes)

    per_worker = policy.get("context_tokens_per_worker") or policy["minimum_context_tokens_per_worker"]
    per_slot = kv_bytes_per_token * per_worker
    slots_by_kv = min(MAX_WORKERS, kv_budget // per_slot) if per_slot > 0 else 0

    hard_cap = policy["maximum_workers"]
    if backend_slot_cap is not None:
        hard_cap = min(hard_cap, max(0, int(backend_slot_cap)))
    endpoint_cap = policy.get("requests_per_endpoint")
    if endpoint_cap is not None:
        hard_cap = min(hard_cap, endpoint_cap)

    mode = policy["mode"]
    wanted = 1 if mode == "single" else policy["maximum_workers"] if mode == "fixed" else hard_cap
    if wanted < 1:
        return refused("Backend/requests-per-endpoint caps admit no worker.", "backend-cap", kv_budget, admitted_ids)
    confirmed = min(wanted, slots_by_kv, hard_cap) if mode != "fixed" else min(wanted, slots_by_kv)
    budget_text = (
        f"KV budget {kv_budget} bytes on [{','.join(str(i) for i in admitted_ids)}] after resident "
        f"weights, headroom and {reserve_bytes}-byte reserve; per-worker KV ~{per_slot} bytes at "
        f"{per_worker} guaranteed context tokens (kvBytes/token={kv_bytes_per_token})."
    )
    if confirmed < 1:
        return refused(
            f"Insufficient measured KV budget: {kv_budget} bytes cannot guarantee even one worker at the "
            f"{per_worker}-token floor (needs ~{per_slot} bytes). Refusing rather than shrinking context "
            f"below the floor or claiming an unsupported slot; queue the work or free memory. {budget_text}",
            "kv-budget", kv_budget, admitted_ids)
    if mode == "fixed" and confirmed < wanted:
        return refused(
            f"Fixed mode requested exactly {wanted} workers but the measured KV budget admits {confirmed} "
            f"at the {per_worker}-token floor; refusing instead of silently admitting fewer workers. {budget_text}",
            "kv-budget", kv_budget, admitted_ids)
    minimum = policy.get("minimum_workers")
    if minimum is not None and confirmed < minimum:
        return refused(
            f"Requires at least {minimum} workers but the measured KV budget admits {confirmed} at the "
            f"{per_worker}-token floor; refusing instead of shrinking context to manufacture workers. {budget_text}",
            "minimum-workers", kv_budget, admitted_ids)

    if confirmed >= policy["maximum_workers"]:
        limiting = "requested"
    elif slots_by_kv < hard_cap:
        limiting = "kv-budget"
    elif endpoint_cap is not None and (backend_slot_cap is None or endpoint_cap <= backend_slot_cap):
        limiting = "requests-per-endpoint"
    elif backend_slot_cap is not None:
        limiting = "backend-cap"
    else:
        limiting = "requested"
    return {
        "requested": policy,
        "admitted": True,
        "confirmed_slots": confirmed,
        "guaranteed_context_tokens_per_worker": per_worker,
        "limiting_factor": limiting,
        "reason": (
            f"Confirmed {confirmed} worker slot(s) (requested mode {mode}, maximum "
            f"{policy['maximum_workers']}) guaranteeing {per_worker} context tokens per worker "
            f"(floor {policy['minimum_context_tokens_per_worker']}, {kv_bytes_per_token} measured KV "
            f"bytes/token). {budget_text}"
        ),
        "admitted_device_ids": admitted_ids,
        "kv_budget_bytes": kv_budget,
    }


def plan_endpoints(endpoints):
    """Plan independent endpoints (backend-independent dual-GPU scheduling).

    Each endpoint is an independently admitted serving instance on its own
    device(s): ``{endpoint_id, policy, kv_bytes_per_token, backend_slot_cap,
    devices, pooled_device_ids?}``. Plans are derived per endpoint from that
    endpoint's own device observations only — devices are never summed
    across endpoints, and one endpoint's refusal never changes another's
    confirmed allocation. Combined confirmed capacity is the sum of the
    per-endpoint confirmations (scheduling capacity, not pooled memory).
    Mixed-generation shared-model pooling is only ever planned when an
    endpoint explicitly names pooled devices it demonstrably supports.
    """
    plans = {}
    for endpoint in endpoints or []:
        endpoint_id = endpoint.get("endpoint_id")
        plans[endpoint_id] = {
            "endpoint_id": endpoint_id,
            **plan_agent_concurrency(
                endpoint.get("policy") or {},
                endpoint.get("devices") or [],
                endpoint.get("kv_bytes_per_token"),
                backend_slot_cap=endpoint.get("backend_slot_cap"),
                pooled_device_ids=endpoint.get("pooled_device_ids"),
            ),
        }
    return {
        "endpoints": plans,
        "combined_confirmed_slots": sum(
            plan["confirmed_slots"] for plan in plans.values()),
        "all_admitted": all(plan["admitted"] for plan in plans.values()),
    }
