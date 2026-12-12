"""Pinned native single-image input for the existing ALORA paged training session.

Vision runs frozen on CPU; the existing compute scope owns decoder execution.
The token dataset remains under custody. Its image sidecar and vision sources
are separately pinned in the session/checkpoint identity. No cached Flash-Next
features, remote model code, or implicit GPU admission are accepted.
"""
from __future__ import annotations
import hashlib
import inspect
import json
from pathlib import Path
import re
from types import SimpleNamespace

import torch
from custody.artifacts import _open_regular
from .compute import check_compute
from .paging import PagedLinear
from .paged_loss import streaming_cross_entropy
from .vision_loader import load_frozen_vision, read_image, _sha

_SHA = re.compile(r"[0-9a-f]{64}")


def _json_pin(path, digest, limit=4 * 1024 * 1024):
    if not isinstance(digest, str) or not _SHA.fullmatch(digest):
        raise ValueError("A source SHA-256 is required")
    with _open_regular(Path(path)) as stream:
        data = stream.read(limit + 1)
    if len(data) > limit or hashlib.sha256(data).hexdigest() != digest:
        raise ValueError("Pinned JSON changed or exceeds its size bound")
    return json.loads(data)


def _canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"), allow_nan=False).encode()


class VisionTrainingInput:
    """Own the frozen encoder and a separately pinned per-row image manifest.

    Sidecar schema 1: token_manifest_sha256, base_model_sha256 and images;
    images maps sample ID to {path, sha256, pixel_budget}. Paths are relative to
    the admitted token dataset root. Absence means a text-only sample.
    """
    def __init__(self, *, manifest, manifest_sha256, mmproj, mmproj_sha256,
                 config, config_sha256, processor_config, processor_sha256):
        from transformers.models.qwen2_vl.image_processing_pil_qwen2_vl import Qwen2VLImageProcessorPil
        self.manifest = Path(manifest)
        self.manifest_sha256 = manifest_sha256
        sidecar = _json_pin(self.manifest, manifest_sha256)
        if (type(sidecar) is not dict or set(sidecar) != {"schema", "token_manifest_sha256", "base_model_sha256", "images"}
                or sidecar["schema"] != 1 or type(sidecar["images"]) is not dict
                or not sidecar["images"] or len(sidecar["images"]) > 100000
                or any(not isinstance(sidecar[k], str) or not _SHA.fullmatch(sidecar[k]) for k in ("token_manifest_sha256", "base_model_sha256"))):
            raise ValueError("Invalid image sidecar identity")
        for sample, image in sidecar["images"].items():
            if (not isinstance(sample, str) or not sample or type(image) is not dict
                    or set(image) != {"path", "sha256", "pixel_budget"}
                    or not isinstance(image["path"], str) or Path(image["path"]).is_absolute()
                    or ".." in Path(image["path"]).parts or not isinstance(image["sha256"], str)
                    or not _SHA.fullmatch(image["sha256"]) or type(image["pixel_budget"]) is not int
                    or not 16384 <= image["pixel_budget"] <= 262144):
                raise ValueError("Invalid image record")
        doc = _json_pin(config, config_sha256)
        vision = doc["vision_config"]
        processor = _json_pin(processor_config, processor_sha256)
        for name, expected in (("patch_size", vision["patch_size"]), ("temporal_patch_size", vision["temporal_patch_size"]), ("merge_size", vision["spatial_merge_size"])):
            if processor.get(name) != expected:
                raise ValueError("Image processor geometry differs from model")
        self.processor = Qwen2VLImageProcessorPil(**{k: processor[k] for k in ("size", "patch_size", "temporal_patch_size", "merge_size", "image_mean", "image_std")})
        self.encoder = load_frozen_vision(mmproj, mmproj_sha256=mmproj_sha256, config=config, config_sha256=config_sha256)
        self._hooks = [block.register_forward_pre_hook(lambda *_: check_compute(device="cpu")) for block in self.encoder.blocks]
        self.vision_config = vision
        self.image_token_id = doc["image_token_id"]
        self.video_token_id = doc.get("video_token_id")
        self.identity = {"kind": "frozen-native-single-image-v1", "sidecar_sha256": manifest_sha256,
                         "token_manifest_sha256": sidecar["token_manifest_sha256"], "base_model_sha256": sidecar["base_model_sha256"],
                         "config_sha256": hashlib.sha256(_canonical(doc)).hexdigest(), "config_file_sha256": config_sha256,
                         "mmproj_sha256": mmproj_sha256, "processor_sha256": processor_sha256,
                         "encoder_source_sha256": _sha(Path(inspect.getfile(type(self.encoder))).resolve(strict=True)),
                         "processor_source_sha256": _sha(Path(inspect.getfile(type(self.processor))).resolve(strict=True)),
                         "backend_source_sha256": _sha(Path(__file__).resolve(strict=True)),
                         "vision_loader_sha256": _sha(Path(inspect.getfile(load_frozen_vision)).resolve(strict=True)), "dtype": "float32", "vision_device": "cpu",
                         "image_token_id": self.image_token_id, "selection_calibration": "token-dataset-bound profile; not image-aware calibration"}

    def record_for(self, dataset, row):
        if dataset.manifest_sha256 != self.identity["token_manifest_sha256"]:
            raise ValueError("Token dataset does not match image sidecar")
        sidecar = _json_pin(self.manifest, self.manifest_sha256)
        image = sidecar["images"].get(row["id"])
        has_image = self.image_token_id in row["input_ids"]
        if (image is not None) != has_image or (self.video_token_id is not None and self.video_token_id in row["input_ids"]):
            raise ValueError("Image sidecar, token placeholders or unsupported video differ")
        return image

    def loss(self, model, dataset, row, record, batch, *, token_rows):
        if model.alora_loader_report["config_sha256"] != self.identity["config_sha256"] or model.alora_loader_report["source_identity"] != self.identity["base_model_sha256"]:
            raise ValueError("Decoder and vision identities differ")
        if self.record_for(dataset, row) != record:
            raise ValueError("Image record changed during update")
        image, _ = read_image(Path(dataset.dataset_root) / record["path"], expected_sha256=record["sha256"])
        check_compute(device="cpu")
        data = self.processor(images=image, return_tensors="pt", size={"shortest_edge": record["pixel_budget"], "longest_edge": record["pixel_budget"]})
        grid = data["image_grid_thw"]
        merge = self.vision_config["spatial_merge_size"]
        if tuple(grid.shape) != (1, 3):
            raise ValueError("Only one image per training row is supported")
        t, h, w = grid[0].tolist()
        if t != 1 or h <= 0 or w <= 0 or h % merge or w % merge or h * w * self.vision_config["patch_size"] ** 2 > record["pixel_budget"]:
            raise ValueError("Image grid exceeds the bounded single-image recipe")
        with torch.no_grad():
            features = self.encoder(data["pixel_values"].float(), grid_thw=grid).pooler_output
        check_compute(device="cpu")
        if (features.dtype != torch.float32 or features.shape != (h * w // (merge * merge), model.config.hidden_size)
                or not bool(torch.isfinite(features).all()) or any(p.requires_grad or p.grad is not None for p in self.encoder.parameters())):
            raise ValueError("Frozen encoder output or state is invalid")
        check_compute(device=model.lm_head.device)
        return visual_causal_loss(model, **batch, image_features=features.to(model.lm_head.device),
                                  grid=grid.to(model.lm_head.device), vision_config=self.vision_config,
                                  image_token_id=self.image_token_id, token_rows=token_rows)


def visual_causal_loss(model, *, input_ids, attention_mask, labels, image_features, grid, vision_config, image_token_id, token_rows=16):
    """Reuse the native MRoPE/PLE decoder and ALORA's bounded frozen-head loss."""
    from transformers.models.qwen4_exp.modeling_qwen4_exp import Qwen4ExpForCausalLM, Qwen4ExpModel, load_balancing_loss_func
    device = model.lm_head.device
    if type(model) is not Qwen4ExpForCausalLM or type(model.lm_head) is not PagedLinear:
        raise ValueError("A mapped native paged decoder is required")
    if any(t.device != device for t in (input_ids, attention_mask, labels, image_features, grid)):
        raise ValueError("All decoder inputs must be on its admitted device")
    if (input_ids.ndim != 2 or input_ids.shape[0] != 1 or input_ids.dtype != torch.long
            or labels.dtype != torch.long or labels.shape != input_ids.shape or attention_mask.shape != input_ids.shape
            or not bool((attention_mask == 1).all()) or tuple(grid.shape) != (1, 3) or grid.dtype != torch.long):
        raise ValueError("Expected one unpadded image training sequence")
    mask = input_ids == image_token_id
    positions = torch.where(mask[0])[0]
    t, h, w = grid[0].tolist()
    merge = vision_config["spatial_merge_size"]
    count = t * (h // merge) * (w // merge)
    if (not positions.numel() or int(positions[-1] - positions[0] + 1) != positions.numel()
            or not bool((labels[mask] == -100).all()) or t != 1 or h <= 0 or w <= 0 or h % merge or w % merge
            or count != positions.numel() or image_features.shape != (count, model.config.hidden_size)
            or image_features.dtype != torch.float32 or not bool(torch.isfinite(image_features).all())):
        raise ValueError("Image feature, placeholder, grid or label mask differs")
    check_compute(device=device)
    embeds = model.model.embed_tokens(input_ids)
    embeds = embeds.masked_scatter(mask.unsqueeze(-1), image_features.detach().to(embeds.dtype))
    facade = SimpleNamespace(config=SimpleNamespace(vision_config=SimpleNamespace(**vision_config)))
    facade.get_vision_position_ids = Qwen4ExpModel.get_vision_position_ids.__get__(facade)
    rope, _ = Qwen4ExpModel.get_rope_index(facade, input_ids, mm_token_type_ids=mask.long(), image_grid_thw=grid, attention_mask=attention_mask)
    router = bool(model.config.output_router_logits)
    outputs = model.model(inputs_embeds=embeds, attention_mask=attention_mask, position_ids=rope,
                          ple_input_ids=input_ids, use_cache=False, output_router_logits=router, return_dict=True)
    loss = streaming_cross_entropy(outputs.last_hidden_state[:, :-1], model.lm_head, labels[:, 1:], token_rows=token_rows)
    if router:
        loss = loss + model.router_aux_loss_coef * load_balancing_loss_func(outputs.router_logits, model.num_experts, model.num_experts_per_tok, attention_mask).to(loss.device)
    return loss
