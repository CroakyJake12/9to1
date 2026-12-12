"""Basalt Volta (sm_70) bridge + Dulche wiring: pinned safety gates,
pack tokenizer, Qwen4 rendering, GEN/BGEN protocol translation against a
fake guest serve, OpenAI HTTP behaviour, verified registration, engine
spec/protection, launch-gate refusal and swarm placement. No GPU, no
ssh, no systemd unit is touched."""

import hashlib
import http.client
import http.server
import json
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

import basalt_volta_bridge as bridge
import engine_profiles
import engines as engines_mod
from basalt_volta_bridge import (
    BridgeError,
    PackTokenizer,
    ServeProcess,
    Supervisor,
    Transport,
    build_gen_command,
    make_handler,
    preflight,
    render_chat,
    validate_guard_doc,
    validate_sensor_sample,
    v100_control_receipt,
)
from engine_profiles import (
    BASALT_VOLTA,
    BASALT_VOLTA_ALIAS,
    EngineError,
    basalt_volta_candidate_settings,
    find_basalt_volta_installation,
    register_basalt_volta_installation,
)
from engines import EngineManager, EngineBusy, _pool_chat_payload
from agent_concurrency import plan_agent_concurrency, policy_from_settings
from controller import Controller
from swarm_placement import configured

GIB = 1024 ** 3


def _sha256_bytes(data):
    return hashlib.sha256(data).hexdigest()


def _synthetic_tokenizer():
    vocab = {
        "The": 760, "Ġcapital": 6511, "Ġof": 314, "ĠFrance": 9338, "Ġis": 369,
        "Ġhello": 10, "hello": 11, "hi": 12, "Ċ": 13, "user": 14, "Ġworld": 15,
        "world": 16, "<|im_start|>": 1003, "<|im_end|>": 1002,
        "<think>": 1000, "</think>": 1001, "<tool_call>": 1004, "</tool_call>": 1005,
        '{"x":Ġ42}': 2000, "```jsonĊ{\"x\":Ġ42}Ċ```": 2001,
        "snake": 3000, "_case": 3001, "_words": 3002, "trailing": 3003, "_": 3004,
        "Ġhere": 3100, "'m": 3101, "<|": 3102, "im": 3103, "|>": 3104, "_start": 3105,
    }
    # Every single byte-alphabet piece, so BPE always has a fallback piece;
    # merges then build the exact KNOWN-vector pieces (and, like a real
    # pack, every merge product is itself a vocab token).
    for b in range(256):
        vocab.setdefault(bridge._B2U[b], 5000 + b)
    merges = "\n".join([
        "T h", "Th e",
        "Ġ c", "Ġc a", "Ġca p", "Ġcap i", "Ġcapi t", "Ġcapit a", "Ġcapita l",
        "Ġ o", "Ġo f",
        "Ġ F", "ĠF r", "ĠFr a", "ĠFra n", "ĠFran c", "ĠFranc e",
        "Ġ i", "Ġi s",
        "Ġ h", "Ġh e", "Ġhe l", "Ġhel l", "Ġhell o",
        "h e", "he l", "hel l", "hell o",
        "h i",
        "Ġ w", "Ġw o", "Ġwo r", "Ġwor l", "Ġworl d",
        "w o", "wo r", "wor l", "worl d",
        "u s", "us e", "use r",
        "t r", "tr a", "tra i", "trai l", "trail i", "traili n", "trailin g",
        "s n", "sn a", "sna k", "snak e",
        "_ c", "_c a", "_ca s", "_cas e",
        "_ w", "_w o", "_wo r", "_wor d", "_word s",
        "Ġ h", "Ġhe r", "Ġher e",
        "' m",
        "< |",
        "i m",
        "| >",
        "_ s", "_s t", "_st a", "_sta r", "_star t",
    ])
    nxt = 6000
    for line in merges.splitlines():
        a, b = line.split(" ")
        product = a + b
        if product not in vocab:
            vocab[product] = nxt
            nxt += 1
    return PackTokenizer(vocab, merges)


def _good_guard(now):
    return {
        "ts": now, "halted": False,
        "devices": {"v100": {
            "stopped": False, "telemetry_ok": True,
            "thermal_policy": {"warn_c": 75, "stop_c": 80, "memory_stop_c": 68},
            "reading_full": {"power_limit_active": 165.0, "temp_mem": 31,
                             "driver_ok": True, "simulated": False},
        }},
    }


