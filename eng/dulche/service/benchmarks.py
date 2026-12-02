"""Recorded diagnostics for an already loaded model, not general capability proof.

The scheduler observes admission facts before and after every request. Old runs
remain readable, but cannot acquire provenance that was never recorded.
"""

from copy import deepcopy
import hashlib
import json
import math
import statistics

from engine_profiles import EngineError
from state import Fault


CASES = (
    (
        "boundary",
        "Return a JSON list giving max(0,min(b,d)-max(a,c)) for intervals "
        "(0,2,2,4), (1,6,3,10), (5,5,2,8), in that order. Return only the JSON list.",
        [0, 3, 0],
    ),
    (
        "contract",
        'Given {"files":["b","a","b"]}, produce a JSON object with count equal to the number '
        "of distinct files and files equal to their sorted unique names. Return only JSON.",
        {"count": 2, "files": ["a", "b"]},
    ),
)
SCHEMA = "dulche-benchmark-v2"
OBSERVATION_SCHEMA = "dulche-benchmark-observation-v2"
SUITE = "dulche-structured-json-v1"
SCOPE = (
    "Short sequential JSON diagnostics on recorded runtime conditions. No warmup or "
    "exclusive hardware reservation is performed; backend caches and other host workloads "
    "are not controlled. These results do not establish sustained decode performance, "
    "general coding ability, tool reliability or a causal improvement from training."
)
_CASES = [
    {"id": name, "messages": [{"role": "user", "content": prompt}],
     "expected": deepcopy(expected), "validator": "strict-json-exact-v1"}
    for name, prompt, expected in CASES
]
_EXECUTION = {"request_concurrency": 1, "warmup_requests": 0,
              "case_order": "repeat-major", "cache_policy": "backend-default",
              "isolation": "shared-scheduler"}


def _canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"), allow_nan=False)


def _digest(value):
    return hashlib.sha256(_canonical(value).encode()).hexdigest()


def _same(left, right):
    # JSON equality must not confuse True with 1, or lose numeric types.
    try:
        return _canonical(left) == _canonical(right)
    except (TypeError, ValueError):
        return False


def _count(value, maximum=2**53 - 1):
    return type(value) is int and 0 <= value <= maximum


def _number(value, *, zero=False):
    try:
        return (type(value) in (int, float) and math.isfinite(value)
                and (value >= 0 if zero else value > 0))
    except OverflowError:
        return False


def _rate(count, seconds):
    if not _number(count, zero=True) or not _number(seconds):
        return None
    rate = count / seconds
    return rate if _number(rate, zero=True) else None


def _sha(value):
    return (isinstance(value, str) and len(value) == 64
            and all(c in "0123456789abcdef" for c in value))


def _text(value):
    return isinstance(value, str) and bool(value.strip())


def _generation(cap, seed):
    return {"stream": True, "stream_options": {"include_usage": True},
            "temperature": 0, "top_p": 1, "seed": seed, "max_tokens": cap}


def _files(row):
    declared = row.get("model_files")
    if isinstance(declared, list) and declared:
        # Retain incomplete entries instead of silently dropping a missing shard.
        return [{k: f.get(k) for k in ("path", "sha256")}
                if isinstance(f, dict) else {"path": None, "sha256": None}
                for f in declared]
    return [{"path": row.get("base_path") or row.get("path"),
             "sha256": row.get("base_sha256") or row.get("artifact_sha256")}]


