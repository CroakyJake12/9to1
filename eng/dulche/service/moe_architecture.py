"""Data-only MoE discovery for Thunder; no kernel, model or remote code is loaded.

V6 s2.B.c.iv.1–6 separates architecture descriptions from the execution owner.
This module reuses the catalogue's container validators, reads bounded headers
and tokenizer assets, and describes the observed graph requirements. It never
marks an architecture, operator, adapter, or GPU as qualified for inference.

Descriptions follow the published Qwen/Mixtral configuration and tensor names:
https://github.com/huggingface/transformers/tree/main/src/transformers/models/qwen3_moe
https://github.com/huggingface/transformers/tree/main/src/transformers/models/mixtral
https://github.com/ggml-org/llama.cpp/blob/master/gguf-py/gguf/constants.py
"""

from __future__ import annotations

from collections import Counter
from dataclasses import dataclass
import hashlib
import json
import math
import os
from pathlib import Path
import re
import stat

from model_formats import (
    MAX_HEADER, MAX_PARAMETERS, check_tokenizer, gguf_header, inspect_model,
    open_gguf_snapshot, read_safetensors_snapshot, safe_relative, shard_paths,
)

DISCOVERY_VERSION = "thunder-moe-metadata-v1"
MAX_TENSORS = 200_000
TOKENIZER_FILES = (
    "tokenizer.json", "tokenizer_config.json", "tokenizer.model", "vocab.json",
    "vocab.txt", "merges.txt", "special_tokens_map.json", "added_tokens.json",
    "chat_template.jinja", "sentencepiece.bpe.model", "spiece.model",
)
# Labels identify on-disk formats, not available kernels. Unnamed supported
# container types retain their exact numeric discriminator below.
GGML_TYPES = {0: "F32", 1: "F16", 2: "Q4_0", 3: "Q4_1", 6: "Q5_0",
              7: "Q5_1", 8: "Q8_0", 9: "Q8_1", 10: "Q2_K", 11: "Q3_K",
              12: "Q4_K", 13: "Q5_K", 14: "Q6_K", 15: "Q8_K", 24: "I8",
              25: "I16", 26: "I32", 27: "I64", 28: "F64", 30: "BF16"}


class MoEArchitectureError(ValueError):
    """Invalid or contradictory local architecture data, safe for a caller to report."""


@dataclass(frozen=True)
class Architecture:
    family: str
    hf_names: tuple[str, ...]
    gguf_names: tuple[str, ...]
    expert_fields: tuple[str, ...]
    intermediate_field: str
    shared_expert: bool = False


# These are geometry-independent graph descriptions, never checkpoint launchers.
# New families extend this registry without modifying placement or lifecycle code.
ARCHITECTURES = (
    Architecture("qwen2_moe", ("qwen2_moe",), ("qwen2moe",),
                 ("num_experts", "num_local_experts"), "moe_intermediate_size", True),
    Architecture("qwen3_moe", ("qwen3_moe",), ("qwen3moe",),
                 ("num_experts", "num_local_experts"), "moe_intermediate_size"),
    Architecture("mixtral", ("mixtral",), ("llama", "mixtral"),
                 ("num_local_experts", "num_experts"), "intermediate_size"),
)
DENSE_HF = frozenset({"llama", "mistral", "qwen2", "qwen3", "gemma", "gemma2", "gemma3"})
BASE_OPERATORS = frozenset({"embedding", "linear", "normalization.rmsnorm", "position.rope",
                            "attention.gqa", "state.kv_cache", "routing.topk",
                            "routing.softmax", "experts.gated_mlp", "experts.weighted_sum"})
KNOWN_ACTIVATIONS = frozenset({"silu"})
KNOWN_HF_QUANTIZATIONS = frozenset({"awq", "gptq", "bitsandbytes", "fp8", "fbgemm_fp8",
                                    "compressed-tensors", "hqq", "quanto", "torchao"})


def _digest(value):
    try:
        encoded = json.dumps(value, sort_keys=True, separators=(",", ":"),
                             ensure_ascii=False, allow_nan=False).encode("utf-8")
    except (TypeError, ValueError) as exc:
        raise MoEArchitectureError("Identity and metadata must be finite JSON data") from exc
    return hashlib.sha256(encoded).hexdigest()


