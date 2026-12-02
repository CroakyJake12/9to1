"""Offline, owner-reviewed text conversion into existing ALORA custody.

Never called on untrusted mentor output directly. No model, network, training,
promotion, or automatic authorship claim. The owner supplies the approved
request digest, target tokenizer/render contract, and independent evaluation
sources. Existing custody and curriculum validators remain authoritative.
"""
from __future__ import annotations

from collections import Counter
from dataclasses import dataclass
import hashlib
import importlib.metadata
import os
from pathlib import Path
import re
import unicodedata

from custody.artifacts import create_directory, _fsync_directory
from custody.provenance import validate_dataset_manifest, _lineage
from .data import CATEGORIES, TrainingDataset, token_sha256, _verified_bytes
from .curriculum import validate_counts
from .workflow import canonical, read_json, _write, verify_artifact

SPLITS = ("train", "validation", "final_held_out")
MAX_SOURCES = 128
MAX_ROWS = 128
MAX_TOTAL_TOKENS = 4_000_000
SHA = re.compile(r"[0-9a-f]{64}\Z")


@dataclass(frozen=True)
class CorpusPolicy:
    """Trusted backend code, never a callable or waiver supplied by a mentor.

    The reviewed request binds the exact policy identity/authorization. Backend
    construction supplies independently pinned validators and dataset parser.
    Default callers retain the original five-domain production policy.
    """
    identity: dict
    categories: tuple
    verify_authority: object
    validate_counts: object
    dataset_factory: object

    def verify(self, selected):
        if (type(self.identity) is not dict or self.identity != selected or
                set(selected) != {"id", "authorization"} or
                type(selected["id"]) is not str or not re.fullmatch(r"[a-z0-9][a-z0-9-]{0,127}", selected["id"]) or
                type(self.categories) is not tuple or not 1 <= len(self.categories) <= 32 or
                len(set(self.categories)) != len(self.categories) or
                any(type(name) is not str or not re.fullmatch(r"[a-z_]{1,64}", name) for name in self.categories) or
                not all(callable(f) for f in (self.verify_authority, self.validate_counts, self.dataset_factory))):
            raise ValueError("Reviewed corpus policy differs from the explicitly selected backend")
        verify_artifact(_pin(selected["authorization"]), limit=65536)
        self.verify_authority(selected["authorization"])
        return self


def _corpus_policy(request, policy):
    selected = request.get("corpus_policy")
    if policy is None:
        if selected is not None:
            raise ValueError("Select the reviewed backend explicitly for this corpus policy")
        return CATEGORIES, validate_counts, TrainingDataset, None
    if type(policy) is not CorpusPolicy or selected is None:
        raise ValueError("An explicitly selected corpus policy needs its reviewed identity")
    policy.verify(selected)
    return policy.categories, policy.validate_counts, policy.dataset_factory, selected


def _fields(value, keys):
    if type(value) is not dict or set(value) != set(keys):
        raise ValueError("Unexpected reviewed import fields")
    return value


def _text(value, limit, *, empty=False):
    if (type(value) is not str or (not empty and not value.strip())
            or len(value.encode("utf-8")) > limit or "\0" in value):
        raise ValueError("Invalid bounded reviewed import text")
    return value


def _key(text):
    return " ".join(unicodedata.normalize("NFKC", text).casefold().split())


def _pin(pin):
    _fields(pin, ("path", "sha256"))
    if type(pin["sha256"]) is not str or not SHA.fullmatch(pin["sha256"]):
        raise ValueError("Exact source SHA-256 required")
    return pin


def _pin_json(pin, *, limit=1024 * 1024):
    path = verify_artifact(_pin(pin), limit=limit)
    return read_json(path, sha256=pin["sha256"], limit=limit)


def _load_tokenizer(pin, version):
    # No Hub, executable template or remote code. The exact target recipe
    # supplies the literal text boundaries and pinned tokenizer.json.
    if importlib.metadata.version("tokenizers") != version:
        raise ValueError("Installed tokenizers version differs from approval")
    from tokenizers import Tokenizer
    path = verify_artifact(_pin(pin), limit=64 * 1024 * 1024)
    raw = _verified_bytes(path, pin["sha256"], 64 * 1024 * 1024)
    tokenizer = Tokenizer.from_str(raw.decode("utf-8"))
    tokenizer.no_truncation()
    tokenizer.no_padding()
    return tokenizer


