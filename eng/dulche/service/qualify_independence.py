#!/usr/bin/env python3
"""Reproduce the CPU independence protocol checks; never certify real hardware.

Example: python3 eng/dulche/service/qualify_independence.py --mock-storage-gib 100 --report /tmp/qualification.json
Existing tests own their fixtures and skips. This runner starts no models,
training workloads, service units or desktop sessions. Some suites use temporary
CPU subprocesses, SQLite, threads and local HTTP/Unix transport fixtures.
"""
from contextlib import nullcontext
import argparse
import collections
import datetime as dt
import hashlib
import json
from pathlib import Path
import platform
import sys
import time
import unittest
from unittest.mock import patch

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[2]
TRAINING = REPO / "9to1 Models/Dulche Alpha/Training"
if str(TRAINING) not in sys.path:
    sys.path.insert(0, str(TRAINING))
SUITES = {
    "test_rag": "Existing source-pinned local retrieval and actual CPU scheduler dispatch; model replies are fixtures",
    "test_swarm_retrieval": "Admitted parent corpus, bounded working context, exact queued-source revalidation and retrieval receipts with CPU models",
    "test_swarm_context": "Bounded durable working-context projection and independent task recovery; model replies are fixtures",
    "test_inference_lifecycle": "Application demand, residency and admitted adapter identity with fake engines",
    "test_controller_transition_admission": "Exact lifecycle worker admission, durable bounded retry, rejected late threads and preserved suspension/Stop with fake engines",
    "test_controller_observation_order": "Forced stale/current status races through actual lifecycle and resource transitions with CPU engine fixtures",
    "test_gpu_device": "Physical UUID-to-device-node discovery, explicit XML fallback and wrong-device refusal with CPU fixtures",
    "test_gpu_connections": "Explicit physical GPU selection, stale admission, owner routes and exact pinned Volta source verification; CPU fixtures, no hardware",
    "test_pooled_rpc_startup": "Two-device RPC admission, retained fences and exact guest process recipe with CPU fixtures",
    "test_pool_qualification": "Scoped comparison, candidate resource guard, receipt identity and non-promotion with CPU fixtures",
    "test_v100_persistent_profile": "Exact VM unit and profile binding, retained memory margins and thermal ownership with CPU fixtures",
    "test_managed_guards": "Pinned thermal-owner admission, live invocation continuity and fresh telemetry with CPU fixtures",
    "test_pooled_health": "Independent bounded stop callback admission, two-device health/cleanup and late-thread refusal with synthetic GPU observations",
    "test_pooled_engine": "Pinned pooled process release, independent thermal escalation and device identity with CPU fixtures",
    "test_managed_serving": "Pinned managed process ownership, crash cleanup and HTTP response fixtures",
    "test_benchmark_provenance": "Prelaunch artifact identity, bounded content hashes, process and runtime proof with CPU files/proc fixtures",
    "test_benchmarks": "Versioned diagnostic contracts, strict numerical accounting and exact base/adapter comparison with CPU fixtures",
    "test_benchmark_dispatch": "Actual Scheduler/SQLite dispatch and owner routes; model generation and runtime observations are fixtures",
    "test_moe_architecture": "Bounded model metadata, explicit operator gaps and profile identity across synthetic MoE containers",
    "test_gguf_snapshot": "Descriptor-bound GGUF header reads, stable file identity and weight-free CPU inspection",
    "test_model_catalog": "Model import custody, metadata discovery, cancellation and retained production admission floors with CPU storage fixtures",
    "test_engine_placement": "Existing placement accounting and unsupported-operation boundaries with CPU fixtures",
    "test_catalogue_serving": "Catalogue compatibility and serving selection with CPU fixtures",
    "test_v100_guard_handover": "Exclusive standby marker ownership and preserved operator replacements with CPU guard fixtures",
    "test_engines": "Engine admission and HTTP/stdio fixtures without model inference",
    "test_run_recovery": "Persistent retry, alternate recipes and restart recovery with CPU fixtures",
    "test_live_harness_qualification": "Fault-fixture custody, sealed CPU child termination, exact request binding and restart evidence; model/service receipts synthetic",
    "test_status_projection": "Bounded latest-run SQL discovery across retained history and database restart",
    "test_swarm_blocker_review": "Independent evidence-bound blocker review, stale findings, restart and Stop with CPU mentor fixtures",
    "test_swarm_worktrees": "Real temporary Git worktrees, exact patch grants and conflict-free detached integration",
    "test_swarm_qualification": "Pinned local-development fixture, actual Git/Landlock verification and exact recipe receipts; model records synthetic",
    "test_swarm": "Mentor planning, structured repair, exact child admission, scoped cancellation, evidence and CPU recipe fixtures",
    "test_swarm_auto_resume": "Durable Swarm automatic recovery admission with actual SQLite and no model execution",
    "test_corrupt_resume_request": "Malformed durable request conflict and independent sibling recovery with actual SQLite, no model execution",
    "test_corrupt_stop_discovery": "Corruption-safe discovery and owner Stop settlement; actual SQLite and method harness, no model execution",
    "test_corrupt_dispatch": "Corruption-safe queued dispatch and schedule/retry/parent fences; SQLite, worker admission harness only",
    "test_corrupt_startup_recovery": "Corruption isolation during durable startup restoration; actual SQLite reopen and retained journal, no inference",
    "test_lead_startup_recovery": "Cross-component startup recovery using exact State and RunRecovery with SQLite; no live model",
    "test_dispatch_reconciliation": "Combined corrupt queue and benchmark admission regression; SQLite and worker admission harness, no model execution",
    "test_swarm_resume_transaction": "Atomic durable Swarm explicit resume and SQLite rollback",
    "test_swarm_pause_settlement": "Settled fixed-tool checkpoints and retained residency release during pause; SQLite with mocked scheduler",
    "test_swarm_release_settlement": "Retain residency through owned child scheduler settlement; SQLite with mocked scheduler",
    "test_swarm_stop_settlement": "Parent terminal Stop settlement preserves child receipts and never interprets late results; SQLite harness",
    "test_swarm_scoped_stop_receipts": "Scoped Stop retains settled tool receipts and uncertain effects; SQLite with mocked scheduler",
    "test_swarm_stop_projection_combined": "Scoped Stop actual structural receipt projection with SQLite and disposable log files; mocked scheduler",
    "test_swarm_stop_release_combined": "Combined terminal Stop and residency settlement with actual SQLite persistence and mocked scheduler/residency",
    "test_swarm_candidate_recovery": "Exact settled verifier rejection, preserved effects, new isolated repair task, original grants and restart/Stop fences with synthetic model replies",
    "test_startup_contention": "Load contention and terminal load failure with fake models",
    "test_task_schedules": "Durable recurring admission, crash checkpoints and nonoverlap in SQLite",
    "test_independence_api": "In-process daemon routes, authority isolation and monitor integration",
    "test_training_api": "Immutable workflow and cycle controls; OS dispatch and dataset custody mocked",
    "alora.test_round2_audit": "Recorded dependency and exact version-lock metadata checks, CPU fixtures only",
    "alora.test_candidate_import": "Reviewed text conversion, fixture tokenization and actual custody parser (no model or hardware)",
    "test_training_preparation": "Durable objective strategy and text-candidate preparation with real SQLite admission and simulated mentor output",
    "test_training_data_review": "Independent local-model dataset review custody, durable template quality policy and Stop/restart gates with CPU fixtures",
    "test_alora_backend": "Exact-environment recovered ALORA deployment, checkpoint identity and model proof with CPU fixtures",
    "test_alora_pinned_import": "Exact recovered donor source execution and cached-bytecode refusal with CPU modules",
    "test_alora_objective": "Objective corpus policy, transferred routing provenance and frozen exact-environment derivation with CPU fixtures",
    "test_alora_evaluation": "Pinned original CPU evaluation contract, immutable held-out retry custody and exact native report/checkpoint validation with CPU fixtures",
    "test_alora_evaluation_progress": "Exact original cache identity, settled validation-prefix custody, raw and canonical producer identities and immutable full-split continuation with CPU fixtures",
    "test_alora_evaluation_compat": "Exact imported-seed source and tensor compatibility, closed transition allowlist and original environment custody with CPU fixtures",
    "test_alora_cpu_reference": "Pinned original CPU reference dispatch, thread and source custody, restoration and unsupported tensor/packed-input refusal with CPU fixtures",
    "test_recipe_inputs": "Queued recipe input custody and exact sealed executable bytes with actual CPU child processes",
    "test_training_conversion": "Durable objective conversion, exact approved recipes, restart/Stop fences and derived Cycle handoff with CPU fixtures",
    "test_training_template_recipes": "Exact trusted conversion-template grants, sealed CPU recipes and durable Stop fences without models or GPUs",
    "test_training_release_dependencies": "Frozen supervisor transitive and lazy imports, immutable snapshots and isolated CPU execution without the source checkout",
    "test_training_admission": "Durable Start intent, objective-bound admission and interrupted dispatch recovery with CPU fixtures",
    "test_training_objective_constraints": "Explicit saved objective storage policy through real CPU conversion, admission and Cycle restart fixtures",
    "test_training_jobs": "Independent supervisor, compute guards and checkpoint protocol fixtures",
    "test_training_disk_floor": "Durable per-execution disk constraints, legacy defaults, restart and checkpoint floor fixtures",
    "test_gpu_process_utilization": "Conservative exact-UUID NVML attribution, process-generation custody, unsupported/stale/omitted row fallback with CPU telemetry fixtures",
    "test_cuda_diagnostics": "Bounded original-environment CUDA diagnostic admission, Stop fencing, output custody and trace limits with mocked CUDA/systemd",
    "test_training_thread_names": "Actual Landlock future-thread naming and exec continuity; foreign process, outside file and symlink escape denials",
    "test_training_resources": "Durable resource admission, Stop generation fencing and bounded checkpoint retry with CPU fixtures",
    "test_training_cycle": "Mentor release/restore, evaluation and promotion state-machine fixtures",
    "test_training_mentor_review": "Durable local mentor continuation after measured evaluation/restoration, exact dispatch and restart/Stop fences with simulated model output",
    "test_training_mentor_request": "Fresh admitted CPU/llama JSON review requests, unchanged old intents, profile identity and Stop/restart gates with simulated generation",
    "test_training_gate_resources": "Independent CPU evaluator resource/process custody, exact cgroup drain, Stop and restoration with mocked service owners",
    "test_training_window_recovery": "Resource-window recovery and exact owner restoration fixtures",
    "test_training_cpu_handoff": "Explicit CPU native-sleep capability, exact frozen owner/socket/memory custody, bounded broker backup and residency policy races with CPU fixtures",
    "test_training_context_snapshot": "Fresh sealed context child, immutable WAL/gzip round trip, parent-loss/Stop/deadline settlement and per-model recovery with capacity fixtures",
    "test_training_context_handoff": "Actual resource-window State and fresh archive sequencing for one or multiple models; physical model park and capacity are fixtures",
    "test_resource_transitions": "Resource-window admission, original-owner release/restoration and persisted phase contracts with CPU fixtures",
    "test_held_native_observation": "Continuing resource custody and uncertain demand; mocked native observations only",
    "test_lead_hold_status": "Historical/empty/unsealed hold and unreadable demand marker fences; CPU harness only",
    "test_service": "Controller admission, frontend policy, durable state and real local control transport fixtures",
    "custody.test_v8_installed_joint_owner": "Local peer credential grants and pinned rank binding with CPU fixtures",
    "custody.test_v8_guest_rendezvous": "Original duplex weight bytes, fresh deadline/ownership after readiness and blocked late transfers with real CPU pipes/socketpairs",
    "custody.test_v8_joint_registration": "Fixed-recipe independent physical rank registration and process receipts",
    "custody.test_v8_joint_jobs": "CPU subprocess startup, exact endpoint pins, deadline and malformed receipt refusal",
    "custody.test_v8_owned_endpoints": "Exact fixed runtime/source endpoints and missing installed-supervisor refusal with CPU fixtures",
    "custody.test_v8_supervised_bootstrap": "Real sealed CPU child factory, rank and weight entry, original parent barrier and current grant refusal; no GPU qualification",
    "custody.test_rank_checkpoint": "Two-rank durable commit, lost acknowledgement and settled-prefix recovery with synthetic fragments",
    "test_training_pool_release": "Pooled inference release before training with mocked physical resources",
    "test_inference_maintenance": "Inference maintenance leases, custody and rollback fixtures",
    "test_maintenance_backup": "Consistent read-only SQLite/WAL backup, real tmpfs/gzip/atomic publication and interruption; capacity observations are fixtures",
    "test_stop_settlement": "Worker cancellation settlement; Unix fixtures skip where sockets are forbidden",
    "test_qualification_accounting": "Fail-closed test discovery and evidence accounting fixtures",
}
SOURCE_ROOTS = (HERE, TRAINING / "custody", TRAINING / "alora",
                REPO / "9to1 Workspace/Home/Source/Dulche")

