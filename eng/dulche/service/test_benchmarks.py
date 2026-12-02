"""CPU-only benchmark accounting and provenance; no model or service starts."""

from copy import deepcopy
import json
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import benchmarks
from engine_profiles import EngineError
from state import Fault


class FakeEngines:
    def __init__(self):
        base = {"id": "base", "state": "loaded", "base_model": "exact-base",
                "engine": "Thunder", "gpu": "fixture GPU", "physical_devices": ["GPU-fixture"],
                "context": 32768, "capacity": 1, "quantization": "Q4",
                "settings": {"context": 32768, "gpu": "fixture GPU", "threads": 4},
                "source": "/fixture/base.json", "source_sha256": "1" * 64,
                "launcher_sha256": "2" * 64, "path": "/fixture/base.gguf",
                "model_files": [{"path": "/fixture/base.gguf", "sha256": "a" * 64}],
                "runtime_sha256": "3" * 64,
                "benchmark_launch": {"pid": 1234, "start_ticks": 5678},
                "benchmark_runtime": {"exe": "/fixture/strata", "args": ["--context", "32768"], "env": {"OPTION": "1"}},
                "adapter_paths": []}
        trained = {**deepcopy(base), "id": "trained", "source": "/fixture/trained.json",
                   "source_sha256": "4" * 64, "launcher_sha256": "5" * 64,
                   "fixed_adapter": "training-checkpoint", "active_adapter": "training-checkpoint",
                   "adapter_path": "/fixture/adapter.pt", "runtime_adapter_path": "/fixture/adapter.f32",
                   "runtime_adapter_sha256": "b" * 64,
                   "benchmark_launch": {"pid": 1235, "start_ticks": 5679}}
        self.rows = {"base": base, "trained": trained}
        self.observations = 0

    def benchmark_observation(self, mid):
        self.observations += 1
        return self.rows[mid]  # Deliberately mutable to exercise deep snapshots.

    def load(self, *args):
        raise AssertionError("Benchmarking must not start a model")


class Fixture:
    def __init__(self):
        self.engines = FakeEngines()
        self.runs = {}
        self.profiles = {mid: {"profile_id": "current", "active_profile_id": "current"} for mid in self.engines.rows}
        self.jobs = SimpleNamespace(create=self.create)
        self.state = SimpleNamespace(status=self.status)

    def model(self, mid):
        return {**self.engines.rows[mid], **self.profiles[mid]}

    def permit(self, mid):
        if mid not in self.engines.rows:
            raise Fault(404, "Unknown model")
        if self.engines.rows[mid]["state"] != "loaded":
            raise Fault(409, "Not loaded")

    def create(self, request, key):
        run = "run-%d" % (len(self.runs) + 1)
        self.runs[run] = {"id": run, "request": deepcopy(request), "state": "queued",
                          "created": 1000.0, "updated": 1000.0, "completed_steps": []}
        return run

    def status(self, run, full=False):
        if run not in self.runs:
            raise Fault(404, "Unknown run")
        return deepcopy(self.runs[run])

    def submit(self, model="base", **options):
        return benchmarks.submit(self, {"model": model, **options}, None)

    def complete(self, run, *, elapsed=1.0, wall=4.0, tokens=8, phases=True):
        info = self.runs[run]
        request = info["request"]
        observation = benchmarks.validate_dispatch(self.engines, request)
        cases = request["benchmark_contract"]["cases"]
        answers = []
        for index in range(len(request["steps"])):
            answer = {"model": request["model"], "choices": [{"message": {
                "content": json.dumps(cases[index % len(cases)]["expected"])}, "finish_reason": "stop"}],
                "usage": {"completion_tokens": tokens, "prompt_tokens": 100, "total_tokens": 100 + tokens},
                "elapsed_s": elapsed, "ttft_s": elapsed / 4,
                "benchmark_observation": {"before": deepcopy(observation), "after": deepcopy(observation)}}
            if phases:
                answer["timings"] = {"prompt_n": 100, "prompt_ms": 200 * elapsed,
                                     "predicted_n": tokens, "predicted_ms": 500 * elapsed, "cache_n": 0}
            answers.append(answer)
        info.update(state="completed", updated=info["created"] + wall, completed_steps=answers)
        return run


