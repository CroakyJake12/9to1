"""Durable local run queue. Only owner-registered recipes may produce OS actions."""

import contextlib
from dataclasses import dataclass
import errno
import hashlib
import json
import logging
import os
import re
import stat
import tempfile
from pathlib import Path
import signal
import shutil
import math
import subprocess
import threading
import time

from engine_profiles import EngineError
from recipe_inputs import sealed_execution, validate_inputs
from state import Fault, identity, retained_request
import rag
from swarm_recipe_grants import authorize_recipe, child_stop_reason, recipe_digest
from run_recovery import RecipeFailure, RunRecovery, normalize_policy


LOG = logging.getLogger("dulche")


TERMINAL = {"completed", "failed", "stopped", "checkpointed", "review"}
RECIPE_STORAGE_FLOOR = 60 * 2**30
MAX_STEPS = 128


@dataclass(frozen=True)
class RunStopReceipt:
    """Settlement of the exact execution captured by one per-run stop request."""

    _scheduler: "Scheduler"
    _run: str
    _finished: threading.Event | None

    def wait(self, timeout=2.0):
        if type(timeout) not in (int, float) or not 0 <= timeout <= 2:
            raise ValueError("Stop settlement wait must be between zero and two seconds")
        # Call after releasing the controller/scheduler lock: _execute needs that
        # same lock to retire its control and acknowledge its own cleanup.
        acknowledged = self._finished is None or self._finished.wait(timeout)
        with self._scheduler.cv:
            status = self._scheduler.state.summary(self._run)
            status["settled"] = (
                acknowledged
                and self._run not in self._scheduler.active
                and status["state"] in TERMINAL
            )
            return status


def bound_recipe(scheduler, name, **scope):
    # Preserve the legacy one-argument recipe seam used by existing owners.
    if isinstance(name, str) and re.fullmatch(r"train-convert-[0-9a-f]{32}-[0-9a-f]{24}", name):
        if getattr(scheduler, "supports_template_recipe_resolver", False) is not True:
            raise Fault(503, "Scheduler lacks template recipe ownership verification")
        return Scheduler._recipe(scheduler, name, **scope)
    return scheduler._recipe(name)


def snapshot_retrieval(request, resolve):
    """Copy public retrieval fields into the exact admitted request shape.

    Admission resolves and validates the current private corpus. Durable schedule
    reconciliation uses its previously captured pin instead: a corpus being
    replaced or removed after admission cannot invalidate an existing run's
    identity or cause its committed action to be admitted a second time.
    """
    result = {**request, "steps": [dict(step) for step in request["steps"]]}
    for step in result["steps"]:
        if "rag_selection" in step:
            raise Fault(400, "Retrieval selections are issued by the scheduler")
        if step["type"] != "generate":
            continue
        payload = dict(step["payload"])
        if "dulche_rag" in payload:
            if request.get("external_client_id") or request.get("kind") == "swarm":
                raise Fault(403, "Retrieval is limited to explicitly scoped local requests")
            step["rag_selection"] = resolve(payload.pop("dulche_rag"))
        step["payload"] = payload
    return result