def _stat_fields(st):
    return {"device": st.st_dev, "inode": st.st_ino, "bytes": st.st_size,
            "mtime_ns": st.st_mtime_ns, "ctime_ns": st.st_ctime_ns}


def _stat(path):
    return _stat_fields(path.stat())


def _unchanged(path, before):
    if _stat(path) != before:
        raise MoEArchitectureError("Model metadata changed during discovery: " + path.name)


def _small_file(path, root, sources, *, limit=MAX_HEADER):
    before = _stat(path)
    if not path.is_file() or before["bytes"] > limit:
        raise MoEArchitectureError("Missing or oversized metadata asset: " + path.name)
    # Keep existing, validated metadata symlinks usable, but do not follow a
    # replacement of their resolved target after the size/type observation.
    resolved = path.resolve(strict=True)
    fd = os.open(resolved, os.O_RDONLY | os.O_CLOEXEC | os.O_NONBLOCK | os.O_NOFOLLOW)
    with os.fdopen(fd, "rb") as stream:
        opened = os.fstat(stream.fileno())
        if not stat.S_ISREG(opened.st_mode) or _stat_fields(opened) != before:
            raise MoEArchitectureError("Metadata asset is not the observed regular file: " + path.name)
        # A growing file cannot bypass the cap before the final race check.
        data = stream.read(min(before["bytes"], limit) + 1)
        if _stat_fields(os.fstat(stream.fileno())) != before:
            raise MoEArchitectureError("Model metadata changed during discovery: " + path.name)
    _unchanged(path, before)
    if len(data) > limit or len(data) != before["bytes"]:
        raise MoEArchitectureError("Truncated metadata asset: " + path.name)
    record = {"path": path.relative_to(root).as_posix(), "bytes": len(data),
              "sha256": hashlib.sha256(data).hexdigest(), "scope": "complete_metadata_asset",
              "_snapshot": before}
    sources.append(record)
    return data


def _finish_sources(root, sources):
    # Recheck earlier metadata after later shards have been inspected. These
    # local race guards are deliberately excluded from portable content keys.
    for item in sources:
        _unchanged(root / item["path"], item["_snapshot"])
    for item in sources:
        del item["_snapshot"]


def _object(data, label):
    def pairs(items):
        result = {}
        for key, value in items:
            if key in result:
                raise MoEArchitectureError("Duplicate JSON key in " + label)
            result[key] = value
        return result
    try:
        value = json.loads(data, object_pairs_hook=pairs)
    except MoEArchitectureError:
        raise
    except (ValueError, UnicodeError) as exc:
        raise MoEArchitectureError("Invalid JSON in " + label) from exc
    if not isinstance(value, dict):
        raise MoEArchitectureError(label + " must be a JSON object")
    _digest(value)  # Reject NaN/infinite values rather than making an unstable key.
    return value


def _remote_code(config):
    if isinstance(config, dict):
        if config.get("auto_map"):
            raise MoEArchitectureError("Custom repository or tokenizer code is not enabled")
        for value in config.values():
            if isinstance(value, (dict, list)):
                _remote_code(value)
    elif isinstance(config, list):
        for value in config:
            _remote_code(value)


def _number(data, names, *, zero=False):
    values = [(name, data[name]) for name in names if data.get(name) is not None]
    if not values:
        return None
    for name, value in values:
        if type(value) is not int or value < (0 if zero else 1):
            raise MoEArchitectureError(name + " must be a " + ("nonnegative" if zero else "positive") + " integer")
    if len({value for _, value in values}) != 1:
        raise MoEArchitectureError("Conflicting architecture aliases: " + ", ".join(names))
    return values[0][1]


