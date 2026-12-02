"""Small real containers exercise discovery; no model, GPU, network or framework runs."""

import hashlib
import io
import json
import os
from pathlib import Path
import shutil
import struct
import tempfile
import unittest
from unittest.mock import patch

import moe_architecture
from model_formats import BLOCKS, gguf_header, json_file, read_safetensors_snapshot
from moe_architecture import MoEArchitectureError, discover_moe, profile_fingerprint


def safetensors(path, tensors, dtype="F16"):
    widths = {"F16": 2, "BF16": 2, "F32": 4, "I32": 4}
    offset, table = 0, {}
    for name, shape in tensors.items():
        size = widths[dtype]
        for dim in shape:
            size *= dim
        table[name] = {"dtype": dtype, "shape": shape, "data_offsets": [offset, offset + size]}
        offset += size
    header = json.dumps(table).encode()
    path.write_bytes(struct.pack("<Q", len(header)) + header + b"x" * offset)
    return 8 + len(header)


def hf_model(path, *, architecture="qwen3_moe", experts=3, hidden=8, intermediate=4,
             layers=2, dtype="F16", individual=False, sharded=False):
    path.mkdir()
    mixtral = architecture == "mixtral"
    config = {"model_type": architecture, "hidden_size": hidden, "num_hidden_layers": layers,
              "num_attention_heads": 2, "num_key_value_heads": 1, "num_experts_per_tok": 2,
              "num_local_experts" if mixtral else "num_experts": experts,
              "intermediate_size" if mixtral else "moe_intermediate_size": intermediate,
              "max_position_embeddings": 1024, "hidden_act": "silu", "norm_topk_prob": True}
    (path / "config.json").write_text(json.dumps(config))
    (path / "tokenizer.json").write_text(json.dumps({"model": {"type": "BPE", "vocab": {"a": 0}}}))
    tensors = {}
    for layer in range(layers):
        prefix = f"model.layers.{layer}." + ("block_sparse_moe" if mixtral else "mlp") + ".experts."
        if individual:
            for expert in range(experts):
                names = ("w1", "w3", "w2") if mixtral else ("gate_proj", "up_proj", "down_proj")
                for name, shape in zip(names, ([intermediate, hidden], [intermediate, hidden], [hidden, intermediate])):
                    tensors[prefix + str(expert) + "." + name + ".weight"] = shape
        else:
            tensors[prefix + "gate_up_proj"] = [experts, 2 * intermediate, hidden]
            tensors[prefix + "down_proj"] = [experts, hidden, intermediate]
    if sharded:
        weights = {}
        for i in range(layers):
            name = f"model-{i + 1:05}-of-{layers:05}.safetensors"
            current = {k: v for k, v in tensors.items() if f".layers.{i}." in k}
            safetensors(path / name, current, dtype)
            weights.update({k: name for k in current})
        (path / "model.safetensors.index.json").write_text(json.dumps({"weight_map": weights}))
    else:
        safetensors(path / "model.safetensors", tensors, dtype)
    return config, tensors


