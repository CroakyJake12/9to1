"""CPU contract fixtures, not native model evaluation or GPU qualification.

Real bounded files, artifact identities, SQLite Stop history, locks, pinned-byte
imports and existing Cycle receipt validation are exercised. Native tensors/model
arithmetic are mocked explicitly; no user's corpus or original environment is read.
"""
from __future__ import annotations

import ast
import copy
import importlib
import json
import math
import os
from pathlib import Path
import sqlite3
import sys
import tempfile
import types
import unittest
from unittest import mock

import alora_backend as backend
import alora_evaluation as contract
import alora_evaluation_worker as worker
import test_alora_backend as donor_fixture
import training_cycle


def write(path, value):
    return donor_fixture.write(path, value)


EXECUTION = {"pid":123,"starttime_ticks":456,"process_stop_verified":False}


NATIVE = b"""from pathlib import Path
def main(run_dir, lock_name, identity, checkpoint_sha, spec):
    lock = (run_dir / lock_name).open('a+')
    if identity['dataset_manifest_sha256'] != spec['dataset']['manifest']['sha256'] or identity['profile_sha256'] != spec['profile_record_sha256']:
        raise ValueError('Checkpoint belongs to a different dataset/profile')
    return lock

def rows(path, entry):
    raw = path.read_bytes()
    return raw

def verify_loader(model, expected_loader):
    for key in ('source_identity', 'config_sha256', 'execution_config_sha256',
                'native_modeling_sha256', 'native_configuration_sha256',
                'backend_source_sha256', 'native_class', 'transformers_version',
                'dtype', 'chunk_rows'):
        if model.alora_loader_report.get(key) != expected_loader.get(key):
            raise ValueError(f'Inference backend differs from the trained checkpoint: {key}')
"""


