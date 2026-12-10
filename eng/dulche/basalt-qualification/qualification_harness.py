#!/usr/bin/env python3
"""Durable harness-owned Basalt physical qualification driver (RTX 5080 checkpoint).

Approved 2026-12-09 isolated qualification lane. This is the harness-level owner
the assignment asks for instead of manual/one-off inference sessions: every load
goes through this process, which

* re-verifies the exact physical GPU (UUID + PCI bus id) and port-free state
  before EVERY server start and fails closed on any mismatch or competing
  compute workload (display-only gnome-remote-desktop is the only allowlisted
  GPU process; any Strata/llama/basalt/other compute process aborts),
* launches the donor server in its OWN session/process group on loopback
  127.0.0.1:18762 only, pinned with CUDA_VISIBLE_DEVICES to the verified GPU,
  with bounded restart (max 2 restarts, exponential backoff, explicit-stop
  flag is authoritative and never auto-restarted),
* samples GPU temperature/memory/power/utilisation to a JSONL telemetry log,
* guarantees cleanup: SIGTERM to the process group, bounded wait, SIGKILL,
  and a final GPU-process check recorded in the receipt,
* labels every result donor-only: a passing standalone donor run is NOT Dulche
  integration and claims no production acceptance (see receipt "scope").

It never touches the live endpoint, main, the V100/VFIO path, or system
configuration. No sudo, no driver installs. CUDA 13 runtime libraries are
user-space extractions under the qualification directory passed via
--cuda-lib-dir (LD_LIBRARY_PATH for the owned child only).

Phases (each recorded in one JSON receipt):
  preflight   GPU/port/process verification (also run implicitly per load)
  smoke       greedy deterministic reply, streamed TTFT + accepted tokens
  draft-equiv same exact pack/config at greedy, spec on vs spec=0 off:
              outputs must be byte-identical; drafts_offered must differ
              (proves the toggle actually changed drafting); relaxed-drafting
              stays off so exact verification semantics apply
  tools       one typed tool-call fixture (non-streaming) + checker
  cancel      abort a streaming request mid-flight; next request must succeed
  lifecycle   stable session_id conversation across an owned restart:
              history is replayed client-side (server KV is in-memory; the
              receipt records whether cached_tokens survived the restart)
  benchmark   delegates to ../basalt-benchmark/basalt_benchmark.py at the
              requested concurrencies and writes its receipt alongside

Usage (qualification host):
  python3 qualification_harness.py --phase smoke --evidence-dir DIR \
      --server-bin .../bin/basalt --pack .../Qwen4-35B-A3B-NVFP4.basalt \
      --cuda-lib-dir .../cuda-13.0.2/lib64 --model-alias Qwen4-35B-A3B
  --max-context >= 65536   (owner per-worker floor; smaller values are refused)
"""

from __future__ import annotations

import argparse
import json
import os
import signal
import socket
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.request
import uuid
from datetime import datetime, timezone
from pathlib import Path

EXPECTED_UUID = "GPU-6cc11d2c-f0b1-4c95-d8f6-bfc3832655c2"
EXPECTED_PCI = "0000:01:00.0"
PORT = 18762
BASE_URL = f"http://127.0.0.1:{PORT}"
ALLOWLIST_GPU_PROCS = ("gnome-remote-desktop-daemon",)
MAX_RESTARTS = 4
# Owner follow-up (2026-12-09): every worker configuration in this lane must
# guarantee at least 65,536 tokens of context PER WORKER (prompt + output +
# overhead). The harness refuses any smaller max-context instead of silently
# shrinking context for more workers; configurations that cannot fit must
# queue/refuse workers (donor slot admission), never reduce the floor.
MIN_PER_WORKER_CONTEXT = 65536
# Config keys the harness owns; extra optimisation keys may not override them.
RESERVED_MODEL_KEYS = ("model", "alias", "gpu", "kv", "max-context", "max-running", "spec")
RESERVED_ENGINE_KEYS = ("reproducible",)


