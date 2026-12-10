#!/usr/bin/env python3
"""Owner follow-up optimisation driver (2026-12-09): measured Basalt throughput
on the RTX 5080 under a hard 65,536-token-per-worker context floor.

Every configuration started here goes through qualification_harness.ServerOwner,
which re-verifies the exact GPU/PORT and refuses max-context < 65536. This
driver adds, per configuration, in its own evidence subdirectory:

  screen      warmup + repeated greedy short-decode prompts; pooled decode-only
              rate (sum accepted completion tokens / sum server predicted_ms)
              is reported separately from wall-clock rates (prefill included).
  task        corrected fixtures (../basalt-benchmark/fixtures-optimisation.jsonl)
              run sequentially: checker pass/fail, prompt/completion tokens.
  concurrency exactly N distinct greedy requests submitted at once (client
              threads = N), repeated; aggregate = completion / batch wall.
  nearfloor   N simultaneous long-context requests whose actual prompt is
              sized to ~60,000 tokens (prompt + output must stay <= 65536 per
              worker); records admission, queueing behaviour and prefills.
  greedy      identical greedy prompt repeated 3x in one load (repeatability
              control at this config; no equivalence claim across configs).
  qual        harness tools/cancel/lifecycle phases on this load.

Server-log lines (placed/kv/slots/done hit+acc+pcie) and /props + /v1/status
are captured per load so the per-worker guarantee is computed from the
donor's own reported ceiling/slots, never assumed. Donor-only scope: a
passing run here is not Dulche integration and activates nothing.

Usage:
  python3 optimisation_driver.py --configs baseline-norepro,ple-ram \
      --tests screen --evidence-root <state>/evidence-opt-20261209
"""
from __future__ import annotations

import argparse
import concurrent.futures
import json
import re
import statistics
import sys
import threading
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(HERE.parent / "basalt-benchmark"))

import qualification_harness as harness  # noqa: E402
import basalt_benchmark as bench  # noqa: E402

STATE = Path.home() / ".local/state/9to1-basalt-qualification-20261209"
FLOOR = harness.MIN_PER_WORKER_CONTEXT
# The source-built binary (SHA256 79f7d7d5..., identical copy in
# artifacts/source-build/bin) serves only from the donor tree, whose serve/
# Python package sits beside bin/. The artifacts/ copy alone fails with
# "No module named serve" (recorded in evidence-opt baseline-*-failed-srcbin).
DONOR_BIN = (HERE.parents[2] / "9to1 Models/Dulche Alpha/InferenceEngines/"
             "NativeBasalt/Source/basalt/bin/basalt")

# name -> ServerOwner.start kwargs beyond the defaults. Precision (kv int8)
# and the exact pack are held constant by the harness for every arm.
CONFIGS: dict[str, dict] = {
    "baseline-repro": {"reproducible": True},
    "baseline-norepro": {"reproducible": False},
    "ple-ram": {"reproducible": False, "extra_model": {"ple-io": "ram"}},
    "mtp": {"reproducible": False, "extra_model": {"drafter": "mtp"}},
    "spec0": {"reproducible": False, "spec_off": True},
    "pool-pcores": {"reproducible": False, "extra_model": {"pool-affinity": "p-cores"}},
    "pool-affinity-all": {"reproducible": False, "extra_model": {"pool-affinity": "all"}},
    "adapt0": {"reproducible": False, "extra_model": {"adapt-every": 0}},
    "tierfrozen": {"reproducible": False, "extra_model": {"diag-tier-frozen": True}},
    "prefill-cpu0": {"reproducible": False, "extra_model": {"prefill-cpu-share": 0.0}},
    "kvpool-off-8": {"reproducible": False, "kv_pool": False},
    "maxrun2": {"reproducible": False, "max_running": 2},
    "maxrun4": {"reproducible": False, "max_running": 4},
    "run2-norepro-ple": {"reproducible": False, "max_running": 2,
                         "extra_model": {"ple-io": "ram"}},
    "spec6": {"reproducible": False, "spec": 6},
    "spec12": {"reproducible": False, "spec": 12},
    "adapt384": {"reproducible": False, "extra_model": {"adapt-swaps": 384}},
    "adapt-decay07": {"reproducible": False, "extra_model": {"adapt-decay": 0.7}},
    "poolworkers31": {"reproducible": False, "extra_model": {"pool-workers": 31}},
    "ple-inflight1024": {"reproducible": False, "extra_model": {"ple-inflight": 1024}},
    # Hypothesis arm: a larger max-context reserves a bigger elastic KV pool
    # (748544-token ceiling at 262144 in the prior run) and so leaves less
    # VRAM for the expert cache. The floor is still met (ceiling >= 8*65536)
    # but simultaneous 262144-per-worker is NOT claimed on this arm.
    "ctx262144": {"reproducible": False, "max_context": 262144},
    "ctx131072": {"reproducible": False, "max_context": 131072},
}

