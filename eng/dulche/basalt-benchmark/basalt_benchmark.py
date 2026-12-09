#!/usr/bin/env python3
"""Reproducible comparative benchmark for Dulche inference engines (Strata, Basalt,
llama.cpp) over any OpenAI-compatible loopback endpoint.

The point of this tool is a fair checkpoint comparison, not a headline number: the SAME
fixtures, SAME model alias, SAME sampling settings and SAME hardware are driven against
each engine label at 1/2/4/8 concurrent streams. It reports, per concurrency level:

* wall clock for the whole batch (prefill included, never excluded),
* time-to-first-token (first content delta; first reasoning delta reported separately),
* server-reported prompt / completion (accepted output) / cached / reasoning tokens,
* per-stream tokens-per-second and aggregate accepted tokens-per-second,
* p50/p95 request latency, finish reasons, errors and timeouts,
* deterministic checker pass/fail per fixture (exact/contains text, compilable Python,
  JSON keys, typed tool-call name + argument checks) -- task quality is measured, not
  eyeballed, and a run can be made to fail (`--strict`) when any checker fails,
* best-effort GPU temperature / memory samples from `nvidia-smi` when present
  (null when unavailable -- never invented).

Speculative draft tokens are never counted as delivered output: completion tokens are
taken verbatim from the server `usage` object (accepted tokens). If a server additionally
reports draft/window data inside `timings`, it is stored verbatim under `timings` and
left for offline analysis; this tool does not derive acceptance rates from it.

Safety: loopback endpoints only unless `--allow-remote` is given explicitly; URLs with
embedded credentials are refused; no secret is read, stored or sent. `--dry-run`
validates fixtures and prints the plan without any network use.

Deferred-checkpoint note: running this against a live GPU server is an approved-checkpoint
activity. CPU-only validation uses `--dry-run` and the bundled fake-server unit tests.
"""

from __future__ import annotations

import argparse
import ast
import concurrent.futures
import json
import math
import os
import platform
import re
import statistics
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.request
from datetime import datetime, timezone
from pathlib import Path
from urllib.parse import urlsplit

SCHEMA_VERSION = 1
DEFAULT_CONCURRENCIES = (1, 2, 4, 8)
NSM_SAMPLER_INTERVAL_S = 2.0


# --------------------------------------------------------------------------- fixtures

def load_fixtures(path: Path) -> list[dict]:
    fixtures = []
    for lineno, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
        line = line.strip()
        if not line:
            continue
        try:
            row = json.loads(line)
        except json.JSONDecodeError as exc:
            raise ValueError(f"{path}:{lineno}: invalid JSON: {exc}") from exc
        validate_fixture(row, f"{path}:{lineno}")
        fixtures.append(row)
    if not fixtures:
        raise ValueError(f"{path}: no fixtures found")
    return fixtures


def validate_fixture(row: dict, where: str) -> None:
    for key in ("id", "kind", "check"):
        if key not in row:
            raise ValueError(f"{where}: fixture is missing {key!r}")
    # Long-context fixtures carry needle/question instead of messages; expansion builds them.
    if "messages" in row:
        if not isinstance(row["messages"], list) or not row["messages"]:
            raise ValueError(f"{where}: messages must be a non-empty list")
    elif "context_tokens_target" not in row:
        raise ValueError(f"{where}: fixture is missing 'messages'")
    check = row["check"]
    ctype = check.get("type") if isinstance(check, dict) else None
    if ctype not in ("exact", "contains", "contains_all", "python_compiles", "json_keys", "tool_call"):
        raise ValueError(f"{where}: unknown checker type {ctype!r}")
    if ctype in ("exact", "contains") and not isinstance(check.get("value"), str):
        raise ValueError(f"{where}: checker {ctype} needs a string value")
    if ctype == "contains_all" and not isinstance(check.get("values"), list):
        raise ValueError(f"{where}: checker contains_all needs a values list")
    if ctype == "json_keys" and not isinstance(check.get("keys"), list):
        raise ValueError(f"{where}: checker json_keys needs a keys list")
    if ctype == "tool_call" and not isinstance(check.get("name"), str):
        raise ValueError(f"{where}: checker tool_call needs a function name")
    if "max_tokens" in row and (not isinstance(row["max_tokens"], int) or row["max_tokens"] <= 0):
        raise ValueError(f"{where}: max_tokens must be a positive int")