# Exact case inventory, selected only by an explicit --profile cloud. These are
# source-reviewed capability dependencies, not matches against failure messages.
# Renamed/missing entries fail accounting; new cases run and must pass.
CLOUD_DEFERRED = {
    **{name: {"capability": "linux-landlock-abi5",
              "reason": "Executes the real Landlock candidate verifier; native isolation and child limits remain unqualified."}
       for name in (
           "test_swarm_qualification.QualificationTests.test_actual_exception_output_cannot_exceed_the_kernel_file_limit",
           "test_swarm_qualification.QualificationTests.test_collector_checks_exact_generated_patches_and_combined_behaviour",
           "test_swarm_qualification.QualificationTests.test_collector_preserves_repaired_worker_and_mentor_history_without_selecting_it",
           "test_swarm_qualification.QualificationTests.test_collector_refuses_a_candidate_not_produced_by_the_recorded_model",
           "test_swarm_qualification.QualificationTests.test_collector_refuses_changed_admitted_recipe_digest",
           "test_swarm_qualification.QualificationTests.test_collector_refuses_changed_admitted_request",
           "test_swarm_qualification.QualificationTests.test_collector_refuses_unsealed_or_different_executable_receipts",
           "test_swarm_qualification.QualificationTests.test_incorrect_algorithm_retains_unverified_candidate_and_cannot_pass",
           "test_swarm_qualification.QualificationTests.test_repaired_history_cannot_replace_authoritative_final_worker",
           "test_swarm_qualification.QualificationTests.test_two_real_detached_candidates_pass_bounded_behaviour_and_combine",
           "test_swarm_qualification.QualificationTests.test_unbounded_loop_is_terminated_by_the_actual_child_cpu_limit",
       )},
    **{name: {"capability": "linux-landlock-abi5",
              "reason": "Requires the real isolated verifier to produce a typed candidate rejection before exercising repair; cloud ENOSYS cannot attest that evidence."}
       for name in (
           "test_swarm_candidate_recovery.CandidateRecoveryTests.test_actual_syntax_failure_produces_new_candidate_without_replaying_stage",
           "test_swarm_candidate_recovery.CandidateRecoveryTests.test_failed_candidate_and_exit_receipts_survive_daemon_recreation",
           "test_swarm_candidate_recovery.CandidateRecoveryTests.test_malformed_or_wrong_executable_exit_cannot_attest_recovery",
           "test_swarm_candidate_recovery.CandidateRecoveryTests.test_prior_evidence_drift_revokes_a_pending_mentor_repair",
           "test_swarm_candidate_recovery.CandidateRecoveryTests.test_rejection_cannot_claim_different_artifact_or_candidate",
           "test_swarm_candidate_recovery.CandidateRecoveryTests.test_repair_cannot_change_role_recipes_acceptance_or_exceed_task_budget",
           "test_swarm_candidate_recovery.CandidateRecoveryTests.test_repeated_failures_stop_at_existing_per_lineage_repair_budget",
           "test_swarm_candidate_recovery.CandidateRecoveryTests.test_terminal_row_is_not_consumed_until_exact_worker_cleanup",
       )},
    **{name: {"capability": "linux-landlock-abi5",
              "reason": "Installs real Landlock rules in a CPU child; thread or descriptor isolation requires native qualification."}
       for name in (
           "test_training_thread_names.ThreadNameIsolationTests.test_default_cpu_policy_does_not_gain_any_own_task_write_permission",
           "test_training_thread_names.ThreadNameIsolationTests.test_numeric_own_task_rule_survives_exec_and_still_names_only_owned_threads",
           "test_training_thread_names.ThreadNameIsolationTests.test_opt_in_names_a_future_thread_and_denies_foreign_and_outside_paths",
           "test_alora_backend.DescriptorIsolationTests.test_bootstrap_and_bridge_traverse_only_without_ancestor_read_rights",
       )},
    **{name: {"capability": "local-af-unix-listener",
              "reason": "Requires an actual local Unix listener and peer/control transport; this cloud profile defers that native capability."}
       for name in (
           "custody.test_v8_installed_joint_owner.InstalledOwnerTests.test_exact_owned_child_gets_short_step_grant_but_cannot_continue_after_revocation",
           "test_stop_settlement.StopSettlementTests.test_http_stop_waits_for_real_execute_cleanup_without_holding_shared_lock",
           "test_stop_settlement.StopSettlementTests.test_http_timeout_is_unsettled_until_the_exact_control_finishes",
           "test_stop_settlement.StopSettlementTests.test_stop_all_retains_its_existing_scope_and_response",
       )},
}