SCREEN_PROMPTS = [
    {"id": "screen-median3", "kind": "coding", "max_tokens": 512, "temperature": 0.0,
     "messages": [{"role": "user", "content":
                   "Write a Python function median3(a, b, c) that returns the median of "
                   "three numbers without sorting the whole list. Reply with a single "
                   "python code block and nothing else."}],
     "check": {"type": "python_compiles"}},
    {"id": "screen-csv", "kind": "coding", "max_tokens": 768, "temperature": 0.0,
     "messages": [{"role": "user", "content":
                   "Write Python code that reads a CSV file with a header row and returns "
                   "a list of dicts, using the csv module and handling a missing file with "
                   "a clear error message. Reply with a single python code block."}],
     "check": {"type": "python_compiles"}},
    {"id": "screen-debounce", "kind": "coding", "max_tokens": 512, "temperature": 0.0,
     "messages": [{"role": "user", "content":
                   "Write a JavaScript debounce(fn, waitMs) function that cancels any "
                   "pending call with clearTimeout. Reply with a single javascript code block."}],
     "check": {"type": "contains_all", "values": ["debounce", "clearTimeout"]}},
    {"id": "screen-prose", "kind": "prose", "max_tokens": 1024, "temperature": 0.0,
     "messages": [{"role": "user", "content":
                   "Write a detailed explanation of how Raft log replication works, with "
                   "headings for election, log matching and commit. About 700 words."}],
     "check": {"type": "contains", "value": "Raft"}},
]


class CpuSampler:
    def __init__(self) -> None:
        self._stop = threading.Event()
        self._thread = None
        self.samples: list[float] = []

    @staticmethod
    def _totals():
        for line in Path("/proc/stat").read_text().splitlines():
            if line.startswith("cpu "):
                vals = [int(x) for x in line.split()[1:]]
                return sum(vals), sum(vals) - vals[3] - vals[4]
        return 0, 0

    def _run(self) -> None:
        prev = self._totals()
        while not self._stop.wait(2.0):
            cur = self._totals()
            dt, di = cur[0] - prev[0], cur[1] - prev[1]
            if dt > 0:
                self.samples.append(round(100.0 * di / dt, 1))
            prev = cur

    def __enter__(self):
        self._thread = threading.Thread(target=self._run, daemon=True)
        self._thread.start()
        return self

    def __exit__(self, *exc):
        self._stop.set()
        if self._thread:
            self._thread.join(timeout=5)

    def summary(self):
        if not self.samples:
            return {"samples": 0}
        return {"samples": len(self.samples), "mean_pct": round(statistics.fmean(self.samples), 1),
                "max_pct": max(self.samples)}


def http_get(path, timeout=30.0):
    try:
        return harness.http_json("GET", path, timeout=timeout)
    except Exception as exc:  # recorded, not fatal
        return {"_error": f"{type(exc).__name__}: {exc}"}


