"""Persistent physical GPU intent, applied only at the next engine start.

The mode is a connection contract, not a CUDA architecture spoof. In particular,
a selected V100 must use the owned VM and the frozen Volta Forever RPC recipe.
Existing running lifetimes are never changed by saving settings.
"""
from __future__ import annotations

from contextlib import nullcontext
import copy
import json
import re
import time

from state import Fault

KEY = "inference:gpu-connections"
UUID = re.compile(r"GPU-[a-fA-F0-9]{8}(?:-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}\Z")
OPTIONS = [
    {"id": "modern", "label": "Modern Generation",
     "description": "Use the installed native GPU runtime."},
    {"id": "tesla-v100-vm", "label": "Tesla V100",
     "description": "Isolated in a VM; uses Volta Forever for maximum compatibility."},
]


class GPUConnections:
    def __init__(self, ctx, *, inventory=None):
        self.ctx, self.state = ctx, ctx.state
        self._inventory = inventory or getattr(ctx.engines, "gpu_inventory", lambda: [])
        self._cached = None
        self._sampled = 0.0

    def _discover(self, *, fresh=False):
        # A view may poll frequently; admission always asks for a new observation.
        if not fresh and self._cached is not None and time.monotonic() - self._sampled < 3:
            return copy.deepcopy(self._cached)
        rows = self._inventory()
        result = {}
        for row in rows:
            uid = row.get("id", row.get("uuid", ""))
            if not isinstance(uid, str) or not UUID.fullmatch(uid):
                continue  # Numeric CUDA ordinals and names are not stable identities.
            if uid in result:
                raise Fault(503, "GPU discovery returned a duplicate physical identity")
            result[uid] = {**row, "id": uid, "name": str(row.get("name", uid))}
        self._cached, self._sampled = result, time.monotonic()
        return copy.deepcopy(result)

    def _busy(self):
        if getattr(self.ctx, "phase", "ready") != "ready":
            return "The service is not ready to change inference settings."
        if getattr(self.ctx, "transitions", {}):
            return "Wait for model loading or unloading to finish."
        if getattr(getattr(self.ctx, "jobs", None), "active", {}):
            return "Wait for active inference to finish."
        if self.state.db.execute("SELECT 1 FROM runs WHERE state IN ('queued','running') LIMIT 1").fetchone():
            return "Wait for admitted or queued inference to finish."
        window = self.state.get("training-resource-window", {})
        if window.get("phase") in ("releasing", "held", "restoring", "blocked"):
            return "Wait for the training or maintenance resource window to finish."
        for op_id in self.state.get("inference:operations", []):
            if self.state.get("inference:operation:" + op_id, {}).get("state") in {
                "queued", "running", "validating", "applying", "restoring"
            }:
                return "Wait for the inference operation to finish."
        return None

    def _qualification(self):
        try:
            self._pool()
            mixed = {"ready": False, "experimental_ready": True,
                     "scope": "fixed-inkling-completed-greedy-fixture",
                     "reason": "The fixed Inkling CUDA/RPC completed-answer fixture passed. Broader context, batching, cancellation, worker recovery and native Thunder qualification remain pending."}
        except (OSError, ValueError, RuntimeError) as exc:
            mixed = {"ready": False, "experimental_ready": False, "reason": str(exc)}
        # A working CUDA/RPC pool is not evidence of native Thunder across VMs.
        return {"native_thunder": {"ready": False, "reason": "Native Thunder across the host and V100 VM is not qualified."},
                "mixed_gpu": mixed}

    def _pool(self):
        from pooled_engine import source
        from volta_forever import require_pool
        _, recipe = source(self.ctx.engines.root)
        require_pool(recipe)
        return recipe

    def _availability(self, row, mode):
        from pooled_backend import RTX_UUID
        from v100_recover import V100_UUID
        if not row.get("available", True):
            return False, row.get("reason") or "The physical GPU is currently unavailable."
        if mode == "modern":
            if "v100" in row["name"].lower():
                return False, "Tesla V100 requires its isolated VM and pinned Volta Forever runtime."
            if row.get("location", "host") != "host" or row["id"] != RTX_UUID:
                return False, "No native launcher is registered for this physical GPU."
            return True, None
        if row.get("location") != "vm" or row["id"] != V100_UUID or "v100" not in row["name"].lower():
            return False, "The isolated guest has not verified this physical Tesla V100."
        try:
            recipe = self._pool()
            if recipe.get("v100_uuid") != row["id"]:
                raise ValueError("The pooled runtime is pinned to a different V100.")
        except (OSError, ValueError, RuntimeError) as exc:
            return False, str(exc)
        return True, None

    def _view(self, observed):
        saved = self.state.get(KEY)
        preferences = {row["id"]: row for row in saved["devices"]} if saved else {}
        devices = []
        for uid in sorted(observed.keys() | preferences.keys()):
            live = observed.get(uid)
            old = preferences.get(uid, {})
            row = live or {**old, "available": False,
                           "reason": "This saved physical GPU is offline or absent."}
            mode = old.get("connection_kind", "tesla-v100-vm" if "v100" in row["name"].lower() else "modern")
            available, reason = self._availability(row, mode)
            devices.append({
                "id": uid, "name": row["name"], "connection_kind": mode,
                "enabled": old.get("enabled", saved is None and mode == "modern"),
                "available": available, "reason": reason,
            })
        busy = self._busy()
        return {"schema": 1, "revision": saved["revision"] if saved else 0,
                "options": copy.deepcopy(OPTIONS), "devices": devices,
                "selection_state": "configured" if saved else "automatic",
                "apply": "next-start", "can_apply": busy is None, "apply_reason": busy,
                "qualification": self._qualification()}

    def view(self):
        observed = self._discover()
        with self.state.lock:
            return self._view(observed)

    def update(self, body):
        if not isinstance(body, dict) or set(body) != {"revision", "devices"}:
            raise Fault(400, "GPU settings require revision and the complete devices list")
        if type(body["revision"]) is not int or body["revision"] < 0 or not isinstance(body["devices"], list):
            raise Fault(400, "Invalid GPU settings revision or devices")
        if len(body["devices"]) > 64:
            raise Fault(400, "Too many GPU connections")
        observed = self._discover(fresh=True)
        # Serialize with EngineManager's lifetime transition, then SQLite. A
        # save cannot split one load between its admission and launch recipe.
        with getattr(self.ctx.engines, "thread_lock", nullcontext()):
            with self.state.transaction():
                current = self._view(observed)
                if body["revision"] != current["revision"]:
                    raise Fault(409, "GPU settings changed; refresh before saving")
                if not current["can_apply"]:
                    raise Fault(409, current["apply_reason"])
                known = {row["id"]: row for row in current["devices"]}
                selected = {}
                for item in body["devices"]:
                    if not isinstance(item, dict) or set(item) != {"id", "connection_kind", "enabled"}:
                        raise Fault(400, "Each GPU requires id, connection_kind and enabled")
                    uid, mode = item["id"], item["connection_kind"]
                    if not isinstance(uid, str) or uid not in known:
                        raise Fault(400, "Unknown physical GPU identity")
                    if uid in selected:
                        raise Fault(400, "Duplicate physical GPU identity")
                    if not isinstance(mode, str) or mode not in {option["id"] for option in OPTIONS} or type(item["enabled"]) is not bool:
                        raise Fault(400, "Unknown GPU connection kind or invalid enabled value")
                    is_v100 = "v100" in known[uid]["name"].lower()
                    if (mode == "tesla-v100-vm") != is_v100:
                        raise Fault(400, "The connection kind does not match this physical GPU")
                    selected[uid] = {**item, "name": known[uid]["name"],
                                     "location": observed.get(uid, {}).get("location",
                                         "vm" if is_v100 else "host")}
                if set(selected) != set(known):
                    raise Fault(409, "GPU inventory changed; submit the complete refreshed devices list")
                saved = {"schema": 1, "revision": current["revision"] + 1,
                         "devices": [selected[uid] for uid in sorted(selected)]}
                self.state.set(KEY, saved)
                self.state.audit("inference.gpus.update", "physical-devices", saved)
                return self._view(observed)

    def demand(self, spec, settings=None):
        """Called inside EngineManager._change before any GPU process starts."""
        from engine_profiles import EngineBusy, INKLING_POOL
        from pooled_backend import RTX_UUID
        from v100_recover import V100_UUID
        saved = self.state.get(KEY)
        if saved is None:
            return  # Preserve existing deployment defaults until explicitly saved.
        roles = self.ctx.engines.physical_devices(spec, settings)
        if not roles:
            return
        observed = self._discover(fresh=True)
        preferences = {row["id"]: row for row in saved["devices"]}
        mapping = {"rtx5080": RTX_UUID, "v100": V100_UUID}
        for role in roles:
            uid = mapping.get(role)
            selected = preferences.get(uid)
            if not selected or selected["enabled"] is not True:
                raise EngineBusy("The required physical GPU is disabled in inference settings: " + role)
            live = observed.get(uid)
            if live is None:
                raise EngineBusy("The selected physical GPU is offline or absent: " + role)
            available, reason = self._availability(live, selected["connection_kind"])
            if not available:
                raise EngineBusy(reason)
            if role == "rtx5080" and spec.get("kind") == "managed-strata":
                _, config = self.ctx.engines._managed_serving()._profile(spec["id"])
                vision = config.get("vision") or {}
                if (config.get("env", {}).get("CUDA_VISIBLE_DEVICES") != uid
                        or vision.get("env", {}).get("CUDA_VISIBLE_DEVICES", uid) != uid
                        or vision.get("cuda_device") is not None and vision.get("env", {}).get("CUDA_VISIBLE_DEVICES") != uid):
                    raise EngineBusy("The managed native text and vision launchers must pin the selected physical GPU UUID; review this immutable registration.")
            if role == "v100" and spec["id"] != INKLING_POOL:
                raise EngineBusy("This model's V100 launcher does not support the pinned Volta Forever VM route; native cross-VM Thunder is not qualified.")

    def native_config(self, config):
        """Pin generated text/vision child environments without changing source."""
        if self.state.get(KEY) is None:
            return config
        from pooled_backend import RTX_UUID
        result = copy.deepcopy(config)
        result.setdefault("env", {})["CUDA_VISIBLE_DEVICES"] = RTX_UUID
        if isinstance(result.get("vision"), dict):
            result["vision"].setdefault("env", {})["CUDA_VISIBLE_DEVICES"] = RTX_UUID
        return result

    def pool_recipe(self, recipe):
        """Bind the launch record to the selection which admitted this lifetime."""
        saved = self.state.get(KEY)
        if saved is None:
            return recipe
        from volta_forever import require_pool
        require_pool(recipe)
        return {**recipe, "gpu_connections_revision": saved["revision"],
                "gpu_connections": copy.deepcopy(saved["devices"])}
