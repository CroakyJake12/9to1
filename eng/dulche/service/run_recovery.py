"""Bounded, durable recovery of admitted work; never infer permission from failure.

Only incomplete, replayable steps are retried. Recipe alternatives are pinned at
admission and require either a failed spawn or the operator's replay-safe claim.
Completed receipts, partial streams, explicit stops and uncertain effects survive.
"""

from __future__ import annotations

from copy import deepcopy
import errno
import math
import time

from state import Fault, retained_request
from engine_profiles import EngineHTTPError


DEFAULT_POLICY = {"resume_on_restart": True, "max_retries": 3, "backoff_seconds": 2.0}
DISABLED_POLICY = {"resume_on_restart": False, "max_retries": 0, "backoff_seconds": 2.0}


def saved_policy(request):
    supplied = request.get("recovery")
    if not isinstance(supplied, dict) or set(supplied) != set(DEFAULT_POLICY):
        return DISABLED_POLICY
    try:
        return normalize_policy(request)["recovery"]
    except (Fault, KeyError, TypeError, RecursionError):
        # Old versions accepted extra request fields; malformed historic data
        # cannot take down the dispatcher or grant automatic execution.
        return DISABLED_POLICY


def normalize_policy(request):
    """Freeze new Agent defaults; do not silently upgrade older persisted requests."""
    result = deepcopy(request)
    supplied = result.get("recovery")
    if supplied is None:
        if result.get("kind") == "agent":
            result["recovery"] = dict(DEFAULT_POLICY)
        return result
    if not isinstance(supplied, dict) or set(supplied) - set(DEFAULT_POLICY):
        raise Fault(400, "Invalid recovery policy")
    policy = {**DEFAULT_POLICY, **supplied}
    if type(policy["resume_on_restart"]) is not bool:
        raise Fault(400, "resume_on_restart must be a boolean")
    if type(policy["max_retries"]) is not int or not 0 <= policy["max_retries"] <= 8:
        raise Fault(400, "max_retries must be between zero and eight")
    delay = policy["backoff_seconds"]
    # Compare before converting an integer to float: JSON can carry integers
    # larger than the floating-point range, and math.isfinite would overflow.
    if type(delay) not in (int, float) or not 0.05 <= delay <= 300 or not math.isfinite(delay):
        raise Fault(400, "backoff_seconds must be finite and between 0.05 and 300")
    result["recovery"] = policy
    return result


class RecipeFailure(Fault):
    """Known failed attempt, with replay authority supplied by the recipe owner."""

    def __init__(self, status, message, *, replay_safe, started):
        super().__init__(status, message)
        self.replay_safe, self.started = replay_safe, started


def transient(error):
    if isinstance(error, (Fault, EngineHTTPError)):
        return error.status in {408, 425, 429, 502, 503, 504, 507}
    if isinstance(error, (ConnectionError, TimeoutError)):
        return True
    return isinstance(error, OSError) and error.errno in {
        errno.EAGAIN, errno.ECONNABORTED, errno.ECONNREFUSED, errno.ECONNRESET,
        errno.ENETDOWN, errno.ENETUNREACH, errno.EHOSTUNREACH, errno.ETIMEDOUT,
    }