def _hf_data(path):
    sources, tensors = [], {}
    config = _object(_small_file(path / "config.json", path, sources, limit=8 * 1024**2), "config.json")
    _remote_code(config)
    check_tokenizer(path)
    tokenizer = {"embedded": False, "model": None, "class": None, "assets": []}
    for name in TOKENIZER_FILES:
        target = path / name
        if not target.exists():
            continue
        data = _small_file(target, path, sources)
        tokenizer["assets"].append({k: v for k, v in sources[-1].items() if k != "_snapshot"})
        if name in ("tokenizer.json", "tokenizer_config.json"):
            info = _object(data, name)
            _remote_code(info)
            if name == "tokenizer.json":
                model = info.get("model")
                if not isinstance(model, dict) or not isinstance(model.get("type"), str) or not model["type"]:
                    raise MoEArchitectureError("tokenizer.json is missing a tokenizer model")
                tokenizer["model"] = model["type"]
            else:
                tokenizer["class"] = info.get("tokenizer_class")
    generation = path / "generation_config.json"
    if generation.exists():
        _object(_small_file(generation, path, sources, limit=8 * 1024**2), generation.name)
    index = path / "model.safetensors.index.json"
    weights = None
    if index.exists():
        weights = _object(_small_file(index, path, sources, limit=8 * 1024**2), index.name).get("weight_map")
        if not isinstance(weights, dict) or not weights or not all(isinstance(v, str) for v in weights.values()):
            raise MoEArchitectureError("Invalid SafeTensors weight map")
        parts = [path / str(safe_relative(name)) for name in sorted(set(weights.values()))]
    else:
        parts = [path / "model.safetensors"]
    for part in parts:
        if part.suffix != ".safetensors":
            raise MoEArchitectureError("Only SafeTensors weight shards are accepted")
        _, parsed, prefix, header, before = read_safetensors_snapshot(part)
        # Keep the discovery identity finite; the shared validator rejects
        # duplicate keys and named nonfinite constants before structural checks.
        _digest(parsed)
        length = len(header)
        parsed.pop("__metadata__", None)
        relative = part.relative_to(path).as_posix()
        if weights is not None and set(parsed) != {name for name, shard in weights.items() if shard == relative}:
            raise MoEArchitectureError("Tensor index disagrees with shard contents")
        if tensors.keys() & parsed.keys() or len(tensors) + len(parsed) > MAX_TENSORS:
            raise MoEArchitectureError("Duplicate or excessive checkpoint tensor set")
        for name, tensor in parsed.items():
            tensors[name] = {"shape": tensor["shape"], "dtype": tensor["dtype"],
                             "offset": tensor["data_offsets"][0],
                             "bytes": tensor["data_offsets"][1] - tensor["data_offsets"][0], "shard": relative}
        _unchanged(part, before)
        sources.append({"path": relative, "bytes": before["bytes"], "header_bytes": 8 + length,
                        "sha256": hashlib.sha256(prefix + header).hexdigest(), "scope": "header_only",
                        "_snapshot": before})
    _finish_sources(path, sources)
    return config, tensors, tokenizer, sources


def _gguf_data(path):
    metadata, tensors, sources = {}, {}, []
    parts = shard_paths(path)
    for i, part in enumerate(parts):
        values, details = {}, {}
        with open_gguf_snapshot(part) as (handle, before):
            gguf_header(handle, before["bytes"], tensor_details=details, metadata_values=values)
            header_end = handle.tell()
            handle.seek(0)
            prefix = handle.read(header_end)
            if len(prefix) != header_end:
                raise MoEArchitectureError("Truncated GGUF header")
        _unchanged(part, before)
        if len(parts) > 1 and (values.get("split.no") != i or values.get("split.count") != len(parts)):
            raise MoEArchitectureError("Multipart GGUF metadata disagrees with shard sequence")
        if len(parts) == 1 and values.get("split.count", 1) > 1:
            raise MoEArchitectureError("Missing multipart GGUF files")
        if i == 0:
            metadata = values
        else:
            architecture = metadata.get("general.architecture", "")
            for key, value in values.items():
                if (key.startswith((architecture + ".", "tokenizer.")) or key == "general.architecture") and key in metadata and value != metadata[key]:
                    raise MoEArchitectureError("Inconsistent GGUF shard metadata: " + key)
        if tensors.keys() & details.keys() or len(tensors) + len(details) > MAX_TENSORS:
            raise MoEArchitectureError("Duplicate or excessive checkpoint tensor set")
        for name, tensor in details.items():
            tensors[name] = {**tensor, "shard": part.name}
        sources.append({"path": part.name, "bytes": before["bytes"], "header_bytes": header_end,
                        "sha256": hashlib.sha256(prefix).hexdigest(), "scope": "header_only",
                        "_snapshot": before})
    if "split.tensors.count" in metadata and metadata["split.tensors.count"] != len(tensors):
        raise MoEArchitectureError("Incomplete GGUF tensor set")
    tokens = metadata.get("tokenizer.ggml.tokens")
    tokenizer = {"embedded": True, "model": metadata.get("tokenizer.ggml.model"),
                 "pretokenizer": metadata.get("tokenizer.ggml.pre"),
                 "vocabulary_size": len(tokens) if isinstance(tokens, list) else tokens.get("count") if isinstance(tokens, dict) else None,
                 "identity_scope": "embedded in GGUF headers; exact model identity still required"}
    _digest(metadata)
    _finish_sources(path.parent, sources)
    return metadata, tensors, tokenizer, sources