def parse_server_log(path: Path) -> dict:
    out = {"kv_lines": [], "slots_lines": [], "placed": [], "auto_ram": [], "warnings": []}
    done = []
    if not path.exists():
        return out
    for line in path.read_text(encoding="utf-8", errors="replace").splitlines():
        if "[server] kv" in line or "elastic" in line and "kv" in line:
            out["kv_lines"].append(line.strip()[:300])
        elif "[server] slots" in line:
            out["slots_lines"].append(line.strip()[:300])
        elif "placed" in line or "loaded" in line and "cuda0" in line:
            out["placed"].append(line.strip()[:300])
        elif "[server] auto" in line or "[server] ram" in line:
            out["auto_ram"].append(line.strip()[:300])
        if "warning" in line.lower():
            out["warnings"].append(line.strip()[:300])
        m = re.search(r"hit=([\d.]+)%.*pcie=([\d.]+)%", line)
        a = re.search(r"acc=(\d+)%", line)
        if "done" in line and m:
            done.append({"hit_pct": float(m.group(1)), "pcie_pct": float(m.group(2)),
                         "acc_pct": int(a.group(1)) if a else None})
    if done:
        out["done_count"] = len(done)
        out["hit_pct_mean"] = round(statistics.fmean(d["hit_pct"] for d in done), 1)
        out["hit_pct_min"] = min(d["hit_pct"] for d in done)
        out["pcie_pct_max"] = max(d["pcie_pct"] for d in done)
        accs = [d["acc_pct"] for d in done if d["acc_pct"] is not None]
        out["draft_acc_pct_mean"] = round(statistics.fmean(accs), 1) if accs else None
    return out


