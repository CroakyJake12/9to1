#!/usr/bin/env python3
"""CPU-only tests for basalt_benchmark.py against a fake OpenAI-SSE server.

No GPU, model or network beyond loopback: the fake server replays canned streamed
completions keyed by prompt markers, and the tests verify statistics, checkers,
dry-run validation and receipt shape. Run: python3 -m unittest discover -s . -v
"""

from __future__ import annotations

import importlib.util
import json
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

HERE = Path(__file__).parent
SPEC = importlib.util.spec_from_file_location("basalt_benchmark", HERE / "basalt_benchmark.py")
bench = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(bench)


class FakeHandler(BaseHTTPRequestHandler):
    def log_message(self, *args):  # keep test output clean
        pass

    def do_POST(self):
        length = int(self.headers.get("Content-Length") or 0)
        body = json.loads(self.rfile.read(length) or b"{}")
        prompt = json.dumps(body.get("messages") or [])
        if body.get("tools"):
            chunks = [{
                "choices": [{"delta": {"tool_calls": [{
                    "index": 0, "id": "call-1", "type": "function",
                    "function": {"name": "get_weather",
                                 "arguments": json.dumps({"city": "Oslo"})}}]},
                             "finish_reason": "tool_calls"}],
            }]
            content, finish = "", "tool_calls"
        elif "7314" in prompt or "launch code" in prompt:
            chunks = [{"choices": [{"delta": {"content": "7314"}, "finish_reason": "stop"}]}]
            content, finish = "7314", "stop"
        elif "median3" in prompt:
            chunks = [{"choices": [{"delta": {"content": "```python\ndef median3(a,b,c):\n    return sorted([a,b,c])[1]\n```"},
                                    "finish_reason": "stop"}]}]
            content, finish = "ok", "stop"
        else:
            chunks = [
                {"choices": [{"delta": {"reasoning_content": "thinking "}, "finish_reason": None}]},
                {"choices": [{"delta": {"content": "96"}, "finish_reason": None}]},
                {"choices": [{"delta": {}, "finish_reason": "stop"}],
                 "timings": {"prompt_ms": 25.0, "decode_ms": 40.0}},
            ]
            content, finish = "96", "stop"
        usage_chunk = {"choices": [], "usage": {
            "prompt_tokens": 42, "completion_tokens": 5, "total_tokens": 47,
            "prompt_tokens_details": {"cached_tokens": 10}}}
        payload = "".join(
            f"data: {json.dumps(chunk)}\n\n" for chunk in chunks)
        payload += f"data: {json.dumps(usage_chunk)}\n\n" + "data: [DONE]\n\n"
        raw = payload.encode("utf-8")
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.send_header("Content-Length", str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)


class FakeServer:
    def __enter__(self):
        self.server = ThreadingHTTPServer(("127.0.0.1", 0), FakeHandler)
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()
        self.base_url = f"http://127.0.0.1:{self.server.server_address[1]}"
        return self

    def __exit__(self, *exc):
        self.server.shutdown()
        self.server.server_close()


class TestStatistics(unittest.TestCase):
    def test_percentile(self):
        self.assertEqual(bench.percentile([1.0, 2.0, 3.0, 4.0], 50), 2.0)
        self.assertEqual(bench.percentile([1.0, 2.0, 3.0, 4.0], 95), 4.0)
        self.assertIsNone(bench.percentile([], 50))

    def test_summarise_level_counts_only_accepted_tokens(self):
        results = [
            {"fixture_id": "a", "wall_seconds": 1.0, "completion_tokens": 100,
             "checker_pass": True, "tokens_per_second_stream": 100.0, "ttft_seconds": 0.1},
            {"fixture_id": "b", "wall_seconds": 2.0, "completion_tokens": 50,
             "checker_pass": False, "tokens_per_second_stream": 25.0, "ttft_seconds": 0.2},
            {"fixture_id": "c", "error": "boom", "wall_seconds": 0.5},
        ]
        row = bench.summarise_level(2, results, 2.0, {"available": False, "samples": []})
        self.assertEqual(row["total_completion_tokens_accepted"], 150)
        self.assertEqual(row["aggregate_tokens_per_second"], 75.0)
        self.assertEqual(row["checker_pass_count"], 1)
        self.assertEqual(row["error_count"], 1)