def _description(architecture, fmt, config):
    if fmt == "gguf" and architecture == "llama" and not config.get("llama.expert_count"):
        return None
    return next((item for item in ARCHITECTURES
                 if architecture in (item.gguf_names if fmt == "gguf" else item.hf_names)), None)


def _geometry(config, fmt, architecture, module):
    if fmt == "gguf":
        c = {key[len(architecture) + 1:]: value for key, value in config.items() if key.startswith(architecture + ".")}
        mapping = {"hidden_size": ("embedding_length",), "layers": ("block_count",),
                   "attention_heads": ("attention.head_count",), "kv_heads": ("attention.head_count_kv",),
                   "experts": ("expert_count",), "experts_per_token": ("expert_used_count",),
                   "context_length": ("context_length",), "head_dim": ("attention.key_length",)}
        # A dense intermediate length may coexist with the explicit expert size.
        mapping["expert_intermediate_size"] = ("expert_feed_forward_length",) if "expert_feed_forward_length" in c else ("feed_forward_length",)
        shared = _number(c, ("expert_shared_count",), zero=True)
        shared_size = _number(c, ("expert_shared_feed_forward_length",), zero=True)
    else:
        c = config
        mapping = {"hidden_size": ("hidden_size",), "layers": ("num_hidden_layers",),
                   "attention_heads": ("num_attention_heads",), "kv_heads": ("num_key_value_heads",),
                   "experts": module.expert_fields if module else ("num_experts", "num_local_experts", "n_routed_experts"),
                   "experts_per_token": ("num_experts_per_tok",), "context_length": ("max_position_embeddings",),
                   "head_dim": ("head_dim",), "expert_intermediate_size": (module.intermediate_field,) if module else ("moe_intermediate_size",)}
        shared = _number(c, ("n_shared_experts",), zero=True)
        shared_size = _number(c, ("shared_expert_intermediate_size",), zero=True)
    geometry = {name: _number(c, keys, zero=name == "experts") for name, keys in mapping.items()}
    if geometry["experts"] is not None and geometry["experts_per_token"] is not None and geometry["experts_per_token"] > geometry["experts"]:
        raise MoEArchitectureError("Experts per token exceeds the routed expert count")
    heads, kv = geometry["attention_heads"], geometry["kv_heads"]
    if heads is not None and kv is not None and (kv > heads or heads % kv):
        raise MoEArchitectureError("Attention heads are incompatible with KV heads")
    if module and not module.shared_expert:
        if shared or shared_size:
            raise MoEArchitectureError("Shared experts contradict the described architecture")
        shared = 0
    elif module and module.shared_expert and shared is None and shared_size:
        shared = 1  # Qwen2's declared shared-expert MLP, not a routed expert.
    return geometry, {"count": shared, "intermediate_size": shared_size}