def _good_sample(now):
    return {"driver_ok": True, "simulated": False, "name": "Tesla V100-PCIE-16GB",
            "ts": now, "temp": 30, "temp_mem": 29, "util": 0, "power_limit_active": 165.0}


def _good_control():
    return {"ready": True, "blockers": [],
            "authority": {"driver": "vfio-pci", "pci": "0000:05:00.0"},
            "guest": True, "watchdog": True}


FAKE_SERVE = r'''
import sys, threading, time
stop = threading.Event()

def run_gen():
    print("PP 5 5 10 100", flush=True)
    n = 0
    for t in [11751, 13, 561]:
        if stop.is_set():
            break
        print("T %d" % t, flush=True)
        n += 1
        time.sleep(0.05)
    finish = "cancel" if stop.is_set() else "length"
    print("DONE %d 5 10.0 30.0 %s 0 0 0 0 0 0 0 0.0 5 0 0" % (n, finish), flush=True)

def run_bgen(line):
    slot = line.split()[1]
    print("PP 5 5 10 100", flush=True)
    print("T 11751", flush=True)
    print("DONE 1 5 10.0 5.0 length 0 0 0 0 0 0 0 0.0 5 0 0", flush=True)
    print("BADM %s 1" % slot, flush=True)
    for t in [13, 561, 6511]:
        print("BT %s %d" % (slot, t), flush=True)
        time.sleep(0.03)
    print("BDONE %s 4 length 90.0 0 0 3" % slot, flush=True)

print("INFO engine=basalt-volta-sm70 context=65536", flush=True)
print("READY 65536 stop", flush=True)
for line in sys.stdin:
    line = line.strip()
    if line == "QUIT":
        break
    if line == "STOP":
        stop.set()
        continue
    if line.startswith("BSTOP"):
        continue
    if line.startswith("GEN"):
        stop.clear()
        threading.Thread(target=run_gen, daemon=True).start()
    elif line.startswith("BGEN"):
        threading.Thread(target=run_bgen, args=(line,), daemon=True).start()
'''


class PinnedGateConstantsTests(unittest.TestCase):
    def test_safety_constants_never_drift(self):
        self.assertEqual(bridge.POWER_CAP_W, 165.0)
        self.assertEqual((bridge.THERMAL_WARN_C, bridge.THERMAL_STOP_C,
                          bridge.THERMAL_MEMORY_STOP_C), (75, 80, 68))
        self.assertEqual(bridge.EXPERT_CACHE_MIB, 6144)
        self.assertEqual(bridge.PORT, 18763)
        self.assertEqual(bridge.CONTEXT_TOKENS, 65536)
        self.assertEqual(bridge.MIN_AVAILABLE_MIB, 20 * 1024)
        self.assertEqual(engine_profiles.BASALT_VOLTA_PORT, 18763)
        self.assertEqual(engine_profiles.BASALT_VOLTA_EXPERT_CACHE_MIB, 6144)
        self.assertEqual(engine_profiles.BASALT_VOLTA_POWER_CAP_W, 165.0)
        self.assertEqual((engine_profiles.BASALT_VOLTA_THERMAL_WARN_C,
                          engine_profiles.BASALT_VOLTA_THERMAL_STOP_C,
                          engine_profiles.BASALT_VOLTA_THERMAL_MEMORY_STOP_C), (75, 80, 68))

    def test_expert_cache_above_conservative_basis_refused(self):
        serve = ServeProcess({"ssh_key": "/k", "expert_cache_mib": 9216, "max_running": 1})
        with self.assertRaises(BridgeError):
            serve.guest_serve_command()

    def test_guest_command_is_exact_runbook_shape(self):
        serve = ServeProcess({"ssh_key": "/k", "expert_cache_mib": 6144, "max_running": 2})
        cmd = serve.guest_serve_command()
        self.assertIn("./immutable-n-perf-devroute2/basalt-volta --serve", cmd)
        self.assertIn("/mnt/packtest/pkg/Qwen4-35B-A3B-NVFP4.basalt", cmd)
        self.assertIn("--max-context 65536 --device --expert-cache-mib 6144", cmd)
        self.assertIn("--max-running 2", cmd)
        solo = ServeProcess({"ssh_key": "/k", "expert_cache_mib": 6144, "max_running": 1})
        self.assertNotIn("--max-running", solo.guest_serve_command())