def expand_long_context(fixture: dict) -> dict:
    """Deterministically pad a long-context fixture to its declared token class.

    The filler is numbered, distinct lines (realistic log/agent context, and not a single
    repeated string the server prefix cache could collapse to nothing). Token counts here
    are character estimates for sizing only; the receipt records the server-reported prompt
    tokens, which are the measured truth. The default estimate is CHARS/4 (the original
    fixtures' sizing, preserved for comparability: measured actual tokens on the pinned
    pack ran ~1.65x the nominal class). A fixture may set ``chars_per_token`` to the
    measured density of this filler (~2.38 chars/token on the pinned pack, from the
    2026-12-09 qualification receipts) when its ``context_tokens_target`` is meant as
    actual tokens rather than the nominal class.
    """
    target = fixture.get("context_tokens_target")
    if not target:
        return fixture
    chars_per_token = fixture.get("chars_per_token", 4)
    if not isinstance(chars_per_token, (int, float)) or chars_per_token <= 0:
        raise ValueError(f"fixture {fixture.get('id')!r}: chars_per_token must be positive")
    target_chars = int(int(target) * chars_per_token)
    needle = fixture.get("needle", "")
    header = fixture.get("context_header", "Agent session log excerpt follows.\n")
    lines = [header]
    size = len(header)
    index = 0
    while size < target_chars:
        line = (f"[{index:06d}] build=nightly-{index % 97} module=worker-{index % 13} "
                f"event=heartbeat ok latency_ms={(index * 37) % 900 + 3} job={fixture['id']}-{index}\n")
        lines.append(line)
        size += len(line)
        index += 1
    if needle:
        lines.append(f"\nIMPORTANT NOTE: {needle}\n")
    lines.append("\nQuestion: " + fixture.get("question", ""))
    copied = dict(fixture)
    copied["messages"] = [{"role": "user", "content": "".join(lines)}]
    copied["_estimated_prompt_chars"] = size
    return copied


# --------------------------------------------------------------------------- checkers

def _normalise(text: str) -> str:
    return re.sub(r"\s+", " ", text).strip()


def _extract_python(text: str) -> str:
    match = re.search(r"```(?:python|py)?\s*\n(.*?)```", text, re.DOTALL)
    return match.group(1) if match else text


def run_checker(check: dict, content: str, tool_calls: list[dict]) -> tuple[bool, str]:
    ctype = check["type"]
    if ctype == "exact":
        return _normalise(content) == _normalise(check["value"]), "exact match"
    if ctype == "contains":
        return check["value"] in content, f"contains {check['value']!r}"
    if ctype == "contains_all":
        missing = [v for v in check["values"] if v not in content]
        return not missing, ("all present" if not missing else f"missing {missing}")
    if ctype == "python_compiles":
        try:
            ast.parse(_extract_python(content))
            return True, "python compiles"
        except SyntaxError as exc:
            return False, f"python syntax error: {exc}"
    if ctype == "json_keys":
        match = re.search(r"\{.*\}", content, re.DOTALL)
        if not match:
            return False, "no JSON object found"
        try:
            data = json.loads(match.group(0))
        except json.JSONDecodeError as exc:
            return False, f"invalid JSON: {exc}"
        if not isinstance(data, dict):
            return False, "JSON root is not an object"
        missing = [k for k in check["keys"] if k not in data]
        return not missing, ("keys present" if not missing else f"missing keys {missing}")
    if ctype == "tool_call":
        for call in tool_calls:
            fn = call.get("function") or {}
            if fn.get("name") != check["name"]:
                continue
            raw_args = fn.get("arguments") or "{}"
            try:
                args = json.loads(raw_args) if isinstance(raw_args, str) else raw_args
            except json.JSONDecodeError:
                return False, "tool arguments are not valid JSON"
            wanted = check.get("arguments_contains") or {}
            bad = {k: (args.get(k), v) for k, v in wanted.items()
                   if str(args.get(k, "")).casefold() != str(v).casefold()}
            return (not bad), ("tool call ok" if not bad else f"argument mismatch {bad}")
        return False, f"no tool call named {check['name']!r}"
    return False, f"unknown checker {ctype!r}"


# --------------------------------------------------------------------------- sampling

