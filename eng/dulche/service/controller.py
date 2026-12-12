"""Model admission, user policy and frontend lifetime belong to the supervised daemon."""

from pathlib import Path
import contextlib
import errno
import json
import logging
import threading
import time

from agent_concurrency import (
    plan_agent_concurrency,
    policy_from_settings,
    validate_profile_settings as validate_agent_concurrency_settings,
)
from engine_profiles import (
    BASALT_VOLTA_SLOTS,
    EngineBusy,
    EngineError,
    find_basalt_installation,
    find_basalt_volta_installation,
    register_basalt_installation as _register_basalt_installation,
    register_basalt_volta_installation as _register_basalt_volta_installation,
)
from jobs import Scheduler
from pressure import HostSampler
from state import State, Fault, identity

LOG = logging.getLogger("dulche")
POLICIES = {"always", "resources", "active", "never"}
RECOVERY_LIMIT = 3
RECOVERY_WINDOW_SECONDS = 300
STARTUP_BUSY_LIMIT = 3


def gpu_matches(label, device):
    label = {"rtx5080": "RTX 5080", "v100": "Tesla V100"}.get(label, label)
    plain = lambda text: str(text).lower().replace("nvidia", "").replace("geforce", "").strip()
    return any(plain(label) == plain(device[k])
               or (k == "name" and plain(label) and plain(label) in plain(device[k]))
               for k in ("id", "name", "gpu", "uuid", "index") if device.get(k) is not None)


def model_uses_gpu(model, device):
    return any(gpu_matches(label, device) for label in
               [model.get("gpu"), *model.get("physical_devices", [])])


def process_start(pid):
    try:
        return Path(f"/proc/{int(pid)}/stat").read_text().rsplit(")", 1)[1].split()[19]
    except (OSError, ValueError, IndexError):
        return None


