"""Contract tests for diagnostics, including redaction and stale telemetry."""

import copy
import json
import math
import unittest

from resource_snapshot import MAX_GPUS, MAX_MODELS, MAX_REQUESTS, project_status


def status():
    # Exact field names from Controller.status / HostSampler / Engines.resources.
    return {"version": 1, "service": "Dulche", "phase": "ready", "accepting": True,
            "stop_all": False, "policy": "resources",
            "resources": {"sample_at": 1000, "total_ram_mib": 98304,
                          "available_ram_mib": 70000, "swap_used_mib": 0,
                          "disk_free_bytes": 80 * 2**30, "cpu_busy_pct": 7.5,
                          "cpu_load_1m": 0.75,
                          "gpus": [{"name": "NVIDIA GeForce RTX 5080",
                                    "uuid": "GPU-11111111-1111-1111-1111-111111111111",
                                    "total_mib": 16384, "used_mib": 4096, "free_mib": 12288,
                                    "temperature_c": 34, "utilization": 12},
                                   {"name": "Tesla V100-PCIE-16GB", "total_mib": 16384,
                                    "used_mib": 0, "free_mib": 16384, "temperature_c": 29,
                                    "hbm_temperature_c": 31, "utilization": 0}]},
            "models": [{"id": "qwen-flash", "name": "Qwen Flash", "state": "loaded",
                        "context": 524288, "manual_suspended": False, "pressure_suspended": False}],
            "agents": [{"model": "qwen-flash", "state": "running", "updated": 999}]}