class GateValidatorTests(unittest.TestCase):
    def setUp(self):
        self.now = time.time()

    def test_guard_good_and_each_drift_refused(self):
        self.assertEqual(validate_guard_doc(_good_guard(self.now), self.now), [])
        doc = _good_guard(self.now)
        doc["devices"]["v100"]["thermal_policy"]["warn_c"] = 90
        self.assertTrue(validate_guard_doc(doc, self.now))
        doc = _good_guard(self.now)
        doc["devices"]["v100"]["reading_full"]["power_limit_active"] = 250.0
        self.assertTrue(validate_guard_doc(doc, self.now))
        doc = _good_guard(self.now)
        doc["ts"] = self.now - 60
        self.assertTrue(validate_guard_doc(doc, self.now))

    def test_sensor_good_and_refusals(self):
        self.assertEqual(validate_sensor_sample(_good_sample(self.now), self.now, idle=True), [])
        busy = _good_sample(self.now); busy["util"] = 40
        self.assertTrue(validate_sensor_sample(busy, self.now, idle=True))
        self.assertEqual(validate_sensor_sample(busy, self.now, idle=False), [])
        sim = _good_sample(self.now); sim["simulated"] = True
        self.assertTrue(validate_sensor_sample(sim, self.now))
        hot = _good_sample(self.now); hot["temp_mem"] = 68
        self.assertTrue(validate_sensor_sample(hot, self.now))

    def test_v100_control_receipt(self):
        self.assertEqual(v100_control_receipt(_good_control()), [])
        bad = _good_control(); bad["ready"] = False; bad["blockers"] = ["x"]
        self.assertTrue(v100_control_receipt(bad))
        bad = _good_control(); bad["authority"] = {"driver": "nvidia", "pci": "0000:01:00.0"}
        self.assertEqual(len(v100_control_receipt(bad)), 2)

    def test_preflight_composes_gates_and_checks_v100_only(self):
        with tempfile.TemporaryDirectory() as td:
            home = Path(td)
            (home / "strata-run").mkdir()
            (home / "strata-run" / "thermal_guard_status.json").write_text(
                json.dumps(_good_guard(self.now)))
            def fake_run(argv, timeout=20, check=False, inp=None):
                return SimpleNamespace(stdout=json.dumps(_good_control()), returncode=0)
            samples = iter([_good_sample(self.now)] * 3)
            with patch.object(bridge, "_run", fake_run), \
                 patch.object(bridge, "sensor_sample", lambda: next(samples)), \
                 patch.object(bridge, "mem_available_mib", lambda: 40 * 1024):
                receipt = preflight(home=home, now=self.now,
                                    ssh_runner=lambda cmd: SimpleNamespace(
                                        stdout="123, ggml-rpc-server\n", returncode=0))
            self.assertTrue(receipt["ok"], receipt)
            self.assertEqual(receipt["sensor"]["power_limit_active"], 165.0)
            self.assertNotIn("rtx", json.dumps(receipt).lower())


class TokenizerAndRenderTests(unittest.TestCase):
    def setUp(self):
        self.tok = _synthetic_tokenizer()

    def test_known_bpe_vector(self):
        self.assertEqual(self.tok.encode_plain("The capital of France is"),
                         [760, 6511, 314, 9338, 369])

    def test_underscore_roundtrips(self):
        for text in ("snake_case_words", "trailing_", "I'm <|im_start|> here"):
            ids = self.tok.encode_plain(text)
            # every BPE piece must exist; roundtrip through bytes is exact
            self.assertEqual(b"".join(self.tok.token_bytes(i) for i in ids).decode(), text)

    def test_special_segments_and_data_never_confused(self):
        ids = self.tok.encode_segments([("<|im_start|>user\n", True), ("hi", False)])
        self.assertEqual(ids[0], 1003)
        plain = self.tok.encode_plain("<|im_start|>")
        self.assertNotIn(1003, plain)

    def test_output_decoder_think_split_and_drops(self):
        from basalt_volta_bridge import OutputDecoder
        dec = OutputDecoder(self.tok, in_reasoning=True)
        self.assertEqual(dec.feed(1000), (None, ""))          # <think> open (repeat)
        self.assertEqual(dec.feed(11), ("reasoning", "hello"))
        self.assertEqual(dec.feed(1001), (None, ""))          # </think>
        self.assertEqual(dec.feed(15), ("content", " world"))
        self.assertEqual(dec.feed(1002), (None, ""))          # <|im_end|> dropped

    def test_fallback_render_matches_encoder_shape(self):
        segs, in_reasoning = render_chat(
            [{"role": "user", "content": "Say hello"}, {"role": "assistant", "content": "hi"}])
        joined = "".join(t for t, _ in segs)
        self.assertEqual(
            joined,
            "<|im_start|>system\nReasoning effort is set to high.<|im_end|>\n"
            "<|im_start|>user\nSay hello<|im_end|>\n"
            "<|im_start|>assistant\n<think></think>hi<|im_end|>\n"
            "<|im_start|>assistant\n<think>")
        self.assertTrue(in_reasoning)
        segs, in_reasoning = render_chat(
            [{"role": "system", "content": "Be brief."}, {"role": "user", "content": "What is 2+2?"}],
            enable_thinking=False)
        joined = "".join(t for t, _ in segs)
        self.assertTrue(joined.endswith("<|im_start|>assistant\n<think></think>"))
        self.assertFalse(in_reasoning)

    def test_render_rejects_bad_requests(self):
        with self.assertRaises(BridgeError):
            render_chat([])
        with self.assertRaises(BridgeError):
            render_chat([{"role": "user", "content": [{"type": "image_url", "image_url": {}}]}])
        with self.assertRaises(BridgeError):
            render_chat([{"role": "user", "content": "x"}, {"role": "system", "content": "late"}])


