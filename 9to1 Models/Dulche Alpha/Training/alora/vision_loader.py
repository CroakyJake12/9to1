"""Frozen Qwen4Exp and released Qwen4 MoE GGUF vision mapping.

The mapping reverses the local llama.cpp Qwen3VL converter's merger renaming
and temporal Conv3D split. It does not prove parity with the serving encoder,
handle training rows, or claim that the text backend consumes image features.
Caller must use the existing CPU resource guard and SDK lock.
"""
from __future__ import annotations

import hashlib
import io
import json
from pathlib import Path
import warnings

from custody.artifacts import _open_regular, checked_path
from .compute import check_compute


def _sha(path):
    with _open_regular(Path(path)) as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def read_image(path, *, expected_sha256, max_bytes=20 * 1024 * 1024, max_pixels=16_000_000):
    """Read actual pinned PNG/JPEG bytes; reject missing, malformed or oversized images."""
    from PIL import Image, UnidentifiedImageError

    path = Path(path)
    if (type(expected_sha256) is not str or len(expected_sha256) != 64
            or path.is_symlink() or not path.is_file() or path.stat().st_size > max_bytes):
        raise ValueError("Invalid image path, size or pin")
    with _open_regular(path) as stream:
        data = stream.read(max_bytes + 1)
    if len(data) > max_bytes or hashlib.sha256(data).hexdigest() != expected_sha256:
        raise ValueError("Image bytes differ from the pinned SHA-256")
    try:
        with warnings.catch_warnings():
            warnings.simplefilter("error", Image.DecompressionBombWarning)
            with Image.open(io.BytesIO(data)) as probe:
                if probe.format not in {"PNG", "JPEG"} or probe.width * probe.height > max_pixels:
                    raise ValueError("Unsupported image format or pixel count")
                probe.verify()
            with Image.open(io.BytesIO(data)) as image:
                image.load()
                size, original_mode = image.size, image.mode
                rgb = image.convert("RGB")
    except (OSError, SyntaxError, UnidentifiedImageError, Image.DecompressionBombError,
            Image.DecompressionBombWarning) as error:
        raise ValueError("Malformed or unsafe image") from error
    return rgb, {"path": str(path), "sha256": expected_sha256,
                 "dimensions": list(size), "original_mode": original_mode, "decoded_mode": "RGB"}


