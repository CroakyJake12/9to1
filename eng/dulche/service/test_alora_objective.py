"""Software-only objective derivation/profile-policy tests; no real training.

Pinned fake model bytes and immutable donor skeletons exercise derivation. The
real profiler, corpus custody parser, workflow owner and admission resolver are
used where possible. Native tensor arithmetic and real GPU eligibility are not
claimed by these fixtures.
"""
import copy
import json
import os
import subprocess
from pathlib import Path
import sys
import unittest
from unittest import mock

import alora_backend as backend
import alora_objective as objective
import test_alora_backend as fixtures
import training_jobs

training_jobs.custody_path()
from alora.profile import ActivationProfiler
from alora.candidate_import import CorpusPolicy, import_reviewed
from alora.data import CATEGORIES, TrainingDataset
import alora.test_candidate_import as import_fixtures


class PolicyTests(unittest.TestCase):
    setUp = import_fixtures.ReviewedImportTests.setUp
    pin = import_fixtures.ReviewedImportTests.pin

    def policy(self):
        authority = self.pin("policy-authorization.json", {"schema": "software-fixture-policy"})
        identity = {"id": "fixture-explicit-policy", "authorization": authority}
        def verify(pin):
            if json.loads(Path(pin["path"]).read_text()) != {"schema": "software-fixture-policy"}:
                raise ValueError("Policy authority differs")
        return CorpusPolicy(identity, tuple(CATEGORIES), verify,
                            lambda counts: None, TrainingDataset)

    def run_import(self, policy):
        pin = self.pin(self.request.name, self.req)
        return import_reviewed(self.request, request_sha256=pin["sha256"], output=self.output,
                               _tokenizer_loader=lambda *_: import_fixtures.FixtureTokenizer(),
                               corpus_policy=policy)

    def test_explicit_policy_identity_is_retained_with_actual_token_custody(self):
        policy = self.policy()
        self.req["corpus_policy"] = policy.identity
        result = self.run_import(policy)
        self.assertEqual(result["corpus_policy"], policy.identity)
        dataset = TrainingDataset(Path(result["manifest_path"]), self.output,
            expected_sha256=result["manifest_sha256"], purpose="software_test_only", vocab_size=256, max_tokens=64)
        self.assertEqual(len(list(dataset.rows())), 1)
        self.assertFalse(result["training_started"])

    def test_default_caller_cannot_silently_apply_another_policy(self):
        self.req["corpus_policy"] = self.policy().identity
        with self.assertRaisesRegex(ValueError, "explicitly"):
            self.run_import(None)
        self.assertFalse(self.output.exists())

    def test_cross_policy_identity_and_changed_authority_are_refused(self):
        policy = self.policy()
        self.req["corpus_policy"] = {**policy.identity, "id": "another-policy"}
        with self.assertRaisesRegex(ValueError, "differs"):
            self.run_import(policy)
        self.req["corpus_policy"] = policy.identity
        Path(policy.identity["authorization"]["path"]).write_text("{}")
        with self.assertRaises(ValueError):
            self.run_import(policy)
        self.assertFalse(self.output.exists())

    def test_policy_cannot_make_reserved_same_mentor_eval_independent(self):
        policy = self.policy()
        self.req["corpus_policy"] = policy.identity
        self.req["sources"][1]["author"] = self.req["mentor"]
        with self.assertRaisesRegex(ValueError, "independently"):
            self.run_import(policy)
        self.assertFalse(self.output.exists())