def _tokens(tokenizer, render, prompt, response, max_tokens, vocab_size):
    # Full-text encoding retains real BPE boundaries. Refuse non-prefix-
    # compatible formats rather than supervise part of the user prompt.
    prefix = render["before_user"] + prompt + render["before_assistant"]
    full = prefix + response + render["after_assistant"]
    head = tokenizer.encode(prefix, add_special_tokens=False).ids
    ids = tokenizer.encode(full, add_special_tokens=False).ids
    if not 1 <= len(head) < len(ids) <= max_tokens or ids[:len(head)] != head:
        raise ValueError("Invalid tokenized assistant boundary or context limit")
    if any(type(t) is not int or not 0 <= t < vocab_size for t in ids):
        raise ValueError("Tokenizer output differs from approved vocabulary")
    return {"input_ids": ids, "attention_mask": [1] * len(ids),
            "labels": [-100] * len(head) + ids[len(head):]}


def import_objective(record_path, *, record_sha256, output, _tokenizer_loader=_load_tokenizer,
                     corpus_policy=None):
    """Consume a pinned service objective and its exact reviewed import request.

    The caller explicitly selects the local objective record and digest. This
    rechecks all original candidate bytes and forbids reusing even repackaged
    mentor-generated prompts for independent evaluation.
    """
    record_path = Path(record_path)
    record = _pin_json({"path": str(record_path), "sha256": record_sha256},
                       limit=4 * 1024 * 1024)
    identity = record.get("id")
    if (record.get("schema") != "train-objective-v1" or record.get("state") != "prepared"
            or type(identity) is not str or not re.fullmatch(r"[0-9a-f]{32}", identity)
            or record_path.name != identity + ".json" or record_path.parent.name != "objectives"):
        raise ValueError("Expected a pinned prepared service objective")
    handoff = record.get("reviewed_import")
    if (type(handoff) is not dict or handoff.get("schema") != "train-reviewed-import-handoff-v1"
            or handoff.get("objective_id") != identity
            or any(handoff.get(k) is not False for k in
                   ("import_executed", "eligibility_verified", "independent_authorship_proven", "training_started"))
            or handoff.get("candidate_bytes_verified") is not True
            or any(handoff.get(k) != record.get(k) for k in ("mentor_model", "target_model", "device_ids"))):
        raise ValueError("Objective has no matching reviewed import custody handoff")
    request_sha = handoff.get("request_sha256")
    if type(request_sha) is not str or not SHA.fullmatch(request_sha):
        raise ValueError("Invalid reviewed request digest")
    expected = record_path.parent.parent / "inputs" / (request_sha + ".json")
    if handoff.get("request_path") != str(expected):
        raise ValueError("Reviewed request is not the retained service snapshot")
    candidate = record.get("candidate")
    if type(candidate) is not dict:
        raise ValueError("Prepared candidate is missing")
    splits = _fields(candidate.get("splits"), SPLITS)
    reserved_keys, pins = set(), {}
    for split, ref in splits.items():
        _fields(ref, ("path", "sha256", "rows"))
        if ref["path"] != str(record_path.parent / identity / (split + ".json")):
            raise ValueError("Candidate path is not owned by this objective")
        pin = {"path": ref["path"], "sha256": ref["sha256"]}
        candidate_doc = _pin_json(pin, limit=8 * 1024 * 1024)
        _fields(candidate_doc, ("schema", "split", "rows"))
        examples = candidate_doc["rows"]
        if (candidate_doc["schema"] != "train-text-candidate-v1" or candidate_doc["split"] != split
                or type(examples) is not list or not 1 <= len(examples) <= MAX_ROWS
                or type(ref["rows"]) is not int or ref["rows"] != len(examples)):
            raise ValueError("Candidate split identity or count changed")
        for row in examples:
            _fields(row, ("prompt", "response"))
            key = _key(_text(row["prompt"], 16384))
            if key in reserved_keys:
                raise ValueError("Candidate prompt overlap")
            reserved_keys.add(key)
        pins[split] = pin
    if pins["train"]["sha256"] != handoff.get("candidate_train_sha256"):
        raise ValueError("Reviewed training candidate identity changed")
    binding = {"objective_id": identity, "objective_record_sha256": record_sha256,
               "mentor": record["mentor_model"], "target_model": record["target_model"],
               "reviewer": handoff["reviewer"], "train_pin": pins["train"],
               "reserved_hashes": {p["sha256"] for p in pins.values()},
               "reserved_keys": reserved_keys}
    return import_reviewed(expected, request_sha256=request_sha, output=output,
                           _tokenizer_loader=_tokenizer_loader, _objective_binding=binding,
                           corpus_policy=corpus_policy)