class RunRecovery:
    def __init__(self, state):
        self.state = state

    def current(self, run, step):
        with self.state.lock:
            row = self.state.db.execute(
                "SELECT * FROM run_recovery WHERE run=? AND step=?", (run, step)
            ).fetchone()
        return dict(row) if row else {"retries": 0, "strategy": 0, "retry_at": 0}

    def selected_step(self, run, number, step):
        strategy = self.current(run, number)["strategy"]
        if not strategy or step["type"] != "recipe":
            return step
        alternatives = step.get("alternatives", [])
        if strategy > len(alternatives):
            raise Fault(409, "Saved recovery strategy is absent from the admitted request")
        return {**step, **alternatives[strategy - 1]}

    def retry(self, run, error, *, phase, emitted=False, engine_recovering=False):
        """Called under the scheduler lock after stop/worker ownership checks."""
        info = self.state.status(run, full=True)
        request = info["request"]
        policy = saved_policy(request)
        number = info["step"]
        expected = info["state"]
        if (expected not in {"queued", "running"} or (expected == "queued" and phase != "admission")
                or self.state.get("stop_all", False)
                or emitted or number >= len(request["steps"])):
            return False
        previous = self.current(run, number)
        if previous["retries"] >= policy["max_retries"]:
            return False
        step, strategy = request["steps"][number], previous["strategy"]
        if isinstance(error, RecipeFailure):
            # A new route is useful; blindly repeating an unchanged failed build is not.
            if not error.replay_safe or strategy >= len(step.get("alternatives", [])):
                return False
            strategy += 1
        else:
            if isinstance(error, (Fault, EngineHTTPError)) and not transient(error):
                return False
            if phase not in {"inference", "admission"} or not (engine_recovering or transient(error)):
                return False
        retries = previous["retries"] + 1
        retry_at = time.time() + min(300, policy["backoff_seconds"] * 2 ** (retries - 1))
        detail = str(error)[:1500]
        with self.state.transaction() as db:
            db.execute(
                "INSERT OR REPLACE INTO run_recovery VALUES(?,?,?,?,?,?)",
                (run, number, retries, strategy, retry_at, detail),
            )
            db.execute(
                "UPDATE runs SET state='queued',reason='Recovery scheduled',updated=? WHERE id=? AND state=?",
                (time.time(), run, expected),
            )
            self.state.record(run, -1, "retry_scheduled", {
                "step": number, "attempt": retries, "strategy": strategy,
                "retry_at": retry_at, "message": detail,
            })
        return True

    @staticmethod
    def _has_complete_receipts(db, row, request):
        steps = request.get("steps")
        if not isinstance(steps, list) or not steps or row["step"] != len(steps):
            return False
        numbers = [receipt[0] for receipt in db.execute(
            "SELECT n FROM steps WHERE run=? ORDER BY n", (row["id"],))]
        return numbers == list(range(len(steps)))

    @staticmethod
    def _restart_attempt(db, row):
        # A corrupt generation journal must not be interpreted as no emitted
        # output. Inspect the original records without unsafe SQL JSON extraction.
        for event in db.execute(
                "SELECT attempt,data FROM events WHERE run=? AND kind='generation_start' "
                "ORDER BY seq DESC", (row["id"],)):
            try:
                data = retained_request(event["data"])
                step = data.get("step")
                if type(step) is not int or step < 0:
                    raise Fault(409, "Invalid generation step")
            except Fault:
                raise Fault(409, "Retained generation journal is invalid; check emitted output") from None
            if step == row["step"]:
                return event
        return None

    def restore(self):
        """Recover after daemon death without replaying output or uncertain actions."""
        with self.state.transaction() as db:
            rows = db.execute(
                "SELECT id,state,reason,request,step FROM runs WHERE state='running' "
                "OR (state='checkpointed' AND reason IN "
                "('Service shutdown checkpoint','Service shutdown queued checkpoint'))"
            ).fetchall()
            stopped = self.state.get("stop_all", False) or self.state.get("close_intent")
            for row in rows:
                try:
                    request = retained_request(row["request"])
                    steps = request.get("steps")
                    if (not isinstance(steps, list) or not steps
                            or any(not isinstance(step, dict) or step.get("type") not in ("generate", "recipe")
                                   for step in steps)
                            or type(row["step"]) is not int or not 0 <= row["step"] <= len(steps)):
                        raise Fault(409, "Retained run request is invalid; review required")
                except Fault:
                    request = None
                # Only the policy is needed here; never deepcopy the entire
                # retained prompt/history merely to determine replay authority.
                policy = saved_policy({"recovery": request.get("recovery")}) if request is not None else DISABLED_POLICY
                state, reason = "checkpointed", "Service restarted; inspect the last saved step"
                if request is None:
                    state, reason = "review", "Retained run request is invalid; review required"
                    if row["reason"] == "recipe dispatched":
                        reason += "; check dispatched action effects"
                elif row["reason"] == "recipe dispatched":
                    state, reason = "review", "Service restarted during a dispatched action; check its effects"
                elif self._has_complete_receipts(db, row, request):
                    # The final receipt can commit immediately before the worker
                    # marks the run completed. Reconcile that durable evidence
                    # without scheduling work or spending another attempt.
                    state, reason = "completed", None
                    db.execute("DELETE FROM run_recovery WHERE run=?", (row["id"],))
                elif (row["reason"] == "Service shutdown queued checkpoint"
                      and policy["resume_on_restart"] and not stopped):
                    # Shutdown parked this ticket before dispatch. A queued retry
                    # already owns its budget and due time; keep both unchanged.
                    # Only interrupted in-flight work consumes a restart retry.
                    state, reason = "queued", "Resuming queued work after service restart"
                elif policy["resume_on_restart"] and not stopped:
                    try:
                        attempt = self._restart_attempt(db, row)
                    except Fault as error:
                        state, reason = "review", str(error)
                        attempt = None
                    partial = attempt and db.execute(
                        "SELECT 1 FROM events WHERE run=? AND attempt=? AND kind='chunks' LIMIT 1",
                        (row["id"], attempt[0]),
                    ).fetchone()
                    if state != "review" and not partial:
                        previous = self.current(row["id"], row["step"])
                        if previous["retries"] < policy["max_retries"]:
                            retries = previous["retries"] + 1
                            retry_at = time.time() + min(300, policy["backoff_seconds"] * 2 ** (retries - 1))
                            state, reason = "queued", "Resuming saved work after service restart"
                            db.execute(
                                "INSERT OR REPLACE INTO run_recovery VALUES(?,?,?,?,?,?)",
                                (row["id"], row["step"], retries, previous["strategy"], retry_at, reason),
                            )
                        else:
                            reason = "Automatic recovery budget exhausted; saved work needs a new strategy"
                db.execute(
                    "UPDATE runs SET state=?,reason=?,updated=? WHERE id=?",
                    (state, reason, time.time(), row["id"]),
                )
                self.state.record(row["id"], -1, "restart_recovery", {
                    "from_state": row["state"], "state": state, "from_step": row["step"], "reason": reason,
                })

