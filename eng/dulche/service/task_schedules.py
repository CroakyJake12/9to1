"""Durable recurring admissions for owner-authorised, registered development recipes.

This control plane owns no worker or model thread. The daemon calls ``tick`` from
its existing monitor, outside the dispatch transaction. Each occurrence first
persists an immutable intent, then uses Scheduler's unique idempotency key. A
crash between those two transactions is reconciled from ``runs.key``; it never
creates a fresh action key. Missed occurrences coalesce into one current check.

Call mutations only through the daemon's authenticated owner surface. A JSON
field is not a permission grant: every recipe must already be operator-registered
and its captured digest must still match at admission and execution.
"""

from __future__ import annotations

import hashlib
import json
import math
import time

import rag
from jobs import snapshot_retrieval
from state import Fault, identity
from swarm_recipe_grants import recipe_digest


MIN_INTERVAL_SECONDS = 60
MAX_INTERVAL_SECONDS = 31 * 24 * 60 * 60
MAX_SCHEDULES = 256
MAX_REQUEST_BYTES = 1024 * 1024
MAX_TIMESTAMP = 253402300799  # Last complete UTC second in year 9999.
FINISHED = frozenset({"completed", "failed", "stopped"})
STATUS_COLUMNS = ("id", "title", "request_hash", "interval_seconds", "start_at", "deadline",
                  "next_due", "next_check", "sequence", "phase", "reason", "last_check", "created", "updated")


def _json(value):
    try:
        text = json.dumps(value, sort_keys=True, separators=(",", ":"), allow_nan=False)
    except (TypeError, ValueError, RecursionError) as exc:
        raise Fault(400, "Schedule data must be finite JSON") from exc
    if len(text.encode()) > MAX_REQUEST_BYTES:
        raise Fault(413, "Schedule data exceeds one MiB")
    return text


def _number(value, label, low=0, high=MAX_TIMESTAMP):
    # JSON integers are arbitrary precision. Bound them before any conversion
    # to a C double (including isfinite), which can otherwise raise OverflowError.
    if type(value) not in (int, float) or not low <= value <= high or not math.isfinite(value):
        raise Fault(400, f"{label} must be finite and between {low} and {high}")
    return float(value)


def _frozen_retrieval(request):
    """Reconstruct captured admission data without consulting today's corpus.

    Older schedules without a creation-time pin need a newly authorised
    definition; neither retry nor reconciliation may silently select new data.
    """
    fields = {"corpus", "query", "max_chars", "top_k", "expected_pin"}
    required = {"corpus", "query", "expected_pin"}
    if (not isinstance(request, dict) or set(request) - fields
            or not required.issubset(request)):
        raise Fault(409, "Scheduled retrieval lacks a captured corpus pin; create a newly authorised schedule")
    return {"corpus": request["corpus"], "query": request["query"],
            "max_chars": request.get("max_chars", 6000), "top_k": request.get("top_k", 5),
            "pin": request["expected_pin"]}


