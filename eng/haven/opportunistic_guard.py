"""Fail-closed resource/time budget for the existing local GPU arbiter.

Pure decision helper, NOT an arbiter, lock, watchdog, or allocation grant.
Call inside the owning arbiter's existing authenticated admission transaction
with fresh authoritative observations; recheck immediately before launch.
No process, model, service, file, network or clock operations.
"""
from dataclasses import dataclass
from datetime import datetime, timezone

GIB = 1024 ** 3
TRAIN_RAM_FLOOR = 16 * GIB
DISK_FLOOR = 70 * GIB
MAX_AGE_MS = 5000
MAX_CLOCK_SKEW_MS = 5000
# This sprint's local hard training stop, not a recurring daily schedule.
SPRINT_STOP_MS = int(datetime(2026, 11, 29, 21, tzinfo=timezone.utc).timestamp()) * 1000
MAX_INT = 2**63 - 1


def _int(value, minimum=0):
    return type(value) is int and minimum <= value <= MAX_INT


@dataclass(frozen=True)
class Deadline:
    wall_anchor_ms: int
    monotonic_anchor_ms: int
    stop_wall_ms: int = SPRINT_STOP_MS

    def remaining(self, wall_ms, monotonic_ms):
        values = (self.wall_anchor_ms, self.monotonic_anchor_ms,
                  self.stop_wall_ms, wall_ms, monotonic_ms)
        if not all(_int(v) for v in values):
            return None
        if self.stop_wall_ms > SPRINT_STOP_MS:
            return None
        elapsed = monotonic_ms - self.monotonic_anchor_ms
        wall_elapsed = wall_ms - self.wall_anchor_ms
        if elapsed < 0 or abs(wall_elapsed - elapsed) > MAX_CLOCK_SKEW_MS:
            return None
        # A backward wall-clock adjustment cannot extend the anchored window.
        return min(self.stop_wall_ms - wall_ms,
                   self.stop_wall_ms - self.wall_anchor_ms - elapsed)


def _deadline_remaining(deadline, wall_ms, monotonic_ms):
    # An incomplete record must not silently fall back to a class default.
    if type(deadline) is not Deadline or not all(
        _int(vars(deadline).get(name)) for name in
        ("wall_anchor_ms", "monotonic_anchor_ms", "stop_wall_ms")
    ):
        return None
    return Deadline.remaining(deadline, wall_ms, monotonic_ms)


@dataclass(frozen=True)
class Budget:
    slice_ms: int
    seal_ms: int
    release_ms: int
    reload_ms: int
    safety_margin_ms: int
    ram_reserve_bytes: int
    disk_reserve_bytes: int


@dataclass(frozen=True)
class Observation:
    sampled_monotonic_ms: int
    available_ram_bytes: int
    available_disk_bytes: int
    foreground_quiescent: bool
    owner_stop_clear: bool
    allocation_verified: bool
    existing_locks_held: bool
    guards_healthy: bool
    no_conflicting_process: bool
    sealed_inference_checkpoint_verified: bool
    handoff_verified: bool


@dataclass(frozen=True)
class Decision:
    eligible: bool
    blockers: tuple
    remaining_ms: int | None
    latest_seal_start_wall_ms: int | None


def assess(deadline, budget, observation, *, wall_ms, monotonic_ms):
    """Evaluate a bounded opportunity using actual arbiter-owned evidence.

    Durations must be conservative qualified upper bounds, not averages or
    guesses. Reserve includes the planned working set, spill/checkpoint and
    retained rollback overhead beyond the existing floors. The caller must
    latch Stop/expiry/uncertain handoff, atomically close background admission
    on foreground demand, and supervise the actual bounded safe release.
    """
    remaining = _deadline_remaining(deadline, wall_ms, monotonic_ms)
    blockers = []
    if remaining is None:
        blockers.append("clock_or_deadline_invalid")
    elif remaining <= 0:
        blockers.append("deadline_reached")

    if type(budget) is not Budget:
        budget = None
    durations = tuple(getattr(budget, name, None) for name in
                      ("slice_ms", "seal_ms", "release_ms", "reload_ms", "safety_margin_ms"))
    seal_start = None
    if not all(_int(x, 1) for x in durations):
        blockers.append("handoff_budget_missing")
    elif remaining is not None:
        tail = sum(durations[1:])
        if remaining <= sum(durations):
            blockers.append("insufficient_deadline_runway")
        seal_start = wall_ms + remaining - tail

    # Only the arbiter-owned typed record is evidence; missing fields remain unknown.
    if type(observation) is not Observation:
        observation = None
    sample = getattr(observation, "sampled_monotonic_ms", None)
    if (not _int(monotonic_ms) or not _int(sample)
            or not 0 <= monotonic_ms - sample <= MAX_AGE_MS):
        blockers.append("resource_observation_stale_or_unknown")

    for name, available, reserve, floor in (
        ("ram", getattr(observation, "available_ram_bytes", None),
         getattr(budget, "ram_reserve_bytes", None), TRAIN_RAM_FLOOR),
        ("disk", getattr(observation, "available_disk_bytes", None),
         getattr(budget, "disk_reserve_bytes", None), DISK_FLOOR),
    ):
        if not _int(available) or not _int(reserve, 1):
            blockers.append(name + "_budget_unknown")
        elif available <= floor + reserve:
            blockers.append(name + "_floor_or_reserve")

    for field in ("foreground_quiescent", "owner_stop_clear",
                  "allocation_verified", "existing_locks_held", "guards_healthy",
                  "no_conflicting_process", "sealed_inference_checkpoint_verified",
                  "handoff_verified"):
        if getattr(observation, field, None) is not True:
            blockers.append(field + "_unverified")

    return Decision(not blockers, tuple(blockers), remaining, seal_start)