def _layout(tensors, geometry, fmt, packed):
    layouts, layers, expert_tensors = set(), set(), 0
    e, h, width = (geometry.get(key) for key in ("experts", "hidden_size", "expert_intermediate_size"))
    unknown = []
    for name, tensor in tensors.items():
        role, layer, expected, expert = None, None, None, None
        if fmt == "gguf":
            match = re.fullmatch(r"blk\.(\d+)\.ffn_(gate_up|gate|up|down)_exps\.weight", name)
            if match:
                layer, role = int(match[1]), match[2]
                expected = [width, h, e] if role == "down" else [h, 2 * width if width and role == "gate_up" else width, e]
                layouts.add("gguf_grouped_experts")
        else:
            match = re.search(r"(?:^|\.)layers\.(\d+)\.(?:mlp|block_sparse_moe)\.experts\.(?:(\d+)\.)?(gate_up_proj|gate_proj|up_proj|down_proj|w1|w2|w3)(?:\.(weight|qweight))?$", name)
            if match:
                layer, expert, role = int(match[1]), int(match[2]) if match[2] is not None else None, match[3]
                down = role in ("down_proj", "w2")
                expected = [h, width] if down else [2 * width if width and role == "gate_up_proj" else width, h]
                if expert is None:
                    expected = [e, *expected]
                layouts.add("hf_individual_experts" if expert is not None else "hf_grouped_experts")
                if match[4] == "qweight" or packed:
                    expected = None  # Packed storage dimensions are not logical matrix dimensions.
                    layouts.add("packed_expert_storage")
        if role is None:
            if "_exps." in name or ".experts." in name:
                # Scale/zero-point auxiliaries belong to the declared quantisation.
                if not packed or not re.search(r"\.(scales|qzeros|g_idx|weight_scale|weight_scale_inv)$", name):
                    unknown.append(name)
            continue
        expert_tensors += 1
        layers.add(layer)
        if geometry.get("layers") is not None and layer >= geometry["layers"]:
            raise MoEArchitectureError("Expert tensor layer exceeds the declared layer count: " + name)
        if expert is not None and e is not None and expert >= e:
            raise MoEArchitectureError("Expert tensor index exceeds the declared expert count: " + name)
        if expected is not None and (len(tensor["shape"]) != len(expected) or any(want is not None and got != want for got, want in zip(tensor["shape"], expected))):
            raise MoEArchitectureError("Expert tensor shape contradicts the architecture: " + name)
    return {"count": len(tensors), "fingerprint": _digest(tensors), "expert_tensor_count": expert_tensors,
            "expert_layers": sorted(layers), "expert_layouts": sorted(layouts),
            "shape_order": "GGML innermost dimension first" if fmt == "gguf" else "SafeTensors declared dimensions",
            "validation_scope": "observed expert shapes; full graph and runtime remain unqualified",
            "unrecognized_expert_tensors": sorted(unknown)}