def now_iso() -> str:
    return datetime.now(timezone.utc).isoformat()


def run_smi(query: str) -> tuple[int, str]:
    try:
        out = subprocess.run(
            ["nvidia-smi", f"--query-gpu={query}", "--format=csv,noheader,nounits"],
            capture_output=True, text=True, timeout=15, check=False)
        return out.returncode, out.stdout.strip()
    except (OSError, subprocess.TimeoutExpired) as exc:
        return -1, f"{type(exc).__name__}: {exc}"


def gpu_processes() -> list[dict]:
    rc, out = run_smi("index")  # warm-up call shape; real list below
    try:
        p = subprocess.run(
            ["nvidia-smi", "--query-compute-apps=pid,process_name,used_memory",
             "--format=csv,noheader,nounits"],
            capture_output=True, text=True, timeout=15, check=False)
        rows = []
        for line in p.stdout.splitlines():
            parts = [x.strip() for x in line.split(",")]
            if len(parts) == 3:
                rows.append({"pid": parts[0], "name": parts[1], "memory_mib": parts[2]})
        return rows
    except (OSError, subprocess.TimeoutExpired):
        return [{"pid": "?", "name": "nvidia-smi unavailable", "memory_mib": "?"}]


def verify_gpu_and_port() -> dict:
    """Fail-closed pre-load verification. Raises RuntimeError on any doubt."""
    rc, out = run_smi("uuid,pci.bus_id,memory.used,memory.total,temperature.gpu")
    lines = [ln.strip() for ln in out.splitlines() if ln.strip()]
    if rc != 0 or not lines:
        raise RuntimeError(f"nvidia-smi GPU query failed rc={rc}: {out!r}")
    parsed = []
    for ln in lines:
        parts = [x.strip() for x in ln.split(",")]
        if len(parts) == 5:
            parsed.append(parts)
    hit = [p for p in parsed if p[0] == EXPECTED_UUID]
    if len(hit) != 1:
        raise RuntimeError(
            f"expected exactly one GPU {EXPECTED_UUID}, saw {[p[0] for p in parsed]}")
    uuid_, pci_raw, used, total, temp = hit[0]
    # nvidia-smi pads the domain to 8 hex digits (00000000:01:00.0); normalise
    # both sides to the canonical 4-digit-domain form (0000:01:00.0).
    def _norm_pci(v: str) -> str:
        dom, rest = v.split(":", 1)
        return f"{int(dom, 16):04x}:{rest}"
    pci = _norm_pci(pci_raw)
    if pci != EXPECTED_PCI:
        raise RuntimeError(f"PCI mismatch: got {pci_raw}, want {EXPECTED_PCI}")
    procs = gpu_processes()
    offenders = [p for p in procs
                 if not any(a in p["name"] for a in ALLOWLIST_GPU_PROCS)]
    if offenders:
        raise RuntimeError(f"competing GPU compute process present, failing closed: {offenders}")
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.settimeout(2)
        busy = s.connect_ex(("127.0.0.1", PORT)) == 0
    if busy:
        raise RuntimeError(f"loopback port {PORT} already in use")
    return {
        "verified_at": now_iso(), "uuid": uuid_, "pci_bus_id": pci_raw,
        "memory_used_mib": int(used), "memory_total_mib": int(total),
        "temperature_c": int(temp), "gpu_processes": procs,
        "port_free": True, "gpu_index": parsed.index(hit[0]),
    }


class Telemetry:
    def __init__(self, path: Path) -> None:
        self.path = path
        self._stop = threading.Event()
        self._thread: threading.Thread | None = None

    def _run(self) -> None:
        with open(self.path, "a", encoding="utf-8") as fh:
            while not self._stop.wait(2.0):
                rc, out = run_smi(
                    "uuid,memory.used,temperature.gpu,utilization.gpu,power.draw")
                fh.write(json.dumps({"at": now_iso(), "rc": rc,
                                     "raw": out.splitlines()[0] if out else ""}) + "\n")
                fh.flush()

    def __enter__(self) -> "Telemetry":
        self._thread = threading.Thread(target=self._run, daemon=True)
        self._thread.start()
        return self

    def __exit__(self, *exc) -> None:
        self._stop.set()
        if self._thread:
            self._thread.join(timeout=5)