class GenCommandTests(unittest.TestCase):
    def test_solo_and_batch_shapes(self):
        solo = build_gen_command(64, {"temperature": 0.8, "top_p": 0.95, "seed": 1234}, [760, 6511])
        self.assertEqual(solo, "GEN 64 temperature=0.8 top_p=0.95 seed=1234 clip=1 760,6511")
        batch = build_gen_command(4, {}, [760], slot=1)
        self.assertEqual(batch, "BGEN 1 4 clip=1 760")
        greedy = build_gen_command(3, {"temperature": 0}, [760])
        self.assertIn("temperature=0", greedy)


class FakeGuestTests(unittest.TestCase):
    def setUp(self):
        self.dir = Path(tempfile.mkdtemp(prefix="volta-fake-"))
        self.addCleanup(lambda: shutil.rmtree(self.dir, ignore_errors=True))
        self.script = self.dir / "fake_serve.py"
        self.script.write_text(FAKE_SERVE)

    def _serve(self, slots):
        def factory(argv, **kw):
            return subprocess.Popen([sys.executable, str(self.script)], **kw)
        serve = ServeProcess({"ssh_key": "/k", "expert_cache_mib": 6144, "max_running": slots},
                             popen_factory=factory)
        self.assertTrue(serve.start(timeout=15))
        self.addCleanup(serve.quit)
        return serve

    def test_solo_gen_tokens_and_done(self):
        serve = self._serve(1)
        result = serve.gen_solo("GEN 3 clip=1 760,6511,314,9338,369")
        self.assertEqual(result["tokens"], [11751, 13, 561])
        self.assertEqual(result["done"]["generated"], 3)
        self.assertEqual(result["done"]["decode_tok_s"], 100.0)

    def test_batch_slots_attribute_tokens_independently(self):
        serve = self._serve(2)
        results = {}
        def run(slot):
            results[slot] = serve.gen_batch(slot, f"BGEN {slot} 4 clip=1 760,6511")
        threads = [threading.Thread(target=run, args=(s,)) for s in (0, 1)]
        for t in threads: t.start()
        for t in threads: t.join(timeout=20)
        for slot in (0, 1):
            self.assertEqual(results[slot]["tokens"], [11751, 13, 561, 6511])
            self.assertEqual(results[slot]["done"]["generated"], 4)
            # BDONE ms is the total admission window (prefill + decode);
            # fake guest admission DONE carries prompt_ms=10.0 of the 90.0 total.
            self.assertEqual(results[slot]["done"]["prompt_ms"], 10.0)
            self.assertEqual(results[slot]["done"]["total_ms"], 90.0)
            self.assertEqual(results[slot]["done"]["decode_ms"], 80.0)
            self.assertEqual(results[slot]["done"]["decode_tok_s"], 50.0)

    def test_stop_cancels_solo_generation(self):
        serve = self._serve(1)
        cancel = threading.Event()
        seen = []
        def on_token(kind, payload):
            if kind == "token":
                seen.append(payload)
                if len(seen) >= 2:
                    cancel.set()
                    serve.stop()
        result = serve.gen_solo("GEN 3 clip=1 760", on_token=on_token, cancel_event=cancel)
        self.assertTrue(result["cancelled"] or result["done"]["finish"] == "cancel")
        self.assertLessEqual(len(result["tokens"]), 2)

    def test_supervisor_solo_and_batch_paths(self):
        for slots in (1, 2):
            serve = self._serve(slots)
            sup = Supervisor({"ssh_key": "/k", "expert_cache_mib": 6144, "max_running": slots},
                             serve=serve)
            out = sup.generate(prompt_ids=[760, 6511], max_new=4, params={})
            self.assertEqual(out["tokens"][0], 11751)
            self.assertIsNotNone(out["done"])

    def test_supervisor_sequential_requests_reuse_same_slot(self):
        serve = self._serve(2)
        sup = Supervisor({"ssh_key": "/k", "expert_cache_mib": 6144, "max_running": 2},
                         serve=serve)
        first = sup.generate(prompt_ids=[760, 6511], max_new=4, params={"seed": 1234})
        second = sup.generate(prompt_ids=[760, 6511], max_new=4, params={"seed": 1234})
        self.assertEqual(first["slot"], 0)
        self.assertEqual(second["slot"], 0)
        self.assertEqual(first["tokens"], second["tokens"])