def _observe(engines, mid, fallback=None):
    observer = getattr(engines, "benchmark_observation", None)
    if not callable(observer):
        observer = getattr(engines, "status", None)
    try:
        row = observer(mid) if callable(observer) else fallback
    except Fault:
        raise
    except (EngineError, OSError, ValueError, TypeError, KeyError) as exc:
        # Observer failures may concern private paths or runtime configuration.
        # They refuse this measurement without echoing those exception bodies.
        raise Fault(409, "The loaded benchmark runtime identity could not be verified; inspect its runtime provenance before retrying") from exc
    if not isinstance(row, dict) or row.get("state") != "loaded":
        raise Fault(409, "Benchmark requires an observed, already loaded model")
    management = getattr(engines, "inference_management", None)
    resolver = getattr(management, "resolve_binding", None)
    selected = resolver(mid) if callable(resolver) else None
    if selected is not None and not isinstance(selected, dict):
        raise Fault(409, "The selected adapter has no readable identity")
    adapters = []
    if row.get("fixed_adapter") or row.get("active_adapter"):
        adapters.append({"kind": "fixed", "id": row.get("active_adapter"),
                         "expected_id": row.get("fixed_adapter"),
                         "path": row.get("runtime_adapter_path") or row.get("adapter_path"),
                         "sha256": row.get("runtime_adapter_sha256") or row.get("adapter_sha256"),
                         "scale": 1})
    if selected:
        loaded = row.get("adapter_paths")
        adapters.append({"kind": "binding", "id": selected.get("binding_id"),
                         "path": selected.get("path"), "scale": selected.get("scale"),
                         "sha256": selected.get("artifact_sha256"),
                         "loaded": isinstance(loaded, list) and selected.get("path") in loaded})
    effective = row.get("benchmark_runtime")
    normalized = isinstance(effective, dict) and bool(effective)
    observed = {
        "runtime": {
            "engine": row.get("engine"), "gpu": row.get("gpu"),
            "physical_devices": row.get("physical_devices"), "context": row.get("context"),
            "settings": row.get("settings"), "capacity": row.get("capacity", row.get("slots")),
            "quantization": row.get("quantization"),
            "configuration_basis": "effective-runtime" if normalized else "source-sha256",
            "configuration": effective if normalized else {"source_sha256": row.get("source_sha256")},
            "executable_sha256": row.get("runtime_sha256"),
        },
        "identity": {
            "model": mid, "base_model": row.get("base_model") or row.get("base_model_id") or mid,
            "base_files": _files(row), "adapters": adapters,
            "launch": row.get("benchmark_launch", row.get("launch_identity")),
            "observer_issues": row.get("benchmark_provenance_issues", []),
            "selected_binding_id": (selected.get("binding_id") if selected else "") if callable(resolver) else None,
            "loaded_adapter_paths": row.get("adapter_paths", []),
            "source": {k: row.get(k) for k in ("source", "source_sha256", "launcher_sha256", "path", "adapter_path")},
        },
    }
    try:
        # Neither a cache nor a caller may mutate a saved observation by alias.
        return json.loads(_canonical(observed))
    except (TypeError, ValueError) as exc:
        raise Fault(409, "Benchmark runtime metadata is not finite JSON") from exc


def _provenance_issues(contract):
    runtime, ident, profile = (contract.get(k, {}) for k in ("runtime", "identity", "profile"))
    if not all(isinstance(item, dict) for item in (runtime, ident, profile)):
        return ["Missing runtime, identity or profile observation"]
    issues = []
    for field in ("engine", "gpu"):
        if not _text(runtime.get(field)):
            issues.append("Missing observed " + field)
    devices = runtime.get("physical_devices")
    if not isinstance(devices, list) or not devices or not all(_text(d) for d in devices):
        issues.append("Missing physical device identity")
    if not _count(runtime.get("context")) or runtime["context"] == 0:
        issues.append("Missing positive context allocation")
    if not isinstance(runtime.get("settings"), dict) or not runtime["settings"]:
        issues.append("Missing observed engine settings")
    if not _count(runtime.get("capacity")) or runtime["capacity"] == 0:
        issues.append("Missing observed engine capacity")
    if not _sha(runtime.get("executable_sha256")):
        issues.append("Missing executable content identity")
    config = runtime.get("configuration")
    if (not isinstance(config, dict) or not config
            or (runtime.get("configuration_basis") == "source-sha256" and not _sha(config.get("source_sha256")))):
        issues.append("Missing pinned runtime configuration")
    if not _text(profile.get("active")) or profile.get("selected") != profile.get("active"):
        issues.append("The selected profile is not the recorded active profile")
    files = ident.get("base_files")
    if (not _text(ident.get("base_model")) or not isinstance(files, list) or not files
            or any(not isinstance(f, dict) or not _text(f.get("path")) or not _sha(f.get("sha256")) for f in files)):
        issues.append("Exact content identities for every base artifact are unavailable")
    if not isinstance(ident.get("launch"), dict) or not ident["launch"]:
        issues.append("Missing runtime launch identity")
    observer_issues = ident.get("observer_issues")
    if not isinstance(observer_issues, list) or not all(_text(issue) for issue in observer_issues):
        issues.append("Invalid runtime provenance status")
    else:
        issues.extend(observer_issues)
    adapters = ident.get("adapters")
    if not isinstance(adapters, list):
        issues.append("Missing adapter inventory")
    else:
        for adapter in adapters:
            if (not isinstance(adapter, dict) or not _text(adapter.get("id"))
                    or not _text(adapter.get("path")) or not _sha(adapter.get("sha256"))
                    or type(adapter.get("scale")) not in (int, float)
                    or not -16 <= adapter["scale"] <= 16):
                issues.append("An adapter lacks an exact active content identity")
            elif (adapter.get("loaded") is False
                  or (adapter.get("expected_id") and adapter["id"] != adapter["expected_id"])):
                issues.append("The selected adapter is not active in the observed runtime")
    return list(dict.fromkeys(issues))


