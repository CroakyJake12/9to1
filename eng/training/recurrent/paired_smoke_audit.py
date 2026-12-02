"""Read-only, identity-bound evaluation audit for the local Round2 loop smoke suite.

Never supplies prompts/keys to a model; re-scores sealed local outputs using a
caller-pinned copy of the existing scorer. No model imports or GPU allocation.
No promotion decision: the 20-item diagnostic suite is not a generalization test.
"""
from __future__ import annotations

import argparse
from collections import Counter
import hashlib
import json
import math
from pathlib import Path
import re
import subprocess
import sys
import tempfile

ROUND2 = "8f3c9db131d5f240b0801e46606bee6727c6a69294cff0d6be0d7b0b3485f529"
PROTOCOL = ("prompt_hash", "answer_key_hash", "tokenizer_hashes", "thinking",
            "max_new_tokens", "max_context", "sampling", "speculative_decode",
            "prompt_lengths")
HEX = re.compile(r"[0-9a-f]{64}")


def strict_json(raw):
    def pairs(items):
        obj = {}
        for k, v in items:
            if k in obj:
                raise ValueError("duplicate JSON member")
            obj[k] = v
        return obj

    def constant(_):
        raise ValueError("nonfinite JSON constant")

    def finite_float(value):
        number = float(value)
        if not math.isfinite(number):
            raise ValueError("nonfinite JSON number")
        return number

    return json.loads(raw, object_pairs_hook=pairs, parse_constant=constant,
                      parse_float=finite_float)


def sha(raw):
    return hashlib.sha256(raw).hexdigest()


def pinned(path, expected):
    if not isinstance(expected, str) or not HEX.fullmatch(expected):
        raise ValueError("expected SHA-256 is not a full lowercase digest")
    raw = Path(path).read_bytes()
    if sha(raw) != expected:
        raise ValueError("pinned file differs: " + Path(path).name)
    return raw


def verify_identity(identity, prompt_hash, key_hash):
    if identity.get("checkpoint", {}).get("checkpoint_sha256") != ROUND2:
        raise ValueError("not the immutable Round2 anchor")
    if identity.get("checkpoint", {}).get("round2_steps") != 502:
        raise ValueError("not the 502-update anchor")
    if identity.get("prompt_hash") != prompt_hash or identity.get("answer_key_hash") != key_hash:
        raise ValueError("different frozen suite")
    if any(k not in identity for k in PROTOCOL):
        raise ValueError("incomplete comparison protocol")
    for k in ("max_new_tokens", "max_context", "planned"):
        if type(identity.get(k)) is not int or identity[k] <= 0:
            raise ValueError("invalid budget or planned count")
    if type(identity["thinking"]) is not bool:
        raise ValueError("thinking mode not specified")
    if not isinstance(identity["tokenizer_hashes"], dict) or not identity["tokenizer_hashes"]:
        raise ValueError("tokenizer identity missing")
    if not all(isinstance(v, str) and HEX.fullmatch(v) for v in identity["tokenizer_hashes"].values()):
        raise ValueError("tokenizer digest invalid")
    if not isinstance(identity["sampling"], str) or not identity["sampling"]:
        raise ValueError("sampling protocol missing")
    if not isinstance(identity["speculative_decode"], str) or not identity["speculative_decode"]:
        raise ValueError("decoding protocol missing")
    if not isinstance(identity["prompt_lengths"], dict) or not all(
            type(v) is int and v > 0 for v in identity["prompt_lengths"].values()):
        raise ValueError("prompt lengths missing")
    if not isinstance(identity.get("engine_sha256"), str) or not HEX.fullmatch(identity["engine_sha256"]):
        raise ValueError("engine identity missing")


def wilson(k, n):
    if n == 0:
        return None
    z = 1.959963984540054
    p = k / n
    denom = 1 + z*z/n
    center = (p + z*z/(2*n))/denom
    delta = z*math.sqrt(p*(1-p)/n + z*z/(4*n*n))/denom
    return [max(0., center-delta), min(1., center+delta)]


def summarize_score(score, responses, ids):
    rows = score["items"]
    if len(rows) != len(ids) or len({r["id"] for r in rows}) != len(rows) or {r["id"] for r in rows} != ids:
        raise ValueError("score IDs differ from frozen suite")
    out = {}
    for row in rows:
        i = row["id"]
        if type(row["completed"]) is not bool or type(row["pass"]) is not bool:
            raise ValueError("score booleans invalid")
        if row["completed"] != (i in responses) or (row["pass"] and not row["completed"]):
            raise ValueError("score completion conflicts with raw response")
        if row["completed"] and row["finish"] != responses[i].get("finish"):
            raise ValueError("score finish reason conflicts with raw response")
        out[i] = row
    complete = len(responses)
    correct = sum(r["pass"] for r in rows)
    if (score["planned"], score["completed"], score["passed"]) != (len(ids), complete, correct):
        raise ValueError("score totals disagree")
    return out