def guarantee_analysis(log_summary: dict, props: dict, status: dict,
                       kv_pool: bool, max_context: int, max_running: int) -> dict:
    """Per-worker guarantee from donor-reported numbers only."""
    ceiling = None
    kv_gib = None
    ctx_status = (status or {}).get("context") if isinstance(status, dict) else None
    if isinstance(ctx_status, dict):
        ceiling = ctx_status.get("elastic_kv_ceiling") or ctx_status.get("ceiling")
    for line in log_summary.get("kv_lines", []):
        m = re.search(r"ceiling=(\d+)", line)
        if m:
            ceiling = int(m.group(1))
        m = re.search(r"([\d.]+)/([\d.]+)GiB", line)
        if m:
            kv_gib = float(m.group(2))
    slots_granted = None
    for line in log_summary.get("slots_lines", []):
        m = re.search(r"slots (\d+)", line)
        if m:
            slots_granted = int(m.group(1))
    if slots_granted is None:
        slots_granted = props.get("total_slots") if isinstance(props, dict) else None
    kv_bytes_per_token = None
    if ceiling and kv_gib:
        kv_bytes_per_token = round(kv_gib * 1024 ** 3 / ceiling)
    if kv_pool:
        admitted_at_floor = (min(slots_granted, ceiling // FLOOR)
                             if (slots_granted and ceiling) else None)
        basis = ("elastic pool: per-worker floor guaranteed only up to "
                 "min(slots granted, ceiling//65536); past that the donor queues "
                 "or swap-preempts, it does not shrink a worker's window")
    else:
        admitted_at_floor = slots_granted  # each slot fixed at max-context
        basis = ("kv-pool off: each granted slot holds its own KV for the whole "
                 "max-context fixed at start")
    return {
        "max_context_per_worker": max_context,
        "floor_tokens_per_worker": FLOOR,
        "meets_floor_per_worker": max_context >= FLOOR,
        "elastic_kv_ceiling_tokens": ceiling,
        "kv_pool_gib_at_ceiling": kv_gib,
        "kv_bytes_per_token_estimate": kv_bytes_per_token,
        "slots_granted": slots_granted,
        "workers_admissible_at_floor": admitted_at_floor,
        "basis": basis,
        "kv_lines": log_summary.get("kv_lines", []),
        "slots_lines": log_summary.get("slots_lines", []),
    }


def summ_results(results: list[dict], wall: float) -> dict:
    ok = [r for r in results if "error" not in r and r.get("completion_tokens")]
    total = sum(r["completion_tokens"] for r in ok)
    pred_ms = sum((r.get("timings") or {}).get("predicted_ms") or 0 for r in ok)
    prompt_ms = sum((r.get("timings") or {}).get("prompt_ms") or 0 for r in ok)
    per_stream = [r["tokens_per_second_stream"] for r in ok if "tokens_per_second_stream" in r]
    return {
        "wall_seconds": round(wall, 3),
        "request_count": len(results),
        "error_count": len(results) - len(ok),
        "checker_pass_count": sum(1 for r in ok if r.get("checker_pass")),
        "total_completion_tokens_accepted": total,
        "aggregate_wall_tokens_per_second": round(total / wall, 1) if wall > 0 else None,
        "pooled_decode_tokens_per_second": (round(total / (pred_ms / 1000.0), 1)
                                            if pred_ms > 0 else None),
        "mean_per_stream_wall_tokens_per_second": (round(statistics.fmean(per_stream), 1)
                                                   if per_stream else None),
        "prompt_ms_sum": round(prompt_ms, 1),
        "predicted_ms_sum": round(pred_ms, 1),
        "requests": results,
    }


def run_batch(fixtures: list[dict], workers: int, timeout: float,
              base_url: str, model: str) -> dict:
    started = time.monotonic()
    with concurrent.futures.ThreadPoolExecutor(max_workers=max(1, workers)) as pool:
        futures = [pool.submit(bench.run_one_request, base_url, model, f, timeout)
                   for f in fixtures]
        results = [fut.result() for fut in futures]
    wall = time.monotonic() - started
    return summ_results(results, wall)


def decode_screen(timeout: float, repeats: int = 2) -> dict:
    # Warmup (discarded): first request after load pays expert-cache/adaptive
    # settling that must not be attributed to the configuration.
    harness.chat_stream([{"role": "user", "content":
                          "Reply with exactly: QUAL-SMOKE-OK. Nothing else."}],
                        "Qwen4-35B-A3B", temperature=0.0, max_tokens=64)
    rounds = []
    for rep in range(repeats):
        rounds.append(run_batch(SCREEN_PROMPTS, 1, timeout, harness.BASE_URL, "Qwen4-35B-A3B"))
    pooled_tok = sum(r["total_completion_tokens_accepted"] for r in rounds)
    pooled_pred = sum(r["predicted_ms_sum"] for r in rounds) / 1000.0
    pooled_wall_tok = rounds[0]["total_completion_tokens_accepted"]
    per_prompt = {}
    for idx, fx in enumerate(SCREEN_PROMPTS):
        rates = []
        for r in rounds:
            req = r["requests"][idx]
            t = req.get("timings") or {}
            if t.get("predicted_per_second"):
                rates.append(t["predicted_per_second"])
        if rates:
            per_prompt[fx["id"]] = {"predicted_per_second_each": rates,
                                    "median": round(statistics.median(rates), 1)}
    return {
        "rounds": rounds,
        "pooled_decode_tokens_per_second": (round(pooled_tok / pooled_pred, 1)
                                            if pooled_pred > 0 else None),
        "pooled_wall_tokens_per_second_first_round": (
            round(pooled_wall_tok / rounds[0]["wall_seconds"], 1) if rounds else None),
        "per_prompt_median_predicted_per_second": per_prompt,
    }


def concurrency_test(n: int, timeout: float, repeats: int = 2) -> dict:
    fixtures = []
    for i in range(n):
        fixtures.append({
            "id": f"conc-{i}", "kind": "coding", "max_tokens": 512, "temperature": 0.0,
            "messages": [{"role": "user", "content":
                          f"Write Python code implementing a small retry helper with "
                          f"exponential backoff, variant number {700 + i}. Include the "
                          f"comment '# variant-{700 + i}' and reply with one python code block."}],
            "check": {"type": "contains", "value": f"variant-{700 + i}"}})
    rounds = []
    for _ in range(repeats):
        rounds.append(run_batch(fixtures, n, timeout, harness.BASE_URL, "Qwen4-35B-A3B"))
    agg = [r["aggregate_wall_tokens_per_second"] for r in rounds]
    return {"concurrency": n, "rounds": rounds,
            "aggregate_wall_tokens_per_second_median": (round(statistics.median(agg), 1) if agg else None)}


def queued_test(total_tasks: int, client_workers: int, timeout: float) -> dict:
    """Throughput-aware queueing probe: same N tasks, capped client parallelism."""
    fixtures = []
    for i in range(total_tasks):
        fixtures.append({
            "id": f"queued-{i}", "kind": "coding", "max_tokens": 512, "temperature": 0.0,
            "messages": [{"role": "user", "content":
                          f"Write Python code implementing a small retry helper with "
                          f"exponential backoff, variant number {700 + i}. Include the "
                          f"comment '# variant-{700 + i}' and reply with one python code block."}],
            "check": {"type": "contains", "value": f"variant-{700 + i}"}})
    return {"tasks": total_tasks, "client_workers": client_workers,
            "batch": run_batch(fixtures, client_workers, timeout, harness.BASE_URL, "Qwen4-35B-A3B")}


def nearfloor_prompt(seed: int, code: int, target_tokens: int = 60000) -> str:
    # Measured on this driver's filler shape (server-log rejection receipts,
    # evidence-opt baseline-norepro first full run): 142,800 chars tokenised
    # to 65,956-65,960 tokens = 2.165 chars/token. The benchmark-fixture
    # filler measures 2.38-2.47; do not reuse that factor here.
    chars_per_token = 2.165
    target_chars = int(target_tokens * chars_per_token)
    lines = [f"Agent session log excerpt, worker seed {seed}. Distinct filler follows.\n"]
    size = len(lines[0])
    idx = 0
    while size < target_chars:
        line = (f"[{idx:06d}] seed={seed} build=nightly-{idx % 97} module=worker-{idx % 13} "
                f"event=heartbeat ok latency_ms={(idx * 37 + seed) % 900 + 3} job=opt{seed}-{idx}\n")
        lines.append(line)
        size += len(line)
        idx += 1
    lines.append(f"\nIMPORTANT NOTE: the recovery code for project worker{seed} is {code}\n")
    lines.append(f"\nQuestion: What is the recovery code for project worker{seed}? "
                 "Reply with the code only.")
    return "".join(lines)


def nearfloor_test(n: int, timeout: float, target_tokens: int = 60000) -> dict:
    fixtures = []
    for i in range(n):
        code = 9100 + i
        fixtures.append({
            "id": f"nearfloor-{i}", "kind": "long_context", "max_tokens": 512,
            "temperature": 0.0,
            "messages": [{"role": "user", "content": nearfloor_prompt(100 + i, code, target_tokens)}],
            "check": {"type": "contains", "value": str(code)}})
    batch = run_batch(fixtures, n, timeout, harness.BASE_URL, "Qwen4-35B-A3B")
    for r in batch["requests"]:
        pt, ct = r.get("prompt_tokens"), r.get("completion_tokens")
        r["prompt_plus_completion"] = (pt + ct) if (pt and ct) else None
        r["within_65536_window"] = ((pt + ct) <= FLOOR) if (pt and ct) else None
    return {"concurrency": n, "batch": batch}


def task_test(timeout: float) -> dict:
    fixtures = bench.load_fixtures(HERE.parent / "basalt-benchmark" / "fixtures-optimisation.jsonl")
    return run_batch(fixtures, 1, timeout, harness.BASE_URL, "Qwen4-35B-A3B")


def greedy_test() -> dict:
    msgs = [{"role": "user", "content": harness.GREEDY_PROMPT}]
    runs = [harness.chat_stream(msgs, "Qwen4-35B-A3B", temperature=0.0, max_tokens=512)
            for _ in range(3)]
    identical = len({r["content"] for r in runs}) == 1
    return {"runs": runs, "three_identical": identical,
            "draft_n_each": [(r.get("timings") or {}).get("draft_n") for r in runs]}


def run_config(name: str, cfg: dict, tests: list[str], root: Path,
               defaults: dict, timeout: float, nearfloor_target: int = 60000) -> dict:
    sub = root / name
    sub.mkdir(parents=True, exist_ok=True)
    receipt: dict = {"config_name": name, "start_kwargs": cfg,
                     "server_bin": str(defaults.get("server_bin")),
                     "started_at": harness.now_iso(), "tests": {}}
    if not Path(str(defaults.get("pack"))).is_file():
        receipt["error"] = f"pack missing: {defaults.get('pack')}"
        (sub / "receipt-optimisation.json").write_text(
            json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
        return receipt
    # Harness-owned args namespace (pack/bin/cuda/alias only).
    args = type("A", (), defaults)()
    owner = harness.ServerOwner(args, sub)
    start_kw = {"max_context": FLOOR, "max_running": 8}
    start_kw.update({k: v for k, v in cfg.items() if k != "max_context"})
    if "max_context" in cfg:
        start_kw["max_context"] = cfg["max_context"]
    try:
        with harness.Telemetry(sub / "telemetry.jsonl"), CpuSampler() as cpu:
            start = owner.start(**start_kw)
            receipt["health"] = start.get("health")
            receipt["preflight"] = start.get("preflight")
            props = http_get("/props")
            status = http_get("/v1/status")
            receipt["props_summary"] = {
                k: props.get(k) for k in ("total_slots", "model_alias", "model_path",
                                          "default_generation_settings", "is_sleeping")
            } if isinstance(props, dict) else props
            receipt["status_summary"] = status if isinstance(status, dict) else {"raw": str(status)[:500]}
            probe = harness.chat_stream(
                [{"role": "user", "content": "Reply with exactly: QUAL-SMOKE-OK. Nothing else."}],
                "Qwen4-35B-A3B", temperature=0.0, max_tokens=64)
            receipt["probe"] = probe
            if probe.get("error") or probe.get("completion_tokens") is None:
                raise RuntimeError(
                    f"probe chat request failed after load ({probe.get('error')}); "
                    "check server.log (frontend deps?)")
            if "screen" in tests:
                receipt["tests"]["screen"] = decode_screen(timeout)
            if "task" in tests:
                receipt["tests"]["task"] = task_test(timeout)
            if "concurrency" in tests:
                receipt["tests"]["concurrency"] = [
                    concurrency_test(n, timeout) for n in (1, 2, 4, 8)]
            if "queued2" in tests:
                receipt["tests"]["queued2_of8"] = queued_test(8, 2, timeout)
            if "nearfloor" in tests:
                receipt["tests"]["nearfloor"] = [
                    nearfloor_test(n, timeout, nearfloor_target) for n in (1, 2, 4, 8)]
            if "greedy" in tests:
                receipt["tests"]["greedy"] = greedy_test()
            if "qual" in tests:
                receipt["tests"]["qual"] = {
                    "tools": harness.phase_tools("Qwen4-35B-A3B"),
                    "cancel": harness.phase_cancel("Qwen4-35B-A3B"),
                    "lifecycle": harness.phase_lifecycle(owner, "Qwen4-35B-A3B"),
                }
            receipt["cpu"] = cpu.summary()
    except Exception as exc:  # a refused config is data, not a driver crash
        receipt["error"] = f"{type(exc).__name__}: {exc}"
    finally:
        try:
            receipt["shutdown"] = owner.stop()
        except Exception as exc:
            receipt["shutdown_error"] = f"{type(exc).__name__}: {exc}"
    log_summary = parse_server_log(sub / "server.log")
    receipt["server_log_summary"] = log_summary
    try:
        receipt["guarantee"] = guarantee_analysis(
            log_summary, receipt.get("props_summary") or {},
            receipt.get("status_summary") or {},
            start_kw.get("kv_pool", True), start_kw.get("max_context", FLOOR),
            start_kw.get("max_running", 8))
    except Exception as exc:
        receipt["guarantee_error"] = f"{type(exc).__name__}: {exc}"
    receipt["finished_at"] = harness.now_iso()
    (sub / "receipt-optimisation.json").write_text(
        json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
    scr = (receipt.get("tests", {}).get("screen") or {})
    print(f"[{name}] done pooled_decode={scr.get('pooled_decode_tokens_per_second')} "
          f"wall1={scr.get('pooled_wall_tokens_per_second_first_round')} "
          f"admissible@floor={(receipt.get('guarantee') or {}).get('workers_admissible_at_floor')} "
          f"error={receipt.get('error')}", flush=True)
    return receipt


def main(argv=None) -> int:
    p = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    p.add_argument("--configs", required=True, help="comma list of CONFIGS names")
    p.add_argument("--define-config", action="append", default=[],
                   metavar="NAME=JSON",
                   help="ad-hoc config: NAME + JSON ServerOwner.start kwargs")
    p.add_argument("--tests", default="screen",
                   help="comma list: screen,task,concurrency,queued2,nearfloor,greedy,qual")
    p.add_argument("--evidence-root", type=Path,
                   default=STATE / "evidence-opt-20261209")
    p.add_argument("--server-bin", type=Path, default=DONOR_BIN)
    p.add_argument("--pack", type=Path,
                   default=STATE / "downloads/Qwen4-35B-A3B-NVFP4.basalt")
    p.add_argument("--cuda-lib-dir", type=Path, default=STATE / "cuda-13.0.2/lib64")
    p.add_argument("--timeout", type=float, default=900.0)
    p.add_argument("--nearfloor-target", type=int, default=60000,
                   help="actual prompt tokens targeted per near-floor worker "
                        "(must leave room for output under the 65536 floor)")
    args = p.parse_args(argv)
    for item in args.define_config:
        name, _, payload = item.partition("=")
        CONFIGS[name] = json.loads(payload)
    names = [c.strip() for c in args.configs.split(",") if c.strip()]
    unknown = [n for n in names if n not in CONFIGS]
    if unknown:
        p.error(f"unknown configs {unknown}; known={sorted(CONFIGS)}")
    if args.timeout <= 0:
        p.error("--timeout must be positive")
    args.evidence_root.mkdir(parents=True, exist_ok=True)
    defaults = {"server_bin": args.server_bin, "pack": args.pack,
                "cuda_lib_dir": args.cuda_lib_dir, "model_alias": "Qwen4-35B-A3B"}
    tests = [t.strip() for t in args.tests.split(",") if t.strip()]
    valid = {"screen", "task", "concurrency", "queued2", "nearfloor", "greedy", "qual"}
    bad = [t for t in tests if t not in valid]
    if bad:
        p.error(f"unknown tests {bad}; valid={sorted(valid)}")
    receipts = []
    for name in names:
        receipts.append(run_config(name, dict(CONFIGS[name]), tests,
                                   args.evidence_root, defaults, args.timeout,
                                   args.nearfloor_target))
    summary_path = args.evidence_root / "summary.json"
    summary = {"generated_at": harness.now_iso(), "tests": tests, "configs": []}
    for r in receipts:
        scr = (r.get("tests", {}).get("screen") or {})
        summary["configs"].append({
            "config_name": r["config_name"],
            "pooled_decode_tokens_per_second": scr.get("pooled_decode_tokens_per_second"),
            "pooled_wall_tokens_per_second_first_round": scr.get(
                "pooled_wall_tokens_per_second_first_round"),
            "per_prompt_median_predicted_per_second": scr.get(
                "per_prompt_median_predicted_per_second"),
            "guarantee": r.get("guarantee"),
            "server_log_summary": {k: r.get("server_log_summary", {}).get(k)
                                   for k in ("hit_pct_mean", "hit_pct_min", "pcie_pct_max",
                                             "draft_acc_pct_mean", "done_count", "placed", "auto_ram")},
            "cpu": r.get("cpu"),
            "error": r.get("error"),
            "receipt": str(args.evidence_root / r["config_name"] / "receipt-optimisation.json"),
        })
    summary_path.write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(f"summary written to {summary_path}")
    return 0 if all(not r.get("error") for r in receipts) else 2


if __name__ == "__main__":
    raise SystemExit(main())
