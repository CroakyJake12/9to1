"""Real SQLite schedule/admission tests with a mock executor; no GPU or OS actions.

The fixture reuses Scheduler.prepare/create and its owner recipe registry checks,
but never starts its dispatcher. Worker completion is explicit test input, not
proof that a model, recipe, terminal command or hardware workflow executed.
"""

import concurrent.futures
import json
from pathlib import Path
import tempfile
import threading
from types import SimpleNamespace
import unittest
from unittest import mock

import rag
from jobs import Scheduler
from state import Fault, State
from task_schedules import TaskSchedules


class SimulatedCrash(BaseException):
    pass


class Clock:
    value = 1000.0

    def __call__(self):
        return self.value


class Bindings:
    value = "adapter-revision-one"

    def snapshot_request(self, model, payload):
        return {**payload, "adapter_binding_id": self.value}


class MockExecutor:
    """Actual admission SQL, deliberately no dispatch thread or execution API."""

    def __init__(self, state):
        self.state = state
        self.engines = SimpleNamespace(inference_management=None)
        self.cv = threading.Condition(state.lock)
        self.active = {}
        self.closing = False
        self.failure = None
        self.crash = None
        self.calls = 0
        self.barrier = None

    def _recipe(self, name):
        return Scheduler._recipe(self, name)

    def prepare(self, request):
        return Scheduler.prepare(self, request)

    def admit(self, model):
        if model == "busy-model":
            raise Fault(503, "Admission fixture is temporarily unavailable")

    def create(self, request, key):
        self.calls += 1
        if self.barrier:
            self.barrier.wait(timeout=5)
        if self.crash == "before":
            self.crash = None
            raise SimulatedCrash()
        if self.failure:
            failure, self.failure = self.failure, None
            raise failure
        run = Scheduler.create(self, request, key)
        if self.crash == "after":
            self.crash = None
            raise SimulatedCrash()
        if self.crash == "after-error":
            self.crash = None
            raise RuntimeError("admission acknowledgement fixture failed")
        return run


class TaskScheduleTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.clock = Clock()
        self.clock.value = 1000
        self.state = State(self.tmp.name)
        self.states = [self.state]
        self.addCleanup(self._close_states)
        # Queue admission's independent storage guard remains enabled in code.
        # This software test explicitly supplies sufficient mock storage.
        self.disk = mock.patch("jobs.shutil.disk_usage", return_value=SimpleNamespace(free=1024 * 2**30))
        self.disk.start()
        self.addCleanup(self.disk.stop)
        self.registry = Path(self.tmp.name) / "approved-recipes.json"
        self.recipes = {
            "check": {"argv": ["/usr/bin/true"], "cwd": self.tmp.name, "replay_safe": True},
            "alternative": {"argv": ["/usr/bin/true", "--fixture"], "cwd": self.tmp.name, "replay_safe": True},
        }
        self.save_recipes()
        self.jobs = MockExecutor(self.state)
        self.schedules = TaskSchedules(self.jobs, clock=self.clock)
        self.counter = 0

    def _close_states(self):
        for state in self.states:
            state.db.close()

    def save_recipes(self):
        self.registry.write_text(json.dumps(self.recipes))
        self.registry.chmod(0o600)

    def body(self, **changes):
        result = {"title": "Recurring development check", "interval_seconds": 60,
                  "request": {"model": "fixture-model", "objective": "Check admitted work",
                              "steps": [{"type": "recipe", "name": "check"}]}}
        result.update(changes)
        return result

    def create(self, **changes):
        self.counter += 1
        return self.schedules.create(self.body(**changes), f"schedule-{self.counter}")["id"]

    def runs(self):
        return self.state.db.execute("SELECT * FROM runs ORDER BY created,id").fetchall()

    def finish(self, rid, state="completed"):
        with self.state.transaction() as db:
            db.execute("UPDATE runs SET state=?,reason=? WHERE id=?", (state, "Fixture outcome", rid))

    def restart(self):
        state = State(self.tmp.name)
        self.states.append(state)
        jobs = MockExecutor(state)
        return TaskSchedules(jobs, clock=self.clock), jobs

    def retrieval_body(self):
        source = Path(self.tmp.name) / "objective.md"
        source.write_text("Retain the original development objective and verify every implementation.\n")
        rag.index(self.tmp.name, "objective", [source])
        body = self.body()
        body["request"]["steps"].insert(0, {
            "type": "generate", "payload": {
                "messages": [{"role": "user", "content": "Continue the admitted development objective."}],
                "dulche_rag": {"corpus": "objective", "query": "development objective"},
            },
        })
        return body, source

    def test_retrieval_recurrence_retains_pins_and_advances_after_database_restart(self):
        body, _ = self.retrieval_body()
        original = json.loads(json.dumps(body))
        self.jobs.engines.inference_management = Bindings()
        saved = self.schedules.create(body, "retrieval-recurrence")
        self.assertEqual(original, body)
        selected = saved["request"]["steps"][0]["payload"]["dulche_rag"]
        self.assertEqual(rag.load(self.tmp.name, "objective")[0], selected["expected_pin"])
        self.schedules.tick()
        first = self.runs()[0]
        first_request = json.loads(first["request"])
        admitted = first_request["steps"][0]
        result = self.schedules.status(saved["id"])
        self.assertEqual(("waiting", 1, first["id"]), (result["phase"], result["sequence"], result["active_run"]))
        self.assertNotIn("dulche_rag", admitted["payload"])
        self.assertEqual(selected["expected_pin"], admitted["rag_selection"]["pin"])
        self.assertEqual(original["request"]["steps"][0]["payload"]["messages"], admitted["payload"]["messages"])
        self.assertEqual(original["request"]["objective"], first_request["objective"])
        self.assertEqual("adapter-revision-one", admitted["payload"]["adapter_binding_id"])
        self.assertEqual(saved["request"]["steps"][1], first_request["steps"][1])
        self.finish(first["id"])
        restarted, executor = self.restart()
        executor.engines.inference_management = Bindings()
        self.clock.value += 60
        restarted.tick()
        self.assertEqual(2, len(self.runs()))
        result = restarted.status(saved["id"])
        self.assertEqual(("waiting", 2), (result["phase"], result["sequence"]))
        self.assertNotEqual(first["id"], result["active_run"])
        latest = json.loads(self.state.db.execute("SELECT request FROM runs WHERE id=?", (result["active_run"],)).fetchone()[0])
        self.assertEqual(first_request["steps"], latest["steps"])
        self.assertEqual(1, executor.calls)

    def test_retrieval_changes_cannot_repin_schedule_or_block_an_independent_definition(self):
        body, source = self.retrieval_body()
        saved = self.schedules.create(body, "old-retrieval")
        expected = saved["request"]
        source.write_text("A later corpus revision must require an explicitly new schedule.\n")
        rag.index(self.tmp.name, "objective", [source])
        retry = self.schedules.create(body, "old-retrieval")
        self.assertEqual(expected, retry["request"])
        self.schedules.tick()
        result = self.schedules.status(saved["id"])
        self.assertEqual("blocked", result["phase"])
        self.assertIn("corpus changed", result["reason"])
        self.assertEqual([], self.runs())
        newer = self.schedules.create(body, "new-retrieval")
        self.schedules.tick()
        self.assertIsNotNone(self.schedules.status(newer["id"])["active_run"])
        self.assertEqual(1, len(self.runs()))
        self.assertEqual(expected, self.schedules.status(saved["id"])["request"])

    def test_retrieval_lost_admission_ack_reconciles_without_rereading_corpus(self):
        body, _ = self.retrieval_body()
        sid = self.schedules.create(body, "retrieval-crash")["id"]
        self.jobs.crash = "after"
        with self.assertRaises(SimulatedCrash):
            self.schedules.tick()
        original = self.runs()[0]["id"]
        rag.corpus_path(self.tmp.name, "objective").unlink()
        restarted, executor = self.restart()
        restarted.tick()
        result = restarted.status(sid)
        self.assertEqual((1, original), (result["sequence"], result["active_run"]))
        self.assertEqual(0, executor.calls)
        self.assertEqual(1, len(self.runs()))
        self.assertEqual(1, sum(e["kind"] == "enqueued" for e in result["history"]))
        # Reconciliation records an already-admitted run; a future occurrence
        # still needs the frozen corpus to exist and pass ordinary admission.
        self.finish(original)
        self.clock.value += 60
        restarted.tick()
        self.assertEqual("blocked", restarted.status(sid)["phase"])
        self.assertEqual(1, len(self.runs()))
        self.assertEqual(0, executor.calls)

    def test_retrieval_change_after_schedule_validation_is_refused_at_admission(self):
        body, source = self.retrieval_body()
        sid = self.schedules.create(body, "retrieval-race")["id"]
        corpus = rag.corpus_path(self.tmp.name, "objective")
        original = corpus.read_bytes()
        validate = self.schedules._validate_pins

        def replace_after_validation(request):
            validate(request)
            source.write_text("Changed during admission; the admitted objective must not be repointed.\n")
            rag.index(self.tmp.name, "objective", [source])

        with mock.patch.object(self.schedules, "_validate_pins", side_effect=replace_after_validation):
            self.schedules.tick()
        result = self.schedules.status(sid)
        self.assertEqual("blocked", result["phase"])
        self.assertIn("corpus changed", result["reason"])
        self.assertEqual([], self.runs())
        key = self.state.db.execute("SELECT key FROM task_schedule_slots").fetchone()[0]
        corpus.write_bytes(original)
        self.schedules.check_now(sid)
        self.assertEqual(key, self.runs()[0]["key"])
        self.assertEqual(1, self.schedules.status(sid)["sequence"])

    def test_retrieval_reconciliation_rejects_another_selection_under_our_key(self):
        body, _ = self.retrieval_body()
        sid = self.schedules.create(body, "retrieval-conflict")["id"]
        self.jobs.crash = "before"
        with self.assertRaises(SimulatedCrash):
            self.schedules.tick()
        slot = self.state.db.execute("SELECT key,request FROM task_schedule_slots").fetchone()
        wrong = json.loads(slot["request"])
        wrong["steps"][0]["payload"]["dulche_rag"]["query"] = "different source selection"
        self.jobs.create(wrong, slot["key"])
        result = self.schedules.check_now(sid)
        self.assertEqual("blocked", result["phase"])
        self.assertIn("conflicts", result["reason"])
        self.assertEqual(0, result["sequence"])
        self.assertIsNone(result["active_run"])
        self.assertEqual(1, len(self.runs()))

    def test_legacy_unpinned_retrieval_requires_a_new_definition(self):
        body, _ = self.retrieval_body()
        saved = self.schedules.create(body, "legacy-retrieval")
        request = saved["request"]
        del request["steps"][0]["payload"]["dulche_rag"]["expected_pin"]
        # Represent a definition persisted by the older version, which did not
        # capture the corpus when the schedule was authorised.
        self.state.db.execute("UPDATE task_schedules SET request=? WHERE id=?", (json.dumps(request), saved["id"]))
        self.schedules.tick()
        result = self.schedules.status(saved["id"])
        self.assertEqual("blocked", result["phase"])
        self.assertIn("captured corpus pin", result["reason"])
        self.assertEqual([], self.runs())
        self.assertEqual(0, self.jobs.calls)

    def test_legacy_explicit_retrieval_pin_keeps_its_original_default_limits(self):
        body, _ = self.retrieval_body()
        pin = rag.load(self.tmp.name, "objective")[0]
        body["request"]["steps"][0]["payload"]["dulche_rag"]["expected_pin"] = pin
        saved = self.schedules.create(body, "legacy-pinned-retrieval")
        request = saved["request"]
        selected = request["steps"][0]["payload"]["dulche_rag"]
        del selected["max_chars"]
        del selected["top_k"]
        # Older versions retained explicitly supplied pins but did not expand
        # optional limits. Their original defaults do not require repinning.
        self.state.db.execute("UPDATE task_schedules SET request=? WHERE id=?", (json.dumps(request), saved["id"]))
        restarted, executor = self.restart()
        restarted.tick()
        result = restarted.status(saved["id"])
        self.assertEqual(("waiting", 1), (result["phase"], result["sequence"]))
        self.assertEqual(1, executor.calls)
        admitted = json.loads(self.runs()[0]["request"])["steps"][0]["rag_selection"]
        self.assertEqual((pin, 6000, 5), (admitted["pin"], admitted["max_chars"], admitted["top_k"]))

    def test_internal_retrieval_selections_and_external_scope_are_rejected_at_creation(self):
        body, _ = self.retrieval_body()
        body["request"]["steps"][0]["rag_selection"] = {"pin": "0" * 64}
        with self.assertRaises(Fault) as failed:
            self.schedules.create(body, "injected-selection")
        self.assertEqual(400, failed.exception.status)
        del body["request"]["steps"][0]["rag_selection"]
        body["request"]["external_client_id"] = "external-fixture"
        with self.assertRaises(Fault) as failed:
            self.schedules.create(body, "external-selection")
        self.assertEqual(403, failed.exception.status)
        self.assertEqual([], self.schedules.list())
        self.assertEqual([], self.runs())

    def test_snapshot_and_create_idempotency_survive_input_and_registry_changes(self):
        body = self.body()
        saved = self.schedules.create(body, "stable-definition")
        body["request"]["steps"][0]["name"] = "unregistered"
        self.assertEqual(self.schedules.status(saved["id"])["request"]["steps"][0]["name"], "check")
        self.clock.value += 100
        self.recipes["check"]["argv"].append("changed")
        self.save_recipes()
        # A lost creation response does not re-pin an already-created schedule.
        again = self.schedules.create(self.body(), "stable-definition")
        self.assertEqual(again["id"], saved["id"])
        self.assertEqual(again["request_hash"], saved["request_hash"])
        with self.assertRaises(Fault) as failed:
            self.schedules.create(body, "stable-definition")
        self.assertEqual(failed.exception.status, 409)
        self.assertEqual(len(self.schedules.list()), 1)

    def test_due_time_deadline_and_restart_do_not_depend_on_frontend_or_model(self):
        sid = self.create(start_at=1060, deadline=1120)
        self.schedules.check_now(sid)
        self.assertEqual(self.runs(), [])
        self.clock.value = 1060
        self.schedules.tick()
        self.assertEqual(len(self.runs()), 1)
        first = self.runs()[0]
        self.assertEqual(json.loads(first["request"])["not_before"], 1060)
        self.finish(first["id"])
        restarted, executor = self.restart()
        self.clock.value = 1120
        restarted.tick()
        result = restarted.status(sid)
        self.assertEqual(result["phase"], "expired")
        self.assertFalse(result["enabled"])
        self.assertIsNone(result["next_check"])
        self.assertEqual(executor.calls, 0)
        with self.assertRaises(Fault):
            restarted.set_enabled(sid, True)

    def test_admission_is_once_per_slot_and_missed_slots_coalesce(self):
        sid = self.create()
        for _ in range(3):
            self.schedules.check_now(sid)
        self.assertEqual(len(self.runs()), 1)
        first = self.runs()[0]["id"]
        self.clock.value = 1425
        self.schedules.tick()
        self.assertEqual(self.schedules.status(sid)["phase"], "waiting_for_run")
        self.finish(first)
        self.schedules.check_now(sid)
        self.assertEqual(len(self.runs()), 2)
        self.assertEqual(self.schedules.status(sid)["next_due"], 1480)
        last = self.schedules.status(sid)["latest_occurrence"]
        self.assertEqual((last["slot"], last["scheduled_for"]), (1,1420))

    def test_unsettled_terminal_and_uncertain_or_checkpointed_runs_prevent_overlap(self):
        sid = self.create()
        self.schedules.tick()
        rid = self.runs()[0]["id"]
        self.clock.value += 60
        for state in ("running", "review", "checkpointed"):
            self.finish(rid, state)
            self.schedules.check_now(sid)
            self.assertEqual(len(self.runs()), 1)
        self.finish(rid, "failed")
        self.jobs.active[rid] = {}
        self.schedules.check_now(sid)
        self.assertEqual(len(self.runs()), 1)
        self.jobs.active.clear()
        self.schedules.check_now(sid)
        self.assertEqual(len(self.runs()), 2)
        finished = [e for e in self.schedules.status(sid)["history"] if e["kind"] == "run_finished"]
        self.assertEqual(finished[0]["detail"]["state"], "failed")

    def test_stop_all_blocks_admission_and_does_not_destroy_schedule(self):
        sid = self.create()
        self.state.set("stop_all", True)
        self.schedules.tick()
        self.assertEqual(len(self.runs()), 0)
        self.assertEqual(self.schedules.status(sid)["phase"], "blocked")
        self.state.set("stop_all", False)
        self.schedules.check_now(sid)
        self.assertEqual(len(self.runs()), 1)
        self.assertTrue(self.schedules.status(sid)["enabled"])

    def test_disable_retains_history_and_does_not_stop_current_run(self):
        sid = self.create()
        self.schedules.tick()
        rid = self.runs()[0]["id"]
        before = self.schedules.status(sid)["history"]
        self.schedules.set_enabled(sid, False)
        self.clock.value += 180
        self.schedules.tick()
        self.schedules.check_now(sid)
        self.assertEqual(self.state.status(rid)["state"], "queued")
        self.assertEqual(len(self.runs()), 1)
        after = self.schedules.status(sid)["history"]
        self.assertTrue({r["seq"] for r in before}.issubset({r["seq"] for r in after}))
        self.finish(rid, "stopped")
        self.schedules.set_enabled(sid, True)
        self.schedules.check_now(sid)
        self.assertEqual(len(self.runs()), 2)

    def test_recipe_and_alternative_digests_are_not_silently_reauthorised(self):
        body = self.body()
        body["request"]["steps"][0]["alternatives"] = [{"name": "alternative"}]
        sid = self.schedules.create(body, "pins")["id"]
        original = json.loads(json.dumps(self.recipes))
        for name in ("check", "alternative"):
            self.recipes[name]["argv"].append("changed")
            self.save_recipes()
            result = self.schedules.check_now(sid)
            self.assertEqual(result["phase"], "blocked")
            self.assertIn("changed", result["reason"])
            self.assertEqual(len(self.runs()), 0)
            self.recipes = json.loads(json.dumps(original))
        self.save_recipes()
        self.schedules.check_now(sid)
        self.assertEqual(len(self.runs()), 1)

    def test_capture_and_recheck_generation_adapter_binding(self):
        bindings = Bindings()
        self.jobs.engines.inference_management = bindings
        body = self.body()
        body["request"]["steps"].insert(0, {"type": "generate", "payload": {"messages": [{"role": "user", "content": "Fixture input"}]}})
        sid = self.schedules.create(body, "binding")["id"]
        bindings.value = "adapter-revision-two"
        result = self.schedules.check_now(sid)
        self.assertEqual(result["phase"], "blocked")
        self.assertEqual(len(self.runs()), 0)
        bindings.value = "adapter-revision-one"
        self.schedules.check_now(sid)
        request = json.loads(self.runs()[0]["request"])
        self.assertEqual(request["steps"][0]["payload"]["adapter_binding_id"], "adapter-revision-one")

    def test_crash_after_enqueue_reconciles_same_run_even_after_stop_and_deadline(self):
        sid = self.create(deadline=1100)
        self.jobs.crash = "after"
        with self.assertRaises(SimulatedCrash):
            self.schedules.tick()
        self.assertEqual(len(self.runs()), 1)
        original = self.runs()[0]["id"]
        self.assertEqual(self.schedules.status(sid)["latest_occurrence"]["run_id"], original)
        self.state.set("stop_all", True)
        self.clock.value = 1200
        restarted, executor = self.restart()
        restarted.tick()
        result = restarted.status(sid)
        self.assertEqual((result["sequence"], result["active_run"]), (1,original))
        self.assertEqual(result["phase"], "expired")
        self.assertEqual(executor.calls, 0)
        self.assertEqual(len(self.runs()), 1)
        self.assertEqual(sum(e["kind"] == "enqueued" for e in result["history"]), 1)

    def test_crash_before_enqueue_preserves_key_and_disabled_intent_cannot_dispatch(self):
        sid = self.create()
        self.jobs.crash = "before"
        with self.assertRaises(SimulatedCrash):
            self.schedules.tick()
        key = self.state.db.execute("SELECT key FROM task_schedule_slots").fetchone()[0]
        restarted, _ = self.restart()
        restarted.set_enabled(sid, False)
        restarted.check_now(sid)
        self.assertEqual(len(self.runs()), 0)
        restarted.set_enabled(sid, True)
        restarted.check_now(sid)
        self.assertEqual(self.runs()[0]["key"], key)

    def test_failed_acknowledgement_and_transient_errors_preserve_useful_state(self):
        sid = self.create()
        self.jobs.failure = TimeoutError("fixture admission transport")
        self.schedules.tick()
        first = self.schedules.status(sid)
        self.assertEqual(first["phase"], "blocked")
        self.assertEqual(first["latest_occurrence"]["attempts"], 1)
        self.jobs.crash = "after-error"
        self.clock.value = first["next_check"]
        self.schedules.tick()
        self.assertEqual(len(self.runs()), 1)
        self.assertEqual(self.schedules.status(sid)["sequence"], 1)

    def test_one_known_failure_does_not_block_an_independent_schedule(self):
        body = self.body()
        body["request"]["model"] = "busy-model"
        failed = self.schedules.create(body, "busy")["id"]
        allowed = self.create()
        self.schedules.tick()
        self.assertEqual(self.schedules.status(failed)["phase"], "blocked")
        self.assertIsNotNone(self.schedules.status(allowed)["active_run"])
        self.assertEqual(len(self.runs()), 1)

    def test_two_database_connections_cannot_enqueue_the_same_occurrence_twice(self):
        sid = self.create()
        second, executor = self.restart()
        barrier = threading.Barrier(2)
        self.jobs.barrier = executor.barrier = barrier
        with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
            results = [pool.submit(service.check_now, sid) for service in (self.schedules, second)]
            for result in results:
                self.assertEqual(result.result(timeout=10)["sequence"], 1)
        self.assertEqual(len(self.runs()), 1)
        self.assertEqual(sum(e["kind"] == "enqueued" for e in self.schedules.status(sid)["history"]), 1)

    def test_conflicting_slot_key_is_visible_and_never_treated_as_our_run(self):
        sid = self.create()
        self.jobs.crash = "before"
        with self.assertRaises(SimulatedCrash):
            self.schedules.tick()
        slot = self.state.db.execute("SELECT key,request FROM task_schedule_slots").fetchone()
        wrong = json.loads(slot["request"])
        wrong["objective"] = "Different admission"
        self.jobs.create(wrong, slot["key"])
        result = self.schedules.check_now(sid)
        self.assertEqual(result["phase"], "blocked")
        self.assertIn("conflicts", result["reason"])
        self.assertEqual(result["sequence"], 0)
        self.assertIsNone(result["active_run"])
        self.assertEqual(len(self.runs()), 1)

    def test_deadline_is_rechecked_after_pins_before_admission(self):
        sid = self.create(deadline=1001)
        validate = self.schedules._validate_pins

        def delayed_validation(request):
            validate(request)
            self.clock.value = 1001

        with mock.patch.object(self.schedules, "_validate_pins", side_effect=delayed_validation):
            self.schedules.tick()
        self.assertEqual(len(self.runs()), 0)
        self.assertEqual(self.schedules.status(sid)["phase"], "expired")

    def test_stop_all_racing_pin_validation_prevents_admission(self):
        sid = self.create()
        validate = self.schedules._validate_pins

        def stopped_validation(request):
            validate(request)
            self.state.set("stop_all", True)

        with mock.patch.object(self.schedules, "_validate_pins", side_effect=stopped_validation):
            self.schedules.tick()
        self.assertEqual(len(self.runs()), 0)
        self.assertEqual(self.jobs.calls, 0)
        self.assertEqual(self.schedules.status(sid)["phase"], "blocked")

    def test_schedule_operations_never_commit_an_outer_transaction(self):
        sid = self.create()
        with self.state.transaction() as db:
            db.execute("INSERT INTO config VALUES('outer-fixture','true')")
            for action in (lambda: TaskSchedules(self.jobs), self.schedules.tick,
                           lambda: self.schedules.check_now(sid), lambda: self.schedules.set_enabled(sid, False)):
                with self.assertRaises(RuntimeError):
                    action()
                self.assertTrue(db.in_transaction)
        self.assertTrue(self.state.get("outer-fixture"))

    def test_invalid_definitions_and_bounded_history(self):
        for interval in (True, 0, 59, 31 * 86400 + 1, float("inf"), float("nan")):
            with self.subTest(interval=interval), self.assertRaises(Fault):
                self.create(interval_seconds=interval)
        for changes in ({"enabled": 1}, {"deadline": 1000}, {"start_at": -1}, {"title": ""}):
            with self.subTest(changes=changes), self.assertRaises(Fault):
                self.create(**changes)
        with self.assertRaises(Fault):
            self.schedules.create(self.body())
        body = self.body()
        body["request"]["steps"][0]["name"] = []
        with self.assertRaises(Fault):
            self.schedules.create(body, "bad-name")
        sid = self.create()
        self.assertEqual(self.schedules.status(sid, history_limit=0)["history"], [])
        self.assertEqual(len(self.schedules.status(sid, history_limit=1)["history"]), 1)
        with self.assertRaises(Fault):
            self.schedules.status(sid, history_limit=201)

    def test_huge_json_integers_are_validation_errors_without_partial_admission(self):
        # These inputs fit comfortably in the HTTP body allowance and JSON can
        # parse them, but converting them to float would overflow.
        for field in ("interval_seconds", "start_at", "deadline"):
            for value in (10 ** 400, -(10 ** 400)):
                body = json.loads(json.dumps(self.body(**{field: value})))
                with self.subTest(field=field, positive=value > 0), self.assertRaises(Fault) as raised:
                    self.schedules.create(body, f"huge-{field}-{value > 0}")
                self.assertEqual(raised.exception.status, 400)
        self.assertEqual(self.schedules.list(), [])
        self.assertEqual(self.runs(), [])
        with self.assertRaises(Fault) as raised:
            self.schedules.list(offset=10 ** 400)
        self.assertEqual(raised.exception.status, 400)


if __name__ == "__main__":
    unittest.main()
