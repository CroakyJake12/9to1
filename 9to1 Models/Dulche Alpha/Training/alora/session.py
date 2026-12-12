"""Bounded adapter-only optimizer updates and exact checkpoint continuation.

The model is supplied by its independently admitted loader. This module neither
loads weights, obtains devices, starts services nor promotes a trained candidate.
"""
from __future__ import annotations

import copy
import hashlib
import json
import math
import re
import threading

import torch

from .adapters import SelectedExperts, adapter_plan, trainable_adapters
from .checkpoints import CheckpointPublisher
from .data import TrainingDataset
from .profile import ActivationProfiler
from .compute import compute_scope, check_compute, validate_cuda_admission
from .read_limits import FingerprintCapacityExceeded
from .training_performance import UpdateProfile

_SHA = re.compile(r"[a-f0-9]{64}")


class ComputeInterrupted(RuntimeError):
    """No optimizer update was committed; checkpoint the current completed state."""


def _copy_cpu(value):
    if isinstance(value, torch.Tensor):
        return value.detach().cpu().clone()
    if isinstance(value, dict):
        return {k: _copy_cpu(v) for k, v in value.items()}
    if isinstance(value, list):
        return [_copy_cpu(v) for v in value]
    if isinstance(value, tuple):
        return tuple(_copy_cpu(v) for v in value)
    return copy.deepcopy(value)


def _finite(value):
    if isinstance(value, torch.Tensor):
        return bool(torch.isfinite(value).all())
    if isinstance(value, dict):
        return all(_finite(v) for v in value.values())
    if isinstance(value, (tuple, list)):
        return all(_finite(v) for v in value)
    return not isinstance(value, float) or math.isfinite(value)


def _digest(parameters):
    digest = hashlib.sha256()
    for name, parameter in parameters.items():
        value = parameter.detach().cpu().contiguous()
        digest.update(json.dumps([name, str(value.dtype), list(value.shape)]).encode())
        digest.update(memoryview(value.reshape(-1).view(torch.uint8).numpy()))
    return digest.hexdigest()


def _loader_identity(model):
    report = getattr(model, "alora_loader_report", None)
    if report is None:
        return None
    keys = ("source_identity", "config_sha256", "execution_config_sha256",
            "native_modeling_sha256", "native_configuration_sha256", "backend_source_sha256",
            "native_class", "transformers_version", "device", "dtype", "chunk_rows",
            "physical_gpu_uuid", "reference_kernel_policy_sha256")
    if type(report) is not dict or any(key not in report for key in keys):
        raise ValueError("The paged loader identity is incomplete")
    for key in keys[:6]:
        if type(report[key]) is not str or not _SHA.fullmatch(report[key]):
            raise ValueError("Paged loader source/configuration digests are invalid")
    policy_sha = report["reference_kernel_policy_sha256"]
    if type(policy_sha) is not str or not _SHA.fullmatch(policy_sha):
        raise ValueError("Paged reference kernel policy digest is invalid")
    physical = report["physical_gpu_uuid"]
    if ((report["device"] == "cpu" and physical is not None)
            or (report["device"] != "cpu" and (type(physical) is not str
                                               or not physical.startswith("GPU-")))):
        raise ValueError("Paged physical device identity is invalid")
    manifest = report.get("backend_source_manifest")
    if type(manifest) is not dict:
        raise ValueError("The paged backend source manifest is missing")
    manifest_sha = hashlib.sha256(json.dumps(manifest, sort_keys=True,
                                             separators=(",", ":"), allow_nan=False).encode()).hexdigest()
    if manifest_sha != report["backend_source_sha256"]:
        raise ValueError("The paged backend source manifest digest differs")
    config = getattr(model, "config", None)
    if config is None or not callable(getattr(config, "to_dict", None)):
        raise ValueError("A paged native model must retain its execution configuration")
    actual = hashlib.sha256(json.dumps(config.to_dict(), sort_keys=True,
                                      separators=(",", ":"), allow_nan=False).encode()).hexdigest()
    if actual != report["execution_config_sha256"]:
        raise ValueError("Paged model execution configuration changed after loading")
    return copy.deepcopy({key: report[key] for key in keys})


