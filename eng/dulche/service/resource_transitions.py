"""Persistent model reservations for independently supervised cyclic training; private API only."""

from __future__ import annotations

import json
import os
import re
import threading
import time

import training_park as park
import training_handoff as handoff
from state import Fault

KEY = "training-resource-window"
OWNER = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}\Z")
ACTIVE = ("releasing", "held", "restoring", "blocked")


class ResourceWindows:
    def __init__(self, ctx):
        self.ctx = ctx
        self.worker = None

    def current(self):
        return self.ctx.state.get(KEY, {})

    def _devices(self, mid, requested=None):
        """Conservative union of known current and requested placements."""
        ctx = self.ctx
        spec = ctx.engines._spec(mid)

        def roles(row, settings=None):
            found = set(ctx.engines.physical_devices(row, settings))
            if not found and (settings or {}).get("gpu", row.get("gpu")) != "CPU":
                raise ValueError("Unknown physical placement")
            return found

        devices = roles(spec)
        observed = getattr(ctx, "cache", {}).get(mid)
        if observed:
            devices.update(roles(observed, observed.get("settings")))
        # Cold requests can use a saved profile different from the catalogue
        # default. A profile selection is not itself a hardware allocation.
        profile = ctx._prefs(mid).get("profile", "current")
        if profile not in ("current", "experimental"):
            saved = ctx.state.get("profiles:" + mid, {})
            devices.update(roles(spec, saved[profile]["settings"]))
        elif profile == "experimental":
            saved = ctx.state.get("profiles:" + mid, {})
            devices.update(roles(spec, saved.get(profile, {}).get("settings", {})))
        if requested is not None:
            devices.update(roles(spec, requested))
        return devices

    def reserved(self, mid, requested=None):
        with self.ctx.lock:
            doc = self.current()
            if doc.get("phase") not in ACTIVE:
                return False
            if any(e["id"] == mid for e in doc["models"]):
                return True
            try:
                devices = self._devices(mid, requested)
                reserved = set()
                for entry in doc["models"]:
                    captured = entry.get("physical_devices")
                    if not captured:
                        # Older records lack a captured placement. Resolve
                        # conservatively using current and saved settings.
                        reserved.update(self._devices(entry["id"], entry.get("settings")))
                    else:
                        reserved.update(captured)
                return bool(devices.intersection(reserved))
            except (OSError, ValueError, RuntimeError, KeyError, TypeError):
                # Do not infer disjoint hardware from missing metadata.
                return True

    def inference_waiter(self, mid):
        # Admission, owner replacement and demand publication share the same
        # controller lock. A late request must not signal a superseded window.
        with self.ctx.lock:
            d = self.current()
            if not d or not self.reserved(mid):
                return
            target = self.ctx.state.directory / (
                "training-window-demand-" + d["owner"] + ".json"
            )
            try:
                fd = os.open(
                    target, os.O_CREAT | os.O_EXCL | os.O_WRONLY | os.O_NOFOLLOW, 0o600
                )
            except FileExistsError:
                return
            # Existence is the conservative latch, even if a crash leaves an
            # incomplete diagnostic body. Never clear it for a live owner.
            with os.fdopen(fd, "w") as f:
                json.dump({"model": mid, "epoch": time.time()}, f)
                f.flush()
                os.fsync(f.fileno())


    def _save(self, doc):
        doc["updated_epoch"] = time.time()
        # Both keys are changed by one SQLite transaction. Duplicate late requests retain their
        # original receipt even after the next cycle starts.
        with self.ctx.state.transaction() as db:
            encoded = json.dumps(doc, allow_nan=False)
            for key in (KEY, KEY + ":" + doc["owner"]):
                db.execute(
                    "INSERT OR REPLACE INTO config(k,value) VALUES(?,?)", (key, encoded)
                )

    def status(self, owner=None):
        with self.ctx.lock:
            current = self.current()
            doc = self.ctx.state.get(KEY + ":" + owner, {}) if owner else current
            if not doc:
                return {"phase": "idle", "owner": None, "models": []}
            out = dict(doc)
            same_owner = current.get("owner") == doc["owner"]
            out["runner_active"] = bool(
                self.worker and self.worker.is_alive() and same_owner
            )
            marker = self.ctx.state.directory / (
                "training-window-demand-" + doc["owner"] + ".json"
            )
            try:
                marker.lstat()
            except FileNotFoundError:
                out["broker_inference_waiting"] = False
            except OSError:
                # An unreadable latch cannot establish absence of demand.
                out["broker_inference_waiting"] = True
            else:
                out["broker_inference_waiting"] = True
            if out["phase"] == "held":
                native = [e for e in doc["models"] if e.get("native")]
                # Historical receipts and an empty/unfinished release cannot
                # grant custody, even if a physical probe happens to succeed.
                complete = (
                    same_owner and current.get("phase") == "held" and bool(native)
                    and all(e.get("stage") == "parked"
                            and isinstance(e.get("release"), dict)
                            and e["release"].get("release_verified") is True
                            for e in native)
                )
                out["release_valid"] = False
                out["direct_inference_waiting"] = True
                if complete:
                    # Probe custody and foreground demand independently. An
                    # unavailable observation is never affirmative release or
                    # evidence of idle; retain the receipt for safe recovery.
                    try:
                        out["release_valid"] = all(
                            handoff.parked(self.ctx.engines, e["native"]) is True
                            for e in native
                        )
                    except (Fault, OSError, ValueError, RuntimeError, KeyError, TypeError):
                        pass
                    try:
                        out["direct_inference_waiting"] = any(
                            handoff.direct_waiting(e["native"]) is not False
                            for e in native
                        )
                    except (Fault, OSError, ValueError, RuntimeError, KeyError, TypeError):
                        pass
            return out

    def _idle(self, models, *, restoring=False):
        ctx = self.ctx
        if not restoring and (ctx.phase != "ready" or ctx.state.get("stop_all", False)):
            raise Fault(
                409,
                "Service admission or emergency stop does not permit a training window",
            )
        if ctx.transitions:
            raise Fault(409, "A model lifecycle operation is active")
        if hasattr(ctx, "swarm") and any(
            d["state"] in ("running", "pausing", "waiting_for_resources")
            for d in ctx.swarm._all()
        ):
            raise Fault(409, "An admitted swarm owns or may need the models")
        # A stopped/paused logical objective may still own tokenizer work.
        # Swarm uses this same RLock; sample its unsettled demand before any
        # physical reservation or restoration side effects. Unknown is busy.
        if hasattr(ctx, "swarm"):
            foreground = ctx.swarm.foreground_demand()
            if not isinstance(foreground, dict) or any(
                type(foreground.get(key)) is not int or foreground[key] != 0
                for key in ("active_objectives", "active_token_checks", "retiring_token_checks")
            ):
                raise Fault(409, "Swarm objective or token work is active or unverified")
        # The window also reserves physical peers, not only the named models.
        # Check durable tickets and unsettled controls under the same lock as
        # admission, including a stopped row whose execution is still draining.
        demand = {r[0] for r in ctx.state.db.execute(
            "SELECT DISTINCT model FROM runs WHERE state IN ('queued','running')"
        ).fetchall()}
        demand.update(a["model"] for a in ctx.jobs.active.values())
        if demand.intersection(models):
            raise Fault(409, "Selected inference is running or queued; no work was interrupted")
        if demand:
            try:
                selected = set().union(*(self._devices(mid) for mid in models))
                overlap = any(selected.intersection(self._devices(mid)) for mid in demand)
            except (OSError, ValueError, RuntimeError, KeyError, TypeError) as exc:
                raise Fault(409, "Cannot prove physical isolation from admitted inference") from exc
            if overlap:
                raise Fault(409, "Inference on a reserved physical peer is running or queued")


    def _start(self, doc, direction):
        doc.update(phase=direction, direction=direction, error=None)
        self._save(doc)
        self.worker = threading.Thread(
            target=self._run,
            args=(doc["owner"], direction),
            daemon=True,
            name="dulche-resource-window",
        )
        self.worker.start()
        return doc

    def acquire(self, owner, models):
        if not isinstance(owner, str) or not OWNER.fullmatch(owner):
            raise Fault(400, "Invalid training window owner")
        if (
            not isinstance(models, list)
            or not 1 <= len(models) <= 8
            or not all(isinstance(mid, str) and 0 < len(mid) <= 200 for mid in models)
            or len(set(models)) != len(models)
        ):
            raise Fault(400, "Select one to eight distinct registered model IDs")
        with self.ctx.lock:
            old = self.ctx.state.get(KEY + ":" + owner)
            if old and [e["id"] for e in old["models"]] != models:
                raise Fault(409, "This owner already identifies a different window")
            if old and old["phase"] == "restored":
                return old
            current = self.current()
            if current.get("phase") in ACTIVE and current["owner"] != owner:
                raise Fault(409, "Another cycle owns the resource window")
            if old:
                if (
                    old["phase"] == "held"
                    or old["direction"] != "releasing"
                    or self.worker
                    and self.worker.is_alive()
                ):
                    return self.status(owner)
                self._idle(models)
                return self._start(old, "releasing")
            generation = self.ctx.state.get("stop_generation", 0)
            self._idle(models)
            entries = []
            for mid in models:
                m = self.ctx.model(mid)
                pref = self.ctx._prefs(mid)
                if m.get("swarm_residency") or m["state"] in (
                    "loading",
                    "unloading",
                    "resuming",
                    "suspending",
                    "failed",
                ):
                    raise Fault(
                        409, "A selected model has a foreign or unsettled lifecycle"
                    )
                physical = self.ctx.engines.status(mid)
                if physical["state"] == "loaded" and (
                    pref.get("manual")
                    or pref.get("pressure")
                    or not physical.get("managed")
                ):
                    raise Fault(
                        409,
                        "Cannot park a model with conflicting suspension or external ownership",
                    )
                if physical["state"] not in ("loaded", "unloaded"):
                    raise Fault(409, "Selected model has no stable physical state")
                if (
                    physical["state"] == "loaded"
                    and handoff.owner_active(self.ctx.state.directory, mid)
                ):
                    raise Fault(
                        409,
                        "The independent Qwen CLI turn still owns its context; retry after it exits",
                    )
                native = (
                    handoff.inspect(self.ctx.engines, mid)
                    if physical["state"] == "loaded" or physical.get("native_sleeping")
                    else None
                )
                if native is not None and native.get("backend"):
                    native = {**native, "resource_owner": owner}
                entries.append(
                    {
                        "id": mid,
                        "prior_state": physical["state"],
                        "profile_id": m.get("active_profile_id", "current"),
                        "settings": dict(m.get("settings", {})),
                        "physical_devices": sorted(self._devices(mid, physical.get("settings"))),
                        "native": native,
                        "stage": "planned" if native else "unchanged",
                        "release": None,
                    }
                )
            if not any(e.get("native") for e in entries):
                raise Fault(
                    409,
                    "No loaded managed model was selected; no release capacity can be verified",
                )
            return self._start(
                {
                    "version": 1,
                    "owner": owner,
                    "created_epoch": time.time(),
                    "stop_generation": generation,
                    "models": entries,
                },
                "releasing",
            )

    def release(self, owner):
        if not isinstance(owner, str) or not OWNER.fullmatch(owner):
            raise Fault(400, "Invalid training window owner")
        with self.ctx.lock:
            doc = self.ctx.state.get(KEY + ":" + owner)
            if not doc:
                raise Fault(404, "Unknown training resource window")
            if doc["phase"] == "restored":
                return doc
            if self.current().get("owner") != owner:
                raise Fault(409, "Resource window owner changed")
            if self.worker and self.worker.is_alive():
                # Repeated release requests observe the same asynchronous restore.
                # They must not start another worker or report normal progress as
                # a failed transition. Ownership is checked before this branch.
                if doc["phase"] == "restoring":
                    return self.status(owner)
                raise Fault(409, "A resource transition is still executing")
            self._idle([e["id"] for e in doc["models"]], restoring=True)
            park.require_no_training(self.ctx.state.directory)
            return self._start(doc, "restoring")

    def _check(self, doc, mid, direction):
        with self.ctx.lock:
            self._idle([mid], restoring=direction == "restoring")
            if self.current().get("owner") != doc["owner"]:
                raise Fault(409, "Training window ownership changed")
            pref = self.ctx._prefs(mid)
            allowed = not (
                self.ctx.phase != "ready"
                or self.ctx.state.get("stop_all", False)
                or self.ctx.state.get("stop_generation", 0) != doc.get("stop_generation", 0)
                or pref.get("manual") or pref.get("pressure")
                or pref.get("training_skip_restore") == doc["owner"]
            )
            if direction == "releasing" and not allowed:
                raise Fault(409, "A Stop or suspension superseded this resource window")
            return allowed

    def _run(self, owner, direction):
        with self.ctx.lock:
            doc = self.current()
        if doc.get("owner") != owner:
            return
        try:
            entries = doc["models"] if direction == "releasing" else reversed(doc["models"])
            for e in entries:
                if not e.get("native"):
                    continue
                mid = e["id"]
                check = lambda: self._check(doc, mid, direction)
                with self.ctx.lock:
                    allowed = check()
                    if (direction == "releasing" and e["stage"] == "parked"
                            and handoff.parked(self.ctx.engines, e["native"])):
                        continue
                    if direction == "restoring" and e["stage"] in ("planned", "restored", "unchanged"):
                        continue
                    e["stage"] = "unloading" if direction == "releasing" else "restoring"
                    self._save(doc)
                if direction == "releasing":
                    e["checkpoint"] = handoff.checkpoint(
                        self.ctx.state.directory, owner, e["native"], check=check)
                    with self.ctx.lock:
                        self._save(doc)
                    check()
                    if handoff.owner_active(self.ctx.state.directory, mid):
                        raise Fault(409, "The model's independent context owner became active")
                    e["release"] = handoff.park(self.ctx.engines, e["native"], check=check)
                    if not e["release"].get("release_verified"):
                        raise Fault(409, "Physical release was not verified")
                    e["stage"] = "parked"
                else:
                    park.require_no_training(self.ctx.state.directory)
                    e["restore"] = handoff.restore(
                        self.ctx.engines, e["native"], load=allowed, check=check)
                    e["stage"] = "restored"
                with self.ctx.lock:
                    self._save(doc)
            doc["phase"] = "held" if direction == "releasing" else "restored"
        except Exception as exc:
            doc.update(phase="blocked", error=str(exc)[:600])
        finally:
            with self.ctx.lock:
                self._save(doc)
            try:
                self.ctx.refresh()
            except (RuntimeError, OSError):
                pass

    def handle(self, method, action, body, query):
        if method == "GET" and action == "capabilities":
            models = query.get("model", [])
            if not 1 <= len(models) <= 8 or not all(isinstance(mid, str) and 0 < len(mid) <= 200 for mid in models):
                raise Fault(400, "Select one to eight model query parameters")
            return 200, {"models": [handoff.capabilities(self.ctx.engines, mid) for mid in models]}
        if method == "GET" and action is None:
            return 200, self.status((query.get("owner") or [None])[0])
        if (
            method == "POST"
            and action == "acquire"
            and set(body) == {"owner", "models"}
        ):
            return 202, self.acquire(body["owner"], body["models"])
        if method == "POST" and action == "release" and set(body) == {"owner"}:
            return 202, self.release(body["owner"])
        raise Fault(400, "Invalid training window operation")
