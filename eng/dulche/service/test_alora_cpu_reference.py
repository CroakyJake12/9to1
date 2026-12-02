"""Real scoped-dispatch custody with synthetic modules; no model or CUDA use."""
from __future__ import annotations

import ast
from pathlib import Path
import sys
import tempfile
import threading
import types
import unittest
from unittest import mock

import alora_backend as backend
import alora_cpu_reference as cpu
import alora_evaluation as evaluation
import test_alora_backend as donor_fixture

HUB = b'''import functools
def use_kernel_func_from_hub_with_fallback(func_name, package):
    def decorator(torch_function):
        @functools.wraps(torch_function)
        def wrapped(*args, **kwargs):
            if func_name == "unreachable":
                return torch_function(*args, **kwargs)
            raise RuntimeError("accelerated fixture must not execute")
        return wrapped
    return decorator
'''
MODEL = b'''from transformers.integrations.hub_kernels import use_kernel_func_from_hub_with_fallback
import torch
@use_kernel_func_from_hub_with_fallback("causal_conv1d_fn", "causal_conv1d")
def causal_conv1d_fn(hidden_states, weight, bias=None, activation=None, **kwargs):
    if activation == "raise":
        raise RuntimeError("fixture arithmetic failure")
    return hidden_states
@use_kernel_func_from_hub_with_fallback("causal_conv1d_update", "causal_conv1d")
def causal_conv1d_update(hidden_states, conv_state, weight, bias=None, activation=None):
    return hidden_states
@use_kernel_func_from_hub_with_fallback("chunk_gated_delta_rule", "fla")
def torch_chunk_gated_delta_rule(query, key, value, g, beta, chunk_size=64, initial_state=None, output_final_state=False, use_qk_l2norm_in_kernel=False, **kwargs):
    return query, initial_state
@use_kernel_func_from_hub_with_fallback("fused_recurrent_gated_delta_rule", "fla")
def torch_recurrent_gated_delta_rule(query, key, value, g, beta, initial_state=None, output_final_state=False, use_qk_l2norm_in_kernel=False, **kwargs):
    return query, initial_state
'''


class Tensor:
    def __init__(self, device="cpu"):
        self.device = types.SimpleNamespace(type=device)


class DispatchTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.runtime = {"venv_root": str(self.root / "venv"), "python": {"path": "/fixture/python", "sha256": "a"*64}}
        self.sources = {cpu.MODEL: (cpu.SOURCES[cpu.MODEL][0], backend.digest(MODEL)),
                        cpu.DISPATCHER: (cpu.SOURCES[cpu.DISPATCHER][0], backend.digest(HUB))}
        patch = mock.patch.object(cpu, "SOURCES", self.sources)
        patch.start(); self.addCleanup(patch.stop)
        for name, (relative, _) in self.sources.items():
            path = self.root / "venv/lib/python3.12/site-packages/transformers" / relative
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(MODEL if name == cpu.MODEL else HUB)
        self.spec = {"deployment": {"venv_root": self.runtime["venv_root"]}, "python": self.runtime["python"]}
        self.reference = cpu.prepare({"schema": cpu.SCHEMA}, self.spec, self.root / "dispatch")
        self.torch = types.ModuleType("torch")
        self.torch.Tensor = Tensor
        self.torch.cuda = types.SimpleNamespace(is_initialized=lambda: False)
        self.model, self.hub = types.ModuleType(cpu.MODEL), types.ModuleType(cpu.DISPATCHER)
        paths = cpu._paths(self.runtime)
        self.hub.__file__, self.model.__file__ = paths[cpu.DISPATCHER]["path"], paths[cpu.MODEL]["path"]
        exec(compile(HUB, self.hub.__file__, "exec", dont_inherit=True), self.hub.__dict__)
        with mock.patch.dict(sys.modules, {cpu.DISPATCHER: self.hub, "torch": self.torch}):
            exec(compile(MODEL, self.model.__file__, "exec", dont_inherit=True), self.model.__dict__)
        self.originals = {name: getattr(self.model, name) for name in cpu.FUNCTIONS}
        imports = {cpu.MODEL: self.model, cpu.DISPATCHER: self.hub, "torch": self.torch}
        patch = mock.patch.object(cpu.importlib, "import_module", side_effect=imports.__getitem__)
        patch.start(); self.addCleanup(patch.stop)
        patch = mock.patch.object(sys, "prefix", self.runtime["venv_root"])
        patch.start(); self.addCleanup(patch.stop)
        self.tensor = Tensor()

    def context(self):
        return cpu.installed(self.reference, self.runtime)

    def assert_restored(self):
        self.assertTrue(all(getattr(self.model, name) is original for name, original in self.originals.items()))

    def test_exact_four_references_execute_and_original_bindings_return(self):
        with self.context() as evidence:
            self.assertIs(self.model.causal_conv1d_fn(self.tensor, self.tensor, cu_seqlens=None), self.tensor)
            self.assertIs(self.model.causal_conv1d_update(self.tensor, self.tensor, self.tensor), self.tensor)
            for name in list(cpu.FUNCTIONS)[2:]:
                self.assertEqual(getattr(self.model, name)(*[self.tensor]*5, initial_state=self.tensor),
                                 (self.tensor, self.tensor))
        self.assert_restored()
        self.assertTrue(evidence["bindings_restored"])
        self.assertEqual(set(evidence["calls"].values()), {1})
        self.assertFalse(evidence["cuda_initialized"])

    def test_original_arithmetic_error_and_outer_error_restore(self):
        for invoke in (lambda: self.model.causal_conv1d_fn(self.tensor, self.tensor, activation="raise"),
                       lambda: (_ for _ in ()).throw(KeyboardInterrupt())):
            with self.assertRaises(BaseException):
                with self.context(): invoke()
            self.assert_restored()
        with self.context(): pass

    def test_nested_and_concurrent_installation_refuse_without_unbinding_owner(self):
        failures = []
        with self.context():
            current = self.model.causal_conv1d_fn
            with self.assertRaisesRegex(ValueError, "already active"):
                with self.context(): pass
            def other():
                try:
                    with self.context(): pass
                except ValueError as error: failures.append(str(error))
            thread = threading.Thread(target=other); thread.start(); thread.join(2)
            self.assertFalse(thread.is_alive()); self.assertEqual(len(failures), 1)
            self.assertIs(self.model.causal_conv1d_fn, current)
        self.assert_restored()

    def test_other_thread_may_not_use_installed_reference(self):
        failures = []
        with self.context():
            def other():
                try: self.model.causal_conv1d_fn(self.tensor, self.tensor)
                except ValueError as error: failures.append(str(error))
            thread = threading.Thread(target=other); thread.start(); thread.join(2)
            self.assertEqual(len(failures), 1)
        self.assert_restored()

    def test_all_non_cpu_tensor_positions_and_nested_kwargs_refuse(self):
        with self.context() as evidence:
            for name, (_, required) in cpu.FUNCTIONS.items():
                for position in range(len(required)):
                    args = [self.tensor]*len(required); args[position] = Tensor("cuda")
                    with self.assertRaisesRegex(ValueError, "non-CPU"):
                        getattr(self.model, name)(*args)
            with self.assertRaises(ValueError):
                self.model.causal_conv1d_fn(self.tensor, self.tensor, bias=Tensor("meta"))
            self.assertEqual(sum(evidence["calls"].values()), 0)

    def test_packed_options_and_unknown_semantic_options_refuse(self):
        with self.context() as evidence:
            for key in cpu.PACKED:
                with self.assertRaisesRegex(ValueError, "packed-sequence"):
                    self.model.causal_conv1d_fn(self.tensor, self.tensor, **{key: self.tensor})
            for options in ({"head_first": False}, {"output_final_state": 1}, {"chunk_size": 1024}):
                with self.assertRaises(ValueError):
                    self.model.torch_chunk_gated_delta_rule(*[self.tensor]*5, **options)
            self.assertEqual(sum(evidence["calls"].values()), 0)

    def test_cycle_and_nested_wrapper_refuse_before_any_change(self):
        name = "causal_conv1d_fn"; wrapped = self.originals[name]
        original = wrapped.__wrapped__
        for value in (wrapped, lambda: None):
            wrapped.__wrapped__ = value
            with self.assertRaises(ValueError):
                with self.context(): pass
            self.assert_restored()
        wrapped.__wrapped__ = original
        original.__wrapped__ = original
        with self.assertRaises(ValueError):
            with self.context(): pass

    def test_stale_reference_code_under_same_filename_refuses(self):
        ref = self.originals["causal_conv1d_fn"].__wrapped__
        foreign = compile("def causal_conv1d_fn(*args, **kwargs): return None\n", ref.__code__.co_filename, "exec")
        ref.__code__ = next(code for code in foreign.co_consts if isinstance(code, types.CodeType))
        with self.assertRaisesRegex(ValueError, "differs from pinned source"):
            with self.context(): pass
        self.assert_restored()

    def test_stale_wrapper_code_under_same_filename_refuses(self):
        wrapped = self.originals["causal_conv1d_fn"]
        stale = compile(HUB.replace(b"accelerated fixture must not execute", b"different installed wrapper"),
                        wrapped.__code__.co_filename, "exec", dont_inherit=True)
        wrapped.__code__ = next(code for code in cpu._codes(stale) if code.co_qualname == wrapped.__code__.co_qualname)
        with self.assertRaisesRegex(ValueError, "differs from pinned source"):
            with self.context(): pass
        self.assert_restored()

    def test_changed_defaults_and_foreign_globals_refuse(self):
        ref = self.originals["causal_conv1d_fn"].__wrapped__
        ref.__defaults__ = (None, "silu")
        with self.assertRaisesRegex(ValueError, "defaults changed"):
            with self.context(): pass
        ref.__defaults__ = (None, None)
        self.originals["causal_conv1d_fn"].__wrapped__ = types.FunctionType(
            ref.__code__, dict(ref.__globals__), ref.__name__, ref.__defaults__)
        with self.assertRaisesRegex(ValueError, "foreign"):
            with self.context(): pass
        self.assert_restored()

    def test_source_and_retained_drift_refuse_before_bindings(self):
        manifest = backend.document(backend.pin(self.reference))
        for key in ("original", "retained"):
            path = Path(manifest["sources"][cpu.MODEL][key]["path"])
            original = path.read_bytes(); path.chmod(0o600); path.write_bytes(original+b"\n# drift")
            with self.assertRaisesRegex(ValueError, "changed"):
                with self.context(): pass
            self.assert_restored(); path.write_bytes(original)

    def test_different_environment_and_initialized_cuda_refuse(self):
        with mock.patch.object(sys, "prefix", "/another/environment"):
            with self.assertRaisesRegex(ValueError, "original recovered"):
                with self.context(): pass
        self.torch.cuda.is_initialized = lambda: True
        with self.assertRaisesRegex(ValueError, "CUDA"):
            with self.context(): pass
        self.assert_restored()

    def test_changed_binding_during_evaluation_refuses_and_restores(self):
        with self.assertRaisesRegex(ValueError, "changed during"):
            with self.context(): self.model.causal_conv1d_fn = lambda: None
        self.assert_restored()

    def test_source_drift_at_exit_still_restores(self):
        with self.assertRaisesRegex(ValueError, "changed"):
            with self.context():
                Path(self.model.__file__).write_bytes(MODEL+b"\n# drift")
        self.assert_restored()

    def test_cuda_state_change_at_exit_refuses_and_restores(self):
        with self.assertRaisesRegex(ValueError, "initialized CUDA"):
            with self.context() as evidence:
                self.torch.cuda.is_initialized = lambda: True
        self.assert_restored()
        self.assertTrue(evidence["cuda_initialized"])


