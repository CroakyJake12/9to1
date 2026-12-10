"""CPU-safe isolated tests for the durable Implementation Procedure supervisor.

The model engine here is a *simulated* stand-in, labelled as such: it never
contacts a model, GPU or network. Everything else is real -- the canonical
``jobs.Scheduler`` (threads, SQLite state, admission, cancellation, recipe
subprocess execution and storage floors) and the ``procedure`` supervisor's
own durable graph/evidence/revision state in a temporary State directory.
Run with ``CUDA_VISIBLE_DEVICES=-1``.
"""

import contextlib
import io
import json
import sys
import tempfile
import threading
import time
import unittest
from pathlib import Path

from jobs import Scheduler
from procedure import Procedure
from state import Fault, State


class SimulatedEngines:
    """Simulated model engine (no inference). Scriptable per node/worker."""

    def __init__(self):
        self.calls = []  # (model, node, worker, iteration)
        self.lock = threading.Lock()
        self.active = 0
        self.max_active = 0
        self.gate = threading.Event()
        self.gate.set()
        self.hold_nodes = set()
        self.script = {}  # (node, worker) -> fn(spec, model) -> str | dict (raises Fault to fail)

    def count(self, node, worker=None):
        with self.lock:
            return sum(
                1 for _m, n, w, _i in self.calls
                if n == node and (worker is None or w == worker)
            )

    @contextlib.contextmanager
    def generate(self, model, payload, *, stream, cancel_event):
        spec = json.loads(payload["messages"][1]["content"])
        node, worker, iteration = spec["node"], spec.get("worker"), spec.get("iteration", 1)
        with self.lock:
            self.calls.append((model, node, worker, iteration))
            self.active += 1
            self.max_active = max(self.max_active, self.active)
        try:
            if node in self.hold_nodes:
                deadline = time.monotonic() + 10
                while not self.gate.is_set() and time.monotonic() < deadline:
                    if cancel_event.wait(0.02):
                        raise Fault(409, "Cancelled")
            fn = self.script.get((node, worker)) or self.script.get((node, None))
            if fn is not None:
                answer = fn(spec, model)
            elif spec.get("kind") == "review":
                answer = {"verdict": "pass", "notes": "ok"}
            else:
                answer = f"output:{node}:{worker}:i{iteration}"
            time.sleep(0.03)
            body = answer if isinstance(answer, str) else json.dumps(answer)
        finally:
            with self.lock:
                self.active -= 1
        events = [
            {"choices": [{"delta": {"content": body}}]},
            {"choices": [{"delta": {}, "finish_reason": "stop"}], "usage": {"completion_tokens": 7}},
        ]
        yield io.BytesIO(
            ("".join("data: " + json.dumps(e) + "\n\n" for e in events) + "data: [DONE]\n\n").encode()
        )


class Fixture:
    def __init__(self, root):
        self.state = State(root)
        self.lock = self.state.lock
        self.phase = "ready"
        self.engines = SimulatedEngines()
        self.models = {
            mid: {
                "id": mid,
                "engine": "simulated",
                "context": 32768,
                "state": "loaded",
                "manual_suspended": False,
                "pressure_suspended": False,
            }
            for mid in ("coord", "work", "work2", "review", "alt", "third")
        }
        self.profiles_map = {
            "coord": {"coord:current": {"model": "coord", "profile": "current"}},
            "work": {"work:current": {"model": "work", "profile": "current"}},
            "work2": {"work2:current": {"model": "work2", "profile": "current"}},
            "review": {"review:current": {"model": "review", "profile": "current"}},
            "alt": {"alt:current": {"model": "alt", "profile": "current"}},
            "third": {"third:current": {"model": "third", "profile": "current"}},
        }
        writer = root / "write_report.py"
        writer.write_text(
            "import json,pathlib,sys\n"
            "text=sys.stdin.read()\n"
            "pathlib.Path(sys.argv[1]).write_text(text)\n"
            "print(json.dumps({'written': len(text)}))\n"
        )
        recipes = self.state.directory / "approved-recipes.json"
        recipes.write_text(json.dumps({
            "write-report": {
                "cwd": str(root),
                "argv": [sys.executable, str(writer), str(root / "report.txt")],
            }
        }))
        recipes.chmod(0o600)
        self.jobs = Scheduler(self.state, self.engines, self.permit, lambda m: 4)

    def model(self, mid):
        if mid not in self.models:
            raise Fault(404, "Unknown model")
        return dict(self.models[mid])

    def profiles(self, mid):
        if mid not in self.models:
            raise Fault(404, "Unknown model")
        return [{"id": "current", "settings": {}}]

    def permit(self, mid, queued=False):
        failures = getattr(self, "vram_failures", {})
        if failures.get(mid, 0) > 0:
            failures[mid] -= 1
            raise Fault(507, "CUDA out of memory: insufficient VRAM to load model")
        row = self.model(mid)
        if row["state"] != "loaded" or row["manual_suspended"]:
            raise Fault(409, "Not available")


