"""Active-slice continuation gate for the existing authenticated GPU arbiter.

Not a scheduler, timer, process controller, or release/stop receipt. Evaluate
inside the existing admission transaction before each sample/optimizer update.
"""
from dataclasses import dataclass

from opportunistic_guard import MAX_AGE_MS, Budget, Observation, _int, _deadline_remaining


@dataclass(frozen=True)
class BoundaryDecision:
    may_begin_boundary: bool
    reasons: tuple
    remaining_ms: int | None
    latest_seal_start_wall_ms: int | None

    @property
    def request_cooperative_yield(self):
        return not self.may_begin_boundary


def assess_active(deadline, budget, observation, *, wall_ms, monotonic_ms,
                  next_boundary_ms, yield_latched, checkpoint_reserve_verified):
    """Do not begin another boundary unless its entire handoff fits.

    The deadline/qualified budget are the original admitted window's pins;
    next_boundary_ms is a measured conservative bound, not a new work quota.
    The caller owns durable latching, authoritative locking and observations,
    independent cutoff, and proof of checkpoint, process/VRAM release and
    exact inference restoration. A refusal requests cooperative yield, never
    an abrupt kill or evidence that the worker has actually stopped.

    Initial free-memory/disk admission belongs to assess(). Do not double
    count already committed working memory here. The running safety guards
    and the independently verified remaining checkpoint/rollback reserve
    must still be healthy; loss or uncertainty requests yield.
    """
    reasons = []
    remaining = _deadline_remaining(deadline, wall_ms, monotonic_ms)
    if remaining is None:
        reasons.append("clock_or_deadline_invalid")
    elif remaining <= 0:
        reasons.append("deadline_reached")

    if type(budget) is not Budget:
        budget = None
    slice_ms = getattr(budget, "slice_ms", None)
    tail_parts = tuple(getattr(budget, name, None) for name in
                       ("seal_ms", "release_ms", "reload_ms", "safety_margin_ms"))
    reserves = (getattr(budget, "ram_reserve_bytes", None),
                getattr(budget, "disk_reserve_bytes", None))
    seal_start = None
    if not all(_int(x, 1) for x in (slice_ms, *tail_parts, *reserves)):
        reasons.append("handoff_budget_missing")
    else:
        tail = sum(tail_parts)
        if remaining is not None:
            seal_start = wall_ms + remaining - tail
        if not _int(next_boundary_ms, 1) or next_boundary_ms > slice_ms:
            reasons.append("boundary_bound_unqualified")
        elif remaining is not None and remaining <= tail + next_boundary_ms:
            reasons.append("insufficient_deadline_runway")

    # Only the arbiter-owned typed record is evidence; missing fields remain unknown.
    if type(observation) is not Observation:
        observation = None
    sample = getattr(observation, "sampled_monotonic_ms", None)
    if (not _int(monotonic_ms) or not _int(sample)
            or not 0 <= monotonic_ms - sample <= MAX_AGE_MS):
        reasons.append("resource_observation_stale_or_unknown")
    if yield_latched is not False:
        reasons.append("yield_latched_or_unknown")
    if checkpoint_reserve_verified is not True:
        reasons.append("checkpoint_reserve_unverified")

    for field in ("foreground_quiescent", "owner_stop_clear",
                  "allocation_verified", "existing_locks_held",
                  "guards_healthy", "no_conflicting_process",
                  "sealed_inference_checkpoint_verified", "handoff_verified"):
        if getattr(observation, field, None) is not True:
            reasons.append(field + "_unverified")

    return BoundaryDecision(not reasons, tuple(reasons), remaining, seal_start)