class ResourceSnapshotTests(unittest.TestCase):
    def test_actual_status_contract_projects_host_gpu_and_model_observations(self):
        result = project_status(status(), observed_at=1001)
        self.assertTrue(result["status_valid"])
        self.assertEqual({"sample_at": 1000, "age_seconds": 1, "state": "fresh"}, result["freshness"])
        self.assertEqual(28304, result["host"]["ram"]["used_mib"])
        self.assertEqual(7.5, result["host"]["cpu_busy_pct"])
        self.assertEqual(80 * 2**30, result["host"]["disk_free_bytes"])
        self.assertEqual(12288, result["gpus"][0]["memory"]["free_mib"])
        self.assertEqual(31, result["gpus"][1]["hbm_temperature_c"])
        self.assertIsNone(result["gpus"][1]["uuid"])
        self.assertEqual(524288, result["models"][0]["context_limit_tokens"])
        self.assertEqual("current_request", result["models"][0]["request"]["scope"])

    def test_recovered_request_scope_does_not_invent_current_throughput(self):
        raw = status()
        raw["agents"][0].update(state="completed", updated=998, tokens_per_second=999)
        raw["models"][0].update(tokens_per_second=999, context_used=100)
        model = project_status(raw, observed_at=1001)["models"][0]
        self.assertEqual("last_request", model["request"]["scope"])
        self.assertIsNone(model["generation_tokens_per_second"])
        self.assertIsNone(model["prefill_tokens_per_second"])
        self.assertIsNone(model["context_used_tokens"])
        self.assertEqual("not_exposed_by_status", model["throughput_availability"])

    def test_recent_sample_is_never_advertised_as_complete_queue_or_idle_proof(self):
        raw = status()
        raw["agents"] = []
        result = project_status(raw, observed_at=1001)
        self.assertEqual("unavailable", result["models"][0]["request"]["scope"])
        self.assertFalse(result["recent_requests"]["complete_queue"])

    def test_current_request_precedes_newer_retained_history(self):
        raw = status()
        raw["agents"].insert(0, {"model": "qwen-flash", "state": "completed", "updated": 1000})
        self.assertEqual("current_request", project_status(raw, observed_at=1001)["models"][0]["request"]["scope"])
        raw["agents"][1]["state"] = "queued"
        self.assertEqual("queued_request", project_status(raw, observed_at=1001)["models"][0]["request"]["scope"])

    def test_persisted_review_and_checkpoint_states_remain_visible_without_claiming_execution(self):
        for state in ("review", "checkpointed"):
            with self.subTest(state=state):
                raw = status()
                raw["agents"] = [{"model": "qwen-flash", "state": state, "updated": 1000},
                                 {"model": "qwen-flash", "state": "completed", "updated": 998}]
                result = project_status(raw, observed_at=1001)
                self.assertEqual(1, result["recent_requests"]["counts"][state])
                self.assertEqual(0, result["recent_requests"]["unknown_states"])
                request = result["models"][0]["request"]
                self.assertEqual({"scope": "retained_request", "state": state, "updated_at": 1000}, request)
                self.assertIsNone(result["models"][0]["generation_tokens_per_second"])

    def test_missing_hardware_does_not_become_zero_or_fresh(self):
        raw = status()
        raw["resources"] = {}
        result = project_status(raw, observed_at=1001)
        self.assertEqual("unknown", result["freshness"]["state"])
        self.assertIsNone(result["host"]["cpu_busy_pct"])
        self.assertIsNone(result["host"]["ram"]["used_mib"])
        self.assertIsNone(result["host"]["disk_free_bytes"])
        self.assertEqual([], result["gpus"])

    def test_freshness_threshold_and_clock_skew_are_distinct(self):
        raw = status()
        self.assertEqual("fresh", project_status(raw, observed_at=1015)["freshness"]["state"])
        self.assertEqual("stale", project_status(raw, observed_at=1015.01)["freshness"]["state"])
        future = project_status(raw, observed_at=999)["freshness"]
        self.assertEqual("clock_skew", future["state"])
        self.assertIsNone(future["age_seconds"])
        self.assertEqual("stale", project_status(raw, observed_at=1002, stale_after_seconds=1)["freshness"]["state"])

    def test_invalid_numbers_are_null_and_json_contains_no_nan(self):
        for bad in (True, "7", -1, math.nan, math.inf, -math.inf, 10**1000):
            with self.subTest(bad_type=type(bad).__name__):
                raw = status()
                for field in ("cpu_busy_pct", "total_ram_mib", "disk_free_bytes", "sample_at"):
                    raw["resources"][field] = bad
                result = project_status(raw, observed_at=1001)
                self.assertIsNone(result["host"]["cpu_busy_pct"])
                self.assertIsNone(result["host"]["ram"]["total_mib"])
                self.assertIsNone(result["host"]["disk_free_bytes"])
                self.assertEqual("unknown", result["freshness"]["state"])
                json.dumps(result, allow_nan=False)

    def test_invalid_observation_does_not_hide_missing_freshness(self):
        result = project_status(status(), observed_at=math.inf)
        self.assertIsNone(result["observed_at"])
        self.assertEqual("unknown", result["freshness"]["state"])

    def test_invalid_threshold_is_rejected(self):
        for value in (True, "15", 0, -1, math.nan, math.inf, 86401):
            with self.subTest(value=value):
                with self.assertRaises(ValueError):
                    project_status(status(), observed_at=1001, stale_after_seconds=value)

    def test_inconsistent_memory_readings_are_not_presented_as_valid(self):
        raw = status()
        raw["resources"]["available_ram_mib"] = 98305
        raw["resources"]["gpus"][0]["used_mib"] = 4097
        raw["resources"]["gpus"][1]["used_mib"] = 20000
        result = project_status(raw, observed_at=1001)
        self.assertIsNone(result["host"]["ram"]["available_mib"])
        self.assertIsNone(result["host"]["ram"]["used_mib"])
        self.assertIsNone(result["gpus"][0]["memory"]["used_mib"])
        self.assertIsNone(result["gpus"][0]["memory"]["free_mib"])
        self.assertIsNone(result["gpus"][1]["memory"]["used_mib"])

    def test_readings_outside_physical_percentage_range_are_null(self):
        raw = status()
        raw["resources"]["cpu_busy_pct"] = 100.1
        raw["resources"]["gpus"][0].update(utilization=101, temperature_c=math.inf, hbm_temperature_c="31")
        result = project_status(raw, observed_at=1001)
        self.assertIsNone(result["host"]["cpu_busy_pct"])
        self.assertIsNone(result["gpus"][0]["utilization_pct"])
        self.assertIsNone(result["gpus"][0]["temperature_c"])
        self.assertIsNone(result["gpus"][0]["hbm_temperature_c"])

    def test_private_payload_fields_and_error_bodies_never_enter_projection(self):
        raw = status()
        marker = "private-credential-and-document-body"
        raw.update(service_error=marker, api_key=marker, instance_id=marker)
        raw["models"][0].update(path=marker, key=marker, error=marker, recovery={"last_error": marker})
        raw["agents"][0].update(objective=marker, request={"messages": [marker]}, reason=marker,
                                output=marker, completed_steps=[marker], id=marker)
        raw["resources"].update(credential=marker, telemetry={"prompt": marker})
        raw["resources"]["gpus"][0]["processes"] = [{"command": marker}]
        self.assertNotIn(marker, json.dumps(project_status(raw, observed_at=1001)))

    def test_paths_urls_controls_and_long_labels_are_omitted(self):
        for label in ("/home/jacob/secret", "C:\\Users\\Jacob\\private", "https://example.invalid/key",
                      "name\ncredential", "name\x1b[31m", "X" * 129):
            with self.subTest(label=label):
                raw = status()
                raw["models"][0].update(id=label, name=label)
                raw["resources"]["gpus"][0].update(name=label, uuid=label)
                result = project_status(raw, observed_at=1001)
                self.assertIsNone(result["models"][0]["id"])
                self.assertIsNone(result["models"][0]["name"])
                self.assertIsNone(result["gpus"][0]["name"])
                self.assertIsNone(result["gpus"][0]["uuid"])

    def test_oversized_collections_are_bounded_and_disclosed(self):
        raw = status()
        raw["models"] *= MAX_MODELS + 10
        raw["agents"] *= MAX_REQUESTS + 10
        raw["resources"]["gpus"] *= MAX_GPUS + 10
        result = project_status(raw, observed_at=1001)
        self.assertEqual(MAX_MODELS, len(result["models"]))
        self.assertEqual(MAX_GPUS, len(result["gpus"]))
        self.assertEqual(MAX_REQUESTS, result["recent_requests"]["sampled"])
        self.assertTrue(result["models_truncated"])
        self.assertTrue(result["gpus_truncated"])
        self.assertTrue(result["recent_requests"]["truncated"])

    def test_malformed_rows_and_collections_do_not_raise(self):
        raw = status()
        raw["models"] = [None, "secret", 42, [], {"state": ["loaded"]}]
        raw["agents"] = {"state": "running"}
        raw["resources"]["gpus"] = [None, {"name": []}]
        result = project_status(raw, observed_at=1001)
        self.assertEqual(1, len(result["models"]))
        self.assertIsNone(result["models"][0]["state"])
        self.assertEqual(1, len(result["gpus"]))
        self.assertEqual(0, result["recent_requests"]["sampled"])

    def test_unrecognized_status_schema_or_service_is_not_trusted(self):
        for raw in (None, [], "private", {}, {**status(), "version": True},
                    {**status(), "version": 2}, {**status(), "service": "other"}):
            result = project_status(raw, observed_at=1001)
            self.assertFalse(result["status_valid"])
            self.assertEqual("unknown", result["freshness"]["state"])
            self.assertEqual([], result["models"])
            self.assertIsNone(result["service"]["phase"])

    def test_manual_stop_and_residency_policies_are_read_only(self):
        raw = status()
        raw["stop_all"] = True
        raw["policy"] = "never"
        raw["models"][0].update(state="suspended", manual_suspended=True)
        original = copy.deepcopy(raw)
        result = project_status(raw, observed_at=1001)
        self.assertEqual(original, raw)
        self.assertTrue(result["service"]["stop_all"])
        self.assertEqual("never", result["service"]["residency_policy"])
        self.assertTrue(result["models"][0]["manual_suspended"])
        self.assertEqual("suspended", result["models"][0]["state"])

    def test_result_does_not_alias_mutable_source_objects(self):
        raw = status()
        result = project_status(raw, observed_at=1001)
        result["host"]["ram"]["total_mib"] = 1
        result["gpus"][0]["memory"]["used_mib"] = 1
        result["models"][0]["state"] = "failed"
        self.assertEqual(98304, raw["resources"]["total_ram_mib"])
        self.assertEqual(4096, raw["resources"]["gpus"][0]["used_mib"])
        self.assertEqual("loaded", raw["models"][0]["state"])


    def test_missing_and_malformed_collection_coverage_is_not_empty_sample(self):
        raw = status()
        del raw["models"]
        raw["resources"]["gpus"] = {}
        raw["agents"] = None
        coverage = project_status(raw, observed_at=1001)["collection_coverage"]
        self.assertEqual("unavailable", coverage["models"]["state"])
        self.assertIsNone(coverage["models"]["reported"])
        self.assertEqual("malformed", coverage["gpus"]["state"])
        self.assertIsNone(coverage["gpus"]["omitted_unexamined"])
        self.assertEqual("unavailable", coverage["recent_requests"]["state"])

    def test_genuinely_empty_sample_is_distinguished_from_missing(self):
        raw = status()
        raw["models"] = []
        raw["agents"] = []
        raw["resources"]["gpus"] = []
        result = project_status(raw, observed_at=1001)
        for name, coverage in result["collection_coverage"].items():
            self.assertEqual("complete_sample", coverage["state"], name)
            self.assertEqual(0, coverage["reported"])
            self.assertEqual(0, coverage["omitted_unexamined"])
        self.assertFalse(result["recent_requests"]["complete_queue"])

    def test_invalid_and_unexamined_rows_are_counted_separately(self):
        raw = status()
        raw["agents"] = [None] + raw["agents"] * (MAX_REQUESTS + 5)
        result = project_status(raw, observed_at=1001)
        coverage = result["collection_coverage"]["recent_requests"]
        self.assertEqual("partial", coverage["state"])
        self.assertEqual(MAX_REQUESTS + 6, coverage["reported"])
        self.assertEqual(MAX_REQUESTS, coverage["inspected"])
        self.assertEqual(1, coverage["invalid"])
        self.assertEqual(6, coverage["omitted_unexamined"])
        self.assertEqual(MAX_REQUESTS, coverage["projection_limit"])
        self.assertEqual(MAX_REQUESTS - 1, result["recent_requests"]["sampled"])
        self.assertTrue(result["recent_requests"]["truncated"])
        self.assertFalse(result["recent_requests"]["complete_queue"])

    def test_invalid_rows_without_truncation_still_report_partial(self):
        raw = status()
        raw["resources"]["gpus"] = [None, "private-path", raw["resources"]["gpus"][0]]
        result = project_status(raw, observed_at=1001)
        self.assertFalse(result["gpus_truncated"])
        coverage = result["collection_coverage"]["gpus"]
        self.assertEqual("partial", coverage["state"])
        self.assertEqual(2, coverage["invalid"])
        self.assertEqual(0, coverage["omitted_unexamined"])
        self.assertNotIn("private-path", json.dumps(result))


    def test_semantically_invalid_rows_are_partial_without_revealing_fields(self):
        raw = status()
        raw["models"].append({"id": "/private/path", "state": "unknown-state"})
        raw["agents"].append({"model": "/private/path", "state": "unknown-state"})
        raw["resources"]["gpus"].append({"name": "/private/path"})
        result = project_status(raw, observed_at=1001)
        coverage = result["collection_coverage"]
        for name in ("models", "recent_requests", "gpus"):
            self.assertEqual("partial", coverage[name]["state"])
            self.assertEqual(1, coverage[name]["unidentified_rows"])
            self.assertEqual(0, coverage[name]["invalid"])
        self.assertEqual(1, coverage["models"]["unknown_state_rows"])
        self.assertEqual(1, coverage["recent_requests"]["unknown_state_rows"])
        self.assertIsNone(coverage["gpus"]["unknown_state_rows"])
        self.assertNotIn("/private/path", json.dumps(result))

    def test_duplicate_model_identity_does_not_attribute_current_request_twice(self):
        raw = status()
        raw["models"].append(dict(raw["models"][0], name="Other model"))
        result = project_status(raw, observed_at=1001)
        coverage = result["collection_coverage"]["models"]
        self.assertEqual("partial", coverage["state"])
        self.assertEqual(2, coverage["duplicate_identity_rows"])
        for model in result["models"]:
            self.assertTrue(model["identity_ambiguous"])
            self.assertEqual("unavailable", model["request"]["scope"])
        self.assertEqual(1, result["recent_requests"]["counts"]["running"])

    def test_duplicate_gpu_uuid_is_ambiguous_even_with_case_variation(self):
        raw = status()
        raw["resources"]["gpus"][0]["uuid"] = "GPU-aaaaaaaa-1111-1111-1111-111111111111"
        raw["resources"]["gpus"][1]["uuid"] = "GPU-AAAAAAAA-1111-1111-1111-111111111111"
        result = project_status(raw, observed_at=1001)
        coverage = result["collection_coverage"]["gpus"]
        self.assertEqual("partial", coverage["state"])
        self.assertEqual(2, coverage["duplicate_identity_rows"])
        self.assertTrue(all(row["identity_ambiguous"] for row in result["gpus"]))

    def test_repeated_requests_and_missing_optional_gpu_uuid_are_not_duplicates(self):
        raw = status()
        raw["agents"].append({"model": "qwen-flash", "state": "queued", "updated": 1000})
        result = project_status(raw, observed_at=1001)
        coverage = result["collection_coverage"]
        self.assertEqual("complete_sample", coverage["recent_requests"]["state"])
        self.assertIsNone(coverage["recent_requests"]["duplicate_identity_rows"])
        self.assertEqual("complete_sample", coverage["gpus"]["state"])
        self.assertEqual(0, coverage["gpus"]["unidentified_rows"])
        self.assertFalse(result["models"][0]["identity_ambiguous"])

    def test_unavailable_collection_has_unknown_semantic_counts(self):
        raw = status()
        del raw["models"]
        raw["agents"] = {}
        result = project_status(raw, observed_at=1001)
        for name in ("models", "recent_requests"):
            coverage = result["collection_coverage"][name]
            self.assertIsNone(coverage["unidentified_rows"])
            self.assertIsNone(coverage["duplicate_identity_rows"])
            self.assertIsNone(coverage["unknown_state_rows"])


    def test_unavailable_request_collection_never_reports_zero_demand(self):
        for collection in (None, {}, "malformed"):
            with self.subTest(collection=collection):
                raw = status()
                raw["agents"] = collection
                requests = project_status(raw, observed_at=1001)["recent_requests"]
                self.assertFalse(requests["counts_available"])
                self.assertTrue(all(value is None for value in requests["counts"].values()))
                self.assertIsNone(requests["unknown_states"])
                self.assertFalse(requests["complete_queue"])

    def test_observed_empty_and_partial_request_samples_retain_sample_counts(self):
        raw = status()
        raw["agents"] = []
        requests = project_status(raw, observed_at=1001)["recent_requests"]
        self.assertTrue(requests["counts_available"])
        self.assertTrue(all(value == 0 for value in requests["counts"].values()))
        raw["agents"] = [None, {"model": "qwen-flash", "state": "queued"}]
        result = project_status(raw, observed_at=1001)
        self.assertTrue(result["recent_requests"]["counts_available"])
        self.assertEqual(1, result["recent_requests"]["counts"]["queued"])
        self.assertEqual("partial", result["collection_coverage"]["recent_requests"]["state"])
        self.assertFalse(result["recent_requests"]["complete_queue"])

if __name__ == "__main__":
    unittest.main()