def timing(rows):
    def nonnegative(x):
        return type(x) in (int, float) and math.isfinite(x) and x >= 0
    if not rows:
        return None
    if not all(type(r.get("tokens")) is int and r["tokens"] >= 0 and
               nonnegative(r.get("wall_s")) and nonnegative(r.get("decode_s"))
               and r["decode_s"] <= r["wall_s"] for r in rows):
        return None
    tokens = sum(r["tokens"] for r in rows)
    wall = sum(r["wall_s"] for r in rows)
    decode = sum(r["decode_s"] for r in rows)
    return {"tokens": tokens, "wall_seconds": wall, "decode_seconds": decode,
            "end_to_end_tokens_per_second": tokens/wall if wall else None,
            "decode_tokens_per_second": tokens/decode if decode else None}


def paired(a, b, ids):
    both = sorted(i for i in ids if a[i]["completed"] and b[i]["completed"])
    gains = sum(not a[i]["pass"] and b[i]["pass"] for i in both)
    losses = sum(a[i]["pass"] and not b[i]["pass"] for i in both)
    same_correct = sum(a[i]["pass"] and b[i]["pass"] for i in both)
    discordant = gains + losses
    # Exact two-sided paired sign/McNemar test, not an unpaired proportion test.
    p = min(1., 2*sum(math.comb(discordant, i) for i in range(min(gains, losses)+1))/2**discordant)
    return {"common_completed": len(both), "planned": len(ids),
            "baseline_only_completed": sum(a[i]["completed"] and not b[i]["completed"] for i in ids),
            "candidate_only_completed": sum(b[i]["completed"] and not a[i]["completed"] for i in ids),
            "both_correct": same_correct, "both_wrong": len(both)-same_correct-gains-losses,
            "gains": gains, "losses": losses,
            "baseline_correct_common": same_correct+losses,
            "candidate_correct_common": same_correct+gains,
            "accuracy_delta_common": (gains-losses)/len(both) if both else None,
            "exact_p_two_sided": p if both else None}, both


def verify_loop(identity, expected):
    adapter, depth, config = expected
    if not all(isinstance(x, str) and HEX.fullmatch(x) for x in (adapter, config)):
        raise ValueError("loop adapter/config require full SHA-256")
    if type(depth) is not int or depth < 1:
        raise ValueError("invalid loop depth")
    loop = identity.get("loop")
    if not isinstance(loop, dict) or (loop.get("adapter_sha256"), loop.get("depth"),
                                      loop.get("config_sha256")) != (adapter, depth, config) or type(loop.get("depth")) is not int:
        raise ValueError("loop adapter/depth/config differs from independent receipt")