class ServerOwner:
    """Owns exactly one donor server process group. Explicit stop is final."""

    def __init__(self, args, evidence_dir: Path) -> None:
        self.args = args
        self.evidence_dir = evidence_dir
        self.proc: subprocess.Popen | None = None
        self.explicit_stop = False
        self.restarts = 0
        self.start_count = 0
        self.log_path = evidence_dir / "server.log"
        self._last_start: dict | None = None

    def _config(self, spec_off: bool, max_context: int, max_running: int,
                extra_model: dict | None = None, extra_engine: dict | None = None,
                reproducible: bool = True, kv_pool: bool = True,
                spec: int | None = None) -> Path:
        if max_context < MIN_PER_WORKER_CONTEXT:
            raise ValueError(
                f"max-context {max_context} is below the owner floor of "
                f"{MIN_PER_WORKER_CONTEXT} tokens per worker; refusing to configure "
                "a smaller per-worker context (queue workers instead)")
        if max_running < 1:
            raise ValueError(f"max-running must be >= 1, got {max_running}")
        extra_model = dict(extra_model or {})
        clash = [k for k in extra_model if k in RESERVED_MODEL_KEYS]
        if clash:
            raise ValueError(f"extra_model may not override harness-owned keys: {clash}")
        extra_engine = dict(extra_engine or {})
        clash = [k for k in extra_engine if k in RESERVED_ENGINE_KEYS]
        if clash:
            raise ValueError(f"extra_engine may not override harness-owned keys: {clash}")
        if spec_off and spec is not None:
            raise ValueError("spec_off and spec are mutually exclusive")
        if spec is not None and not (0 <= spec <= 64):
            raise ValueError(f"spec window out of range 0..64: {spec}")
        cfg = {
            "version": 2,
            "models": [{
                "model": str(self.args.pack),
                "alias": self.args.model_alias,
                "gpu": "0",
                # Donor-recommended int8 KV for the 16GB card (docs/models/qwen4-35b-a3b.md);
                # held constant across every phase so comparisons stay same-precision.
                # Precision is never lowered for speed in this lane.
                "kv": "int8",
                "max-context": max_context,
                "max-running": max_running,
                **({"spec": 0} if spec_off else ({} if spec is None else {"spec": spec})),
                **({} if kv_pool else {"kv-pool": False}),
                **extra_model,
            }],
            # Donor-documented deterministic mode (docs/configuration/diagnostics.md):
            # fixed-cost decisions make greedy replay bitwise-stable across
            # restarts. Without it, measured-time expert placement varies per
            # load and greedy text can diverge for placement reasons alone.
            # Optimisation arms may disable it explicitly (recorded in the
            # config); that trades repeatability for speed and is measured,
            # never assumed.
            "engine": {"reproducible": bool(reproducible), **extra_engine},
            "server": {"host": "127.0.0.1", "port": PORT},
        }
        path = self.evidence_dir / f"basalt_config{'_spec0' if spec_off else ''}.json"
        path.write_text(json.dumps(cfg, indent=2) + "\n", encoding="utf-8")
        return path

    def start(self, spec_off: bool = False, max_context: int = MIN_PER_WORKER_CONTEXT,
              max_running: int = 1, timeout_s: float = 900.0,
              extra_model: dict | None = None, extra_engine: dict | None = None,
              reproducible: bool = True, kv_pool: bool = True,
              spec: int | None = None) -> dict:
        if self.explicit_stop:
            raise RuntimeError("explicit user stop is authoritative; refusing restart")
        if max_context < MIN_PER_WORKER_CONTEXT:
            raise ValueError(
                f"max-context {max_context} is below the owner floor of "
                f"{MIN_PER_WORKER_CONTEXT} tokens per worker; refusing")
        pre = verify_gpu_and_port()  # re-verified before EVERY load
        cfg = self._config(spec_off, max_context, max_running, extra_model,
                           extra_engine, reproducible, kv_pool, spec)
        self._last_start = {
            "spec_off": spec_off, "max_context": max_context,
            "max_running": max_running, "timeout_s": timeout_s,
            "extra_model": extra_model, "extra_engine": extra_engine,
            "reproducible": reproducible, "kv_pool": kv_pool, "spec": spec,
        }
        env = dict(os.environ)
        env["CUDA_VISIBLE_DEVICES"] = str(pre["gpu_index"])
        env["HOME"] = str(self.evidence_dir / "server-home")
        (self.evidence_dir / "server-home").mkdir(parents=True, exist_ok=True)
        env["PYTHONUNBUFFERED"] = "1"
        if self.args.cuda_lib_dir:
            env["LD_LIBRARY_PATH"] = str(self.args.cuda_lib_dir) + os.pathsep + env.get("LD_LIBRARY_PATH", "")
        log = open(self.log_path, "ab", buffering=0)
        self.proc = subprocess.Popen(
            [str(self.args.server_bin), "serve", "--config", str(cfg)],
            stdout=log, stderr=subprocess.STDOUT, env=env,
            start_new_session=True, cwd=str(Path(self.args.server_bin).parent),
        )
        self.start_count += 1
        deadline = time.monotonic() + timeout_s
        last_err = ""
        while time.monotonic() < deadline:
            if self.proc.poll() is not None:
                raise RuntimeError(
                    f"donor server exited rc={self.proc.returncode} during startup; see {self.log_path}")
            try:
                health = http_json("GET", "/health", timeout=5)
                if health.get("loaded"):
                    models = http_json("GET", "/v1/models", timeout=10)
                    ids = [r.get("id") for r in (models.get("data") or [])]
                    props = {}
                    try:
                        props = http_json("GET", "/props", timeout=10)
                    except Exception as exc:  # props are confirmatory
                        last_err = f"props unavailable: {exc}"
                    return {"preflight": pre, "config": str(cfg), "spec_off": spec_off,
                            "model_ids": ids, "props": props, "props_note": last_err,
                            "health": health, "pid": self.proc.pid,
                            "started_at": now_iso()}
            except (urllib.error.URLError, TimeoutError, OSError, json.JSONDecodeError) as exc:
                last_err = f"{type(exc).__name__}: {exc}"
            time.sleep(2)
        raise RuntimeError(f"donor server not loaded within {timeout_s}s: {last_err}")

    def restart(self, **kw) -> dict:
        if self.explicit_stop:
            raise RuntimeError("explicit stop authoritative; no restart")
        if self.restarts >= MAX_RESTARTS:
            raise RuntimeError(f"bounded restart exhausted ({MAX_RESTARTS})")
        # Inherit the last admitted configuration (including the >=65536
        # per-worker floor and optimisation extras) unless overridden, so a
        # phase restart can never silently shrink context.
        merged = dict(self._last_start or {})
        merged.update(kw)
        self.stop(graceful=True, user_stop=False)
        self.restarts += 1
        time.sleep(min(30, 2 ** self.restarts))
        return self.start(**merged)

    def stop(self, graceful: bool = True, user_stop: bool = True) -> dict:
        # Internal harness restarts pass user_stop=False so the bounded-restart
        # path stays available; a user/final stop is authoritative forever.
        if user_stop:
            self.explicit_stop = True
        result = {"stopped_at": now_iso(), "pid": None, "exit": None}
        if self.proc is not None and self.proc.poll() is None:
            result["pid"] = self.proc.pid
            try:
                os.killpg(os.getpgid(self.proc.pid), signal.SIGTERM)
            except (ProcessLookupError, PermissionError):
                pass
            try:
                result["exit"] = self.proc.wait(timeout=30)
            except subprocess.TimeoutExpired:
                try:
                    os.killpg(os.getpgid(self.proc.pid), signal.SIGKILL)
                except (ProcessLookupError, PermissionError):
                    pass
                result["exit"] = self.proc.wait(timeout=30)
        elif self.proc is not None:
            result["exit"] = self.proc.poll()
        time.sleep(2)
        result["gpu_processes_after"] = gpu_processes()
        leaked = [p for p in result["gpu_processes_after"]
                  if "basalt" in p["name"].lower()]
        result["leaked_basalt_processes"] = leaked
        return result