def _steps(contract):
    steps = []
    for _ in range(contract["repeats"]):
        for case in contract["cases"]:
            payload = {**deepcopy(contract["generation"]), "messages": deepcopy(case["messages"])}
            binding = contract["identity"].get("selected_binding_id")
            if binding is not None:
                payload["adapter_binding_id"] = binding
            steps.append({"type": "generate", "payload": payload})
    return steps


def _contract_errors(request):
    contract = request.get("benchmark_contract")
    if not isinstance(contract, dict) or contract.get("schema") != SCHEMA:
        return ["Missing or unsupported recorded benchmark contract"]
    errors = []
    try:
        if request.get("benchmark_contract_sha256") != _digest(contract):
            errors.append("Recorded benchmark contract digest does not match")
    except (TypeError, ValueError):
        return ["Recorded benchmark contract is not finite JSON"]
    if contract.get("suite") != SUITE or not _same(contract.get("cases"), _CASES):
        errors.append("Recorded cases do not match this versioned diagnostic suite")
    repeats = contract.get("repeats")
    options = contract.get("generation")
    if not _count(repeats, 10) or repeats == 0:
        errors.append("Invalid recorded repeat count")
    if not isinstance(options, dict):
        errors.append("Missing generation options")
    else:
        cap, seed = options.get("max_tokens"), options.get("seed")
        if (not _count(cap, 8192) or cap < 16 or not _count(seed, 2**31 - 1)
                or not _same(options, _generation(cap, seed))):
            errors.append("Invalid recorded generation options")
    if not _same(contract.get("execution"), _EXECUTION):
        errors.append("Unknown diagnostic execution protocol")
    if not all(isinstance(contract.get(k), dict) for k in ("identity", "runtime", "profile")):
        errors.append("Missing recorded runtime identity")
    if errors:
        return errors
    runtime, identity = contract["runtime"], contract["identity"]
    if request.get("model") != identity.get("model"):
        errors.append("Request model differs from the recorded model")
    for field in ("engine", "gpu", "context", "settings"):
        if not _same(request.get(field), runtime.get(field)):
            errors.append("Request " + field + " differs from the recorded runtime")
    if (request.get("profile") != contract["profile"].get("active")
            or not _same(request.get("max_tokens"), options["max_tokens"])):
        errors.append("Request profile or output limit differs from the contract")
    if not _same(request.get("steps"), _steps(contract)):
        errors.append("Admitted prompts, order, seed or options differ from the contract")
    return errors


def submit(ctx, body, key):
    if not isinstance(body, dict) or set(body) - {"model", "repeats", "max_tokens", "seed"}:
        raise Fault(400, "Benchmark accepts model, repeats, max_tokens and seed")
    mid = body.get("model")
    if not _text(mid) or len(mid) > 250:
        raise Fault(400, "Select an installed, loaded model")
    repeats, cap, seed = body.get("repeats", 1), body.get("max_tokens", 1024), body.get("seed", 4703)
    if (not _count(repeats, 10) or repeats == 0 or not _count(cap, 8192) or cap < 16
            or not _count(seed, 2**31 - 1)):
        raise Fault(400, "Repeats (1–10), output limit (16–8192) and seed (0–2147483647) must be integers")
    ctx.permit(mid)  # Explicitly refuses cold models; this endpoint never loads one.
    model = ctx.model(mid)
    selected = model.get("profile_id")
    active = model.get("active_profile_id", selected)
    if not _text(active) or selected != active:
        raise Fault(409, "Select the currently active model profile before benchmarking")
    observed = _observe(ctx.engines, mid, fallback=model)
    contract = {"schema": SCHEMA, "suite": SUITE, "cases": deepcopy(_CASES),
                "repeats": repeats, "generation": _generation(cap, seed),
                "execution": deepcopy(_EXECUTION), "profile": {"selected": selected, "active": active},
                **observed}
    request = {"kind": "benchmark", "model": mid, "objective": "Dulche structured JSON diagnostics",
               "profile": active, "max_tokens": cap,
               **{k: deepcopy(observed["runtime"][k]) for k in ("engine", "gpu", "context", "settings")},
               "benchmark_contract": contract, "benchmark_contract_sha256": _digest(contract),
               "steps": _steps(contract)}
    return ctx.jobs.create(request, key)


