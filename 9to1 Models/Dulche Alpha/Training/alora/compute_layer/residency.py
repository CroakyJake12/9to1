"""Deterministic layer/expert residency planning.

The plan is built from the already-admitted activation profile and the selected
experts only. It never pretends that a frozen base weight or an unselected
expert is resident, and it never exceeds the bounded cache budget.
"""
from __future__ import annotations

from dataclasses import dataclass
from typing import Iterable, Mapping, Sequence

MIB = 1024 * 1024


@dataclass(frozen=True, slots=True)
class ResidencyPlan:
    hot: tuple[tuple[str, tuple[int, ...]], ...]
    warm: tuple[tuple[str, tuple[int, ...]], ...]
    cold: tuple[str, ...]
    resident_bytes: int
    cache_bytes: int
    predicted_hit_rate: float
    order: tuple[str, ...]


def _selected(selected: Mapping[str, Sequence[int]], layer: str, experts: int) -> tuple[int, ...]:
    values = tuple(sorted({int(v) for v in selected.get(layer, ())}))
    if any(v < 0 or v >= experts for v in values):
        raise ValueError(f"selected expert outside topology at {layer}")
    return values


def plan_residency(
    topology: Mapping[str, int],
    selected: Mapping[str, Sequence[int]],
    expert_bytes: Mapping[str, int],
    *,
    cache_bytes: int,
    activation_order: Sequence[str],
    warm_fraction: float = 0.25,
) -> ResidencyPlan:
    """Greedily admit selected experts in predicted activation order.

    `activation_order` is the measured/profile order; layers absent from it are
    appended in topology order so the plan is total and deterministic.
    """
    if cache_bytes < 0:
        raise ValueError("cache_bytes must be non-negative")
    if not 0.0 <= warm_fraction <= 1.0:
        raise ValueError("warm_fraction must be in [0, 1]")
    known = set(topology)
    order = [layer for layer in activation_order if layer in known]
    order.extend(layer for layer in topology if layer not in order)

    hot: list[tuple[str, tuple[int, ...]]] = []
    warm: list[tuple[str, tuple[int, ...]]] = []
    cold: list[str] = []
    resident = 0
    total_selected = sum(len(_selected(selected, layer, topology[layer])) for layer in topology)

    for index, layer in enumerate(order):
        experts = _selected(selected, layer, topology[layer])
        if not experts:
            cold.append(layer)
            continue
        size = len(experts) * int(expert_bytes.get(layer, 0))
        if resident + size <= cache_bytes:
            hot.append((layer, experts))
            resident += size
        elif index < len(order) * (1.0 - warm_fraction):
            warm.append((layer, experts))
        else:
            cold.append(layer)

    admitted = sum(len(experts) for _, experts in hot)
    rate = 0.0 if total_selected == 0 else admitted / total_selected
    return ResidencyPlan(tuple(hot), tuple(warm), tuple(cold), resident, cache_bytes,
                         round(rate, 6), tuple(order))


def plan_from_profile(
    profile: Mapping,
    *,
    selected: Mapping[str, Sequence[int]],
    expert_bytes: Mapping[str, int],
    cache_bytes: int,
    activation_order: Sequence[str] | None = None,
) -> ResidencyPlan:
    """Build a plan from an ALORA activation-profile record.

    The profile supplies only the expert topology. The caller supplies the
    selected experts and the measured/decoded expert byte sizes, so the plan
    cannot silently include an unselected expert or a frozen base tensor.
    """
    topology = {}
    for layer, data in (profile.get("layers") or {}).items():
        mass = (data or {}).get("routing_mass_sum") or []
        topology[layer] = len(mass)
    if not topology:
        raise ValueError("profile has no expert topology")
    return plan_residency(
        topology, selected, expert_bytes,
        cache_bytes=cache_bytes,
        activation_order=activation_order or tuple(topology),
    )