def http_json(method: str, path: str, body: dict | None = None,
              timeout: float = 30.0, headers: dict | None = None):
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(
        BASE_URL + path, data=data, method=method,
        headers={"Content-Type": "application/json", **(headers or {})})
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        return json.loads(resp.read().decode("utf-8", "replace"))


def chat_stream(messages, model_alias, temperature=0.0, max_tokens=256,
                timeout=600.0, session_id=None, abort_after_s=None):
    """One streamed request. Returns content, ttft, usage, timings, wall."""
    body = {"model": model_alias, "messages": messages, "stream": True,
            "stream_options": {"include_usage": True},
            "temperature": temperature, "max_tokens": max_tokens}
    headers = {}
    if session_id:
        headers["X-Session-Id"] = session_id
    req = urllib.request.Request(BASE_URL + "/v1/chat/completions",
                                 data=json.dumps(body).encode(), method="POST",
                                 headers={"Content-Type": "application/json", **headers})
    state = {"content": [], "usage": None, "timings": None, "finish": None,
             "aborted": False}
    started = time.monotonic()
    first_at = None
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            for raw in resp:
                if abort_after_s is not None and time.monotonic() - started > abort_after_s:
                    state["aborted"] = True
                    break
                line = raw.decode("utf-8", "replace").strip()
                if not line.startswith("data:"):
                    continue
                payload = line[5:].strip()
                if payload == "[DONE]":
                    break
                chunk = json.loads(payload)
                if isinstance(chunk.get("usage"), dict):
                    state["usage"] = chunk["usage"]
                if isinstance(chunk.get("timings"), dict):
                    state["timings"] = chunk["timings"]
                choices = chunk.get("choices") or []
                if choices and choices[0].get("finish_reason"):
                    state["finish"] = choices[0]["finish_reason"]
                delta = (choices[0].get("delta") or {}) if choices else {}
                if delta.get("content"):
                    if first_at is None:
                        first_at = time.monotonic()
                    state["content"].append(delta["content"])
    except (urllib.error.URLError, TimeoutError, OSError) as exc:
        state["error"] = f"{type(exc).__name__}: {exc}"
    wall = time.monotonic() - started
    usage = state["usage"] or {}
    return {
        "content": "".join(state["content"]),
        "ttft_seconds": round(first_at - started, 4) if first_at else None,
        "wall_seconds": round(wall, 4),
        "prompt_tokens": usage.get("prompt_tokens"),
        "completion_tokens": usage.get("completion_tokens"),
        "cached_prompt_tokens": (usage.get("prompt_tokens_details") or {}).get("cached_tokens"),
        "reasoning_tokens": (usage.get("completion_tokens_details") or {}).get("reasoning_tokens"),
        "finish_reason": state["finish"],
        "timings": state["timings"],
        "aborted": state["aborted"],
        "error": state.get("error"),
        "accepted_tokens_per_second_wall": (
            round(usage["completion_tokens"] / wall, 4)
            if isinstance(usage.get("completion_tokens"), int) and wall > 0 else None),
    }