class GpuSampler:
    """Best-effort nvidia-smi sampler. Unavailable tooling yields explicit nulls."""

    def __init__(self) -> None:
        self._stop = threading.Event()
        self._thread: threading.Thread | None = None
        self.samples: list[dict] = []
        self.available = self._probe() is not None
        self._lock = threading.Lock()

    @staticmethod
    def _probe() -> str | None:
        try:
            out = subprocess.run(
                ["nvidia-smi", "--query-gpu=temperature.gpu,memory.used",
                 "--format=csv,noheader,nounits"],
                capture_output=True, text=True, timeout=10, check=False)
            return out.stdout if out.returncode == 0 and out.stdout.strip() else None
        except (OSError, subprocess.TimeoutExpired):
            return None

    def _run(self) -> None:
        while not self._stop.wait(NSM_SAMPLER_INTERVAL_S):
            parsed = self._probe()
            if parsed:
                with self._lock:
                    self.samples.append({"at": time.time(), "raw": parsed.strip()})
        parsed = self._probe()
        if parsed:
            with self._lock:
                self.samples.append({"at": time.time(), "raw": parsed.strip()})

    def __enter__(self) -> "GpuSampler":
        if self.available:
            self._thread = threading.Thread(target=self._run, daemon=True)
            self._thread.start()
        return self

    def __exit__(self, *exc) -> None:
        self._stop.set()
        if self._thread:
            self._thread.join(timeout=15)

    def summary(self) -> dict:
        if not self.available:
            return {"available": False, "samples": []}
        with self._lock:
            return {"available": True, "samples": list(self.samples)}


# --------------------------------------------------------------------------- transport

class BenchmarkRequestError(RuntimeError):
    pass


def _parse_sse_line(line: str, state: dict) -> None:
    if not line.startswith("data:"):
        return
    payload = line[5:].strip()
    if payload == "[DONE]":
        return
    try:
        chunk = json.loads(payload)
    except json.JSONDecodeError:
        return
    if isinstance(chunk.get("error"), dict):
        raise BenchmarkRequestError(f"server stream error: {chunk['error']}")
    if isinstance(chunk.get("usage"), dict):
        state["usage"] = chunk["usage"]
    if isinstance(chunk.get("timings"), dict):
        state["timings"] = chunk["timings"]
    choices = chunk.get("choices") or []
    if not choices:
        return
    choice = choices[0]
    if choice.get("finish_reason"):
        state["finish_reason"] = choice["finish_reason"]
    delta = choice.get("delta") or {}
    if delta.get("reasoning_content"):
        state.setdefault("first_reasoning_at", time.monotonic())
        state["reasoning_parts"].append(delta["reasoning_content"])
    if delta.get("content"):
        state.setdefault("first_token_at", time.monotonic())
        state["content_parts"].append(delta["content"])
    for tc in delta.get("tool_calls") or []:
        idx = tc.get("index", 0)
        calls = state["tool_calls"]
        while len(calls) <= idx:
            calls.append({"id": "", "type": "function",
                          "function": {"name": "", "arguments": ""}})
        entry = calls[idx]
        if tc.get("id"):
            entry["id"] = tc["id"]
        fn = tc.get("function") or {}
        entry["function"]["name"] += fn.get("name") or ""
        entry["function"]["arguments"] += fn.get("arguments") or ""


def run_one_request(base_url: str, model: str, fixture: dict, timeout_s: float) -> dict:
    expanded = expand_long_context(fixture)
    body: dict = {
        "model": model,
        "messages": expanded["messages"],
        "stream": True,
        "stream_options": {"include_usage": True},
        "temperature": fixture.get("temperature", 0.7),
        "max_tokens": fixture.get("max_tokens", 512),
    }
    if expanded["messages"] and expanded["messages"][0].get("role") == "system":
        body["messages"] = expanded["messages"]
    if fixture.get("tools"):
        body["tools"] = fixture["tools"]
        body["tool_choice"] = "auto"
    if fixture.get("reasoning_effort"):
        body["reasoning_effort"] = fixture["reasoning_effort"]

    request = urllib.request.Request(
        base_url.rstrip("/") + "/v1/chat/completions",
        data=json.dumps(body).encode("utf-8"),
        headers={"Content-Type": "application/json", "Accept": "text/event-stream"},
        method="POST")
    state: dict = {"content_parts": [], "reasoning_parts": [], "tool_calls": [],
                   "usage": None, "timings": None, "finish_reason": None}
    started = time.monotonic()
    try:
        with urllib.request.urlopen(request, timeout=timeout_s) as response:
            for raw in response:
                _parse_sse_line(raw.decode("utf-8", "replace").rstrip("\n"), state)
    except (urllib.error.URLError, TimeoutError, OSError) as exc:
        return {"fixture_id": fixture["id"], "error": f"{type(exc).__name__}: {exc}",
                "wall_seconds": time.monotonic() - started}
    wall = time.monotonic() - started
    usage = state["usage"] or {}
    prompt_tokens = usage.get("prompt_tokens")
    completion_tokens = usage.get("completion_tokens")
    cached = ((usage.get("prompt_tokens_details") or {}).get("cached_tokens"))
    reasoning_tokens = ((usage.get("completion_tokens_details") or {}).get("reasoning_tokens"))
    content = "".join(state["content_parts"])
    passed, note = run_checker(fixture["check"], content, state["tool_calls"])
    result = {
        "fixture_id": fixture["id"],
        "kind": fixture.get("kind"),
        "wall_seconds": round(wall, 4),
        "ttft_seconds": (round(state["first_token_at"] - started, 4)
                         if "first_token_at" in state else None),
        "first_reasoning_seconds": (round(state["first_reasoning_at"] - started, 4)
                                    if "first_reasoning_at" in state else None),
        "prompt_tokens": prompt_tokens,
        "completion_tokens": completion_tokens,
        "cached_prompt_tokens": cached,
        "reasoning_tokens": reasoning_tokens,
        "finish_reason": state["finish_reason"],
        "checker_pass": passed,
        "checker_note": note,
        "timings": state["timings"],
        "content_preview": content[:400],
    }
    if isinstance(completion_tokens, int) and wall > 0:
        result["tokens_per_second_stream"] = round(completion_tokens / wall, 4)
    return result