class BdoneAccountingTests(unittest.TestCase):
    def test_bdone_ms_is_total_window_not_decode(self):
        bare = bridge.parse_bdone_line("BDONE 1 41 stop 7458.1 0 0 40")
        self.assertEqual(bare["total_ms"], 7458.1)
        self.assertNotIn("decode_ms", bare)
        corrected = bridge.parse_bdone_line("BDONE 1 41 stop 7458.1 0 0 40", prompt_ms=3055.6)
        self.assertEqual(corrected["prompt_ms"], 3055.6)
        self.assertEqual(corrected["decode_ms"], 4402.5)
        self.assertEqual(corrected["decode_tok_s"], 9.313)


class _StubSupervisor:
    ready = True

    def __init__(self, token_ids, slots=2):
        self.token_ids = list(token_ids)
        self.slots = slots
        self.calls = []

    def generate(self, *, prompt_ids, max_new, params, on_token=None, cancel_event=None):
        self.calls.append({"prompt_ids": list(prompt_ids), "max_new": max_new, "params": dict(params)})
        for tid in self.token_ids:
            if on_token:
                on_token("token", tid)
        return {"tokens": list(self.token_ids),
                "logprobs": [{"id": t, "logprob": -0.25, "top": [(t, -0.25)]} for t in self.token_ids],
                "done": {"generated": len(self.token_ids), "prompt": len(prompt_ids),
                         "prompt_ms": 1.0, "decode_ms": 10.0, "finish": "stop"},
                "err": None, "cancelled": False, "slot": 0, "wall_s": 0.01}