def validate_dispatch(engines, request):
    """Read-only before/after hook; changed admission facts must fail closed.

    Persist both returned receipts as benchmark_observation.before/.after on the
    completed step. Legacy requests return None and stay explicitly unverified.
    """
    if "benchmark_contract" not in request:
        return None
    errors = _contract_errors(request)
    if errors:
        raise Fault(409, "Invalid benchmark admission: " + "; ".join(errors))
    observed = _observe(engines, request["model"])
    contract = request["benchmark_contract"]
    for field in ("runtime", "identity"):
        if not _same(observed[field], contract[field]):
            raise Fault(409, "Benchmark " + field + " changed after admission; submit a new benchmark")
    return {"schema": OBSERVATION_SCHEMA, "contract_sha256": request["benchmark_contract_sha256"], **observed}


def _strict_json(text):
    def pairs(items):
        result = {}
        for key, value in items:
            if key in result:
                raise ValueError("Duplicate JSON object key")
            result[key] = value
        return result

    def invalid(value):
        raise ValueError("Nonfinite JSON number")
    return json.loads(text, object_pairs_hook=pairs, parse_constant=invalid)


def _phase(timings, prefix, maximum, elapsed, errors):
    count, milliseconds = timings.get(prefix + "_n"), timings.get(prefix + "_ms")
    if count is None and milliseconds is None:
        return None
    if not _count(count, maximum) or not _number(milliseconds, zero=True):
        errors.append("Invalid or incomplete server " + prefix + " timing")
        return None
    seconds = milliseconds / 1000
    if elapsed is not None and seconds > elapsed + 0.001:
        errors.append("Server " + prefix + " duration exceeds request duration")
        return None
    if seconds == 0 and count != 0:
        errors.append("Positive server " + prefix + " tokens have zero duration")
        return None
    rate = _rate(count, seconds)
    if seconds > 0 and rate is None:
        errors.append("Server " + prefix + " rate is not finite")
        return None
    return {"tokens": count, "seconds": seconds,
            "tokens_per_second": rate,
            "source": "timings." + prefix + "_n / timings." + prefix + "_ms"}


