"""Real file/prefix custody and fixed-hook CPU fixtures; no native model arithmetic."""
import copy
import hashlib
import io
import json
from pathlib import Path
import tempfile
import types
import unittest
from unittest import mock

import alora_backend as backend
import alora_cpu_reference
import alora_evaluation as contract
import alora_evaluation_progress as progress
import alora_evaluation_worker as worker
import test_alora_backend as donor_fixture


def write(path, value):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    raw = value if isinstance(value, bytes) else backend.canonical(value)
    if path.exists():
        path.chmod(0o600)
    path.write_bytes(raw)
    return {"path": str(path), "sha256": backend.digest(raw)}


class Fixture(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.state = self.root/"state"
        self.state.mkdir()
        self.spec_pin = write(self.root/"deployment.json", {"fixture": True})
        self.runtime = {"venv_root": str(self.root/"venv"),
                        "python": write(self.root/"venv/bin/python", b"fixture interpreter"),
                        "pyvenv_cfg": write(self.root/"venv/pyvenv.cfg", b"fixture environment"),
                        "distribution_lock": write(self.root/"distributions.json", {"fixture": "1"})}
        self.native = b"# synthetic native source, never a model\n"
        self.patch = mock.patch.object(contract, "NATIVE_SHA", backend.digest(self.native))
        self.patch.start(); self.addCleanup(self.patch.stop)
        dispatch = {"functions": ["original_cpu_fixture"],
                    "sources": {"original": {"original": write(self.root/"model.py", b"# fixture\n")}}}
        patch = mock.patch.object(alora_cpu_reference, "verify", return_value=(dispatch, {}))
        patch.start(); self.addCleanup(patch.stop)
        self.config = self.configuration(self.root/"current")
        self.previous_config = self.configuration(self.root/"previous")
        self.previous_pin = write(self.root/"previous/evaluator.json", self.previous_config)
        executable = write(self.root/"previous/evaluate", contract.launcher_source(
            self.runtime, self.previous_config["sources"], self.previous_pin))
        self.folder = self.state/"training/cycles/old-cycle/gates/0000-baseline"
        self.request = {"schema": "dulche-cycle-gate-v1", "cycle": "old-cycle",
                        "request_id": "request1", "stage": "baseline", "round": 0,
                        "workflow": "workflow1", "workflow_sha256": "1"*64,
                        "benchmark_sha256": "2"*64}
        request = write(self.folder/"request.json", self.request)
        self.resources = {"schema": "dulche-gate-resource-owner-v1", "owner": "gate-request1",
                          "request_id": "request1", "request_sha256": request["sha256"],
                          "phase": "restored", "process_stop_verified": True,
                          "process": {"pid": 123, "starttime_ticks": 456},
                          "settlement_observation": {"verified": True, "process_gone": True,
                                                     "cgroup_empty": True}}
        resources = write(self.folder/"resources.json", self.resources)
        plan = {"workflow": "workflow1", "gate_executable": executable}
        self.plan_pin = write(self.root/"original-plan.json", plan)
        self.cycle_path = self.folder.parent.parent/"cycle.json"
        write(self.cycle_path, {"id": "old-cycle", "plan": plan,
              "plan_sha256": self.plan_pin["sha256"], "workflow_sha256": "1"*64})
        self.adapter = write(self.folder/"native-request1-0/candidate/adapter.safetensors", b"exact fixture tensors")
        self.checkpoint = {"path": str(self.root/"checkpoint"), "sha256": "3"*64,
                           "native_updates": 466}
        self.rows = [{"id": "r"+str(i), "input_ids": [1, 2, 3+i], "attention_mask": [1, 1, 1],
                      "labels": [-100, 2, 3+i]} for i in range(3)]
        split = write(self.root/"validation.jsonl", b"fixture rows supplied separately")
        self.expected = {"split": "validation", "sample_ids": ["r0", "r1", "r2"], "file": split}
        self.split_pin = {**split, "total_rows": 3}
        self.report = {"phase": "failed", "device": "cpu", "evaluation_mode": "trained",
                       "allow_concurrent_cpu": False, "adapter_integrity_verified": True,
                       "adapter_load_verified": True, "adapter_sha256": self.adapter["sha256"],
                       "checkpoint_sha256": self.checkpoint["sha256"], "spec_sha256": self.spec_pin["sha256"],
                       "identity": {"exact": "training identity"}, "loader": {"exact": "native loader"},
                       "tool_sha256": contract.NATIVE_SHA, "split": "validation", "split_pin": self.split_pin,
                       "source_checkpoint_optimizer_updates": 466, "optimizer_updates": 466,
                       "adapter_tensor_count": 192, "scores": {"trained": [
                           {"id": "r0", "loss": 2.0, "supervised_tokens": 2}]}}
        self.result_path = self.folder/"native-request1-0/candidate/native/result.json"
        result = write(self.result_path, self.report)
        self.origin = {"configuration": self.previous_pin, "plan": self.plan_pin, "request": request,
                       "resources": resources, "result": result}
        self.policy = {"schema": progress.CONTINUATION, "origin": self.origin}

    def configuration(self, root):
        names = ["alora_backend.py", "alora_backend_worker.py", "alora_cpu_reference.py",
                 "alora_evaluation_progress.py", "alora_evaluation.py", "alora_evaluation_worker.py"]
        return {"schema": contract.CONFIG, "id": "fixture", "root": str(root),
                "state_directory": str(self.state), "api_socket": str(self.root/"api.sock"),
                "runtime": self.runtime, "native_evaluator": write(root/"native.py", self.native),
                "sources": [write(root/name, ("# fixture "+name+"\n").encode()) for name in names],
                "cpu_reference_dispatch": write(root/"dispatch.json", {"fixture": True}),
                "max_rows": 3, "max_wall_seconds": 300, "gate_resource_mode": contract.MODE,
                "required_checks": list(contract.CHECKS), "execution_device": "cpu",
                "promotion_policy": "manual", "scope": contract.SCOPE}

    def prepare(self, name="continuation"):
        return progress.prepare_continuation(self.policy, self.config, self.spec_pin, self.root/name)

    def rewrite_result(self, update):
        value = copy.deepcopy(self.report); update(value)
        self.origin["result"] = write(self.result_path, value)
        return value

    def controller(self, reference=None):
        config = copy.deepcopy(self.config)
        if reference is not None:
            config["validation_continuation"] = reference
        lease = types.SimpleNamespace(gate={**self.request, "cycle": "new-cycle"}, check=mock.Mock())
        spec = {"limits": {"ram_mib": 49152, "min_free_ram_mib": 16384}}
        return progress.Progress(config, spec, self.spec_pin, self.checkpoint,
                                 self.adapter, self.expected, lease)


class ContinuationTests(Fixture):
    def test_exact_prior_progress_producer_remains_eligible_after_bookkeeping_repair(self):
        self.assertEqual(progress.PREVIOUS_PROGRESS,
                         "06262b171e6c8ba9fe08a746e5a816e6ff8237208f5623968075ecb4e3e9e9df")
        previous = self.previous_config["sources"][3]
        current = self.config["sources"][3]
        current.update(write(current["path"], b"# repaired progress fixture\n"))
        self.assertNotEqual(previous["sha256"], current["sha256"])
        with mock.patch.object(progress, "PREVIOUS_PROGRESS", previous["sha256"]):
            reference = self.prepare()
            value, retained, _ = progress.verify_continuation(reference, self.config, self.spec_pin)
        self.assertEqual(value["origin"], self.origin)
        self.assertEqual(retained, self.report)

    def test_foreign_rehashed_progress_producer_cannot_use_the_predecessor_allowance(self):
        prior = self.previous_config["sources"][3]
        admitted = prior["sha256"]
        prior.update(write(prior["path"], b"# foreign rehashed progress producer\n"))
        self.previous_pin.update(write(self.previous_pin["path"], self.previous_config))
        with mock.patch.object(progress, "PREVIOUS_PROGRESS", admitted), \
                self.assertRaisesRegex(ValueError, "continuation bridge changed"):
            self.prepare()
        self.assertFalse((self.root/"continuation").exists())

    def test_exact_prior_helper_does_not_authorize_a_changed_evaluator_pair(self):
        prior = self.previous_config["sources"][3]
        changed = self.previous_config["sources"][4]
        changed.update(write(changed["path"], b"# foreign evaluator contract\n"))
        self.previous_pin.update(write(self.previous_pin["path"], self.previous_config))
        with mock.patch.object(progress, "PREVIOUS_PROGRESS", prior["sha256"]), \
                self.assertRaisesRegex(ValueError, "reviewed prefix producer"):
            self.prepare()
        self.assertFalse((self.root/"continuation").exists())

    def formatted_plan(self):
        # Cycle.create uses the exact original plan file digest, independently
        # of its stored parsed plan. Exercise the real producer's file digest.
        from training_jobs import digest
        cycle = _doc({"path": str(self.cycle_path),
                      "sha256": backend.digest(self.cycle_path.read_bytes())})
        cycle["plan"].update(id="old-cycle", objective="Retain café measurements",
                             gate_timeout_seconds=600, heldout_pending=True)
        raw = (json.dumps(cycle["plan"], indent=2, ensure_ascii=False)+"\n").encode("utf-8")
        self.origin["plan"] = write(self.plan_pin["path"], raw)
        cycle["plan_sha256"] = digest(self.plan_pin["path"])
        write(self.cycle_path, cycle)
        self.assertEqual(cycle["plan_sha256"], self.origin["plan"]["sha256"])
        self.assertNotEqual(cycle["plan_sha256"], backend.digest(backend.canonical(cycle["plan"])))
        return cycle, raw

    def test_formatted_original_plan_preserves_raw_and_parsed_cycle_identities(self):
        self.formatted_plan()
        self.formatted_origin()
        reference = self.prepare()
        value, _, _ = progress.verify_continuation(reference, self.config, self.spec_pin)
        self.assertEqual(value["origin"]["plan"], self.origin["plan"])
        self.assertEqual(self.controller(reference).prefix(self.report, self.rows, self.split_pin),
                         self.report["scores"]["trained"])

    def test_rehashed_plan_field_changes_refuse_the_retained_source_authority(self):
        cycle, _ = self.formatted_plan()
        for field, value in (("objective", "Foreign objective"),
                             ("gate_timeout_seconds", 601), ("heldout_pending", False)):
            changed = {**cycle["plan"], field: value}
            self.origin["plan"] = write(self.plan_pin["path"], changed)
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, "source plan"):
                self.prepare(field)
            self.assertFalse((self.root/field).exists())

    def test_persisted_plan_cannot_change_meaning_or_value_types(self):
        cycle, _ = self.formatted_plan()
        for value in (False, 1):
            changed = copy.deepcopy(cycle)
            changed["plan"]["heldout_pending"] = value
            write(self.cycle_path, changed)
            with self.subTest(value=value), self.assertRaisesRegex(ValueError, "source plan"):
                self.prepare()
            self.assertFalse((self.root/"continuation").exists())

    def test_original_plan_raw_drift_refuses_even_with_unchanged_parsed_fields(self):
        _, raw = self.formatted_plan()
        Path(self.plan_pin["path"]).write_bytes(raw+b" ")
        with self.assertRaisesRegex(ValueError, "Pinned input"):
            self.prepare()
        self.assertFalse((self.root/"continuation").exists())

    def test_missing_original_plan_pin_cannot_downgrade_the_contract(self):
        self.origin.pop("plan")
        with self.assertRaises(ValueError):
            self.prepare()
        self.assertFalse((self.root/"continuation").exists())

    def formatted_origin(self):
        # Match the actual gate owner: pretty-printed file bytes are pinned
        # separately from TrainingJobs' canonical parsed-request digest.
        from training_jobs import canonical_digest
        self.request.update(objective="Retain the exact café validation objective",
                            resource_models=["local-cpu-mentor"], stop_generation=3,
                            gate_resource_mode="exclusive-cpu-v1",
                            resource_window_owner="gate-request1",
                            evaluation_deadline_epoch=1795871288.225524)
        raw = (json.dumps(self.request, indent=2, ensure_ascii=False)+"\n").encode("utf-8")
        self.origin["request"] = write(self.folder/"request.json", raw)
        self.resources["request_sha256"] = canonical_digest(self.request)
        self.origin["resources"] = write(self.folder/"resources.json", self.resources)
        self.assertNotEqual(self.origin["request"]["sha256"], self.resources["request_sha256"])
        return raw

    def test_formatted_request_uses_actual_owner_canonical_digest_and_exact_raw_pin(self):
        self.formatted_origin()
        reference = self.prepare()
        _, _, request = progress.verify_continuation(reference, self.config, self.spec_pin)
        self.assertEqual(request, self.request)
        self.assertEqual(self.controller(reference).prefix(self.report, self.rows, self.split_pin),
                         self.report["scores"]["trained"])

    def test_rehashed_request_mutation_does_not_match_original_canonical_owner(self):
        self.formatted_origin()
        for field, replacement in (("objective", "Substitute objective"), ("stop_generation", 4),
                                   ("resource_models", ["foreign-model"]),
                                   ("evaluation_deadline_epoch", 1795872288.225524)):
            changed = {**self.request, field: replacement}
            self.origin["request"] = write(self.folder/"request.json",
                (json.dumps(changed, indent=2, ensure_ascii=False)+"\n").encode())
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, "settled"):
                self.prepare(field)
            self.assertFalse((self.root/field).exists())

    def test_raw_file_digest_cannot_substitute_for_owner_canonical_request_digest(self):
        self.formatted_origin()
        self.resources["request_sha256"] = self.origin["request"]["sha256"]
        self.origin["resources"] = write(self.folder/"resources.json", self.resources)
        with self.assertRaisesRegex(ValueError, "settled"):
            self.prepare()
        self.assertFalse((self.root/"continuation").exists())

    def test_unchanged_parsed_request_still_requires_the_original_raw_file_pin(self):
        raw = self.formatted_origin()
        Path(self.origin["request"]["path"]).write_bytes(raw+b" ")
        with self.assertRaisesRegex(ValueError, "Pinned input"):
            self.prepare()
        self.assertFalse((self.root/"continuation").exists())

    def test_private_retained_prefix_binds_old_process_and_same_complete_split(self):
        reference = self.prepare()
        value, report, request = progress.verify_continuation(reference, self.config, self.spec_pin)
        self.assertEqual(value["generation"], 1)
        owner = self.controller(reference)
        prefix = owner.prefix(self.report, self.rows, self.split_pin)
        self.assertEqual(prefix, self.report["scores"]["trained"])
        prefix[0]["loss"] = 99
        self.assertEqual(self.report["scores"]["trained"][0]["loss"], 2)
        self.assertEqual(owner.evidence()["retained_rows"], 1)
        self.assertFalse(owner.evidence()["final_held_out_reused"])
        self.assertEqual(request["cycle"], "old-cycle")

    def test_unknown_old_owner_or_live_descendant_never_becomes_a_prefix(self):
        for key in ("process_gone", "cgroup_empty", "verified"):
            value = copy.deepcopy(self.resources)
            value["settlement_observation"][key] = False
            self.origin["resources"] = write(self.folder/"resources.json", value)
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, "settled"):
                self.prepare(key)
            self.assertFalse((self.root/key).exists())

    def test_prior_configuration_must_be_the_actual_cycle_executable(self):
        cycle = backend.document(backend.read_regular(self.cycle_path))
        cycle["plan"]["gate_executable"]["sha256"] = "0"*64
        cycle["plan_sha256"] = backend.digest(backend.canonical(cycle["plan"]))
        write(self.cycle_path, cycle)
        with self.assertRaisesRegex(ValueError, "authorize"):
            self.prepare()

    def test_changed_source_bootstrap_or_retained_adapter_refuses_before_output(self):
        for target in (Path(self.previous_config["sources"][0]["path"]),
                       Path(self.previous_config["root"])/"evaluate",
                       Path(self.adapter["path"])):
            before = target.read_bytes()
            target.write_bytes(before+b"\nchanged")
            with self.subTest(path=target.name), self.assertRaisesRegex(ValueError, "Pinned input"):
                self.prepare()
            target.write_bytes(before)
            self.assertFalse((self.root/"continuation").exists())

    def test_numerical_semantics_and_unreviewed_bridge_pair_refuse(self):
        # Keep metadata honestly rehashed: a different valid file is still not
        # the prior numerical authority selected by the current configuration.
        changed = self.previous_config["sources"][2]
        changed.update(write(changed["path"], b"# different CPU dispatch bridge"))
        self.previous_pin.update(write(self.previous_pin["path"], self.previous_config))
        with self.assertRaisesRegex(ValueError, "semantics"):
            self.prepare()

    def test_wrong_checkpoint_adapter_workflow_stage_or_deployment_refuses(self):
        reference = self.prepare()
        for kind in ("checkpoint", "adapter", "workflow", "deployment"):
            owner = self.controller(reference)
            if kind == "checkpoint": owner.checkpoint = {**self.checkpoint, "sha256": "a"*64}
            if kind == "adapter": owner.adapter = {**self.adapter, "sha256": "a"*64}
            if kind == "workflow": owner.lease.gate["workflow_sha256"] = "a"*64
            if kind == "deployment": owner.spec_pin = {**self.spec_pin, "sha256": "a"*64}
            with self.subTest(kind=kind), self.assertRaises(ValueError):
                owner.prefix(self.report, self.rows, self.split_pin)

    def test_later_cycle_reviews_and_final_holdout_never_receive_the_old_prefix(self):
        reference = self.prepare()
        for stage, number in (("review", 1), ("baseline", 1), ("final", 1)):
            owner = self.controller(reference)
            owner.lease.gate.update(stage=stage, round=number)
            owner.checkpoint = {**self.checkpoint, "sha256": "a"*64}
            if stage == "final":
                owner.expected = {**self.expected, "split": "final_held_out"}
            self.assertEqual(owner.prefix(self.report, self.rows, self.split_pin), [])
            self.assertEqual(owner.evidence()["retained_rows"], 0)
            self.assertFalse(owner.evidence()["final_held_out_reused"])

    def test_final_report_cannot_be_imported_as_validation_prefix(self):
        value = {**self.request, "stage": "final"}
        self.origin["request"] = write(self.folder/"request.json", value)
        with self.assertRaisesRegex(ValueError, "final-held-out"):
            self.prepare()

    def test_retained_input_changes_and_generation_bound_refuse(self):
        reference = self.prepare()
        value = _doc(reference)
        write(value["retained_result"]["path"], {})
        with self.assertRaisesRegex(ValueError, "Pinned input"):
            progress.verify_continuation(reference, self.config)
        self.rewrite_result(lambda report: report.update(
            evaluation_progress={"continuation_generation": 8}))
        with self.assertRaisesRegex(ValueError, "bound"):
            self.prepare("ninth")
        self.assertFalse((self.root/"ninth").exists())

    def test_gaps_duplicates_nonfinite_counts_reordered_or_truncated_splits_refuse(self):
        variants = []
        for modify in (
            lambda v: v["scores"]["trained"][0].update(id="r1"),
            lambda v: v["scores"]["trained"].append(v["scores"]["trained"][0]),
            lambda v: v["scores"]["trained"][0].update(loss=float("nan")),
            lambda v: v["scores"]["trained"][0].update(loss=True),
            lambda v: v["scores"]["trained"][0].update(supervised_tokens=1),
            lambda v: v.update(loader={"changed": True}),
            lambda v: v.update(identity={"changed": True}),
            lambda v: v.update(adapter_sha256="0"*64),
        ):
            previous = copy.deepcopy(self.report); modify(previous); variants.append(previous)
        for previous in variants:
            with self.subTest(previous=previous), self.assertRaises(ValueError):
                progress.validate_prefix(previous, self.report, self.rows,
                                         self.split_pin, self.expected, 3)
        for rows in (self.rows[1:], list(reversed(self.rows))):
            with self.assertRaisesRegex(ValueError, "complete ordered"):
                progress.validate_prefix(self.report, self.report, rows, self.split_pin, self.expected, 3)
        with self.assertRaisesRegex(ValueError, "validation"):
            progress.validate_prefix(self.report, self.report, self.rows, self.split_pin,
                                     {**self.expected, "split": "final_held_out"}, 3)

    def test_stop_is_checked_before_and_after_expensive_prefix_verification(self):
        reference = self.prepare()
        owner = self.controller(reference)
        owner.lease.check.side_effect = [None, ValueError("global Stop")]
        with self.assertRaisesRegex(ValueError, "Stop"):
            owner.prefix(self.report, self.rows, self.split_pin)