class TrainingSession:
    def __init__(self, model, *, identity, purpose, learning_rate=1e-4, max_grad_norm=1.0,
                 profile=None, expert_budget_per_layer=None, loss_token_rows=128, vision=None):
        if purpose not in {"real_training", "software_test_only"}:
            raise ValueError("An explicit execution purpose is required")
        if (type(identity) is not dict or set(identity) != {
                "base_model_sha256", "dataset_manifest_sha256", "profile_sha256"}
                or any(type(v) is not str or not _SHA.fullmatch(v) for v in identity.values())):
            raise ValueError("Bind the admitted base, dataset manifest and observed profile digests")
        for value in (learning_rate, max_grad_norm):
            if type(value) not in (int, float) or not math.isfinite(value) or value <= 0:
                raise ValueError("Optimizer settings must be finite and positive")
        if type(loss_token_rows) is not int or not 1 <= loss_token_rows <= 4096:
            raise ValueError("Loss token rows must be a bounded positive integer")
        self.loss_token_rows = loss_token_rows
        if purpose == "real_training" and type(profile) is not ActivationProfiler:
            raise ValueError("Real training requires its actual dataset-bound activation profile")
        if profile is not None:
            if type(profile) is not ActivationProfiler:
                raise ValueError("Unsupported activation profile")
            record = profile.to_record()
            source = profile.source_dataset or {}
            if (profile.purpose != purpose or profile.base_model_sha256 != identity["base_model_sha256"]
                    or source.get("manifest_sha256") != identity["dataset_manifest_sha256"]
                    or record["sha256"] != identity["profile_sha256"]):
                raise ValueError("The profile, base, dataset and session purpose do not match")
            expected = profile.select(expert_budget_per_layer, require_all_categories=True)
            actual = {n: tuple(m.expert_ids) for n, m in model.named_modules() if isinstance(m, SelectedExperts)}
            if any(tuple(sorted(expected[n])) != actual.get(n) for n in expected) or set(actual) != set(expected):
                raise ValueError("Installed adapters differ from the observed expert selection")
        from .paged_experts import PagedExperts
        for module in model.modules():
            if isinstance(module, PagedExperts) and (
                    module.source_identity != identity["base_model_sha256"]
                    or module.store.source_identity != module.source_identity):
                raise ValueError("Paged model source differs from the admitted base identity")
        loader_identity = _loader_identity(model)
        if loader_identity is not None and loader_identity["source_identity"] != identity["base_model_sha256"]:
            raise ValueError("Paged loader differs from the admitted base identity")
        self._loader_identity = loader_identity
        self.model = model
        self.parameters = trainable_adapters(model)
        devices = {p.device for p in model.parameters()}
        if len(devices) != 1 or next(iter(devices)).type not in {"cpu", "cuda"}:
            raise ValueError("This backend requires one materialized, independently admitted device")
        self.device = next(iter(devices))
        self.purpose, self.max_grad_norm = purpose, float(max_grad_norm)
        self.optimizer = torch.optim.AdamW(list(self.parameters.values()), lr=learning_rate, weight_decay=0.0)
        self._optimizer_groups = copy.deepcopy(self.optimizer.state_dict()["param_groups"])
        self.identity = {
            **identity,
            "plan": adapter_plan({n: m for n, m in model.named_modules() if isinstance(m, SelectedExperts)}),
            "parameter_order": list(self.parameters),
            "expert_budget_per_layer": expert_budget_per_layer,
            "optimizer": {"kind": "AdamW", "learning_rate": float(learning_rate),
                          "weight_decay": 0.0, "max_grad_norm": self.max_grad_norm},
            "torch_version": str(torch.__version__),
            "device": str(self.device),
        }
        if loader_identity is not None:
            self.identity["loader"] = copy.deepcopy(loader_identity)
            if (model.lm_head.chunk_rows * loss_token_rows
                    * max(8, next(iter(self.parameters.values())).element_size()) > 16 * 1024 * 1024):
                raise ValueError("The streaming loss score tile exceeds its memory bound")
            self.identity["loss"] = {"kind": "streaming-causal-ce-v1", "token_rows": loss_token_rows}
        self.vision = vision
        if vision is not None:
            from .multimodal import VisionTrainingInput
            if (type(vision) is not VisionTrainingInput or purpose != "real_training" or loader_identity is None
                    or vision.identity["base_model_sha256"] != identity["base_model_sha256"]
                    or vision.identity["token_manifest_sha256"] != identity["dataset_manifest_sha256"]
                    or vision.identity["config_sha256"] != loader_identity["config_sha256"]):
                raise ValueError("Vision input differs from the admitted training identity")
            self.identity["vision"] = copy.deepcopy(vision.identity)
            self.identity["loss"]["image"] = "frozen-vision-native-mrope-ple-v1"
        self.updates, self.cursor, self.failed = 0, 0, False
        self._lock = threading.Lock()
        self.last_record = None
        self._owning_thread = None

    def _rng(self):
        result = {"torch_cpu_rng": torch.get_rng_state().cpu().clone()}
        if self.device.type == "cuda":
            result["torch_device_rng"] = torch.cuda.get_rng_state(self.device).cpu().clone()
        return result

    def _restore_rng(self, state):
        torch.set_rng_state(state["torch_cpu_rng"])
        if self.device.type == "cuda":
            torch.cuda.set_rng_state(state["torch_device_rng"], self.device)

    def snapshot(self):
        """Return an owned state; refuse concurrent reads during an update."""
        if self._owning_thread == threading.get_ident():
            return self._snapshot()
        if not self._lock.acquire(blocking=False):
            raise RuntimeError("Cannot read a partially updated training state")
        try:
            return self._snapshot()
        finally:
            self._lock.release()

    def _snapshot(self):
        if self.device.type == "cuda":
            # A revoked compute permit still allows the owned worker to drain
            # and seal its existing state before the supervisor terminates it.
            validate_cuda_admission(self.device, require_permit=False)
            torch.cuda.synchronize(self.device)
        slots = {}
        for name, parameter in self.parameters.items():
            if parameter not in self.optimizer.state:
                continue
            try:
                slots[name] = int(self.optimizer.state[parameter]["step"].item())
            except (KeyError, TypeError, ValueError, OverflowError, AttributeError, RuntimeError):
                if not self.failed:
                    raise
                # Retain raw failed optimizer tensors even when a summary cannot
                # be interpreted. Failed snapshots can never be restored.
                slots[name] = None
        return {
            "schema": 1, "kind": "alora-training", "purpose": self.purpose,
            "identity": copy.deepcopy(self.identity), "updates": self.updates,
            "cursor": self.cursor, "failed": self.failed,
            "adapters": _copy_cpu(self.parameters),
            "optimizer": _copy_cpu(self.optimizer.state_dict()), "optimizer_slots": slots, **self._rng(),
        }

    def record(self, status=None):
        return {
            "schema": 1, "purpose": self.purpose,
            "status": status or ("failed" if self.failed else "completed" if self.updates else "initial"),
            "updates": self.updates, "identity": copy.deepcopy(self.identity),
        }

    def publish_current(self, publisher):
        self._check_publisher(publisher)
        if not self._lock.acquire(blocking=False):
            raise RuntimeError("Cannot publish during an active update")
        self._owning_thread = threading.get_ident()
        try:
            return publisher.publish(self.snapshot(), self.record())
        finally:
            self._owning_thread = None
            self._lock.release()

    def _check_publisher(self, publisher):
        if type(publisher) is not CheckpointPublisher or publisher.purpose != self.purpose:
            raise ValueError("A matching immutable checkpoint publisher is required")

    def step_row(self, dataset, row, publisher, *, before_compute=None):
        performance = UpdateProfile()
        if type(dataset) is not TrainingDataset or dataset.purpose != self.purpose:
            raise ValueError("Training must use a dataset with the exact session purpose")
        if dataset.manifest_sha256 != self.identity["dataset_manifest_sha256"]:
            raise ValueError("The training dataset differs from the pinned session identity")
        self._check_publisher(publisher)
        embedding = self.model.get_input_embeddings()
        if dataset.vocab_size != embedding.num_embeddings:
            raise ValueError("The dataset vocabulary bound differs from the admitted model")
        checked = dataset.snapshot(row)
        image = None
        if self.vision is not None:
            if self.vision.identity != self.identity["vision"]:
                raise ValueError("Vision input identity changed")
            image = self.vision.record_for(dataset, checked)
        performance.count_row(checked)
        performance.mark("row_validation")
        # Device allocation happens only after the admitted compute permit.
        # The base loader supplies exact vocabulary/context bounds to TrainingDataset.
        def loss():
            batch = {field: torch.tensor([checked[field]], dtype=torch.long, device=self.device)
                     for field in ("input_ids", "attention_mask", "labels")}
            if image is not None:
                return self.vision.loss(self.model, dataset, checked, image, batch, token_rows=self.loss_token_rows)
            if self._loader_identity is not None:
                from .paged_loss import native_causal_loss
                return native_causal_loss(self.model, **batch, token_rows=self.loss_token_rows)
            return self.model(**batch, use_cache=False).loss
        source = dict(checked["_source"])
        if image is not None:
            source["image"] = copy.deepcopy(image)
        return self._step(loss, publisher, before_compute, source=source,
                          performance=performance)

    def step_software(self, loss_function, *, publisher=None, before_compute=None):
        if self.purpose != "software_test_only":
            raise ValueError("Arithmetic fixtures cannot enter a real training session")
        if publisher is not None:
            self._check_publisher(publisher)
        return self._step(loss_function, publisher, before_compute, source=None,
                          performance=UpdateProfile())

    def _step(self, loss_function, publisher, before_compute, *, source, performance):
        if not self._lock.acquire(blocking=False):
            raise RuntimeError("Concurrent or reentrant optimizer updates are refused")
        if self.failed:
            self._lock.release()
            raise RuntimeError("This session stopped after a failed update; restore a verified checkpoint")
        self._owning_thread = threading.get_ident()
        attempted_update = self.updates + 1
        optimizer_started = False
        rng_before = None
        try:
            with compute_scope(before_compute, device=self.device):
                if _loader_identity(self.model) != self._loader_identity:
                    raise ValueError("The paged loader identity changed after session admission")
                actual = trainable_adapters(self.model)
                if list(actual) != list(self.parameters) or any(actual[n] is not p for n, p in self.parameters.items()):
                    raise ValueError("The model's trainable parameter identities changed")
                optimized = [p for group in self.optimizer.param_groups for p in group["params"]]
                expected_parameters = list(self.parameters.values())
                if (self.optimizer.state_dict()["param_groups"] != self._optimizer_groups
                        or len(optimized) != len(expected_parameters)
                        or any(actual is not expected for actual, expected in zip(optimized, expected_parameters))):
                    raise ValueError("Optimizer parameters or settings changed after admission")
                check_compute(device=self.device)
                rng_before = self._rng()
                before = {name: p.detach().clone() for name, p in self.parameters.items()}
                before_sha = _digest(before)
                self.optimizer.zero_grad(set_to_none=True)
                self.model.train()
                performance.mark("admission_prepare")
                with torch.enable_grad():
                    loss = loss_function()
                    if not isinstance(loss, torch.Tensor) or loss.ndim != 0 or not torch.isfinite(loss).item():
                        raise ValueError("The training loss must be one finite scalar")
                    performance.mark("forward_loss")
                    check_compute(device=self.device)
                    loss.backward()
                gradients = [p.grad for p in self.parameters.values() if p.grad is not None]
                if not gradients or any(not torch.isfinite(g).all().item() for g in gradients):
                    raise ValueError("The update has absent or non-finite adapter gradients")
                grad_norm = torch.nn.utils.clip_grad_norm_(
                    list(self.parameters.values()), self.max_grad_norm, error_if_nonfinite=True)
                performance.mark("backward_and_gradient_check")
                check_compute(device=self.device)
                optimizer_started = True
                self.optimizer.step()
                performance.mark("optimizer_update")
                if not _finite(self.parameters) or not _finite(self.optimizer.state_dict()):
                    raise ValueError("The optimizer produced non-finite state")
                changed = []
                for name, parameter in self.parameters.items():
                    delta = torch.linalg.vector_norm((parameter.detach() - before[name]).double()).item()
                    if delta > 0:
                        changed.append({"name": name, "l2_delta": delta,
                                        "max_abs_update": float((parameter.detach() - before[name]).abs().max())})
                if not changed:
                    raise ValueError("No selected adapter changed; this is not a completed training update")
                self.updates += 1
                self.cursor += 1
                self.optimizer.zero_grad(set_to_none=True)
                record = {
                    **self.record("completed"), "loss": float(loss.detach()),
                    "grad_norm": float(grad_norm), "changed_parameters": changed,
                    "parameter_before_sha256": before_sha, "parameter_after_sha256": _digest(self.parameters),
                    "source": source,
                }
                performance.mark("verify_update")
                snapshot = self.snapshot() if publisher else None
                if publisher is not None:
                    performance.mark("snapshot")
                    record["performance"] = performance.record()
                self.last_record = record
                publication = publisher.publish(snapshot, record) if publisher else None
                return record, publication
        except (ComputeInterrupted, FingerprintCapacityExceeded) as interrupted:
            if optimizer_started:
                self.failed = True
                raise RuntimeError("Compute interruption after optimizer start cannot be retried") from interrupted
            if rng_before is not None:
                self._restore_rng(rng_before)
            self.optimizer.zero_grad(set_to_none=True)
            if isinstance(interrupted, FingerprintCapacityExceeded):
                raise ComputeInterrupted("Fingerprint budget exhausted; checkpoint and resume with a fresh store") from interrupted
            raise
        except BaseException as original:
            self.failed = True
            self.optimizer.zero_grad(set_to_none=True)
            record = {**self.record("failed"), "attempted_update": attempted_update,
                      "error_type": type(original).__name__, "optimizer_started": optimizer_started}
            self.last_record = record
            if publisher is not None:
                try:
                    publisher.publish(self.snapshot(), record)
                except BaseException as publication_error:
                    raise BaseExceptionGroup("Update failed; failure publication also failed",
                                             [original, publication_error])
            raise
        finally:
            self._owning_thread = None
            self._lock.release()

    def restore(self, snapshot):
        """Validate a complete snapshot before committing adapter/Adam/RNG state."""
        if not self._lock.acquire(blocking=False):
            raise RuntimeError("Cannot restore while an update is active")
        self._owning_thread = threading.get_ident()
        try:
            if _loader_identity(self.model) != self._loader_identity:
                raise ValueError("The paged loader identity changed before restoration")
            if (type(snapshot) is not dict or type(snapshot.get("schema")) is not int or snapshot["schema"] != 1
                    or snapshot.get("kind") != "alora-training" or snapshot.get("purpose") != self.purpose
                    or snapshot.get("identity") != self.identity or snapshot.get("failed") is not False
                    or type(snapshot.get("updates")) is not int or snapshot["updates"] < 0
                    or type(snapshot.get("cursor")) is not int or snapshot["cursor"] != snapshot["updates"]):
                raise ValueError("Checkpoint identity, progress or successful-state marker differs")
            incoming = snapshot.get("adapters")
            if type(incoming) is not dict or set(incoming) != set(self.parameters):
                raise ValueError("Checkpoint adapter mapping differs")
            for name, p in self.parameters.items():
                value = incoming[name]
                if (not isinstance(value, torch.Tensor) or value.device.type != "cpu"
                        or value.shape != p.shape or value.dtype != p.dtype or not torch.isfinite(value).all().item()):
                    raise ValueError("Checkpoint adapter tensor is incompatible")
            rng = snapshot.get("torch_cpu_rng")
            generator = torch.Generator(device="cpu")
            if not isinstance(rng, torch.Tensor) or rng.device.type != "cpu" or rng.dtype != torch.uint8:
                raise ValueError("Checkpoint CPU RNG is invalid")
            generator.set_state(rng)  # Validation without mutating process RNG.
            if self.device.type == "cuda":
                check_compute(device=self.device)
                gpu_rng = snapshot.get("torch_device_rng")
                gpu_generator = torch.Generator(device=self.device)
                gpu_generator.set_state(gpu_rng)
            state = snapshot.get("optimizer")
            current_groups = self._optimizer_groups
            if (type(state) is not dict or set(state) != {"state", "param_groups"}
                    or state["param_groups"] != current_groups or not _finite(state)):
                raise ValueError("Checkpoint optimizer configuration differs or is non-finite")
            if type(state["state"]) is not dict:
                raise ValueError("Checkpoint optimizer state is malformed")
            for index, item in state["state"].items():
                if type(index) is not int or not 0 <= index < len(self.parameters) or type(item) is not dict:
                    raise ValueError("Checkpoint optimizer parameter mapping is invalid")
                parameter = list(self.parameters.values())[index]
                if set(item) != {"step", "exp_avg", "exp_avg_sq"}:
                    raise ValueError("Checkpoint Adam state fields differ")
                for key in ("exp_avg", "exp_avg_sq"):
                    value = item[key]
                    if (not isinstance(value, torch.Tensor) or value.shape != parameter.shape
                            or value.dtype != parameter.dtype or value.device.type != "cpu"):
                        raise ValueError("Checkpoint Adam tensor is incompatible")
                if (item["exp_avg_sq"] < 0).any().item():
                    raise ValueError("Checkpoint Adam second moment cannot be negative")
                step = item["step"]
                if (not isinstance(step, torch.Tensor) or step.ndim != 0
                        or step.device.type != "cpu" or not step.is_floating_point()
                        or not 1 <= step.item() <= snapshot["updates"]
                        or step.item() != int(step.item())):
                    raise ValueError("Checkpoint Adam step is invalid")
            slots = {list(self.parameters)[i]: int(v["step"].item()) for i, v in state["state"].items()}
            if (snapshot.get("optimizer_slots") != slots
                    or (snapshot["updates"] > 0 and not slots)
                    or (snapshot["updates"] == 0 and slots)):
                raise ValueError("Checkpoint optimizer slot coverage differs from recorded progress")
            if self.device.type == "cuda":
                check_compute(device=self.device)
            previous = self.snapshot()
            try:
                with torch.no_grad():
                    for name, value in incoming.items():
                        self.parameters[name].copy_(value)
                self.optimizer.load_state_dict(_copy_cpu(state))
                self._restore_rng(snapshot)
                self.updates, self.cursor, self.failed = snapshot["updates"], snapshot["cursor"], False
                self.last_record = None
                self.optimizer.zero_grad(set_to_none=True)
            except BaseException:
                # The destination is never silently reusable after uncertain commit.
                self.failed = True
                with torch.no_grad():
                    for name, value in previous["adapters"].items():
                        self.parameters[name].copy_(value)
                self.optimizer.load_state_dict(previous["optimizer"])
                self._restore_rng(previous)
                raise
        finally:
            self._owning_thread = None
            self._lock.release()