def _ticket(answer, case, cap, context):
    errors = []
    answer = answer if isinstance(answer, dict) else {}
    choices = answer.get("choices")
    choice = choices[0] if isinstance(choices, list) and len(choices) == 1 and isinstance(choices[0], dict) else {}
    message = choice.get("message") if isinstance(choice.get("message"), dict) else {}
    raw = message.get("content")
    correct = False
    if isinstance(raw, str) and choice.get("finish_reason") == "stop" and not message.get("tool_calls") and case:
        try:
            correct = _same(_strict_json(raw.strip()), case["expected"])
        except (ValueError, TypeError, RecursionError):
            pass
    usage = answer.get("usage") if isinstance(answer.get("usage"), dict) else {}
    tokens, prompt = usage.get("completion_tokens"), usage.get("prompt_tokens")
    if not _count(tokens, cap):
        tokens = None
        errors.append("Missing or invalid usage.completion_tokens")
    elif tokens == 0 and isinstance(raw, str) and raw.strip():
        tokens = None
        errors.append("Nonempty output has zero reported completion tokens")
    if "prompt_tokens" in usage and not _count(prompt, context):
        prompt = None
        errors.append("Invalid usage.prompt_tokens")
    if "total_tokens" in usage and (not _count(usage["total_tokens"])
            or (tokens is not None and prompt is not None and usage["total_tokens"] != tokens + prompt)):
        errors.append("Invalid or inconsistent usage.total_tokens")
    elapsed = answer.get("elapsed_s")
    if not _number(elapsed):
        elapsed = None
        errors.append("Missing or invalid request elapsed_s")
    first = answer.get("ttft_s")
    if first is not None and (not _number(first, zero=True) or elapsed is None or first > elapsed):
        first = None
        errors.append("Invalid time to first token")
    timings = answer.get("timings")
    if timings is None:
        timings = {}
    if not isinstance(timings, dict):
        errors.append("Invalid server timings")
        timings = {}
    prefill = _phase(timings, "prompt", context, elapsed, errors)
    decode = _phase(timings, "predicted", cap, elapsed, errors)
    if prefill and decode and elapsed is not None and prefill["seconds"] + decode["seconds"] > elapsed + 0.001:
        errors.append("Server prefill and decode durations exceed request duration")
        prefill = decode = None
    cache = timings.get("cache_n")
    if "cache_n" in timings and not _count(cache, context):
        cache = None
        errors.append("Invalid server cached-token count")
    try:
        timings = json.loads(_canonical(timings))
    except (ValueError, TypeError):
        errors.append("Nonfinite or invalid server timing metadata")
        timings = {}
    request_rate = _rate(tokens, elapsed)
    if tokens is not None and elapsed is not None and request_rate is None:
        errors.append("Request throughput is not finite")
    return {"task": case["id"] if case else "unknown", "correct": correct,
            "finish_reason": choice.get("finish_reason"), "accepted_output_tokens": tokens,
            "prompt_tokens": prompt, "elapsed_s": elapsed, "first_token_s": first,
            "request_output_tps": request_rate,
            "prefill": prefill, "decode": decode, "cached_prompt_tokens": cache,
            "server_timings": timings, "measurement_errors": errors}


def _summary(values):
    ordered = sorted(values)
    count = len(ordered)
    midpoint = count // 2
    # Averaging the two middle nonnegative floats by summing first can overflow
    # even though both observations and their median are finite.
    median = (ordered[midpoint] if count % 2 else
              ordered[midpoint - 1] / 2 + ordered[midpoint] / 2) if count else None
    return {"samples": len(values), "mean": statistics.mean(values) if values else None,
            "median": median,
            "min": min(values) if values else None, "max": max(values) if values else None}


def _phase_summary(rows, field):
    phases = [r[field] for r in rows if r[field] is not None]
    complete = bool(rows) and len(phases) == len(rows)
    total = sum(p["tokens"] for p in phases) if complete else None
    seconds = sum(p["seconds"] for p in phases) if complete else None
    seconds = seconds if _number(seconds, zero=True) else None
    return {"samples": len(phases), "complete": complete, "tokens": total, "seconds": seconds,
            "tokens_per_second": _rate(total, seconds),
            "basis": "sum of server-reported phase tokens / sum of server-reported phase seconds"}