def _doc(reference):
    return backend.document(backend.pin(reference))


FAKE_CACHE = b"""
class DecodedSliceCache:
    def __init__(self, store, **settings):
        self.store, self.settings, self.original = store, settings, store._decode_slice
        self.bound = lambda: 'exact verified cache fixture'
        self.stats = {'fixture': True}
    def install(self):
        self.store._decode_slice = self.bound
    def uninstall(self):
        if self.store._decode_slice is not self.bound:
            raise RuntimeError('foreign hook')
        self.store._decode_slice = self.original
"""


class CacheTests(Fixture):
    def cache(self):
        source = write(self.root/"bundle/trainer/performance/decoded_cache.py", FAKE_CACHE)
        patch = mock.patch.object(progress, "CACHE_SHA", source["sha256"])
        patch.start(); self.addCleanup(patch.stop)
        self.cache_spec = {"deployment": {"root": str(self.root/"bundle"), "sources": [source]},
                           "limits": {"ram_mib": 49152, "min_free_ram_mib": 16384}}
        self.cache_pin = progress.prepare_cache({"schema": progress.CACHE}, self.cache_spec, self.root/"cache")
        owner = self.controller()
        owner.spec = self.cache_spec; owner.config["cpu_decoded_cache"] = self.cache_pin
        Store = type("FixtureStore", (), {"__module__": "alora.gguf_store",
            "_decode_slice": lambda self: "original fixture", "stats": {"reads": 0}})
        self.store = Store()
        return owner

    def test_original_safeguards_exact_hook_install_and_restoration(self):
        owner = self.cache()
        original = self.store._decode_slice
        owner.install(self.store)
        self.assertEqual(owner.cache.settings, progress.SETTINGS)
        self.assertEqual(self.store._decode_slice(), "exact verified cache fixture")
        with self.assertRaisesRegex(ValueError, "twice"):
            owner.install(self.store)
        owner.close()
        self.assertEqual(self.store._decode_slice, original)
        self.assertIsNone(owner.cache)

    def test_budget_change_missing_source_and_replaced_bytes_are_refused(self):
        owner = self.cache()
        value = _doc(self.cache_pin)
        value["settings"]["expert_bytes"] += 1
        changed = write(self.root/"cache/cache.json", value)
        with self.assertRaisesRegex(ValueError, "safeguards"):
            progress.verify_cache(changed, self.cache_spec)
        self.cache_spec["deployment"]["sources"] = []
        with self.assertRaisesRegex(ValueError, "exact original"):
            progress.prepare_cache({"schema": progress.CACHE}, self.cache_spec, self.root/"other")

    def test_verified_source_bytes_execute_even_if_source_is_replaced_after_read(self):
        owner = self.cache()
        original_verify = progress.verify_cache
        def verify(*args):
            value, raw = original_verify(*args)
            write(value["retained"]["path"], b"raise RuntimeError('replacement executed')")
            return value, raw
        with mock.patch.object(progress, "verify_cache", side_effect=verify):
            owner.install(self.store)
        self.assertEqual(self.store._decode_slice(), "exact verified cache fixture")
        owner.close()

    def test_foreign_hook_is_never_overwritten_and_stricter_profile_refuses(self):
        owner = self.cache()
        self.store._decode_slice = lambda: "foreign"
        with self.assertRaisesRegex(ValueError, "foreign"):
            owner.install(self.store)
        self.assertEqual(self.store._decode_slice(), "foreign")
        self.cache_spec["limits"]["ram_mib"] = 1024
        with self.assertRaisesRegex(ValueError, "tighter"):
            progress.verify_cache(self.cache_pin, self.cache_spec)
        with self.assertRaisesRegex(ValueError, "tighter"):
            progress.prepare_cache({"schema": progress.CACHE}, self.cache_spec, self.root/"tighter")
        self.assertFalse((self.root/"tighter").exists())

    def test_same_exact_cache_in_derived_bundle_keeps_original_authority(self):
        self.cache()
        source = write(self.root/"derived/trainer/performance/decoded_cache.py", FAKE_CACHE)
        derived = {**self.cache_spec, "deployment": {
            "root": str(self.root/"derived"), "sources": [source]}}
        _, raw = progress.verify_cache(self.cache_pin, derived)
        self.assertEqual(raw, FAKE_CACHE)

    def test_lease_loss_after_install_still_allows_owned_hook_cleanup(self):
        owner = self.cache()
        original = self.store._decode_slice
        owner.lease.check.side_effect = [None, ValueError("lease lost")]
        with self.assertRaisesRegex(ValueError, "lease lost"):
            owner.install(self.store)
        owner.close()
        self.assertEqual(self.store._decode_slice, original)