def discover_moe(path, *, logical_parameters=None, supported_operators=None, include_tensors=False):
    """Describe a local HF/GGUF checkpoint without loading or hashing its weights.

    Unknown architectures/operators are explicit. ``supported_operators`` is an
    optional backend capability inventory, not numerical qualification evidence.
    Missing inventory leaves every requirement unverified. The default compact
    result retains a tensor-layout digest; ``include_tensors`` adds its raw table.
    Existing format/parameter/tokenizer import guards still apply.
    """
    record = inspect_model(path, logical_parameters=logical_parameters)
    fmt, source = record["format"], Path(record["path"])
    if fmt not in ("gguf", "safetensors"):
        raise MoEArchitectureError("Discover the base model before binding an adapter")
    config, tensors, tokenizer, sources = _gguf_data(source) if fmt == "gguf" else _hf_data(source)
    original_config = config
    if fmt != "gguf" and "text_config" in config:
        if not isinstance(config["text_config"], dict):
            raise MoEArchitectureError("text_config must be a JSON object")
        config = config["text_config"]
    architecture = config.get("general.architecture" if fmt == "gguf" else "model_type")
    if not isinstance(architecture, str) or not architecture:
        raise MoEArchitectureError("Missing model architecture")
    module = _description(architecture, fmt, config)
    geometry, shared = _geometry(config, fmt, architecture, module)
    expert_count = geometry["experts"]
    expert_names = any(".experts." in name or "_exps." in name for name in tensors)
    is_moe = (True if module or expert_count or expert_names
              else False if architecture in DENSE_HF or expert_count == 0 else None)
    if fmt == "gguf":
        counts = Counter(tensor["ggml_type"] for tensor in tensors.values())
        quantization = {"method": "gguf", "declared_file_type": config.get("general.file_type"),
                        "tensor_types": [{"type": typ, "name": GGML_TYPES.get(typ, "ggml_type_" + str(typ)), "count": count}
                                         for typ, count in sorted(counts.items())]}
        dtype_ops = {"tensor.ggml." + str(typ) for typ in counts}
        packed = False  # GGUF dimensions remain logical even for block quantisation.
    else:
        outer_quant, inner_quant = original_config.get("quantization_config"), config.get("quantization_config")
        if outer_quant is not None and inner_quant is not None and outer_quant != inner_quant:
            raise MoEArchitectureError("Conflicting outer and text-model quantisation declarations")
        quant = inner_quant if inner_quant is not None else outer_quant
        if quant is not None and not isinstance(quant, dict):
            raise MoEArchitectureError("quantization_config must be a JSON object")
        method = (quant or {}).get("quant_method")
        if quant and (not isinstance(method, str) or not method.strip()):
            raise MoEArchitectureError("Quantised HF weights require an explicit quant_method")
        if quant and (type(logical_parameters) is not int or logical_parameters <= 0):
            raise MoEArchitectureError("Packed local SafeTensors require a verified logical parameter count")
        counts = Counter(tensor["dtype"] for tensor in tensors.values())
        quantization = {"method": method or "none", "configuration": quant,
                        "source": "declared HF configuration and observed storage dtypes; decoder unqualified",
                        "tensor_types": [{"name": dtype, "count": count} for dtype, count in sorted(counts.items())]}
        dtype_ops = {"tensor.safetensors." + dtype for dtype in counts}
        packed = bool(quant)
    observed_parameters = sum(math.prod(tensor["shape"]) for tensor in tensors.values())
    if max(observed_parameters, logical_parameters or 0) > MAX_PARAMETERS:
        raise MoEArchitectureError("Checkpoint exceeds 500B total-parameter ceiling")
    layout = _layout(tensors, geometry, fmt, packed)
    required, unknown, missing = set(), set(), []
    activation = config.get("hidden_act") if fmt != "gguf" else config.get(architecture + ".activation")
    if module:
        required.update(BASE_OPERATORS)
        # SiLU is part of these named GGUF architecture definitions. HF can
        # explicitly override it, and an unknown override is never substituted.
        if fmt == "gguf" and activation is None:
            activation = "silu"
        if activation is None:
            missing.append("hidden_act")
        elif not isinstance(activation, str) or not activation:
            raise MoEArchitectureError("Activation must be a nonempty operator name")
        else:
            required.add("activation." + activation)
            if activation not in KNOWN_ACTIVATIONS:
                unknown.add("activation." + activation)
        for key in ("hidden_size", "layers", "attention_heads", "kv_heads", "experts", "experts_per_token", "expert_intermediate_size"):
            if geometry[key] is None:
                missing.append(key)
        if not layout["expert_tensor_count"]:
            missing.append("expert_tensors")
        if module.shared_expert:
            required.add("experts.shared_gated_mlp")
            required.add("activation.sigmoid")
            if shared["intermediate_size"] is None:
                missing.append("shared_expert_intermediate_size")
    elif is_moe is not False:
        unknown.add("architecture." + architecture)
        required.add("architecture." + architecture)
    if is_moe is not False:
        required.update(dtype_ops)
        if packed:
            operator = "quantization.hf." + quantization["method"]
            required.add(operator)
            if quantization["method"] not in KNOWN_HF_QUANTIZATIONS:
                unknown.add(operator)
        if layout["unrecognized_expert_tensors"]:
            unknown.add("layout.unrecognized_expert_tensors")
            required.add("layout.unrecognized_expert_tensors")
        if not tokenizer.get("model") and not tokenizer.get("assets"):
            missing.append("tokenizer")
    layer_types = config.get("layer_types") if fmt != "gguf" else None
    if layer_types is None:
        layer_types = []
    if not isinstance(layer_types, list) or not all(isinstance(x, str) for x in layer_types):
        raise MoEArchitectureError("layer_types must be a list of operator names")
    for kind in layer_types:
        if kind != "full_attention":
            unknown.add("attention." + kind)
            required.add("attention." + kind)
    score = config.get("scoring_func") if fmt != "gguf" else config.get(architecture + ".expert_gating_func")
    if score is not None and score != "softmax":
        operator = "routing." + ("gguf." if fmt == "gguf" else "") + str(score)
        required.add(operator)
        unknown.add(operator)
    if fmt != "gguf":
        rope = config.get("rope_parameters")
        if rope is None:
            rope = config.get("rope_scaling")
        if rope is not None and not isinstance(rope, dict):
            raise MoEArchitectureError("RoPE parameters must be a JSON object")
        if rope:
            kind = rope.get("rope_type", rope.get("type"))
            if kind is not None:
                operator = "position.rope." + str(kind)
                required.add(operator)
                if kind not in ("default", "linear", "dynamic", "yarn", "longrope", "llama3"):
                    unknown.add(operator)
        if original_config is not config and original_config.get("vision_config"):
            required.add("modality.vision")
            unknown.add("modality.vision")
        _number(config, ("decoder_sparse_step",))
        dense_layers = config.get("mlp_only_layers")
        if dense_layers is not None and (not isinstance(dense_layers, list)
                or any(type(i) is not int or i < 0 or geometry["layers"] is not None and i >= geometry["layers"] for i in dense_layers)
                or len(set(dense_layers)) != len(dense_layers)):
            raise MoEArchitectureError("mlp_only_layers must contain unique declared layer indices")
    normalise = config.get("norm_topk_prob") if fmt != "gguf" else config.get(architecture + ".expert_weights_norm")
    if normalise is not None and type(normalise) is not bool:
        raise MoEArchitectureError("Top-k normalisation must be a boolean")
    if supported_operators is not None:
        if not isinstance(supported_operators, (list, tuple, set, frozenset)) or not all(isinstance(x, str) and x for x in supported_operators):
            raise MoEArchitectureError("Operator capabilities must be an explicit collection of names")
        unsupported = sorted(required - set(supported_operators))
    else:
        unsupported = None
    state = ("not_moe" if is_moe is False else "unsupported" if unknown or unsupported
             else "incomplete" if missing else "unqualified")
    result = {"schema_version": 1, "discovery_version": DISCOVERY_VERSION, "format": fmt,
              "architecture": architecture, "family": module.family if module else None, "is_moe": is_moe,
              "state": state, "ready": False, "runtime_qualified": False, "geometry": geometry,
              "routing": {"experts_per_token": geometry["experts_per_token"],
                          "normalise_topk": normalise,
                          "configuration": {key: value for key, value in config.items()
                                            if (key in ("decoder_sparse_step", "mlp_only_layers", "scoring_func", "topk_method", "n_group", "topk_group", "routed_scaling_factor")
                                                or fmt == "gguf" and key.startswith(architecture + ".expert"))}},
              "shared_experts": shared, "attention": {"kind": "gqa" if module else "unknown", "state": "kv_cache" if module else "unknown", "layer_types": layer_types},
              "tokenizer": tokenizer, "tensor_layout": layout, "quantization": quantization,
              "required_operators": sorted(required), "unknown_operators": sorted(unknown),
              "unsupported_operators": unsupported,
              "unverified_operators": sorted(required) if supported_operators is None else [],
              "missing_metadata": sorted(set(missing)), "sources": sources,
              "evidence": {"scope": "metadata_only", "weight_bytes_hashed": False,
                           "inference_executed": False, "adapter_application_verified": False}}
    result["metadata_fingerprint"] = _digest({"version": DISCOVERY_VERSION, "configuration": original_config,
                                              "tensor_layout": layout, "tokenizer": tokenizer, "sources": sources})
    if include_tensors:
        result["tensors"] = tensors
    return result