class EvidenceResult(unittest.TextTestResult):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs)
        self.cases = {}

    def record(self, test, status, detail=None):
        item = self.cases.setdefault(test.id(), {"id": test.id(), "status": status})
        if item["status"] != "error":
            item["status"] = status
        if detail:
            item.setdefault("diagnostics", []).append(str(detail)[-4000:])

    def addSuccess(self, test):
        super().addSuccess(test)
        self.record(test, "passed")

    def addFailure(self, test, err):
        super().addFailure(test, err)
        self.record(test, "failed", self._exc_info_to_string(err, test))

    def addError(self, test, err):
        super().addError(test, err)
        self.record(test, "error", self._exc_info_to_string(err, test))

    def addSkip(self, test, reason):
        super().addSkip(test, reason)
        self.record(test, "skipped", reason)

    def addExpectedFailure(self, test, err):
        super().addExpectedFailure(test, err)
        self.record(test, "expected_failure", self._exc_info_to_string(err, test))

    def addUnexpectedSuccess(self, test):
        super().addUnexpectedSuccess(test)
        self.record(test, "unexpected_success")

    def addSubTest(self, test, subtest, err):
        super().addSubTest(test, subtest, err)
        if err:
            status = "failed" if issubclass(err[0], test.failureException) else "error"
            self.record(test, status, self._exc_info_to_string(err, subtest))