def import_reviewed(request_path, *, request_sha256, output, _tokenizer_loader=_load_tokenizer,
                    _objective_binding=None, corpus_policy=None):
    """Convert approved sources without replacing any existing output."""
    # The digest must be supplied by the trusted operator, not by the model.
    req = _pin_json({"path": str(request_path), "sha256": request_sha256})
    _fields(req, ("schema", "purpose", "mentor", "reviewer", "review_evidence",
                  "target_model", "tokenizer", "tokenizers_version", "render",
                  "vocab_size", "max_tokens", "sources") +
                  (("corpus_policy",) if "corpus_policy" in req else ()))
    purpose = req["purpose"]
    if req["schema"] != "alora-reviewed-import-v1" or purpose not in ("real_training", "software_test_only"):
        raise ValueError("Invalid reviewed ALORA import schema or purpose")
    categories_allowed, check_counts, dataset_factory, policy_identity = _corpus_policy(req, corpus_policy)
    mentor, reviewer = (_text(req[k], 256) for k in ("mentor", "reviewer"))
    if _key(mentor) == _key(reviewer):
        raise ValueError("Review identity must differ from generating mentor")
    _text(req["review_evidence"], 2048)
    _text(req["target_model"], 256)
    if _objective_binding is not None:
        binding = _objective_binding
        if (purpose != "real_training"
                or any(req[k] != binding[k] for k in ("mentor", "target_model", "reviewer"))):
            raise ValueError("Reviewed request differs from objective handoff")
    version = _text(req["tokenizers_version"], 128)
    render = _fields(req["render"], ("before_user", "before_assistant", "after_assistant"))
    for name in render:
        _text(render[name], 8192, empty=True)
    if not render["before_assistant"]:
        raise ValueError("An explicit approved assistant boundary is required")
    max_tokens, vocab = req["max_tokens"], req["vocab_size"]
    if type(max_tokens) is not int or not 2 <= max_tokens <= 32768:
        raise ValueError("Invalid approved maximum token count")
    if type(vocab) is not int or not 2 <= vocab <= 2147483647:
        raise ValueError("Invalid approved vocabulary")
    sources = req["sources"]
    if type(sources) is not list or not 3 <= len(sources) <= MAX_SOURCES:
        raise ValueError("Invalid reviewed source count")
    splits, source_hashes = set(), set()
    bound_train = 0
    for src in sources:
        _fields(src, ("split", "document", "author", "categories", "lineage"))
        split, author = src["split"], _text(src["author"], 256)
        if split not in SPLITS or (split != "train" and _key(author) == _key(mentor)):
            raise ValueError("Evaluation sources must be independently authored")
        # Reject unauthorized provenance before reading/tokenizing examples.
        lineage = src["lineage"]
        if type(lineage) is not list or not 1 <= len(lineage) <= 24:
            raise ValueError("Bounded reviewed source lineage is required")
        traces = [_lineage(item, purpose) for item in lineage]
        if not {"examples", "labels"} <= {trace.role for trace in traces}:
            raise ValueError("Examples and labels need explicit lineage")
        if split != "train" and any(trace.model_id and _key(trace.model_id) == _key(mentor)
                                    for trace in traces):
            raise ValueError("Evaluation lineage cannot use the generating mentor")
        pin = _pin(src["document"])
        if _objective_binding is not None:
            if split == "train" and pin == binding["train_pin"]:
                bound_train += 1
            elif pin["sha256"] in binding["reserved_hashes"]:
                raise ValueError("Reviewed source reuses a reserved objective candidate")
        if pin["sha256"] in source_hashes:
            raise ValueError("Duplicate reviewed source digest")
        source_hashes.add(pin["sha256"])
        splits.add(split)
    if splits != set(SPLITS):
        raise ValueError("All three reviewed splits are required")
    if _objective_binding is not None and bound_train != 1:
        raise ValueError("Reviewed request must contain the exact objective training candidate")
    tokenizer_pin = _pin(req["tokenizer"])
    verify_artifact(tokenizer_pin, limit=64 * 1024 * 1024)
    tokenizer = _tokenizer_loader(tokenizer_pin, version)
    output = Path(output)
    create_directory(output, exclusive=True)
    # Partial imports never publish manifest.json. The final manifest is the
    # commit point. An interrupted directory is preserved, not reused.
    files, seen, seen_prefixes, counts, total_tokens = [], set(), set(), Counter(), 0
    for index, src in enumerate(sources):
        split = src["split"]
        doc = _pin_json(src["document"], limit=8 * 1024 * 1024)
        _fields(doc, ("schema", "split", "rows"))
        if doc["split"] != split or doc["schema"] not in ("train-text-candidate-v1", "train-reviewed-text-v1"):
            raise ValueError("Source split or text schema differs from approval")
        if split != "train" and doc["schema"] != "train-reviewed-text-v1":
            raise ValueError("Same-mentor evaluation candidates cannot become heldout")
        raw_rows, categories = doc["rows"], src["categories"]
        if (type(raw_rows) is not list or not 1 <= len(raw_rows) <= MAX_ROWS
                or type(categories) is not list or len(categories) != len(raw_rows)
                or any(c not in categories_allowed for c in categories)):
            raise ValueError("Each reviewed row needs a valid curriculum category")
        rows = []
        for i, (row, category) in enumerate(zip(raw_rows, categories)):
            _fields(row, ("prompt", "response"))
            prompt, response = _text(row["prompt"], 16384), _text(row["response"], 32768)
            key = _key(prompt)
            if _objective_binding is not None and split != "train" and key in binding["reserved_keys"]:
                raise ValueError("Evaluation prompt reuses mentor-generated objective candidate")
            if key in seen:
                raise ValueError("Normalized prompt reuse in reviewed corpus")
            seen.add(key)
            token_row = _tokens(tokenizer, render, prompt, response, max_tokens, vocab)
            boundary = next(i for i, label in enumerate(token_row["labels"]) if label != -100)
            prefix_hash = hashlib.sha256(canonical(token_row["input_ids"][:boundary])).hexdigest()
            if prefix_hash in seen_prefixes:
                raise ValueError("Tokenized prompt reuse in reviewed corpus")
            seen_prefixes.add(prefix_hash)
            total_tokens += len(token_row["input_ids"])
            if total_tokens > MAX_TOTAL_TOKENS:
                raise ValueError("Reviewed import exceeds bounded total token budget")
            if split == "train":
                counts[category] += 1
            rows.append({"id": f"{split}-{index}-{i}", "category": category, **token_row})
        payload = b"".join(canonical(row) + b"\n" for row in rows)
        name = f"{split}-{index}.jsonl"
        pin = _write(output / name, payload, mode=0o400)
        files.append({"id": f"{split}-{index}", "split": split, "path": name,
                      "sha256": pin["sha256"], "size_bytes": len(payload),
                      "lineage": src["lineage"],
                      "samples": [{"id": row["id"], "sha256": token_sha256(row)} for row in rows]})
    counts = {category: counts[category] for category in categories_allowed}
    if purpose == "real_training":
        check_counts(counts)
    manifest = {"schema": 1, "purpose": purpose, "files": files}
    validate_dataset_manifest(manifest, purpose=purpose)
    pending = output / ".pending-manifest.json"
    pin = _write(pending, canonical(manifest), mode=0o400)
    dataset = dataset_factory(pending, output, expected_sha256=pin["sha256"],
                              purpose=purpose, max_tokens=max_tokens, vocab_size=vocab)
    receipt = {"schema": "alora-reviewed-import-receipt-v1",
               "request_sha256": request_sha256, "target_model": req["target_model"],
               "tokenizer_sha256": tokenizer_pin["sha256"], "tokenizers_version": version,
               "render_sha256": hashlib.sha256(canonical(render)).hexdigest(),
               "source_sha256": sorted(source_hashes), "reviewer": reviewer,
               "manifest_sha256": pin["sha256"], "dataset_sha256": dataset.dataset_sha256,
               "purpose": purpose, "category_counts": counts,
               "token_count": total_tokens, "vocab_size": vocab, "max_tokens": max_tokens,
               "custody_bytes_verified": True, "independent_authorship_proven": False,
               "training_started": False, "gpu_qualified": False}
    if policy_identity is not None:
        receipt["corpus_policy"] = policy_identity
    if _objective_binding is not None:
        receipt.update(objective_id=binding["objective_id"],
                       objective_record_sha256=binding["objective_record_sha256"],
                       candidate_train_sha256=binding["train_pin"]["sha256"])
    # Do not claim independent authorship from string IDs. The existing
    # independent admission remains mandatory; no workflow is registered.
    _write(output / "import-receipt.json", canonical(receipt), mode=0o400)
    os.rename(pending, output / "manifest.json")
    _fsync_directory(output)
    return {**receipt, "manifest_path": str(output / "manifest.json")}
