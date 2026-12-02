import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from model_formats import safetensors_index_groups, safetensors_index_identity


class SafeTensorsIndexTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.index = Path(temporary.name) / "model.safetensors.index.json"

    def test_groups_are_exact_and_nested_paths_are_supported(self):
        self.index.write_text(json.dumps({"weight_map": {
            "layer0": "a.safetensors", "layer1": "nested/b.safetensors",
            "layer2": "a.safetensors"}}))
        self.assertEqual({"a.safetensors": {"layer0", "layer2"},
                          "nested/b.safetensors": {"layer1"}},
                         safetensors_index_groups(self.index))

    def test_each_distinct_shard_path_is_validated_once(self):
        from model_formats import safe_relative
        self.index.write_text(json.dumps({"weight_map": {
            str(i): f"model-{i % 3}.safetensors" for i in range(200)}}))
        with patch("model_formats.safe_relative", wraps=safe_relative) as validate:
            groups = safetensors_index_groups(self.index)
        self.assertEqual(3, validate.call_count)
        self.assertEqual(200, sum(len(names) for names in groups.values()))

    def test_bad_shard_paths_refused(self):
        for value in (None, 2, [], "../outside.safetensors", "a.bin", "a//b.safetensors"):
            with self.subTest(value=value):
                self.index.write_text(json.dumps({"weight_map": {"layer0": value}}))
                with self.assertRaises(ValueError):
                    safetensors_index_groups(self.index)

    def test_index_identity_detects_disappearance_replacement_and_growth(self):
        self.assertIsNone(safetensors_index_identity(self.index))
        self.index.write_text('{"weight_map":{"a":"a.safetensors"}}')
        before = safetensors_index_identity(self.index)
        self.assertEqual(before, safetensors_index_identity(self.index))
        self.index.write_text('{"weight_map":{"a":"bigger.safetensors"}}')
        self.assertNotEqual(before, safetensors_index_identity(self.index))
        self.index.unlink()
        self.assertIsNone(safetensors_index_identity(self.index))
        replacement = self.index.with_name("replacement.json")
        replacement.write_text('{"weight_map":{"a":"a.safetensors"}}')
        replacement.rename(self.index)
        self.assertNotEqual(before, safetensors_index_identity(self.index))

    def test_catalogue_index_removal_does_not_skip_mismatch(self):
        from model_formats import inspect_model
        root = self.index.parent
        (root / "config.json").write_text('{"model_type":"qwen3_moe"}')
        (root / "a.safetensors").touch()
        self.index.write_text('{"weight_map":{"expected":"a.safetensors"}}')

        def snapshot(path):
            self.index.unlink()
            return {}, {"different": {"shape": [2]}}, b"", b"", {}

        with patch("model_formats.check_tokenizer"), patch("model_formats.read_safetensors_snapshot", side_effect=snapshot):
            with self.assertRaisesRegex(ValueError, "tensor index disagrees"):
                inspect_model(root)

    def test_catalogue_rejects_index_change_even_when_tensor_map_matches(self):
        from model_formats import inspect_model
        root = self.index.parent
        (root / "config.json").write_text('{"model_type":"qwen3_moe"}')
        (root / "a.safetensors").touch()
        self.index.write_text('{"weight_map":{"expected":"a.safetensors"}}')

        def snapshot(path):
            self.index.unlink()
            return {}, {"expected": {"shape": [2]}}, b"", b"", {}

        with patch("model_formats.check_tokenizer"), patch("model_formats.read_safetensors_snapshot", side_effect=snapshot):
            with self.assertRaisesRegex(ValueError, "index changed during inspection"):
                inspect_model(root)

    def test_catalogue_admits_valid_index_and_unindexed_checkpoint(self):
        from model_formats import inspect_model
        root = self.index.parent
        (root / "config.json").write_text('{"model_type":"qwen3_moe"}')
        (root / "model.safetensors").touch()
        self.index.write_text('{"weight_map":{"expected":"model.safetensors"}}')
        snapshot = ({}, {"expected": {"shape": [2, 3]}}, b"", b"", {})
        with patch("model_formats.check_tokenizer"), patch("model_formats.read_safetensors_snapshot", return_value=snapshot):
            self.assertEqual(6, inspect_model(root)["parameters"])
            self.index.unlink()
            self.assertEqual(6, inspect_model(root)["parameters"])