class Controller:
    def __init__(self, directory, engines, catalog, *, interval=4, cooldown=30):
        self.state = State(directory)
        self.engines, self.catalog = engines, catalog
        self.lock = self.state.lock
        from inference_maintenance import InferenceWindows

        self.training_windows = InferenceWindows(self)
        self._agent_apply_lock = threading.Lock()
        self.transitions = {}
        self.transition_workers = {}
        self.cache = {}
        self._refresh_generation = 0
        self._published_refresh_generation = 0
        self.resources = {}
        self.errors = {}
        self.instance = identity()
        self.boot = Path("/proc/sys/kernel/random/boot_id").read_text().strip()
        saved_frontends = self.state.get("frontends", {})
        if saved_frontends.get("boot_id") != self.boot:
            saved_frontends = {}
        self.sessions = saved_frontends.get("sessions", {})
        self.leases = saved_frontends.get("leases", {})
        self.reconcile_startup = True
        saved_requests = self.state.get("pressure_requests", {})
        self.requests = (
            saved_requests.get("requests", {})
            if saved_requests.get("boot") == self.boot
            else {}
        )
        self.healthy_since = None
        self.bad_samples = 0
        self.cooldown = cooldown
        self.previous_gpu_free = {}
        closing = self.state.get("close_intent")
        self.phase = (
            ("draining" if closing == "active" else "stopping") if closing else "ready"
        )
        self.shutdown_requested = threading.Event()
        self.finished = threading.Event()
        self.stop_server = None
        self.sampler = HostSampler(directory)
        self.refresh()
        from inference_management import InferenceManagement
        self.inference = InferenceManagement(self)
        self.engines.inference_management = self.inference
        from gpu_connections import GPUConnections
        self.gpu_connections = GPUConnections(self)
        self.engines.gpu_connections = self.gpu_connections
        self.jobs = Scheduler(
            self.state, engines, self.permit, self.capacity,
            admit=self.admit, prepare=self.prepare_model, recover=self.recover_engine,
        )
        self.upgrade_deadline = None
        from swarm import Swarm

        self.swarm = Swarm(self)
        from procedure import Procedure

        self.procedures = Procedure(self)
        from task_schedules import TaskSchedules
        from training_api import TrainingApi

        self.task_schedules = TaskSchedules(self.jobs)
        self.training_api = TrainingApi(self.state, scheduler=self.jobs)
        self.interval = interval
        self.monitor = threading.Thread(
            target=self._monitor, name="dulche-monitor", daemon=True
        )
        self.monitor.start()
        from aggregate_speed import AggregateSpeed
        self.aggregate_speed = AggregateSpeed()
        self.speed_monitor = threading.Thread(target=self._speed_monitor, name="dulche-speed", daemon=True)
        self.speed_monitor.start()
        if closing:
            threading.Thread(
                target=self._end_lifecycle, args=(closing,), daemon=True
            ).start()

    def refresh(self):
        # Model probes can overlap a lifecycle worker's post-operation probe.
        # Keep slow I/O outside State.lock, while preventing an older result
        # from replacing a newer successfully published lifecycle observation.
        with self.lock:
            self._refresh_generation += 1
            generation = self._refresh_generation
        observed = {r["id"]: dict(r) for r in self.engines.models()}
        imported = {r["id"]: dict(r) for r in self.catalog.installed()}
        for k, row in imported.items():
            if k not in observed:
                observed[k] = {
                    **row,
                    "state": "unloaded",
                    "engine": row.get("backend"),
                    "gpu": None,
                    "serving_supported": False,
                }
        with self.lock:
            if generation > self._published_refresh_generation:
                self.cache = observed
                self._published_refresh_generation = generation

    def _prefs(self, mid):
        return self.state.get("model:" + mid, {})

    def model(self, mid):
        with self.lock:
            if mid not in self.cache and mid.startswith("local-"):
                try:
                    rec = self.catalog.get(mid)
                    self.cache[mid] = {
                        **rec,
                        "state": "unloaded",
                        "engine": rec.get("backend"),
                        "gpu": "CPU",
                        "serving_supported": False,
                    }
                except KeyError:
                    pass
            if mid not in self.cache:
                raise Fault(404, "Unknown installed model")
            row = dict(self.cache[mid])
            opts = self._prefs(mid)
            row["manual_suspended"] = bool(opts.get("manual"))
            row["profile_id"] = opts.get("profile", "current")
            row["pressure_suspended"] = bool(opts.get("pressure"))
            if mid in self.transitions:
                row["state"] = self.transitions[mid]
            elif mid in self.errors:
                row.update(state="failed", error=self.errors[mid])
            elif opts.get("manual"):
                row["state"] = "suspended"
            elif opts.get("pressure"):
                row["state"] = "waiting_for_resources"
            startup_wait = opts.get("startup_wait", {})
            row["startup_wait"] = dict(startup_wait) if startup_wait else None
            if (startup_wait and row["state"] in ("unloaded", "failed")
                    and mid not in self.transitions and mid not in self.errors
                    and not (opts.get("manual") or opts.get("pressure"))):
                if startup_wait.get("exhausted"):
                    row.update(state="failed", error=startup_wait["last_error"])
                else:
                    row["state"] = "waiting_for_resources"
            recovery = self.state.get("recovery:" + mid, {})
            if recovery.get("pending") and mid not in self.transitions and not (
                opts.get("manual") or opts.get("pressure")
            ):
                row["state"] = "recovering"
            row["recovery"] = {
                "attempts": len(self._recovery_attempts(recovery)),
                "limit": RECOVERY_LIMIT,
                "window_seconds": RECOVERY_WINDOW_SECONDS,
                "pending": bool(recovery.get("pending")),
                "exhausted": bool(recovery.get("exhausted")),
                "retry_at": recovery.get("retry_at"),
                "last_error": recovery.get("last_error"),
            }
            row["can_start"] = bool(
                self.phase == "ready" and row.get("serving_supported") is not False
                and not opts.get("manual")
                and not opts.get("pressure") and not self.training_windows.reserved(mid)
                and (row["state"] in ("loaded", "unloaded", "failed", "loading", "resuming", "recovering")
                     or (row["state"] == "waiting_for_resources" and startup_wait))
                and (not startup_wait.get("exhausted") or row["state"] == "loaded")
                and mid not in self.errors and not recovery.get("exhausted")
                and (not opts.get("swarm_residency") or row["state"] == "loaded")
                and (not row.get("format") or str(row["format"]).lower() in ("gguf", "basalt", "basalt-volta"))
            )
            row["last_operation"] = opts.get("last_operation")
            row["active_profile_id"] = opts.get("active_profile", row["profile_id"])
            row["swarm_residency"] = opts.get("swarm_residency")
            if self.training_windows.reserved(mid):
                row["training_window"] = self.training_windows.current()["owner"]
            row.setdefault("name", mid)
            return row

    def status(self):
        with self.lock:
            return {
                "version": 1,
                "instance_id": self.instance,
                "service": "Dulche",
                "phase": self.phase,
                "accepting": self.phase == "ready",
                "policy": self.state.get("policy", "never"),
                "models": [self.model(k) for k in self.cache],
                "agents": self.jobs.state.recent(32),
                "stop_all": self.state.get("stop_all", False),
                "resources": self.resources,
                "service_error": self.errors.get("__service__"),
            }

    def permit(self, mid, queued=False):
        with self.lock:
            row = self.model(mid)
            if row.get("serving_supported") is False:
                raise Fault(422, "This catalogue entry has no installed serving backend")
            if self.training_windows.reserved(mid):
                self.training_windows.inference_waiter(mid)
                raise Fault(
                    409,
                    "The model has a checkpointed training resource window; retry after restoration",
                )
            if self.phase != "ready" and not (queued and self.phase == "draining"):
                raise Fault(503, "The service is draining or stopping")
            if row["state"] != "loaded":
                raise Fault(409, "Model unavailable: " + str(row["state"]))

    @staticmethod
    def _recovery_attempts(recovery):
        now = time.time()
        return [at for at in recovery.get("attempts", [])
                if isinstance(at, (int, float)) and 0 <= now - at < RECOVERY_WINDOW_SECONDS]

    def admit(self, mid, queued=False):
        """Admit a durable request while its managed model is still cold."""
        with self.lock:
            row = self.model(mid)
            if row.get("serving_supported") is False:
                raise Fault(422, "This catalogue entry has no installed serving backend")
            if self.training_windows.reserved(mid):
                self.training_windows.inference_waiter(mid)
                raise Fault(409, "The model has a checkpointed training resource window; retry after restoration")
            if self.phase != "ready" and not (queued and self.phase == "draining"):
                raise Fault(503, "The service is draining or stopping")
            if row["manual_suspended"]:
                raise Fault(409, "Use Resume to clear manual suspension")
            if row["pressure_suspended"]:
                raise Fault(409, "Model is waiting for resources")
            if self._prefs(mid).get("swarm_residency") and row["state"] != "loaded":
                raise Fault(409, "Wait for the owning swarm to finish its model residency transition")
            if row["recovery"]["exhausted"]:
                raise Fault(503, "Automatic recovery paused after repeated engine failures; inspect the error and explicitly retry Load")
            startup_wait = row.get("startup_wait") or {}
            if startup_wait.get("exhausted") and row["state"] != "loaded":
                raise Fault(503, "Automatic startup paused after resource contention; explicitly retry Load: "
                            + startup_wait["last_error"])
            if mid in self.errors:
                raise Fault(503, self.errors[mid])
            if (row["state"] not in ("loaded", "unloaded", "failed", "loading", "resuming", "recovering")
                    and not (row["state"] == "waiting_for_resources" and startup_wait)):
                raise Fault(409, "Model unavailable: " + str(row["state"]))
            if row.get("format") and str(row["format"]).lower() not in ("gguf", "basalt", "basalt-volta"):
                raise Fault(422, "No installed serving adapter for " + str(row["format"]))
            return row

    def prepare_model(self, mid):
        """Start exactly one controller-owned transition; the dispatcher never waits under its lock."""
        with self.lock:
            row = self.admit(mid, queued=True)
            if row["state"] == "loaded":
                return True
            if mid in self.transitions:
                return False
            startup_wait = row.get("startup_wait") or {}
            if time.time() < startup_wait.get("retry_at", 0):
                return False
            recovery = self.state.get("recovery:" + mid, {})
            if recovery.get("pending"):
                if self.state.get("stop_all", False):
                    raise Fault(409, "Automatic recovery is paused by the emergency stop")
                if time.time() < recovery.get("retry_at", 0):
                    return False
                attempts = self._recovery_attempts(recovery)
                if len(attempts) >= RECOVERY_LIMIT:
                    self._queue_recovery(mid, recovery.get("last_error", "Engine failed"))
                    self.admit(mid, queued=True)
                self.change(mid, "recover", automatic=True)
            else:
                self.change(mid, "load", automatic=True)
            return False

    def ensure_model(self, mid, *, timeout=420, cancel_event=None):
        """Share the queue's cold-start path with token counting and other read-only preflight."""
        if type(timeout) not in (int, float) or not 0 < timeout <= 600:
            raise Fault(400, "Model readiness timeout must be between zero and 600 seconds")
        deadline = time.monotonic() + timeout
        while True:
            if cancel_event is not None and cancel_event.is_set():
                raise Fault(409, "Model readiness wait was cancelled")
            with self.lock:
                self.admit(mid)
                if self.prepare_model(mid):
                    return self.model(mid)
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise Fault(504, "Model did not become ready before the request deadline")
            self.finished.wait(min(0.1, remaining))
            if self.finished.is_set():
                raise Fault(503, "Service shutdown in progress")

    def _queue_recovery(self, mid, error):
        """Only call while holding the controller lock and after proving prior managed ownership."""
        recovery = self.state.get("recovery:" + mid, {})
        attempts = self._recovery_attempts(recovery)
        exhausted = len(attempts) >= RECOVERY_LIMIT
        recovery.update(
            attempts=attempts, pending=not exhausted, exhausted=exhausted,
            last_error=str(error)[:1200],
            retry_at=time.time() + min(120, min(5, self.cooldown) * (2 ** len(attempts))),
        )
        self.state.set("recovery:" + mid, recovery)
        if exhausted:
            self.errors[mid] = "Automatic recovery paused after repeated failures: " + str(error)[:1000]
        else:
            self.errors.pop(mid, None)
        self.state.audit("model.recovery", mid, {
            "pending": not exhausted, "attempts": len(attempts), "error": str(error)[:1200],
        })
        return not exhausted

    def recover_engine(self, mid, error):
        """Recover a confirmed crashed managed engine, never a rejected prompt or an external process."""
        observed = (self.engines.status(mid) if hasattr(self.engines, "status") else
                    next((r for r in self.engines.models() if r["id"] == mid), {}))
        with self.lock:
            prior = self.cache.get(mid, {})
            pref = self._prefs(mid)
            if (self.phase != "ready" or self.state.get("stop_all", False)
                    or pref.get("manual") or pref.get("pressure")
                    or self.training_windows.reserved(mid)
                    or pref.get("swarm_residency")
                    or not (pref.get("recovery_owned") or (prior.get("managed") and pref.get("want")))):
                return False
            if observed.get("ownership") == "external-strata" or observed.get("state") not in ("failed", "unloaded"):
                return False
            if observed:
                self.cache[mid] = dict(observed)
            if mid in self.transitions:
                return self.transitions[mid] == "recovering"
            recovery = self.state.get("recovery:" + mid, {})
            if recovery.get("exhausted"):
                return False
            if recovery.get("pending"):
                return True
            return self._queue_recovery(mid, error)

    def _capacity_ceiling(self, mid, row):
        # Native Inkling's observed slot count is the admission limit. Basalt's
        # donor-reported slot cap is the measured backend limit (8 slots at
        # the 65536-per-worker floor). Other model adapters retain their
        # existing cap until separately qualified.
        if mid == "qwen4-35b-a3b-basalt-nvfp4":
            return 8
        if mid == "basalt-volta-sm70":
            return BASALT_VOLTA_SLOTS
        return 64 if mid == "inkling-2-mini-strata-sq-10" and row.get("state") == "loaded" else 12

    def _agent_concurrency_plan(self, mid, settings):
        """Derive confirmed agent slots for a profile at load time from its persisted policy.

        Returns None for legacy profiles without agent-concurrency keys (existing capacity
        rules apply untouched). For policy-bearing profiles the confirmed plan comes from the
        shared planner over the service's last polled GPU observations for this model's
        devices, minus the profile's measured resident weights/headroom, at its measured KV
        cost. Raises Fault(422) with the planner's reason when admission is refused: the load
        never starts and the context floor is never shrunk to fit.
        """
        merged = {}
        try:
            for entry in self.profiles(mid):
                if entry.get("id") == "current":
                    merged.update(entry.get("settings") or {})
                    break
        except Exception:
            merged = {}
        merged.update(settings or {})
        try:
            policy = policy_from_settings(merged)
        except ValueError as exc:
            raise Fault(422, f"Agent concurrency policy is invalid: {exc}")
        if policy is None:
            return None
        row = self.cache.get(mid, {})
        devices = []
        weights = merged.get("agent_weight_resident_bytes") or 0
        headroom = merged.get("agent_headroom_bytes") or 0
        for gpu in (getattr(self, "resources", {}) or {}).get("gpus", []) or []:
            if gpu.get("free_mib") is None or not model_uses_gpu(row, gpu):
                continue
            devices.append({
                "device_id": gpu.get("uuid") or gpu.get("name"),
                "available_bytes": int(gpu["free_mib"]) * 1024 * 1024,
                "resident_weight_bytes": int(weights),
                "headroom_bytes": int(headroom),
            })
        return plan_agent_concurrency(
            policy, devices, merged.get("agent_kv_bytes_per_token"),
            backend_slot_cap=self._capacity_ceiling(mid, row))

    def preview_agent_concurrency(self, mid, profile):
        """Read-only apply preview (s4.C.b.i.12): requested policy vs the confirmed plan the
        planner would admit right now from current observations. Never mutates state and
        never loads a model; a refusal is reported, not raised, so the editor can show the
        reason before the owner saves/applies anything."""
        entries = {entry["id"]: entry for entry in self.profiles(mid)}
        if profile not in entries:
            raise Fault(404, "Unknown performance profile")
        settings = {} if profile == "current" else entries[profile]["settings"]
        try:
            plan = self._agent_concurrency_plan(mid, settings)
        except Fault as exc:
            return {
                "profile_id": profile,
                "requested": None,
                "admitted": False,
                "confirmed_slots": 0,
                "guaranteed_context_tokens_per_worker": 0,
                "limiting_factor": "policy-validation",
                "reason": str(exc),
                "admitted_device_ids": [],
                "kv_budget_bytes": 0,
            }
        if plan is None:
            return {
                "profile_id": profile,
                "requested": None,
                "admitted": True,
                "confirmed_slots": None,
                "guaranteed_context_tokens_per_worker": None,
                "limiting_factor": "legacy",
                "reason": "No agent-concurrency policy in this profile; legacy capacity applies unchanged.",
                "admitted_device_ids": [],
                "kv_budget_bytes": 0,
            }
        return {"profile_id": profile, **plan}

    # ---- Per-session agent-concurrency apply (s4.C.b.i.12) ----
    # Preview (above) is read-only; apply records a durable attempt per model with the
    # requested plan, the confirmed allocation it produced, the previous allocation it
    # replaced, and a per-session outcome for every active run on the model. A refused
    # attempt changes nothing: sessions keep their previous allocation and the stored
    # confirmed plan is retained, so retry (after resources change) or restore (back to
    # the previous profile) are both well-defined from the attempt history.

    def _agent_apply_attempts(self, mid):
        attempts = self.state.get("agent-apply-attempts:" + mid, [])
        return attempts if isinstance(attempts, list) else []

    def _agent_apply_sessions(self, mid):
        active = getattr(self.jobs, "active", {}) or {}
        return [
            {"run_id": run, "model": control.get("model", mid)}
            for run, control in active.items()
            if isinstance(control, dict) and control.get("model", mid) == mid
        ]

    def _record_agent_apply(self, mid, attempt):
        attempts = [*self._agent_apply_attempts(mid), attempt][-20:]
        self.state.set("agent-apply-attempts:" + mid, attempts)
        self.state.audit("model.agent_apply", mid, {
            "attempt_id": attempt["id"], "profile_id": attempt["profile_id"],
            "state": attempt["state"], "sessions": len(attempt["sessions"]),
        })
        return attempt

    def _agent_apply_previous(self, mid):
        pref = self._prefs(mid)
        confirmed = pref.get("agent_concurrency_confirmed")
        confirmed = dict(confirmed) if isinstance(confirmed, dict) else None
        profile_id = (
            (confirmed or {}).get("profile_id") or pref.get("active_profile")
            or pref.get("profile") or "current"
        )
        return {"profile_id": profile_id, "confirmed": confirmed}

    @staticmethod
    def _agent_session_outcomes(sessions, admitted, confirmed_slots, guaranteed, previous_confirmed):
        previous = previous_confirmed or {}
        outcomes = []
        for index, session in enumerate(sessions):
            if admitted and (confirmed_slots is None or index < confirmed_slots):
                outcomes.append({
                    **session,
                    "outcome": "confirmed",
                    "confirmed_slots": confirmed_slots,
                    "guaranteed_context_tokens_per_worker": guaranteed,
                    "reason": (
                        "Confirmed under the applied allocation."
                        if confirmed_slots is not None
                        else "Confirmed under legacy capacity; no agent-concurrency policy applies."
                    ),
                })
            elif admitted:
                outcomes.append({
                    **session,
                    "outcome": "refused_retained",
                    "confirmed_slots": previous.get("confirmed_slots"),
                    "guaranteed_context_tokens_per_worker": previous.get(
                        "guaranteed_context_tokens_per_worker"),
                    "reason": (
                        f"Beyond the {confirmed_slots} confirmed slot(s) of the applied allocation; "
                        "retained its previous allocation until it drains."
                    ),
                })
            else:
                outcomes.append({
                    **session,
                    "outcome": "refused_retained",
                    "confirmed_slots": previous.get("confirmed_slots"),
                    "guaranteed_context_tokens_per_worker": previous.get(
                        "guaranteed_context_tokens_per_worker"),
                    "reason": "Application refused; retained its previous allocation unchanged.",
                })
        return outcomes

    def apply_agent_concurrency(self, mid, profile, retry_of=None, restore_of=None,
                                drain_timeout_seconds=None):
        """Apply a persisted profile's agent-concurrency policy and record the attempt.

        Derives the confirmed plan exactly as a load would; a refused plan (including an
        impossible context floor) records a refused attempt with per-session
        retained-previous outcomes and leaves the stored allocation untouched — the
        floor is never shrunk to manufacture admission. An admitted plan either updates
        the confirmed allocation in place (model already loaded on this profile; active
        sessions drain naturally under capacity()) or goes through the existing
        load/switch transition, which stores the same confirmed plan.

        Drain transaction for reloads: switching a loaded model with active sessions
        first marks the model draining (capacity() returns 0, so no new work dispatches
        while queued work is preserved), waits — without holding the state lock — for
        active sessions to finish naturally up to drain_timeout_seconds, and only then
        swaps profiles. Drained sessions are recorded as such under the previous
        allocation; a timeout refuses the attempt with the previous allocation (and
        still-draining marker cleared) retained. Returns the recorded attempt; only
        unknown models/profiles and invalid drain timeouts raise."""
        if drain_timeout_seconds is None:
            drain_timeout = 30.0
        elif type(drain_timeout_seconds) in (int, float) and 0 <= drain_timeout_seconds <= 120:
            drain_timeout = float(drain_timeout_seconds)
        else:
            raise Fault(400, "drain_timeout_seconds must be between 0 and 120.")
        with self._agent_apply_lock:
            # Prepare phase (locked): derive plan, previous allocation, sessions, path.
            with self.lock:
                entries = {entry["id"]: entry for entry in self.profiles(mid)}
                if profile not in entries:
                    raise Fault(404, "Unknown performance profile")
                settings = {} if profile == "current" else entries[profile]["settings"]
                previous = self._agent_apply_previous(mid)
                sessions = self._agent_apply_sessions(mid)
                try:
                    plan = self._agent_concurrency_plan(mid, settings)
                except Fault as exc:
                    plan = {
                        "requested": None, "admitted": False, "confirmed_slots": 0,
                        "guaranteed_context_tokens_per_worker": 0,
                        "limiting_factor": "policy-validation", "reason": str(exc),
                        "admitted_device_ids": [], "kv_budget_bytes": 0,
                    }
                admitted = plan is None or plan["admitted"]
                path = "refused"
                if admitted:
                    row = self.model(mid)
                    if row["state"] == "loaded" and row.get("active_profile_id") == profile:
                        path = "inplace"
                    elif row["state"] == "loaded" and sessions:
                        path = "drain"
                    else:
                        path = "change"
                if path == "drain":
                    pref = self._prefs(mid)
                    pref["agent_draining"] = {
                        "profile_id": profile,
                        "at": time.time(),
                        "timeout_seconds": drain_timeout,
                        "session_ids": [session["run_id"] for session in sessions],
                    }
                    self.state.set("model:" + mid, pref)
                    self.state.audit("model.agent_drain", mid, {
                        "profile_id": profile, "stage": "draining",
                        "sessions": len(sessions), "timeout_seconds": drain_timeout,
                    })

            # Drain phase (state lock NOT held): active sessions finish naturally while
            # capacity() refuses new dispatch; queued work stays queued for the swap.
            drain_required = path == "drain"
            drained = None
            waited = 0.0
            if drain_required:
                started = time.monotonic()
                deadline = started + drain_timeout
                while True:
                    with self.lock:
                        remaining = self._agent_apply_sessions(mid)
                    if not remaining:
                        drained = True
                        break
                    if self.finished.is_set() or time.monotonic() >= deadline:
                        drained = False
                        break
                    self.finished.wait(0.05)
                waited = round(time.monotonic() - started, 3)

            # Commit phase (locked): clear the marker in all outcomes, then apply/switch
            # or record the refusal against the retained previous allocation.
            with self.lock:
                if drain_required:
                    pref = self._prefs(mid)
                    pref.pop("agent_draining", None)
                    self.state.set("model:" + mid, pref)
                commit_sessions = self._agent_apply_sessions(mid)
                state = "refused"
                if admitted and drain_required and not drained:
                    admitted = False
                    plan = {
                        "requested": None if plan is None else plan.get("requested"),
                        "admitted": False, "confirmed_slots": 0,
                        "guaranteed_context_tokens_per_worker": 0,
                        "limiting_factor": "drain-timeout",
                        "reason": (
                            f"Drain timed out after {drain_timeout:g}s with "
                            f"{len(commit_sessions)} session(s) still active "
                            f"({', '.join(session['run_id'] for session in commit_sessions)}); "
                            "previous allocation retained and the profile was not applied. "
                            "Retry the apply after those sessions finish."),
                        "admitted_device_ids": [], "kv_budget_bytes": 0,
                    }
                    self.state.audit("model.agent_drain", mid, {
                        "profile_id": profile, "stage": "drain-timeout",
                        "waited_seconds": waited,
                    })
                elif admitted:
                    try:
                        row = self.model(mid)
                        if path == "inplace":
                            pref = self._prefs(mid)
                            if plan is not None:
                                pref["agent_concurrency_confirmed"] = {
                                    "confirmed_slots": plan["confirmed_slots"],
                                    "guaranteed_context_tokens_per_worker": plan[
                                        "guaranteed_context_tokens_per_worker"],
                                    "limiting_factor": plan["limiting_factor"],
                                    "admitted_device_ids": plan["admitted_device_ids"],
                                    "reason": plan["reason"],
                                    "profile_id": profile,
                                }
                            else:
                                pref.pop("agent_concurrency_confirmed", None)
                            self.state.set("model:" + mid, pref)
                        else:
                            self.change(
                                mid, "switch" if row["state"] == "loaded" else "load",
                                profile=profile)
                        state = "succeeded-legacy" if plan is None else "succeeded"
                        if restore_of is not None:
                            state = "restored"
                        if drained:
                            self.state.audit("model.agent_drain", mid, {
                                "profile_id": profile, "stage": "drained",
                                "waited_seconds": waited, "sessions": len(sessions),
                            })
                    except Fault as exc:
                        admitted = False
                        plan = {
                            "requested": None if plan is None else plan.get("requested"),
                            "admitted": False, "confirmed_slots": 0,
                            "guaranteed_context_tokens_per_worker": 0,
                            "limiting_factor": "apply-refused", "reason": str(exc),
                            "admitted_device_ids": [], "kv_budget_bytes": 0,
                        }
                confirmed_slots = None if plan is None else plan["confirmed_slots"]
                guaranteed = (
                    None if plan is None else plan["guaranteed_context_tokens_per_worker"])
                if drain_required and drained:
                    previous_confirmed = previous["confirmed"] or {}
                    original_ids = {session["run_id"] for session in sessions}
                    session_outcomes = [
                        {
                            **session,
                            "outcome": "drained",
                            "confirmed_slots": previous_confirmed.get("confirmed_slots"),
                            "guaranteed_context_tokens_per_worker": previous_confirmed.get(
                                "guaranteed_context_tokens_per_worker"),
                            "reason": (
                                "Finished under the previous allocation while this profile "
                                "drained; completed before the swap and not migrated."),
                        }
                        for session in sessions
                    ] + self._agent_session_outcomes(
                        [session for session in commit_sessions
                         if session["run_id"] not in original_ids],
                        False, None, None, previous["confirmed"])
                else:
                    session_outcomes = self._agent_session_outcomes(
                        sessions, admitted,
                        confirmed_slots if admitted else None, guaranteed,
                        previous["confirmed"])
                reason = (
                    "No agent-concurrency policy in this profile; legacy capacity applies unchanged."
                    if plan is None else plan.get("reason", ""))
                if admitted and drained:
                    reason += (
                        f" Drained {len(sessions)} active session(s) under the previous "
                        "allocation before applying; queued work was preserved for the swap.")
                # s4.C.b.i.5 vocabulary: an admitted apply whose per-session outcomes are
                # mixed (some confirmed under the new allocation, others retained under
                # the previous allocation beyond the confirmed slots) is a Partial result,
                # never a blanket success. Drained sessions finished under the previous
                # allocation by design and are not partial failures.
                partial_result = bool(admitted) and any(
                    outcome.get("outcome") == "refused_retained"
                    for outcome in session_outcomes)
                attempt = {
                    "id": identity(),
                    "model_id": mid,
                    "profile_id": profile,
                    "state": state,
                    "partial_result": partial_result,
                    "at": time.time(),
                    "retry_of": retry_of,
                    "restore_of": restore_of,
                    "requested": None if plan is None else plan.get("requested"),
                    "admitted": bool(admitted),
                    "confirmed_slots": confirmed_slots if admitted else 0,
                    "guaranteed_context_tokens_per_worker": guaranteed if admitted else 0,
                    "limiting_factor": (
                        "legacy" if plan is None else plan.get("limiting_factor")),
                    "reason": reason,
                    "admitted_device_ids": [] if plan is None else plan.get("admitted_device_ids", []),
                    "kv_budget_bytes": 0 if plan is None else plan.get("kv_budget_bytes", 0),
                    "previous": previous,
                    "drain": {
                        "required": drain_required,
                        "drained": drained,
                        "timeout_seconds": drain_timeout,
                        "waited_seconds": waited,
                    },
                    "sessions": session_outcomes,
                }
                return self._record_agent_apply(mid, attempt)

    def retry_agent_apply(self, mid, attempt_id=None, drain_timeout_seconds=None):
        """Re-derive and re-apply a refused attempt's profile under current observations.
        Retrying the latest succeeded attempt is idempotent: the recorded attempt is
        returned unchanged and no duplicate is written."""
        with self.lock:
            self.model(mid)
            attempts = self._agent_apply_attempts(mid)
            if not attempts:
                raise Fault(404, "No agent-concurrency apply attempt has been recorded for this model")
            source = None
            if attempt_id:
                source = next(
                    (a for a in reversed(attempts) if a.get("id") == attempt_id), None)
                if source is None:
                    raise Fault(404, "Unknown agent-concurrency apply attempt")
            else:
                source = attempts[-1]
            if source.get("state") in ("succeeded", "succeeded-legacy", "restored") \
                    and attempts and source is attempts[-1]:
                return source
        return self.apply_agent_concurrency(
            mid, source["profile_id"], retry_of=source["id"],
            drain_timeout_seconds=drain_timeout_seconds)

    def restore_agent_apply(self, mid, drain_timeout_seconds=None):
        """Re-apply the profile held before the latest successful application. The
        restore is itself a recorded attempt whose previous allocation is the one being
        restored away from, so a second restore toggles back. A profile that no longer
        exists fails loudly instead of silently falling back."""
        with self.lock:
            self.model(mid)
            attempts = self._agent_apply_attempts(mid)
            source = next((
                a for a in reversed(attempts)
                if a.get("state") in ("succeeded", "succeeded-legacy", "restored")
                and a.get("previous")), None)
            if source is None:
                raise Fault(404, "No successful agent-concurrency application with a previous allocation to restore")
            target = source["previous"].get("profile_id") or "current"
        return self.apply_agent_concurrency(
            mid, target, restore_of=source["id"],
            drain_timeout_seconds=drain_timeout_seconds)

    def agent_apply_status(self, mid):
        with self.lock:
            self.model(mid)
            attempts = self._agent_apply_attempts(mid)
            confirmed = (self._prefs(mid) or {}).get("agent_concurrency_confirmed")
            draining = (self._prefs(mid) or {}).get("agent_draining")
            return {
                "model_id": mid,
                "attempts": attempts,
                "latest": attempts[-1] if attempts else None,
                "confirmed": dict(confirmed) if isinstance(confirmed, dict) else None,
                "draining": dict(draining) if isinstance(draining, dict) else None,
                "sessions": self._agent_apply_sessions(mid),
                "capacity": self.capacity(mid),
            }

    def capacity(self, mid):
        # A draining profile swap admits no new work (queued work is preserved and
        # dispatches after the swap under the new confirmed plan). An expired marker
        # (apply died mid-drain) no longer blocks admission under the previous plan.
        draining = (self._prefs(mid) or {}).get("agent_draining")
        if isinstance(draining, dict):
            expires_after = float(draining.get("timeout_seconds") or 30) + 60
            if time.time() - float(draining.get("at") or 0) < expires_after:
                return 0
        row = self.cache.get(mid, {})
        legacy = max(1, min(self._capacity_ceiling(mid, row),
                            int(row.get("capacity") or row.get("slots") or 1)))
        # Live admission consumes the confirmed plan derived at load time: the scheduler
        # dispatch check in jobs.py compares active runs against this value. A stored
        # confirmed count of 0 fails closed (work queues) instead of dispatching.
        confirmed = (self._prefs(mid) or {}).get("agent_concurrency_confirmed") or {}
        slots = confirmed.get("confirmed_slots")
        if type(slots) is int and slots >= 0:
            return min(legacy, slots)
        return legacy

    def profiles(self, mid):
        row = self.model(mid)
        defaults = row.get("settings", {})
        if hasattr(self.engines, "default_settings") and row.get("engine"):
            defaults = self.engines.default_settings(mid)
        proof = self.state.get("generation-proof:" + mid, {})
        verified = (
            mid in ("qwen3.8-flash-next-unsloth-ud-iq4_xs", "qwen3.8-27b-v100")
            or proof.get("profile") == "current"
        )
        saved = self.state.get("profiles:" + mid, {})
        return [
            {
                "id": "current",
                "name": "Current — Verified"
                if verified
                else "Current — Awaiting verification",
                "settings": defaults,
                "protected": True,
                "functionally_verified": verified,
                "verification": row.get(
                    "verification",
                    "baseline configuration; consult engine measurements",
                ),
            },
            *[{"id": key, **val} for key, val in self._overrides(saved).items()],
        ]

    @staticmethod
    def _overrides(saved):
        return {
            "experimental": {
                "name": "Optimised — Experimental",
                "settings": {},
                "protected": False,
            },
            **saved,
        }

    def edit_profile(self, mid, body, source=None, action=None):
        with self.lock:
            self.model(mid)
            entries = self._overrides(self.state.get("profiles:" + mid, {}))
            if action == "select":
                if source != "current" and source not in entries:
                    raise Fault(404, "Unknown profile")
                if self.model(mid)["state"] == "loaded":
                    return self.change(mid, "switch", profile=source)
                pref = self._prefs(mid)
                pref["profile"] = source
                self.state.set("model:" + mid, pref)
                return self.model(mid)
            if action and source == "current":
                raise Fault(403, "The verified profile is protected")
            name = body.get("name", "")
            if not isinstance(name, str) or not name.strip() or len(name) > 120:
                raise Fault(400, "Invalid profile name")
            if action == "rename":
                if source not in entries:
                    raise Fault(404, "Unknown profile")
                entries[source]["name"] = name
            else:
                origin = body.get("source_id", "current")
                if origin != "current" and origin not in entries:
                    raise Fault(404, "Unknown source profile")
                overrides = dict(entries.get(origin, {}).get("settings", {}))
                if not isinstance(body.get("settings", {}), dict):
                    raise Fault(400, "Settings must be an object")
                overrides.update(body.get("settings", {}))
                concurrency_error = validate_agent_concurrency_settings(overrides)
                if concurrency_error:
                    raise Fault(400, concurrency_error)
                self._register(mid)
                self.engines.validate_settings(mid, overrides)
                source = identity()
                entries[source] = {
                    "name": name,
                    "settings": overrides,
                    "protected": False,
                }
            self.state.set("profiles:" + mid, entries)
            return {"id": source, **entries[source]}

    def count_prompt(self, model_id, messages):
        return self.count_prompt_with_options(model_id, messages, {})

    def count_prompt_with_options(self, model_id, messages, options):
        self.ensure_model(model_id)
        try:
            return self.engines.count_prompt(model_id, messages, options)
        except Exception as exc:
            # Token counting is read-only and can safely retry once after a proven crash.
            if not self.recover_engine(model_id, exc):
                raise
            self.ensure_model(model_id)
            return self.engines.count_prompt(model_id, messages, options)

    def endpoint_topology(self):
        """Truthful per-endpoint topology: separate serving endpoints first.

        Each model row is its own endpoint on its own physical device(s);
        confirmed agent slots come from that endpoint's stored admission
        plan. No pooled claim is made unless a row's own engine reports a
        pooled placement. A V100 endpoint whose guest telemetry is absent
        from current resources is reported blocked, never ready.
        """
        with self.lock:
            resources = getattr(self, "resources", {}) or {}
            gpu_names = [str(g.get("name")) for g in resources.get("gpus", []) or []]
            endpoints = []
            for mid, row in sorted(self.cache.items()):
                devices = list(row.get("physical_devices") or [])
                gpu = row.get("gpu")
                if gpu and not devices:
                    devices.append(gpu)
                confirmed = (self._prefs(mid) or {}).get("agent_concurrency_confirmed") or {}
                blocked = None
                if "v100" in devices and not any("V100" in name for name in gpu_names):
                    blocked = (
                        "V100 guest telemetry is not observable in current resources; "
                        "native sensor unavailable, no compute admitted"
                    )
                endpoints.append({
                    "model_id": mid,
                    "engine": row.get("engine"),
                    "state": row.get("state"),
                    "physical_devices": devices,
                    "context_tokens_per_worker": row.get("context"),
                    "slots": row.get("slots"),
                    "capacity": self.capacity(mid),
                    "confirmed_slots": confirmed.get("confirmed_slots"),
                    "guaranteed_context_tokens_per_worker": confirmed.get(
                        "guaranteed_context_tokens_per_worker"),
                    "limiting_factor": confirmed.get("limiting_factor"),
                    "blocked": blocked,
                })
            return {"endpoints": endpoints, "gpus": resources.get("gpus", [])}

    def register_basalt_installation(self, body):
        """Register the exact pinned Basalt installation after full digest proof.

        Owner-socket management operation: hashes the server binary and pack
        now, writes the private fingerprint receipt + pointer, and refreshes
        the model cache so the Basalt row appears. Refuses (422) on any
        digest/size/identity mismatch; never substitutes another artifact.
        """
        if not isinstance(body, dict) or not body.get("server_root") or not body.get("pack"):
            raise Fault(400, "Basalt registration requires server_root and pack")
        try:
            installation = _register_basalt_installation(
                self.engines.root,
                body.get("server_root"),
                body.get("pack"),
                body.get("cuda_lib_dir"),
                body.get("serve_pythonpath"),
            )
        except EngineError as exc:
            raise Fault(422, str(exc))
        self.refresh()
        self.state.audit("model.basalt_registered", "qwen4-35b-a3b-basalt-nvfp4", {
            "server_root": str(installation["server_root"]),
            "pack_sha256": installation["pack_sha256"],
        })
        return {
            "id": "qwen4-35b-a3b-basalt-nvfp4",
            "server_root": str(installation["server_root"]),
            "pack": str(installation["pack"]),
            "pack_sha256": installation["pack_sha256"],
            "server_sha256": installation["server_sha256"],
            "context_tokens_per_worker": 65536,
            "slots": 8,
        }

    def basalt_installation_status(self):
        try:
            installation = find_basalt_installation(self.engines.root)
        except EngineError as exc:
            return {"registered": False, "detail": str(exc)}
        return {
            "registered": True,
            "server_root": str(installation["server_root"]),
            "pack": str(installation["pack"]),
            "pack_sha256": installation["pack_sha256"],
            "server_sha256": installation["server_sha256"],
        }

    def register_basalt_volta_installation(self, body):
        """Register the pinned Volta set-n installation after digest proof.

        Owner-socket management operation (parallel to Basalt above):
        hashes the published basalt-volta/libvolta_cuda.a and the pack,
        writes private fingerprint receipts + pointer, and refreshes
        the model cache so the basalt-volta-sm70 row appears. Refuses
        (422) on any digest/size/identity mismatch.
        """
        if not isinstance(body, dict) or not body.get("published_dir") or not body.get("pack"):
            raise Fault(400, "Basalt Volta registration requires published_dir and pack")
        try:
            installation = _register_basalt_volta_installation(
                self.engines.root,
                body.get("published_dir"),
                body.get("pack"),
                body.get("serve_source_root"),
                body.get("ssh_key"),
            )
        except EngineError as exc:
            raise Fault(422, str(exc))
        self.refresh()
        self.state.audit("model.basalt_volta_registered", "basalt-volta-sm70", {
            "published_dir": str(installation["published_dir"]),
            "pack_sha256": installation["pack_sha256"],
            "serve_sha256": installation["serve_sha256"],
        })
        return {
            "id": "basalt-volta-sm70",
            "published_dir": str(installation["published_dir"]),
            "pack": str(installation["pack"]),
            "pack_sha256": installation["pack_sha256"],
            "serve_sha256": installation["serve_sha256"],
            "lib_sha256": installation["lib_sha256"],
            "context_tokens_per_worker": 65536,
            "slots": BASALT_VOLTA_SLOTS,
            "expert_cache_mib": installation["expert_cache_mib"],
            "port": 18763,
        }

    def basalt_volta_installation_status(self):
        try:
            installation = find_basalt_volta_installation(self.engines.root)
        except EngineError as exc:
            return {"registered": False, "detail": str(exc)}
        return {
            "registered": True,
            "published_dir": str(installation["published_dir"]),
            "pack": str(installation["pack"]),
            "pack_sha256": installation["pack_sha256"],
            "serve_sha256": installation["serve_sha256"],
            "lib_sha256": installation["lib_sha256"],
            "expert_cache_mib": installation["expert_cache_mib"],
            "slots": installation["slots"],
        }

    def _register(self, mid):
        if not mid.startswith("local-"):
            return
        rec = self.catalog.get(mid)
        if rec["format"].lower() != "gguf":
            raise Fault(422, "No installed serving adapter for " + rec["format"])
        self.engines.register_gguf(mid, rec["path"], rec)

    def change(self, mid, action, *, profile=None, automatic=False, owner=None):
        with self.lock:
            if action == "recover" and not automatic:
                raise Fault(403, "Recovery is a controller-owned transition")
            if self.training_windows.reserved(mid):
                slot = self.training_windows.current()
                if (
                    action in ("unload", "suspend")
                    and not automatic
                    and owner is None
                    and slot["direction"] != "restoring"
                ):
                    pref = self._prefs(mid)
                    pref.update(
                        manual=action == "suspend",
                        want=action == "suspend",
                        pressure=False,
                        training_skip_restore=slot["owner"],
                    )
                    self.state.set("model:" + mid, pref)
                    return self.model(mid)
                raise Fault(
                    409,
                    "The cycle owns this model until its training window is released",
                )
            if self.phase != "ready" and action not in ("unload", "suspend"):
                raise Fault(503, "Service shutdown in progress")
            row = self.model(mid)
            pref = self._prefs(mid)
            if mid in self.transitions:
                if (
                    action == "suspend"
                    and not automatic
                    and self.transitions[mid] in ("loading", "resuming", "recovering", "suspending")
                ):
                    pref.update(
                        manual=True, pressure=False, want=True, pending_suspend=True
                    )
                    self.state.set("model:" + mid, pref)
                    self.transitions[mid] = "suspending"
                    self.jobs.stop(model=mid, emergency=False)
                    return self.model(mid)
                raise Fault(409, "Another model operation is in progress")
            if action == "load" and pref.get("manual"):
                raise Fault(409, "Use Resume to clear manual suspension")
            if action == "resume" and not automatic and row["state"] == "loaded":
                self.errors.pop(mid, None)
                self.state.set("recovery:" + mid, {})
                pref.pop("startup_wait", None)
                self.state.set("model:" + mid, pref)
                return self.model(mid)
            if automatic and pref.get("manual"):
                raise Fault(409, "Manually suspended")
            agent_plan = None
            if action in ("load", "resume", "switch", "recover"):
                if profile is None:
                    profile = pref.get("profile", "current")
                entries = {p["id"]: p for p in self.profiles(mid)}
                if profile not in entries:
                    raise Fault(404, "Unknown performance profile")
                self._register(mid)
                overrides = {} if profile == "current" else entries[profile]["settings"]
                self.engines.validate_settings(mid, overrides)
                agent_plan = self._agent_concurrency_plan(mid, overrides)
                if agent_plan is not None and not agent_plan["admitted"]:
                    raise Fault(
                        422,
                        "Agent concurrency admission refused for this profile: " + agent_plan["reason"],
                    )
                if self.training_windows.reserved(mid, requested=overrides):
                    raise Fault(409, "The requested profile intersects a training resource window")
                if row["state"] == "loaded" and profile == row["active_profile_id"]:
                    if not automatic and owner is None:
                        self.errors.pop(mid, None)
                        self.state.set("recovery:" + mid, {})
                        pref.pop("startup_wait", None)
                        self.state.set("model:" + mid, pref)
                    return self.model(mid)
            else:
                overrides = {}
                agent_plan = None
            marker = {
                "load": "loading",
                "unload": "unloading",
                "suspend": "suspending",
                "resume": "resuming",
                "switch": "loading",
                "recover": "recovering",
            }
            if action not in marker:
                raise Fault(404, "Unknown model action")
            self.errors.pop(mid, None)
            if not automatic and owner is None:
                self.state.set("recovery:" + mid, {})
            if not automatic and owner is None:
                pref.pop("swarm_residency", None)
            if not automatic:
                pref.pop("startup_wait", None)
            if owner is not None:
                if pref.get("manual") or pref.get("pressure"):
                    raise Fault(409, "Operator or resource suspension takes precedence")
                pref["swarm_residency"] = {"owner": owner, "target": action}
            elif action in ("suspend", "unload"):
                pref.update(
                    manual=action == "suspend" and not automatic,
                    pressure=automatic,
                    want=action == "suspend",
                )
            elif not automatic:
                if action == "resume":
                    # The earlier start has settled. This validated explicit Resume
                    # replaces only its old stop intent while the controller lock is
                    # held; a newer Suspend can still latch the new transition below.
                    pref.pop("pending_suspend", None)
                pref.update(manual=False, pressure=False, want=True)
            if action in ("load", "resume", "switch", "recover"):
                if agent_plan is not None:
                    pref["agent_concurrency_confirmed"] = {
                        "confirmed_slots": agent_plan["confirmed_slots"],
                        "guaranteed_context_tokens_per_worker": agent_plan["guaranteed_context_tokens_per_worker"],
                        "limiting_factor": agent_plan["limiting_factor"],
                        "admitted_device_ids": agent_plan["admitted_device_ids"],
                        "reason": agent_plan["reason"],
                        "profile_id": profile,
                    }
                else:
                    pref.pop("agent_concurrency_confirmed", None)
            self.state.set("model:" + mid, pref)
            self.state.audit(
                "model." + action,
                mid,
                {"automatic": automatic, "profile_id": profile, "stage": "requested"},
            )
            if action == "recover":
                # The validated attempt is claimed before its worker starts.
                # A rejected start can publish its backoff without an older
                # prepare_model snapshot overwriting that outcome afterwards.
                recovery = self.state.get("recovery:" + mid, {})
                recovery.update(attempts=[*self._recovery_attempts(recovery), time.time()], pending=False)
                self.state.set("recovery:" + mid, recovery)
            self.transitions[mid] = marker[action]
            worker = {"admitted": False}
            self.transition_workers[mid] = worker
            try:
                threading.Thread(
                    target=self._apply,
                    args=(mid, action, profile, overrides, owner, automatic, worker),
                    daemon=True,
                ).start()
                # _apply acquires this same lock before any engine or task
                # effect. A thread created by a start call that later raises
                # never receives admission, even if it enters much later.
                worker["admitted"] = True
            except Exception as exc:
                message = "Model lifecycle worker could not start (" + type(exc).__name__ + "): " + str(exc)[:1000]
                transient = (isinstance(exc, RuntimeError) or
                             isinstance(exc, OSError) and exc.errno in {errno.EAGAIN, errno.ENOMEM})
                failure = EngineBusy(message) if transient else Fault(500, message)
                retry = self._transition_failed(mid, action, owner, automatic, worker, failure,
                                                start_rejected=True)
                if not retry:
                    raise Fault(503 if transient else 500, message) from exc
            return self.model(mid)

    def swarm_residency(self, mid, target, profile, owner):
        with self.lock:
            if target == "release" and owner:
                pref = self._prefs(mid)
                if (pref.get("swarm_residency") or {}).get("owner") == owner:
                    pref.pop("swarm_residency", None)
                    self.state.set("model:" + mid, pref)
                return self.model(mid)
            if not owner or self.state.get("stop_all", False) or self.phase != "ready":
                raise Fault(409, "Swarm transitions are unavailable")
            row = self.model(mid)
            pref = self._prefs(mid)
            if pref.get("manual") or pref.get("pressure"):
                raise Fault(409, "Operator or resource suspension takes precedence")
            reservation = pref.get("swarm_residency")
            if reservation and reservation["owner"] != owner:
                raise Fault(409, "Another swarm owns the transition")
            if mid in self.transitions:
                return row
            if target not in ("load", "unload", "partial"):
                raise Fault(400, "Unknown residency strategy")
            if target == "unload" and row["state"] == "unloaded":
                return row
            if (
                target == "load"
                and row["state"] == "loaded"
                and (profile or "current") == row["active_profile_id"]
            ):
                return row
            if any(
                a["model"] == mid and a.get("phase") != "tool"
                for a in self.jobs.active.values()
            ):
                raise Fault(409, "Wait for admitted inference to reach a safe boundary")
            if self.state.db.execute(
                "SELECT 1 FROM runs WHERE model=? AND state='queued' LIMIT 1", (mid,)
            ).fetchone():
                raise Fault(409, "Previously admitted model work is queued")
            if target == "partial":
                specs = {p["id"]: p for p in self.profiles(mid)}
                config = specs.get(profile, {}).get("settings", {})
                if (
                    mid.startswith("local-") is False
                    or config.get("gpu") != "Tesla V100"
                    or not config.get("vram_ceiling_mib")
                ):
                    raise Fault(
                        422,
                        "Choose a V100 GGUF profile with an explicit layer count and VRAM ceiling",
                    )
                if row["state"] == "loaded" and row["active_profile_id"] == profile:
                    return row
            action = (
                "unload"
                if target == "unload"
                else ("switch" if row["state"] == "loaded" else "load")
            )
            return self.change(mid, action, profile=profile or "current", owner=owner)

    def _retire_transition(self, mid, worker):
        """The exact worker alone can retire a model's current transition."""
        if self.transition_workers.get(mid) is not worker:
            return False
        self.transition_workers.pop(mid)
        self.transitions.pop(mid, None)
        return True

    def _apply(self, mid, action, profile, overrides, owner, automatic, worker):
        with self.lock:
            if self.transition_workers.get(mid) is not worker or not worker["admitted"]:
                return
        try:
            release = {}
            if action in ("suspend", "unload", "switch", "recover"):
                if action != "recover":
                    self.jobs.stop(model=mid, emergency=False)
                release = self.engines.unload(mid) or {}
            if action in ("load", "resume", "switch", "recover"):
                self.engines.load(mid, overrides)
            self.refresh()
            with self.lock:
                if self.transition_workers.get(mid) is not worker:
                    return
                obs = self.cache[mid]["state"]
                desired = action in ("load", "resume", "switch", "recover")
                if (desired and obs != "loaded") or (not desired and obs == "loaded"):
                    raise Fault(
                        503, "Engine did not confirm the requested lifecycle state"
                    )
                pref = self._prefs(mid)
                pending = pref.pop("pending_suspend", False)
                pref.pop("startup_wait", None)
                if desired and not pending:
                    if not owner:
                        pref.update(
                            manual=False,
                            pressure=False,
                            want=True,
                            profile=profile,
                            retry_count=0,
                            retry_at=0,
                        )
                    pref["active_profile"] = profile
                    pref["recovery_owned"] = True
                    recovery = self.state.get("recovery:" + mid, {})
                    recovery.update(pending=False, exhausted=False, retry_at=None)
                    self.state.set("recovery:" + mid, recovery)
                elif desired:
                    pref.update(manual=True, pressure=False, want=True, profile=profile)
                proof = {
                    k: release[k]
                    for k in ("release_verified", "released_vram_mib", "released_devices_mib", "release_detail")
                    if k in release
                }
                pref["last_operation"] = {
                    "action": action,
                    "at": time.time(),
                    "success": True,
                    **proof,
                }
                if action == "suspend" and pref.get("pressure"):
                    pref["reclaim_mib"] = release.get("released_vram_mib", 0)
                    pref["reclaim_devices_mib"] = release.get("released_devices_mib", {})
                self.state.audit("model." + action, mid, pref["last_operation"])
                self.state.set("model:" + mid, pref)
                if desired and pending:
                    self._retire_transition(mid, worker)
                    self.change(mid, "suspend")
                else:
                    # Resume the saved queue against actual readiness, while
                    # retaining this control to report any handback failure.
                    self.transitions.pop(mid, None)
                    if desired and self.phase == "ready":
                        self.jobs.recover_model(mid)
                    self._retire_transition(mid, worker)
        except Exception as exc:
            self._transition_failed(mid, action, owner, automatic, worker, exc)

    def _transition_failed(self, mid, action, owner, automatic, worker, exc, *, start_rejected=False):
        with self.lock:
            # In particular, a rejected or superseded worker cannot clear a
            # newer suspension or publish failure on its replacement's behalf.
            if self.transition_workers.get(mid) is not worker:
                return False
            pref = self._prefs(mid)
            retry = False
            if (action == "resume" and pref.get("pressure") and isinstance(exc, EngineBusy)
                    and not (start_rejected and pref.get("retry_count", 0) >= STARTUP_BUSY_LIMIT - 1)):
                retry_count = min(4, pref.get("retry_count", 0) + 1)
                pref.update(retry_count=retry_count,
                            retry_at=time.time() + self.cooldown * (2 ** (retry_count - 1)))
                retry = True
            elif (action == "load" and automatic and owner is None
                  and isinstance(exc, EngineBusy)
                  and not (pref.get("manual") or pref.get("pressure") or pref.get("pending_suspend"))):
                # Resource/guard admission is transient, not an engine crash.
                # Keep the original durable request queued; every retry goes
                # through normal device admission, with a finite budget.
                failures = pref.get("startup_wait", {}).get("failures", 0) + 1
                exhausted = failures >= STARTUP_BUSY_LIMIT
                delay = max(0.5, min(5, self.cooldown)) * (2 ** (failures - 1))
                pref["startup_wait"] = {
                    "failures": failures, "exhausted": exhausted,
                    "retry_at": 0 if exhausted else time.time() + delay,
                    "last_error": str(exc)[:1000],
                }
                retry = not exhausted
            elif (action == "recover" and not (pref.get("manual") or pref.get("pressure"))
                  and (not start_rejected or isinstance(exc, EngineBusy))):
                retry = self._queue_recovery(mid, exc)
            else:
                self.errors[mid] = str(exc)[:1200]
                if start_rejected and action == "recover":
                    recovery = self.state.get("recovery:" + mid, {})
                    recovery.update(pending=False, last_error=str(exc)[:1200])
                    self.state.set("recovery:" + mid, recovery)
            operation = {"action": action, "at": time.time(), "success": False,
                         "retry": retry, "error": str(exc)[:1200]}
            if start_rejected:
                operation.update(stage="worker_start_rejected", execution_admitted=False)
            pref["last_operation"] = operation
            self.state.set("model:" + mid, pref)
            self._retire_transition(mid, worker)
            self.state.audit("model." + action, mid, operation)
        LOG.warning("%s %s failed: %s", mid, action, exc)
        return retry

    def inference_tuning_capability(self, mid):
        from inference_maintenance import capability
        return capability(self, mid)

    def inference_maintenance(self, mid, operation_id, cancel_event):
        from inference_maintenance import maintenance
        return maintenance(self, mid, operation_id, cancel_event)

    def run_inference_tuner(self, mid, operation_id, argv, *, cwd, cancel_event, timeout_seconds=2700):
        from inference_maintenance import run
        return run(self, mid, operation_id, argv, cwd=cwd,
                   cancel_event=cancel_event, timeout_seconds=timeout_seconds)

    def prepare_upgrade(self):
        with self.lock:
            if (
                self.phase != "ready"
                or self.transitions
                or self.jobs.active
                or (self.training_windows.current().get("kind") == "inference-maintenance"
                    and self.training_windows.current().get("phase") in ("releasing", "held", "restoring", "blocked"))
                or (
                    self.training_windows.worker
                    and self.training_windows.worker.is_alive()
                )
            ):
                raise Fault(
                    409,
                    "An engine operation or task is active; retry the update after it finishes",
                )
            if self.state.db.execute(
                "SELECT 1 FROM runs WHERE state IN ('queued','running') LIMIT 1"
            ).fetchone():
                raise Fault(409, "Previously admitted jobs are waiting")
            self.phase = "upgrading"
            self.upgrade_deadline = time.monotonic() + 120
            return {"phase": self.phase, "models_preserved": True}

    def set_policy(self, value):
        if value not in POLICIES:
            raise Fault(400, "Unknown Keep Models Loaded policy")
        fence = (self.engines.residency_policy_fence(wait=False) if hasattr(self.engines, "residency_policy_fence")
                 else contextlib.nullcontext())
        # frontend(connect) may already retain State.lock. Never wait for a
        # launch fence here: that launch must be able to read adapter State.
        with self.lock, fence:
            if hasattr(self.engines, "validate_residency_policy"):
                try:
                    self.engines.validate_residency_policy(value)
                except RuntimeError as exc:
                    raise Fault(409, str(exc)) from exc
            self.state.set("policy", value)
            self.state.audit("policy", "frontend", {"value": value})
            self.healthy_since = None
            self.bad_samples = 0
            self.previous_gpu_free.clear()
        return {"policy": value}

    def _save_frontends(self):
        self.state.set(
            "frontends",
            {"boot_id": self.boot, "sessions": self.sessions, "leases": self.leases},
        )

    def frontend(self, action, body, peer):
        now = time.monotonic()
        with self.lock:
            self.sessions = {
                k: v for k, v in self.sessions.items() if process_start(v[0]) == v[1]
            }
            self.leases = {
                k: v
                for k, v in self.leases.items()
                if v[1] > now and v[0] in self.sessions
            }
            sid = body.get("session_id")
            if action == "lease":
                target = next(
                    (k for k, v in self.sessions.items() if v[0] == body.get("pid")),
                    None,
                )
                if not target:
                    raise Fault(404, "Frontend process has no registered session")
                ttl = int(body.get("ttl_seconds", 120))
                if not 1 <= ttl <= 300 or body.get("reason") not in (
                    "restart",
                    "update",
                    "development",
                ):
                    raise Fault(400, "Invalid frontend development lease")
                lease = identity()
                self.leases[lease] = (target, now + ttl)
                self._save_frontends()
                return {"lease_id": lease, "expires_at": time.time() + ttl}
            if not isinstance(sid, str) or not 1 <= len(sid) <= 128:
                raise Fault(400, "Invalid session ID")
            if action == "connect":
                if self.phase != "ready":
                    raise Fault(503, "Service is draining")
                if sid in self.sessions and self.sessions[sid][0] != peer:
                    raise Fault(403, "Foreign session")
                binding = (peer, process_start(peer))
                if tuple(self.sessions.get(sid, ())) != binding:
                    self.sessions[sid] = binding
                    self._save_frontends()
                if body.get("policy"):
                    self.set_policy(body["policy"])
                return {
                    "connected": True,
                    "version": 1,
                    "policy": self.state.get("policy", "never"),
                }
            if action != "close":
                raise Fault(404, "Unknown frontend operation")
            if self.sessions.get(sid, (None,))[0] != peer:
                raise Fault(403, "Close must come from the registered frontend")
            leases = [k for k, v in self.leases.items() if v[0] == sid]
            reason = body.get("reason", "user")
            if reason not in ("user", "restart", "update", "development"):
                raise Fault(400, "Unknown close reason")
            if reason != "user" and not leases:
                raise Fault(409, "Development restart requires an active lease")
            self.sessions.pop(sid)
            for k in leases:
                self.leases.pop(k)
            self._save_frontends()
            self.state.audit(
                "frontend.close",
                sid,
                {"reason": reason, "development_lease": bool(leases)},
            )
            if leases or self.sessions:
                return {"closed": True, "action": "keep"}
            policy = self.state.get("policy", "never")
            if policy in ("active", "never"):
                self.state.set("close_intent", policy)
                self.phase = "draining" if policy == "active" else "stopping"
                threading.Thread(
                    target=self._end_lifecycle, args=(policy,), daemon=True
                ).start()
            return {"closed": True, "action": self.phase}

    def _end_lifecycle(self, policy):
        try:
            self.inference.close()
            self.swarm.checkpoint("Frontend close policy " + policy)
            self.procedures.checkpoint("Frontend close policy " + policy)
            if policy == "active":
                while True:
                    with self.lock:
                        for r in self.state.db.execute(
                            "SELECT id,model,request FROM runs WHERE state='queued'"
                        ).fetchall():
                            if (
                                self.model(r["model"])["state"] != "loaded"
                                or json.loads(r["request"]).get("not_before", 0)
                                > time.time()
                            ):
                                self.jobs.stop(run=r["id"], emergency=False)
                        pending = self.state.db.execute(
                            "SELECT COUNT(*) FROM runs WHERE state IN ('queued','running')"
                        ).fetchone()[0]
                    if not pending:
                        break
                    if self.finished.wait(0.3):
                        return
            self.swarm.close()
            self.procedures.close()
            self.jobs.shutdown()
            # Catalog worker shutdown flushes durable offsets and stops background writers.
            self.catalog.close()
            while self.transitions and not self.finished.wait(0.2):
                pass
            if self.finished.is_set():
                return
            self.refresh()
            for mid in list(self.cache):
                if self.cache[mid]["state"] == "loaded" or (
                    self.cache[mid].get("managed")
                    and self.cache[mid]["state"] in ("loading", "failed")
                ):
                    self.engines.unload(mid)
            self.refresh()
            if any(
                row["state"] in ("loaded", "loading") for row in self.cache.values()
            ):
                raise RuntimeError("An engine still holds a model")
            with self.lock:
                for mid in self.cache:
                    pref = self._prefs(mid)
                    pref["recovery_owned"] = False
                    self.state.set("model:" + mid, pref)
                    self.state.set("recovery:" + mid, {})
            self.state.set("close_intent", None)
            self.phase = "stopped"
            self.shutdown_requested.set()
            if self.stop_server:
                self.stop_server()
        except Exception as e:
            self.phase = "degraded"
            self.errors["__service__"] = str(e)
            LOG.exception("Controlled shutdown incomplete")

    def resource_request(self, body):
        with self.lock:
            rid = body.get("id") or identity()
            if body.get("release"):
                self.requests.pop(rid, None)
            else:
                amount = int(body.get("free_mib", 0))
                ttl = int(body.get("ttl_seconds", 120))
                if (
                    not 1 <= amount <= 1048576
                    or not 1 <= ttl <= 3600
                    or not isinstance(body.get("gpu"), str)
                ):
                    raise Fault(400, "Specify gpu, free_mib and a bounded ttl_seconds")
                self.requests[rid] = (body["gpu"], amount, time.monotonic() + ttl)
            self.healthy_since = None
            self.state.set(
                "pressure_requests", {"boot": self.boot, "requests": self.requests}
            )
            return {"id": rid, "active": rid in self.requests}

    def _poll(self):
        self.refresh()
        host = self.sampler.sample()
        backend = self.engines.resources()
        with self.lock:
            if (
                self.phase == "upgrading"
                and self.upgrade_deadline is not None
                and time.monotonic() > self.upgrade_deadline
            ):
                self.phase = "ready"
                self.upgrade_deadline = None
            self.resources = {
                **backend,
                **host,
                "ram_available_mib": host["available_ram_mib"],
            }
            # An external restart cannot clear a manual latch. Restore only previously requested
            # models when Always is active; untouched catalogue entries stay unloaded.
            if self.phase == "ready":
                for mid, observed in self.cache.items():
                    if (
                        mid in self.transitions
                        or mid in self.errors
                        or self.training_windows.reserved(mid)
                    ):
                        continue
                    pref = self._prefs(mid)
                    if observed["state"] == "loaded" and observed.get("managed") and pref.get("want") and not pref.get("recovery_owned"):
                        pref["recovery_owned"] = True
                        self.state.set("model:" + mid, pref)
                    recovery = self.state.get("recovery:" + mid, {})
                    if recovery.get("pending") and not (pref.get("manual") or pref.get("pressure")):
                        try:
                            self.prepare_model(mid)
                        except Fault:
                            pass
                        continue
                    if (pref.get("recovery_owned") and pref.get("want")
                            and observed["state"] in ("unloaded", "failed")
                            and not observed.get("native_sleeping")
                            and not pref.get("manual") and not pref.get("pressure")
                            and not pref.get("swarm_residency")
                            and not pref.get("startup_wait")
                            and not self.state.get("stop_all", False)
                            and not recovery.get("exhausted")):
                        self._queue_recovery(mid, observed.get("detail", "Managed engine exited unexpectedly"))
                        continue
                    if pref.get("manual") and observed["state"] == "loaded":
                        self.change(mid, "suspend")
                    elif (
                        (self.reconcile_startup or pref.get("pressure"))
                        and self.state.get("policy", "never") == "always"
                        and not pref.get("swarm_residency")
                        and not pref.get("startup_wait")
                        and time.time() >= pref.get("retry_at", 0)
                        and pref.get("want")
                        and not pref.get("manual")
                        and observed["state"] == "unloaded"
                    ):
                        self.change(mid, "resume", automatic=True)
                self.reconcile_startup = False
            if (
                self.phase != "ready"
                or self.state.get("policy", "never") != "resources"
            ):
                self.healthy_since = None
                return
            now = time.monotonic()
            self.requests = {k: v for k, v in self.requests.items() if v[2] > now}
            # Existing VRAM occupancy alone cannot identify another application's demand.
            pressure = (
                host["available_ram_mib"] < 1536
                or (host["swap_mib_s"] or 0) > 16
                or (host["memory_stall_pct"] or 0) > 10
                or (host["desktop_roundtrip_ms"] or 0) > 250
            )
            self.bad_samples = self.bad_samples + 1 if pressure else 0
            eligible = [
                r
                for r in self.cache.values()
                if r["state"] == "loaded"
                and r["id"] not in self.transitions
                and not self.training_windows.reserved(r["id"])
                and not self._prefs(r["id"]).get("manual")
            ]
            gpu_rows = backend.get("gpus", [])
            if isinstance(gpu_rows, dict):
                gpu_rows = list(gpu_rows.values())

            for device in gpu_rows:
                if device.get("free_mib") is None:
                    continue
                key = device.get("uuid") or device.get("name")
                free = device["free_mib"]
                prior = self.previous_gpu_free.get(key, free)
                self.previous_gpu_free[key] = free
                if free < 256 and prior - free >= 128 and not self.transitions:
                    for row in eligible:
                        if model_uses_gpu(row, device):
                            self.change(row["id"], "suspend", automatic=True)
                            self.healthy_since = None
                            return
            for gpu, amount, _ in self.requests.values():
                observed = next((g for g in gpu_rows if gpu_matches(gpu, g)), None)
                if observed is None:
                    continue
                free = observed.get("free_mib")
                if free is not None and free < amount:
                    candidates = [
                        r for r in eligible if model_uses_gpu(r, observed)
                    ]
                    if candidates and not self.transitions:
                        self.change(candidates[0]["id"], "suspend", automatic=True)
                    self.healthy_since = None
                    return
            if self.bad_samples >= 2:
                if eligible and not self.transitions:
                    self.change(eligible[-1]["id"], "suspend", automatic=True)
                self.healthy_since = None
            elif self.requests or pressure or host["available_ram_mib"] < 3072:
                self.healthy_since = None
            elif self.healthy_since is None:
                self.healthy_since = now
            elif now - self.healthy_since >= self.cooldown and not self.transitions:
                for mid in self.cache:
                    pref = self._prefs(mid)
                    if (
                        pref.get("pressure")
                        and not self.training_windows.reserved(mid)
                        and not pref.get("manual")
                        and mid not in self.errors
                        and time.time() >= pref.get("retry_at", 0)
                    ):
                        required = pref.get("reclaim_mib", 0)
                        per_device = pref.get("reclaim_devices_mib", {})
                        if per_device and any(
                            not any(gpu_matches(role, g) and g.get("free_mib", 0) >= amount
                                    for g in gpu_rows)
                            for role, amount in per_device.items()
                        ):
                            continue
                        observed = next(
                            (
                                g
                                for g in gpu_rows
                                if model_uses_gpu(self.cache[mid], g)
                            ),
                            None,
                        )
                        if required and not per_device and (
                            not observed or observed.get("free_mib", 0) < required
                        ):
                            continue
                        self.change(mid, "resume", automatic=True)
                        self.healthy_since = now
                        break

    def get_aggregate_speed(self):
        return self.aggregate_speed.get_aggregate_speed()

    def _speed_monitor(self):
        while not self.finished.is_set():
            with self.lock:
                loaded = [mid for mid, row in self.cache.items() if row.get("state") == "loaded"]
            readings = {}
            sample = getattr(self.engines, "native_speed_sample", None)
            if sample:
                for mid in loaded:
                    try:
                        readings[mid] = sample(mid)
                    except Exception:
                        # Missing data is explicit; never misreport a failed probe as zero.
                        pass
            self.aggregate_speed.sample(loaded, readings)
            self.finished.wait(2)

    def _monitor(self):
        while not self.finished.is_set():
            try:
                self._poll()
            except Exception as exc:
                LOG.warning("Resource observation failed: %s", exc)
            # Recurrence is durable control-plane work and must keep progressing
            # even when an unrelated resource observation failed. Admission still
            # passes through the same model, stop and pressure gates as any run.
            if self.phase == "ready":
                try:
                    self.task_schedules.tick()
                except Exception as exc:
                    LOG.warning("Scheduled task observation failed: %s", exc)
                training = getattr(self, "training_api", None)
                if training is not None:
                    try:
                        # The facade advances preparation and its durable Start
                        # intent after the UI or mentor session has disappeared.
                        training.tick()
                    except Exception as exc:
                        LOG.warning("Train workflow monitor failed: %s", type(exc).__name__)
            self.finished.wait(self.interval)

    def close(self):
        self.inference.close()
        self.finished.set()
        self.monitor.join(timeout=8)
        self.speed_monitor.join(timeout=4)
        self.swarm.close()
        self.procedures.close()
        self.jobs.shutdown()
        self.catalog.close()
