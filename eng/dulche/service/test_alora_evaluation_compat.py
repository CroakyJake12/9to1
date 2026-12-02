"""CPU-only source custody tests; no original model, dataset or environment is loaded."""
from __future__ import annotations

import copy
import json
from pathlib import Path
import tempfile
import types
import unittest
from unittest import mock

import alora_backend as backend
import alora_evaluation as contract
import alora_evaluation_compat as compat
import alora_evaluation_worker as worker
from test_alora_evaluation import NATIVE


def write(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    raw = value if isinstance(value, bytes) else backend.canonical(value)+b"\n"
    path.write_bytes(raw)
    return {"path": str(path), "sha256": backend.digest(raw)}


class CompatibilityTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.original = self.root/"original"
        self.current = self.root/"bundle/trainer/source/alora"
        old, new, transitions = {}, {}, {}
        for name, (_, _, scope) in compat.TRANSITIONS.items():
            left, right = (b"# original "+name.encode()+b"\n", b"# current "+name.encode()+b"\n")
            old[name] = write(self.original/name,left)["sha256"]
            new[name] = write(self.current/name,right)["sha256"]
            transitions[name] = (old[name],new[name],scope)
        for index in range(25):
            name = "unchanged_"+str(index).zfill(2)+".py"
            raw = b"# unchanged numeric implementation fixture\n"
            old[name] = write(self.original/name,raw)["sha256"]
            new[name] = write(self.current/name,raw)["sha256"]
        self.seed = write(self.root/"seed.snapshot",b"unchanged synthetic seed")
        self.adapter = write(self.root/"seed-adapter.safetensors",b"unchanged synthetic adapter")
        lock = write(self.root/"distributions.json",{"gguf":"fixture-gguf","numpy":"fixture-numpy"})
        venv = self.root/"venv"
        for name in compat.GGUF_FILES:
            write(venv/"lib/python3.12/site-packages/gguf"/name,b"# pinned "+name.encode()+b"\n")
        self.spec = {"deployment":{"root":str(self.root/"bundle"),"venv_root":str(venv),
                                  "sources":[{"path":str(self.current/name),"sha256":value} for name,value in new.items()]},
                     "recovered_backend":{"checkpoint":{**self.seed,"steps":466},"distribution_lock":lock},
                     "limits":{"max_checkpoint_bytes":1048576}}
        self.spec_pin = write(self.root/"deployment.json",self.spec)
        runtime,_ = compat.runtime_manifest(self.spec)
        self.manifests = [{**runtime,"alora_sources":old},{**runtime,"alora_sources":new}]
        for key,value in {"TRANSITIONS":transitions,"ORIGINAL_SHA":backend.digest(backend.canonical(self.manifests[0])),
                          "CURRENT_SHA":backend.digest(backend.canonical(self.manifests[1])),
                          "SEED_SHA":self.seed["sha256"],"ADAPTER_SHA":self.adapter["sha256"]}.items():
            patch = mock.patch.object(compat,key,value)
            patch.start();self.addCleanup(patch.stop)
        self.request = {"original_backend_root":str(self.original),"seed_adapter":self.adapter}
        self.checkpoint = {**self.seed,"kind":"imported-seed","native_updates":466,"steps":0}
        self.report = {"backend_source_sha256":compat.CURRENT_SHA,"backend_source_manifest":self.manifests[1]}
        self.expected = {"backend_source_sha256":compat.ORIGINAL_SHA}

    def prepare(self):
        return compat.prepare(self.request,self.spec,self.spec_pin,self.root/"retained")

    def accept(self, reference, **changes):
        values = dict(spec=self.spec,spec_pin=self.spec_pin,checkpoint=self.checkpoint,
                      adapter=self.adapter,reported=self.report,expected=self.expected)
        values.update(changes)
        return compat.accept(reference,**values)

    def update_current(self,name,raw):
        ref = write(self.current/name,raw)
        self.spec["deployment"]["sources"] = [
            ref if Path(item["path"]).name == name else item for item in self.spec["deployment"]["sources"]]
        self.spec_pin = write(self.root/"deployment.json",self.spec)

    def test_exact_seed_and_complete_manifests_produce_explicit_evaluation_receipt(self):
        reference = self.prepare()
        value,manifests = compat.verify(reference,self.spec,self.spec_pin)
        proof = self.accept(reference)
        self.assertEqual(manifests,self.manifests)
        self.assertEqual(len(value["original"]["sources"]),30)
        self.assertEqual(len(value["current"]["sources"]),30)
        self.assertEqual(len(value["transitions"]),5)
        self.assertEqual(proof["adapter_sha256"],self.adapter["sha256"])
        self.assertFalse(proof["checkpoint_identity_rewritten"])
        self.assertTrue(proof["other_loader_checks_retained"])
        self.assertTrue(proof["adapter_plan_shape_dtype_and_finite_checks_retained"])
        self.assertEqual(backend.pin(self.seed),b"unchanged synthetic seed")

    def test_sixth_source_transition_is_rejected_before_creating_evidence(self):
        self.update_current("unchanged_00.py",b"# an unreviewed sixth change\n")
        with self.assertRaisesRegex(ValueError,"unlisted"):
            self.prepare()
        self.assertFalse((self.root/"retained").exists())

    def test_different_bytes_in_one_named_transition_are_not_authorized(self):
        self.update_current("data.py",b"# not the reviewed data transition\n")
        with self.assertRaisesRegex(ValueError,"byte-specific"):
            self.prepare()
        self.assertFalse((self.root/"retained").exists())

    def test_extra_backend_file_is_not_hidden_by_the_declared_pin_list(self):
        write(self.current/"unlisted.py",b"# extra module\n")
        with self.assertRaisesRegex(ValueError,"30-file"):
            self.prepare()

    def test_frozen_original_source_tampering_is_refused(self):
        reference = self.prepare()
        value = backend.document(backend.pin(reference))
        target = Path(value["original"]["sources"][0]["path"])
        target.chmod(0o600)
        target.write_bytes(b"# changed frozen source\n")
        with self.assertRaisesRegex(ValueError,"changed"):
            self.accept(reference)

    def test_changed_observed_manifest_is_not_accepted_from_its_hash_alone(self):
        reference = self.prepare()
        altered = copy.deepcopy(self.report)
        altered["backend_source_manifest"]["alora_sources"]["unchanged_00.py"] = "0"*64
        with self.assertRaisesRegex(ValueError,"Observed loader"):
            self.accept(reference,reported=altered)

    def test_supervised_candidate_wrong_seed_and_wrong_adapter_cannot_use_the_exception(self):
        reference = self.prepare()
        for checkpoint in ({**self.checkpoint,"kind":"supervised-candidate"},
                           {**self.checkpoint,"native_updates":467},{**self.checkpoint,"sha256":"0"*64}):
            with self.subTest(checkpoint=checkpoint),self.assertRaisesRegex(ValueError,"exact imported seed"):
                self.accept(reference,checkpoint=checkpoint)
        with self.assertRaisesRegex(ValueError,"exact imported seed"):
            self.accept(reference,adapter={**self.adapter,"sha256":"0"*64})
        Path(self.adapter["path"]).write_bytes(b"changed exported adapter bytes")
        with self.assertRaisesRegex(ValueError,"changed"):
            self.accept(reference)

    def test_different_deployment_or_dependency_identity_refuses(self):
        reference = self.prepare()
        with self.assertRaisesRegex(ValueError,"custody"):
            self.accept(reference,spec_pin={**self.spec_pin,"sha256":"0"*64})
        path=Path(self.spec["deployment"]["venv_root"])/"lib/python3.12/site-packages/gguf/quants.py"
        path.write_bytes(b"# changed numerical dependency\n")
        with self.assertRaisesRegex(ValueError,"environment"):
            self.accept(reference)

    def test_current_registered_source_change_after_preparation_refuses(self):
        reference = self.prepare()
        (self.current/"data.py").write_bytes(b"# changed current source\n")
        with self.assertRaisesRegex(ValueError,"changed"):
            self.accept(reference)


    def test_explicit_preparation_freezes_helper_and_legacy_preparation_stays_strict(self):
        self.spec["python"] = {"path":"/usr/bin/python3","sha256":"0"*64}
        self.spec["recovered_backend"]["pyvenv_cfg"] = write(self.root/"pyvenv.cfg",b"fixture\n")
        self.spec_pin = write(self.root/"deployment.json",self.spec)
        native = write(self.root/"native.py",NATIVE)
        request = {"schema":contract.REQUEST,"id":"fixture-evaluator","runtime_template":self.spec_pin,
                   "native_evaluator":native,"state_directory":str(self.root/"state"),
                   "api_socket":str(self.root/"api.sock"),"max_rows":4,"max_wall_seconds":30}
        for enabled in (False,True):
            chosen = {**request,**({"seed_source_compatibility":self.request} if enabled else {})}
            pin = write(self.root/("request-"+str(enabled)+".json"),chosen)
            with mock.patch.object(contract,"NATIVE_SHA",native["sha256"]), \
                 mock.patch.object(backend,"verify_deployment",return_value=self.spec):
                prepared=contract.prepare(pin,self.root/("evaluator-"+str(enabled)))
                config=contract.configuration(prepared["contract"])
            self.assertEqual("seed_source_compatibility" in config,enabled)
            self.assertEqual("alora_evaluation_compat.py" in
                             {Path(item["path"]).name for item in config["sources"]},enabled)
            if enabled:
                compat.verify(config["seed_source_compatibility"],self.spec,self.spec_pin)
            self.assertFalse(prepared["model_execution_performed"])

    def test_retained_seed_export_keeps_exact_pinned_bytes_after_tensor_comparison(self):
        from test_alora_evaluation import Tensor
        tensor=Tensor([1.0,2.0])
        tensors={"layer.adapter":tensor}
        save=mock.Mock()
        st=types.ModuleType("safetensors.torch")
        st.load=lambda raw: tensors
        st.save_file=save
        torch=types.SimpleNamespace(equal=lambda left,right:left.values==right.values)
        snapshot={"adapters":tensors,"identity":{"untouched":"historical training identity"},"updates":466}
        before=copy.deepcopy(snapshot["identity"])
        output=self.root/"export"
        output.mkdir()
        with mock.patch.dict("sys.modules",{"safetensors.torch":st,"torch":torch}):
            adapter,metadata=worker.export_adapter(snapshot,self.checkpoint,self.spec_pin,output,
                                                   retained_seed_adapter=self.adapter)
        self.assertEqual(backend.pin(adapter),backend.pin(self.adapter))
        self.assertEqual(adapter["sha256"],compat.ADAPTER_SHA)
        self.assertEqual(backend.document(backend.pin(metadata))["identity"],before)
        self.assertEqual(snapshot["identity"],before)
        save.assert_not_called()

    def test_retained_adapter_must_contain_the_checkpoint_tensor_values(self):
        from test_alora_evaluation import Tensor
        st=types.ModuleType("safetensors.torch")
        st.load=lambda raw:{"layer.adapter":Tensor([99.0,2.0])}
        st.save_file=mock.Mock()
        torch=types.SimpleNamespace(equal=lambda left,right:left.values==right.values)
        snapshot={"adapters":{"layer.adapter":Tensor([1.0,2.0])},"identity":{},"updates":466}
        output=self.root/"export"
        output.mkdir()
        with mock.patch.dict("sys.modules",{"safetensors.torch":st,"torch":torch}), \
             self.assertRaisesRegex(ValueError,"tensors differ"):
            worker.export_adapter(snapshot,self.checkpoint,self.spec_pin,output,
                                  retained_seed_adapter=self.adapter)
        self.assertFalse((output/"adapter.safetensors").exists())


class NativeBoundaryTests(unittest.TestCase):
    def test_only_backend_hash_mismatch_reaches_the_opt_in_callback(self):
        with mock.patch.object(contract,"NATIVE_SHA",backend.digest(NATIVE)):
            native,proof=worker.compile_native(NATIVE,"/synthetic/native.py")
        keys=("source_identity","config_sha256","execution_config_sha256","native_modeling_sha256",
              "native_configuration_sha256","backend_source_sha256","native_class","transformers_version",
              "dtype","chunk_rows")
        expected={key:"original-"+key for key in keys}
        current={**expected,"backend_source_sha256":"reviewed-current-hash"}
        model=types.SimpleNamespace(alora_loader_report=current)
        native.accept_reviewed_backend_source=lambda reported,prior:False
        with self.assertRaisesRegex(ValueError,"backend_source_sha256"):
            native.verify_loader(model,expected)
        called=[]
        native.accept_reviewed_backend_source=lambda reported,prior:called.append((reported,prior)) or True
        native.verify_loader(model,expected)
        self.assertEqual(called,[(current,expected)])
        for key in keys:
            if key=="backend_source_sha256":
                continue
            with self.subTest(key=key),self.assertRaisesRegex(ValueError,key):
                native.verify_loader(types.SimpleNamespace(alora_loader_report={**current,key:"unreviewed"}),expected)
        self.assertEqual(current["backend_source_sha256"],"reviewed-current-hash")
        self.assertEqual(expected["backend_source_sha256"],"original-backend_source_sha256")
        self.assertFalse(proof["model_math_changed"])


if __name__=="__main__":
    unittest.main()
