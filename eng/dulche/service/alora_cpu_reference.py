"""Opt-in, pinned Qwen4Exp CPU reference dispatch for standalone evaluation.

Only the four original installed reference functions are called. This module
does not alter the environment, implement kernels, or authorize GPU execution.
"""
from __future__ import annotations

import ast
import contextlib
import functools
import importlib
import inspect
from pathlib import Path
import sys
import threading
import types

import alora_backend as backend

SCHEMA = "dulche-alora-cpu-reference-v1"
MODEL = "transformers.models.qwen4_exp.modeling_qwen4_exp"
DISPATCHER = "transformers.integrations.hub_kernels"
SOURCES = {
    MODEL: ("models/qwen4_exp/modeling_qwen4_exp.py",
            "87c27c88424cea73d5d8d9179f76a77a97e6e4249ce43ecff79a8b255fab0504"),
    DISPATCHER: ("integrations/hub_kernels.py",
                 "a4875051ee4f23a723fe769e94b6ad3030284983a02dba03ecf25ec22d114510"),
}
FUNCTIONS = {
    "causal_conv1d_fn": ("causal_conv1d_fn", ("hidden_states", "weight")),
    "causal_conv1d_update": ("causal_conv1d_update", ("hidden_states", "conv_state", "weight")),
    "torch_chunk_gated_delta_rule": ("chunk_gated_delta_rule", ("query", "key", "value", "g", "beta")),
    "torch_recurrent_gated_delta_rule": ("fused_recurrent_gated_delta_rule", ("query", "key", "value", "g", "beta")),
}
PACKED = frozenset(("cu_seqlens", "seq_idx", "cu_seq_lens_q", "cu_seq_lens_k",
                    "max_length_q", "max_length_k", "cu_seqlens_cpu"))
BOOKKEEPING = frozenset(("output_attentions", "output_hidden_states", "output_router_logits", "return_dict"))
_LOCK = threading.Lock()
_MODULE_LOCK = "_dulche_cpu_reference_install_lock_v1"
require = backend.require


def _paths(runtime):
    root = Path(runtime["venv_root"])
    require(root.is_absolute() and ".." not in root.parts and root == root.resolve(),
            "CPU reference requires the exact canonical recovered environment")
    base = root / "lib/python3.12/site-packages/transformers"
    return {name: {"path": str(base / item[0]), "sha256": item[1]} for name, item in SOURCES.items()}


def prepare(policy, spec, output):
    """Freeze source evidence without importing Torch or the modeling package."""
    require(policy == {"schema": SCHEMA}, "Unsupported CPU reference dispatch opt-in")
    runtime = {"venv_root": spec["deployment"]["venv_root"], "python": spec["python"]}
    pins = _paths(runtime)
    verified = {name: backend.pin(pin, 4*1024*1024) for name, pin in pins.items()}
    output = Path(output)
    backend.make_directory(output)
    sources = {name: {"original": pin, "retained": backend.write_new(
        output / Path(pin["path"]).name, verified[name])} for name, pin in pins.items()}
    value = {"schema": SCHEMA, "runtime": runtime, "sources": sources,
             "functions": list(FUNCTIONS), "execution_device": "cpu",
             "scope": "Original unpacked CPU reference functions; no numerical rewrite or GPU qualification"}
    return backend.write_new(output / "dispatch.json", backend.canonical(value) + b"\n")


def verify(reference, runtime):
    value = backend.document(backend.pin(reference, 4*1024*1024))
    backend.fields(value, ("schema", "runtime", "sources", "functions", "execution_device", "scope"))
    require(value["schema"] == SCHEMA and value["execution_device"] == "cpu" and
            value["functions"] == list(FUNCTIONS) and
            value["runtime"] == {"venv_root": runtime["venv_root"], "python": runtime["python"]},
            "CPU reference scope or recovered environment differs")
    expected = _paths(runtime)
    require(type(value["sources"]) is dict and set(value["sources"]) == set(expected),
            "CPU reference source closure differs")
    raw = {}
    for name, pin in expected.items():
        row = value["sources"][name]
        backend.fields(row, ("original", "retained"))
        require(row["original"] == pin and row["retained"] == {
            "path": str(Path(reference["path"]).parent / Path(pin["path"]).name), "sha256": pin["sha256"]},
            "CPU reference source identity differs")
        raw[name] = backend.pin(pin, 4*1024*1024)
        require(raw[name] == backend.pin(row["retained"], 4*1024*1024), "Retained CPU reference differs")
    return value, raw