def audit(suite, scorer_digest, baseline, candidate=None, *, candidate_loop=None):
    if (candidate is None) != (candidate_loop is None):
        raise ValueError("candidate and independently pinned loop identity are both required")
    suite = Path(suite)
    scorer = pinned(suite/"score_v1_2.py", scorer_digest)
    prompts = (suite/"prompts.json").read_bytes()
    keys = (suite/"answer-key.json").read_bytes()
    plist = strict_json(prompts)
    ids = {p["id"] for p in plist}
    if not ids or len(ids) != len(plist) or ids != set(strict_json(keys)):
        raise ValueError("invalid frozen prompt/key identity set")

    def load(spec):
        directory, identity_hash, response_hash = spec
        directory = Path(directory)
        identity = strict_json(pinned(directory/"identity.json", identity_hash))
        verify_identity(identity, sha(prompts), sha(keys))
        if identity["planned"] != len(ids) or set(identity["prompt_lengths"]) != ids:
            raise ValueError("identity planned/prompt lengths mismatch")
        raw = pinned(directory/"responses.jsonl", response_hash)
        responses = {}
        for line in raw.splitlines():
            if not line.strip():
                continue
            row = strict_json(line)
            i = row["id"]
            if i not in ids or i in responses or not isinstance(row.get("response"), str):
                raise ValueError("invalid or duplicate response ID")
            if row.get("prompt_tokens") != identity["prompt_lengths"][i]:
                raise ValueError("response prompt length differs from identity")
            if "tokens" not in row or type(row["tokens"]) is not int or not 0 <= row["tokens"] <= identity["max_new_tokens"]:
                raise ValueError("response token budget invalid")
            responses[i] = row
        # Copy only into a private local temporary directory, using the exact bytes
        # already read. No network, model or third-party scorer is invoked.
        with tempfile.TemporaryDirectory(prefix="round2-paired-audit-") as tmp:
            t = Path(tmp)
            for name, data in (("score.py", scorer), ("prompts.json", prompts),
                               ("answer-key.json", keys), ("responses.jsonl", raw)):
                (t/name).write_bytes(data)
            result = subprocess.run([sys.executable, "-I", "-B", str(t/"score.py"),
                                     str(t/"responses.jsonl")], check=True,
                                    stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            score = strict_json(result.stdout)
        scored = summarize_score(score, responses, ids)
        complete, passed = score["completed"], score["passed"]
        summary = {"identity_sha256": identity_hash, "responses_sha256": response_hash,
                   "engine_sha256": identity["engine_sha256"], "completed": complete,
                   "passed": passed, "planned": len(ids),
                   "completed_accuracy": passed/complete if complete else None,
                   "planned_fraction_passed": passed/len(ids), "wilson95_descriptive": wilson(passed, complete),
                   "finish_counts": dict(Counter(str(row.get("finish", "unknown")) for row in responses.values())),
                   "timing": timing(list(responses.values()))}
        return identity, responses, scored, summary

    ai, ar, asc, asum = load(baseline)
    result = {"schema": 1, "anchor_sha256": ROUND2, "scorer_sha256": scorer_digest,
              "prompts_sha256": sha(prompts), "answer_key_sha256": sha(keys),
              "baseline": asum, "scope": "Frozen diagnostic smoke only; no promotion or capability ranking."}
    if candidate is not None:
        bi, br, bsc, bsum = load(candidate)
        verify_loop(bi, candidate_loop)
        bsum["loop"] = dict(zip(("adapter_sha256", "depth", "config_sha256"), candidate_loop))
        # A duplicate artifact or incomplete provenance is not a second experiment.
        if bsum["identity_sha256"] == asum["identity_sha256"] or bsum["responses_sha256"] == asum["responses_sha256"]:
            raise ValueError("comparison arms are not independently identified")
        delta, common = paired(asc, bsc, ids)
        mismatch = [k for k in PROTOCOL if ai[k] != bi[k]]
        if ai["engine_sha256"] != bi["engine_sha256"]:
            mismatch.append("engine_sha256")
        if "environment_overrides" not in ai or "environment_overrides" not in bi or ai["environment_overrides"] != bi["environment_overrides"]:
            mismatch.append("environment_overrides")
        if not ai["checkpoint"].get("native_candidate_sidecar_sha256") or ai["checkpoint"].get("native_candidate_sidecar_sha256") != bi["checkpoint"].get("native_candidate_sidecar_sha256"):
            mismatch.append("anchor_sidecar")
        fully_matched = not mismatch and len(common) == len(ids)
        if not fully_matched:
            # Descriptive common-item delta still useful, but avoid inferential claim.
            delta["exact_p_two_sided"] = None
        result.update(candidate=bsum, comparison=delta, protocol_differences=mismatch,
                      complete_protocol_match=fully_matched,
                      identical_engine=ai["engine_sha256"] == bi["engine_sha256"],
                      baseline_common_timing=timing([ar[i] for i in common]),
                      candidate_common_timing=timing([br[i] for i in common]),
                      timing_note="Descriptive only: identical settings/engine are necessary but not sufficient for controlled timing.")
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--suite", type=Path, required=True)
    parser.add_argument("--scorer-sha256", required=True)
    parser.add_argument("--baseline", nargs=3, metavar=("DIRECTORY","IDENTITY_SHA256","RESPONSES_SHA256"), required=True)
    parser.add_argument("--candidate", nargs=3, metavar=("DIRECTORY","IDENTITY_SHA256","RESPONSES_SHA256"))
    parser.add_argument("--candidate-loop", nargs=3, metavar=("ADAPTER_SHA256","DEPTH","CONFIG_SHA256"),
                        help="independent sealed identity of actual candidate; same fields in identity.json.loop")
    args = parser.parse_args()
    loop = None if args.candidate_loop is None else (args.candidate_loop[0], int(args.candidate_loop[1]), args.candidate_loop[2])
    print(json.dumps(audit(args.suite, args.scorer_sha256, args.baseline, args.candidate, candidate_loop=loop),
                     indent=2, allow_nan=False))


if __name__ == "__main__":
    main()