class DerivationTests(fixtures.Fixture):
    def profile(self):
        source = ActivationProfiler({"layer": 3}, base_model_sha256="a"*64)
        source.bind_dataset({"manifest_sha256":"1"*64,"dataset_sha256":"2"*64,
                             "purpose":"software_test_only","format":"alora-pretokenized-jsonl-v1"})
        source.record("layer","coding","fixture-sample",[[1]],[[1.0]],[True])
        record = source.to_record()
        return record, fixtures.write(self.root/"real-profiler.json",record)

    def test_transfer_keeps_actual_routing_and_selection_and_reports_no_new_observations(self):
        source, pin = self.profile()
        target = {**source["source_dataset"],"manifest_sha256":"3"*64,"dataset_sha256":"4"*64}
        record, receipt = objective.transfer_profile(pin,target,profiler=ActivationProfiler,experts_per_layer=1)
        self.assertEqual(record["observations"],source["observations"])
        self.assertEqual(record["layers"],source["layers"])
        self.assertEqual(record["source_dataset"],target)
        self.assertFalse(receipt["fresh_activation_observations"])
        self.assertEqual(receipt["fresh_observations"],0)
        self.assertTrue(receipt["selection_unchanged"])
        self.assertEqual(ActivationProfiler.from_record(record,expected_sha256=record["sha256"]).select(1,False),
                         {"layer":(1,)})

    def test_transfer_rejects_changed_source_and_empty_new_selection(self):
        source, pin = self.profile()
        Path(pin["path"]).write_text("{}")
        with self.assertRaisesRegex(ValueError,"Pinned input"):
            objective.transfer_profile(pin,source["source_dataset"],profiler=ActivationProfiler,experts_per_layer=1)

    def derive(self, *, extra_evaluation=None, automatic_quality=None):
        result = self.prepare()
        template = backend.document(backend.pin(result["deployment"]))
        record, profile_pin = self.profile()
        target = {**record["source_dataset"],"manifest_sha256":template["dataset"]["manifest"]["sha256"]}
        profile, proof = objective.transfer_profile(profile_pin,target,profiler=ActivationProfiler,experts_per_layer=1)
        identity = "a"*32
        saved = {"schema":"train-objective-v1","id":identity,"state":"prepared",
                 "training_setup":{"backend_id":backend.BACKEND,"reviewer_model":"fixture-reviewer",
                    "starting_artifact":{"kind":"checkpoint","sha256":template["recovered_backend"]["checkpoint"]["sha256"]}}}
        if automatic_quality is not None:
            saved["reviewed_import"] = {"automatic_quality": automatic_quality}
        op = fixtures.write(self.root/"objective.json",saved)
        imported = {"schema":"alora-reviewed-import-receipt-v1","purpose":"real_training",
            "objective_id":identity,"objective_record_sha256":op["sha256"],"reviewer":"fixture-reviewer",
            "manifest_sha256":template["dataset"]["manifest"]["sha256"],"dataset_sha256":"4"*64,
            "vocab_size":248320,"max_tokens":512,"corpus_policy":{"id":objective.POLICY,"authorization":template["pilot"]},
            "custody_bytes_verified":True}
        gate = self.root/"gate"
        evaluator = fixtures.write(gate,b"#!/bin/sh\nexit 99\n")
        gate.chmod(0o700)
        evaluation = {"validation_id":"validation","heldout_id":"heldout",
                      "required_checks":["independent-behavior"],"target_cycles":2,"max_cycles":2,
                      "gate_executable":evaluator}
        evaluation.update(extra_evaluation or {})
        req = fixtures.write(self.root/"derive-request.json",{"schema":objective.REQUEST,"id":"objective-derived",
            "template":result["deployment"],"objective":op,"importer":fixtures.write(self.root/"converter.py",b"# fixture"),
            "evaluation":evaluation})
        derived = objective.derive_bundle(template,result["deployment"],identifier="objective-derived",
            objective_pin=op,imported=imported,dataset_root=self.root/"dataset",profile=profile,
            profile_receipt=proof,evaluation=evaluation,request_pin=req,output=self.root/"derived")
        return result, derived

    def test_derived_bundle_is_acyclic_and_retains_native_runtime_and_checkpoint(self):
        original, result = self.derive()
        spec = backend.verify_deployment(result["deployment"]["path"],result["deployment"]["sha256"])
        source = backend.document(backend.pin(original["deployment"]))
        self.assertEqual(spec["python"],source["python"])
        self.assertEqual(spec["recovered_backend"]["checkpoint"]["sha256"],
                         source["recovered_backend"]["checkpoint"]["sha256"])
        workflow = backend.document(backend.pin(result["workflow"]))
        binding = next(p for p in workflow["inputs"] if Path(p["path"]).name=="train-binding.json")
        doc = backend.document(backend.pin(binding))
        self.assertEqual(doc["deployment"],result["deployment"]["path"])
        self.assertIn(result["deployment"],workflow["inputs"])
        proof = backend.document(backend.pin(doc["profile_provenance"]["receipt"]))
        self.assertFalse(proof["fresh_activation_observations"])
        self.assertEqual(proof["origin_profile"]["path"],str(self.root/"derived/inputs/origin-profile.json"))
        # The original frozen bundle and its admission receipt remain valid.
        backend.verify_deployment(original["deployment"]["path"],original["deployment"]["sha256"])

    def test_derived_local_quality_keeps_live_permission_and_receipt_pins(self):
        permission = fixtures.write(self.root/"permission.json", {"fixture": "permitted"})
        receipt = fixtures.write(self.root/"quality.json", {"fixture": "accepted"})
        authority = {"schema": "train-local-quality-authority-v1", "template": permission, "receipt": receipt}
        _, result = self.derive(automatic_quality=authority)
        spec = backend.verify_deployment(result["deployment"]["path"], result["deployment"]["sha256"])
        workflow = backend.document(backend.pin(result["workflow"]))
        for pin in (permission, receipt):
            self.assertIn(pin, spec["deployment"]["sources"])
            self.assertIn(pin, workflow["inputs"])
        Path(permission["path"]).write_text("revoked")
        with self.assertRaisesRegex(ValueError, "Pinned input"):
            backend.verify_deployment(result["deployment"]["path"], result["deployment"]["sha256"])

    def test_derived_evaluation_preserves_pinned_projection_root_and_explicit_resource_mode(self):
        projection = fixtures.write(self.root/"evaluation/manifest.json",{
            "purpose":"software_test_only","files":[{"path":"validation.jsonl"}]})
        source = fixtures.write(self.root/"evaluation/validation.jsonl",b"software metadata fixture")
        extra = {"validation_benchmark":projection,"gate_resource_mode":"exclusive-cpu-v1",
                 "gate_timeout_seconds":600,"heldout_pending":True}
        _,result = self.derive(extra_evaluation=extra)
        spec = backend.verify_deployment(result["deployment"]["path"],result["deployment"]["sha256"])
        binding = backend.document(backend.pin(spec["recovered_backend"]["objective_binding"]))
        for key,value in extra.items():
            self.assertEqual(binding["evaluation"][key],value)
        reference = binding["evaluation"]["validation_benchmark"]
        self.assertEqual(Path(reference["path"]).parent / "validation.jsonl",Path(source["path"]))
        self.assertIn(projection,spec["deployment"]["sources"])

    def test_incompatible_starting_adapter_is_not_silently_converted(self):
        original = self.prepare()
        spec = backend.document(backend.pin(original["deployment"]))
        record, profile_pin = self.profile()
        profile, proof = objective.transfer_profile(profile_pin,record["source_dataset"],
                            profiler=ActivationProfiler,experts_per_layer=1)
        op=fixtures.write(self.root/"wrong-objective.json",{"id":"a"*32,"training_setup":{
            "backend_id":backend.BACKEND,"reviewer_model":"reviewer",
            "starting_artifact":{"kind":"adapter","sha256":"9"*64}}})
        imported={"manifest_sha256":spec["dataset"]["manifest"]["sha256"],"max_tokens":512,"vocab_size":248320,
                  "reviewer":"reviewer","corpus_policy":{"id":objective.POLICY,"authorization":spec["pilot"]}}
        gate=fixtures.write(self.root/"gate",b"#!/bin/sh\nexit 99\n")
        req=fixtures.write(self.root/"req.json",{})
        with self.assertRaisesRegex(ValueError,"setup differs"):
            objective.derive_bundle(spec,original["deployment"],identifier="wrong-adapter",
                objective_pin=op,imported=imported,dataset_root=self.root/"dataset",profile=profile,
                profile_receipt=proof,evaluation={"gate_executable":gate},request_pin=req,output=self.root/"bad-derived")
        self.assertFalse((self.root/"bad-derived/import.json").exists())

    def test_derived_template_reuse_is_rejected_before_any_second_output(self):
        original, result = self.derive()
        template = backend.verify_deployment(result["deployment"]["path"],result["deployment"]["sha256"])
        with self.assertRaisesRegex(ValueError,"cross-objective derived-template reuse"):
            objective.derive_bundle(template,result["deployment"],identifier="second-objective",
                objective_pin=None,imported=None,dataset_root=None,profile=None,
                profile_receipt=None,evaluation=None,request_pin=None,output=self.root/"second")
        self.assertFalse((self.root/"second").exists())
        request = backend.document((self.root/"derive-request.json").read_bytes())
        request["template"] = result["deployment"]
        pin = fixtures.write(self.root/"second-request.json",request)
        with self.assertRaisesRegex(ValueError,"cross-objective derived-template reuse"):
            objective.prepare_converter(pin,self.root/"second-command")
        self.assertFalse((self.root/"second-command").exists())

    def test_importer_executes_verified_bytes_when_file_changes_after_pin(self):
        marker = self.root/"unexpected-execution"
        source = self.root/"pinned-importer.py"
        original = b"from .data import CATEGORIES\nVALUE='verified'\n"
        pin = fixtures.write(source,original)
        original_pin = backend.pin
        def swap_after_pin(ref, *args, **kwargs):
            raw = original_pin(ref,*args,**kwargs)
            if ref == pin:
                source.write_text("from pathlib import Path\nPath("+repr(str(marker))+").touch()\nVALUE='replacement'\n")
            return raw
        with mock.patch.dict(sys.modules), mock.patch.object(backend,"pin",side_effect=swap_after_pin):
            module = objective.load_importer(pin)
        self.assertEqual(module.VALUE,"verified")
        self.assertEqual(module.__package__,"alora")
        self.assertEqual(module.CATEGORIES,CATEGORIES)
        self.assertFalse(marker.exists())

    def test_converter_bootstrap_refuses_source_drift_before_import(self):
        original, derived = self.derive()
        request = {"path":str(self.root/"derive-request.json"),
                   "sha256":backend.digest((self.root/"derive-request.json").read_bytes())}
        command = objective.prepare_converter(request,self.root/"command")
        script = Path(command["executable"]["path"])
        compile(script.read_text(),str(script),"exec")
        source = self.root/"command/alora_objective.py"
        source.chmod(0o600)
        marker = self.root/"unexpected-import"
        source.write_text("from pathlib import Path\nPath("+repr(str(marker))+").write_text('unsafe')\n")
        result = subprocess.run([sys.executable,str(script)],capture_output=True,text=True,timeout=10)
        self.assertNotEqual(result.returncode,0)
        self.assertIn("Frozen conversion source changed",result.stderr)
        self.assertFalse(marker.exists())
        self.assertFalse((self.root/"command/result").exists())

    def test_converter_bootstrap_rejects_symlink_parent_before_source_import(self):
        self.derive()
        request = {"path":str(self.root/"derive-request.json"),
                   "sha256":backend.digest((self.root/"derive-request.json").read_bytes())}
        command = objective.prepare_converter(request,self.root/"command")
        (self.root/"command").rename(self.root/"moved-command")
        (self.root/"command").symlink_to(self.root/"moved-command",target_is_directory=True)
        result = subprocess.run([sys.executable,command["executable"]["path"]],
                                capture_output=True,text=True,timeout=10)
        self.assertNotEqual(result.returncode,0)
        self.assertIn("NotADirectoryError",result.stderr)
        self.assertFalse((self.root/"moved-command/result").exists())

    def test_template_authority_reconstructs_exact_program_and_all_command_fields(self):
        self.derive()
        request = {"path":str(self.root/"derive-request.json"),
                   "sha256":backend.digest((self.root/"derive-request.json").read_bytes())}
        authority = objective.converter_sources()
        root = self.root/"command"
        expected = objective.prepare_converter(request, root)
        self.assertEqual(expected, objective.verify_converter(request, root, authority))
        command = root/"command.json"
        original = command.read_bytes()
        value = backend.document(original)
        value["cpu_seconds"] = 121
        command.chmod(0o600); command.write_bytes(backend.canonical(value))
        with self.assertRaisesRegex(ValueError, "contract differs"):
            objective.verify_converter(request, root, authority)
        command.write_bytes(original)
        executable = root/"convert"
        executable.chmod(0o700); executable.write_text("#!/usr/bin/python3\nraise SystemExit(0)\n")
        value["executable"]["sha256"] = backend.digest(executable.read_bytes())
        command.write_bytes(backend.canonical(value))
        with self.assertRaisesRegex(ValueError, "Pinned input"):
            objective.verify_converter(request, root, authority)

    def test_template_authority_rejects_replaced_source_with_rehashed_metadata(self):
        self.derive()
        request = {"path":str(self.root/"derive-request.json"),
                   "sha256":backend.digest((self.root/"derive-request.json").read_bytes())}
        root = self.root/"command"
        objective.prepare_converter(request, root)
        authority = objective.converter_sources()
        source = root/"alora_objective.py"
        source.chmod(0o600); source.write_text("# changed converter\n")
        with self.assertRaisesRegex(ValueError, "Pinned input"):
            objective.verify_converter(request, root, authority)

    def test_converter_preparation_refuses_unpinned_importer_before_output(self):
        self.derive()
        request = {"path":str(self.root/"derive-request.json"),
                   "sha256":backend.digest((self.root/"derive-request.json").read_bytes())}
        (self.root/"converter.py").write_text("# changed")
        with self.assertRaisesRegex(ValueError,"Pinned input"):
            objective.prepare_converter(request,self.root/"command")
        self.assertFalse((self.root/"command").exists())


if __name__ == "__main__":
    unittest.main()
