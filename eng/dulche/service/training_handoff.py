"""Backend selection for durable Train resource windows.

Legacy native receipts remain valid. Each backend owns its own context checkpoint
and physical release proof; a CPU window never refreshes an unrelated CLI context.
"""
from __future__ import annotations

import training_park as native
import training_cpu_handoff as cpu
import training_context_snapshot as context_snapshot
from state import Fault


def backend(receipt):
    selected = receipt.get("backend")
    if selected in (None, "strata-native-idle-v1") and receipt.get("model") == native.PRIMARY:
        return native
    if selected == cpu.BACKEND:
        return cpu
    raise Fault(409, "Unknown or incompatible training handoff receipt")


def inspect(manager, model):
    if model == native.PRIMARY:
        return native.inspect_native(manager, model)
    if manager._spec(model).get("gpu") == "CPU":
        return cpu.inspect(manager, model)
    raise Fault(409, "This model has no reviewed idle-only training handoff backend")


def owner_active(state, model):
    return native.owner_turn_active(state) if model == native.PRIMARY else False


def checkpoint(state, owner, receipt, *, check=lambda: None):
    if backend(receipt) is native:
        check()
        return native.refresh_mentor_checkpoint(state)
    selected = receipt.get("context_format")
    if selected is None:
        # An already-persisted window retains its original plain SQLite format.
        return cpu.checkpoint(state, owner, check=check)
    if selected != context_snapshot.FORMAT:
        raise Fault(409, "Unknown CPU context checkpoint format")
    try:
        return context_snapshot.capture(state, owner, receipt, check=check)
    except (context_snapshot.CaptureRefused, OSError, ValueError) as exc:
        raise Fault(409, "CPU context checkpoint is not admitted: " + str(exc)) from exc


def park(manager, receipt, *, check=lambda: None):
    if backend(receipt) is native:
        check()
        return native.park_native(manager, receipt)
    return cpu.park(manager, receipt, check=check)


def parked(manager, receipt):
    selected = backend(receipt)
    return selected.parked_native(manager, receipt) if selected is native else selected.parked(manager, receipt)


def direct_waiting(receipt):
    return backend(receipt).direct_waiting(receipt)


def restore(manager, receipt, *, load=True, check=lambda: None):
    if backend(receipt) is native:
        load = load and check() is not False
        return native.restore_native(manager, receipt, load=load)
    return cpu.restore(manager, receipt, load=load, check=check)


def capabilities(manager, model):
    if model == native.PRIMARY:
        return {"model": model, "backend": "strata-native-idle-v1", "supported": True,
                "kv_preserved": False, "context": "configured independent mentor SQLite checkpoint"}
    try:
        if manager._spec(model).get("gpu") == "CPU":
            return {"model": model, **cpu.capabilities(manager, model)}
    except (OSError, ValueError, KeyError):
        pass
    return {"model": model, "supported": False, "reason": "No reviewed idle-only resource handoff backend"}