class BenchmarkTests(unittest.TestCase):
    def setUp(self):
        self.ctx = Fixture()

    def pair(self, **candidate_options):
        a = self.ctx.complete(self.ctx.submit())
        b = self.ctx.complete(self.ctx.submit("trained", **candidate_options), elapsed=0.5, wall=2.0)
        return a, b

    def rejected(self, a, b, field=None):
        comparison = benchmarks.compare(self.ctx, a, b)
        self.assertFalse(comparison["comparable"], comparison)
        self.assertEqual({}, comparison["deltas"])
        if field:
            self.assertIn(field, {reason["field"] for reason in comparison["reasons"]})
        return comparison

    def test_submission_records_exact_payloads_and_snapshots_without_starting(self):
        run = self.ctx.submit(repeats=2, seed=17, max_tokens=512)
        request = self.ctx.runs[run]["request"]
        contract = request["benchmark_contract"]
        self.assertEqual([], benchmarks._contract_errors(request))
        self.assertEqual(4, len(request["steps"]))
        self.assertEqual(["boundary", "contract"], [c["id"] for c in contract["cases"]])
        self.assertEqual(17, contract["generation"]["seed"])
        self.assertEqual(512, contract["generation"]["max_tokens"])
        self.assertEqual("exact-base", contract["identity"]["base_model"])
        self.ctx.engines.rows["base"]["settings"]["threads"] = 8
        self.assertEqual(4, contract["runtime"]["settings"]["threads"])
        self.assertEqual(1, self.ctx.engines.observations)

    def test_admission_rejects_coercion_unknown_settings_and_cold_models(self):
        for field, values in {"repeats": [True, 0, -1, 11, 1.0, "1", None],
                              "max_tokens": [True, 15, 8193, 256.0, "256", None],
                              "seed": [True, -1, 2**31, 0.5, "17", None]}.items():
            for value in values:
                with self.subTest(field=field, value=value), self.assertRaises(Fault) as raised:
                    self.ctx.submit(**{field: value})
                self.assertEqual(400, raised.exception.status)
        for body in ([], None, {"model": ""}, {"model": True}, {"model": "base", "temperature": 0.9}):
            with self.subTest(body=body), self.assertRaises(Fault):
                benchmarks.submit(self.ctx, body, None)
        self.ctx.engines.rows["base"]["state"] = "unloaded"
        with self.assertRaises(Fault) as raised:
            self.ctx.submit()
        self.assertEqual(409, raised.exception.status)
        self.assertFalse(self.ctx.runs)

    def test_selected_profile_must_be_the_loaded_profile(self):
        self.ctx.profiles["base"]["profile_id"] = "newly-selected-but-not-loaded"
        with self.assertRaises(Fault) as raised:
            self.ctx.submit()
        self.assertEqual(409, raised.exception.status)

    def test_same_base_with_a_different_adapter_is_comparable(self):
        a, b = self.pair()
        comparison = benchmarks.compare(self.ctx, a, b)
        self.assertTrue(comparison["comparable"], comparison["reasons"])
        self.assertTrue(comparison["adapter_configuration_changed"])
        self.assertEqual(2, comparison["deltas"]["wall_output_tps"]["ratio"])
        self.assertEqual(100, comparison["deltas"]["request_output_tps"]["percent_change"])
        identity = comparison["candidate"]["identity"]
        self.assertEqual("trained", identity["model"])
        self.assertEqual("b" * 64, identity["adapters"][0]["sha256"])
        self.assertEqual("4" * 64, identity["source"]["source_sha256"])

    def test_different_base_artifact_or_any_base_shard_rejects_adapter_comparison(self):
        for update, field in (({"model_files": [{"path": "/fixture/base.gguf", "sha256": "c" * 64}]}, "identity.base_files"),
                              ({"model_files": [{"path": "/fixture/base.gguf", "sha256": "a" * 64},
                                                 {"path": "/fixture/shard-2.gguf", "sha256": "c" * 64}]}, "identity.base_files")):
            with self.subTest(field=field):
                self.ctx = Fixture()
                self.ctx.engines.rows["trained"].update(update)
                self.rejected(*self.pair(), field=field)

    def test_different_base_registration_labels_preserve_matching_content_identity(self):
        self.ctx.engines.rows["trained"]["base_model"] = "another-name-for-identical-weights"
        value = benchmarks.compare(self.ctx, *self.pair())
        self.assertTrue(value["comparable"], value["reasons"])
        self.assertNotEqual(value["baseline"]["identity"]["base_model"], value["candidate"]["identity"]["base_model"])
        self.assertEqual(value["baseline"]["identity"]["base_files"], value["candidate"]["identity"]["base_files"])

    def test_observer_errors_are_safe_contract_refusals_and_existing_faults_survive(self):
        for error in (EngineError("private runtime detail"), OSError("private path"), ValueError("private config")):
            with self.subTest(error=type(error).__name__), patch.object(self.ctx.engines, "benchmark_observation", side_effect=error):
                with self.assertRaises(Fault) as raised:
                    self.ctx.submit()
                self.assertEqual(409, raised.exception.status)
                self.assertNotIn("private", str(raised.exception))
        fault = Fault(503, "Runtime unavailable")
        with patch.object(self.ctx.engines, "benchmark_observation", side_effect=fault), self.assertRaises(Fault) as raised:
            self.ctx.submit()
        self.assertIs(fault, raised.exception)

    def test_observer_incomplete_evidence_is_preserved_even_if_other_fields_exist(self):
        self.ctx.engines.rows["trained"]["benchmark_provenance_issues"] = ["Tokenizer directory has no complete manifest"]
        a, b = self.pair()
        value = self.rejected(a, b, "candidate.provenance")
        self.assertIn("Tokenizer directory has no complete manifest", value["candidate"]["provenance"]["issues"])

    def test_wrong_profile_settings_engine_hardware_context_or_runtime_rejected(self):
        variants = [({"engine": "another engine"}, "runtime.engine"),
                    ({"gpu": "another GPU"}, "runtime.gpu"),
                    ({"physical_devices": ["GPU-other"]}, "runtime.physical_devices"),
                    ({"context": 65536}, "runtime.context"),
                    ({"capacity": 2}, "runtime.capacity"),
                    ({"settings": {"context": 32768, "gpu": "fixture GPU", "threads": 8}}, "runtime.settings"),
                    ({"runtime_sha256": "c" * 64}, "runtime.executable_sha256"),
                    ({"benchmark_runtime": {"exe": "/fixture/strata", "args": ["--different"]}}, "runtime.configuration")]
        for update, field in variants:
            with self.subTest(field=field):
                self.ctx = Fixture()
                self.ctx.engines.rows["trained"].update(update)
                self.rejected(*self.pair(), field=field)
        self.ctx = Fixture()
        self.ctx.profiles["trained"].update(profile_id="another-profile", active_profile_id="another-profile")
        self.rejected(*self.pair(), field="profile")

    def test_seed_output_limit_and_repeat_count_must_match(self):
        for options, field in (({"seed": 4704}, "generation"), ({"max_tokens": 256}, "generation"),
                               ({"repeats": 2}, "repeats")):
            with self.subTest(options=options):
                self.ctx = Fixture()
                self.rejected(*self.pair(**options), field=field)

    def test_tampered_prompts_cases_order_or_options_are_not_silently_reinterpreted(self):
        for target in ("prompt", "case", "seed", "extra-option", "order"):
            with self.subTest(target=target):
                self.ctx = Fixture()
                a, b = self.pair()
                request = self.ctx.runs[b]["request"]
                if target == "prompt":
                    request["steps"][0]["payload"]["messages"][0]["content"] = "An easier question"
                elif target == "case":
                    request["benchmark_contract"]["cases"][0]["expected"] = [99]
                    request["benchmark_contract_sha256"] = benchmarks._digest(request["benchmark_contract"])
                elif target == "seed":
                    request["steps"][0]["payload"]["seed"] = 9
                elif target == "extra-option":
                    request["steps"][0]["payload"]["temperature"] = 0.9
                else:
                    request["steps"].reverse()
                self.rejected(a, b, "candidate.provenance")
                with self.assertRaises(Fault):
                    benchmarks.validate_dispatch(self.ctx.engines, request)

    def test_dispatch_rechecks_actual_runtime_and_identity_before_and_after(self):
        changes = [("settings", {"context": 65536}), ("engine", "changed"), ("context", 65536),
                   ("physical_devices", ["GPU-other"]), ("runtime_sha256", "c" * 64),
                   ("source_sha256", "c" * 64), ("runtime_adapter_sha256", "c" * 64),
                   ("benchmark_launch", {"pid": 9876, "start_ticks": 9877}),
                   ("model_files", [{"path": "/fixture/base.gguf", "sha256": "c" * 64}])]
        for field, value in changes:
            with self.subTest(field=field):
                self.ctx = Fixture()
                run = self.ctx.submit("trained")
                req = self.ctx.runs[run]["request"]
                before = benchmarks.validate_dispatch(self.ctx.engines, req)
                self.ctx.engines.rows["trained"][field] = value
                with self.assertRaises(Fault) as raised:
                    benchmarks.validate_dispatch(self.ctx.engines, req)
                self.assertEqual(409, raised.exception.status)
                self.assertEqual(req["benchmark_contract"]["runtime"], before["runtime"])

    def test_missing_or_changed_final_observation_cannot_be_comparable(self):
        for change in ("missing", "after", "before"):
            with self.subTest(change=change):
                self.ctx = Fixture()
                a, b = self.pair()
                answer = self.ctx.runs[b]["completed_steps"][0]
                if change == "missing":
                    answer.pop("benchmark_observation")
                else:
                    answer["benchmark_observation"][change]["runtime"]["context"] = 65536
                self.rejected(a, b, "candidate.provenance")

    def test_snapshot_is_used_after_run_without_observing_present_runtime(self):
        a, b = self.pair()
        count = self.ctx.engines.observations
        self.ctx.engines.rows["base"]["state"] = "unloaded"
        self.ctx.engines.rows["trained"]["settings"]["context"] = 99
        self.assertTrue(benchmarks.compare(self.ctx, a, b)["comparable"])
        self.assertEqual(count, self.ctx.engines.observations)

    def test_missing_exact_identities_are_honest_diagnostics_not_comparisons(self):
        for field in ("model_files", "runtime_sha256", "runtime_adapter_sha256", "physical_devices", "benchmark_launch"):
            with self.subTest(field=field):
                self.ctx = Fixture()
                self.ctx.engines.rows["trained"].pop(field)
                a, b = self.pair()
                diagnostic = benchmarks.result(self.ctx, b)
                self.assertTrue(diagnostic["quality_gate_passed"])
                self.assertFalse(diagnostic["provenance"]["complete"])
                self.rejected(a, b, "candidate.provenance")

    def test_dynamic_binding_is_pinned_and_loaded_inventory_is_rechecked(self):
        selected = {"binding_id": "binding-one", "path": "/fixture/lora.gguf", "scale": 0.75,
                    "artifact_sha256": "b" * 64}
        manager = SimpleNamespace(resolve_binding=lambda mid: selected)
        self.ctx.engines.inference_management = manager
        self.ctx.engines.rows["base"]["adapter_paths"] = [selected["path"]]
        run = self.ctx.submit()
        request = self.ctx.runs[run]["request"]
        self.assertEqual("binding-one", request["steps"][0]["payload"]["adapter_binding_id"])
        self.ctx.complete(run)
        self.assertTrue(benchmarks.result(self.ctx, run)["provenance"]["complete"])
        selected["binding_id"] = "binding-two"
        with self.assertRaises(Fault):
            benchmarks.validate_dispatch(self.ctx.engines, request)

    def test_unloaded_selected_adapter_cannot_claim_complete_provenance(self):
        self.ctx.engines.inference_management = SimpleNamespace(resolve_binding=lambda mid: {
            "binding_id": "unloaded", "path": "/fixture/unloaded.gguf", "scale": 1,
            "artifact_sha256": "b" * 64})
        run = self.ctx.complete(self.ctx.submit())
        value = benchmarks.result(self.ctx, run)
        self.assertFalse(value["provenance"]["complete"])

    def test_wall_request_prefill_decode_and_ttft_have_distinct_denominators(self):
        value = benchmarks.result(self.ctx, self.ctx.complete(self.ctx.submit()))
        self.assertEqual(4.0, value["wall_s"])
        self.assertEqual(4.0, value["accepted_output_tps"])
        self.assertEqual(8.0, value["metrics"]["request_output_tps"])
        self.assertEqual(500.0, value["metrics"]["prefill"]["tokens_per_second"])
        self.assertEqual(16.0, value["metrics"]["decode"]["tokens_per_second"])
        self.assertEqual(0.25, value["metrics"]["first_token_s"]["mean"])
        self.assertEqual(1800, value["verified_tasks_per_hour"])
        self.assertIn("queue", value["metrics"]["wall_basis"])

    def test_missing_server_timers_do_not_invent_prefill_or_decode_from_ttft(self):
        a = self.ctx.complete(self.ctx.submit(), phases=False)
        b = self.ctx.complete(self.ctx.submit("trained"), phases=False)
        value = benchmarks.result(self.ctx, a)
        self.assertEqual(0.25, value["tickets"][0]["first_token_s"])
        self.assertIsNone(value["tickets"][0]["prefill"])
        self.assertIsNone(value["tickets"][0]["decode"])
        comparison = benchmarks.compare(self.ctx, a, b)
        self.assertTrue(comparison["comparable"])
        self.assertIsNone(comparison["deltas"]["decode_tps"])
        self.assertIsNone(comparison["deltas"]["prefill_tps"])

    def test_partial_server_timers_and_ttft_are_not_compared_as_complete_populations(self):
        a, b = self.pair()
        answer = self.ctx.runs[b]["completed_steps"][0]
        answer.pop("timings")
        answer.pop("ttft_s")
        # Cache counters must have matching observation coverage as well.
        self.ctx.runs[a]["completed_steps"][0]["timings"].pop("cache_n")
        comparison = benchmarks.compare(self.ctx, a, b)
        self.assertTrue(comparison["comparable"], comparison["reasons"])
        self.assertIsNone(comparison["deltas"]["decode_tps"])
        self.assertIsNone(comparison["deltas"]["first_token_s_mean"])

    def test_completion_counters_reject_missing_negative_boolean_and_out_of_cap_values(self):
        for value in (None, -1, True, False, 2.5, "8", 0, 1025):
            with self.subTest(value=value):
                self.ctx = Fixture()
                a, b = self.pair()
                usage = self.ctx.runs[b]["completed_steps"][0]["usage"]
                usage["completion_tokens"] = value
                result = benchmarks.result(self.ctx, b)
                self.assertIsNone(result["accepted_output_tps"])
                self.assertFalse(result["microbenchmark_speed_gate_passed"])
                self.rejected(a, b, "candidate.measurement_valid")

    def test_prompt_and_total_counter_invalidity_blocks_comparison(self):
        for field, values in (("prompt_tokens", [True, -1, 1.5, 40000]),
                              ("total_tokens", [True, -1, 1.5, 999])):
            for value in values:
                with self.subTest(field=field, value=value):
                    self.ctx = Fixture()
                    a, b = self.pair()
                    self.ctx.runs[b]["completed_steps"][0]["usage"][field] = value
                    self.rejected(a, b, "candidate.measurement_valid")

    def test_server_counter_and_timer_invalidity_never_becomes_a_decode_rate(self):
        for field, values in (("predicted_n", [True, -1, 1.5, 9000]),
                              ("predicted_ms", [True, -1, float("nan"), float("inf"), 0, 9000])):
            for value in values:
                with self.subTest(field=field, value=value):
                    self.ctx = Fixture()
                    a, b = self.pair()
                    self.ctx.runs[b]["completed_steps"][0]["timings"][field] = value
                    result = benchmarks.result(self.ctx, b)
                    self.assertIsNone(result["tickets"][0]["decode"])
                    self.rejected(a, b, "candidate.measurement_valid")

    def test_bad_wall_and_request_timings_never_gain_a_speed_gate(self):
        for wall in (0, -1, float("nan"), float("inf")):
            with self.subTest(wall=wall):
                self.ctx = Fixture()
                a, b = self.pair()
                self.ctx.runs[b]["updated"] = self.ctx.runs[b]["created"] + wall
                result = benchmarks.result(self.ctx, b)
                self.assertIsNone(result["wall_s"])
                self.assertIsNone(result["accepted_output_tps"])
                self.rejected(a, b, "candidate.measurement_valid")
        for value in (None, True, 0, -1, float("nan"), float("inf")):
            with self.subTest(elapsed=value):
                self.ctx = Fixture()
                a, b = self.pair()
                self.ctx.runs[b]["completed_steps"][0]["elapsed_s"] = value
                self.assertIsNone(benchmarks.result(self.ctx, b)["metrics"]["request_output_tps"])
                self.rejected(a, b, "candidate.measurement_valid")

    def test_ttft_and_sequential_duration_must_fit_real_request_and_wall(self):
        a, b = self.pair()
        self.ctx.runs[b]["completed_steps"][0]["ttft_s"] = 0.6
        self.rejected(a, b, "candidate.measurement_valid")
        self.ctx.runs[b]["completed_steps"][0]["ttft_s"] = 0.1
        self.ctx.runs[b]["updated"] = self.ctx.runs[b]["created"] + 0.9
        self.rejected(a, b, "candidate.measurement_valid")

    def test_overflowing_and_subnormal_timings_fail_without_nonfinite_json(self):
        for value in (10**400, 5e-324):
            with self.subTest(value=value):
                self.ctx = Fixture()
                a, b = self.pair()
                answer = self.ctx.runs[b]["completed_steps"][0]
                answer["elapsed_s"] = value
                answer.pop("ttft_s")
                answer["timings"] = {"cache_n": 0}
                result = benchmarks.result(self.ctx, b)
                self.assertIsNone(result["tickets"][0]["request_output_tps"])
                self.rejected(a, b, "candidate.measurement_valid")
                json.dumps(result, allow_nan=False)

    def test_finite_large_observations_keep_the_summary_json_finite(self):
        summary = benchmarks._summary([1e308, 1e308])
        self.assertEqual(1e308, summary["median"])
        json.dumps(summary, allow_nan=False)
        a, b = self.pair()
        for answer in self.ctx.runs[b]["completed_steps"]:
            answer["elapsed_s"] = 1e308
            answer["ttft_s"] = 1e308
            answer["timings"] = {"cache_n": 0}
        result = benchmarks.result(self.ctx, b)
        self.assertFalse(result["measurement_valid"])
        json.dumps(result, allow_nan=False)
        self.rejected(a, b, "candidate.measurement_valid")

    def test_false_or_list_timing_objects_are_not_silently_missing(self):
        for value in (False, [], "", 0):
            with self.subTest(value=value):
                self.ctx = Fixture()
                a, b = self.pair()
                self.ctx.runs[b]["completed_steps"][0]["timings"] = value
                self.rejected(a, b, "candidate.measurement_valid")

    def test_truncation_and_invalid_quality_cannot_win_by_speed(self):
        for content, finish in (("[0, 3, 0]", "length"), ("[0, 99, 0]", "stop"),
                                ("[false, 3, 0]", "stop"), ("[0, 3, 0] trailing", "stop"),
                                ("[0, 3, NaN]", "stop"), ("[0, 3, 0]", None)):
            with self.subTest(content=content, finish=finish):
                self.ctx = Fixture()
                a, b = self.pair()
                answer = self.ctx.runs[b]["completed_steps"][0]
                answer["choices"][0].update(message={"content": content}, finish_reason=finish)
                result = benchmarks.result(self.ctx, b)
                self.assertFalse(result["quality_gate_passed"])
                self.assertFalse(result["microbenchmark_speed_gate_passed"])
                self.rejected(a, b, "candidate.quality_gate_passed")

    def test_duplicate_json_keys_tool_calls_and_multiple_choices_fail_quality(self):
        a, b = self.pair()
        second = self.ctx.runs[b]["completed_steps"][1]
        second["choices"][0]["message"]["content"] = '{"count":99,"count":2,"files":["a","b"]}'
        self.rejected(a, b, "candidate.quality_gate_passed")
        self.ctx.complete(b, elapsed=0.5, wall=2.0)
        first = self.ctx.runs[b]["completed_steps"][0]
        first["choices"][0]["message"]["tool_calls"] = [{"id": "unexpected"}]
        self.rejected(a, b, "candidate.quality_gate_passed")
        first["choices"][0]["message"].pop("tool_calls")
        first["choices"].append(deepcopy(first["choices"][0]))
        self.rejected(a, b, "candidate.quality_gate_passed")

    def test_partial_failed_empty_or_extra_ticket_runs_cannot_compare(self):
        for mutation in ("running", "failed", "missing", "extra", "empty"):
            with self.subTest(mutation=mutation):
                self.ctx = Fixture()
                a, b = self.pair()
                info = self.ctx.runs[b]
                if mutation in ("running", "failed"):
                    info["state"] = mutation
                elif mutation == "missing":
                    info["completed_steps"].pop()
                elif mutation == "extra":
                    info["completed_steps"].append(deepcopy(info["completed_steps"][0]))
                else:
                    info["completed_steps"] = []
                    info["request"]["steps"] = []
                self.rejected(a, b, "candidate.quality_gate_passed")

    def test_prompt_token_or_cache_work_differences_reject_comparison(self):
        for field in ("prompt_tokens", "cache_n", "prompt_n"):
            with self.subTest(field=field):
                self.ctx = Fixture()
                a, b = self.pair()
                answer = self.ctx.runs[b]["completed_steps"][0]
                if field == "prompt_tokens":
                    answer["usage"].update(prompt_tokens=99, total_tokens=107)
                else:
                    answer["timings"][field] = 99
                result = self.rejected(a, b)
                self.assertTrue(any(r["field"].startswith("tickets.0.") for r in result["reasons"]))

    def test_legacy_is_readable_but_never_gets_invented_comparison_provenance(self):
        a, b = self.pair()
        request = self.ctx.runs[a]["request"]
        request.pop("benchmark_contract")
        request.pop("benchmark_contract_sha256")
        for answer in self.ctx.runs[a]["completed_steps"]:
            answer.pop("benchmark_observation")
        value = benchmarks.result(self.ctx, a)
        self.assertEqual(2, value["passed"])
        self.assertEqual(4, value["accepted_output_tps"])
        self.assertEqual("legacy-v1", value["provenance"]["schema"])
        self.assertFalse(value["provenance"]["complete"])
        self.assertIsNone(benchmarks.validate_dispatch(self.ctx.engines, request))
        self.rejected(a, b, "baseline.provenance")

    def test_legacy_malformed_receipts_remain_readable_and_fail_closed(self):
        for answer in (None, [], {}, {"choices": []}, {"choices": [None]},
                       {"choices": [{"message": "not-an-object"}]}, {"usage": "invalid"}):
            with self.subTest(answer=answer):
                self.ctx = Fixture()
                run = self.ctx.complete(self.ctx.submit())
                self.ctx.runs[run]["request"].pop("benchmark_contract")
                self.ctx.runs[run]["completed_steps"][0] = answer
                result = benchmarks.result(self.ctx, run)
                self.assertFalse(result["quality_gate_passed"])
                self.assertIsNone(result["accepted_output_tps"])

    def test_comparison_requires_distinct_existing_benchmark_runs(self):
        a, b = self.pair()
        for left, right in ((a, a), (None, b), (a, []), (a, "")):
            with self.subTest(left=left, right=right), self.assertRaises(Fault) as raised:
                benchmarks.compare(self.ctx, left, right)
            self.assertEqual(400, raised.exception.status)
        self.ctx.runs[b]["request"]["kind"] = "chat"
        with self.assertRaises(Fault) as raised:
            benchmarks.compare(self.ctx, a, b)
        self.assertEqual(404, raised.exception.status)


if __name__ == "__main__":
    unittest.main()