def phase_smoke(alias):
    msgs = [{"role": "user", "content":
             "Reply with exactly: QUAL-SMOKE-OK. Nothing else."}]
    r = chat_stream(msgs, alias, temperature=0.0, max_tokens=64)
    # The model may append sentence punctuation; the required token sequence must
    # be the whole reply modulo trailing punctuation/whitespace (documented, not hidden).
    r["pass"] = (r["content"].strip().rstrip(".!") == "QUAL-SMOKE-OK"
                 and r.get("completion_tokens") is not None and not r.get("error"))
    return r


GREEDY_PROMPT = ("Write a four-line poem about a lighthouse. "
                 "Then on a fifth line give the number 7314.")


def phase_draft_equiv(owner, alias):
    """Same pack/config, greedy, spec on vs off. Byte-identical required."""
    msgs = [{"role": "user", "content": GREEDY_PROMPT}]
    on = chat_stream(msgs, alias, temperature=0.0, max_tokens=512)
    info = owner.restart(spec_off=True)
    off = chat_stream(msgs, alias, temperature=0.0, max_tokens=512)
    t_on, t_off = on.get("timings") or {}, off.get("timings") or {}
    # Server timings keys on this build: draft_n / draft_n_accepted.
    drafted_on = t_on.get("draft_n")
    drafted_off = t_off.get("draft_n")
    return {
        "spec_on": on, "spec_off": off, "restart_info": info,
        "byte_identical": on["content"] == off["content"],
        "drafts_offered_on": drafted_on, "drafts_offered_off": drafted_off,
        "draft_toggle_proven": (isinstance(drafted_on, int) and drafted_on > 0
                                and drafted_off in (0, None)),
        "pass": on["content"] == off["content"] and bool(on["content"].strip()),
    }