NATIVE_LOOP = """
def evaluate(weights, rows, report, split_pin, args):
    try:
        guard.trimmer, trim_provenance = residency_trimmer(weights)
        if True:
            if True:
                first_mode = 'trained'
                scores = {first_mode: []}
                def score_rows(mode):
                    for row in rows[len(scores[mode]):]:
                        guard()
                        loss = compute_loss(row)
                        scores[mode].append({'id': row['id'], 'loss': loss,
                                            'supervised_tokens': sum(i != -100 for i in row['labels'][1:])})
                        save(phase='evaluating', split=args.split, split_pin=split_pin, scores=scores)
                score_rows(first_mode)
                aggregates = {mode: sum(r['loss'] * r['supervised_tokens'] for r in items) /
                              sum(r['supervised_tokens'] for r in items) for mode, items in scores.items()}
                save(phase='evaluated', token_weighted_cross_entropy=aggregates,
                     evaluation_scope='Pinned raw-source text continuation loss')
                save(phase='complete', cuda_initialized=False, original_input_unchanged=True)
                return report
    finally:
        pass
"""


class InstrumentationTests(Fixture):
    def run_native_fixture(self, owner, loss):
        # The real native report has no split or scores until save() publishes
        # them. Do not repair its result in the test after the loop returns.
        current = {key: copy.deepcopy(value) for key, value in self.report.items()
                   if key not in ("scores", "split", "split_pin", "evaluation_progress")}
        current["phase"] = "adapter_loaded"
        publications = []
        def save(**values):
            current.update(values)
            publications.append(copy.deepcopy(current))
        namespace = {"install_evaluation_cache": owner.install,
                     "resume_evaluation_prefix": owner.prefix,
                     "evaluation_row_started": owner.row_started,
                     "evaluation_row_completed": owner.row_completed,
                     "compute_loss": loss, "residency_trimmer": lambda _: (None, {}), "save": save}
        class Guard:
            def __call__(self): pass
        namespace["guard"] = Guard()
        exec(compile(progress.instrument(NATIVE_LOOP), "<fixed-native-loop-fixture>", "exec"), namespace)
        result = namespace["evaluate"](types.SimpleNamespace(stats={}), self.rows, current,
                                        self.split_pin, types.SimpleNamespace(split="validation"))
        return result, publications

    def test_complete_eight_row_prefix_publishes_actual_result_without_any_forward(self):
        self.rows = [{"id": "r"+str(i), "input_ids": [1]+[2]*(i+1),
                      "attention_mask": [1]*(i+2), "labels": [-100]+[2]*(i+1)}
                     for i in range(8)]
        self.expected["sample_ids"] = [row["id"] for row in self.rows]
        self.split_pin["total_rows"] = 8
        self.config["max_rows"] = 8
        self.report.update(phase="complete", split_pin=copy.deepcopy(self.split_pin),
                           evaluation_progress={"continuation_generation": 1},
                           scores={"trained": [{"id": "r"+str(i), "loss": (i+1)/2,
                                                "supervised_tokens": i+1} for i in range(8)]})
        self.origin["result"] = write(self.result_path, self.report)
        reference = self.prepare()
        owner = self.controller(reference)
        forwards = mock.Mock(side_effect=AssertionError("Complete prefix must not run a forward"))
        actual, publications = self.run_native_fixture(owner, forwards)
        forwards.assert_not_called()
        self.assertEqual(actual["split"], "validation")
        self.assertEqual(actual["split_pin"], self.split_pin)
        self.assertEqual(actual["scores"], self.report["scores"])
        self.assertEqual(publications[0]["scores"], self.report["scores"])
        self.assertEqual(publications[0]["phase"], "evaluating")
        measured = contract.native_result(actual, self.expected, self.checkpoint,
                                          self.spec_pin, self.adapter, 8)
        self.assertEqual(measured, {"rows": 8, "supervised_tokens": 36, "loss": 102/36})
        evidence = owner.evidence()
        self.assertEqual((evidence["retained_rows"], evidence["new_completed_rows"],
                          evidence["continuation_generation"]), (8, 0, 2))
        self.assertFalse(evidence["final_held_out_reused"])
        owner.close()

    def test_retained_and_new_rows_recompute_one_full_aggregate_without_replay(self):
        reference = self.prepare()
        owner = self.controller(reference)
        observed = []
        def loss(row):
            observed.append(row["id"])
            return {"r1": 3.0, "r2": 4.0}[row["id"]]
        completed, publications = self.run_native_fixture(owner, loss)
        self.assertEqual(observed, ["r1", "r2"])
        self.assertEqual([row["id"] for row in completed["scores"]["trained"]], ["r0", "r1", "r2"])
        self.assertEqual([len(value["scores"]["trained"]) for value in publications[:3]], [1, 2, 3])
        result = contract.native_result(completed, self.expected, self.checkpoint, self.spec_pin, self.adapter, 3)
        self.assertEqual(result, {"loss": 3.0, "rows": 3, "supervised_tokens": 6})
        self.assertEqual(owner.evidence()["new_completed_rows"], 2)
        owner.close()

    def test_changed_native_anchor_refuses_and_progress_cannot_hide_duplicate_rows(self):
        with self.assertRaisesRegex(ValueError, "anchor"):
            progress.instrument(NATIVE_LOOP.replace("scores = {first_mode: []}", "scores = {}"))
        owner = self.controller()
        owner.row_started("trained", "r0")
        with self.assertRaisesRegex(ValueError, "concurrent"):
            owner.row_started("trained", "r1")
        with self.assertRaisesRegex(ValueError, "identity"):
            owner.row_completed("trained", "r1")