class HttpBridgeTests(unittest.TestCase):
    def setUp(self):
        self.tok = _synthetic_tokenizer()
        self.stub = _StubSupervisor([1000, 11, 1001, 15, 1002])
        handler = make_handler(self.stub, self.tok, {})
        self.server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), handler)
        self.port = self.server.server_address[1]
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()
        self.addCleanup(self.server.shutdown)
        self.addCleanup(self.server.server_close)

    def _get(self, path):
        conn = http.client.HTTPConnection("127.0.0.1", self.port, timeout=10)
        try:
            conn.request("GET", path)
            resp = conn.getresponse()
            return resp.status, json.loads(resp.read())
        finally:
            conn.close()

    def _post(self, path, body):
        conn = http.client.HTTPConnection("127.0.0.1", self.port, timeout=10)
        try:
            conn.request("POST", path, json.dumps(body), {"Content-Type": "application/json"})
            resp = conn.getresponse()
            raw = resp.read()
            return resp.status, raw
        finally:
            conn.close()

    def test_health_props_models(self):
        status, body = self._get("/health")
        self.assertEqual(status, 200)
        self.assertEqual(body, {"status": "ok", "service": "basalt-volta", "model": "Qwen4-35B-A3B"})
        status, props = self._get("/props")
        self.assertEqual((props["total_slots"], props["default_generation_settings"]["n_ctx"]), (2, 65536))
        status, models = self._get("/v1/models")
        ids = [m["id"] for m in models["data"]]
        self.assertEqual(ids, ["basalt-volta-sm70", "Qwen4-35B-A3B"])

    def test_chat_nonstream_think_split_and_usage(self):
        status, raw = self._post("/v1/chat/completions", {
            "model": "basalt-volta-sm70",
            "messages": [{"role": "user", "content": "hi"}],
            "max_tokens": 8, "temperature": 0})
        self.assertEqual(status, 200)
        payload = json.loads(raw)
        msg = payload["choices"][0]["message"]
        self.assertEqual(msg["reasoning_content"], "hello")
        self.assertEqual(msg["content"], " world")
        self.assertEqual(payload["choices"][0]["finish_reason"], "stop")
        self.assertEqual(payload["usage"]["completion_tokens"], 5)
        self.assertEqual(self.stub.calls[0]["params"]["temperature"], 0)

    def test_chat_json_object_fence_stripped(self):
        self.stub.token_ids = [1001, 2001]  # </think>, then fenced JSON as content
        status, raw = self._post("/v1/chat/completions", {
            "model": "basalt-volta-sm70",
            "messages": [{"role": "user", "content": "hi"}],
            "response_format": {"type": "json_object"}})
        self.assertEqual(status, 200)
        content = json.loads(raw)["choices"][0]["message"]["content"]
        self.assertEqual(json.loads(content), {"x": 42})

    def test_chat_stream_sse(self):
        conn = http.client.HTTPConnection("127.0.0.1", self.port, timeout=10)
        conn.request("POST", "/v1/chat/completions", json.dumps({
            "model": "basalt-volta-sm70",
            "messages": [{"role": "user", "content": "hi"}],
            "stream": True, "stream_options": {"include_usage": True}}),
            {"Content-Type": "application/json"})
        resp = conn.getresponse()
        self.assertEqual(resp.status, 200)
        raw = resp.read().decode()
        conn.close()
        chunks = [json.loads(ln[6:]) for ln in raw.splitlines() if ln.startswith("data: {")]
        deltas = [c["choices"][0]["delta"] for c in chunks]
        self.assertEqual(deltas[0]["role"], "assistant")
        self.assertEqual("".join(d.get("reasoning_content", "") for d in deltas), "hello")
        self.assertEqual("".join(d.get("content", "") for d in deltas), " world")
        self.assertEqual(chunks[-1]["choices"][0]["finish_reason"], "stop")
        self.assertIn("usage", chunks[-1])
        self.assertTrue(raw.rstrip().endswith("data: [DONE]"))

    def test_unknown_model_and_overflow_refused(self):
        status, raw = self._post("/v1/chat/completions", {
            "model": "nope", "messages": [{"role": "user", "content": "hi"}]})
        self.assertEqual(status, 404)
        with patch.object(self.tok, "encode_segments", lambda segs: [0] * 65537):
            status, raw = self._post("/v1/chat/completions", {
                "model": "basalt-volta-sm70",
                "messages": [{"role": "user", "content": "hi"}]})
        self.assertEqual(status, 400)
        self.assertIn(b"context", raw)


class FakeVoltaInstallation:
    def __init__(self, test):
        self.dir = Path(tempfile.mkdtemp(prefix="volta-install-"))
        test.addCleanup(lambda: shutil.rmtree(self.dir, ignore_errors=True))
        self.published = self.dir / "published"
        self.published.mkdir()
        self.serve_bin = self.published / "basalt-volta"
        self.serve_bin.write_bytes(b"fake-volta-serve-binary")
        self.lib = self.published / "libvolta_cuda.a"
        self.lib.write_bytes(b"fake-libvolta")
        self.pack = self.dir / "Qwen4-35B-A3B-NVFP4.basalt"
        self.pack.write_bytes(b"fake-nvfp4-pack-for-volta")
        self.source = self.dir / "basalt-src"
        (self.source / "serve" / "models").mkdir(parents=True)
        (self.source / "serve" / "models" / "qwen4_encoding.py").write_text("# encoder\n")
        self.patches = [
            patch.object(engine_profiles, "BASALT_PACK_SHA256", _sha256_bytes(self.pack.read_bytes())),
            patch.object(engine_profiles, "BASALT_PACK_BYTES", self.pack.stat().st_size),
            patch.object(engine_profiles, "BASALT_VOLTA_SERVE_SHA256", _sha256_bytes(self.serve_bin.read_bytes())),
            patch.object(engine_profiles, "BASALT_VOLTA_LIB_SHA256", _sha256_bytes(self.lib.read_bytes())),
        ]
        for item in self.patches:
            item.start()
            test.addCleanup(item.stop)

    def register(self, engine_root, **kw):
        return register_basalt_volta_installation(
            engine_root, self.published, self.pack,
            kw.get("serve_source_root", self.source), kw.get("ssh_key"))


class VoltaRegistrationTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="dulche-volta-")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name) / "engines"
        self.root.mkdir()
        self.fake = FakeVoltaInstallation(self)

    def test_unregistered_refuses_closed(self):
        with self.assertRaises(EngineError):
            find_basalt_volta_installation(self.root)

    def test_register_then_find_round_trip(self):
        installation = self.fake.register(self.root)
        self.assertEqual(installation["pack"], self.fake.pack.resolve())
        self.assertEqual(installation["expert_cache_mib"], 6144)
        self.assertEqual(installation["slots"], 2)
        receipt = Path(str(self.fake.pack) + ".basalt-volta.verified.json")
        self.assertEqual(receipt.stat().st_mode & 0o077, 0)
        self.assertEqual(json.loads(receipt.read_text())["model_id"], "basalt-volta-sm70")

    def test_pack_tamper_refused_by_fingerprint(self):
        self.fake.register(self.root)
        with self.fake.pack.open("ab") as handle:
            handle.write(b"x")
        with self.assertRaises(EngineError):
            find_basalt_volta_installation(self.root)

    def test_bad_serve_source_refused(self):
        with self.assertRaises(EngineError):
            self.fake.register(self.root, serve_source_root=str(self.fake.dir))

    def test_register_rejects_wrong_binary_digest(self):
        self.fake.serve_bin.write_bytes(b"different-binary")
        with self.assertRaises(EngineError):
            self.fake.register(self.root)


class VoltaEngineSpecTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="dulche-volta-manager-")
        self.addCleanup(self.temp.cleanup)
        self.fake = FakeVoltaInstallation(self)
        self.manager = EngineManager(state_dir=Path(self.temp.name) / "state")
        self.fake.register(self.manager.root)

    def test_spec_is_protected_volta_candidate(self):
        spec = self.manager._spec(BASALT_VOLTA)
        self.assertEqual(spec["context"], 65536)
        self.assertEqual(spec["slots"], 2)
        self.assertEqual(spec["port"], 18763)
        self.assertEqual(spec["format"], "basalt-volta")
        self.assertEqual(spec["gpu"], "Tesla V100")
        self.assertEqual(spec["expert_cache_mib"], 6144)
        self.assertEqual(self.manager.physical_devices(spec), ["v100"])

    def test_settings_protect_context_and_strip_agent_keys(self):
        spec = self.manager._spec(BASALT_VOLTA)
        ctx, _ = self.manager._settings(spec, basalt_volta_candidate_settings())
        self.assertEqual(ctx, 65536)
        with self.assertRaises(EngineError):
            self.manager._settings(spec, {"context": 32768})
        with self.assertRaises(EngineError):
            self.manager._settings(spec, {"context": 65536, "threads": 4})
        validated = self.manager.validate_settings(BASALT_VOLTA, basalt_volta_candidate_settings())
        self.assertNotIn("threads", validated)
        self.assertNotIn("agent_maximum_workers", validated)
        self.assertEqual(validated["gpu"], "Tesla V100")

    def test_generate_payload_uses_volta_model_id(self):
        payload = _pool_chat_payload(BASALT_VOLTA, {"model": "x", "messages": []})
        self.assertEqual(payload["model"], "basalt-volta-sm70")

    def test_candidate_settings_admit_two_at_floor(self):
        policy = policy_from_settings(basalt_volta_candidate_settings())
        plan = plan_agent_concurrency(
            policy,
            [{"device_id": "v100", "available_bytes": 17179869184,
              "resident_weight_bytes": 11999641600, "headroom_bytes": 536870912}],
            10560, backend_slot_cap=2)
        self.assertTrue(plan["admitted"], plan["reason"])
        self.assertEqual(plan["confirmed_slots"], 2)
        self.assertEqual(plan["guaranteed_context_tokens_per_worker"], 65536)

    def test_launch_refused_when_bridge_gate_fails(self):
        spec = self.manager._spec(BASALT_VOLTA)
        self.manager._admit_devices = lambda spec_, req=None: None
        calls = []
        def fake_command(argv, **kw):
            calls.append(argv)
            return SimpleNamespace(returncode=0, stdout="", stderr="")
        with patch.object(engines_mod, "_command", fake_command), \
             patch.object(engines_mod, "_unit", lambda name: {"ActiveState": "inactive"}), \
             patch.object(bridge, "preflight", lambda home=None: {"ok": False, "errors": ["cap!=165"]}):
            with self.assertRaises(EngineBusy):
                self.manager._launch(spec, 65536, 4, "verified", {})
        self.assertFalse(any("systemd-run" in str(c) for c in calls))

    def test_launch_builds_bridge_command_when_gate_passes(self):
        spec = self.manager._spec(BASALT_VOLTA)
        self.manager._admit_devices = lambda spec_, req=None: None
        calls = []
        def fake_command(argv, **kw):
            calls.append(argv)
            return SimpleNamespace(returncode=0, stdout="", stderr="")
        with patch.object(engines_mod, "_command", fake_command), \
             patch.object(engines_mod, "_unit", lambda name: {"ActiveState": "inactive"}), \
             patch.object(bridge, "preflight", lambda home=None: {"ok": True, "errors": []}):
            self.manager._launch(spec, 65536, 4, "verified", {})
        run = [c for c in calls if "systemd-run" in c[0]]
        self.assertEqual(len(run), 1)
        joined = " ".join(run[0])
        self.assertIn("basalt_volta_bridge.py", joined)
        self.assertIn("basalt-volta-owned.json", joined)
        owned = json.loads((self.manager.root / "basalt-volta-owned.json").read_text())
        self.assertEqual(owned["expert_cache_mib"], 6144)
        self.assertEqual(owned["port"], 18763)
        self.assertEqual(owned["max_running"], 2)
        record = json.loads(self.manager._record(BASALT_VOLTA).read_text())
        self.assertEqual(record["gpu"], "Tesla V100")