def gguf_bytes(*, architecture="qwen3moe", tensor_type=2, experts=3, hidden=32,
               intermediate=32, metadata=None, shape_override=None):
    def string(value):
        encoded = value.encode()
        return struct.pack("<Q", len(encoded)) + encoded

    def value(item):
        if isinstance(item, str):
            return struct.pack("<I", 8) + string(item)
        if isinstance(item, bool):
            return struct.pack("<I?", 7, item)
        if isinstance(item, int):
            return struct.pack("<Ii", 5, item)
        if isinstance(item, float):
            return struct.pack("<If", 6, item)
        if isinstance(item, list):
            if item and all(type(x) is int for x in item):
                return struct.pack("<IIQ", 9, 4, len(item)) + struct.pack("<" + "I" * len(item), *item)
            return struct.pack("<IIQ", 9, 8, len(item)) + b"".join(string(s) for s in item)
        raise TypeError(item)

    meta = {"general.architecture": architecture, "general.name": "small test MoE",
            architecture + ".embedding_length": hidden, architecture + ".block_count": 1,
            architecture + ".attention.head_count": 2, architecture + ".attention.head_count_kv": 1,
            architecture + ".expert_count": experts, architecture + ".expert_used_count": 2,
            architecture + ".expert_feed_forward_length": intermediate,
            architecture + ".expert_weights_norm": True, architecture + ".expert_weights_scale": 1.5,
            architecture + ".context_length": 2048, "tokenizer.ggml.model": "gpt2",
            "tokenizer.ggml.tokens": ["a", "b", "c"]}
    meta.update(metadata or {})
    shapes = {"blk.0.ffn_gate_up_exps.weight": [hidden, 2 * intermediate, experts],
              "blk.0.ffn_down_exps.weight": [intermediate, hidden, experts]}
    shapes.update(shape_override or {})
    tensors, payload = [], bytearray()
    for name, shape in shapes.items():
        payload.extend(b"\0" * (-len(payload) % 32))
        offset = len(payload)
        count = 1
        for dim in shape:
            count *= dim
        block, width = BLOCKS[tensor_type]
        payload.extend(b"x" * (count // block * width))
        tensors.append(string(name) + struct.pack("<I", len(shape)) +
                       struct.pack("<" + "Q" * len(shape), *shape) + struct.pack("<IQ", tensor_type, offset))
    header = (b"GGUF" + struct.pack("<IQQ", 3, len(shapes), len(meta)) +
              b"".join(string(k) + value(v) for k, v in meta.items()) + b"".join(tensors))
    return header + b"\0" * (-len(header) % 32) + payload, len(header)


class ArchitectureTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name)

    def tearDown(self):
        self.temp.cleanup()

    def model(self, name="model", **kwargs):
        path = self.root / name
        hf_model(path, **kwargs)
        return path

    def edit_config(self, path, **changes):
        config = json.loads((path / "config.json").read_text())
        config.update(changes)
        (path / "config.json").write_text(json.dumps(config))

    def key(self, discovery, **changes):
        identities = dict(model_identity={"shards": [{"sha256": "a" * 64}]},
                          tokenizer_identity={"sha256": "b" * 64}, adapter_identity=None,
                          engine_identity={"engine": "test-v1", "operators": "ops-v1"},
                          backend_identity={"backend": "test", "driver": "driver-v1"},
                          hardware_identity=[{"physical_id": "GPU-A"}], resource_policy={"memory_bytes": 1024})
        identities.update(changes)
        return profile_fingerprint(discovery, **identities)

    def test_qwen_grouped_experts_are_described_but_never_ready(self):
        record = discover_moe(self.model(), include_tensors=True)
        self.assertEqual(("qwen3_moe", "unqualified", True), (record["family"], record["state"], record["is_moe"]))
        self.assertEqual({"count": 0, "intermediate_size": None}, record["shared_experts"])
        self.assertEqual([0, 1], record["tensor_layout"]["expert_layers"])
        self.assertEqual([3, 8, 8], record["tensors"]["model.layers.0.mlp.experts.gate_up_proj"]["shape"])
        self.assertEqual("F16", record["quantization"]["tensor_types"][0]["name"])
        self.assertIn("routing.softmax", record["required_operators"])
        self.assertEqual(record["required_operators"], record["unverified_operators"])
        self.assertIsNone(record["unsupported_operators"])
        self.assertFalse(record["ready"])
        self.assertFalse(record["runtime_qualified"])
        self.assertFalse(record["evidence"]["inference_executed"])
        self.assertFalse(record["evidence"]["weight_bytes_hashed"])

    def test_mixtral_individual_and_new_geometry_need_no_source_edits(self):
        for i, (experts, hidden, width) in enumerate(((3, 8, 4), (5, 12, 6))):
            with self.subTest(experts=experts):
                record = discover_moe(self.model(str(i), architecture="mixtral", experts=experts,
                                                 hidden=hidden, intermediate=width, dtype="BF16", individual=True))
                self.assertEqual("mixtral", record["family"])
                self.assertEqual((experts, hidden, width), tuple(record["geometry"][k] for k in ("experts", "hidden_size", "expert_intermediate_size")))
                self.assertEqual(2 * experts * 3, record["tensor_layout"]["expert_tensor_count"])
                self.assertEqual(["hf_individual_experts"], record["tensor_layout"]["expert_layouts"])
                self.assertEqual("BF16", record["quantization"]["tensor_types"][0]["name"])
                self.assertEqual("unqualified", record["state"])

    def test_two_gguf_families_and_quantisations_use_actual_tensor_types(self):
        for arch, typ, family, quant in (("qwen3moe", 2, "qwen3_moe", "Q4_0"), ("llama", 8, "mixtral", "Q8_0")):
            with self.subTest(architecture=arch):
                path = self.root / (arch + "-misleading-F16.gguf")
                path.write_bytes(gguf_bytes(architecture=arch, tensor_type=typ)[0])
                record = discover_moe(path)
                self.assertEqual((family, "unqualified"), (record["family"], record["state"]))
                self.assertEqual(quant, record["quantization"]["tensor_types"][0]["name"])
                self.assertEqual(3, record["tokenizer"]["vocabulary_size"])
                self.assertIs(True, record["routing"]["normalise_topk"])
                self.assertEqual(1.5, record["routing"]["configuration"][arch + ".expert_weights_scale"])
                self.assertFalse(record["ready"])

    def test_qwen2_shared_expert_metadata_is_separate_from_routed_experts(self):
        path = self.model(architecture="qwen2_moe")
        self.edit_config(path, shared_expert_intermediate_size=12)
        record = discover_moe(path)
        self.assertEqual({"count": 1, "intermediate_size": 12}, record["shared_experts"])
        self.assertEqual(3, record["geometry"]["experts"])
        self.assertIn("experts.shared_gated_mlp", record["required_operators"])

    def test_unknown_architecture_is_not_inferred_from_tensor_names(self):
        record = discover_moe(self.model(architecture="future_moe"))
        self.assertEqual("unsupported", record["state"])
        self.assertIsNone(record["family"])
        self.assertIn("architecture.future_moe", record["unknown_operators"])
        self.assertFalse(record["ready"])

    def test_unknown_activation_attention_routing_and_rope_are_explicit(self):
        path = self.model()
        self.edit_config(path, hidden_act="unknown_act", layer_types=["unknown_attention"],
                         scoring_func="unknown_score", rope_scaling={"rope_type": "unknown_rope"})
        record = discover_moe(path)
        self.assertEqual("unsupported", record["state"])
        self.assertEqual({"activation.unknown_act", "attention.unknown_attention", "routing.unknown_score", "position.rope.unknown_rope"},
                         set(record["unknown_operators"]))

    def test_backend_inventory_never_proves_runtime_qualification(self):
        path = self.model()
        first = discover_moe(path)
        rejected = discover_moe(path, supported_operators=["embedding"])
        self.assertEqual("unsupported", rejected["state"])
        self.assertIn("experts.gated_mlp", rejected["unsupported_operators"])
        described = discover_moe(path, supported_operators=first["required_operators"])
        self.assertEqual("unqualified", described["state"])
        self.assertEqual([], described["unsupported_operators"])
        self.assertFalse(described["runtime_qualified"])
        self.assertFalse(described["ready"])

    def test_unknown_quantisation_is_explicit_and_logical_count_is_required(self):
        path = self.model()
        self.edit_config(path, quantization_config={"quant_method": "future_packing", "bits": 4})
        with self.assertRaisesRegex(ValueError, "logical parameter count"):
            discover_moe(path)
        record = discover_moe(path, logical_parameters=1000)
        self.assertEqual("unsupported", record["state"])
        self.assertIn("quantization.hf.future_packing", record["unknown_operators"])
        self.assertIn("packed_expert_storage", record["tensor_layout"]["expert_layouts"])
        self.assertFalse(record["ready"])

    def test_nullable_layer_types_do_not_invent_an_attention_variant(self):
        path = self.model()
        self.edit_config(path, layer_types=None)
        record = discover_moe(path)
        self.assertEqual([], record["attention"]["layer_types"])
        self.assertEqual("unqualified", record["state"])

    def test_missing_geometry_is_not_replaced_with_defaults(self):
        path = self.model()
        self.edit_config(path, num_experts=None, num_key_value_heads=None, hidden_act=None)
        record = discover_moe(path)
        self.assertEqual("incomplete", record["state"])
        self.assertEqual({"experts", "kv_heads", "hidden_act"}, set(record["missing_metadata"]))
        self.assertIsNone(record["geometry"]["experts"])

    def test_geometry_rejects_conflicts_bools_and_invalid_routing(self):
        for i, changes in enumerate(({"num_experts_per_tok": 4}, {"num_experts": True},
                                      {"num_local_experts": 4}, {"num_key_value_heads": 3})):
            with self.subTest(changes=changes):
                path = self.model(str(i))
                self.edit_config(path, **changes)
                with self.assertRaises(MoEArchitectureError):
                    discover_moe(path)

    def test_inconsistent_expert_tensor_shape_is_rejected(self):
        path = self.model()
        self.edit_config(path, num_experts=4)
        with self.assertRaisesRegex(MoEArchitectureError, "shape contradicts"):
            discover_moe(path)

    def test_gguf_expert_shape_uses_ggml_dimension_order(self):
        path = self.root / "wrong.gguf"
        path.write_bytes(gguf_bytes(shape_override={"blk.0.ffn_down_exps.weight": [32, 64, 3]})[0])
        with self.assertRaisesRegex(MoEArchitectureError, "shape contradicts"):
            discover_moe(path)

    def test_sharded_hf_layout_is_bound_to_complete_weight_map(self):
        path = self.model(sharded=True)
        record = discover_moe(path)
        self.assertEqual(2, sum(s["scope"] == "header_only" for s in record["sources"]))
        index = path / "model.safetensors.index.json"
        data = json.loads(index.read_text())
        key = next(iter(data["weight_map"]))
        data["weight_map"][key] = "model-00002-of-00002.safetensors"
        index.write_text(json.dumps(data))
        with self.assertRaisesRegex(ValueError, "index disagrees"):
            discover_moe(path)

    def test_nested_remote_code_is_refused_without_importing_it(self):
        path = self.model()
        self.edit_config(path, text_config={"model_type": "qwen3_moe", "auto_map": {"AutoModel": "custom.Model"}})
        sentinel = self.root / "executed"
        (path / "custom.py").write_text("from pathlib import Path\nPath(" + repr(str(sentinel)) + ").touch()\n")
        with self.assertRaisesRegex(MoEArchitectureError, "code is not enabled"):
            discover_moe(path)
        self.assertFalse(sentinel.exists())

    def test_duplicate_json_keys_cannot_define_an_ambiguous_profile(self):
        path = self.model()
        config = path / "config.json"
        config.write_text(config.read_text().replace('"hidden_size": 8', '"hidden_size": 4, "hidden_size": 8'))
        with self.assertRaisesRegex(MoEArchitectureError, "Duplicate JSON"):
            discover_moe(path)

    def test_earlier_metadata_change_during_later_shard_read_is_detected(self):
        path = self.model()
        real_sniff = moe_architecture.read_safetensors_snapshot

        def changing(part):
            result = real_sniff(part)
            config = path / "config.json"
            config.write_text(config.read_text() + " ")
            return result

        with patch("moe_architecture.read_safetensors_snapshot", side_effect=changing):
            with self.assertRaisesRegex(MoEArchitectureError, "changed during discovery"):
                discover_moe(path)

    def test_metadata_growth_during_read_is_capped_before_rejection(self):
        path = self.root / "tokenizer.model"
        path.write_bytes(b"original")
        real_fdopen = os.fdopen
        reads = []
        owner = self

        class GrowingReader:
            def __init__(self, stream):
                self.stream = stream

            def read(self, count):
                owner.assertGreaterEqual(count, 0)
                owner.assertLessEqual(count, 17)
                path.write_bytes(b"x" * 65536)
                data = self.stream.read(count)
                reads.append(len(data))
                return data

            def __getattr__(self, name):
                return getattr(self.stream, name)

            def __enter__(self):
                return self

            def __exit__(self, *args):
                self.stream.close()

        with patch("moe_architecture.os.fdopen", side_effect=lambda *a, **k: GrowingReader(real_fdopen(*a, **k))):
            with self.assertRaisesRegex(MoEArchitectureError, "changed during discovery"):
                moe_architecture._small_file(path, self.root, [], limit=16)
        self.assertEqual([9], reads)

    def test_metadata_replaced_by_fifo_cannot_block_before_type_validation(self):
        path = self.root / "tokenizer.model"
        path.write_bytes(b"original")
        real_open = os.open

        def replaced(target, flags, *args, **kwargs):
            self.assertEqual(path, Path(target))
            # Assert before opening: a regression must fail rather than hang.
            self.assertTrue(flags & os.O_NONBLOCK)
            self.assertTrue(flags & os.O_NOFOLLOW)
            path.unlink()
            os.mkfifo(path)
            return real_open(target, flags, *args, **kwargs)

        with patch("moe_architecture.os.open", side_effect=replaced):
            with self.assertRaisesRegex(MoEArchitectureError, "observed regular file"):
                moe_architecture._small_file(path, self.root, [], limit=16)

    def test_resolved_metadata_target_replaced_by_symlink_is_not_followed(self):
        path, other = self.root / "tokenizer.model", self.root / "other.model"
        path.write_bytes(b"original")
        other.write_bytes(b"x" * 65536)
        real_open = os.open

        def replaced(target, flags, *args, **kwargs):
            self.assertTrue(flags & os.O_NOFOLLOW)
            path.unlink()
            path.symlink_to(other)
            return real_open(target, flags, *args, **kwargs)

        with patch("moe_architecture.os.open", side_effect=replaced):
            with self.assertRaises(OSError):
                moe_architecture._small_file(path, self.root, [], limit=16)

    def test_existing_metadata_symlink_keeps_its_validated_read_behavior(self):
        path, target = self.root / "tokenizer.model", self.root / "actual.model"
        target.write_bytes(b"original")
        path.symlink_to(target)
        sources = []
        self.assertEqual(b"original", moe_architecture._small_file(path, self.root, sources, limit=16))
        moe_architecture._finish_sources(self.root, sources)
        self.assertEqual("tokenizer.model", sources[0]["path"])
        self.assertEqual(hashlib.sha256(b"original").hexdigest(), sources[0]["sha256"])

    def test_discovery_never_reads_a_weight_payload(self):
        hf = self.model()
        weights = hf / "model.safetensors"
        length = 8 + int.from_bytes(weights.read_bytes()[:8], "little")
        gguf = self.root / "read-boundary.gguf"
        data, end = gguf_bytes()
        gguf.write_bytes(data)
        limits = {weights: length, gguf: end}
        real_open = Path.open

        class HeaderOnly:
            def __init__(self, stream, limit):
                self.stream, self.limit = stream, limit

            def read(self, count=-1):
                if count < 0 or self.stream.tell() + count > self.limit:
                    raise AssertionError("attempted to read weight payload")
                return self.stream.read(count)

            def __getattr__(self, name):
                return getattr(self.stream, name)

            def __enter__(self):
                return self

            def __exit__(self, *args):
                self.stream.close()

        def guarded(path, *args, **kwargs):
            stream = real_open(path, *args, **kwargs)
            return HeaderOnly(stream, limits[path]) if path in limits else stream

        real_fdopen = os.fdopen
        weight_info = weights.stat()
        gguf_info = gguf.stat()

        def guarded_fd(fd, *args, **kwargs):
            info = os.fstat(fd)
            stream = real_fdopen(fd, *args, **kwargs)
            if (info.st_dev, info.st_ino) == (gguf_info.st_dev, gguf_info.st_ino):
                return HeaderOnly(stream, end)
            if (info.st_dev, info.st_ino) == (weight_info.st_dev, weight_info.st_ino):
                return HeaderOnly(stream, length)
            return stream

        with patch.object(Path, "open", guarded), patch("model_formats.os.fdopen", side_effect=guarded_fd):
            self.assertFalse(discover_moe(hf)["ready"])
            self.assertFalse(discover_moe(gguf)["ready"])

    def test_safetensors_valid_symlink_single_descriptor(self):
        path = self.model() / "model.safetensors"
        link = path.with_name("alias.safetensors")
        link.symlink_to(path)
        with patch("bundle.formats.os.open", wraps=os.open) as opened:
            summary, parsed, prefix, header, before = read_safetensors_snapshot(link)
        self.assertEqual(1, opened.call_count)
        self.assertEqual(summary["tensors"], len(parsed))
        self.assertEqual(path.stat().st_size, before["bytes"])
        self.assertEqual(len(header), int.from_bytes(prefix, "little"))

    def test_safetensors_replacement_fifo_does_not_block(self):
        path = self.model() / "model.safetensors"
        real_open = os.open

        def replace(target, flags, *args, **kwargs):
            self.assertTrue(flags & os.O_NONBLOCK)
            self.assertTrue(flags & os.O_NOFOLLOW)
            path.unlink()
            os.mkfifo(path)
            return real_open(target, flags, *args, **kwargs)

        with patch("bundle.formats.os.open", side_effect=replace):
            with self.assertRaisesRegex(ValueError, "changed before"):
                read_safetensors_snapshot(path)

    def test_safetensors_replacement_link_is_not_followed(self):
        path = self.model() / "model.safetensors"
        other = path.with_name("other.safetensors")
        other.write_bytes(path.read_bytes())
        real_open = os.open

        def replace(target, flags, *args, **kwargs):
            self.assertTrue(flags & os.O_NOFOLLOW)
            path.unlink()
            path.symlink_to(other)
            return real_open(target, flags, *args, **kwargs)

        with patch("bundle.formats.os.open", side_effect=replace):
            with self.assertRaises(OSError):
                read_safetensors_snapshot(path)

    def test_safetensors_growth_and_duplicate_json_rejected(self):
        path = self.model() / "model.safetensors"
        real_fdopen = os.fdopen

        class GrowingReader:
            def __init__(self, stream):
                self.stream = stream

            def read(self, n):
                with path.open("ab") as out:
                    out.write(b"x")
                return self.stream.read(n)

            def __getattr__(self, name):
                return getattr(self.stream, name)

            def __enter__(self):
                return self

            def __exit__(self, *args):
                self.stream.close()

        with patch("bundle.formats.os.fdopen", side_effect=lambda *a, **k: GrowingReader(real_fdopen(*a, **k))):
            with self.assertRaisesRegex(ValueError, "changed during"):
                read_safetensors_snapshot(path)
        raw = b'{"w":{"dtype":"F16","shape":[1],"data_offsets":[0,2]},"w":{"dtype":"F16","shape":[1],"data_offsets":[0,2]}}'
        path.write_bytes(struct.pack("<Q", len(raw)) + raw + b"xx")
        with self.assertRaisesRegex(ValueError, "duplicate"):
            read_safetensors_snapshot(path)

    def test_metadata_identity_is_stable_after_relocation_and_detects_tokenizer_change(self):
        path = self.model()
        first = discover_moe(path)
        moved = self.root / "copy"
        shutil.copytree(path, moved)
        self.assertEqual(first["metadata_fingerprint"], discover_moe(moved)["metadata_fingerprint"])
        (moved / "tokenizer.json").write_text(json.dumps({"model": {"type": "BPE", "vocab": {"b": 0}}}))
        self.assertNotEqual(first["metadata_fingerprint"], discover_moe(moved)["metadata_fingerprint"])

    def test_full_weight_identity_is_a_separate_mandatory_caller_input(self):
        path = self.model()
        before = discover_moe(path)
        weight = path / "model.safetensors"
        old_hash = hashlib.sha256(weight.read_bytes()).hexdigest()
        with weight.open("r+b") as stream:
            stream.seek(-1, 2)
            stream.write(b"y")
        after = discover_moe(path)
        self.assertEqual(before["metadata_fingerprint"], after["metadata_fingerprint"])
        new_hash = hashlib.sha256(weight.read_bytes()).hexdigest()
        self.assertNotEqual(self.key(before, model_identity=old_hash), self.key(after, model_identity=new_hash))

    def test_every_profile_identity_scope_invalidates_the_key(self):
        record = discover_moe(self.model())
        baseline = self.key(record)
        changes = {"model_identity": "new-shards", "tokenizer_identity": "new-tokenizer",
                   "adapter_identity": "adapter-A", "engine_identity": "new-engine-or-operators",
                   "backend_identity": "new-driver", "hardware_identity": ["GPU-B"],
                   "resource_policy": {"memory_bytes": 2048}}
        for name, value in changes.items():
            with self.subTest(scope=name):
                self.assertNotEqual(baseline, self.key(record, **{name: value}))
        self.assertEqual(baseline, self.key(record, engine_identity={"operators": "ops-v1", "engine": "test-v1"}))

    def test_profile_requires_explicit_nonempty_finite_identities(self):
        record = discover_moe(self.model())
        for name, value in (("model_identity", None), ("hardware_identity", []), ("tokenizer_identity", " "),
                            ("adapter_identity", {}), ("resource_policy", {"memory": float("nan")})):
            with self.subTest(scope=name):
                with self.assertRaises(MoEArchitectureError):
                    self.key(record, **{name: value})

    def test_dense_model_is_not_silently_promoted_to_thunder(self):
        path = self.root / "dense"
        path.mkdir()
        (path / "config.json").write_text(json.dumps({"model_type": "llama", "hidden_size": 8}))
        (path / "tokenizer.json").write_text('{"model":{"type":"BPE"}}')
        safetensors(path / "model.safetensors", {"model.embed_tokens.weight": [4, 8]})
        record = discover_moe(path)
        self.assertEqual("not_moe", record["state"])
        self.assertIs(False, record["is_moe"])

    def test_shared_parser_captures_typed_metadata_and_bounds_large_arrays(self):
        data, end = gguf_bytes(metadata={"custom.negative": -2, "custom.large": ["x"] * 4097,
                                        "custom.ints": [1, 2, 3]})
        values, tensors, sizes = {}, {}, {}
        stream = io.BytesIO(data)
        old, names, parameters = gguf_header(stream, len(data), metadata_values=values,
                                             tensor_details=tensors, tensor_bytes=sizes)
        self.assertEqual(end, stream.tell())
        self.assertEqual(-2, values["custom.negative"])
        self.assertEqual({"array_type": 8, "count": 4097}, values["custom.large"])
        self.assertEqual(1.5, values["qwen3moe.expert_weights_scale"])
        self.assertEqual([1, 2, 3], values["custom.ints"])
        self.assertIs(True, values["qwen3moe.expert_weights_norm"])
        self.assertEqual(set(tensors), names)
        self.assertTrue(parameters > 0)
        self.assertEqual(sizes, {name: item["bytes"] for name, item in tensors.items()})
        self.assertEqual("qwen3moe", old["general.architecture"])
        self.assertIsNone(old["tokenizer.ggml.model"])


class BoundedJsonFileTests(unittest.TestCase):
    """The original importer runs before discovery and needs the same read bounds."""

    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.path = self.root / "config.json"
        self.path.write_bytes(b'{"a":1}')

    def test_growth_during_json_read_is_capped_before_rejection(self):
        real_fdopen = os.fdopen
        reads = []
        path, owner = self.path, self

        class GrowingReader:
            def __init__(self, stream):
                self.stream = stream

            def read(self, count):
                owner.assertGreaterEqual(count, 0)
                owner.assertLessEqual(count, 17)
                path.write_bytes(b"x" * 65536)
                data = self.stream.read(count)
                reads.append(len(data))
                return data

            def __getattr__(self, name):
                return getattr(self.stream, name)

            def __enter__(self):
                return self

            def __exit__(self, *args):
                self.stream.close()

        with patch("model_formats.os.fdopen", side_effect=lambda *a, **k: GrowingReader(real_fdopen(*a, **k))):
            with self.assertRaisesRegex(ValueError, "changed while"):
                json_file(self.path, limit=16)
        self.assertEqual([8], reads)

    def test_json_replaced_by_fifo_cannot_block_at_open(self):
        real_open = os.open

        def replaced(target, flags, *args, **kwargs):
            self.assertTrue(flags & os.O_NONBLOCK)
            self.assertTrue(flags & os.O_NOFOLLOW)
            self.path.unlink()
            os.mkfifo(self.path)
            return real_open(target, flags, *args, **kwargs)

        with patch("model_formats.os.open", side_effect=replaced):
            with self.assertRaisesRegex(ValueError, "changed before"):
                json_file(self.path, limit=16)

    def test_resolved_json_target_replaced_by_symlink_is_not_followed(self):
        other = self.root / "other.json"
        other.write_bytes(b"x" * 65536)
        real_open = os.open

        def replaced(target, flags, *args, **kwargs):
            self.assertTrue(flags & os.O_NOFOLLOW)
            self.path.unlink()
            self.path.symlink_to(other)
            return real_open(target, flags, *args, **kwargs)

        with patch("model_formats.os.open", side_effect=replaced):
            with self.assertRaises(OSError):
                json_file(self.path, limit=16)

    def test_json_link_and_parsing_semantics_are_preserved(self):
        linked = self.root / "linked.json"
        linked.symlink_to(self.path)
        self.assertEqual({"a": 1}, json_file(linked, limit=16))
        # The predecessor retains its original JSON semantics; discovery owns
        # the separate duplicate-key/nonfinite-data restrictions.
        self.path.write_bytes('{"a":1,"a":2}'.encode("utf-16"))
        self.assertEqual({"a": 2}, json_file(linked))
        self.path.write_bytes(b"[]")
        with self.assertRaisesRegex(TypeError, "must be a JSON object"):
            json_file(linked)
        self.path.write_bytes(b"not JSON")
        with self.assertRaises(json.JSONDecodeError):
            json_file(linked)

    def test_oversized_json_is_refused_without_opening_a_descriptor(self):
        with patch("model_formats.os.open", side_effect=AssertionError("oversized metadata was opened")):
            with self.assertRaisesRegex(ValueError, "missing or oversized"):
                json_file(self.path, limit=2)


if __name__ == "__main__":
    unittest.main()
