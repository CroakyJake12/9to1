"""Deterministic depth-balanced row selection for a NEW reviewed loop-training wave.

This is scheduling arithmetic, not a corpus admission gate or GPU launcher.
Use a local wave cursor distinct from the cumulative optimizer update count.
"""
from math import gcd

def _int(value, name, *, minimum=0):
    if type(value) is not int or value < minimum:
        raise ValueError(f"{name} must be an integer >= {minimum}")
    return value

def step(row_count, depths, parent_updates, wave_cursor):
    """Return (row_index, depth) without changing parent optimizer/RNG state.

    A cycle of row_count*len(depths) visits every row/depth pair exactly once.
    First row_count updates visit each row once. The depth order is the ordinary
    global alternating schedule, so existing cumulative depth telemetry is
    preserved when the depth schedule itself is unchanged.
    """
    n = _int(row_count, "row_count", minimum=1)
    parent = _int(parent_updates, "parent_updates")
    cursor = _int(wave_cursor, "wave_cursor")
    if not isinstance(depths,(list,tuple)) or not depths:
        raise ValueError("nonempty ordered depth sequence required")
    if any(type(d) is not int or d < 2 for d in depths) or len(set(depths)) != len(depths):
        raise ValueError("distinct configured recurrent depths required")
    d = len(depths)
    # Advance the row residue when the ordinary cyclic sequence would repeat
    # the same row/depth pairing. gcd determines the exact recurrence period.
    period = n // gcd(n, d)
    local = cursor % (n*d)
    shift = (local // d) // period
    return (local + shift) % n, depths[(parent + cursor) % d]

def checkpoint_position(parent_updates, cumulative_updates, wave_cursor):
    """Cross-check counters at new-wave resume. Never reset global history."""
    parent = _int(parent_updates, "parent_updates")
    total = _int(cumulative_updates, "cumulative_updates")
    cursor = _int(wave_cursor, "wave_cursor")
    if total != parent + cursor:
        raise ValueError("new-wave cursor/cumulative updates mismatch")
    return cursor