class TaskSchedules:
    """Persistent schedule API; all times are UTC epoch seconds.

    ``create(body, key)`` accepts title, request, interval_seconds, optional
    start_at, deadline and enabled. The request contains a model and registered
    recipe steps, optionally interleaved with generation steps. The immutable
    schedule cannot be repointed: create a new schedule for a different request.
    ``check_now`` checks the existing due occurrence, not an extra out-of-band
    run. Disabling prevents future checks and never stops an admitted run.
    """

    def __init__(self, scheduler, *, clock=time.time):
        self.jobs = scheduler
        self.state = scheduler.state
        self.clock = clock
        # executescript commits implicitly. Never use it under a caller's open
        # transaction, or it would prematurely commit that caller's work.
        with self.state.lock:
            self._outside_transaction()
            self.state.db.executescript("""
                CREATE TABLE IF NOT EXISTS task_schedules(
                    id TEXT PRIMARY KEY, creation_key TEXT UNIQUE NOT NULL,
                    creation_input TEXT NOT NULL, title TEXT NOT NULL,
                    request TEXT NOT NULL, request_hash TEXT NOT NULL,
                    interval_seconds REAL NOT NULL, start_at REAL NOT NULL,
                    deadline REAL, enabled INTEGER NOT NULL CHECK(enabled IN (0,1)),
                    next_due REAL NOT NULL, next_check REAL, sequence INTEGER NOT NULL DEFAULT 0,
                    active_run TEXT REFERENCES runs(id), phase TEXT NOT NULL,
                    reason TEXT, last_check REAL, created REAL NOT NULL, updated REAL NOT NULL);
                CREATE INDEX IF NOT EXISTS task_schedules_due ON task_schedules(enabled,next_check);
                CREATE TABLE IF NOT EXISTS task_schedule_slots(
                    schedule TEXT NOT NULL REFERENCES task_schedules(id),
                    slot INTEGER NOT NULL, scheduled_for REAL NOT NULL,
                    key TEXT UNIQUE NOT NULL, request TEXT NOT NULL,
                    run TEXT REFERENCES runs(id), state TEXT NOT NULL,
                    attempts INTEGER NOT NULL DEFAULT 0, last_error TEXT,
                    created REAL NOT NULL, updated REAL NOT NULL,
                    PRIMARY KEY(schedule,slot));
                CREATE TABLE IF NOT EXISTS task_schedule_history(
                    seq INTEGER PRIMARY KEY, schedule TEXT NOT NULL REFERENCES task_schedules(id),
                    ts REAL NOT NULL, kind TEXT NOT NULL, detail TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS task_schedule_history_schedule
                    ON task_schedule_history(schedule,seq DESC);
            """)

    def _outside_transaction(self):
        if self.state.db.in_transaction:
            raise RuntimeError("Schedule operations must run outside an existing State transaction")

    def _row(self, sid):
        if not isinstance(sid, str) or not sid:
            raise Fault(400, "A schedule identity is required")
        row = self.state.db.execute("SELECT * FROM task_schedules WHERE id=?", (sid,)).fetchone()
        if row is None:
            raise Fault(404, "Unknown task schedule")
        return row

    def _event(self, db, sid, now, kind, detail):
        db.execute("INSERT INTO task_schedule_history(schedule,ts,kind,detail) VALUES(?,?,?,?)",
                   (sid, now, kind, _json(detail)))

    def _phase(self, db, row, now, phase, reason, next_check):
        if row["phase"] != phase or row["reason"] != reason:
            self._event(db, row["id"], now, phase, {"reason": reason})
        db.execute("UPDATE task_schedules SET phase=?,reason=?,next_check=?,last_check=?,updated=? WHERE id=?",
                   (phase, reason, next_check, now, now, row["id"]))

    def _snapshot(self, request):
        if not isinstance(request, dict) or request.get("kind", "agent") != "agent":
            raise Fault(400, "Recurring tasks require an Agent request")
        if any(k in request for k in ("not_before", "schedule_id", "schedule_slot", "swarm_id", "task_id", "swarm_worker")):
            raise Fault(400, "Schedule timing and delegation identities are controller-owned")
        request = json.loads(_json(request))
        request["kind"] = "agent"
        model, steps = request.get("model"), request.get("steps")
        if not isinstance(model, str) or not model.strip() or not isinstance(steps, list) or not 1 <= len(steps) <= 128:
            raise Fault(400, "Supply a model and 1–128 ordered steps")
        recipes = 0
        for step in steps:
            if not isinstance(step, dict) or "artifact" in step:
                raise Fault(400, "Invalid scheduled step")
            if step.get("type") == "recipe":
                recipes += 1
                if not isinstance(step.get("name"), str) or not step["name"].strip():
                    raise Fault(400, "A registered recipe name is required")
                alternatives = step.get("alternatives", [])
                if not isinstance(alternatives, list) or len(alternatives) > 8:
                    raise Fault(400, "Supply at most eight registered recipe alternatives")
                names = {step.get("name")}
                for alternative in alternatives:
                    if (not isinstance(alternative, dict) or set(alternative) - {"name", "recipe_hash"}
                            or not isinstance(alternative.get("name"), str) or alternative["name"] in names):
                        raise Fault(400, "Recipe alternatives must name distinct registered recipes")
                    names.add(alternative["name"])
            elif step.get("type") == "generate":
                payload = step.get("payload")
                if not isinstance(payload, dict) or not isinstance(payload.get("messages"), list) or not payload["messages"]:
                    raise Fault(400, "A generation step requires messages")
            else:
                raise Fault(400, "Unsupported scheduled step type")
        if not recipes:
            raise Fault(400, "A recurring development task requires a registered recipe")
        request = self.jobs.prepare(request)
        captured = snapshot_retrieval(request, lambda selection: rag.normalize(self.state.directory, selection))
        # Persist a public request with an explicit expected pin so ordinary
        # Scheduler admission still validates it. Never pass internal selection
        # fields through the public create API or recapture them on a later tick.
        for step, admitted in zip(request["steps"], captured["steps"]):
            if "rag_selection" in admitted:
                selected = admitted["rag_selection"]
                step["payload"]["dulche_rag"] = {
                    "corpus": selected["corpus"], "query": selected["query"],
                    "max_chars": selected["max_chars"], "top_k": selected["top_k"],
                    "expected_pin": selected["pin"],
                }
        management = getattr(getattr(self.jobs, "engines", None), "inference_management", None)
        for step in request["steps"]:
            if step["type"] == "generate" and management is not None:
                step["payload"] = management.snapshot_request(model, step["payload"])
        self._validate_pins(request)
        if len(_json(request).encode()) > MAX_REQUEST_BYTES - 1024:
            raise Fault(413, "Leave room for scheduled admission metadata")
        return request

    def _validate_pins(self, request):
        """Never prepare again: that would silently authorise changed recipes."""
        management = getattr(getattr(self.jobs, "engines", None), "inference_management", None)
        for step in request["steps"]:
            if step["type"] == "recipe":
                for choice in [step, *step.get("alternatives", [])]:
                    if recipe_digest(self.jobs._recipe(choice["name"])) != choice.get("recipe_hash"):
                        raise Fault(409, "A scheduled recipe changed; create a newly authorised schedule")
            else:
                if "dulche_rag" in step["payload"]:
                    selected = step["payload"]["dulche_rag"]
                    frozen = _frozen_retrieval(selected)
                    if rag.normalize(self.state.directory, selected) != frozen:
                        raise Fault(409, "A scheduled retrieval selection changed; create a newly authorised schedule")
                if management is not None:
                    current = management.snapshot_request(request["model"], step["payload"])
                    if current != step["payload"]:
                        raise Fault(409, "A scheduled model binding changed; create a newly authorised schedule")

    def create(self, body, key=None):
        if not isinstance(body, dict) or set(body) - {"title", "request", "interval_seconds", "start_at", "deadline", "enabled"}:
            raise Fault(400, "Invalid schedule definition")
        if not isinstance(key, str) or not 1 <= len(key) <= 256:
            raise Fault(400, "Creating a schedule requires an Idempotency-Key")
        source = _json(body)
        with self.state.lock:
            self._outside_transaction()
            previous = self.state.db.execute("SELECT id,creation_input FROM task_schedules WHERE creation_key=?", (key,)).fetchone()
            if previous:
                if previous["creation_input"] != source:
                    raise Fault(409, "This schedule key belongs to a different definition")
                return self.status(previous["id"])
            now = self.clock()
            title = body.get("title")
            if not isinstance(title, str) or not title.strip() or len(title) > 200:
                raise Fault(400, "A schedule title must contain 1–200 characters")
            interval = _number(body.get("interval_seconds"), "interval_seconds", MIN_INTERVAL_SECONDS, MAX_INTERVAL_SECONDS)
            start = _number(body.get("start_at", now), "start_at")
            deadline = body.get("deadline")
            if deadline is not None:
                deadline = _number(deadline, "deadline")
                if deadline <= max(start, now):
                    raise Fault(400, "The deadline must be after the first check and the current time")
            enabled = body.get("enabled", True)
            if type(enabled) is not bool:
                raise Fault(400, "enabled must be a boolean")
            request = _json(self._snapshot(body.get("request")))
            digest = hashlib.sha256(request.encode()).hexdigest()
            sid = identity()
            with self.state.transaction() as db:
                # A second daemon/connection may have won creation while pins
                # were read. The unique key remains the cross-process arbiter.
                previous = db.execute("SELECT id,creation_input FROM task_schedules WHERE creation_key=?", (key,)).fetchone()
                if previous:
                    if previous["creation_input"] != source:
                        raise Fault(409, "This schedule key belongs to a different definition")
                    sid = previous["id"]
                else:
                    if db.execute("SELECT count(*) FROM task_schedules").fetchone()[0] >= MAX_SCHEDULES:
                        raise Fault(429, "The retained schedule limit has been reached")
                    db.execute("""INSERT INTO task_schedules
                        (id,creation_key,creation_input,title,request,request_hash,interval_seconds,start_at,deadline,
                         enabled,next_due,next_check,phase,created,updated)
                        VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)""",
                        (sid,key,source,title.strip(),request,digest,interval,start,deadline,int(enabled),start,
                         start if enabled else None,"waiting" if enabled else "disabled",now,now))
                    self._event(db, sid, now, "created", {"request_hash": digest, "enabled": enabled})
            return self.status(sid)

    def status(self, sid, *, history_limit=50, full=True):
        if type(history_limit) is not int or not 0 <= history_limit <= 200:
            raise Fault(400, "history_limit must be between zero and 200")
        if type(full) is not bool:
            raise Fault(400, "full must be a boolean")
        with self.state.lock:
            if not isinstance(sid, str) or not sid:
                raise Fault(400, "A schedule identity is required")
            columns = [*STATUS_COLUMNS, "enabled", "active_run", *(["request"] if full else [])]
            row = self.state.db.execute("SELECT " + ",".join(columns) + " FROM task_schedules WHERE id=?", (sid,)).fetchone()
            if row is None:
                raise Fault(404, "Unknown task schedule")
            result = {k: row[k] for k in STATUS_COLUMNS}
            result["enabled"] = bool(row["enabled"])
            if full:
                result["request"] = json.loads(row["request"])
            # This join exposes a run even if admission committed just before
            # the process died and the schedule has not recorded its run ID.
            recent = self.state.db.execute("""SELECT s.slot,s.scheduled_for,s.state AS slot_state,s.attempts,s.last_error,
                r.id AS run_id,r.state AS run_state,r.reason AS run_reason
                FROM task_schedule_slots s LEFT JOIN runs r ON r.key=s.key
                WHERE s.schedule=? ORDER BY s.slot DESC LIMIT 1""", (sid,)).fetchone()
            result["latest_occurrence"] = dict(recent) if recent else None
            result["active_run"] = row["active_run"]
            result["stop_all"] = bool(self.state.get("stop_all", False))
            result["history"] = [{**dict(r), "detail": json.loads(r["detail"])} for r in self.state.db.execute(
                "SELECT seq,ts,kind,detail FROM task_schedule_history WHERE schedule=? ORDER BY seq DESC LIMIT ?",
                (sid, history_limit)).fetchall()]
            return result

    def list(self, *, limit=100, offset=0):
        if (type(limit) is not int or not 1 <= limit <= MAX_SCHEDULES
                or type(offset) is not int or not 0 <= offset <= 2 ** 63 - 1):
            raise Fault(400, "Invalid schedule page")
        with self.state.lock:
            ids = [r[0] for r in self.state.db.execute("SELECT id FROM task_schedules ORDER BY created,id LIMIT ? OFFSET ?", (limit, offset))]
            return [self.status(sid, history_limit=0, full=False) for sid in ids]

    def set_enabled(self, sid, enabled):
        if type(enabled) is not bool:
            raise Fault(400, "enabled must be a boolean")
        with self.state.lock:
            self._outside_transaction()
            now = self.clock()
            with self.state.transaction() as db:
                row = self._row(sid)
                if enabled and row["deadline"] is not None and now >= row["deadline"]:
                    raise Fault(409, "This schedule's deadline has passed; create a new schedule")
                if bool(row["enabled"]) != enabled:
                    db.execute("UPDATE task_schedules SET enabled=? WHERE id=?", (int(enabled), sid))
                    self._phase(db, row, now, "waiting" if enabled else "disabled", None,
                                max(now, row["next_due"]) if enabled else None)
            return self.status(sid)

    def _reconcile(self, db, row, slot, run, now):
        """Record an already committed admission once, including after restart."""
        if row["sequence"] != slot["slot"]:
            return
        actual = db.execute("SELECT request FROM runs WHERE id=? AND key=?", (run, slot["key"])).fetchone()
        try:
            expected = _json(snapshot_retrieval(json.loads(slot["request"]), _frozen_retrieval))
        except Fault as exc:
            self._phase(db, row, now, "blocked", str(exc),
                        now + row["interval_seconds"] if row["enabled"] else None)
            return
        if actual is None or _json(json.loads(actual["request"])) != expected:
            self._phase(db, row, now, "blocked", "Occurrence key conflicts with a different admitted request",
                        now + row["interval_seconds"] if row["enabled"] else None)
            return
        next_due = slot["scheduled_for"] + row["interval_seconds"]
        if next_due <= now:
            next_due += (math.floor((now - next_due) / row["interval_seconds"]) + 1) * row["interval_seconds"]
        db.execute("UPDATE task_schedule_slots SET run=?,state='enqueued',last_error=NULL,updated=? WHERE schedule=? AND slot=?",
                   (run, now, row["id"], slot["slot"]))
        db.execute("UPDATE task_schedules SET sequence=sequence+1,active_run=?,next_due=? WHERE id=?",
                   (run, next_due, row["id"]))
        expired = row["deadline"] is not None and now >= row["deadline"]
        if expired:
            db.execute("UPDATE task_schedules SET enabled=0 WHERE id=?", (row["id"],))
        phase = "expired" if expired else ("waiting" if row["enabled"] else "disabled")
        self._phase(db, row, now, phase, None, next_due if row["enabled"] and not expired else None)
        self._event(db, row["id"], now, "enqueued", {"slot": slot["slot"], "scheduled_for": slot["scheduled_for"], "run": run})

    def _check(self, sid, now):
        with self.state.lock:
            self._outside_transaction()
            with self.state.transaction() as db:
                row = self._row(sid)
                slot = db.execute("SELECT * FROM task_schedule_slots WHERE schedule=? AND slot=?", (sid, row["sequence"])).fetchone()
                existing = db.execute("SELECT id FROM runs WHERE key=?", (slot["key"],)).fetchone() if slot else None
                if existing:
                    self._reconcile(db, row, slot, existing["id"], now)
                    return
                if not row["enabled"]:
                    return
                if row["deadline"] is not None and now >= row["deadline"]:
                    db.execute("UPDATE task_schedules SET enabled=0 WHERE id=?", (sid,))
                    self._phase(db, row, now, "expired", "Schedule deadline reached", None)
                    return
                if self.state.get("stop_all", False) or getattr(self.jobs, "closing", False) or self.state.get("close_intent"):
                    self._phase(db, row, now, "blocked", "Agent admission is stopped", now + 30)
                    return
                if row["active_run"]:
                    run = db.execute("SELECT state,reason FROM runs WHERE id=?", (row["active_run"],)).fetchone()
                    if run is None or run["state"] not in FINISHED or row["active_run"] in self.jobs.active:
                        state = run["state"] if run else "unavailable"
                        self._phase(db, row, now, "waiting_for_run", "Previous run is " + state, now + 30)
                        return
                    self._event(db, sid, now, "run_finished", {"run": row["active_run"], "state": run["state"], "reason": run["reason"]})
                    db.execute("UPDATE task_schedules SET active_run=NULL WHERE id=?", (sid,))
                if not slot and now < row["next_due"]:
                    self._phase(db, row, now, "waiting", None, row["next_due"])
                    return
                if slot is None:
                    missed = max(0, math.floor((now - row["next_due"]) / row["interval_seconds"]))
                    due = row["next_due"] + missed * row["interval_seconds"]
                    request = json.loads(row["request"])
                    request.update(not_before=due, schedule_id=sid, schedule_slot=row["sequence"])
                    key = f"task-schedule:{sid}:{row['sequence']}"
                    db.execute("""INSERT INTO task_schedule_slots(schedule,slot,scheduled_for,key,request,state,created,updated)
                        VALUES(?,?,?,?,?,'pending',?,?)""", (sid,row["sequence"],due,key,_json(request),now,now))
                    slot = db.execute("SELECT * FROM task_schedule_slots WHERE schedule=? AND slot=?", (sid,row["sequence"])).fetchone()
                    self._event(db, sid, now, "occurrence_reserved", {"slot": slot["slot"], "scheduled_for": due, "missed_coalesced": missed})
                db.execute("UPDATE task_schedule_slots SET attempts=attempts+1,updated=? WHERE schedule=? AND slot=?", (now,sid,slot["slot"]))
            # No open SQLite transaction across Scheduler.create: it owns its
            # admission transaction. The reentrant lock serialises this daemon's
            # disable/stop calls; unique runs.key arbitrates other connections.
            try:
                request = json.loads(slot["request"])
                self._validate_pins(request)
                # Pin inspection may take time or another connection may have
                # disabled this schedule. Recheck the boundary immediately
                # before queue admission, rather than relying on tick's clock.
                now = self.clock()
                with self.state.transaction() as db:
                    row = self._row(sid)
                    if not row["enabled"]:
                        return
                    if row["deadline"] is not None and now >= row["deadline"]:
                        db.execute("UPDATE task_schedules SET enabled=0 WHERE id=?", (sid,))
                        self._phase(db, row, now, "expired", "Schedule deadline reached", None)
                        return
                    if self.state.get("stop_all", False) or getattr(self.jobs, "closing", False) or self.state.get("close_intent"):
                        self._phase(db, row, now, "blocked", "Agent admission is stopped", now + 30)
                        return
                run = self.jobs.create(request, slot["key"])
            except Exception as exc:
                now = self.clock()
                with self.state.transaction() as db:
                    row = self._row(sid)
                    existing = db.execute("SELECT id FROM runs WHERE key=?", (slot["key"],)).fetchone()
                    if existing:
                        self._reconcile(db, row, slot, existing["id"], now)
                        return
                    message = str(exc)[:1500] if isinstance(exc, Fault) else f"Schedule admission failed ({type(exc).__name__})"
                    db.execute("UPDATE task_schedule_slots SET last_error=?,updated=? WHERE schedule=? AND slot=?", (message,now,sid,slot["slot"]))
                    delay = min(row["interval_seconds"], min(300, 30 * 2 ** min(slot["attempts"], 4)))
                    self._phase(db, row, now, "blocked", message, now + delay if row["enabled"] else None)
                return
            now = self.clock()
            with self.state.transaction() as db:
                row = self._row(sid)
                self._reconcile(db, row, slot, run, now)

    def check_now(self, sid):
        self._check(sid, self.clock())
        return self.status(sid)

    def tick(self, *, limit=32):
        """Check due work without a thread, model call or hardware operation.

        Ordinary admission failures are retained per schedule; other schedules
        still progress. Infrastructure/transaction failures propagate to the
        daemon monitor, whose existing error policy owns retry and visibility.
        """
        if type(limit) is not int or not 1 <= limit <= MAX_SCHEDULES:
            raise Fault(400, "Invalid schedule tick limit")
        now = self.clock()
        with self.state.lock:
            self._outside_transaction()
            ids = [r[0] for r in self.state.db.execute("""SELECT id FROM task_schedules WHERE enabled=1
                AND (next_check<=? OR deadline<=?) ORDER BY next_check,id LIMIT ?""", (now,now,limit)).fetchall()]
        for sid in ids:
            self._check(sid, self.clock())
        return [self.status(sid, history_limit=0, full=False) for sid in ids]