class Files(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.root = Path(temp.name)
        self.addCleanup(temp.cleanup)
        self.state = self.root / "state"
        self.state.mkdir()
        self.config = {"state_directory":str(self.state),"api_socket":str(self.root/"api.sock")}
        self.seed = write(self.root/"seed.snapshot", b"CPU fixture seed")
        self.candidate = write(self.root/"candidate.snapshot", b"CPU fixture candidate")
        self.spec_pin = write(self.root/"deployment.json", {"purpose":"software_test_only"})
        self.adapter = write(self.root/"adapter.safetensors", b"CPU fixture adapter")
        files = []
        for split, prefix in (("train","t"),("validation","v"),("final_held_out","f")):
            path = self.root/"dataset"/(split+".jsonl")
            ref = write(path, ("synthetic contract fixture "+split).encode())
            files.append({"split":split,"path":path.name,"sha256":ref["sha256"],
                          "size_bytes":path.stat().st_size,
                          "samples":[{"id":prefix+str(i),"sha256":str(i)*64} for i in (1,2)]})
        self.manifest = {"schema":1,"purpose":"software_test_only","files":files}
        self.dataset_pin = write(self.root/"dataset/manifest.json", self.manifest)
        self.spec = {"dataset":{"manifest":self.dataset_pin,"root":str(self.root/"dataset"),
                                "max_tokens":512,"vocab_size":248320},
                     "recovered_backend":{"checkpoint":{**self.seed,"steps":466}}}
        self.gate = {"schema":"dulche-cycle-gate-v1","cycle":"test-cycle","request_id":"request1",
                     "stage":"baseline","round":0,"workflow":"test-workflow","workflow_sha256":"1"*64,
                     "mentor":"mentor","objective":"Software contract fixture",
                     "benchmark_id":"development","benchmark_sha256":self.split_digest("validation"),
                     "checkpoint":None,"best_score":None,"required_checks":list(contract.CHECKS),
                     "resource_window_owner":"gate-request1","resource_models":["mentor","target"],
                     "stop_generation":3,"evaluation_deadline_epoch":200}
        self.folder = self.state/"training/cycles/test-cycle/gates/0000-baseline"
        self.folder.mkdir(parents=True)

    def split_digest(self, split):
        return backend.digest(backend.canonical(sorted(
            row["sha256"] for row in self.manifest["files"] if row["split"] == split)))

    def final_projection(self):
        evidence = write(self.root/"sealed/source-evidence.json", {"independent_source":"separate-fixture-owner"})
        row = copy.deepcopy(self.manifest["files"][2])
        projection = {"schema":"alora-evaluation-projection-v1","purpose":"evaluation_only",
                      "format":"fixture-tokenized","training_use_authorized":False,
                      "training_dataset_manifest":self.dataset_pin,"vocab_size":248320,
                      "max_tokens":512,"tokenizer_pins":contract.TOKENIZER_PINS,
                      "source_evidence":evidence,"files":[row]}
        original = write(self.root/"sealed/manifest.json", projection)
        retained = write(self.folder.parent.parent/"artifacts"/original["sha256"], backend.pin(original))
        custody = write(self.root/"custody.json", {"cycle":self.gate["cycle"],"previously_unseen":True,
                        "independent_source":"separate-fixture-owner","benchmark_id":"sealed-final",
                        "artifact":original})
        self.gate.update(stage="final",benchmark_id="sealed-final",benchmark_sha256=original["sha256"],
                         benchmark_artifact=retained,heldout_custody=custody)
        return projection,original,retained,custody

    def report(self):
        expected = contract.benchmark(self.gate,self.spec,32)
        checkpoint = {**self.seed,"native_updates":466,"steps":0,"kind":"imported-seed"}
        report = {"phase":"complete","device":"cpu","cuda_initialized":False,
                  "original_input_unchanged":True,"adapter_load_verified":True,
                  "adapter_integrity_verified":True,"evaluation_mode":"trained",
                  "tool_sha256":contract.NATIVE_SHA,"checkpoint_sha256":self.seed["sha256"],
                  "adapter_sha256":self.adapter["sha256"],"source_checkpoint_optimizer_updates":466,
                  "spec_sha256":self.spec_pin["sha256"],"split":"validation",
                  "split_pin":{**expected["file"],"total_rows":2},
                  "scores":{"trained":[{"id":"v1","loss":4.0,"supervised_tokens":2},
                                        {"id":"v2","loss":2.0,"supervised_tokens":6}]},
                  "token_weighted_cross_entropy":{"trained":2.5}}
        return report,expected,checkpoint

    def measure(self, report, expected, checkpoint):
        return contract.native_result(report,expected,checkpoint,self.spec_pin,self.adapter,32)


class BenchmarkTests(Files):
    def test_native_split_is_complete_and_bound_to_current_manifest(self):
        expected = contract.benchmark(self.gate,self.spec,2)
        self.assertEqual(expected["sample_ids"],["v1","v2"])
        self.assertFalse(expected["previously_unseen"])
        with self.assertRaisesRegex(ValueError,"bound|count"):
            contract.benchmark(self.gate,self.spec,1)
        self.gate["benchmark_sha256"] = "0"*64
        with self.assertRaisesRegex(ValueError,"bind"):
            contract.benchmark(self.gate,self.spec,32)

    def test_final_without_independent_custody_never_claims_unseen(self):
        self.gate["stage"] = "final"
        with self.assertRaisesRegex(ValueError,"custody"):
            contract.benchmark(self.gate,self.spec,32)

    def test_preserved_projection_uses_identical_original_custody_root(self):
        _,original,retained,custody = self.final_projection()
        expected = contract.benchmark(self.gate,self.spec,32)
        self.assertEqual(expected["projection"],original)
        self.assertEqual(expected["retained_projection"],retained)
        self.assertEqual(expected["custody"],custody)
        self.assertEqual(Path(expected["file"]["path"]).parent, self.root/"sealed")
        self.assertTrue(expected["previously_unseen"])
        self.assertFalse(Path(expected["file"]["path"]).exists(),
                         "Admission reads metadata only; no synthetic dataset is consumed here")

    def test_final_attestation_cannot_reuse_training_or_development_bytes(self):
        projection,original,_,_ = self.final_projection()
        projection["files"][0]["sha256"] = self.manifest["files"][1]["sha256"]
        changed = write(Path(original["path"]),projection)
        custody = write(self.root/"custody2.json", {"cycle":self.gate["cycle"],"previously_unseen":True,
            "independent_source":"separate-fixture-owner","benchmark_id":"sealed-final","artifact":changed})
        self.gate.update(benchmark_artifact=changed,benchmark_sha256=changed["sha256"],heldout_custody=custody)
        with self.assertRaisesRegex(ValueError,"reuse"):
            contract.benchmark(self.gate,self.spec,32)

    def test_final_attestation_rejects_mentor_origin_or_changed_projection(self):
        _,original,retained,custody = self.final_projection()
        value = backend.document(backend.pin(custody))
        value["independent_source"] = self.gate["mentor"]
        self.gate["heldout_custody"] = write(self.root/"bad-custody.json",value)
        with self.assertRaisesRegex(ValueError,"custody"):
            contract.benchmark(self.gate,self.spec,32)
        self.gate["heldout_custody"] = custody
        Path(original["path"]).write_bytes(b"changed after reservation")
        with self.assertRaisesRegex(ValueError,"changed"):
            contract.benchmark(self.gate,self.spec,32)

    def test_projection_from_old_training_dataset_is_not_relabelled(self):
        projection,original,_,_ = self.final_projection()
        projection["training_dataset_manifest"] = {**self.dataset_pin,"sha256":"0"*64}
        changed = write(Path(original["path"]),projection)
        self.gate.update(stage="baseline",benchmark_artifact=changed,benchmark_sha256=changed["sha256"])
        with self.assertRaisesRegex(ValueError,"current dataset"):
            contract.benchmark(self.gate,self.spec,32)

    def test_metadata_admission_does_not_consume_source_evidence_before_final_marker(self):
        _,_,_,_ = self.final_projection()
        observed = []
        pin = backend.pin
        def record(ref,*args):
            observed.append(ref["path"])
            return pin(ref,*args)
        with mock.patch.object(backend,"pin",side_effect=record):
            expected = contract.benchmark(self.gate,self.spec,32)
        self.assertNotIn(expected["source_evidence"]["path"],observed)


class ResultTests(Files):
    def test_full_split_loss_is_recomputed_and_order_does_not_change_identity(self):
        report,expected,checkpoint = self.report()
        report["scores"]["trained"].reverse()
        measured = self.measure(report,expected,checkpoint)
        self.assertEqual(measured,{"loss":2.5,"rows":2,"supervised_tokens":8})

    def test_missing_duplicate_nonfinite_and_wrong_aggregate_are_rejected(self):
        report,expected,checkpoint = self.report()
        variants = []
        bad = copy.deepcopy(report); bad["scores"]["trained"].pop(); variants.append(bad)
        bad = copy.deepcopy(report); bad["scores"]["trained"][1]["id"]="v1"; variants.append(bad)
        bad = copy.deepcopy(report); bad["scores"]["trained"][0]["loss"]=float("nan"); variants.append(bad)
        bad = copy.deepcopy(report); bad["scores"]["trained"][0]["supervised_tokens"]=True; variants.append(bad)
        bad = copy.deepcopy(report); bad["token_weighted_cross_entropy"]["trained"]=2.6; variants.append(bad)
        for bad in variants:
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                self.measure(bad,expected,checkpoint)

    def test_different_checkpoint_device_source_and_partial_result_are_rejected(self):
        report,expected,checkpoint = self.report()
        for key,value in (("phase","evaluated"),("cuda_initialized",True),("device","cuda:0"),
                          ("tool_sha256","0"*64),("checkpoint_sha256","0"*64),
                          ("source_checkpoint_optimizer_updates",467),("original_input_unchanged",False)):
            with self.subTest(key=key),self.assertRaises(ValueError):
                self.measure({**report,key:value},expected,checkpoint)

    def test_real_cycle_accepts_correlated_receipts_without_claiming_mentor_or_hardware_review(self):
        measured = {"loss":2.5,"rows":2,"supervised_tokens":8}
        evidence,context = write(self.root/"evidence.json",{"fixture":True}),write(self.root/"context.json",{"fixture":True})
        receipt = contract.receipt(self.gate,measured,{},evidence,context,execution=EXECUTION)
        owner = object.__new__(training_cycle.Cycle)
        owner.preserve = lambda pin: pin
        checked = owner.check_receipt({},self.gate,receipt)
        self.assertEqual(checked["score"],-2.5)
        self.assertIsNone(receipt["checks"]["source_specific_no_regression"])
        self.assertFalse(receipt["mentor_review_performed"])
        self.assertEqual(receipt["promotion_policy"],"manual")
        self.gate.update(stage="review",checkpoint=self.candidate,best_score=-2.6,optimizer_updates_expected=2)
        proof = {"updates":2,"optimizer_state_sha256":"1"*64,
                 "parameter_before_sha256":"2"*64,"parameter_after_sha256":"3"*64}
        receipt = contract.receipt(self.gate,measured,proof,evidence,context,execution=EXECUTION)
        self.assertTrue(owner.check_receipt({},self.gate,receipt)["all_passed"])
        self.assertEqual(receipt["decision"],"continue")
        receipt = contract.receipt(self.gate,{**measured,"loss":2.7},proof,evidence,context,execution=EXECUTION)
        self.assertFalse(owner.check_receipt({},self.gate,receipt)["all_passed"])
        self.assertEqual(receipt["decision"],"rollback")

    def test_candidate_change_and_same_sealed_final_baseline_are_mandatory(self):
        evidence,context = self.spec_pin,self.dataset_pin
        self.gate.update(stage="review",checkpoint=self.candidate,best_score=-2.6,optimizer_updates_expected=2)
        proof = {"updates":2,"optimizer_state_sha256":"1"*64,
                 "parameter_before_sha256":"2"*64,"parameter_after_sha256":"2"*64}
        with self.assertRaisesRegex(ValueError,"parameter change"):
            contract.receipt(self.gate,{"loss":2.5},proof,evidence,context,execution=EXECUTION)
        self.gate["stage"]="final"
        with self.assertRaisesRegex(ValueError,"SAME"):
            contract.receipt(self.gate,{"loss":2.5},proof,evidence,context,execution=EXECUTION)
        with self.assertRaisesRegex(ValueError,"custody"):
            contract.receipt(self.gate,{"loss":2.5},proof,evidence,context,execution=EXECUTION,final_baseline=2.6)
        result = contract.receipt(self.gate,{"loss":2.5,"heldout_custody_verified":True},
                                  proof,evidence,context,execution=EXECUTION,final_baseline=2.6)
        self.assertTrue(result["heldout_previously_unseen"])
        self.assertTrue(result["checks"]["source_specific_no_regression"])
        self.assertNotIn("mentor_context",result)


class LeaseTests(Files):
    def setUp(self):
        super().setUp()
        self.now = 100
        self.stop = (False,3)
        self.window = {"owner":"gate-request1","phase":"held","release_valid":True,
                       "models":[{"id":"mentor","prior_state":"loaded","release":{"release_verified":True}},
                                 {"id":"target","prior_state":"unloaded"}]}
        self.lease = worker.Lease(self.config,self.gate,self.folder,clock=lambda:self.now,
                                 window=lambda _:self.window,stopped=lambda _:self.stop)

    def test_live_window_requires_exact_owner_and_actual_release(self):
        self.lease.check(force=True)
        original = copy.deepcopy(self.window)
        for change in ({"owner":"another-gate"},{"release_valid":False},
                       {"direct_inference_waiting":True},{"broker_inference_waiting":True},
                       {"models":[original["models"][0],original["models"][0]]}):
            self.window = {**original,**change}
            with self.subTest(change=change),self.assertRaises(ValueError):
                self.lease.check(force=True)
        self.window = copy.deepcopy(original)
        self.window["models"][0]["release"] = None
        with self.assertRaisesRegex(ValueError,"release"):
            self.lease.check(force=True)

    def test_stop_then_clear_and_explicit_pause_or_expired_deadline_remain_fenced(self):
        self.stop = (False,4)
        with self.assertRaisesRegex(ValueError,"stopped"): self.lease.check(force=True)
        self.stop = (False,3)
        self.now = 200
        with self.assertRaisesRegex(ValueError,"deadline"): self.lease.check(force=True)
        self.now = 100
        write(self.folder.parent.parent/"pause.json",{})
        with self.assertRaisesRegex(ValueError,"paused"): self.lease.check(force=True)

    def test_sqlite_stop_observation_is_read_only_and_typed(self):
        path = self.state/"service.sqlite3"
        with sqlite3.connect(path) as db:
            db.execute("CREATE TABLE config(k TEXT PRIMARY KEY,value TEXT NOT NULL)")
            db.executemany("INSERT INTO config VALUES(?,?)",[("stop_all","false"),("stop_generation","7")])
        self.assertEqual(worker.stop_state(self.state),(False,7))
        with sqlite3.connect(path) as db:
            db.execute("UPDATE config SET value='true' WHERE k='stop_generation'")
        with self.assertRaisesRegex(ValueError,"invalid"):
            worker.stop_state(self.state)
        alias = self.root/"alias"; alias.mkdir(); (alias/"service.sqlite3").symlink_to(path)
        with self.assertRaisesRegex(ValueError,"owner"):
            worker.stop_state(alias)

    def test_concurrent_stage_owner_cannot_publish_same_evaluation(self):
        with worker._owned_stage_lock(self.folder):
            with self.assertRaises(BlockingIOError):
                worker._owned_stage_lock(self.folder)
        with worker._owned_stage_lock(self.folder):
            pass


class SourceCustodyTests(Files):
    def test_native_repairs_consume_exact_reviewed_bytes(self):
        source = write(self.root/"native.py",NATIVE)
        with mock.patch.object(contract,"NATIVE_SHA",source["sha256"]):
            module,proof = worker.compile_native(NATIVE,source["path"])
            lease = object()
            module.acquire_shared_lock = lambda: lease
            received = []
            module.validate_checkpoint_identity = lambda *args: received.append(args)
            identity, spec = {"untouched":"source history"},{"untouched":"new evaluation dataset"}
            self.assertIs(module.main(None,None,identity,"c"*64,spec),lease)
            self.assertEqual(received,[(identity,"c"*64,spec)])
            self.assertFalse(proof["model_math_changed"])
            self.assertEqual(len(proof["repairs"]),4)
            module.read_evaluation_bytes = lambda path, entry: b"verified fixture bytes"
            self.assertEqual(module.rows(None,None),b"verified fixture bytes")
            with self.assertRaisesRegex(ValueError,"Unreviewed"):
                worker.compile_native(NATIVE+b"\n# changed",source["path"])
        self.assertEqual(Path(source["path"]).read_bytes(),NATIVE)

    def test_frozen_donor_import_executes_verified_bytes_after_source_path_changes(self):
        root = self.root/"bundle"
        package = write(root/"trainer/source/alora/__init__.py",b"# synthetic package\n")
        original = write(root/"trainer/source/alora/observed.py",b"value='reviewed bytes'\n")
        # The real gate is an isolated -I process. Remove only fixture-module
        # names within a restoring context so a combined suite's native profile
        # imports are neither mistaken for this worker nor deleted globally.
        with mock.patch.dict(sys.modules):
            for name in list(sys.modules):
                if name == "alora" or name.startswith("alora."):
                    sys.modules.pop(name)
            finder = worker.FrozenSources({"deployment":{"root":str(root),"sources":[package,original]}})
            Path(original["path"]).write_bytes(b"raise RuntimeError('replacement code executed')\n")
            sys.meta_path.insert(0,finder)
            try:
                module = importlib.import_module("alora.observed")
                self.assertEqual(module.value,"reviewed bytes")
                with self.assertRaisesRegex(ImportError,"outside"):
                    importlib.import_module("alora.not_pinned")
            finally:
                sys.meta_path.remove(finder)

    def test_already_imported_foreign_module_is_refused(self):
        root = self.root/"bundle"
        package = write(root/"trainer/source/alora/__init__.py",b"# fixture\n")
        with mock.patch.dict(sys.modules,{"alora":types.ModuleType("alora")}):
            with self.assertRaisesRegex(ValueError,"foreign"):
                worker.FrozenSources({"deployment":{"root":str(root),"sources":[package]}})


class CheckpointOwnerTests(Files):
    def test_seed_and_native_counter_offsets_remain_explicit(self):
        candidate,parent = contract.selected_checkpoint(self.config,self.gate,{},self.spec)
        self.assertEqual(candidate["native_updates"],466)
        self.assertEqual(candidate["steps"],0)
        self.assertIsNone(parent)
        selected = {**self.candidate,"steps":2,"attempt":"a"*32}
        self.gate.update(stage="review",checkpoint=selected,attempt="a"*32,optimizer_updates_expected=2)
        cycle = {"active":{"checkpoint":selected,"attempt":"a"*32,"optimizer_updates":2,"parent":None}}
        candidate,parent = contract.selected_checkpoint(self.config,self.gate,cycle,self.spec)
        self.assertEqual(candidate["native_updates"],468)
        self.assertEqual(parent["native_updates"],466)
        self.assertEqual(parent["sha256"],self.seed["sha256"])

    def test_resume_parent_must_match_exact_owner_and_counter_delta(self):
        parent_id = "b"*32
        prior = {**self.seed,"steps":2}
        write(self.state/"training/jobs"/parent_id/"status.json",
              {"id":parent_id,"workflow":"test-workflow","checkpoint":prior})
        selected = {**self.candidate,"steps":4,"attempt":"a"*32}
        self.gate.update(stage="review",checkpoint=selected,attempt="a"*32,optimizer_updates_expected=2)
        cycle = {"active":{"checkpoint":selected,"attempt":"a"*32,"optimizer_updates":2,
                            "parent":parent_id,"prior_steps":2}}
        candidate,parent = contract.selected_checkpoint(self.config,self.gate,cycle,self.spec)
        self.assertEqual((candidate["native_updates"],parent["native_updates"]),(470,468))
        cycle["active"]["prior_steps"] = 3
        with self.assertRaisesRegex(ValueError,"parent"):
            contract.selected_checkpoint(self.config,self.gate,cycle,self.spec)



class OwnerTests(Files):
    def owner(self):
        executable = write(self.root/"gate",b"software fixture executable; never launched")
        self.gate["round"] = 0
        folder = self.state/"training/cycles/test-cycle/gates"/("0000-"+self.gate["stage"])
        folder.mkdir(exist_ok=True)
        request = write(folder/"request.json",self.gate)
        cycle = {"id":self.gate["cycle"],"phase":self.gate["stage"],
                 "workflow_sha256":self.gate["workflow_sha256"],
                 "plan":{"workflow":self.gate["workflow"],"mentor":self.gate["mentor"],
                         "gate_resource_mode":contract.MODE,"gate_executable":executable,
                         "models":self.gate["resource_models"]}}
        write(folder.parent.parent/"cycle.json",cycle)
        return Path(request["path"]),folder/"receipt.json",Path(executable["path"]),cycle

    def test_owner_documents_reject_wrong_stage_owner_paths_or_executable(self):
        request,receipt,executable,_ = self.owner()
        observed,_,folder = contract.owner_documents(self.config,request,receipt,executable)
        self.assertEqual(observed,self.gate)
        self.assertEqual(folder,request.parent)
        with self.assertRaisesRegex(ValueError,"exact existing Cycle"):
            contract.owner_documents(self.config,request,self.root/"escaped.json",executable)
        Path(executable).write_bytes(b"replacement")
        with self.assertRaisesRegex(ValueError,"differs"):
            contract.owner_documents(self.config,request,receipt,executable)


    def test_heldout_retry_survives_archival_but_rejects_an_adapted_candidate(self):
        self.final_projection()
        folder=self.state/"training/cycles/test-cycle/gates/0000-final"
        folder.mkdir()
        initial=worker.reserve_heldout(folder,self.gate,self.candidate,self.spec_pin,self.spec_pin)
        self.assertFalse(initial["same_candidate_retry"])
        retry=worker.reserve_heldout(folder,self.gate,self.candidate,self.spec_pin,self.spec_pin)
        self.assertTrue(retry["same_candidate_retry"])
        self.assertFalse(retry["fresh_unseen_assessment"])
        archive=folder.with_name(folder.name+"-attempt-"+self.gate["request_id"])
        folder.rename(archive)
        folder.mkdir()
        self.gate["request_id"]="request2"
        repeated=worker.reserve_heldout(folder,self.gate,self.candidate,self.spec_pin,self.spec_pin)
        self.assertTrue(repeated["same_candidate_retry"])
        self.assertFalse(repeated["fresh_unseen_assessment"])
        self.assertEqual(repeated["first_request_id"],"request1")
        current=backend.document(backend.pin(repeated["marker"]))
        self.assertEqual(current["prior"][0]["path"],str(archive/"heldout-consumption.json"))
        self.assertEqual(current["prior"][0]["sha256"],initial["marker"]["sha256"])
        changed={**self.candidate,"sha256":"9"*64}
        with self.assertRaisesRegex(ValueError,"another candidate"):
            worker.reserve_heldout(folder,self.gate,changed,self.spec_pin,self.spec_pin)

    def test_heldout_history_accepts_backend_opaque_traversal_descriptor(self):
        self.final_projection()
        folder=self.state/"training/cycles/test-cycle/gates/0000-final"
        folder.mkdir()
        directory=backend.directory
        calls=[]
        def opaque(path, *, readable=False):
            calls.append((Path(path),readable))
            if Path(path) == folder.parent and not readable:
                return os.open(path,os.O_PATH|os.O_DIRECTORY|os.O_NOFOLLOW|os.O_CLOEXEC)
            return directory(path,readable=readable)
        with mock.patch.object(backend,"directory",side_effect=opaque):
            result=worker.reserve_heldout(folder,self.gate,self.candidate,self.spec_pin,self.spec_pin)
        self.assertTrue(Path(result["marker"]["path"]).is_file())
        self.assertIn((folder.parent,False),calls)
        self.assertIn((folder,True),calls)

    def test_process_start_identity_is_real_but_never_self_attests_exit(self):
        identity = worker.process_identity()
        self.assertEqual(identity["pid"],os.getpid())
        self.assertGreater(identity["starttime_ticks"],0)
        self.assertFalse(identity["process_stop_verified"])

    def test_receipt_refuses_fabricated_process_settlement(self):
        with self.assertRaisesRegex(ValueError,"own exit"):
            contract.receipt(self.gate,{"loss":2.5},{},self.spec_pin,self.dataset_pin,
                             execution={**EXECUTION,"process_stop_verified":True})


class Tensor:
    """Tiny explicit CPU type fixture; no Torch import or arithmetic proof."""
    def __init__(self,values,*,shape=None,dtype="float32",device="cpu"):
        scalar = not isinstance(values,list)
        self.values = [values] if scalar else values
        self.shape = (() if scalar else (len(values),)) if shape is None else shape
        self.ndim = len(self.shape)
        self.dtype = dtype
        self.device = types.SimpleNamespace(type=device)
    def is_floating_point(self):
        return self.dtype.startswith("float")
    def item(self):
        if len(self.values) != 1: raise ValueError("not scalar")
        return self.values[0]
    def __lt__(self,other):
        return types.SimpleNamespace(any=lambda:any(value < other for value in self.values))


def fixture_finite(value):
    if isinstance(value,Tensor): return all(math.isfinite(x) for x in value.values)
    if isinstance(value,dict): return all(fixture_finite(x) for x in value.values())
    if isinstance(value,(tuple,list)): return all(fixture_finite(x) for x in value)
    return not isinstance(value,float) or math.isfinite(value)


def fixture_state_digest(value):
    def plain(item):
        if isinstance(item,Tensor): return {"data":item.values,"shape":item.shape,"dtype":item.dtype}
        if isinstance(item,dict): return {str(key):plain(val) for key,val in item.items()}
        if isinstance(item,list): return [plain(val) for val in item]
        return item
    return backend.digest(backend.canonical(plain(value)))


class SnapshotTests(Files):
    def setUp(self):
        super().setUp()
        self.profile = types.SimpleNamespace(base_model_sha256="b"*64,
            select=lambda budget,require_all_categories:{"layer":[0,1]})
        self.spec.update(settings={"experts_per_layer":2,"rank":1,"alpha":2},
                         profile_record_sha256="c"*64)
        self.checkpoint = {**self.candidate,"native_updates":468,"steps":2,"kind":"supervised-candidate"}
        self.snapshot = {"schema":1,"kind":"alora-training","purpose":"real_training","failed":False,
            "updates":468,"cursor":468,
            "identity":{"base_model_sha256":"b"*64,"expert_budget_per_layer":2,
                        "dataset_manifest_sha256":self.dataset_pin["sha256"],"profile_sha256":"c"*64,
                        "plan":{"layer":{"experts":[0,1],"rank":1,"alpha":2}},
                        "parameter_order":["layer.a"]},
            "adapters":{"layer.a":Tensor([1.0,2.0])},
            "optimizer":{"state":{0:{"step":Tensor(2.0),"exp_avg":Tensor([0.1,0.2]),
                                      "exp_avg_sq":Tensor([0.01,0.04])}},
                         "param_groups":[{"params":[0],"lr":0.001}]},
            "optimizer_slots":{"layer.a":2},"torch_cpu_rng":Tensor([1,2],dtype="uint8")}
        self.rng_checks = []
        def rng(state):
            if state.values != [1,2]: raise ValueError("fixture RNG is invalid")
            self.rng_checks.append(state.values)
        self.torch = types.SimpleNamespace(Tensor=Tensor,uint8="uint8",
            isfinite=lambda value:types.SimpleNamespace(all=lambda:fixture_finite(value)),
            Generator=lambda device:types.SimpleNamespace(set_state=rng))
        module = types.ModuleType("alora.session"); module._finite = fixture_finite
        patcher = mock.patch.dict(sys.modules,{"alora.session":module})
        patcher.start(); self.addCleanup(patcher.stop)

    def inspect(self):
        return worker.inspect_snapshot(self.snapshot,self.checkpoint,self.spec,self.profile,
                                       self.torch,fixture_state_digest)

    def test_inspection_validates_counters_finite_optimizer_and_rng_without_restoring_cuda(self):
        result = self.inspect()
        self.assertEqual(result["native_updates"],468)
        self.assertEqual(result["training_identity"],self.snapshot["identity"])
        self.assertFalse(result["cuda_rng_restored"])
        self.assertEqual(self.rng_checks,[[1,2]])
        old = result["parameter_sha256"]
        self.snapshot["adapters"]["layer.a"].values[0] = 1.5
        self.assertNotEqual(old,self.inspect()["parameter_sha256"])

    def test_failed_wrong_profile_counter_and_nonfinite_snapshots_are_refused(self):
        original = copy.deepcopy(self.snapshot)
        variants = []
        bad=copy.deepcopy(original); bad["failed"]=True; variants.append(bad)
        bad=copy.deepcopy(original); bad["cursor"]=467; variants.append(bad)
        bad=copy.deepcopy(original); bad["identity"]["profile_sha256"]="d"*64; variants.append(bad)
        bad=copy.deepcopy(original); bad["adapters"]["layer.a"].values[0]=float("nan"); variants.append(bad)
        bad=copy.deepcopy(original); bad["adapters"]["layer.a"].device.type="cuda"; variants.append(bad)
        bad=copy.deepcopy(original); bad["optimizer"]["state"][0]["exp_avg_sq"].values[0]=-1.0; variants.append(bad)
        bad=copy.deepcopy(original); bad["optimizer"]["state"][0]["step"]=Tensor(469.0); variants.append(bad)
        bad=copy.deepcopy(original); bad["optimizer_slots"]["layer.a"]=1; variants.append(bad)
        bad=copy.deepcopy(original); bad["torch_cpu_rng"].values=[7]; variants.append(bad)
        for value in variants:
            self.snapshot=value
            with self.subTest(snapshot=value),self.assertRaises(ValueError): self.inspect()

    def test_imported_seed_preserves_original_training_history_without_relabelling(self):
        self.checkpoint = {**self.seed,"native_updates":466,"steps":0,"kind":"imported-seed"}
        self.snapshot.update(updates=466,cursor=466)
        self.snapshot["identity"]["dataset_manifest_sha256"]="e"*64
        self.snapshot["identity"]["profile_sha256"]="f"*64
        before=copy.deepcopy(self.snapshot["identity"])
        self.assertEqual(self.inspect()["training_identity"],before)
        self.assertEqual(self.snapshot["identity"],before)
        self.checkpoint["sha256"]="0"*64
        with self.assertRaisesRegex(ValueError,"exact imported seed"): self.inspect()


class RunTests(Files):
    owner = OwnerTests.owner
    # Use fresh real owner files, SQLite Stop and locks; only runtime/model
    # computation and native deployment admission are explicitly substituted.
    def configure_run(self):
        self.config.update(max_rows=32,max_wall_seconds=60,
            runtime={"venv_root":str(Path(sys.prefix).resolve()),
                     "distribution_lock":write(self.root/"distributions.json",dict(backend.VERSIONS))})
        self.spec["profile"]=write(self.root/"profile.json",{"fixture":True})
        self.spec["profile_record_sha256"]="c"*64
        self.spec["recovered_backend"].update(original_identity_source=self.seed,model_content_proof=self.seed)
        with sqlite3.connect(self.state/"service.sqlite3") as db:
            db.execute("CREATE TABLE config(k TEXT PRIMARY KEY,value TEXT NOT NULL)")
            db.executemany("INSERT INTO config VALUES(?,?)",[("stop_all","false"),("stop_generation","3")])
        window={"owner":"gate-request1","phase":"held","release_valid":True,
                "models":[{"id":"mentor","prior_state":"loaded","release":{"release_verified":True}},
                          {"id":"target","prior_state":"unloaded"}]}
        lease=worker.Lease(self.config,self.gate,self.folder,clock=lambda:100,window=lambda _:window)
        package=types.ModuleType("alora"); package.__path__=[]
        profile=types.ModuleType("alora.profile")
        profile.ActivationProfiler=types.SimpleNamespace(from_record=lambda *_,**__:object())
        torch=types.ModuleType("torch")
        torch.cuda=types.SimpleNamespace(is_initialized=lambda:False)
        self.stopped_after_compute=False
        self.computations=[]
        def compute(config,spec,spec_pin,checkpoint,expected,output,lease,profile):
            self.computations.append(checkpoint["sha256"])
            backend.make_directory(output)
            result=write(output/"native-fixture.json",{"software_test_only":True,"loss":2.5})
            if self.stopped_after_compute:
                with sqlite3.connect(self.state/"service.sqlite3") as db:
                    db.execute("UPDATE config SET value='4' WHERE k='stop_generation'")
            return ({"loss":2.5,"rows":2,"supervised_tokens":8},
                    {"optimizer_state_sha256":"1"*64,"parameter_sha256":"2"*64,
                     "training_identity":{"unchanged":"fixture seed"}},
                    {"native_result":result})
        for patcher in (
            mock.patch.object(contract,"configuration",return_value=self.config),
            mock.patch.object(contract,"registered_backend",return_value=(self.spec,self.spec_pin,{})),
            mock.patch.object(worker,"Lease",return_value=lease),
            mock.patch.object(worker,"FrozenSources",return_value=types.SimpleNamespace(find_spec=lambda *a,**k:None)),
            mock.patch.object(backend,"verify_content_proof",return_value={"proof_sha256":"f"*64}),
            mock.patch.object(worker.platform,"python_version",return_value="3.12.3"),
            mock.patch.object(worker.importlib.metadata,"distributions",return_value=[
                types.SimpleNamespace(metadata={"Name":name},version=version) for name,version in backend.VERSIONS.items()]),
            mock.patch.object(worker,"evaluate_one",side_effect=compute),
            mock.patch.dict(sys.modules,{"alora":package,"alora.profile":profile,"torch":torch}),
            mock.patch.dict(os.environ,{}),
        ):
            patcher.start(); self.addCleanup(patcher.stop)
        request,receipt,executable,_=self.owner()
        return request,receipt,executable

    def test_receipt_is_published_only_after_measurement_and_is_never_redispatched(self):
        request,receipt,executable=self.configure_run()
        result=worker.run(self.spec_pin,request,receipt,executable=executable)
        self.assertEqual(result["score"],-2.5)
        self.assertEqual(self.computations,[self.seed["sha256"]])
        self.assertFalse(result["execution"]["process_stop_verified"])
        evidence=backend.document(backend.pin(result["evidence"]))
        self.assertEqual(evidence["measurement"]["loss"],2.5)
        self.assertFalse(evidence["gpu_qualified"])
        self.assertFalse(evidence["mentor_review_performed"])
        context=backend.document(backend.pin(result["mentor_context"]))
        self.assertTrue(context["mentor_review_pending"])
        self.assertEqual(context["evidence"],result["evidence"])
        with self.assertRaisesRegex(ValueError,"already exists"):
            worker.run(self.spec_pin,request,receipt,executable=executable)
        self.assertEqual(self.computations,[self.seed["sha256"]])

    def test_stop_after_measurement_preserves_evidence_but_never_publishes_success(self):
        request,receipt,executable=self.configure_run()
        self.stopped_after_compute=True
        with self.assertRaisesRegex(ValueError,"stopped"):
            worker.run(self.spec_pin,request,receipt,executable=executable)
        self.assertFalse(receipt.exists())
        self.assertTrue(list(self.folder.glob("native-*/evidence.json")))
        self.assertEqual(self.computations,[self.seed["sha256"]])

    def test_final_marks_exact_consumption_before_reading_source_evidence(self):
        self.final_projection()
        self.gate["checkpoint"]={**self.candidate,"steps":2,"attempt":"a"*32}
        self.folder=self.state/"training/cycles/test-cycle/gates/0000-final"
        self.folder.mkdir()
        request,receipt,executable=self.configure_run()
        cycle=backend.document(backend.read_regular(self.folder.parent.parent/"cycle.json"))
        cycle["best"]=self.gate["checkpoint"]
        write(self.folder.parent.parent/"cycle.json",cycle)
        expected=contract.benchmark(self.gate,self.spec,32)
        Path(expected["source_evidence"]["path"]).unlink()
        with self.assertRaises(FileNotFoundError):
            worker.run(self.spec_pin,request,receipt,executable=executable)
        marker=backend.document(backend.read_regular(self.folder/"heldout-consumption.json"))
        self.assertEqual(marker["request_id"],self.gate["request_id"])
        self.assertEqual(marker["binding"]["checkpoint_sha256"],self.candidate["sha256"])
        self.assertFalse(receipt.exists())
        self.assertEqual(self.computations,[])


class PreparationTests(donor_fixture.Fixture):
    def test_freeze_registers_nothing_and_all_runtime_sources_are_pinned(self):
        imported = self.prepare()
        native = write(self.root/"native.py",NATIVE)
        request = write(self.root/"evaluator-request.json",{
            "schema":contract.REQUEST,"id":"test-evaluator","runtime_template":imported["deployment"],
            "native_evaluator":native,"state_directory":str(self.root/"state"),
            "api_socket":str(self.root/"api.sock"),"max_rows":8,"max_wall_seconds":60})
        with mock.patch.object(contract,"NATIVE_SHA",native["sha256"]):
            result = contract.prepare(request,self.root/"evaluator")
            config = contract.configuration(result["contract"])
            self.assertEqual(config["runtime"]["python"],self.req["python"])
            self.assertFalse(result["registered"])
            self.assertFalse(result["model_execution_performed"])
            self.assertFalse(result["gpu_qualified"])
            self.assertTrue(result["heldout_pending"])
            executable = Path(result["gate_executable"]["path"])
            ast.parse(executable.read_text())
            self.assertTrue(os.access(executable,os.X_OK))
            self.assertIn("exec(compile(raw",executable.read_text())
            Path(config["sources"][0]["path"]).chmod(0o600)
            Path(config["sources"][0]["path"]).write_bytes(b"# altered source")
            with self.assertRaisesRegex(ValueError,"changed"):
                contract.configuration(result["contract"])

    def test_unreviewed_native_source_refuses_before_output_creation(self):
        imported = self.prepare()
        native = write(self.root/"native.py",NATIVE)
        request = write(self.root/"evaluator-request.json",{
            "schema":contract.REQUEST,"id":"test-evaluator","runtime_template":imported["deployment"],
            "native_evaluator":native,"state_directory":str(self.root/"state"),
            "api_socket":str(self.root/"api.sock"),"max_rows":8,"max_wall_seconds":60})
        with self.assertRaisesRegex(ValueError,"changed"):
            contract.prepare(request,self.root/"evaluator")
        self.assertFalse((self.root/"evaluator").exists())


if __name__ == "__main__":
    unittest.main()