def percentile(values: list[float], pct: float) -> float | None:
    if not values:
        return None
    ordered = sorted(values)
    rank = math.ceil(pct / 100 * len(ordered)) - 1
    return ordered[max(0, min(rank, len(ordered) - 1))]


def summarise_level(level: int, results: list[dict], wall_seconds: float,
                    gpu_summary: dict) -> dict:
    ok = [r for r in results if "error" not in r]
    total_completion = sum(r.get("completion_tokens") or 0 for r in ok)
    latencies = [r["wall_seconds"] for r in ok]
    return {
        "concurrency": level,
        "wall_seconds": round(wall_seconds, 4),
        "request_count": len(results),
        "error_count": len(results) - len(ok),
        "checker_pass_count": sum(1 for r in ok if r.get("checker_pass")),
        "checker_pass_rate": (round(sum(1 for r in ok if r.get("checker_pass")) / len(ok), 4)
                              if ok else None),
        "total_completion_tokens_accepted": total_completion,
        "aggregate_tokens_per_second": round(total_completion / wall_seconds, 4) if wall_seconds > 0 else None,
        "mean_per_stream_tokens_per_second": (
            round(statistics.fmean([r["tokens_per_second_stream"] for r in ok
                                    if "tokens_per_second_stream" in r]), 4)
            if any("tokens_per_second_stream" in r for r in ok) else None),
        "p50_latency_seconds": percentile(latencies, 50),
        "p95_latency_seconds": percentile(latencies, 95),
        "ttft_seconds": [r.get("ttft_seconds") for r in ok],
        "gpu_sampling": gpu_summary,
        "requests": results,
    }


# --------------------------------------------------------------------------- compare

def compare_receipts(left: dict, right: dict) -> str:
    def by_level(receipt: dict) -> dict[int, dict]:
        return {row["concurrency"]: row for row in receipt.get("levels", [])}

    a, b = by_level(left), by_level(right)
    lines = [
        f"engine A: {left.get('engine_label')}  model={left.get('model')}",
        f"engine B: {right.get('engine_label')}  model={right.get('model')}",
        "",
        f"{'conc':>5} {'A agg tok/s':>12} {'B agg tok/s':>12} {'ratio B/A':>10} "
        f"{'A pass':>7} {'B pass':>7} {'A p95':>8} {'B p95':>8}",
    ]
    for level in sorted(set(a) & set(b)):
        ra, rb = a[level], b[level]
        ta, tb = ra.get("aggregate_tokens_per_second"), rb.get("aggregate_tokens_per_second")
        ratio = round(tb / ta, 4) if ta and tb else None
        lines.append(
            f"{level:>5} {str(ta):>12} {str(tb):>12} {str(ratio):>10} "
            f"{ra.get('checker_pass_count'):>7} {rb.get('checker_pass_count'):>7} "
            f"{ra.get('p95_latency_seconds'):>8} {rb.get('p95_latency_seconds'):>8}")
    return "\n".join(lines)


# --------------------------------------------------------------------------- main

