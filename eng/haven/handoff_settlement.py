"""Validate a settlement witness supplied by the existing authenticated arbiter.

This is not a scheduler, process observer, or checkpoint verifier. The owning
transaction obtains independent evidence and holds its allocation lock until
dispatch. A matching receipt never authorizes a new background window.
"""
from dataclasses import dataclass, fields
import re
from opportunistic_guard import MAX_AGE_MS, _int, _deadline_remaining, Deadline, Budget

def _digest(value):
    return type(value) is str and re.fullmatch(r"[0-9a-f]{64}", value) is not None

def _identity(value):
    return type(value) is str and bool(value.strip())

def _devices(value):
    return (type(value) is tuple and bool(value)
            and all(_identity(x) for x in value)
            and len(set(value)) == len(value))

@dataclass(frozen=True)
class Window:
    attempt: str
    boot: str
    allocation: str
    devices: tuple
    serving_identity: str
    started_ms: int
    # Legacy/unpinned receipts may recover foreground but never qualify a window.
    deadline: Deadline | None = None
    budget: Budget | None = None

@dataclass(frozen=True)
class Receipt:
    attempt: str
    boot: str
    allocation: str
    devices: tuple
    serving_identity: str
    checkpoint_digest: str
    yield_ms: int
    boundary_ms: int
    sealed_ms: int
    released_ms: int
    restored_ms: int
    observed_ms: int
    checkpoint_verified: bool
    training_tree_empty: bool
    training_vram_released: bool
    training_lock_released: bool
    allocation_still_owned: bool
    restored_healthy: bool
    unique_serving_instance: bool
    owner_stop_clear: bool

@dataclass(frozen=True)
class Settlement:
    foreground_ready: bool
    reasons: tuple
    durations_ms: tuple | None
    deadline_met: bool
    qualification_reasons: tuple = ()

def assess_settlement(window, receipt, deadline, budget, *, current_boot,
                      wall_ms, monotonic_ms):
    """Check causal order, exact identity, timing and independent witnesses.

    Identity digest pins the approved model/tokenizer/adapter/profile/release
    tuple. checkpoint_digest refers to the sealed resumable trainer artifact
    and is deliberately distinct. Neither digest is verified by this helper.
    Window deadline/budget must be the exact immutable pins from admission.
    Changed/missing pins disqualify the training window but do not themselves
    prevent independently healthy foreground recovery.
    Independent observations must come from the owning local supervisor, not
    an untrusted trainer's self-report. Do not use a passing fixture as a
    qualified latency measurement. A late but healthy restore may serve real
    foreground work (if Stop permits); it cannot qualify the training window.
    """
    # Only complete arbiter-owned records are evidence. Legacy pin fields
    # may be absent, but no required identity or release witness may be absent.
    record_reasons = []
    for value, cls, optional, reason in (
        (window, Window, ("deadline", "budget"), "window_missing_or_malformed"),
        (receipt, Receipt, (), "receipt_missing_or_malformed"),
    ):
        if type(value) is not cls or any(
            field.name not in vars(value) for field in fields(cls)
            if field.name not in optional
        ):
            record_reasons.append(reason)
    if record_reasons:
        return Settlement(False, tuple(record_reasons), None, False,
                          ("settlement_record_unverified",))

    reasons = []
    if (not all(_identity(x) for x in (window.attempt, window.boot,
                                     window.allocation, current_boot,
                                     receipt.attempt, receipt.boot, receipt.allocation))
            or (receipt.attempt, receipt.boot, receipt.allocation) !=
               (window.attempt, window.boot, window.allocation)
            or current_boot != window.boot):
        reasons.append("window_or_boot_mismatch")
    if (not _devices(window.devices) or not _devices(receipt.devices)
            or set(window.devices) != set(receipt.devices)):
        reasons.append("device_scope_mismatch")
    if (not _digest(window.serving_identity)
            or not _digest(receipt.serving_identity)
            or receipt.serving_identity != window.serving_identity):
        reasons.append("serving_identity_mismatch")
    if not _digest(receipt.checkpoint_digest):
        reasons.append("checkpoint_identity_missing")
    elif _digest(window.serving_identity) and receipt.checkpoint_digest == window.serving_identity:
        reasons.append("checkpoint_serving_identity_conflated")
    for name in ("checkpoint_verified", "training_tree_empty",
                 "training_vram_released", "training_lock_released",
                 "allocation_still_owned", "restored_healthy",
                 "unique_serving_instance", "owner_stop_clear"):
        if getattr(receipt, name) is not True:
            reasons.append(name + "_unverified")
    times = (window.started_ms, receipt.yield_ms, receipt.boundary_ms,
             receipt.sealed_ms, receipt.released_ms, receipt.restored_ms,
             receipt.observed_ms, monotonic_ms)
    durations = None
    if not all(_int(t) for t in times) or any(a > b for a, b in zip(times, times[1:])):
        reasons.append("causal_order_invalid")
    elif monotonic_ms - receipt.observed_ms > MAX_AGE_MS:
        reasons.append("settlement_observation_stale")
    else:
        durations = tuple(b-a for a,b in zip(times[1:5], times[2:6]))
    # Expiry cannot be hidden by reporting a late receipt as a successful
    # window. Foreground recovery itself must remain possible after cutoff.
    qualification = []
    # Do not let recovery widen the original admitted deadline or phase bounds.
    # Require exact typed, immutable pins; bool/int equality is not evidence.
    def valid_deadline(value):
        return (type(value) is Deadline and
                all(_int(vars(value).get(name)) for name in
                    ("wall_anchor_ms", "monotonic_anchor_ms", "stop_wall_ms")))
    def valid_budget(value):
        return (type(value) is Budget and all(_int(vars(value).get(name), 1) for name in (
            "slice_ms", "seal_ms", "release_ms", "reload_ms",
            "safety_margin_ms", "ram_reserve_bytes", "disk_reserve_bytes")))

    pinned_deadline = vars(window).get("deadline")
    pinned_budget = vars(window).get("budget")
    deadline_pinned = (valid_deadline(pinned_deadline) and
                       valid_deadline(deadline) and deadline == pinned_deadline)
    budget_pinned = (valid_budget(pinned_budget) and
                     valid_budget(budget) and budget == pinned_budget)
    if not deadline_pinned:
        qualification.append("deadline_pin_missing_or_changed")
    if not budget_pinned:
        qualification.append("budget_pin_missing_or_changed")
    if deadline_pinned:
        remaining = _deadline_remaining(pinned_deadline, wall_ms, monotonic_ms)
        if (remaining is None or remaining < 0 or not _int(window.started_ms)
                or pinned_deadline.monotonic_anchor_ms > window.started_ms):
            qualification.append("clock_or_deadline_invalid")
        elif budget_pinned and remaining < pinned_budget.safety_margin_ms:
            qualification.append("deadline_margin_missed")
    if budget_pinned:
        bounds = (pinned_budget.slice_ms, pinned_budget.seal_ms,
                  pinned_budget.release_ms, pinned_budget.reload_ms)
        if durations is None or any(d > b for d, b in zip(durations, bounds)):
            qualification.append("phase_bound_unverified_or_exceeded")
    return Settlement(not reasons, tuple(reasons), durations,
                      not reasons and not qualification, tuple(qualification))
