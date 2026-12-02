"""Software-only arithmetic/character tokenizer fixtures; not training data."""
import hashlib
import json
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest

from alora.candidate_import import import_objective, import_reviewed, _tokens
from alora.data import TrainingDataset
from custody.artifacts import CustodyError


class FixtureTokenizer:
    def encode(self, text, *, add_special_tokens):
        if add_special_tokens:
            raise AssertionError("Unexpected implicit token insertion")
        return SimpleNamespace(ids=[ord(c) for c in text])


class ReviewedImportTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.output = self.root / "out"
        self.request = self.root / "approved.json"
        self.req = {"schema": "alora-reviewed-import-v1", "purpose": "software_test_only",
                    "mentor": "fixture-a", "reviewer": "fixture-b",
                    "review_evidence": "Software-only parser test",
                    "target_model": "fixture-model", "tokenizer": self.pin("tokenizer.json", {}),
                    "tokenizers_version": "fixture", "render": {"before_user": "U:",
                    "before_assistant": "|A:", "after_assistant": "|"},
                    "vocab_size": 256, "max_tokens": 64, "sources": []}
        for i, split in enumerate(("train", "validation", "final_held_out")):
            schema = "train-text-candidate-v1" if split == "train" else "train-reviewed-text-v1"
            doc = {"schema": schema, "split": split,
                   "rows": [{"prompt": str(i), "response": str(i + 1)}]}
            self.req["sources"].append({"split": split, "document": self.pin(split+".json", doc),
                "author": "fixture-a" if split == "train" else "fixture-b",
                "categories": ["coding"],
                "lineage": [{"role": role, "origin": "software_test_only",
                             "producer": "fixture", "evidence": "Parser fixture only"}
                            for role in ("examples", "labels")]})

    def pin(self, name, doc):
        raw = json.dumps(doc).encode()
        path = self.root / name
        path.write_bytes(raw)
        return {"path": str(path), "sha256": hashlib.sha256(raw).hexdigest()}

    def execute(self):
        pin = self.pin(self.request.name, self.req)
        return import_reviewed(self.request, request_sha256=pin["sha256"], output=self.output,
                               _tokenizer_loader=lambda *_: FixtureTokenizer())

    def test_conversion_reuses_custody_and_masks_all_prompt_tokens(self):
        result = self.execute()
        self.assertFalse(result["training_started"])
        self.assertFalse(result["independent_authorship_proven"])
        dataset = TrainingDataset(Path(result["manifest_path"]), self.output,
                                  expected_sha256=result["manifest_sha256"], purpose="software_test_only",
                                  max_tokens=64, vocab_size=256)
        row, = dataset.rows()
        self.assertEqual([-100]*6 + [49, 124], row["labels"])
        self.assertEqual(row, dataset.snapshot(row))
        self.assertEqual("train-0-0", row["id"])
        with self.assertRaises(FileExistsError):
            self.execute()

    def test_changed_source_rejected_before_manifest_publication(self):
        Path(self.req["sources"][0]["document"]["path"]).write_text("{}")
        with self.assertRaises(ValueError):
            self.execute()
        self.assertFalse((self.output / "manifest.json").exists())

    def test_same_mentor_or_same_candidate_holdout_rejected(self):
        self.req["sources"][2]["author"] = "FIXTURE-A"
        with self.assertRaisesRegex(ValueError, "independently"):
            self.execute()
        self.req["sources"][2]["author"] = "fixture-b"
        doc = {"schema": "train-text-candidate-v1", "split": "final_held_out",
               "rows": [{"prompt": "2", "response": "3"}]}
        self.req["sources"][2]["document"] = self.pin("final_held_out.json", doc)
        with self.assertRaisesRegex(ValueError, "cannot become heldout"):
            self.execute()
        self.assertFalse((self.output / "manifest.json").exists())

    def test_cross_split_prompt_overlap_rejected(self):
        doc = {"schema": "train-reviewed-text-v1", "split": "validation",
               "rows": [{"prompt": "０", "response": "x"}]}
        self.req["sources"][1]["document"] = self.pin("validation.json", doc)
        with self.assertRaisesRegex(ValueError, "prompt reuse"):
            self.execute()
        self.assertFalse((self.output / "manifest.json").exists())

    def test_tokenized_prompt_overlap_cannot_hide_behind_distinct_text(self):
        class CollapsingTokenizer(FixtureTokenizer):
            def encode(self, text, **kw):
                return super().encode(text.replace("U:1", "U:0"), **kw)
        pin = self.pin(self.request.name, self.req)
        with self.assertRaisesRegex(ValueError, "Tokenized prompt reuse"):
            import_reviewed(self.request, request_sha256=pin["sha256"], output=self.output,
                            _tokenizer_loader=lambda *_: CollapsingTokenizer())
        self.assertFalse((self.output / "manifest.json").exists())

    def test_prohibited_lineage_is_rejected_before_tokenizer_load(self):
        self.req["sources"][0]["lineage"][0]["producer"] = "ChatGPT"
        pin = self.pin(self.request.name, self.req)
        with self.assertRaisesRegex(CustodyError, "excluded"):
            import_reviewed(self.request, request_sha256=pin["sha256"], output=self.output,
                            _tokenizer_loader=lambda *_: self.fail("Tokenizer must not load"))
        self.assertFalse(self.output.exists())

    def _objective_fixture(self):
        identity = "a" * 32
        objectives = self.root / "objectives"
        owned = objectives / identity
        owned.mkdir(parents=True)
        (self.root / "inputs").mkdir()
        splits = {}
        for i, split in enumerate(("train", "validation", "final_held_out")):
            data = {"schema": "train-text-candidate-v1", "split": split,
                    "rows": [{"prompt": "original-" + str(i), "response": "fixture"}]}
            raw = json.dumps(data).encode()
            path = owned / (split + ".json")
            path.write_bytes(raw)
            splits[split] = {"path": str(path), "sha256": hashlib.sha256(raw).hexdigest(), "rows": 1}
        self.req["purpose"] = "real_training"
        self.req["sources"][0]["document"] = {k: splits["train"][k] for k in ("path", "sha256")}
        raw = json.dumps(self.req).encode()
        req_sha = hashlib.sha256(raw).hexdigest()
        req_path = self.root / "inputs" / (req_sha + ".json")
        req_path.write_bytes(raw)
        record = {"schema": "train-objective-v1", "id": identity, "state": "prepared",
                  "mentor_model": "fixture-a", "target_model": "fixture-model", "device_ids": ["gpu-a"],
                  "candidate": {"splits": splits}}
        record["reviewed_import"] = {
            "schema": "train-reviewed-import-handoff-v1", "objective_id": identity,
            "mentor_model": record["mentor_model"], "target_model": record["target_model"],
            "device_ids": record["device_ids"], "reviewer": "fixture-b",
            "request_path": str(req_path), "request_sha256": req_sha,
            "candidate_train_sha256": splits["train"]["sha256"], "candidate_bytes_verified": True,
            "import_executed": False, "eligibility_verified": False,
            "independent_authorship_proven": False, "training_started": False}
        return self.pin("objectives/" + identity + ".json", record), record

    def test_objective_handoff_passes_verified_original_prompt_exclusions(self):
        from unittest.mock import patch
        pin, record = self._objective_fixture()
        with patch("alora.candidate_import.import_reviewed", return_value={"fixture": True}) as owner:
            self.assertEqual({"fixture": True}, import_objective(Path(pin["path"]),
                             record_sha256=pin["sha256"], output=self.output))
        args, kw = owner.call_args
        self.assertEqual(Path(record["reviewed_import"]["request_path"]), args[0])
        self.assertEqual(record["reviewed_import"]["request_sha256"], kw["request_sha256"])
        self.assertEqual({"original-0", "original-1", "original-2"},
                         kw["_objective_binding"]["reserved_keys"])
        self.assertFalse(self.output.exists())

    def test_objective_handoff_refuses_modified_reserved_candidate(self):
        pin, record = self._objective_fixture()
        Path(record["candidate"]["splits"]["validation"]["path"]).write_text("{}")
        with self.assertRaises(ValueError):
            import_objective(Path(pin["path"]), record_sha256=pin["sha256"], output=self.output)
        self.assertFalse(self.output.exists())

    def test_objective_import_refuses_repackaged_reserved_evaluation_prompt(self):
        pin, record = self._objective_fixture()
        # The new evaluation file has an independent schema and different digest,
        # but contains a normalized prompt the original mentor already generated.
        doc = {"schema": "train-reviewed-text-v1", "split": "validation",
               "rows": [{"prompt": "ORIGINAL-1", "response": "different label"}]}
        self.req["sources"][1]["document"] = self.pin("validation.json", doc)
        for src in self.req["sources"]:
            for trace in src["lineage"]:
                trace["origin"] = "user_provided"
        raw = json.dumps(self.req).encode()
        sha = hashlib.sha256(raw).hexdigest()
        request = self.root / "inputs" / (sha + ".json")
        request.write_bytes(raw)
        record["reviewed_import"].update(request_path=str(request), request_sha256=sha)
        pin = self.pin("objectives/" + record["id"] + ".json", record)
        with self.assertRaisesRegex(ValueError, "Evaluation prompt reuses"):
            import_objective(Path(pin["path"]), record_sha256=pin["sha256"], output=self.output,
                             _tokenizer_loader=lambda *_: FixtureTokenizer())
        self.assertFalse((self.output / "manifest.json").exists())

    def test_nonprefix_tokenization_and_length_rejected(self):
        class Broken:
            def encode(self, text, **kw):
                return SimpleNamespace(ids=[len(text), 2])
        with self.assertRaisesRegex(ValueError, "boundary"):
            _tokens(Broken(), self.req["render"], "0", "1", 64, 256)
        with self.assertRaisesRegex(ValueError, "context"):
            _tokens(FixtureTokenizer(), self.req["render"], "0", "1", 2, 256)

    def test_real_purpose_does_not_relax_curriculum_or_fixture_origin(self):
        self.req["purpose"] = "real_training"
        with self.assertRaisesRegex(ValueError, "unauthorized origin"):
            self.execute()
        # An authorized-origin assertion still cannot waive the real curriculum.
        for src in self.req["sources"]:
            for trace in src["lineage"]:
                trace["origin"] = "user_provided"
        with self.assertRaisesRegex(ValueError, "5,000"):
            self.execute()
        self.assertFalse((self.output / "manifest.json").exists())


if __name__ == "__main__":
    unittest.main()
