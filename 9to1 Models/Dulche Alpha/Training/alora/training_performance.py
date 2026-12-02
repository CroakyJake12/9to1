"""Production ALORA host-wall timing and supervised token accounting.

Measurements are observational, not admission, quality, kernel time, or
inference decode speed. No accelerator synchronization is added for profiling.
"""
from __future__ import annotations
import math
import time

STAGES = ("row_validation", "admission_prepare", "forward_loss",
          "backward_and_gradient_check", "optimizer_update", "verify_update",
          "snapshot")


class UpdateProfile:
    def __init__(self):
        self._last = time.monotonic_ns()
        self._stages = {}
        self._counts = (None, None, None)

    def count_row(self, checked):
        # Only call on the dataset's verified snapshot; causal loss shifts by one.
        self._counts = (len(checked["input_ids"]), sum(checked["attention_mask"]),
                        sum(label != -100 for label in checked["labels"][1:]))

    def mark(self, stage):
        if stage not in STAGES or stage in self._stages:
            raise ValueError("Unexpected or duplicate training phase")
        now = time.monotonic_ns()
        self._stages[stage] = (now - self._last) / 1_000_000_000
        self._last = now

    def record(self):
        positions, input_tokens, targets = self._counts
        return {"schema": 1, "clock": "monotonic_host_wall",
                "input_positions": positions, "nonpadding_input_tokens": input_tokens,
                "supervised_target_tokens": targets,
                "stage_seconds": dict(self._stages),
                "wall_seconds": sum(self._stages.values())}


def _seconds(value):
    return type(value) in (int, float) and math.isfinite(value) and value >= 0


def verified_checkpoint_performance(profile, seal_seconds):
    """Validate the measured fields and derive rates through verified snapshot.

    The final evidence publication/readback happens afterwards and is not part
    of this window. The result is not a complete job or delivery throughput.
    """
    if (type(profile) is not dict or type(profile.get("schema")) is not int
            or profile["schema"] != 1 or profile.get("clock") != "monotonic_host_wall"):
        raise ValueError("Invalid training timing schema")
    stages = profile.get("stage_seconds")
    required = set(STAGES) - {"row_validation"}
    if (type(stages) is not dict or not required <= set(stages) <= set(STAGES)
            or not all(_seconds(v) for v in stages.values())
            or not _seconds(profile.get("wall_seconds"))
            or not math.isclose(profile["wall_seconds"], sum(stages.values()), rel_tol=1e-12, abs_tol=1e-12)
            or not _seconds(seal_seconds)):
        raise ValueError("Invalid or incomplete verified-checkpoint timing")
    counts = tuple(profile.get(key) for key in
                   ("input_positions", "nonpadding_input_tokens", "supervised_target_tokens"))
    if counts == (None, None, None):
        if "row_validation" in stages:
            raise ValueError("A verified dataset row must carry token counts")
    elif (not all(type(v) is int and v > 0 for v in counts)
          or not counts[2] <= counts[1] <= counts[0]
          or counts[2] >= counts[0] or "row_validation" not in stages):
        raise ValueError("Invalid supervised token accounting")
    elapsed = profile["wall_seconds"] + seal_seconds
    if not math.isfinite(elapsed):
        raise ValueError("Invalid measured duration")
    def rate(count):
        value = count / elapsed if count is not None and elapsed > 0 else None
        if value is not None and not math.isfinite(value):
            raise ValueError("Measured token rate is not finite")
        return value
    return {"schema": 1, "window": "update_start_through_verified_snapshot_excludes_evidence_delivery",
            "checkpoint_seal_seconds": seal_seconds,
            "through_verified_checkpoint_seconds": elapsed,
            "input_tokens_per_second": rate(counts[1]),
            "supervised_targets_per_second": rate(counts[2])}