def _guard_base_url(base_url: str, allow_remote: bool) -> None:
    parts = urlsplit(base_url)
    if parts.username or parts.password:
        raise SystemExit("refusing a base URL with embedded credentials")
    if parts.scheme not in ("http", "https"):
        raise SystemExit("base URL must be http(s)")
    host = (parts.hostname or "").casefold()
    loopback = host in ("127.0.0.1", "::1", "localhost") or host.startswith("127.")
    if not loopback and not allow_remote:
        raise SystemExit(
            f"refusing non-loopback host {host!r}; pass --allow-remote only for an approved checkpoint")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--base-url", default="http://127.0.0.1:8080")
    parser.add_argument("--model", default=None, help="model alias the server reports")
    parser.add_argument("--engine-label", default="custom",
                        choices=["strata", "basalt", "llama.cpp", "custom"])
    parser.add_argument("--fixtures", type=Path,
                        default=Path(__file__).with_name("fixtures.jsonl"))
    parser.add_argument("--concurrency", default="1,2,4,8",
                        help="comma list, e.g. 1,2,4,8")
    parser.add_argument("--timeout", type=float, default=600.0)
    parser.add_argument("--output", type=Path, default=None)
    parser.add_argument("--allow-remote", action="store_true")
    parser.add_argument("--strict", action="store_true",
                        help="exit 2 if any request errors or any checker fails")
    parser.add_argument("--dry-run", action="store_true")
    parser.add_argument("--compare", nargs=2, type=Path, metavar=("RECEIPT_A", "RECEIPT_B"),
                        help="print a side-by-side of two earlier receipts and exit")
    args = parser.parse_args(argv)

    if args.compare:
        left = json.loads(args.compare[0].read_text(encoding="utf-8"))
        right = json.loads(args.compare[1].read_text(encoding="utf-8"))
        print(compare_receipts(left, right))
        return 0

    _guard_base_url(args.base_url, args.allow_remote)
    fixtures = [expand_long_context(f) for f in load_fixtures(args.fixtures)]
    try:
        levels = sorted({int(part) for part in args.concurrency.split(",") if part.strip()})
    except ValueError:
        parser.error("--concurrency must be a comma list of positive integers")
    if not levels or min(levels) < 1:
        parser.error("--concurrency levels must be >= 1")

    if args.dry_run:
        print(json.dumps({
            "dry_run": True, "base_url": args.base_url, "model": args.model,
            "engine_label": args.engine_label, "levels": levels,
            "fixtures": [{"id": f["id"], "kind": f["kind"],
                          "estimated_prompt_chars": f.get("_estimated_prompt_chars")} for f in fixtures],
        }, indent=2))
        return 0
    if not args.model:
        parser.error("--model is required unless --dry-run or --compare is used")

    receipt: dict = {
        "schema_version": SCHEMA_VERSION,
        "generated_at": datetime.now(timezone.utc).isoformat(),
        "engine_label": args.engine_label,
        "model": args.model,
        "base_url": args.base_url,
        "sampling": {"temperature": "fixture (default 0.7)", "stream": True,
                     "include_usage": True},
        "environment": {"python": platform.python_version(), "platform": platform.platform(),
                        "machine": platform.machine()},
        "levels": [],
    }
    overall_wall_start = time.monotonic()
    for level in levels:
        tasks: list[dict] = []
        while len(tasks) < level:
            tasks.extend(fixtures)
        tasks = tasks[: max(level, len(fixtures))]
        batch_start = time.monotonic()
        with GpuSampler() as sampler:
            with concurrent.futures.ThreadPoolExecutor(max_workers=level) as pool:
                futures = [pool.submit(run_one_request, args.base_url, args.model, fixture, args.timeout)
                           for fixture in tasks]
                results = [future.result() for future in futures]
        wall = time.monotonic() - batch_start
        level_row = summarise_level(level, results, wall, sampler.summary())
        receipt["levels"].append(level_row)
        print(f"[{args.engine_label}] concurrency={level} wall={wall:.2f}s "
              f"agg_tok_s={level_row['aggregate_tokens_per_second']} "
              f"pass={level_row['checker_pass_count']}/{level_row['request_count']} "
              f"errors={level_row['error_count']}")

    receipt["total_wall_seconds"] = round(time.monotonic() - overall_wall_start, 4)
    if args.output:
        args.output.write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
        print(f"receipt written to {args.output}")
    else:
        print(json.dumps({k: v for k, v in receipt.items() if k != "levels"}, indent=2))

    if args.strict:
        for row in receipt["levels"]:
            if row["error_count"] or row["checker_pass_count"] != row["request_count"]:
                print("STRICT: checker failures or request errors present", file=sys.stderr)
                return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