class PreparationIntegrationTests(donor_fixture.Fixture):
    def test_opt_in_freezes_exact_cache_and_helper_without_registering_or_launching(self):
        cache_name = "trainer/performance/decoded_cache.py"
        source = write(self.donor/cache_name, FAKE_CACHE)
        self.critical[cache_name] = self.req["source_files"][cache_name] = source["sha256"]
        recipe = _doc(self.req["recipe"])
        recipe["limits"].update(ram_mib=49152, min_free_ram_mib=16384)
        self.req["recipe"] = write(self.root/"recipe.json", recipe)
        self.patch(mock.patch.object(backend, "KNOWN_RECIPE", self.req["recipe"]["sha256"]))
        self.update_request()
        imported = self.prepare()
        native = write(self.root/"native.py", b"# no native arithmetic in this fixture\n")
        request = write(self.root/"evaluator-request.json", {
            "schema": contract.REQUEST, "id": "cache-fixture", "runtime_template": imported["deployment"],
            "native_evaluator": native, "state_directory": str(self.root/"state"),
            "api_socket": str(self.root/"api.sock"), "max_rows": 8, "max_wall_seconds": 60,
            "cpu_decoded_cache": {"schema": progress.CACHE}})
        with mock.patch.object(contract, "NATIVE_SHA", native["sha256"]), \
             mock.patch.object(progress, "CACHE_SHA", source["sha256"]):
            result = contract.prepare(request, self.root/"evaluator")
            config = contract.configuration(result["contract"])
            source_pins = {Path(p["path"]).name: p for p in config["sources"]}
            self.assertIn("alora_evaluation_progress.py", source_pins)
            self.assertEqual(backend.pin(source_pins["alora_evaluation_progress.py"]),
                             Path(progress.__file__).read_bytes())
            self.assertEqual(progress.verify_cache(config["cpu_decoded_cache"])[1], FAKE_CACHE)
            self.assertFalse(result["registered"])
            self.assertFalse(result["model_execution_performed"])
            self.assertFalse(result["gpu_qualified"])
            self.assertEqual(config["promotion_policy"], "manual")
            self.assertEqual(backend.pin(result["gate_executable"]),
                             contract.launcher_source(config["runtime"], config["sources"], result["contract"]))
            write(source_pins["alora_evaluation_progress.py"]["path"], b"# replaced helper\n")
            with self.assertRaisesRegex(ValueError, "changed"):
                contract.configuration(result["contract"])