def _codes(code):
    yield code
    for item in code.co_consts:
        if isinstance(item, types.CodeType):
            yield from _codes(item)


def _check_code(function, raw, path, qualname):
    require(type(function) is types.FunctionType and
            Path(function.__code__.co_filename).resolve() == Path(path).resolve(),
            "Foreign CPU reference function code")
    expected = [code for code in _codes(compile(raw, function.__code__.co_filename, "exec", dont_inherit=True))
                if code.co_qualname == qualname]
    require(len(expected) == 1 and function.__code__ == expected[0],
            "Loaded CPU reference code differs from pinned source")


def _references(model, dispatcher, torch, raw, pins):
    for name, module in ((MODEL, model), (DISPATCHER, dispatcher)):
        require(type(module) is types.ModuleType and module.__name__ == name and
                Path(module.__file__).resolve() == Path(pins[name]["path"]).resolve(),
                "Foreign CPU reference module")
    require(model.__dict__.get("torch") is torch, "CPU reference uses another tensor runtime")
    declarations = {node.name: node for node in ast.parse(raw[MODEL]).body if isinstance(node, ast.FunctionDef)}
    originals, references = {}, {}
    for name, (kernel, _) in FUNCTIONS.items():
        wrapped = model.__dict__.get(name)
        require(type(wrapped) is types.FunctionType and wrapped.__globals__ is dispatcher.__dict__,
                "Unexpected or nested CPU kernel wrapper")
        reference = getattr(wrapped, "__wrapped__", None)
        require(type(reference) is types.FunctionType and reference is not wrapped and
                not hasattr(reference, "__wrapped__") and not hasattr(reference, "__signature__") and
                reference.__globals__ is model.__dict__ and reference.__module__ == MODEL and
                reference.__name__ == name and reference.__closure__ is None,
                "Cyclic, stale or foreign CPU reference wrapper")
        _check_code(wrapped, raw[DISPATCHER], pins[DISPATCHER]["path"],
                    "use_kernel_func_from_hub_with_fallback.<locals>.decorator.<locals>.wrapped")
        _check_code(reference, raw[MODEL], pins[MODEL]["path"], name)
        closure = dict(zip(wrapped.__code__.co_freevars, (cell.cell_contents for cell in wrapped.__closure__ or ())))
        require(closure.get("torch_function") is reference and closure.get("func_name") == kernel,
                "CPU wrapper closure does not retain the exact original reference")
        declaration = declarations[name]
        defaults = tuple(ast.literal_eval(item) for item in declaration.args.defaults) or None
        kwdefaults = {arg.arg: ast.literal_eval(item) for arg, item in
                      zip(declaration.args.kwonlyargs, declaration.args.kw_defaults) if item is not None} or None
        require(reference.__defaults__ == defaults and reference.__kwdefaults__ == kwdefaults,
                "CPU reference function defaults changed")
        originals[name], references[name] = wrapped, reference
    return originals, references


def _cpu_values(value, torch, *, depth=0):
    require(depth <= 4, "CPU reference argument nesting exceeds its bound")
    if isinstance(value, torch.Tensor):
        require(value.device.type == "cpu", "CPU reference refuses non-CPU tensors")
    elif type(value) in (tuple, list, dict):
        require(len(value) <= 64, "CPU reference argument collection exceeds its bound")
        for item in value.values() if type(value) is dict else value:
            _cpu_values(item, torch, depth=depth+1)