class VoltaControllerAndPlacementTests(unittest.TestCase):
    def test_capacity_ceiling_is_backend_slots(self):
        self.assertEqual(Controller._capacity_ceiling(None, "basalt-volta-sm70", {}), 2)
        self.assertEqual(Controller._capacity_ceiling(None, "qwen4-35b-a3b-basalt-nvfp4", {}), 8)

    def test_register_handler_round_trip(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td) / "engines"; root.mkdir()
            fake = FakeVoltaInstallation(self)
            stub = SimpleNamespace(
                engines=SimpleNamespace(root=root),
                refresh=lambda: None,
                state=SimpleNamespace(audit=lambda *a, **k: None),
            )
            body = {"published_dir": str(fake.published), "pack": str(fake.pack),
                    "serve_source_root": str(fake.source)}
            # register_basalt_volta_installation is an unbound controller method
            out = Controller.register_basalt_volta_installation(stub, body)
            self.assertEqual(out["id"], "basalt-volta-sm70")
            self.assertEqual(out["expert_cache_mib"], 6144)
            status = Controller.basalt_volta_installation_status(stub)
            self.assertTrue(status["registered"])

    def test_swarm_placement_kind_and_devices(self):
        row = configured(
            {"id": "basalt-volta-sm70", "engine": "Thunder / Basalt · Tesla V100",
             "gpu": "Tesla V100", "quantization": "NVFP4"},
            {"engine": "Thunder / Basalt · Tesla V100", "gpu": "Tesla V100"})
        self.assertEqual(row["kind"], "basalt_volta_sm70")
        self.assertEqual(row["mode"], "basalt_volta_sm70")
        self.assertEqual(row["physical_devices"], ["v100"])
        rtx = configured(
            {"id": "qwen4-35b-a3b-basalt-nvfp4", "engine": "Thunder / Basalt",
             "gpu": "RTX 5080", "quantization": "NVFP4"},
            {"engine": "Thunder / Basalt", "gpu": "RTX 5080"})
        self.assertEqual(rtx["kind"], "basalt_rtx5080")
        self.assertEqual(rtx["physical_devices"], ["rtx5080"])


class TransportConstantsTests(unittest.TestCase):
    def test_nbd_client_source_is_fixed_newstyle_legacy_ioctl(self):
        src = bridge.NBD_CLIENT_SOURCE
        for needle in ("NBD_SET_SOCK", "NBD_SET_BLKSIZE", "NBD_SET_SIZE_BLOCKS",
                       "NBD_DO_IT", "NBD_CLEAR_SOCK", "0x49484156454f5054",
                       "0x4e42444d41474943"):
            self.assertIn(needle, src)
        t = Transport({"workdir": "/tmp/volta-test-x", "ssh_key": "/k"})
        self.assertEqual(t.image.name, "packdisk.img")


if __name__ == "__main__":
    unittest.main()