def profile_fingerprint(discovery, *, model_identity, tokenizer_identity, adapter_identity,
                        engine_identity, backend_identity, hardware_identity, resource_policy):
    """Key evidence by caller-verified content/software/device/policy identities.

    ``model_identity`` must cover every full shard, ``engine_identity`` the engine
    and operator versions, and ``backend_identity`` the backend and driver pins.
    Adapter ``None`` explicitly means no adapter. This function never converts a
    header digest, filesystem timestamp or caller declaration into qualification.
    """
    if not isinstance(discovery, dict) or discovery.get("discovery_version") != DISCOVERY_VERSION:
        raise MoEArchitectureError("A current architecture discovery record is required")
    metadata = discovery.get("metadata_fingerprint")
    if not isinstance(metadata, str) or not re.fullmatch(r"[0-9a-f]{64}", metadata):
        raise MoEArchitectureError("Missing architecture metadata fingerprint")
    identities = {"model": model_identity, "tokenizer": tokenizer_identity,
                  "engine": engine_identity, "backend": backend_identity,
                  "hardware": hardware_identity, "resource_policy": resource_policy}
    for name, value in identities.items():
        if not isinstance(value, (str, dict, list, tuple)) or not value or isinstance(value, str) and not value.strip():
            raise MoEArchitectureError("An explicit " + name + " identity is required")
    if adapter_identity is not None and (not isinstance(adapter_identity, (str, dict, list, tuple)) or not adapter_identity or isinstance(adapter_identity, str) and not adapter_identity.strip()):
        raise MoEArchitectureError("Adapter identity must be explicit, or None for no adapter")
    return _digest({"schema_version": 1, "discovery_version": DISCOVERY_VERSION,
                    "metadata": metadata, "identities": identities, "adapter": adapter_identity})