class TestCheckers(unittest.TestCase):
    def test_python_compiles_extracts_fenced_block(self):
        ok, _ = bench.run_checker({"type": "python_compiles"},
                                  "text\n```python\ndef f():\n    pass\n```\n", [])
        self.assertTrue(ok)
        ok, _ = bench.run_checker({"type": "python_compiles"}, "def broken(:\n", [])
        self.assertFalse(ok)

    def test_tool_call_checker_requires_name_and_arguments(self):
        calls = [{"function": {"name": "get_weather",
                               "arguments": json.dumps({"city": "oslo"})}}]
        ok, _ = bench.run_checker(
            {"type": "tool_call", "name": "get_weather",
             "arguments_contains": {"city": "Oslo"}}, "", calls)
        self.assertTrue(ok)
        ok, _ = bench.run_checker(
            {"type": "tool_call", "name": "get_weather",
             "arguments_contains": {"city": "Paris"}}, "", calls)
        self.assertFalse(ok)


class TestFixturesAndDryRun(unittest.TestCase):
    def test_bundled_fixtures_validate(self):
        fixtures = bench.load_fixtures(HERE / "fixtures.jsonl")
        ids = {f["id"] for f in fixtures}
        self.assertIn("tool-get-weather", ids)
        self.assertIn("long-context-needle-32k", ids)

    def test_long_context_expansion_pads_to_target(self):
        fixture = next(f for f in bench.load_fixtures(HERE / "fixtures.jsonl")
                       if f["id"] == "long-context-needle-32k")
        expanded = bench.expand_long_context(fixture)
        text = expanded["messages"][0]["content"]
        self.assertIn("7314", text)
        self.assertGreaterEqual(expanded["_estimated_prompt_chars"], 32768 * 4 - 200)

    def test_dry_run_needs_no_network(self):
        self.assertEqual(bench.main(["--dry-run", "--fixtures", str(HERE / "fixtures.jsonl")]), 0)


class TestEndToEndAgainstFakeServer(unittest.TestCase):
    def test_receipt_shape_at_concurrency_1_and_2(self):
        with FakeServer() as server, self.subTest("run"):
            code = bench.main([
                "--base-url", server.base_url, "--model", "fake-model",
                "--engine-label", "basalt", "--fixtures", str(HERE / "fixtures.jsonl"),
                "--concurrency", "1,2", "--timeout", "30",
            ])
            self.assertEqual(code, 0)

    def test_run_one_request_records_usage_and_ttft(self):
        with FakeServer() as server:
            fixture = {"id": "t", "kind": "reasoning",
                       "messages": [{"role": "user", "content": "average speed?"}],
                       "check": {"type": "contains", "value": "96"}}
            result = bench.run_one_request(server.base_url, "fake-model", fixture, 30)
            self.assertNotIn("error", result)
            self.assertEqual(result["completion_tokens"], 5)
            self.assertEqual(result["cached_prompt_tokens"], 10)
            self.assertIsNotNone(result["ttft_seconds"])
            self.assertIsNotNone(result["first_reasoning_seconds"])
            self.assertTrue(result["checker_pass"])

    def test_compare_mode(self):
        def level(tps, p95):
            return {"concurrency": 2, "wall_seconds": 2.0, "request_count": 3,
                    "error_count": 0, "checker_pass_count": 3,
                    "aggregate_tokens_per_second": tps, "p95_latency_seconds": p95,
                    "requests": [{"fixture_id": f"f{i}", "checker_pass": True,
                                  "completion_tokens": 10} for i in range(3)]}
        sampling = {"temperature": "fixture (default 0.7)", "stream": True, "include_usage": True}
        left = {"schema_version": 1, "engine_label": "strata", "model": "m",
                "sampling": sampling, "levels": [level(50.0, 1.5)]}
        right = {"schema_version": 1, "engine_label": "basalt", "model": "m",
                 "sampling": sampling, "levels": [level(75.0, 1.0)]}
        with tempfile_pair(left, right) as (pa, pb):
            code = bench.main(["--compare", str(pa), str(pb)])
        self.assertEqual(code, 0)


def tempfile_pair(left, right):
    import tempfile

    class Pair:
        def __enter__(self):
            self.dir = tempfile.TemporaryDirectory()
            pa = Path(self.dir.name) / "a.json"
            pb = Path(self.dir.name) / "b.json"
            pa.write_text(json.dumps(left))
            pb.write_text(json.dumps(right))
            return pa, pb

        def __exit__(self, *exc):
            self.dir.cleanup()

    return Pair()


if __name__ == "__main__":
    unittest.main()