def result(ctx, run):
    info = ctx.state.status(run, full=True)
    req = info["request"]
    if req.get("kind") != "benchmark":
        raise Fault(404, "Not a benchmark run")
    contract = req.get("benchmark_contract")
    legacy = contract is None
    errors = [] if legacy else _contract_errors(req)
    valid = not legacy and not errors
    cases = contract["cases"] if valid else _CASES
    steps = req.get("steps") if isinstance(req.get("steps"), list) else []
    answers = info.get("completed_steps") if isinstance(info.get("completed_steps"), list) else []
    cap = req.get("max_tokens")
    cap = cap if _count(cap, 8192) and cap >= 16 else 8192
    context = req.get("context")
    context = context if _count(context) and context > 0 else 2**53 - 1
    rows = []
    for index, answer in enumerate(answers):
        case = cases[index % len(cases)] if cases and index < len(steps) else None
        if legacy and case:
            step = steps[index] if isinstance(steps[index], dict) else {}
            payload = step.get("payload") if isinstance(step.get("payload"), dict) else {}
            if not _same(payload.get("messages"), case["messages"]):
                case = None
        if errors:
            case = None
        rows.append({"repeat": index // len(cases) + 1, **_ticket(answer, case, cap, context)})
    done = info.get("state") == "completed"
    complete = bool(steps) and len(rows) == len(steps)
    passed = sum(r["correct"] for r in rows)
    quality = done and complete and passed == len(steps)
    counted = bool(rows) and all(r["accepted_output_tokens"] is not None for r in rows)
    tokens = sum(r["accepted_output_tokens"] for r in rows) if counted else None
    created, updated = info.get("created"), info.get("updated")
    wall = updated - created if _number(created, zero=True) and _number(updated, zero=True) else None
    wall = wall if _number(wall) else None
    elapsed = [r["elapsed_s"] for r in rows if r["elapsed_s"] is not None]
    request_seconds = sum(elapsed) if rows and len(elapsed) == len(rows) else None
    measurement_errors = ["ticket %d: %s" % (i + 1, error)
                          for i, row in enumerate(rows) for error in row["measurement_errors"]]
    if wall is None:
        measurement_errors.append("Missing or nonpositive run wall duration")
    if request_seconds is not None and not _number(request_seconds):
        request_seconds = None
        measurement_errors.append("Sum of request durations is not finite")
    if request_seconds is not None and wall is not None and request_seconds > wall + max(0.000001, wall * 0.000001):
        measurement_errors.append("Sequential request durations exceed run wall duration")
    wall_tps = _rate(tokens, wall) if done and complete and counted else None
    request_tps = _rate(tokens, request_seconds) if done and complete and counted else None
    tasks_per_hour = _rate(3600 * passed, wall) if done and complete else None
    if done and complete and counted and (wall_tps is None or request_tps is None):
        measurement_errors.append("Run throughput is unavailable or not finite")
    issues = (["Legacy run: no versioned case/validator contract or source/dispatch identities were recorded"]
              if legacy else list(errors))
    verified = False
    if valid:
        issues.extend(_provenance_issues(contract))
        expected = {"schema": OBSERVATION_SCHEMA, "contract_sha256": req["benchmark_contract_sha256"],
                    "runtime": contract["runtime"], "identity": contract["identity"]}
        verified = complete and all(isinstance(answer, dict)
            and _same(answer.get("benchmark_observation"), {"before": expected, "after": expected}) for answer in answers)
        if not verified:
            issues.append("Matching before-and-after runtime observations are unavailable for every ticket")
    provenance = {"schema": contract.get("schema") if isinstance(contract, dict) else "legacy-v1",
                  "contract_valid": valid, "dispatch_verified": verified,
                  "complete": valid and verified and not issues, "issues": list(dict.fromkeys(issues))}
    metrics = {"wall_output_tps": wall_tps, "request_output_tps": request_tps,
               "output_tokens": tokens, "run_wall_s": wall, "request_total_s": request_seconds,
               "request_latency_s": _summary(elapsed),
               "first_token_s": _summary([r["first_token_s"] for r in rows if r["first_token_s"] is not None]),
               "prefill": _phase_summary(rows, "prefill"), "decode": _phase_summary(rows, "decode"),
               "wall_basis": "run created to final update, including queue and service overhead",
               "request_basis": "sum of completed monotonic request durations, including prefill and streaming; excludes failed attempts and queue time",
               "token_count_basis": "usage.completion_tokens reported by the backend; may include reasoning tokens",
               "verified_tasks_basis": "successful diagnostic tasks / run wall seconds * 3600; extrapolation only",
               "first_token_basis": "first emitted content, reasoning or tool delta; not a prefill timer"}
    measured = done and complete and counted and request_seconds is not None and not measurement_errors
    return {"id": run, "model": req.get("model"), "state": info.get("state"),
            **{k: req.get(k) for k in ("profile", "engine", "gpu", "context", "settings", "max_tokens")},
            "started_epoch": created if _number(created, zero=True) else None,
            "issued": len(steps), "completed": len(rows), "passed": passed,
            "wall_s": wall, "accepted_output_tps": wall_tps,
            "verified_tasks_per_hour": tasks_per_hour,
            "tickets": rows, "quality_gate_passed": quality,
            "measurement_valid": bool(measured), "measurement_errors": measurement_errors,
            "microbenchmark_speed_gate_passed": bool(quality and measured and wall_tps is not None and wall_tps >= 20),
            "provenance": provenance, "benchmark_contract": deepcopy(contract), "metrics": metrics, "scope": SCOPE}


def _delta(before, after):
    if not _number(before, zero=True) or not _number(after, zero=True):
        return None
    ratio = _rate(after, before)
    percent = 100 * (ratio - 1) if ratio is not None else None
    return {"baseline": before, "candidate": after, "difference": after - before,
            "ratio": ratio, "percent_change": percent if percent is not None and math.isfinite(percent) else None}


def compare(ctx, baseline_run_id, candidate_run_id):
    """Compare recorded conditions; never start, load or reconfigure a model."""
    if (not _text(baseline_run_id) or not _text(candidate_run_id)
            or baseline_run_id == candidate_run_id):
        raise Fault(400, "Select two distinct benchmark run IDs")
    baseline, candidate = result(ctx, baseline_run_id), result(ctx, candidate_run_id)
    reasons = []
    for name, run in (("baseline", baseline), ("candidate", candidate)):
        for field in ("quality_gate_passed", "measurement_valid"):
            if run[field] is not True:
                reasons.append({"field": name + "." + field, "reason": "Complete successful quality checks and valid measurements are required"})
        if not run["provenance"]["complete"]:
            reasons.append({"field": name + ".provenance", "reason": "; ".join(run["provenance"]["issues"])})
    left, right = baseline["benchmark_contract"], candidate["benchmark_contract"]
    if baseline["provenance"]["contract_valid"] and candidate["provenance"]["contract_valid"]:
        def equal(field, before, after):
            if not _same(before, after):
                reasons.append({"field": field, "reason": "Recorded values differ"})
        for field in ("suite", "cases", "repeats", "generation", "execution", "profile"):
            equal(field, left[field], right[field])
        for field in sorted(set(left["runtime"]) | set(right["runtime"])):
            equal("runtime." + field, left["runtime"].get(field), right["runtime"].get(field))
        # Registration/display aliases may differ for the same bytes. Preserve
        # each label, but require exact complete base content identities below.
        def hashes(value):
            files = value["identity"].get("base_files")
            return [f.get("sha256") if isinstance(f, dict) else None for f in files] if isinstance(files, list) else None
        equal("identity.base_files", hashes(left), hashes(right))
        for index, (a, b) in enumerate(zip(baseline["tickets"], candidate["tickets"])):
            for field in ("prompt_tokens", "cached_prompt_tokens"):
                equal("tickets.%d.%s" % (index, field), a[field], b[field])
            if a["prefill"] is not None and b["prefill"] is not None:
                equal("tickets.%d.prefill_tokens" % index, a["prefill"]["tokens"], b["prefill"]["tokens"])
    deltas = {}
    if not reasons:
        for field in ("wall_output_tps", "request_output_tps", "run_wall_s", "request_total_s", "output_tokens"):
            deltas[field] = _delta(baseline["metrics"][field], candidate["metrics"][field])
        for field in ("prefill", "decode"):
            deltas[field + "_tps"] = _delta(baseline["metrics"][field]["tokens_per_second"],
                                             candidate["metrics"][field]["tokens_per_second"])
        for field in ("request_latency_s", "first_token_s"):
            # A partial TTFT population is not compared with a complete one.
            a, b = baseline["metrics"][field], candidate["metrics"][field]
            deltas[field + "_mean"] = _delta(a["mean"], b["mean"]) if a["samples"] == b["samples"] == baseline["issued"] else None
        deltas["verified_tasks_per_hour"] = _delta(baseline["verified_tasks_per_hour"], candidate["verified_tasks_per_hour"])
    def brief(run):
        contract = run["benchmark_contract"]
        return {k: run[k] for k in ("id", "model", "profile", "state", "issued", "passed", "quality_gate_passed", "measurement_valid", "provenance", "metrics")} | {
            "identity": contract.get("identity") if isinstance(contract, dict) else None}
    return {"comparable": not reasons, "reasons": reasons, "baseline": brief(baseline),
            "candidate": brief(candidate), "deltas": deltas,
            "adapter_configuration_changed": (not _same(left["identity"].get("adapters"), right["identity"].get("adapters")))
                if isinstance(left, dict) and isinstance(left.get("identity"), dict) and isinstance(right, dict) and isinstance(right.get("identity"), dict) else None,
            "scope": SCOPE}


def listing(ctx):
    with ctx.lock:
        ids = [r[0] for r in ctx.state.db.execute(
            "SELECT id FROM runs WHERE json_extract(request,'$.kind')='benchmark' ORDER BY created DESC LIMIT 100")]
    return [result(ctx, run) for run in ids]