@contextlib.contextmanager
def installed(reference, runtime):
    """Temporarily use only original CPU math; restore bindings on every exit."""
    require(_LOCK.acquire(blocking=False), "CPU reference installation is already active")
    model = module_lock = None
    acquired = False
    originals, replacements = {}, {}
    evidence = None
    try:
        value, raw = verify(reference, runtime)
        require(Path(sys.prefix).resolve() == Path(runtime["venv_root"]),
                "CPU reference must run in its original recovered interpreter environment")
        torch = importlib.import_module("torch")
        require(not torch.cuda.is_initialized(), "CPU reference refuses an initialized CUDA context")
        model, dispatcher = importlib.import_module(MODEL), importlib.import_module(DISPATCHER)
        require(not torch.cuda.is_initialized(), "CPU reference import initialized CUDA")
        # setdefault is one dictionary operation, so separately loaded helper
        # copies share the same non-reentrant lock on the exact model module.
        module_lock = model.__dict__.setdefault(_MODULE_LOCK, threading.Lock())
        require(type(module_lock) is type(_LOCK) and module_lock.acquire(blocking=False),
                "CPU reference module is concurrently owned")
        acquired = True
        pins = _paths(runtime)
        originals, references = _references(model, dispatcher, torch, raw, pins)
        owner_thread = threading.get_ident()
        evidence = {"schema": SCHEMA, "sources": pins, "functions": list(FUNCTIONS),
                    "calls": {name: 0 for name in FUNCTIONS}, "bindings_restored": False,
                    "cuda_initialized": False, "execution_device": "cpu"}

        def guarded(name, original):
            signature = inspect.signature(original, follow_wrapped=False)
            @functools.wraps(original)
            def call(*args, **kwargs):
                require(threading.get_ident() == owner_thread and
                        all(model.__dict__.get(key) is item for key, item in replacements.items()),
                        "CPU reference dispatch ownership changed")
                require(not torch.cuda.is_initialized(), "CPU reference refuses an initialized CUDA context")
                bound = signature.bind(*args, **kwargs)
                bound.apply_defaults()
                extra = bound.arguments.get("kwargs", {})
                require(all(key in PACKED or key in BOOKKEEPING for key in extra),
                        "Unsupported CPU reference keyword option")
                require(all(extra.get(key) is None for key in PACKED),
                        "Original CPU reference cannot preserve packed-sequence boundaries")
                require(all(type(extra[key]) is bool or extra[key] is None for key in BOOKKEEPING if key in extra),
                        "Unsupported CPU reference output option")
                _cpu_values(bound.arguments, torch)
                require(all(isinstance(bound.arguments[key], torch.Tensor) for key in FUNCTIONS[name][1]),
                        "CPU reference requires actual CPU tensor inputs")
                require(all(type(bound.arguments[key]) is bool for key in
                            ("output_final_state", "use_qk_l2norm_in_kernel") if key in bound.arguments),
                        "CPU reference requires explicit boolean control flags")
                if "chunk_size" in bound.arguments:
                    require(type(bound.arguments["chunk_size"]) is int and
                            1 <= bound.arguments["chunk_size"] <= 256,
                            "CPU reference chunk size exceeds its bounded contract")
                evidence["calls"][name] += 1
                result = original(*args, **kwargs)
                _cpu_values(result, torch)
                require(not torch.cuda.is_initialized(), "CPU reference unexpectedly initialized CUDA")
                return result
            return call

        replacements = {name: guarded(name, original) for name, original in references.items()}
        # All provenance and argument guards are prepared before any binding is changed.
        require(all(model.__dict__.get(name) is original for name, original in originals.items()),
                "CPU reference bindings changed before installation")
        model.__dict__.update(replacements)
        try:
            yield evidence
            require(all(model.__dict__.get(name) is replacement for name, replacement in replacements.items()),
                    "CPU reference bindings changed during evaluation")
            verify(reference, runtime)
            require(not torch.cuda.is_initialized(), "CPU evaluation initialized CUDA")
        finally:
            model.__dict__.update(originals)
            evidence["bindings_restored"] = all(model.__dict__.get(name) is original for name, original in originals.items())
            evidence["cuda_initialized"] = bool(torch.cuda.is_initialized())
    finally:
        if acquired:
            module_lock.release()
        _LOCK.release()