PROFILES = {
    "coord:current": {"model": "coord", "profile": "current", "role": "Coordinator"},
    "work:current": {"model": "work", "profile": "current", "role": "Worker"},
    "work2:current": {"model": "work2", "profile": "current", "role": "Worker"},
    "review:current": {"model": "review", "profile": "current", "role": "Review"},
    "alt:current": {"model": "alt", "profile": "current", "role": "Worker"},
    "third:current": {"model": "third", "profile": "current", "role": "Worker"},
}


class ProcedureTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        self.ctx = Fixture(self.root)
        self.p = Procedure(self.ctx, background=False)

    def tearDown(self):
        self.p.close()
        self.ctx.jobs.shutdown()
        self.ctx.state.db.close()
        self.tmp.cleanup()

    def body(self, nodes, **overrides):
        body = {
            "objective": "Produce and verify a report",
            "working_directory": str(self.root),
            "profiles": PROFILES,
            "graph": {"nodes": nodes},
        }
        body.update(overrides)
        return body

    def create(self, body, key="proc-key"):
        return self.p.create(body, key)

    def status(self, pid):
        return self.p.handle("GET", ["procedures", pid])[1]

    def until(self, pid, condition, timeout=15):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            self.p.tick()
            value = self.status(pid)
            if condition(value):
                return value
            time.sleep(0.01)
        self.fail(str(self.status(pid))[:3000])

    # -- validation ---------------------------------------------------------

    def test_admission_rejects_cycle_unknown_dep_and_unbounded_loop(self):
        cyclic = self.body([
            {"id": "a", "kind": "execute", "unit_profile": None, "profile_key": "work:current",
             "instruction": "A", "acceptance": "done", "depends_on": ["b"]},
            {"id": "b", "kind": "execute", "profile_key": "work:current",
             "instruction": "B", "acceptance": "done", "depends_on": ["a"]},
        ])
        with self.assertRaises(Fault):
            self.create(cyclic, "k-cycle")
        unknown = self.body([
            {"id": "a", "kind": "execute", "profile_key": "work:current",
             "instruction": "A", "acceptance": "done", "depends_on": ["ghost"]},
        ])
        with self.assertRaises(Fault):
            self.create(unknown, "k-unknown")
        unbounded = self.body([
            {"id": "w", "kind": "execute", "profile_key": "work:current",
             "instruction": "W", "acceptance": "done"},
            {"id": "loop", "kind": "repeat", "body": ["w"],
             "exit_condition": {"source_node": "w", "completed": True}},
        ])
        with self.assertRaises(Fault):  # no max_iterations/max_no_progress policy
            self.create(unbounded, "k-unbounded")
        unbound = self.body([
            {"id": "a", "kind": "execute", "profile_key": "work:current",
             "instruction": "A", "acceptance": "done"},
            {"id": "b", "kind": "execute", "role": "Reviewer",
             "instruction": "B", "acceptance": "done"},
        ])
        with self.assertRaises(Fault):  # role without a binding
            self.create(unbound, "k-role")

    # -- real isolated workflow ----------------------------------------------

    def test_parallel_swarm_join_checkpoint_and_handoff_completes(self):
        doc = self.create(self.body([
            {"id": "plan", "kind": "execute", "profile_key": "coord:current",
             "instruction": "Plan the report", "acceptance": "plan exists"},
            {"id": "swarm", "kind": "swarm", "depends_on": ["plan"],
             "workers": [
                 {"sub_id": "w1", "profile_key": "work:current",
                  "instruction": "Draft section one", "acceptance": "section one done",
                  "inputs_from": ["plan"]},
                 {"sub_id": "w2", "profile_key": "work2:current",
                  "instruction": "Draft section two", "acceptance": "section two done",
                  "inputs_from": ["plan"]},
             ]},
            {"id": "gate", "kind": "checkpoint", "depends_on": ["swarm"],
             "completion_condition": {"all_of": ["swarm"]}},
            {"id": "final", "kind": "execute", "profile_key": "coord:current",
             "depends_on": ["gate"], "instruction": "Assemble final", "acceptance": "final exists",
             "inputs_from": ["swarm"]},
        ]))
        pid = doc["id"]
        result = self.until(pid, lambda v: v["state"] == "completed")
        self.assertEqual("completed", result["state"])
        # Both swarm workers were genuinely in flight together on the Scheduler.
        self.assertGreaterEqual(self.ctx.engines.max_active, 2)
        for node in ("plan", "swarm", "gate", "final"):
            self.assertEqual("completed", result["nodes"][node]["state"], node)
        evidence = result["evidence"]
        self.assertTrue(any(e["node"] == "swarm" and e["worker"] == "w1" for e in evidence))
        self.assertTrue(any(e["node"] == "swarm" and e["worker"] == "w2" for e in evidence))

    def test_recipe_step_produces_real_file_evidence(self):
        def write(spec, model):
            return "REPORT-CONTENT-42"

        self.ctx.engines.script[("make", None)] = write
        doc = self.create(self.body([
            {"id": "make", "kind": "execute", "profile_key": "work:current",
             "instruction": "Write the report content", "acceptance": "report file exists",
             "recipes": ["write-report"]},
        ]))
        pid = doc["id"]
        result = self.until(pid, lambda v: v["state"] == "completed")
        report = self.root / "report.txt"
        self.assertTrue(report.exists(), "recipe subprocess must really write the file")
        self.assertEqual("REPORT-CONTENT-42", report.read_text())
        doc_db = self.p._get(pid)
        evidence = doc_db["execution"]["make"]["iterations"]["1"]["evidence"]
        self.assertEqual("write-report", evidence["recipe_receipts"][0]["recipe"])
        self.assertEqual(0, evidence["recipe_receipts"][0]["exit_code"])

    # -- repeat / review / bounded progress ------------------------------------

    def _loop_body(self, extra=None):
        body = self.body([
            {"id": "work", "kind": "execute", "profile_key": "work:current",
             "instruction": "Draft the change", "acceptance": "draft exists"},
            {"id": "review", "kind": "review", "profile_key": "review:current",
             "depends_on": ["work"], "instruction": "Review the draft", "acceptance": "verdict pass",
             "inputs_from": ["work"]},
            {"id": "loop", "kind": "repeat", "body": ["work", "review"],
             "exit_condition": {"source_node": "review", "field": "verdict", "equals": "pass"},
             "max_iterations": 5, "max_no_progress_iterations": 3},
            {"id": "after", "kind": "execute", "profile_key": "coord:current",
             "depends_on": ["loop"], "instruction": "Ship it", "acceptance": "shipped"},
        ])
        if extra:
            body.update(extra)
        return body

    def test_repeat_until_review_passes_retains_iteration_evidence(self):
        self.ctx.engines.script[("review", None)] = (
            lambda spec, model: {"verdict": "pass" if spec["iteration"] >= 2 else "fail",
                                 "notes": f"iteration {spec['iteration']}"}
        )
        pid = self.create(self._loop_body())["id"]
        result = self.until(pid, lambda v: v["state"] == "completed")
        self.assertEqual(2, self.ctx.engines.count("work"))
        self.assertEqual(2, self.ctx.engines.count("review"))
        self.assertEqual("completed", result["nodes"]["after"]["state"])
        doc = self.p._get(pid)
        work_state = doc["execution"]["work"]
        self.assertIn("1", work_state["iterations"])
        self.assertIn("2", work_state["iterations"])
        self.assertNotEqual(
            work_state["iterations"]["1"]["evidence"]["output_sha256"],
            work_state["iterations"]["2"]["evidence"]["output_sha256"],
        )

    def test_bounded_no_progress_and_max_iterations_block_without_success(self):
        self.ctx.engines.script[("work", None)] = lambda spec, model: "same-output"
        self.ctx.engines.script[("review", None)] = lambda spec, model: {"verdict": "fail"}
        pid = self.create(self._loop_body(), "k-noprogress")["id"]
        result = self.until(pid, lambda v: v["state"] == "blocked")
        self.assertEqual("blocked", result["nodes"]["loop"]["state"])
        self.assertIn("no-progress", result["nodes"]["loop"]["reason"])
        # Downstream is blocked, never reported complete.
        self.assertEqual("blocked", result["nodes"]["after"]["state"])
        self.assertEqual(0, self.ctx.engines.count("after"))

        # Changing output each iteration exhausts max_iterations instead.
        self.ctx.engines.script[("work", None)] = (
            lambda spec, model: f"output-i{spec['iteration']}"
        )
        body = self._loop_body()
        body["graph"]["nodes"][2]["max_iterations"] = 2
        body["graph"]["nodes"][2]["max_no_progress_iterations"] = 10
        pid2 = self.create(body, "k-maxiter")["id"]
        result2 = self.until(pid2, lambda v: v["state"] == "blocked")
        self.assertIn("max_iterations", result2["nodes"]["loop"]["reason"])

    # -- cancellation / interruption / restart ----------------------------------

    def test_stop_then_resume_completes_without_replaying_completed_node(self):
        self.ctx.engines.hold_nodes.add("second")
        self.ctx.engines.gate.clear()
        pid = self.create(self.body([
            {"id": "first", "kind": "execute", "profile_key": "work:current",
             "instruction": "First", "acceptance": "first done"},
            {"id": "second", "kind": "execute", "profile_key": "coord:current",
             "depends_on": ["first"], "instruction": "Second", "acceptance": "second done"},
        ]))["id"]
        self.until(pid, lambda v: v["nodes"]["first"]["state"] == "completed"
                   and v["nodes"]["second"].get("active_run"))
        self.p.handle("POST", ["procedures", pid, "stop"], {})
        stopped = self.status(pid)
        self.assertEqual("stopped", stopped["state"])
        self.assertEqual("completed", stopped["nodes"]["first"]["state"])
        self.assertNotEqual("completed", stopped["nodes"]["second"]["state"])
        self.ctx.engines.gate.set()
        self.ctx.engines.hold_nodes.clear()
        self.p.handle("POST", ["procedures", pid, "resume"], {})
        result = self.until(pid, lambda v: v["state"] == "completed")
        self.assertEqual("completed", result["state"])
        self.assertEqual(1, self.ctx.engines.count("first"), "completed node must not replay")
        self.assertGreaterEqual(self.ctx.engines.count("second"), 1)

    def test_restart_reconciles_saved_intent_without_duplicate_run(self):
        pid = self.create(self.body([
            {"id": "only", "kind": "execute", "profile_key": "work:current",
             "instruction": "Only", "acceptance": "done"},
        ]), "k-restart")["id"]
        self.p.tick()  # admits the run through the Scheduler
        self.until(pid, lambda v: v["state"] == "completed")
        original_run = self.status(pid)["nodes"]["only"]["evidence_run"]
        self.assertTrue(original_run)
        calls_before = self.ctx.engines.count("only")
        # Simulate a crash after Scheduler admission but before the run id was
        # linked back: a fresh supervisor must reconcile by idempotency key.
        with self.ctx.lock:
            doc = self.p._get(pid)
            attempt = doc["execution"]["only"]["iterations"]["1"]["attempts"][0]
            attempt["run"] = None
            attempt["outcome"] = None
            doc["execution"]["only"]["state"] = "running"
            doc["execution"]["only"]["iterations"]["1"]["state"] = "running"
            doc["state"] = "running"
            self.p._save(doc)
        self.p.close()
        self.p = Procedure(self.ctx, background=False)
        result = self.until(pid, lambda v: v["state"] == "completed")
        self.assertEqual(original_run, result["nodes"]["only"]["evidence_run"])
        self.assertEqual(calls_before, self.ctx.engines.count("only"),
                         "reconciliation must not dispatch a second model call")

    # -- fallback substitution / failback / refill --------------------------------

    def test_fallback_substitution_then_failback_in_loop(self):
        self.ctx.models["work"]["manual_suspended"] = True
        self.ctx.engines.script[("review", None)] = (
            lambda spec, model: {"verdict": "pass" if spec["iteration"] >= 2 else "fail"}
        )

        def work_output(spec, model):
            if spec["iteration"] == 1:
                # The authored model recovers while iteration 1 runs on the
                # fallback; iteration 2 must probe and fail back to it.
                self.ctx.models["work"]["manual_suspended"] = False
            return f"draft-i{spec['iteration']}"

        self.ctx.engines.script[("work", None)] = work_output
        body = self._loop_body({
            "fallback_groups": {
                "workers": {"primary": "work:current", "fallbacks": ["alt:current"]},
            },
        })
        body["graph"]["nodes"][0]["fallback_group"] = "workers"
        pid = self.create(body, "k-failback")["id"]
        result = self.until(pid, lambda v: v["state"] == "completed")
        # Iteration 1 ran on the fallback model; iteration 2 failed back.
        models = [m for (m, n, _w, _i) in self.ctx.engines.calls if n == "work"]
        self.assertEqual(["alt", "work"], models)
        binding = result["bindings"]["node:work"]
        self.assertEqual("work:current", binding["authored"])
        self.assertEqual("work:current", binding["effective"])
        events = [h["event"] for h in binding["history"]]
        self.assertIn("substitution", events)
        self.assertIn("failback", events)
        # The authored graph is untouched by runtime substitution.
        graph_work = next(n for n in result["graph"]["nodes"] if n["id"] == "work")
        self.assertEqual("work:current", graph_work["unit"]["profile_key"])

    def test_takeover_disabled_member_skipped_and_exhausted_group_unresolved(self):
        self.ctx.models["work"]["manual_suspended"] = True
        body = self.body([
            {"id": "only", "kind": "execute", "profile_key": "work:current",
             "fallback_group": "g", "instruction": "Only", "acceptance": "done"},
        ], fallback_groups={
            "g": {"primary": "work:current", "fallbacks": ["alt:current", "third:current"],
                  "take_over": {"alt:current": False}},
        })
        pid = self.create(body, "k-takeover")["id"]
        result = self.until(pid, lambda v: v["state"] == "completed")
        models = [m for (m, n, _w, _i) in self.ctx.engines.calls if n == "only"]
        self.assertEqual(["third"], models, "takeover-disabled fallback must be skipped")

        self.ctx.models["third"]["manual_suspended"] = True
        pid2 = self.create(self.body([
            {"id": "only", "kind": "execute", "fallback_group": "g2",
             "instruction": "Only", "acceptance": "done"},
        ], fallback_groups={
            "g2": {"primary": "work:current", "fallbacks": ["third:current"]},
        }), "k-exhausted")["id"]
        result2 = self.until(pid2, lambda v: v["state"] == "blocked")
        self.assertIn("Unresolved binding", result2["nodes"]["only"]["reason"])
        self.assertIn("g2", result2["nodes"]["only"]["reason"])

    def test_worker_refill_after_failure_keeps_assignment_identity(self):
        def flaky(spec, model):
            if model == "work":
                raise Fault(503, "simulated transient failure")
            return "recovered-by-refill"

        self.ctx.engines.script[("task", None)] = flaky
        pid = self.create(self.body([
            {"id": "task", "kind": "execute", "profile_key": "work:current",
             "instruction": "Task", "acceptance": "done", "max_attempts": 2,
             "refill_profiles": ["work2:current"]},
        ]), "k-refill")["id"]
        result = self.until(pid, lambda v: v["state"] == "completed")
        doc = self.p._get(pid)
        attempts = doc["execution"]["task"]["iterations"]["1"]["attempts"]
        self.assertEqual(2, len(attempts))
        self.assertEqual("work:current", attempts[0]["profile_key"])
        self.assertEqual("work2:current", attempts[1]["profile_key"])
        self.assertEqual("failed", attempts[0]["outcome"])
        self.assertEqual("completed", attempts[1]["outcome"])

    # -- revisions -----------------------------------------------------------------

    def test_revision_keeps_completed_evidence_and_runs_new_future_work(self):
        self.ctx.engines.hold_nodes.add("second")
        self.ctx.engines.gate.clear()
        pid = self.create(self.body([
            {"id": "first", "kind": "execute", "profile_key": "work:current",
             "instruction": "First", "acceptance": "first done"},
            {"id": "second", "kind": "execute", "profile_key": "coord:current",
             "depends_on": ["first"], "instruction": "Second v1", "acceptance": "second done"},
        ]), "k-revision")["id"]
        self.until(pid, lambda v: v["nodes"]["first"]["state"] == "completed"
                   and v["nodes"]["second"].get("active_run"))
        revised_graph = {"nodes": [
            {"id": "first", "kind": "execute", "profile_key": "work:current",
             "instruction": "First REVISED", "acceptance": "changed after completion"},
            {"id": "second", "kind": "execute", "profile_key": "coord:current",
             "depends_on": ["first"], "instruction": "Second v2", "acceptance": "second done"},
            {"id": "third", "kind": "execute", "profile_key": "review:current",
             "depends_on": ["second"], "instruction": "Third", "acceptance": "third done",
             "inputs_from": ["second"]},
        ]}
        revised = self.p.handle("POST", ["procedures", pid, "revise"],
                                {"graph": revised_graph, "note": "Add third step"})[1]
        self.assertEqual(2, revised["revision"])
        self.ctx.engines.gate.set()
        self.ctx.engines.hold_nodes.clear()
        result = self.until(pid, lambda v: v["state"] == "completed")
        self.assertEqual(1, self.ctx.engines.count("first"), "completed node must not replay")
        self.assertEqual(1, self.ctx.engines.count("third"))
        self.assertTrue(any("retained, not replayed" in n for n in result["revision_notes"]))


    def test_nested_repeat_inner_loop_runs_fresh_each_outer_iteration(self):
        inner_calls = {"review": 0}
        outer_calls = {"review": 0}

        def inner_review(spec, model):
            inner_calls["review"] += 1
            # Inner loop needs two passes in every outer pass.
            return {"verdict": "pass" if inner_calls["review"] % 2 == 0 else "fail"}

        def outer_review(spec, model):
            outer_calls["review"] += 1
            return {"verdict": "pass" if outer_calls["review"] >= 2 else "fail"}

        self.ctx.engines.script[("r-in", None)] = inner_review
        self.ctx.engines.script[("r-out", None)] = outer_review
        pid = self.create(self.body([
            {"id": "w", "kind": "execute", "profile_key": "work:current",
             "instruction": "Draft", "acceptance": "draft exists"},
            {"id": "r-in", "kind": "review", "profile_key": "review:current",
             "depends_on": ["w"], "instruction": "Inner review", "acceptance": "pass"},
            {"id": "inner", "kind": "repeat", "body": ["w", "r-in"],
             "exit_condition": {"source_node": "r-in", "field": "verdict", "equals": "pass"},
             "max_iterations": 3, "max_no_progress_iterations": 3},
            {"id": "w-out", "kind": "execute", "profile_key": "coord:current",
             "depends_on": ["inner"], "instruction": "Outer work", "acceptance": "done",
             "inputs_from": ["inner"]},
            {"id": "r-out", "kind": "review", "profile_key": "review:current",
             "depends_on": ["w-out"], "instruction": "Outer review", "acceptance": "pass",
             "inputs_from": ["w-out"]},
            {"id": "outer", "kind": "repeat", "body": ["inner", "w-out", "r-out"],
             "exit_condition": {"source_node": "r-out", "field": "verdict", "equals": "pass"},
             "max_iterations": 3, "max_no_progress_iterations": 3},
            {"id": "after", "kind": "execute", "profile_key": "coord:current",
             "depends_on": ["outer"], "instruction": "Ship", "acceptance": "shipped"},
        ]), "k-nested")["id"]
        result = self.until(pid, lambda v: v["state"] == "completed")
        self.assertEqual("completed", result["state"])
        # Inner loop ran twice per outer pass, outer loop twice:
        self.assertEqual(4, self.ctx.engines.count("w"))
        self.assertEqual(4, self.ctx.engines.count("r-in"))
        self.assertEqual(2, self.ctx.engines.count("w-out"))
        self.assertEqual(2, self.ctx.engines.count("r-out"))
        self.assertEqual("completed", result["nodes"]["after"]["state"])
        doc = self.p._get(pid)
        self.assertEqual({"1.1", "1.2", "2.1", "2.2"},
                         set(doc["execution"]["w"]["iterations"].keys()))
        self.assertEqual({"1", "2"}, set(doc["execution"]["inner"]["iterations"].keys()))

    def test_repeat_nesting_beyond_depth_eight_is_rejected_at_admission(self):
        nodes = [{"id": "w", "kind": "execute", "profile_key": "work:current",
                  "instruction": "W", "acceptance": "done"}]
        inner_id = "w"
        for depth in range(9):
            rid = f"loop{depth}"
            nodes.append({
                "id": rid, "kind": "repeat", "body": [inner_id],
                "exit_condition": {"source_node": inner_id, "completed": True},
                "max_iterations": 2, "max_no_progress_iterations": 2,
            })
            inner_id = rid
        with self.assertRaises(Fault):
            self.create(self.body(nodes), "k-too-deep")


    def test_vram_admission_failure_defers_once_then_succeeds_same_candidate(self):
        self.ctx.vram_failures = {"work": 1}
        pid = self.create(self.body([
            {"id": "only", "kind": "execute", "profile_key": "work:current",
             "instruction": "Only", "acceptance": "done"},
        ]), "k-vram-defer")["id"]
        result = self.until(pid, lambda v: v["state"] == "completed")
        self.assertEqual("completed", result["state"])
        doc = self.p._get(pid)
        attempts = doc["execution"]["only"]["iterations"]["1"]["attempts"]
        self.assertEqual(["vram_deferred", "completed"], [a["outcome"] for a in attempts])
        self.assertTrue(all(a["profile_key"] == "work:current" for a in attempts))
        events = [h["event"] for h in result["bindings"]["node:only"]["history"]]
        self.assertIn("vram_defer", events)
        self.assertNotIn("vram_skip", events)
        defer = next(h for h in result["bindings"]["node:only"]["history"] if h["event"] == "vram_defer")
        self.assertEqual(60, defer["notice_seconds"])
        self.assertTrue(defer["checkpointed"])

    def test_vram_failure_after_defer_exhausted_skips_to_next_fitting_candidate(self):
        # VRAM never frees for the authored model: one defer, then skip.
        self.ctx.vram_failures = {"work": 10}
        self.ctx.models["review"]["swarm_residency"] = {"owner": "other-swarm", "target": "load"}
        pid = self.create(self.body([
            {"id": "only", "kind": "execute", "profile_key": "work:current",
             "fallback_group": "g", "instruction": "Only", "acceptance": "done"},
        ], fallback_groups={
            "g": {"primary": "work:current", "fallbacks": ["alt:current"]},
        }), "k-vram-skip")["id"]
        result = self.until(pid, lambda v: v["state"] == "completed")
        models = [m for (m, n, _w, _i) in self.ctx.engines.calls if n == "only"]
        self.assertEqual(["alt"], models, "authored candidate must be skipped after one defer")
        doc = self.p._get(pid)
        attempts = doc["execution"]["only"]["iterations"]["1"]["attempts"]
        work_attempts = [a for a in attempts if a["profile_key"] == "work:current"]
        self.assertEqual(["vram_deferred", "admission_failed"], [a["outcome"] for a in work_attempts])
        history = result["bindings"]["node:only"]["history"]
        events = [h["event"] for h in history]
        self.assertIn("vram_defer", events)
        self.assertIn("vram_skip", events)
        self.assertIn("substitution", events)
        defer = next(h for h in history if h["event"] == "vram_defer")
        self.assertIn("review", defer["protected_residents"])
        self.assertNotIn("work", defer["protected_residents"])

    def test_non_vram_admission_failure_never_defers(self):
        pulls = {"n": 0}

        def busy(mid, queued=False):
            pulls["n"] += 1
            if pulls["n"] <= 10:
                raise Fault(409, "Model busy")
            return self.ctx.permit(mid, queued=queued)

        original = self.ctx.permit
        self.ctx.permit = busy
        self.ctx.jobs.permitted = busy
        self.ctx.jobs.admit = busy
        try:
            pid = self.create(self.body([
                {"id": "only", "kind": "execute", "profile_key": "work:current",
                 "instruction": "Only", "acceptance": "done", "max_attempts": 2},
            ]), "k-nonvram")["id"]
            result = self.until(pid, lambda v: v["state"] == "blocked")
        finally:
            self.ctx.permit = original
            self.ctx.jobs.permitted = original
            self.ctx.jobs.admit = original
        history = result["bindings"]["node:only"]["history"]
        self.assertFalse(any(h["event"].startswith("vram") for h in history))


    def test_admits_graph_exported_from_collaborative_authoring_shape(self):
        # Mirror of ProcedureAuthoring.ToProcedureGraph output (C#): execute
        # plan->code with review kind, profile keys "model:profile", and
        # inputs_from equal to depends_on (dependency handoff).
        self.ctx.engines.script[("check", None)] = lambda spec, model: {"verdict": "pass"}
        nodes = [
            {"id": "plan", "kind": "execute", "profile_key": "coord:current",
             "instruction": "Plan the change",
             "acceptance": "Complete assignment 't-plan': Plan the change",
             "depends_on": [], "inputs_from": []},
            {"id": "code", "kind": "execute", "profile_key": "work:current",
             "instruction": "Implement it",
             "acceptance": "Complete assignment 't-code': Implement it",
             "depends_on": ["plan"], "inputs_from": ["plan"]},
            {"id": "check", "kind": "review", "profile_key": "review:current",
             "instruction": "Review the implementation",
             "acceptance": "Complete assignment 't-check': Review it",
             "depends_on": ["code"], "inputs_from": ["code"]},
        ]
        pid = self.create(self.body(nodes), "k-authoring-shape")["id"]
        result = self.until(pid, lambda v: v["state"] == "completed")
        self.assertEqual("completed", result["state"])
        self.assertEqual(["plan", "code", "check"],
                         [n for (_m, n, _w, _i) in self.ctx.engines.calls])


if __name__ == "__main__":
    unittest.main()