class WorkerLifecycleTests(Fixture):
    def test_worker_retains_progress_and_restores_cache_and_lock_after_native_failure(self):
        owner = CacheTests.cache(self)
        config = owner.config
        config.pop("cpu_reference_dispatch")
        config["max_wall_seconds"] = 60
        lease = owner.lease
        lease.deadline, lease.clock = 60, lambda: 0
        output = self.root/"worker"
        spec = {**self.cache_spec, "recovered_backend": {"global_lock": {"fixture": True}}}
        native = types.SimpleNamespace(ResourceGuard=type("Guard", (), {}),
                                       atomic_json=lambda path, value: write(path, value))
        original = self.store._decode_slice
        lock = io.BytesIO()
        def evaluate(_):
            native.acquire_shared_lock()
            native.install_evaluation_cache(self.store)
            self.assertEqual(self.store._decode_slice(), "exact verified cache fixture")
            native.atomic_json(output/"native/result.json", self.report)
            raise RuntimeError("native row interrupted")
        native.main = evaluate
        with mock.patch.object(worker, "load_checkpoint", return_value=({"identity": {}}, {})), \
             mock.patch.object(worker, "export_adapter", return_value=(self.adapter, self.adapter)), \
             mock.patch.object(worker, "open_shared_lock", return_value=lock), \
             mock.patch.object(worker, "compile_native", return_value=(native, {})) as compiled:
            with self.assertRaisesRegex(RuntimeError, "native row interrupted"):
                worker.evaluate_one(config, spec, self.spec_pin, self.checkpoint,
                                    {**self.expected, "projection": None}, output, lease, {})
        self.assertIs(compiled.call_args.kwargs["progress"], True)
        self.assertTrue(lock.closed)
        self.assertEqual(self.store._decode_slice, original)
        retained = backend.document(backend.read_regular(output/"native/result.json"))
        self.assertEqual(retained["scores"], self.report["scores"])
        self.assertEqual(retained["evaluation_progress"]["decoded_cache"], {"fixture": True})


if __name__ == "__main__":
    unittest.main()