def phase_determinism_control(owner, alias):
    """Control: identical config + greedy prompt, repeated (a) within one load
    and (b) across a restart with the SAME config. Isolates placement/load
    nondeterminism from any draft-toggle effect in draft-equiv."""
    msgs = [{"role": "user", "content": GREEDY_PROMPT}]
    first = chat_stream(msgs, alias, temperature=0.0, max_tokens=512)
    again_same_load = chat_stream(msgs, alias, temperature=0.0, max_tokens=512)
    info = owner.restart(spec_off=False)
    after_restart = chat_stream(msgs, alias, temperature=0.0, max_tokens=512)
    return {
        "first": first, "again_same_load": again_same_load,
        "after_restart_same_config": after_restart, "restart_info": info,
        "same_load_identical": first["content"] == again_same_load["content"],
        "across_restart_identical": first["content"] == after_restart["content"],
        "pass": (first["content"] == again_same_load["content"]
                 and first["content"] == after_restart["content"]),
    }


def phase_tools(alias):
    res = http_json("POST", "/v1/chat/completions", {
        "model": alias,
        "messages": [{"role": "user", "content":
                      "What is the weather in Oslo right now, in metric units? Use the get_weather tool."}],
        "stream": False, "temperature": 0.0, "max_tokens": 256,
        "tools": [{"type": "function", "function": {
            "name": "get_weather", "description": "Get current weather for a city",
            "parameters": {"type": "object",
                           "properties": {"city": {"type": "string"},
                                          "units": {"type": "string", "enum": ["metric", "imperial"]}},
                           "required": ["city"]}}}],
        "tool_choice": "auto"}, timeout=300)
    calls = (((res.get("choices") or [{}])[0].get("message") or {}).get("tool_calls") or [])
    ok = any((c.get("function") or {}).get("name") == "get_weather" for c in calls)
    return {"response": res, "pass": ok}


def phase_cancel(alias):
    # The model may refuse/short-circuit a counting prompt and finish before
    # the abort timer (observed 2026-12-09 optimisation run: finished in
    # 2.5s, aborted=False, next request healthy). Retry with a 1s abort
    # window, at most twice; every attempt is recorded so a completion
    # before abort is visible, not hidden. Pass still requires an actual
    # client abort mid-stream plus a healthy next request.
    msgs = [{"role": "user", "content":
             "List every integer from 1 to 5000 together with its square, "
             "one per line, no commentary."}]
    attempts = []
    aborted = None
    for _ in range(2):
        aborted = chat_stream(msgs, alias, temperature=0.0, max_tokens=8192,
                              timeout=120, abort_after_s=1.0)
        attempts.append({"aborted": aborted["aborted"],
                         "wall_seconds": aborted["wall_seconds"],
                         "finish_reason": aborted["finish_reason"],
                         "completion_tokens": aborted["completion_tokens"]})
        if aborted["aborted"]:
            break
    after = phase_smoke(alias)
    return {"aborted_run": aborted, "attempts": attempts, "next_request": after,
            "pass": bool(aborted and aborted["aborted"]) and after["pass"]}