class Scheduler:
    supports_pinned_recipe_inputs = True
    supports_template_recipe_resolver = True

    def __init__(self, state, engines, permitted, capacity, *, admit=None, prepare=None, recover=None):
        self.state, self.engines = state, engines
        self.permitted, self.capacity = permitted, capacity
        self.admit = admit or permitted
        self.prepare_model = prepare
        self.recover = recover
        self.cv = threading.Condition(state.lock)
        self.active = {}
        self.closing = False
        self.recovery = RunRecovery(state)
        self.recovery.restore()
        self.thread = threading.Thread(
            target=self._dispatch, name="dulche-dispatch", daemon=True
        )
        self.thread.start()

    def create(self, request, key=None):
        if not isinstance(request, dict):
            raise Fault(400, "A task request must be an object")
        request = normalize_policy(request)
        model = request.get("model")
        steps = request.get("steps")
        if (
            request.get("kind") != "swarm"
            and isinstance(steps, list)
            and any(isinstance(x, dict) and "artifact" in x for x in steps)
        ):
            raise Fault(403, "Only scheduled swarm jobs carry artifact evidence")
        if (
            not isinstance(model, str)
            or not model
            or not isinstance(steps, list)
            or not 1 <= len(steps) <= MAX_STEPS
        ):
            raise Fault(400, "Supply a model and 1–128 ordered steps")
        schedule = request.get("not_before", 0)
        if (
            type(schedule) not in (int, float)
            or not 0 <= schedule <= 253402300799
            or not math.isfinite(schedule)
        ):
            raise Fault(400, "not_before must be a UTC epoch timestamp")
        for step in steps:
            if not isinstance(step, dict):
                raise Fault(400, "Invalid step")
            if step.get("type") == "generate":
                args = step.get("payload")
                if (
                    not isinstance(args, dict)
                    or not isinstance(args.get("messages"), list)
                    or not args["messages"]
                ):
                    raise Fault(400, "A generation step requires messages")
            elif step.get("type") == "recipe":
                bound_recipe(self, step.get("name"), request=request, key=key, admitting=True)
                alternatives = step.get("alternatives", [])
                if not isinstance(alternatives, list) or len(alternatives) > 8:
                    raise Fault(400, "Supply at most eight registered recipe alternatives")
                names = {step.get("name")}
                for alternative in alternatives:
                    if (not isinstance(alternative, dict) or set(alternative) - {"name", "recipe_hash"}
                            or not isinstance(alternative.get("name"), str) or alternative["name"] in names):
                        raise Fault(400, "Recipe alternatives must name distinct registered recipes")
                    bound_recipe(self, alternative["name"], request=request, key=key, admitting=True)
                    names.add(alternative["name"])
            else:
                raise Fault(400, "Unsupported step type")
        # Keep retrieval outside provider payloads and capture the exact corpus
        # before durable admission. Swarms use their separately admitted parent
        # corpus and include the excerpts before their own token-budget check.
        request = snapshot_retrieval(request, lambda selection: rag.normalize(self.state.directory, selection))
        if key is not None and (not isinstance(key, str) or not 1 <= len(key) <= 256):
            raise Fault(400, "Invalid idempotency key")
        if any(s["type"] == "recipe" for s in steps) and not key:
            raise Fault(400, "Development actions require an Idempotency-Key")
        with self.cv, self.state.transaction() as db:
            management = getattr(self.engines, "inference_management", None)
            if management is not None:
                request = {**request, "steps": [
                    {**step, "payload": management.snapshot_request(model, step["payload"])}
                    if step.get("type") == "generate" else dict(step)
                    for step in request["steps"]
                ]}
            body = json.dumps(request, sort_keys=True, separators=(",", ":"), allow_nan=False)
            prior = db.execute(
                "SELECT id,request FROM runs WHERE key=?", (key,)
            ).fetchone()
            if prior:
                if prior["request"] != body:
                    raise Fault(
                        409, "This idempotency key belongs to a different request"
                    )
                return prior["id"]
            # Exact idempotent lookups above do not admit, enqueue or replay work.
            # A full volume must not hide an already committed run identity from
            # a reconnecting caller. Keep the unchanged reserve for every new run,
            # under the same transaction as the unique-key lookup and insertion.
            if shutil.disk_usage(self.state.directory).free <= 50 * 2**30 + 32 * 2**20:
                raise Fault(507, "Dulche state volume has reached its storage floor")
            if self.closing or (
                request.get("kind") != "chat" and self.state.get("stop_all", False)
            ):
                raise Fault(409, "Agent admission is stopped")
            self.admit(model)
            queued = db.execute(
                "SELECT COUNT(*) FROM runs WHERE state IN ('queued','running')"
            ).fetchone()[0]
            if queued >= 32:
                raise Fault(429, "The local job queue is full")
            run, now = identity(), time.time()
            db.execute(
                "INSERT INTO runs(id,key,request,model,state,created,updated) VALUES(?,?,?,?,'queued',?,?)",
                (run, key, body, model, now, now),
            )
            self.state.record(run, 0, "queued", {"steps": len(steps)})
            self.cv.notify_all()
            return run

    def _recipe(self, name, *, request=None, key=None, run=None, admitting=False):
        if not isinstance(name, str) or not name:
            raise Fault(400, "A registered recipe name is required")
        # Only the trusted Train owner can resolve this explicit template scope.
        # Generated model text cannot install a resolver or supply recipe bytes.
        automatic = bool(re.fullmatch(r"train-convert-[0-9a-f]{32}-[0-9a-f]{24}", name))
        if automatic:
            resolver = getattr(self, "training_recipe_resolver", None)
            if resolver is None:
                raise Fault(503, "Training recipe owner is not ready after service restoration")
            recipe = resolver(name, request=request, key=key, run=run, admitting=admitting)
            if type(recipe) is not dict:
                raise Fault(403, "No admitted template authorizes this conversion recipe")
        else:
            path = self.state.directory / "approved-recipes.json"
            if not path.exists():
                raise Fault(
                    403, "No development recipes have been registered by the local operator"
                )
            info = path.lstat()
            if (
                not path.is_file()
                or path.is_symlink()
                or info.st_uid != os.getuid()
                or info.st_mode & 0o077
            ):
                raise Fault(403, "Recipe registry must be a private operator-owned file")
            recipe = json.loads(path.read_text()).get(name)
            if not isinstance(recipe, dict):
                raise Fault(403, "This development recipe has not been registered")
        argv = recipe.get("argv")
        if (
            not isinstance(argv, list)
            or not argv
            or not all(isinstance(a, str) for a in argv)
            or not Path(argv[0]).is_absolute()
        ):
            raise Fault(
                400, "Recipe must specify an absolute executable and an argument list"
            )
        if not Path(recipe.get("cwd", "")).is_absolute():
            raise Fault(400, "Recipe must specify an absolute working directory")
        validate_inputs(recipe)
        return recipe

    def global_capacity(self, incoming):
        # Preserve the separately qualified native worker/mentor configuration.
        worker = "inkling-2-mini-strata-sq-10"
        mentor = "local-2c31f26c4d698422017d6c14"
        models = {incoming, *(a["model"] for a in self.active.values())}
        if worker in models and models <= {worker, mentor}:
            return max(4, min(32, self.capacity(worker) + (1 if mentor in models else 0)))
        return 4

    def _dispatch(self):
        while True:
            with self.cv:
                if self.closing:
                    return
                now = time.time()
                tickets = self.state.db.execute(
                    "SELECT r.id,r.model,r.request FROM runs r "
                    "LEFT JOIN run_recovery rr ON r.id=rr.run "
                    "WHERE r.state='queued' AND COALESCE(rr.retry_at,0)<=? ORDER BY r.created",
                    (now,),
                ).fetchall()
                for row in tickets:
                    if row["id"] in self.active:
                        continue
                    # Decode each retained ticket independently. SQLite JSON extraction
                    # over the whole queue can abort the sole dispatcher on one bad row.
                    try:
                        request = retained_request(row["request"])
                        schedule = request.get("not_before", 0)
                        if (type(schedule) not in (int, float)
                                or not 0 <= schedule <= 253402300799
                                or not math.isfinite(schedule)):
                            raise Fault(409, "Retained run schedule is invalid; review required")
                    except Fault as exc:
                        # No admission or effect occurred here. Retain the original
                        # authority, step, prior receipts and retry record for review.
                        with self.state.transaction() as db:
                            changed = db.execute(
                                "UPDATE runs SET state='review',reason=?,updated=? WHERE id=? AND state='queued'",
                                (str(exc), time.time(), row["id"]),
                            ).rowcount
                            if changed:
                                self.state.record(row["id"], -1, "request_invalid", {"message": str(exc)})
                        continue
                    if schedule > now:
                        continue
                    model = row["model"]
                    try:
                        if request.get("kind") == "swarm":
                            reason = child_stop_reason(
                                self.state, request.get("swarm_id"), request.get("task_id"),
                                request.get("swarm_job_kind"),
                            )
                            if reason:
                                with self.state.transaction() as db:
                                    db.execute(
                                        "UPDATE runs SET state='stopped',reason=?,updated=? WHERE id=? AND state='queued'",
                                        (reason, time.time(), row["id"]),
                                    )
                                    self.state.record(row["id"], -1, "parent_stop", {"reason": reason})
                                continue
                        if (
                            sum(a["model"] == model for a in self.active.values())
                            >= self.capacity(model)
                            or len(self.active) >= self.global_capacity(model)
                        ):
                            continue
                        # Benchmarks measure an explicitly loaded runtime. A
                        # queued ticket cannot authorize starting a cold model.
                        if request.get("kind") != "benchmark" and self.prepare_model is not None and not self.prepare_model(model):
                            continue
                        self.permitted(model, queued=True)
                    except Exception as exc:
                        if self.recovery.retry(row["id"], exc, phase="admission"):
                            continue
                        if isinstance(exc, Fault) and self.prepare_model is None and request.get("kind") != "benchmark":
                            # Retain the legacy dispatcher contract for a busy model.
                            continue
                        if isinstance(exc, (Fault, EngineError)):
                            reason = str(exc)[:1500]
                        else:
                            LOG.exception("Admission failed for queued run %s", row["id"])
                            reason = "Model admission failed (" + type(exc).__name__ + "); inspect service logs"
                        # A failed admission must not kill the sole dispatcher or
                        # strand unrelated durable tickets. Save the outcome and
                        # event together; no external action has been dispatched.
                        with self.state.transaction() as db:
                            db.execute(
                                "UPDATE runs SET state='failed',reason=?,updated=? WHERE id=? AND state='queued'",
                                (reason, time.time(), row["id"]),
                            )
                            self.state.record(row["id"], -1, "error", {"message": reason})
                        continue
                    run = row["id"]
                    control = {
                        "model": model,
                        "cancel": threading.Event(),
                        "process": None,
                        "phase": "starting",
                        "finished": threading.Event(),
                        "admitted": False,
                    }
                    self.active[run] = control
                    self.state.db.execute(
                        "UPDATE runs SET state='running',reason=NULL,updated=? WHERE id=?",
                        (time.time(), run),
                    )
                    try:
                        threading.Thread(
                            target=self._execute,
                            args=(run, control),
                            name=f"dulche-{run[:8]}",
                            daemon=True,
                        ).start()
                        # The worker must acquire this same lock before effects.
                        # A start that raises, even after creating a late thread,
                        # never grants execution to its control.
                        control["admitted"] = True
                    except Exception as exc:
                        control["cancel"].set()
                        control["phase"] = "start_rejected"
                        self.active.pop(run, None)
                        control["finished"].set()  # No execution was admitted.
                        reason = "Execution worker could not start (" + type(exc).__name__ + "): " + str(exc)[:1200]
                        retryable = (isinstance(exc, RuntimeError) or
                                     isinstance(exc, OSError) and exc.errno in {errno.EAGAIN, errno.ENOMEM})
                        failure = Fault(503 if retryable else 500, reason)
                        scheduled = self.recovery.retry(run, failure, phase="admission")
                        with self.state.transaction() as db:
                            if not scheduled:
                                db.execute(
                                    "UPDATE runs SET state='failed',reason=?,updated=? WHERE id=? AND state='running'",
                                    (reason, time.time(), run),
                                )
                            self.state.record(run, -1, "worker_start_failed", {
                                "message": reason, "execution_admitted": False, "retry_scheduled": scheduled,
                            })
                self.cv.wait(timeout=0.5)

    def _stream(self, run, attempt, payload, response, cancel, started):
        batch, content, reasoning, calls = [], [], [], {}
        usage, finish, last, response_id = {}, None, 0.0, run
        ttft = None
        timings = {}
        for raw in response:
            if cancel.is_set():
                raise Fault(409, "Execution interrupted")
            if not raw.startswith(b"data:"):
                continue
            value = raw[5:].strip()
            if value == b"[DONE]":
                break
            data = json.loads(value)
            if data.get("error"):
                raise Fault(502, str(data["error"])[:1000])
            if data.get("id"):
                response_id = data["id"]
            if data.get("usage"):
                usage = data["usage"]
            if data.get("timings"):
                timings = data["timings"]
            batch.append(data)
            for choice in data.get("choices", []):
                delta = choice.get("delta", {})
                if ttft is None and any(
                    delta.get(k)
                    for k in ("content", "reasoning_content", "reasoning", "tool_calls")
                ):
                    ttft = time.monotonic() - started
                content.append(delta.get("content") or "")
                reasoning.append(
                    delta.get("reasoning_content") or delta.get("reasoning") or ""
                )
                for piece in delta.get("tool_calls") or []:
                    call = calls.setdefault(
                        piece.get("index", 0),
                        {
                            "id": "",
                            "type": "function",
                            "function": {"name": "", "arguments": ""},
                        },
                    )
                    if piece.get("id"):
                        call["id"] = piece["id"]
                    for k in ("name", "arguments"):
                        call["function"][k] += (piece.get("function") or {}).get(
                            k
                        ) or ""
                if choice.get("finish_reason"):
                    finish = choice["finish_reason"]
            if time.monotonic() - last >= 0.10 or len(batch) >= 32:
                self._publish(run, attempt, "chunks", batch)
                batch, last = [], time.monotonic()
        if batch:
            self._publish(run, attempt, "chunks", batch)
        if finish is None:
            raise Fault(502, "Engine stream closed without a finish reason")
        message = {"role": "assistant", "content": "".join(content)}
        if any(reasoning):
            message["reasoning_content"] = "".join(reasoning)
        if calls:
            message["tool_calls"] = [c for _, c in sorted(calls.items())]
        return {
            "id": response_id,
            "object": "chat.completion",
            "model": payload["model"],
            "choices": [{"index": 0, "message": message, "finish_reason": finish}],
            "usage": usage,
            "elapsed_s": time.monotonic() - started,
            "ttft_s": ttft,
            "timings": timings,
        }

    def _publish(self, run, attempt, kind, value):
        with self.cv:
            if kind == "chunks" and value and run in self.active:
                self.active[run]["emitted"] = True
            self.state.record(run, attempt, kind, value)
            self.cv.notify_all()

    def _run_recipe(self, run, n, step, control):
        with self.cv:
            if control["cancel"].is_set():
                raise Fault(409, "Execution interrupted")
            request = self.state.status(run, full=True)["request"]
            recipe = bound_recipe(self, step["name"], request=request, run=run)
            digest = recipe_digest(recipe)
            task_grant = None
            if request.get("kind") == "swarm":
                task_grant = authorize_recipe(self.state, request, step["name"], recipe)
            # Pin the operator-approved exact recipe at enqueue time, including its arguments.
            if step.get("recipe_hash") != digest:
                raise Fault(409, "The registered recipe changed; approve a new run")
            logdir = self.state.directory / "logs"
            logdir.mkdir(mode=0o700, exist_ok=True)
            # Apply the existing running-tool storage floor before any external
            # action starts. A pressure refusal is an admission failure, not an
            # uncertain recipe effect. Keep the runtime check for later changes.
            if shutil.disk_usage(logdir).free < RECIPE_STORAGE_FLOOR:
                raise Fault(507, "Development action cannot start: recipe log volume is below its storage floor")
            log = logdir / f"{run}-{n}-{identity()}.log"
            input_source = step.get("input_from_step")
            input_file = None
            if input_source is not None:
                receipts = self.state.status(run, full=True)["completed_steps"]
                if (
                    type(input_source) is not int
                    or input_source < 0
                    or input_source >= len(receipts)
                ):
                    raise Fault(400, "Input must refer to an earlier completed step")
                previous = receipts[input_source]
                content = (
                    previous.get("choices", [{}])[0].get("message", {}).get("content")
                )
                if not isinstance(content, str):
                    raise Fault(400, "Earlier step has no text output")
                input_file = tempfile.TemporaryFile(dir=logdir)
                input_file.write(content.encode())
                input_file.seek(0)
            if step.get("artifact") is not None:
                req = request
                sid, tid = req.get("swarm_id"), req.get("task_id")
                if (
                    step.get("artifact") is not True
                    or input_file
                    or req.get("kind") != "swarm"
                    or recipe.get("swarm_input") != "artifact-json"
                    or not all(
                        isinstance(s, str) and re.fullmatch(r"[A-Za-z0-9_-]{1,128}", s)
                        for s in (sid, tid)
                    )
                ):
                    raise Fault(
                        403,
                        "Artifact input requires a registered swarm verifier and valid task identities",
                    )
                base = self.state.directory / "swarm-artifacts"
                path = base / sid / (tid + ".json")
                if base.is_symlink() or path.parent.is_symlink():
                    raise Fault(403, "Undeclared artifact location")
                fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
                with os.fdopen(fd, "rb") as source:
                    info = os.fstat(source.fileno())
                    if (
                        not stat.S_ISREG(info.st_mode)
                        or info.st_uid != os.getuid()
                        or info.st_mode & 0o077
                        or info.st_size > 8 * 1024**2
                    ):
                        raise Fault(
                            403, "Artifact must be a bounded private regular file"
                        )
                    data = source.read(8 * 1024**2 + 1)
                value = json.loads(data)
                deliverable = value.get("deliverable")
                if (
                    not isinstance(deliverable, str)
                    or value.get("artifact_sha256")
                    != hashlib.sha256(deliverable.encode()).hexdigest()
                ):
                    raise Fault(409, "Artifact failed content hash verification")
                if (value.get("swarm_id") != sid or value.get("task_id") != tid
                        or not task_grant
                        or value.get("artifact_sha256") != task_grant.get("artifact_sha256")
                        or deliverable != task_grant.get("deliverable")
                        or value.get("role") != task_grant.get("role")
                        or value.get("acceptance") != task_grant.get("acceptance")):
                    raise Fault(409, "Artifact differs from the durable authorized task")
                input_file = tempfile.TemporaryFile(dir=logdir)
                input_file.write(data)
                input_file.seek(0)
            with contextlib.ExitStack() as stack:
                if input_file:
                    stack.enter_context(input_file)
                execution = stack.enter_context(sealed_execution(recipe))
                launch_options = ({k: execution[k] for k in ("executable", "pass_fds")}
                                  if execution is not None else {})
                execution_receipt = ({"execution": execution["mode"],
                                      "executable_sha256": execution["sha256"]}
                                     if execution is not None else {})
                if shutil.disk_usage(logdir).free < RECIPE_STORAGE_FLOOR:
                    raise Fault(507, "Development action cannot start: recipe log volume is below its storage floor")
                f = stack.enter_context(log.open("xb"))
                # Preparation failures have no external effects to review. Save
                # uncertainty only after input/log validation, immediately before
                # launch, while retaining the scheduler's cancellation lock.
                with self.state.transaction() as db:
                    db.execute("UPDATE runs SET reason='recipe dispatched' WHERE id=?", (run,))
                    self.state.record(run, n, "dispatch", {
                        "recipe": step["name"], "hash": digest, "log": str(log),
                        **execution_receipt,
                    })
                try:
                    proc = subprocess.Popen(
                        recipe["argv"],
                        cwd=recipe["cwd"],
                        stdin=input_file or subprocess.DEVNULL,
                        stdout=f,
                        stderr=subprocess.STDOUT,
                        start_new_session=True,
                        **launch_options,
                    )
                except OSError as exc:
                    # Popen did not hand back a process: there is no dispatched tool
                    # effect to approve. Retain the diagnostic and try a pinned route.
                    with self.state.transaction() as db:
                        db.execute("UPDATE runs SET reason='recipe not started' WHERE id=?", (run,))
                        self.state.record(run, n, "dispatch_failed", {"recipe": step["name"], "message": str(exc)[:1500]})
                    raise RecipeFailure(422, "Development action could not start: " + str(exc),
                                        replay_safe=True, started=False) from exc
            control["process"] = proc
            control["phase"] = "tool"
        try:
            deadline = time.monotonic() + min(
                7200, max(1, int(recipe.get("timeout_s", 1200)))
            )
            while proc.poll() is None:
                if (
                    control["cancel"].wait(0.15)
                    or time.monotonic() >= deadline
                    or shutil.disk_usage(logdir).free < RECIPE_STORAGE_FLOOR
                ):
                    self._terminate(proc)
                    raise Fault(
                        409,
                        "Interrupted development action; review the log before continuing",
                    )
            # A process exit is different from an interrupted/unknown action.
            # Retain typed evidence without converting a non-replay-safe action
            # into a retry or discarding its earlier committed effects.
            with self.cv:
                self.state.record(run, n, "recipe_exit", {
                    "recipe": step["name"], "hash": digest, "log": str(log),
                    "exit_code": proc.returncode, "process_exited": True,
                    "cancelled": control["cancel"].is_set(), **execution_receipt,
                })
            if proc.returncode:
                raise RecipeFailure(
                    422, f"Development action exited {proc.returncode}; log {log}",
                    replay_safe=recipe.get("retry_safe") is True, started=True,
                )
            return {
                "recipe": step["name"],
                "exit_code": proc.returncode,
                "log": str(log),
                **execution_receipt,
            }
        finally:
            with self.cv:
                control["process"] = None
                control["phase"] = "checkpoint"

    @staticmethod
    def _terminate(proc):
        if proc.poll() is not None:
            return
        try:
            os.killpg(proc.pid, signal.SIGTERM)
            try:
                proc.wait(timeout=2)
            except subprocess.TimeoutExpired:
                os.killpg(proc.pid, signal.SIGKILL)
                proc.wait(timeout=3)
        except ProcessLookupError:
            pass

    def prepare(self, request):
        request = normalize_policy(request)
        for step in (
            request.get("steps", []) if isinstance(request.get("steps"), list) else []
        ):
            if isinstance(step, dict) and step.get("type") == "recipe":
                recipe = bound_recipe(self, step.get("name"), request=request)
                if request.get("kind") == "swarm":
                    authorize_recipe(self.state, request, step["name"], recipe)
                step["recipe_hash"] = recipe_digest(recipe)
                alternatives = step.get("alternatives", [])
                if not isinstance(alternatives, list) or len(alternatives) > 8:
                    raise Fault(400, "Supply at most eight registered recipe alternatives")
                for alternative in alternatives:
                    if not isinstance(alternative, dict):
                        raise Fault(400, "Recipe alternatives must be objects")
                    other = bound_recipe(self, alternative.get("name"), request=request)
                    if request.get("kind") == "swarm":
                        authorize_recipe(self.state, request, alternative.get("name"), other)
                    alternative["recipe_hash"] = recipe_digest(other)
        return request

    def _execute(self, run, control):
        try:
            with self.cv:
                if (self.active.get(run) is not control or not control.get("admitted", True)
                        or control["cancel"].is_set()):
                    return
            info = self.state.status(run, full=True)
            request = info["request"]
            for n in range(info["step"], len(request["steps"])):
                with self.cv:
                    if (
                        control["cancel"].is_set()
                        or self.state.status(run)["state"] != "running"
                    ):
                        return
                    if request.get("kind") == "swarm":
                        reason = child_stop_reason(
                            self.state, request.get("swarm_id"), request.get("task_id"),
                            request.get("swarm_job_kind"),
                        )
                        if reason:
                            with self.state.transaction() as db:
                                db.execute(
                                    "UPDATE runs SET state='stopped',reason=?,updated=? WHERE id=? AND state='running'",
                                    (reason, time.time(), run),
                                )
                                self.state.record(run, -1, "parent_stop", {"reason": reason})
                            return
                    control["emitted"] = False
                    control["phase"] = "admission"
                    self.permitted(info["model"], queued=True)
                step = self.recovery.selected_step(run, n, request["steps"][n])
                if step["type"] == "recipe":
                    result = self._run_recipe(run, n, step, control)
                else:
                    payload = {**step["payload"], "model": info["model"]}
                    if step.get("include_previous_results"):
                        prior = self.state.status(run, full=True)["completed_steps"]
                        payload["messages"] = [
                            *payload["messages"],
                            {
                                "role": "user",
                                "content": "Prior steps in this task returned the following data:\n"
                                + json.dumps(prior, ensure_ascii=False),
                            },
                        ]
                    retrieval = None
                    if "rag_selection" in step:
                        payload, retrieval = rag.augment(self.state.directory, payload, step["rag_selection"])
                    elif request.get("kind") == "swarm":
                        retrieval = rag.validate_swarm_dispatch(self.state, request, payload)
                    with self.cv:
                        control["phase"] = "benchmark_validation" if request.get("kind") == "benchmark" else "inference"
                    benchmark_before = None
                    if request.get("kind") == "benchmark":
                        from benchmarks import validate_dispatch
                        benchmark_before = validate_dispatch(self.engines, request)
                    with self.cv:
                        control["phase"] = "inference"
                    stream = payload.get("stream", False)
                    started = time.monotonic()
                    attempt = self.state.begin_generation(run, n)
                    with self.engines.generate(
                        info["model"],
                        payload,
                        stream=stream,
                        cancel_event=control["cancel"],
                    ) as reply:
                        result = (
                            self._stream(
                                run, attempt, payload, reply, control["cancel"], started
                            )
                            if stream
                            else json.load(reply)
                        )
                    result["elapsed_s"] = time.monotonic() - started
                    result["dulche_attempt"] = attempt
                    if benchmark_before is not None:
                        # Evidence is bound on both sides of actual generation;
                        # an admission-time profile is insufficient if the model,
                        # adapter or runtime changed while a ticket was queued.
                        with self.cv:
                            control["phase"] = "benchmark_validation"
                        result["benchmark_observation"] = {
                            "before": benchmark_before,
                            "after": validate_dispatch(self.engines, request),
                        }
                    if retrieval is not None:
                        result["dulche_retrieval"] = retrieval
                    if not result.get("choices"):
                        raise Fault(502, "Engine returned no completion")
                with self.cv, self.state.transaction() as db:
                    # Commit the receipt even if a stop raced the final return of an external action.
                    if step["type"] == "generate" and control["cancel"].is_set():
                        return
                    db.execute(
                        "INSERT INTO steps VALUES(?,?,?)", (run, n, json.dumps(result))
                    )
                    db.execute("DELETE FROM run_recovery WHERE run=?", (run,))
                    # A successful external step that raced a stop is no longer uncertain.
                    park = control.get("park_as", "stopped")
                    reason = control.get("park_reason", "Emergency stop")
                    db.execute(
                        """UPDATE runs SET step=?, reason=CASE WHEN state='review' THEN ? WHEN state='checkpointed' THEN reason ELSE NULL END,
                        state=CASE WHEN state='review' THEN ? ELSE state END,updated=? WHERE id=?""",
                        (n + 1, reason, park, time.time(), run),
                    )
                    if step["type"] == "generate":
                        self.state.set(
                            "generation-proof:" + info["model"],
                            {
                                "at": time.time(),
                                "run": run,
                                "profile": self.state.get(
                                    "model:" + info["model"], {}
                                ).get("profile", "current"),
                            },
                        )
                    if n + 1 == len(request["steps"]) and step["type"] == "recipe":
                        db.execute(
                            "UPDATE runs SET state='completed',reason=NULL WHERE id=? AND state='checkpointed' AND reason='Model suspended'",
                            (run,),
                        )
                    self.state.record(run, n, "step_complete", {"step": n})
                    self.cv.notify_all()
            with self.cv:
                self.state.db.execute(
                    "UPDATE runs SET state='completed',updated=? WHERE id=? AND state='running'",
                    (time.time(), run),
                )
        except Exception as exc:
            recovery = False
            # Generation is replayable only before any streamed chunk escaped. Tool/recipe
            # steps retain their existing uncertain-action review and are never replayed here.
            recover = getattr(self, "recover", None)
            if (recover is not None and control.get("phase") == "inference"
                    and request.get("kind") != "benchmark"
                    and not control["cancel"].is_set()):
                try:
                    recovery = bool(recover(control["model"], exc))
                except Exception:
                    pass  # Original generation error remains the saved cause.
            with self.cv:
                durable_retry = (
                    not self.closing and not control["cancel"].is_set()
                    and self.recovery.retry(run, exc, phase=control.get("phase"),
                                            emitted=control.get("emitted", False), engine_recovering=recovery)
                )
                prior_retries = self.state.get("run-recovery:" + run, 0)
                # Preserve the existing two-attempt chat recovery contract. New
                # autonomous requests own their explicit, persisted retry budget.
                has_policy = "recovery" in self.state.status(run, full=True)["request"]
                retry = (not durable_retry and not has_policy and recovery and not control.get("emitted")
                         and prior_retries < 2 and not self.closing
                         and not control["cancel"].is_set()
                         and self.state.status(run)["state"] == "running")
                if durable_retry:
                    pass
                elif retry:
                    self.state.set("run-recovery:" + run, prior_retries + 1)
                    self.state.db.execute(
                        "UPDATE runs SET state='queued',reason='Recovering inference',updated=? WHERE id=?",
                        (time.time(), run),
                    )
                    self.state.record(run, -1, "recovery_pending", {"attempt": prior_retries + 1, "message": str(exc)[:1500]})
                else:
                    if isinstance(exc, RecipeFailure) and exc.replay_safe:
                        self.state.db.execute(
                            "UPDATE runs SET reason='Replay-safe action failed' WHERE id=? AND state='running'",
                            (run,),
                        )
                    self.state.db.execute(
                        """UPDATE runs SET state=CASE WHEN reason='recipe dispatched' THEN 'review'
                        ELSE 'failed' END,reason=?,updated=? WHERE id=? AND state='running'""",
                        (str(exc)[:1500], time.time(), run),
                    )
                    self.state.record(run, -1, "error", {"message": str(exc)[:1500], "model_recovering": recovery})
        finally:
            with self.cv:
                owned = self.active.get(run) is control
                if owned:
                    self.active.pop(run)
                control["finished"].set()
                if (
                    owned and control.get("resume_after_checkpoint")
                    and not self.closing
                    and self.state.status(run)["reason"] == "Model suspended"
                ):
                    try:
                        self.resume(run, auto=True)
                    except Fault:
                        pass
                self.cv.notify_all()

    def request_stop(self, run):
        """Stop one run and retain its original execution's settlement source."""
        if not isinstance(run, str) or not run:
            raise Fault(400, "A run identity is required")
        with self.cv:
            control = self.active.get(run)
            self.stop(run=run)
            return RunStopReceipt(
                self, run, control["finished"] if control is not None else None
            )

    def stop(self, run=None, model=None, emergency=True):
        with self.cv, self.state.transaction() as db:
            if run and not db.execute("SELECT 1 FROM runs WHERE id=?", (run,)).fetchone():
                raise Fault(404, "Unknown run")
            if emergency and not run and not model:
                self.state.set("stop_all", True)
                # A supervisor may be between child runs when Stop is pressed.
                # Clearing the global admission latch must not erase that stop.
                self.state.set("stop_generation", int(self.state.get("stop_generation", 0)) + 1)
            sql = "SELECT id,state,reason,request FROM runs WHERE state IN ('queued','running','checkpointed','failed')"
            params = []
            if run:
                sql += " AND id=?"
                params.append(run)
            if model:
                sql += " AND model=?"
                params.append(model)
            affected = []
            for row in db.execute(sql, params).fetchall():
                if emergency and not run:
                    # Only a positively identified chat has the existing
                    # emergency-stop exemption. Invalid authority cannot
                    # prevent the owner stopping this or other agent runs.
                    try:
                        kind = retained_request(row["request"]).get("kind")
                    except Fault:
                        kind = None
                    if kind == "chat":
                        continue
                if not emergency and row["state"] in ("checkpointed", "failed"):
                    continue
                rid = row["id"]
                control = self.active.get(rid)
                if control:
                    control["park_as"] = "stopped" if emergency else "checkpointed"
                    if not (model and not emergency and control.get("phase") == "tool"):
                        control["cancel"].set()
                status = "stopped" if emergency else "checkpointed"
                if row["reason"] == "recipe dispatched" and not (
                    model
                    and not emergency
                    and control
                    and control.get("phase") == "tool"
                ):
                    status = "review"
                detail = (
                    "Emergency stop"
                    if emergency
                    else ("Model suspended" if model else
                          "Service shutdown queued checkpoint" if row["state"] == "queued" else
                          "Service shutdown checkpoint")
                )
                if control:
                    control["park_reason"] = detail
                db.execute(
                    "UPDATE runs SET state=?,reason=?,updated=? WHERE id=?",
                    (status, detail, time.time(), rid),
                )
                self.state.record(rid, -1, status, {"reason": detail})
                affected.append(rid)
            self.cv.notify_all()
        return affected

    def resume(self, run, *, auto=False):
        with self.cv:
            info = self.state.status(run)
            if run in self.active or self.state.get("stop_all", False):
                raise Fault(409, "A stop is still active")
            if auto and info["state"] != "checkpointed":
                return
            if info["state"] not in {"checkpointed", "stopped", "failed"}:
                raise Fault(409, "This run cannot be resumed without review")
            if auto:
                # Model restoration is not permission to restart a held Swarm.
                # Check the durable parent and exact linked child under the
                # same state lock as the queue transition.
                request = json.loads(self.state.db.execute(
                    "SELECT request FROM runs WHERE id=?", (run,)
                ).fetchone()[0])
                if request.get("kind") == "swarm":
                    sid, tid = request.get("swarm_id"), request.get("task_id")
                    kind = request.get("swarm_job_kind")
                    try:
                        if child_stop_reason(self.state, sid, tid, kind):
                            raise Fault(409, "Swarm child no longer owns automatic resume")
                        row = self.state.db.execute(
                            "SELECT doc FROM swarms WHERE id=?", (sid,)
                        ).fetchone()
                        doc = json.loads(row[0]) if row else {}
                        linked = any(
                            h.get("run") == run and h.get("handled") is False
                            and h.get("worker") == tid and h.get("model") == info["model"]
                            and (kind is None or h.get("kind") == kind)
                            for h in doc.get("jobs", {}).values()
                        )
                        if doc.get("state") != "running" or not linked:
                            raise Fault(409, "Swarm parent or child is not eligible for automatic resume")
                    except (ValueError, TypeError, KeyError, AttributeError):
                        raise Fault(409, "Swarm resume authority is invalid") from None
            self.admit(info["model"])
            self.state.db.execute("DELETE FROM run_recovery WHERE run=?", (run,))
            self.state.db.execute(
                "UPDATE runs SET state='queued',reason=NULL,updated=? WHERE id=?",
                (time.time(), run),
            )
            self.state.record(run, -1, "resume", {"from_step": info["step"]})
            self.cv.notify_all()

    def recover_model(self, model):
        with self.cv:
            rows = self.state.db.execute(
                "SELECT id FROM runs WHERE model=? AND state='checkpointed' AND reason='Model suspended'",
                (model,),
            ).fetchall()
            for row in rows:
                if row["id"] in self.active:
                    self.active[row["id"]]["resume_after_checkpoint"] = True
                    continue
                try:
                    self.resume(row["id"], auto=True)
                except Fault:
                    pass

    def resolve(self, run, decision, note):
        if (
            decision not in ("completed", "retry")
            or not isinstance(note, str)
            or not note.strip()
        ):
            raise Fault(400, "Review requires an outcome and an operator note")
        with self.cv, self.state.transaction() as db:
            info = self.state.status(run, full=True)
            if run in self.active or info["state"] != "review":
                raise Fault(409, "There is no settled, uncertain action to review")
            n = info["step"]
            if decision == "completed" and n < len(info["request"]["steps"]):
                db.execute(
                    "INSERT INTO steps VALUES(?,?,?)",
                    (run, n, json.dumps({"operator_receipt": note})),
                )
                n += 1
            db.execute(
                "UPDATE runs SET state='stopped',reason='Action reviewed',step=?,updated=? WHERE id=?",
                (n, time.time(), run),
            )
            self.state.record(run, n, "reviewed", {"decision": decision, "note": note})
        return self.state.status(run)

    def shutdown(self):
        with self.cv:
            self.closing = True
            live = list(self.active.values())
            self.stop(emergency=False)
            self.cv.notify_all()
        self.thread.join(timeout=2)
        deadline = time.monotonic() + 8
        for control in live:
            control["finished"].wait(max(0, deadline - time.monotonic()))