def utc():
    return dt.datetime.now(dt.UTC).isoformat()


def snapshot():
    files = (path for root in SOURCE_ROOTS for path in sorted(root.rglob("*.py")))
    return {str(path.relative_to(REPO)): hashlib.sha256(path.read_bytes()).hexdigest()
            for path in files if path.is_file() and not path.is_symlink()}


def test_cases(suite):
    """Read discovery identities before unittest consumes the suite."""
    for item in suite:
        if isinstance(item, unittest.TestSuite):
            yield from test_cases(item)
        else:
            yield item


def suite_issues(discovered, executed, cases, *, require_all=False, deferred=0, discovered_ids=None):
    """Reject silent omission/duplicate test IDs; retain explicitly allowed skips."""
    issues = []
    if discovered <= 0:
        issues.append("empty discovery")
    if executed < 0 or deferred < 0 or executed + deferred != discovered:
        issues.append("discovery/execution/deferral count differs")
    if len(cases) != discovered or len({item["id"] for item in cases}) != discovered:
        issues.append("missing or duplicate test outcome identity")
    if sum(item["status"] == "deferred" for item in cases) != deferred:
        issues.append("deferred outcome count differs")
    if discovered_ids is not None and collections.Counter(discovered_ids) != collections.Counter(item["id"] for item in cases):
        issues.append("discovered/outcome identities differ")
    allowed = {"passed"} if require_all else {"passed", "skipped"}
    if deferred:
        allowed.add("deferred")
    if any(item["status"] not in allowed for item in cases):
        issues.append("nonpassing outcome")
    return issues


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--report", type=Path, help="Write the complete JSON evidence report")
    parser.add_argument("--mock-storage-gib", type=int, help="Explicit test-only jobs.shutil.disk_usage fixture")
    parser.add_argument("--require-all", action="store_true", help="Refuse skipped or nonpassing selected tests")
    parser.add_argument("--profile", choices=("full", "cloud"), default="full",
                        help="Full executes every selected case; cloud explicitly defers the fixed native capability inventory")
    args = parser.parse_args(argv)
    if args.mock_storage_gib is not None and not 1 <= args.mock_storage_gib <= 1_048_576:
        parser.error("--mock-storage-gib must be between 1 and 1048576")
    missing_roots = [str(root.relative_to(REPO)) for root in SOURCE_ROOTS if not root.is_dir()]
    before, started, began = snapshot(), utc(), time.monotonic()
    disk = nullcontext()
    if args.mock_storage_gib is not None:
        amount = args.mock_storage_gib * 2**30
        usage = collections.namedtuple("usage", "total used free")(amount * 2, amount, amount)
        disk = patch("jobs.shutil.disk_usage", return_value=usage)
    inventory = CLOUD_DEFERRED if args.profile == "cloud" else {}
    require_all = args.require_all or args.profile == "cloud"
    modules, totals, discovered_ids = [], collections.Counter(), []
    with disk:
        for name, scope in SUITES.items():
            print("\n" + name + ": " + scope, file=sys.stderr, flush=True)
            suite = unittest.defaultTestLoader.loadTestsFromName(name)
            count = suite.countTestCases()
            selected = list(test_cases(suite))
            identities = [test.id() for test in selected]
            discovered_ids.extend(identities)
            deferred = [{"id": identity, "status": "deferred", **inventory[identity]}
                        for identity in identities if identity in inventory]
            if args.profile == "cloud":
                suite = unittest.TestSuite(test for test in selected if test.id() not in inventory)
            result = unittest.TextTestRunner(verbosity=1, resultclass=EvidenceResult).run(suite)
            cases = list(result.cases.values()) + deferred
            counts = collections.Counter(item["status"] for item in cases)
            counts["tests_run"] = result.testsRun
            counts["tests_discovered"] = count
            totals.update(counts)
            issues = suite_issues(count, result.testsRun, cases, require_all=require_all,
                                  deferred=len(deferred), discovered_ids=identities)
            profile_successful = result.wasSuccessful() and not issues
            modules.append({"module": name, "scope": scope, "tests_discovered": count,
                            "test_ids_discovered": identities, "counts": dict(counts),
                            "successful": profile_successful and not deferred,
                            "profile_successful": profile_successful,
                            "accounting_issues": issues,
                            "failure_events": len(result.failures), "error_events": len(result.errors),
                            "cases": cases})
    after = snapshot()
    changed = sorted(path for path in before.keys() | after.keys() if before.get(path) != after.get(path))
    duplicate_ids = sorted(key for key, count in collections.Counter(discovered_ids).items() if count > 1)
    missing_inventory = sorted(inventory.keys() - set(discovered_ids))
    profile_successful = (all(row["profile_successful"] for row in modules) and not changed and not missing_roots
                          and not duplicate_ids and not missing_inventory and totals["passed"] > 0)
    all_executed_passed = profile_successful and totals["passed"] == totals["tests_run"]
    # Legacy consumers must never interpret a cloud subset as the full gate.
    successful = profile_successful and totals["deferred"] == 0
    all_selected_passed = successful and all_executed_passed
    report = {
        "schema": "dulche-independence-software-qualification-v1",
        "started_utc": started, "finished_utc": utc(), "duration_seconds": round(time.monotonic() - began, 3),
        "python": sys.version, "platform": platform.platform(),
        "profile": args.profile, "profile_successful": profile_successful,
        "all_executed_tests_passed": all_executed_passed,
        "selected_software_tests_successful": successful,
        "all_selected_software_tests_passed": all_selected_passed,
        "require_all": args.require_all, "effective_require_all": require_all,
        "missing_source_roots": missing_roots,
        "deferred_inventory": [{"id": identity, **value} for identity, value in sorted(inventory.items())],
        "undiscovered_inventory_ids": missing_inventory,
        "deferred_cases": [case for row in modules for case in row["cases"] if case["status"] == "deferred"],
        "duplicate_test_ids": duplicate_ids,
        "complete_independence_qualified": False, "real_hardware_qualified": False,
        "storage_fixture": {"explicit_runner_override_gib": args.mock_storage_gib,
                            "target": "Patch point jobs.shutil.disk_usage (shared shutil module), test execution only",
                            "production_limits_changed": False,
                            "note": "Individual suites also declare their own deterministic resource fixtures."},
        "boundaries": {
            "exercised": "CPU protocol and control-path tests with temporary state and mocked model/training backends",
            "not_qualified": ["Real ALORA updates or model quality", "RTX/V100 heterogeneous training or inference",
                              "Real thermal, VRAM and CUDA behavior", "Installed systemd service/reboot recovery",
                              "Native Spaces/Build/Train UI", "Any skipped transport or environment-dependent test"],
            "unimplemented_in_current_training_facade": ["Objective-specific ALORA derivation and automatic independent evaluation are not yet qualified end to end",
                                                         "Multi-GPU training admission"],
            "skip_policy": ("Cloud defers only the exact inventory. Every executed case must pass; any unlisted skip or failure fails this profile."
                            if args.profile == "cloud" else
                            "Existing suite skips are retained and reported; skipped checks are not qualified. --require-all refuses skips."),
            "deferral_policy": "Deferred cases are not executed, passed or qualified. Run the full profile on a capable native host to qualify them.",
        },
        "counts": {key: totals[key] for key in ("tests_discovered", "tests_run", "deferred", "passed", "failed", "error", "skipped",
                                               "expected_failure", "unexpected_success")},
        "modules": modules, "source_scope": [str(root.relative_to(REPO)) for root in SOURCE_ROOTS],
        "source_sha256": before, "changed_during_run": changed,
        "changed_source_sha256_after": {path: after.get(path) for path in changed},
    }
    if args.report:
        args.report.parent.mkdir(parents=True, exist_ok=True)
        args.report.write_text(json.dumps(report, indent=2, allow_nan=False) + "\n", encoding="utf-8")
    print(json.dumps({"profile": args.profile, "profile_successful": profile_successful,
                      "all_executed_tests_passed": all_executed_passed,
                      "selected_software_tests_successful": successful,
                      "all_selected_software_tests_passed": all_selected_passed, "counts": report["counts"],
                      "changed_during_run": changed, "real_hardware_qualified": False,
                      "report": str(args.report) if args.report else None}))
    return 0 if profile_successful else 1


if __name__ == "__main__":
    raise SystemExit(main())