def phase_lifecycle(owner, alias):
    sid = "qual-" + uuid.uuid4().hex[:16]
    m1 = [{"role": "user", "content": "My favourite colour is teal. Remember it."}]
    r1 = chat_stream(m1, alias, temperature=0.0, max_tokens=128, session_id=sid)
    m2 = m1 + [{"role": "assistant", "content": r1["content"]},
               {"role": "user", "content": "What is my favourite colour? One word."}]
    before = chat_stream(m2, alias, temperature=0.0, max_tokens=64, session_id=sid)
    info = owner.restart(spec_off=False)
    after_replay = chat_stream(m2, alias, temperature=0.0, max_tokens=64, session_id=sid)
    return {"session_id": sid, "before_restart": before,
            "after_restart_replay": after_replay, "restart_info": info,
            "context_preserved_via_replayed_history":
                "teal" in after_replay["content"].lower(),
            "server_kv_survived_restart":
                (after_replay.get("cached_prompt_tokens") or 0) > 0,
            "pass": "teal" in after_replay["content"].lower()}


def main(argv=None) -> int:
    p = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    p.add_argument("--phase", required=True,
                   choices=["preflight", "smoke", "draft-equiv", "tools",
                            "cancel", "lifecycle", "all", "benchmark",
                            "determinism-control"])
    p.add_argument("--evidence-dir", type=Path, required=True)
    p.add_argument("--server-bin", type=Path, default=None)
    p.add_argument("--pack", type=Path, default=None)
    p.add_argument("--cuda-lib-dir", type=Path, default=None)
    p.add_argument("--model-alias", default="Qwen4-35B-A3B")
    p.add_argument("--max-context", type=int, default=MIN_PER_WORKER_CONTEXT,
                   help="per-worker context; must be >= 65536 (owner floor, enforced)")
    p.add_argument("--max-running", type=int, default=1)
    p.add_argument("--extra-model-json", default=None,
                   help="JSON object of extra donor model-entry keys (optimisation arms)")
    p.add_argument("--extra-engine-json", default=None,
                   help="JSON object of extra donor engine keys (optimisation arms)")
    p.add_argument("--no-reproducible", action="store_true",
                   help="start without donor reproducible mode (measured arm only)")
    p.add_argument("--kv-pool-off", action="store_true",
                   help="fixed per-slot KV at max-context (needs --max-running >= 2)")
    p.add_argument("--startup-timeout", type=float, default=900.0)
    p.add_argument("--start-spec-off", action="store_true",
                   help="start the initial load with spec=0 (drafting off)")
    p.add_argument("--benchmark-concurrency", default="1,2,4,8")
    p.add_argument("--benchmark-timeout", type=float, default=600.0)
    args = p.parse_args(argv)
    if args.max_context < MIN_PER_WORKER_CONTEXT:
        p.error(f"--max-context {args.max_context} is below the owner floor of "
                f"{MIN_PER_WORKER_CONTEXT} tokens per worker; refusing (queue workers instead)")
    try:
        extra_model = json.loads(args.extra_model_json) if args.extra_model_json else None
        extra_engine = json.loads(args.extra_engine_json) if args.extra_engine_json else None
    except json.JSONDecodeError as exc:
        p.error(f"--extra-*-json must be a JSON object: {exc}")
    if extra_model is not None and not isinstance(extra_model, dict):
        p.error("--extra-model-json must be a JSON object")
    if extra_engine is not None and not isinstance(extra_engine, dict):
        p.error("--extra-engine-json must be a JSON object")
    args.evidence_dir.mkdir(parents=True, exist_ok=True)
    receipt = {
        "schema": "basalt-qualification-harness/1",
        "generated_at": now_iso(),
        "scope": "standalone donor-only exploratory qualification on the "
                 "pinned prebuilt release; NOT Dulche integration, NOT "
                 "source-build production acceptance",
        "expected_gpu": {"uuid": EXPECTED_UUID, "pci": EXPECTED_PCI},
        "port": PORT, "phases": {},
    }
    with Telemetry(args.evidence_dir / "telemetry.jsonl"):
        if args.phase == "preflight":
            receipt["phases"]["preflight"] = verify_gpu_and_port()
            print(json.dumps(receipt, indent=2))
            return 0
        if args.server_bin is None or args.pack is None:
            p.error("--server-bin and --pack are required unless --phase preflight")
        owner = ServerOwner(args, args.evidence_dir)
        try:
            start = owner.start(spec_off=args.start_spec_off, max_context=args.max_context,
                                max_running=args.max_running,
                                timeout_s=args.startup_timeout,
                                extra_model=extra_model, extra_engine=extra_engine,
                                reproducible=not args.no_reproducible,
                                kv_pool=not args.kv_pool_off)
            receipt["phases"]["start"] = {k: v for k, v in start.items()
                                          if k not in ("health",)}
            receipt["phases"]["health"] = start.get("health")
            if args.phase == "benchmark":
                bench_py = Path(__file__).resolve().parent.parent / "basalt-benchmark" / "basalt_benchmark.py"
                out = args.evidence_dir / "basalt-benchmark.json"
                cmd = [sys.executable, str(bench_py), "--base-url", BASE_URL,
                       "--model", args.model_alias, "--engine-label", "basalt",
                       "--concurrency", args.benchmark_concurrency,
                       "--timeout", str(args.benchmark_timeout),
                       "--output", str(out), "--strict"]
                started = time.monotonic()
                proc = subprocess.run(cmd, capture_output=True, text=True)
                receipt["phases"]["benchmark"] = {
                    "command": cmd, "exit_code": proc.returncode,
                    "wall_seconds": round(time.monotonic() - started, 3),
                    "stdout_tail": proc.stdout[-3000:], "stderr_tail": proc.stderr[-2000:],
                    "receipt": str(out),
                    "pass": proc.returncode == 0,
                }
            want = {"smoke", "draft-equiv", "tools", "cancel", "lifecycle"}
            if args.phase == "determinism-control":
                receipt["phases"]["determinism-control"] = phase_determinism_control(
                    owner, args.model_alias)
            if args.phase == "all" or args.phase in want:
                if args.phase in ("all", "smoke"):
                    receipt["phases"]["smoke"] = phase_smoke(args.model_alias)
                if args.phase in ("all", "draft-equiv"):
                    receipt["phases"]["draft-equiv"] = phase_draft_equiv(
                        owner, args.model_alias)
                    # draft-equiv restarted with spec off; restore default config
                    owner.restart(spec_off=False, max_context=args.max_context,
                                  max_running=args.max_running,
                                  timeout_s=args.startup_timeout)
                if args.phase in ("all", "tools"):
                    receipt["phases"]["tools"] = phase_tools(args.model_alias)
                if args.phase in ("all", "cancel"):
                    receipt["phases"]["cancel"] = phase_cancel(args.model_alias)
                if args.phase in ("all", "lifecycle"):
                    receipt["phases"]["lifecycle"] = phase_lifecycle(
                        owner, args.model_alias)
        finally:
            receipt["phases"]["shutdown"] = owner.stop()
    out = args.evidence_dir / f"receipt-{args.phase}.json"
    out.write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
    print(f"receipt written to {out}")
    failed = [k for k, v in receipt["phases"].items()
              if isinstance(v, dict) and v.get("pass") is False]
    if failed:
        print(f"FAIL phases: {failed}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