def load_frozen_vision(mmproj, *, mmproj_sha256, config, config_sha256):
    """Map one pinned real mmproj into the installed native CPU vision graph."""
    import numpy as np
    import torch
    from gguf import GGUFReader, GGMLQuantizationType, quants
    from transformers.models.qwen4_exp.configuration_qwen4_exp import Qwen4ExpVisionConfig
    from transformers.models.qwen4_exp.modeling_qwen4_exp import (
        Qwen4ExpVisionModel, Qwen4ExpVisionRotaryEmbedding,
    )

    mmproj, config = Path(mmproj), Path(config)
    checked_path(mmproj, directory=False)
    checked_path(config, directory=False)
    check_compute(device="cpu")
    if _sha(mmproj) != mmproj_sha256 or _sha(config) != config_sha256:
        raise ValueError("Vision model or configuration hash mismatch")
    document = json.loads(config.read_bytes())
    vision = document.get("vision_config")
    families = {"qwen4_exp": ("Qwen4ExpForConditionalGeneration", "qwen4_exp_vision"),
                "qwen4_moe": ("Qwen4MoeForConditionalGeneration", "qwen4_moe_vision")}
    family = families.get(document.get("model_type"))
    if (family is None or document.get("architectures") != [family[0]]
            or type(vision) is not dict or vision.get("deepstack_visual_indexes") != []
            or vision.get("model_type", family[1]) != family[1]
            or vision.get("out_hidden_size") != document.get("text_config", {}).get("hidden_size")):
        raise ValueError("Unsupported vision architecture")
    reader = GGUFReader(mmproj, mode="r")
    def field(name):
        value = reader.get_field(name)
        if value is None:
            raise ValueError("Missing vision metadata: " + name)
        return value.contents()
    expected = {
        "general.architecture": "clip", "general.type": "mmproj",
        "clip.has_vision_encoder": True, "clip.projector_type": "qwen3vl_merger",
        "clip.vision.embedding_length": vision["hidden_size"],
        "clip.vision.feed_forward_length": vision["intermediate_size"],
        "clip.vision.block_count": vision["depth"],
        "clip.vision.attention.head_count": vision["num_heads"],
        "clip.vision.patch_size": vision["patch_size"],
        "clip.vision.projection_dim": vision["out_hidden_size"],
        "clip.vision.spatial_merge_size": vision["spatial_merge_size"],
    }
    if any(field(key) != value for key, value in expected.items()):
        raise ValueError("Vision GGUF metadata differs from the pinned native config")
    if vision["temporal_patch_size"] != 2:
        raise ValueError("Only the converter's two-part temporal patch is mapped")
    source = {tensor.name: tensor for tensor in reader.tensors}
    if len(source) != len(reader.tensors):
        raise ValueError("Duplicate vision tensor")
    native_vision = dict(vision, model_type="qwen4_exp_vision")
    config_obj = Qwen4ExpVisionConfig(**native_vision)
    config_obj._attn_implementation = "eager"
    with torch.device("meta"):
        model = Qwen4ExpVisionModel(config_obj)
    # Rotary frequencies are nonpersistent buffers computed from configuration,
    # not GGUF weights. Construct them on the actual CPU, not the meta device.
    model.rotary_pos_emb = Qwen4ExpVisionRotaryEmbedding(config_obj)
    mapping = {
        "pos_embed.weight": "v.position_embd.weight",
        "patch_embed.proj.bias": "v.patch_embd.bias",
        "merger.norm.weight": "v.post_ln.weight",
        "merger.norm.bias": "v.post_ln.bias",
        "merger.linear_fc1.weight": "mm.0.weight",
        "merger.linear_fc1.bias": "mm.0.bias",
        "merger.linear_fc2.weight": "mm.2.weight",
        "merger.linear_fc2.bias": "mm.2.bias",
    }
    layer_names = {"attn.qkv": "attn_qkv", "attn.proj": "attn_out",
                   "mlp.linear_fc1": "ffn_up", "mlp.linear_fc2": "ffn_down",
                   "norm1": "ln1", "norm2": "ln2"}
    for index in range(vision["depth"]):
        for native, gguf_name in layer_names.items():
            for suffix in ("weight", "bias"):
                mapping[f"blocks.{index}.{native}.{suffix}"] = f"v.blk.{index}.{gguf_name}.{suffix}"
    expected_sources = set(mapping.values()) | {"v.patch_embd.weight", "v.patch_embd.weight.1"}
    if set(source) != expected_sources:
        raise ValueError("Vision tensor inventory differs from the mapped architecture")

    def decode(name):
        check_compute(device="cpu")
        tensor = source[name]
        if tensor.tensor_type not in (GGMLQuantizationType.F32, GGMLQuantizationType.BF16):
            raise ValueError("Unsupported vision tensor encoding")
        array = np.array(quants.dequantize(tensor.data, tensor.tensor_type), dtype=np.float32, copy=True)
        if not np.isfinite(array).all():
            raise ValueError("Nonfinite vision weights")
        return torch.from_numpy(array)

    parameters = dict(model.named_parameters())
    if set(parameters) != set(mapping) | {"patch_embed.proj.weight"}:
        raise ValueError("Installed native vision parameters differ from the mapping")
    def assign(name, value):
        if tuple(parameters[name].shape) != tuple(value.shape):
            raise ValueError("Vision tensor shape mismatch: " + name)
        parent, _, leaf = name.rpartition(".")
        setattr(model.get_submodule(parent), leaf, torch.nn.Parameter(value, requires_grad=False))
    for name, gguf_name in mapping.items():
        assign(name, decode(gguf_name))
    assign("patch_embed.proj.weight",
           torch.stack((decode("v.patch_embd.weight"), decode("v.patch_embd.weight.1")), dim=2))
    if any(p.device.type != "cpu" or p.requires_grad for p in model.parameters()):
        raise ValueError("Frozen vision graph was not fully materialized on CPU")
    if any(b.device.type == "meta" for b in model.buffers()):
        raise ValueError("Unmaterialized native vision buffer")
    if _sha(mmproj) != mmproj_sha256 or _sha(config) != config_sha256:
        raise ValueError("Vision source changed during mapping")
    model.eval()
    return model