class PreparationTests(donor_fixture.Fixture):
    def test_opt_in_pins_original_sources_and_helper_without_importing_model(self):
        imported = self.prepare()
        spec = backend.verify_deployment(imported["deployment"]["path"], imported["deployment"]["sha256"])
        # The fixture's admitted venv is real on disk; install only synthetic source evidence.
        root = Path(spec["deployment"]["venv_root"])/"lib/python3.12/site-packages/transformers"
        sources = {cpu.MODEL: (cpu.SOURCES[cpu.MODEL][0], backend.digest(MODEL)),
                   cpu.DISPATCHER: (cpu.SOURCES[cpu.DISPATCHER][0], backend.digest(HUB))}
        for name, (relative, _) in sources.items():
            path = root/relative; path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(MODEL if name == cpu.MODEL else HUB)
        native = donor_fixture.write(self.root/"native.py", b"# synthetic evaluator fixture\n")
        request = donor_fixture.write(self.root/"cpu-evaluator-request.json", {
            "schema": evaluation.REQUEST, "id": "cpu-evaluator", "runtime_template": imported["deployment"],
            "native_evaluator": native, "state_directory": str(self.root/"state"), "api_socket": str(self.root/"api.sock"),
            "max_rows": 8, "max_wall_seconds": 60, "cpu_reference_dispatch": {"schema": cpu.SCHEMA}})
        with mock.patch.object(cpu, "SOURCES", sources), mock.patch.object(evaluation, "NATIVE_SHA", native["sha256"]), \
                mock.patch.object(cpu.importlib, "import_module", side_effect=AssertionError("no model import in preparation")):
            result = evaluation.prepare(request, self.root/"evaluator")
            config = evaluation.configuration(result["contract"])
            self.assertIn("alora_cpu_reference.py", [Path(p["path"]).name for p in config["sources"]])
            self.assertEqual(config["cpu_reference_dispatch"], result["cpu_reference_dispatch"])
            self.assertFalse(result["model_execution_performed"])
            self.assertEqual(config["promotion_policy"], "manual")
            ast.parse(Path(result["gate_executable"]["path"]).read_text())
            Path(root/sources[cpu.MODEL][0]).write_bytes(MODEL+b"\n# drift")
            with self.assertRaisesRegex(ValueError, "changed"):
                evaluation.configuration(result["contract"])


if __name__ == "__main__":
    unittest.main()
