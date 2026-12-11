#!/usr/bin/env python3
"""OpenAI HTTP bridge for the qualified Volta (sm_70) Basalt serve guest.

`basalt-volta --serve` speaks a line protocol on stdin/stdout inside the
isolated V100 guest (GEN/BGEN, T/BT tokens, DONE/BDONE accounting, STOP,
QUIT). Dulche speaks OpenAI HTTP. This bridge sits between them on
127.0.0.1:18763 and owns, fail-closed, the whole Volta custody chain:

  preflight gates (v100-control ready/vfio-pci, thermal guard 75/80/68,
  real sensor telemetry with the fixed 165 W cap, >=20 GiB host RAM,
  guest compute apps limited to ggml-rpc-server/basalt-volta)
  -> pack transport bring-up (host ext4 image, dump-sha256 verified
  against the pinned pack, read-only qemu-nbd on 127.0.0.1:10809,
  guest kernel-NBD read-only mount at /mnt/packtest, plan-pack ADMIT,
  head/mid/tail slice hashes equal to host)
  -> guest serve supervision (exact runbook invocation, conservative
  6144 MiB expert cache, 65536-token context per worker)
  -> OpenAI translation with the model's own Qwen4 chat encoder and
  the tokenizer sections carried inside the pinned .basalt pack
  -> clean teardown (QUIT, guest umount/NBD disconnect/rmmod,
  qemu-nbd stopped, pack image removed; nothing leaked).

The expert cache stays at the conservative 6144 MiB basis: 9216 MiB is
not adopted without a clean cold-start drift run (Owner rule). The
165 W power cap and the 75 C warn / 80 C stop / 68 C HBM thermal guard
are observed and enforced as gates here, never modified.

This module is also importable by engines.py: the same pure gate
validators and constants drive the Dulche launch decision, so the
bridge and the manager can never disagree about admission.
"""

from __future__ import annotations

import argparse
import codecs
import hashlib
import json
import os
import queue
import re
import signal
import socket
import struct
import subprocess
import sys
import threading
import time
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

# --------------------------------------------------------------------------
# Pinned identity (endpoint-descriptor-0755.json, WORKER-RUNBOOK-20261210)
# --------------------------------------------------------------------------

MODEL_ID = "basalt-volta-sm70"
MODEL_ALIAS = "Qwen4-35B-A3B"
SERVICE_NAME = "basalt-volta"
PORT = 18763
CONTEXT_TOKENS = 65536
EXPERT_CACHE_MIB = 6144           # Owner conservative basis; never raised here
DEFAULT_MAX_RUNNING = 2           # BGEN slots; 1 keeps the solo GEN path
PACK_NAME = "Qwen4-35B-A3B-NVFP4.basalt"
PACK_SHA256 = "09bc931b1a7b8e2544fcc2b9d8c567f72e778fd4b4cbad0d7c21f7a74e3d07c0"
PACK_BYTES = 34384266513
SERVE_SHA256 = "2da4995533e8c29f61541e158aec1b9b4743279cf534cfd6e13f6fc99824c4fc"
PARITY_SHA256 = "c89ae3fd51285952f1a55179f2504cfc0ec917f7bcf4c4518c6ba75adc21e63b"
LIB_SHA256 = "0c128452693cf6712ee823126e6f351557d93453d77aef3e2ff3ada058cab86a"
GUEST_LABEL = "immutable-n-perf-devroute2"
GUEST_PACK = "/mnt/packtest/pkg/Qwen4-35B-A3B-NVFP4.basalt"
GUEST_LIBDIR = "/home/v100/strata/lib"
NBD_PORT = 10809
PACK_IMAGE_BYTES = 38 * 1024**3
SENSOR_HOST, SENSOR_PORT = "127.0.0.1", 19109
POWER_CAP_W = 165.0
THERMAL_WARN_C, THERMAL_STOP_C, THERMAL_MEMORY_STOP_C = 75, 80, 68
MIN_AVAILABLE_MIB = 20 * 1024
V100_PCI = "0000:05:00.0"
V100_NAME = "Tesla V100-PCIE-16GB"
DEFAULT_SSH_KEY = "~/Documents/Default Project/vm/id_ed25519"
DEFAULT_WORKDIR = "/tmp/opencode/basalt-volta"
READY_TIMEOUT_S = 900

TOKENIZER_SECTIONS = ("vocab.json", "merges.txt", "token_type.json", "tokenizer.json")


class BridgeError(RuntimeError):
    """Refusal with an HTTP-ready status; messages never echo prompt data."""

    def __init__(self, status, message, kind="server_error"):
        super().__init__(message)
        self.status = status
        self.kind = kind


# --------------------------------------------------------------------------
# Pure fail-closed gate validators (mirrors the custodian predicates in
# drive_perf.py / experimental_guard_check.py; thresholds are never edits,
# they are exact comparisons against the live guard policy).
# --------------------------------------------------------------------------

def validate_guard_doc(doc, now):
    errs = []
    if not isinstance(doc, dict):
        return ["guard doc not a dict"]
    ts = doc.get("ts")
    if not isinstance(ts, (int, float)) or isinstance(ts, bool):
        errs.append("guard ts missing")
    elif abs(now - ts) >= 5:
        errs.append("guard file stale")
    if doc.get("halted") is not False:
        errs.append("guard halted/not False")
    v = (doc.get("devices") or {}).get("v100") or {}
    if v.get("stopped") is not False:
        errs.append("device stopped/not False")
    if v.get("telemetry_ok") is not True:
        errs.append("telemetry_ok not True")
    r = v.get("reading_full") or {}
    if r.get("power_limit_active") != POWER_CAP_W:
        errs.append("guard power_limit_active != 165")
    if r.get("driver_ok") is not True:
        errs.append("guard driver_ok not True")
    if r.get("simulated") is not False:
        errs.append("guard reading simulated")
    tm = r.get("temp_mem")
    if not isinstance(tm, (int, float)) or isinstance(tm, bool):
        errs.append("guard temp_mem missing")
    elif not tm < 67:
        errs.append("guard temp_mem >= 67")
    pol = v.get("thermal_policy") or {}
    if (pol.get("warn_c") != THERMAL_WARN_C or pol.get("stop_c") != THERMAL_STOP_C
            or pol.get("memory_stop_c") != THERMAL_MEMORY_STOP_C):
        errs.append("thermal policy != 75/80/68")
    return errs


def validate_sensor_sample(r, now, idle=False):
    errs = []
    if not isinstance(r, dict):
        return ["sample not a dict"]
    if r.get("driver_ok") is not True:
        errs.append("driver_ok not True")
    if r.get("simulated") is not False:
        errs.append("simulated not False")
    if r.get("name") != V100_NAME:
        errs.append("name mismatch")
    ts = r.get("ts")
    if not isinstance(ts, (int, float)) or isinstance(ts, bool):
        errs.append("ts missing/not numeric")
    elif abs(now - ts) >= 5:
        errs.append(f"stale sample age {now - ts:.1f}s")
    for k in ("temp", "temp_mem", "util"):
        v = r.get(k)
        if not isinstance(v, (int, float)) or isinstance(v, bool):
            errs.append(f"{k} missing/not numeric (fail-closed, never substituted)")
    if errs:
        return errs
    if r.get("power_limit_active") != POWER_CAP_W:
        errs.append("power_limit_active != 165")
    if not r["temp"] < 68:
        errs.append("temp >= 68")
    if not r["temp_mem"] < 67:
        errs.append("temp_mem >= 67")
    if idle:
        if r["util"] != 0:
            errs.append("idle requires util==0")
        if not max(r["temp"], r["temp_mem"]) < 60:
            errs.append("idle requires max(temp,temp_mem)<60")
    return errs


def v100_control_receipt(status):
    """Validate ~/.local/bin/v100-control status JSON. Returns error list."""
    errs = []
    if not isinstance(status, dict):
        return ["v100-control status not a dict"]
    if status.get("ready") is not True:
        errs.append(f"ready={status.get('ready')!r} blockers={status.get('blockers')}")
    if status.get("blockers"):
        errs.append(f"blockers={status.get('blockers')!r}")
    authority = status.get("authority") or {}
    if authority.get("driver") != "vfio-pci":
        errs.append("authority.driver != vfio-pci")
    if authority.get("pci") != V100_PCI:
        errs.append(f"authority.pci != {V100_PCI}")
    if status.get("guest") is not True:
        errs.append("guest is not True")
    if status.get("watchdog") is not True:
        errs.append("watchdog is not True")
    return errs


def _run(argv, timeout=20, check=False, inp=None):
    result = subprocess.run(argv, capture_output=True, text=True, timeout=timeout, input=inp)
    if check and result.returncode:
        raise BridgeError(500, f"command failed ({result.returncode})")
    return result


def sensor_sample(timeout=3):
    with socket.create_connection((SENSOR_HOST, SENSOR_PORT), timeout=timeout) as s:
        s.sendall(b"telemetry\n")
        line = s.makefile("rb").readline(1 << 16)
    return json.loads(line)


def mem_available_mib():
    for line in Path("/proc/meminfo").read_text().splitlines():
        if line.startswith("MemAvailable:"):
            return int(line.split()[1]) // 1024
    raise BridgeError(500, "MemAvailable unavailable")


def preflight(*, home=None, require_guest_idle=True, ssh_runner=None, now=None):
    """Full fail-closed V100 gate. Returns a receipt dict; ok gates launch.

    Deliberately checks the V100 only: the RTX 5080 Dulche endpoint
    (qwen4-35b-a3b-basalt-nvfp4) is expected to run concurrently and is
    never required to be idle for this card.
    """
    home = Path(home or Path.home()).expanduser()
    now = time.time() if now is None else now
    receipt = {"utc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(now)), "errors": []}
    errs = receipt["errors"]
    try:
        out = _run([str(home / ".local/bin/v100-control"), "status"], timeout=20)
        status = json.loads(out.stdout)
        receipt["v100_control"] = {
            "ready": status.get("ready"), "blockers": status.get("blockers"),
            "authority": status.get("authority"), "guest": status.get("guest"),
            "watchdog": status.get("watchdog"),
        }
        errs += [f"v100-control: {e}" for e in v100_control_receipt(status)]
    except Exception as exc:  # fail closed on any doubt
        errs.append(f"v100-control: {exc!r}")
    try:
        doc = json.loads((home / "strata-run/thermal_guard_status.json").read_text())
        receipt["guard_validate"] = validate_guard_doc(doc, now)
        errs += [f"guard: {e}" for e in receipt["guard_validate"]]
        v = ((doc.get("devices") or {}).get("v100") or {})
        receipt["guard_policy"] = v.get("thermal_policy")
        receipt["guard_halted"] = doc.get("halted")
        reading = v.get("reading_full") or {}
        receipt["guard_reading"] = {
            "temp": reading.get("temp"), "temp_mem": reading.get("temp_mem"),
            "power_limit_active": reading.get("power_limit_active"),
        }
    except Exception as exc:
        errs.append(f"guard file: {exc!r}")
    samples = []
    for _ in range(3):
        try:
            samples.append(sensor_sample())
        except Exception as exc:
            errs.append(f"sensor conn: {exc!r}")
            break
        time.sleep(0.3)
    idle = require_guest_idle
    receipt["sensor_validate"] = [validate_sensor_sample(s, now, idle=idle) for s in samples]
    if idle and samples and any(receipt["sensor_validate"]):
        # One drain retry, exactly as the custodian gate does.
        time.sleep(3)
        retry = []
        for _ in range(3):
            try:
                retry.append(sensor_sample())
            except Exception:
                break
            time.sleep(0.3)
        if retry:
            samples = retry
            receipt["sensor_validate"] = [validate_sensor_sample(s, now, idle=True) for s in samples]
            receipt["sensor_drain_retries"] = 1
    for i, v in enumerate(receipt["sensor_validate"]):
        errs += [f"sensor[{i}]: {e}" for e in v]
    if samples:
        last = samples[-1]
        receipt["sensor"] = {
            "temp": last.get("temp"), "temp_mem": last.get("temp_mem"),
            "power_w": last.get("power"), "power_limit_active": last.get("power_limit_active"),
            "util": last.get("util"), "mem_used": last.get("mem_used"),
            "driver_ok": last.get("driver_ok"), "simulated": last.get("simulated"),
        }
    try:
        available = mem_available_mib()
        receipt["host_available_mib"] = available
        if available < MIN_AVAILABLE_MIB:
            errs.append(f"host RAM available {available} MiB < {MIN_AVAILABLE_MIB} MiB floor")
    except BridgeError as exc:
        errs.append(str(exc))
    if require_guest_idle:
        try:
            runner = ssh_runner or (lambda cmd: ssh_guest(config=None, cmd=cmd, timeout=15))
            apps = runner("nvidia-smi --query-compute-apps=pid,process_name --format=csv,noheader")
            apps = [ln.strip() for ln in (apps.stdout if hasattr(apps, "stdout") else apps).splitlines() if ln.strip()]
            receipt["guest_apps"] = apps
            for a in apps:
                if "ggml-rpc-server" not in a and "basalt-volta" not in a:
                    errs.append(f"unexpected guest compute app: {a}")
        except Exception as exc:
            errs.append(f"guest apps check: {exc!r}")
    receipt["ok"] = not errs
    return receipt


# --------------------------------------------------------------------------
# Pack tokenizer: the .basalt pack carries tokenizer/vocab.json +
# tokenizer/merges.txt (byte-level BPE, Qwen2 pre-tokenizer split).
# The bridge tokenizes host-side from those exact sections and proves
# the pack digest before trusting them; basalt-volta --serve takes ids.
# --------------------------------------------------------------------------

_PACK_HEADER = struct.Struct("<8sIIQ40s")
_PACK_ENTRY = struct.Struct("<64sQQ32s16s")
# GPT-2 byte->unicode alphabet (the pack vocab keys are in this alphabet).
def _bytes_to_unicode():
    bs = list(range(ord("!"), ord("~") + 1)) + list(range(ord("¡"), ord("¬") + 1)) + list(range(ord("®"), ord("ÿ") + 1))
    cs = bs[:]
    n = 0
    for b in range(256):
        if b not in bs:
            bs.append(b)
            cs.append(256 + n)
            n += 1
    return {b: chr(c) for b, c in zip(bs, cs)}


_B2U = _bytes_to_unicode()
_U2B = {v: k for k, v in _B2U.items()}

try:  # `regex` (donor serve dependency) gives the exact Qwen2 split.
    import regex as _regexmod

    _PRETOK = _regexmod.compile(r"(?i:'s|'t|'re|'ve|'m|'ll|'d)|[^\r\n\p{L}\p{N}]?\p{L}+|\p{N}{1,3}| ?[^\s\p{L}\p{N}]+[\r\n]*|\s*[\r\n]+|\s+(?!\S)|\s+")
    _pre_tokenize = lambda text: _PRETOK.findall(text)  # noqa: E731
except Exception:  # stdlib fallback: faithful for prose; digit runs capped at 3.
    # Letter branch mirrors `[^\r\n\p{L}\p{N}]?\p{L}+`: one optional prefix
    # char that is punctuation/space/underscore (stdlib \w includes '_').
    _PRETOK_RE = re.compile(r"(?i:'s|'t|'re|'ve|'m|'ll|'d)|(?:[^\w]|_)?[^\W\d_]+| ?\d{1,3}| ?(?:[^\s\w]|_)+[\r\n]*|\s*[\r\n]+|\s+(?!\S)|\s+")
    _pre_tokenize = lambda text: _PRETOK_RE.findall(text)  # noqa: E731


def pack_sections(pack_path):
    """Minimal .basalt v2 section reader (offsets/sizes), no unpacking."""
    with open(pack_path, "rb") as f:
        header = f.read(64 << 10)
    magic, version, _count, _total, _pad = _PACK_HEADER.unpack(header[:_PACK_HEADER.size])
    if magic != b"BASALTMF":
        raise BridgeError(500, "pack is not a .basalt model file")
    sections = {}
    off = _PACK_HEADER.size
    while off + _PACK_ENTRY.size <= len(header):
        raw_name, offset, size, _digest, _pad2 = _PACK_ENTRY.unpack(
            header[off:off + _PACK_ENTRY.size])
        name = raw_name.split(b"\0", 1)[0].decode("utf-8", "replace")
        if not name:
            break
        sections[name] = (offset, size)
        off += _PACK_ENTRY.size
    return sections


def pack_read(pack_path, sections, name):
    offset, size = sections[name]
    with open(pack_path, "rb") as f:
        f.seek(offset)
        data = f.read(size)
    if len(data) != size:
        raise BridgeError(500, "pack section truncated")
    return data


def sha256_file(path, chunk=8 * 1024 * 1024):
    digest = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(chunk), b""):
            digest.update(block)
    return digest.hexdigest()


class PackTokenizer:
    """Byte-level BPE over the pack's own vocab/merges sections."""

    def __init__(self, vocab, merges_text):
        self.vocab = dict(vocab)                       # token string -> id
        self.id_to_token = {i: t for t, i in self.vocab.items()}
        self.ranks = {}
        for line in merges_text.splitlines():
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            parts = line.split(" ")
            if len(parts) == 2:
                self.ranks[(parts[0], parts[1])] = len(self.ranks)
        self._cache = {}
        controls = {"<think>", "</think>", "<tool_call>", "</tool_call>",
                    "<tool_response>", "</tool_response>"}
        self.specials = {t: i for t, i in self.vocab.items()
                         if (t.startswith("<|") and t.endswith("|>")) or t in controls}
        # id classes for output decoding.
        self.think_open = self.vocab.get("<think>")
        self.think_close = self.vocab.get("</think>")
        self.drop_ids = {i for t, i in self.specials.items()
                         if t not in ("<think>", "</think>")}

    @classmethod
    def load(cls, pack_path, expected_sha256=PACK_SHA256):
        path = Path(pack_path)
        if path.is_symlink() or not path.is_file():
            raise BridgeError(500, "pinned pack artifact is unavailable")
        if expected_sha256 and sha256_file(path) != expected_sha256:
            raise BridgeError(500, "pack digest does not match the pinned artifact; refusing to tokenize")
        sections = pack_sections(path)
        for need in ("tokenizer/vocab.json", "tokenizer/merges.txt"):
            if need not in sections:
                raise BridgeError(500, f"pack lacks {need}; refusing to substitute a tokenizer")
        vocab = json.loads(pack_read(path, sections, "tokenizer/vocab.json"))
        merges = pack_read(path, sections, "tokenizer/merges.txt").decode("utf-8")
        return cls(vocab, merges)

    # -- encode ------------------------------------------------------------
    def _bpe_word(self, word):
        cached = self._cache.get(word)
        if cached is not None:
            return cached
        symbols = list(word)
        while len(symbols) > 1:
            best, best_rank = None, None
            for i in range(len(symbols) - 1):
                rank = self.ranks.get((symbols[i], symbols[i + 1]))
                if rank is not None and (best_rank is None or rank < best_rank):
                    best, best_rank = i, rank
            if best is None:
                break
            merged = symbols[best] + symbols[best + 1]
            symbols = symbols[:best] + [merged] + symbols[best + 2:]
        ids = tuple(self.vocab[s] for s in symbols)
        self._cache[word] = ids
        return ids

    def encode_plain(self, text):
        ids = []
        for chunk in _pre_tokenize(text):
            if not chunk:
                continue
            encoded = "".join(_B2U[b] for b in chunk.encode("utf-8"))
            ids.extend(self._bpe_word(encoded))
        return ids

    def encode_specials(self, text):
        """Encode a protocol segment: special strings become their ids."""
        if not self.specials:
            return self.encode_plain(text)
        pattern = re.compile("|".join(re.escape(s) for s in
                                       sorted(self.specials, key=len, reverse=True)))
        ids, pos = [], 0
        for m in pattern.finditer(text):
            if m.start() > pos:
                ids.extend(self.encode_plain(text[pos:m.start()]))
            ids.append(self.specials[m.group()])
            pos = m.end()
        if pos < len(text):
            ids.extend(self.encode_plain(text[pos:]))
        return ids

    def encode_segments(self, segments):
        ids = []
        for text, allow_special in segments:
            if not text:
                continue
            ids.extend(self.encode_specials(text) if allow_special else self.encode_plain(text))
        return ids

    # -- decode ------------------------------------------------------------
    def token_bytes(self, token_id):
        piece = self.id_to_token[token_id]
        return bytes(_U2B[ch] for ch in piece)

    def token_text(self, token_id):
        if token_id in self.specials.values():
            return self.id_to_token[token_id]
        return self.token_bytes(token_id).decode("utf-8", "replace")


class OutputDecoder:
    """Incremental id -> (channel, text) with Qwen4 think split."""

    def __init__(self, tokenizer, in_reasoning):
        self.tok = tokenizer
        self.reasoning = bool(in_reasoning)
        self._decoders = {
            True: codecs.getincrementaldecoder("utf-8")("replace"),
            False: codecs.getincrementaldecoder("utf-8")("replace"),
        }
        self.saw_think = bool(in_reasoning)

    def feed(self, token_id):
        """Returns (channel, delta_text) or (None, "") for control ids."""
        if token_id == self.tok.think_open:
            self.reasoning = True
            self.saw_think = True
            return None, ""
        if token_id == self.tok.think_close:
            self.reasoning = False
            self.saw_think = True
            return None, ""
        if token_id in self.tok.drop_ids:
            return None, ""
        text = self._decoders[self.reasoning].decode(self.tok.token_bytes(token_id))
        return ("reasoning" if self.reasoning else "content"), text

    def flush(self):
        out = {}
        for channel, dec in ((True, self._decoders[True]), (False, self._decoders[False])):
            tail = dec.decode(b"", final=True)
            if tail:
                out["reasoning" if channel else "content"] = tail
        return out


# --------------------------------------------------------------------------
# Chat rendering. Preferred path reuses the donor serve tree's own Qwen4
# encoder (serve/models/qwen4_encoding.py, stdlib-only) when its source
# root is configured; the fallback mirrors that encoder for text-only
# messages so the bridge never depends on an unregistered tree.
# --------------------------------------------------------------------------

_EFFORT_MAP = {(None, None): "high", (None, "off"): "off", (None, "low"): "low",
               (None, "high"): "high", (None, "xhigh"): "xhigh",
               (False, None): "off", (False, "off"): "off", (False, "low"): None,
               (False, "high"): None, (False, "xhigh"): None,
               (True, None): "high", (True, "off"): None,
               (True, "low"): "low", (True, "high"): "high", (True, "xhigh"): "xhigh"}


def _content_text(content):
    if isinstance(content, str):
        return content
    if isinstance(content, list):
        parts = []
        for item in content:
            if isinstance(item, dict) and item.get("type") in ("text", "input_text"):
                parts.append(str(item.get("text", "")))
            else:
                raise BridgeError(400, "this bridge serves text messages only", "invalid_request_error")
        return "".join(parts)
    if content is None:
        return ""
    raise BridgeError(400, "message content must be text", "invalid_request_error")


def _render_fallback(messages, tools, enable_thinking, reasoning_effort,
                     preserve_thinking, add_generation_prompt):
    if reasoning_effort is not None and reasoning_effort not in ("xhigh", "high", "low", "off", "medium"):
        raise BridgeError(400, f"unsupported reasoning effort: {reasoning_effort}", "invalid_request_error")
    effort = _EFFORT_MAP.get((enable_thinking, reasoning_effort if reasoning_effort != "medium" else "high"))
    if (enable_thinking, reasoning_effort) not in _EFFORT_MAP and reasoning_effort != "medium":
        raise BridgeError(400, "unsupported thinking controls", "invalid_request_error")
    segs = []
    if effort:
        segs.append(("<|im_start|>system\n", True))
        segs.append((f"Reasoning effort is set to {effort}.", False))
        segs.append(("<|im_end|>\n", True))
    if tools:
        segs.append(("<|im_start|>system\n", True))
        segs.append(("# Tools\n\nYou have access to the following functions:\n\n<tools>\n"
                     + "\n".join(json.dumps(t, ensure_ascii=False) for t in tools)
                     + "\n</tools>", False))
        segs.append(("<|im_end|>\n", True))
    idx, last_user = 0, -1
    for i, m in enumerate(messages):
        if m.get("role") == "user":
            last_user = i
    while idx < len(messages) and messages[idx].get("role") in ("system", "developer"):
        segs.append(("<|im_start|>system\n", True))
        segs.append((_content_text(messages[idx].get("content")).strip(), False))
        segs.append(("<|im_end|>\n", True))
        idx += 1
    for i in range(idx, len(messages)):
        m = messages[i]
        role = m.get("role")
        if role == "system":
            raise BridgeError(400, "system messages must be at the beginning", "invalid_request_error")
        content = _content_text(m.get("content"))
        if role == "user":
            segs.append(("<|im_start|>user\n", True))
            segs.append((content.strip(), False))
            segs.append(("<|im_end|>\n", True))
        elif role == "assistant":
            segs.append(("<|im_start|>assistant\n", True))
            reasoning = str(m.get("reasoning_content") or "").strip()
            if reasoning and (preserve_thinking or i > last_user):
                segs.append(("<think>\n", True))
                segs.append((reasoning, False))
                segs.append(("\n</think>\n", True))
            else:
                segs.append(("<think></think>", True))
            segs.append((content.strip(), False))
            segs.append(("<|im_end|>\n", True))
        elif role == "tool":
            segs.append(("<|im_start|>user\n", True))
            segs.append(("<tool_response>\n", True))
            segs.append((content.strip(), False))
            segs.append(("\n</tool_response><|im_end|>\n", True))
        else:
            raise BridgeError(400, f"unsupported message role: {role}", "invalid_request_error")
    in_reasoning = False
    if add_generation_prompt:
        segs.append(("<|im_start|>assistant\n", True))
        if effort and effort != "off":
            segs.append(("<think>", True))
            in_reasoning = True
        elif effort == "off":
            segs.append(("<think></think>", True))
        else:
            segs.append(("<think>", True))
            in_reasoning = True
    return segs, in_reasoning


_encoder_cache = {}


def render_chat(messages, *, tools=None, enable_thinking=None, reasoning_effort=None,
                preserve_thinking=True, add_generation_prompt=True, serve_source_root=None):
    """Returns (segments, starts_in_reasoning). Encoder preferred."""
    normalized = list(messages or [])
    if not normalized:
        raise BridgeError(400, "messages must be a non-empty list", "invalid_request_error")
    encoder = None
    if serve_source_root:
        root = str(serve_source_root)
        if root not in _encoder_cache:
            try:
                if root not in sys.path:
                    sys.path.insert(0, root)
                from serve.models.qwen4_encoding import Qwen4ChatEncoder
                _encoder_cache[root] = Qwen4ChatEncoder()
            except Exception:
                _encoder_cache[root] = None
        encoder = _encoder_cache.get(root)
    if encoder is not None:
        try:
            effort_arg = reasoning_effort
            if effort_arg == "medium":
                effort_arg = "high"
            segs = encoder.encode(normalized, tools, add_generation_prompt=add_generation_prompt,
                                  enable_thinking=enable_thinking, reasoning_effort=effort_arg,
                                  preserve_thinking=preserve_thinking)
            segments = [(s.text, bool(s.allow_special)) for s in segs if s.text]
            joined = "".join(t for t, _ in segments)
            return segments, joined.endswith("<think>")
        except BridgeError:
            raise
        except Exception as exc:
            raise BridgeError(400, f"chat encoding refused: {exc}", "invalid_request_error") from exc
    return _render_fallback(normalized, tools, enable_thinking, reasoning_effort,
                            preserve_thinking, add_generation_prompt)


# --------------------------------------------------------------------------
# Guest serve supervision (ssh stdio line protocol)
# --------------------------------------------------------------------------

def ssh_argv(key, remote_cmd):
    return ["ssh", "-o", "StrictHostKeyChecking=no", "-o", "BatchMode=yes",
            "-p", "2222", "-i", key, "v100@127.0.0.1", remote_cmd]


def scp_argv(key, sources, dest):
    return ["scp", "-o", "StrictHostKeyChecking=no", "-P", "2222", "-i", key,
            *sources, dest]


def ssh_guest(*, config=None, cmd, timeout=120, key=None):
    key = key or (str(config["ssh_key"]) if config else str(Path(DEFAULT_SSH_KEY).expanduser()))
    return _run(ssh_argv(key, cmd), timeout=timeout)


def parse_done_line(line):
    f = line.split()
    if len(f) < 6:
        return {}
    try:
        out = {"generated": int(f[1]), "prompt": int(f[2]), "prompt_ms": float(f[3]),
               "decode_ms": float(f[4]), "finish": f[5]}
        if len(f) > 14:
            out["read_n"] = int(f[14])
        out["decode_tok_s"] = round(out["generated"] / (out["decode_ms"] / 1000.0), 3) if out["decode_ms"] > 0 else None
        return out
    except (ValueError, IndexError):
        return {"raw": line}


def parse_bdone_line(line, prompt_ms=None):
    """Parse a BDONE line. Its ms field is the TOTAL window since batch
    admission began (native sm70_batch emit_bdone times from the admit t0,
    i.e. prefill + decode), never a decode-only window like solo DONE.
    Decode-only accounting needs the admission DONE prompt_ms, which the
    supervisor captures; only then is a corrected decode_ms reported."""
    f = line.split()  # BDONE <slot> <generated> <finish> <ms> 0 0 <bt_count>
    try:
        out = {"slot": int(f[1]), "generated": int(f[2]), "finish": f[3],
               "total_ms": float(f[4]), "bt_count": int(f[7]) if len(f) > 7 else None}
        if prompt_ms is not None:
            out["prompt_ms"] = float(prompt_ms)
            out["decode_ms"] = round(out["total_ms"] - float(prompt_ms), 3)
            out["decode_tok_s"] = (round(out["generated"] / (out["decode_ms"] / 1000.0), 3)
                                   if out["decode_ms"] > 0 else None)
        return out
    except (ValueError, IndexError):
        return {"raw": line}


class GenerationTimeout(BridgeError):
    pass


class ServeProcess:
    """Owns one guest basalt-volta --serve over ssh stdio."""

    def __init__(self, config, *, popen_factory=None, log=None):
        self.config = config
        self._popen_factory = popen_factory or subprocess.Popen
        self.log = log or (lambda line: None)
        self.proc = None
        self.ready = False
        self.info = ""
        self._meta = queue.Queue()
        self._solo_q = queue.Queue()
        self._slot_qs = {}
        self._admitting = None
        self._admitting_lock = threading.Lock()
        self._admission_lock = threading.Lock()
        self._send_lock = threading.Lock()
        self._reader = None
        self._eof = threading.Event()

    # -- lifecycle ---------------------------------------------------------
    def guest_serve_command(self):
        cache = int(self.config.get("expert_cache_mib", EXPERT_CACHE_MIB))
        if cache != EXPERT_CACHE_MIB:
            raise BridgeError(500, "expert cache is pinned at the conservative 6144 MiB basis")
        slots = int(self.config.get("max_running", DEFAULT_MAX_RUNNING))
        cmd = ("cd ~/volta0557 && "
               "LD_LIBRARY_PATH=/home/v100/strata/lib stdbuf -oL -eL timeout 14400 "
               f"./{GUEST_LABEL}/basalt-volta --serve {GUEST_PACK} "
               f"--max-context {CONTEXT_TOKENS} --device --expert-cache-mib {cache}")
        if slots > 1:
            cmd += f" --max-running {slots}"
        return cmd

    def start(self, timeout=READY_TIMEOUT_S):
        cmd = self.guest_serve_command()
        argv = ssh_argv(self.config["ssh_key"], cmd)
        self.log(f"launching guest serve: {cmd}")
        self.proc = self._popen_factory(
            argv, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT, text=True, bufsize=1)
        self._reader = threading.Thread(target=self._read_loop, daemon=True)
        self._reader.start()
        deadline = time.time() + timeout
        while time.time() < deadline:
            if self._eof.is_set():
                break
            try:
                line = self._meta.get(timeout=5)
            except queue.Empty:
                if self.proc.poll() is not None:
                    break
                continue
            self.log(f"serve: {line}")
            if line.startswith("INFO"):
                self.info = line
            if line.startswith("READY"):
                self.ready = True
                return True
            if "REFUSE" in line:
                break
        self.ready = False
        return False

    def _read_loop(self):
        try:
            for raw in self.proc.stdout:
                line = raw.rstrip("\n")
                self._route(line)
        except (ValueError, OSError):
            pass
        self._eof.set()
        self._meta.put("<eof>")

    def _route(self, line):
        self.log(f"<- {line[:300]}")
        if line.startswith("BT ") or line.startswith("BDONE ") or line.startswith("BADM "):
            parts = line.split()
            try:
                slot = int(parts[1])
            except (IndexError, ValueError):
                slot = None
            if slot is not None:
                if line.startswith("BADM "):
                    with self._admitting_lock:
                        if self._admitting == slot:
                            self._admitting = None
                self._slot_q(slot).put(line)
                return
        if line.startswith(("T ", "PP ", "DONE ", "P ", "ERR")):
            with self._admitting_lock:
                slot = self._admitting
            if slot is not None:
                self._slot_q(slot).put(line)
            else:
                self._solo_q.put(line)
            return
        self._meta.put(line)

    def _slot_q(self, slot):
        q = self._slot_qs.get(slot)
        if q is None:
            q = self._slot_qs[slot] = queue.Queue()
        return q

    def send(self, line):
        with self._send_lock:
            self.log(f"-> {line[:200]}")
            self.proc.stdin.write(line + "\n")
            self.proc.stdin.flush()

    def alive(self):
        return self.proc is not None and self.proc.poll() is None and not self._eof.is_set()

    def quit(self, timeout=30):
        if self.proc is None or self.proc.poll() is not None:
            return self.proc.poll() if self.proc else None
        try:
            self.send("QUIT")
            self.proc.wait(timeout=timeout)
        except Exception:
            try:
                self.proc.terminate()
                self.proc.wait(timeout=10)
            except Exception:
                try:
                    self.proc.kill()
                except Exception:
                    pass
        return self.proc.poll()

    # -- generation --------------------------------------------------------
    def _collect(self, q, *, on_token, cancel_event=None, timeout=3600, on_badm=None, batch=False):
        """Collect lines for one request; on_token(kind, payload) per token."""
        tokens, logprobs, done, err = [], [], None, None
        admission_prompt_ms = None
        deadline = time.time() + timeout
        while time.time() < deadline:
            if cancel_event is not None and cancel_event.is_set():
                return {"tokens": tokens, "logprobs": logprobs, "done": done,
                        "err": err, "cancelled": True}
            try:
                line = q.get(timeout=2)
            except queue.Empty:
                if not self.alive():
                    err = "serve process exited during generation"
                    break
                continue
            if line.startswith("T "):
                try:
                    tid = int(line.split()[1])
                except (ValueError, IndexError):
                    continue
                tokens.append(tid)
                if on_token:
                    on_token("token", tid)
            elif line.startswith("BT "):
                parts = line.split()
                try:
                    tid = int(parts[2])
                except (ValueError, IndexError):
                    continue
                tokens.append(tid)
                if on_token:
                    on_token("token", tid)
            elif line.startswith("P "):
                # P <id> <logp> <id>:<lp> ...
                parts = line.split()
                entry = {"id": None, "logprob": None, "top": []}
                try:
                    entry["id"] = int(parts[1])
                    entry["logprob"] = float(parts[2])
                    for extra in parts[3:]:
                        tid, _, lp = extra.partition(":")
                        entry["top"].append((int(tid), float(lp)))
                except (ValueError, IndexError):
                    pass
                logprobs.append(entry)
                if on_token:
                    on_token("logprobs", entry)
            elif line.startswith("DONE "):
                # In batch mode an admission DONE (1-token prefill accounting)
                # precedes BADM and is not this request's completion, but its
                # prompt_ms is the prefill share of the BDONE total window.
                if batch:
                    admission_prompt_ms = parse_done_line(line).get("prompt_ms")
                    continue
                done = parse_done_line(line)
                break
            elif line.startswith("BDONE "):
                done = parse_bdone_line(line, prompt_ms=admission_prompt_ms)
                break
            elif line.startswith("ERR"):
                err = line[3:].strip()
                break
            elif line.startswith("BADM ") and on_badm is not None:
                on_badm()
            # PP and other progress lines: accounting only.
        return {"tokens": tokens, "logprobs": logprobs, "done": done, "err": err, "cancelled": False}

    def gen_solo(self, cmdline, *, on_token=None, cancel_event=None):
        self.send(cmdline)
        return self._collect(self._solo_q, on_token=on_token, cancel_event=cancel_event)

    def gen_batch(self, slot, cmdline, *, on_token=None, cancel_event=None):
        # Admissions (prefill + first token) are serialized by the guest ctl
        # lock; mirror that only until BADM so windows then overlap freely.
        lock = self._admission_lock
        lock.acquire()
        released = []
        def release_once():
            if not released:
                released.append(True)
                lock.release()
        with self._admitting_lock:
            self._admitting = slot
        try:
            self.send(cmdline)
            return self._collect(self._slot_q(slot), on_token=on_token,
                                 cancel_event=cancel_event, on_badm=release_once, batch=True)
        finally:
            with self._admitting_lock:
                if self._admitting == slot:
                    self._admitting = None
            release_once()

    def stop(self, slot=None):
        try:
            self.send(f"BSTOP {slot}" if slot is not None else "STOP")
        except Exception:
            pass


class Supervisor:
    """Slot management + generation execution over one ServeProcess."""

    def __init__(self, config, *, serve=None, tokenizer=None, log=None):
        self.config = config
        self.log = log or (lambda line: None)
        self.serve = serve or ServeProcess(config, log=self.log)
        self.tokenizer = tokenizer
        self.slots = int(config.get("max_running", DEFAULT_MAX_RUNNING))
        # LIFO reuse: sequential requests stay on the same slot (slot 0 first),
        # so an identical seeded request reproduces the same stream and warm
        # expert state. The native BGEN sampler mixes the slot into its seed,
        # so FIFO rotation would silently alternately change seeded output.
        # Concurrent requests still draw distinct slots from the pool.
        self._slot_pool = queue.LifoQueue()
        for s in reversed(range(self.slots)):
            self._slot_pool.put(s)
        self._solo_lock = threading.Lock()
        self.last_generation = None

    @property
    def ready(self):
        return bool(getattr(self.serve, "ready", False))

    def start(self):
        return self.serve.start()

    def stop(self):
        return self.serve.quit()

    def generate(self, *, prompt_ids, max_new, params, on_token=None, cancel_event=None):
        cmd = build_gen_command(max_new, params, prompt_ids)
        started = time.time()
        if self.slots <= 1:
            with self._solo_lock:
                slot = 0
                cancel = _CancelRelay(self.serve, None, cancel_event)
                try:
                    result = self.serve.gen_solo(cmd, on_token=on_token,
                                                  cancel_event=cancel.event)
                finally:
                    cancel.finish()
        else:
            slot = self._slot_pool.get()
            try:
                bcmd = build_gen_command(max_new, params, prompt_ids, slot=slot)
                cancel = _CancelRelay(self.serve, slot, cancel_event)
                try:
                    result = self.serve.gen_batch(slot, bcmd, on_token=on_token,
                                                  cancel_event=cancel.event)
                finally:
                    cancel.finish()
            finally:
                self._slot_pool.put(slot)
        result["slot"] = slot
        result["wall_s"] = round(time.time() - started, 3)
        self.last_generation = result
        if result.get("err"):
            raise BridgeError(502, f"guest serve refused the request: {result['err'][:200]}")
        if result.get("done") is None and not result.get("cancelled"):
            raise BridgeError(502, "guest serve ended without a DONE accounting line")
        return result


class _CancelRelay:
    """Polls the caller's cancel event and STOPs the guest exactly once."""

    def __init__(self, serve, slot, external):
        self.serve, self.slot = serve, slot
        self.external = external
        self.event = threading.Event()
        self._stop = threading.Event()
        self._thread = None
        if external is not None:
            self._thread = threading.Thread(target=self._watch, daemon=True)
            self._thread.start()

    def _watch(self):
        while not self._stop.wait(0.1):
            if self.external.is_set() and not self.event.is_set():
                self.event.set()
                self.serve.stop(self.slot)
                return

    def finish(self):
        self._stop.set()
        if self._thread:
            self._thread.join(timeout=1)


def build_gen_command(max_new, params, prompt_ids, slot=None):
    parts = []
    body = ",".join(str(int(i)) for i in prompt_ids)
    if slot is None:
        parts = ["GEN", str(int(max_new))]
    else:
        parts = ["BGEN", str(int(slot)), str(int(max_new))]
    for key in ("temperature", "top_p"):
        if params.get(key) is not None:
            parts.append(f"{key}={float(params[key]):g}")
    if params.get("top_k") is not None:
        parts.append(f"top_k={int(params['top_k'])}")
    if params.get("seed") is not None:
        parts.append(f"seed={int(params['seed'])}")
    if params.get("repetition_penalty") is not None:
        parts.append(f"penalty_repeat={float(params['repetition_penalty']):g}")
    if params.get("frequency_penalty") is not None:
        parts.append(f"penalty_freq={float(params['frequency_penalty']):g}")
    if params.get("presence_penalty") is not None:
        parts.append(f"penalty_present={float(params['presence_penalty']):g}")
    if params.get("logprobs"):
        parts.append("logprobs=1")
    parts.append("clip=1")
    parts.append(body)
    return " ".join(parts)


# --------------------------------------------------------------------------
# Pack transport (host image + qemu-nbd + guest kernel NBD ro mount).
# The guest client is the fixed-newstyle NBD client the custodian
# sessions used (handshake in userspace, then NBD_SET_SOCK legacy
# ioctls hand the request phase to the kernel). Its source is embedded
# so the bridge stages the identical client on every install instead
# of depending on a stray /tmp binary.
# --------------------------------------------------------------------------

NBD_CLIENT_SOURCE = r"""
#define _GNU_SOURCE
#include <arpa/inet.h>
#include <endian.h>
#include <errno.h>
#include <fcntl.h>
#include <linux/nbd.h>
#include <netinet/in.h>
#include <signal.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/socket.h>
#include <sys/types.h>
#include <sys/wait.h>
#include <unistd.h>

static volatile sig_atomic_t stop_now;
static void on_sig(int s) { (void)s; stop_now = 1; }
static int read_full(int fd, void *buf, size_t len) {
    char *p = (char *)buf;
    while (len) {
        ssize_t n = read(fd, p, len);
        if (n < 0) { if (errno == EINTR && !stop_now) continue; return -1; }
        if (!n) return -1;
        p += n; len -= (size_t)n;
    }
    return 0;
}
static int write_full(int fd, const void *buf, size_t len) {
    const char *p = (const char *)buf;
    while (len) {
        ssize_t n = write(fd, p, len);
        if (n < 0) { if (errno == EINTR) continue; return -1; }
        if (!n) return -1;
        p += n; len -= (size_t)n;
    }
    return 0;
}
int main(int argc, char **argv) {
    if (argc != 4) { fprintf(stderr, "usage: nbdmini3 <host> <port> <dev>\n"); return 2; }
    const char *host = argv[1];
    int port = atoi(argv[2]);
    const char *dev = argv[3];
    int sock = socket(AF_INET, SOCK_STREAM, 0);
    if (sock < 0) { perror("socket"); return 1; }
    struct sockaddr_in addr; memset(&addr, 0, sizeof(addr));
    addr.sin_family = AF_INET; addr.sin_port = htons((uint16_t)port);
    if (inet_pton(AF_INET, host, &addr.sin_addr) != 1) {
        fprintf(stderr, "nbdmini3: bad host %s\n", host); return 1;
    }
    if (connect(sock, (struct sockaddr *)&addr, sizeof(addr)) < 0) { perror("connect"); return 1; }
    /* qemu-nbd greeting: NBDMAGIC + INIT_PASSWD + server flags (18 bytes),
       then a u32 client-flags word, then EXPORT_NAME option selection. */
    unsigned char greet[18];
    if (read_full(sock, greet, sizeof(greet)) < 0) { fprintf(stderr, "nbdmini3: greeting read failed\n"); return 1; }
    uint64_t magic; memcpy(&magic, greet, 8); magic = be64toh(magic);
    uint16_t sflags = (uint16_t)((greet[16] << 8) | greet[17]);
    if (magic != 0x4e42444d41474943ULL) { fprintf(stderr, "nbdmini3: bad magic %llx\n", (unsigned long long)magic); return 1; }
    fprintf(stderr, "nbdmini3: greeting ok server_flags=0x%x\n", sflags);
    uint32_t cflags = htonl(1); /* FIXED_NEWSTYLE */
    if (write_full(sock, &cflags, 4) < 0) return 1;
    unsigned char opt[16];
    uint64_t optmagic = htobe64(0x49484156454f5054ULL); memcpy(opt, &optmagic, 8);
    uint32_t otype = htonl(1), olen = htonl(0); /* NBD_OPT_EXPORT_NAME, len 0 */
    memcpy(opt + 8, &otype, 4); memcpy(opt + 12, &olen, 4);
    if (write_full(sock, opt, sizeof(opt)) < 0) return 1;
    unsigned char info[10 + 124];
    if (read_full(sock, info, sizeof(info)) < 0) { fprintf(stderr, "nbdmini3: export read failed\n"); return 1; }
    uint64_t size; memcpy(&size, info, 8); size = be64toh(size);
    uint16_t eflags = (uint16_t)((info[8] << 8) | info[9]);
    fprintf(stderr, "nbdmini3: export size=%llu flagsbytes=%04x%02x%02x\n",
            (unsigned long long)size, eflags, info[8], info[9]);
    int nbd = open(dev, O_RDWR);
    if (nbd < 0) { perror("open nbd"); return 1; }
    unsigned blksize = 4096;
    if (ioctl(nbd, NBD_SET_BLKSIZE, blksize) < 0) { perror("NBD_SET_BLKSIZE"); return 1; }
    if (ioctl(nbd, NBD_SET_SIZE_BLOCKS, (unsigned long)(size / blksize)) < 0) { perror("NBD_SET_SIZE_BLOCKS"); return 1; }
    if (ioctl(nbd, NBD_SET_SOCK, sock) < 0) { perror("NBD_SET_SOCK"); return 1; }
    if (ioctl(nbd, NBD_SET_FLAGS, (unsigned long)NBD_FLAG_READ_ONLY) < 0)
        fprintf(stderr, "nbdmini3: NBD_SET_FLAGS READ_ONLY refused (%s), continuing\n", strerror(errno));
    struct sigaction sa; memset(&sa, 0, sizeof(sa)); sa.sa_handler = on_sig;
    sigaction(SIGTERM, &sa, NULL); sigaction(SIGINT, &sa, NULL);
    pid_t child = fork();
    if (child == 0) { ioctl(nbd, NBD_DO_IT); _exit(0); }
    fprintf(stderr, "nbdmini3: ready %s size=%llu child=%d\n", dev,
            (unsigned long long)size, (int)child);
    fflush(stderr);
    for (;;) {
        int st; pid_t w = waitpid(child, &st, WNOHANG);
        if (w == child) return WIFEXITED(st) ? WEXITSTATUS(st) : 1;
        if (stop_now) {
            ioctl(nbd, NBD_CLEAR_SOCK);
            waitpid(child, &st, 0);
            return 0;
        }
        usleep(100000);
    }
}
"""


class Transport:
    def __init__(self, config, *, runner=None, log=None):
        self.config = config
        self.log = log or (lambda line: None)
        self.workdir = Path(config.get("workdir", DEFAULT_WORKDIR))
        self.image = self.workdir / "packdisk.img"
        self.src = self.workdir / "packsrc"
        self.qemu_pid = None
        self.built_image = False
        self._runner = runner

    def _ssh(self, cmd, timeout=120):
        if self._runner is not None:
            return self._runner(cmd, timeout)
        return ssh_guest(config=self.config, cmd=cmd, timeout=timeout)

    # -- host image + qemu-nbd ---------------------------------------------
    def build_image(self, pack_host):
        self.workdir.mkdir(parents=True, exist_ok=True, mode=0o700)
        if self.image.exists():
            self.image.unlink()
        with open(self.image, "wb") as f:
            f.truncate(PACK_IMAGE_BYTES)
        self.log("transport: mkfs.ext4 + debugfs write (38G image, preserving pack ctime) ...")
        r = _run(["mkfs.ext4", "-q", str(self.image)], timeout=300)
        if r.returncode:
            raise BridgeError(500, "pack image mkfs.ext4 failed")
        r = _run(["debugfs", "-w", "-R", "mkdir pkg", str(self.image)], timeout=60)
        if r.returncode:
            raise BridgeError(500, "pack image debugfs mkdir failed")
        # Write directly from pack_host without os.link() so st_nlink / st_ctime_ns
        # on the shared verified RTX 5080 pack never mutates under concurrent dual-card serving.
        r = _run(
            ["debugfs", "-w", "-R", f"write {pack_host} /pkg/{PACK_NAME}", str(self.image)],
            timeout=900,
        )
        if r.returncode:
            raise BridgeError(500, "pack image debugfs write failed")
        r = _run(["bash", "-c", f'debugfs -R "dump /pkg/{PACK_NAME} /dev/stdout" {self.image} 2>/dev/null | sha256sum'],
                 timeout=600)
        dump_sha = r.stdout.split()[0] if r.stdout.split() else ""
        self.log(f"transport: dump sha256={dump_sha}")
        if dump_sha != PACK_SHA256:
            self.image.unlink(missing_ok=True)
            raise BridgeError(500, "pack image dump digest != pinned pack; refusing transport")
        self.built_image = True
        return dump_sha

    def start_qemu_nbd(self):
        _run(["bash", "-c", f"pkill -f 'qemu-nbd.*{NBD_PORT}' 2>/dev/null; true"], timeout=30)
        log_path = self.workdir / "qemu-nbd-pack.log"
        with open(log_path, "ab") as lf:
            proc = subprocess.Popen(
                ["qemu-nbd", "--persistent", "-r", "-b", "127.0.0.1", "-p", str(NBD_PORT), str(self.image)],
                stdout=lf, stderr=lf, start_new_session=True)
        self.qemu_pid = proc.pid
        (self.workdir / "qemu-nbd.pid").write_text(str(proc.pid))
        time.sleep(2)
        ss = _run(["ss", "-tln"], timeout=30).stdout
        if f":{NBD_PORT}" not in ss:
            raise BridgeError(500, f"qemu-nbd is not listening on {NBD_PORT}")
        self.log(f"transport: qemu-nbd pid={proc.pid} listening :{NBD_PORT}")
        return proc.pid

    def stop_qemu_nbd(self):
        pidfile = self.workdir / "qemu-nbd.pid"
        if pidfile.exists():
            try:
                _run(["kill", str(int(pidfile.read_text().strip()))], timeout=10)
            except Exception:
                pass
        _run(["bash", "-c", f"pkill -f 'qemu-nbd.*{NBD_PORT}' 2>/dev/null; true"], timeout=30)
        self.qemu_pid = None

    # -- guest side ----------------------------------------------------------
    def guest_stage(self, published_dir, *, verify_pinned=True):
        """Stage serve binary (+lib) and compile the NBD client in guest."""
        pub = Path(published_dir)
        for name, pinned in (("basalt-volta", SERVE_SHA256), ("libvolta_cuda.a", LIB_SHA256)):
            f = pub / name
            if not f.is_file() or f.is_symlink():
                raise BridgeError(500, f"published {name} is missing")
            if verify_pinned and sha256_file(f) != pinned:
                raise BridgeError(500, f"published {name} digest != pinned set-n artifact")
        label_dir = f"~/volta0557/{GUEST_LABEL}"
        r = self._ssh(f"mkdir -p {label_dir} && rm -f {label_dir}/basalt-volta "
                      f"{label_dir}/libvolta_cuda.a {label_dir}/nbdmini3 {label_dir}/nbdmini3.c", timeout=30)
        if r.returncode:
            raise BridgeError(500, "guest stage mkdir failed")
        src = self._write_guest_source(label_dir)
        sources = [str(pub / "basalt-volta"), str(pub / "libvolta_cuda.a"), src]
        r = _run(scp_argv(self.config["ssh_key"], sources, f"v100@127.0.0.1:/home/v100/volta0557/{GUEST_LABEL}/"),
                 timeout=300)
        if r.returncode:
            raise BridgeError(500, "guest stage scp failed")
        r = self._ssh(
            f"cd {label_dir} && chmod 555 basalt-volta && chmod 444 libvolta_cuda.a && "
            f"gcc -O2 -pthread -o nbdmini3 nbdmini3.c && chmod 555 nbdmini3 && "
            f"sha256sum basalt-volta libvolta_cuda.a", timeout=180)
        if r.returncode:
            raise BridgeError(500, f"guest stage compile/verify failed: {(r.stderr or r.stdout)[-300:]}")
        got = {}
        for line in r.stdout.splitlines():
            parts = line.split()
            if len(parts) == 2:
                got[parts[1]] = parts[0]
        if got.get("basalt-volta") != SERVE_SHA256 or got.get("libvolta_cuda.a") != LIB_SHA256:
            raise BridgeError(500, "guest staged digests != pinned set-n artifacts")
        self.log(f"transport: staged {GUEST_LABEL} (guest sha256 verified)")
        return got

    def _write_guest_source(self, label_dir):
        tmp = self.workdir / "nbdmini3.c"
        tmp.parent.mkdir(parents=True, exist_ok=True, mode=0o700)
        tmp.write_text(NBD_CLIENT_SOURCE)
        return str(tmp)

    def guest_verify_staged(self):
        r = self._ssh(f"cd ~/volta0557/{GUEST_LABEL} && sha256sum basalt-volta && test -x nbdmini3 && echo CLIENT_OK",
                      timeout=60)
        got = r.stdout.split()[0] if r.stdout.split() else ""
        return got == SERVE_SHA256 and "CLIENT_OK" in r.stdout

    def guest_transport_up(self, *, slots=1, slices=True):
        mounted = self._ssh(
            f"test -f {GUEST_PACK} && echo MOUNTED_OK || echo NO_PACK", timeout=30)
        if "MOUNTED_OK" not in mounted.stdout:
            label_dir = f"~/volta0557/{GUEST_LABEL}"
            r = self._ssh(f"cd {label_dir} && sudo -n mkdir -p /mnt/packtest && "
                          f"sudo -n modprobe nbd max_part=4 && ls -l /dev/nbd0", timeout=60)
            if r.returncode:
                raise BridgeError(500, "guest NBD setup failed")
            r = self._ssh(
                f"cd {label_dir} && (nohup sudo -n ./nbdmini3 10.0.2.2 {NBD_PORT} /dev/nbd0 "
                f"> nbdmini3-pack.log 2>&1 & echo $! > nbdmini3.pid); sleep 3; cat nbdmini3-pack.log; "
                f"sudo -n mount -o ro /dev/nbd0 /mnt/packtest && echo mount_ok; "
                f"ls -lh /mnt/packtest/pkg/ | head -3", timeout=120)
            self.log(f"transport guest mount:\n{r.stdout}")
            if "mount_ok" not in r.stdout:
                raise BridgeError(500, "guest pack mount failed")
        r = self._ssh(
            f"cd ~/volta0557 && LD_LIBRARY_PATH={GUEST_LIBDIR} timeout 120 "
            f"./{GUEST_LABEL}/basalt-volta plan-pack {GUEST_PACK} --context {CONTEXT_TOKENS} "
            f"--workers {int(slots)} --vram-mib 16384 --expert-cache-mib {EXPERT_CACHE_MIB}; "
            f"echo plan_rc=$?", timeout=180)
        self.log(f"transport plan-pack:\n{r.stdout}")
        if "ADMIT" not in r.stdout:
            raise BridgeError(500, "plan-pack did not ADMIT the pack at 6144 MiB / 16384 MiB")
        if slices:
            self._verify_slices()
        return True

    def _verify_slices(self, pack_host=None):
        pack_host = pack_host or self.config.get("pack_host")
        size, n = PACK_BYTES, 8 * 1024 * 1024
        host_slices = {}
        if pack_host:
            with open(pack_host, "rb") as f:
                for name, off in (("head", 0), ("mid", size // 2 - n // 2), ("tail", size - n)):
                    f.seek(off)
                    host_slices[name] = hashlib.sha256(f.read(n)).hexdigest()
        py = ("import hashlib; p=%r; size=%d; n=%d; f=open(p,'rb'); "
              "[print(name, hashlib.sha256((f.seek(off), f.read(n))[1]).hexdigest()) "
              "for name,off in [('head',0),('mid',size//2-n//2),('tail',size-n)]]"
              % (GUEST_PACK, size, n))
        r = self._ssh(f"python3 -c \"{py}\"", timeout=300)
        guest = {}
        for line in r.stdout.splitlines():
            p = line.split()
            if len(p) == 2:
                guest[p[0]] = p[1]
        if len(guest) != 3:
            raise BridgeError(500, "guest slice hash read failed")
        if host_slices and guest != host_slices:
            raise BridgeError(500, "guest slice hashes != host pack slices")
        self.log("transport: slice hashes head/mid/tail verified")

    def guest_transport_down(self):
        r = self._ssh(
            "cd ~/volta0557 2>/dev/null || cd ~; "
            "for d in immutable-*; do [ -f \"$d/nbdmini3.pid\" ] && sudo -n kill $(cat $d/nbdmini3.pid) 2>/dev/null; done; "
            "sudo -n pkill -x nbdmini3 2>/dev/null; sleep 1; "
            "sudo -n umount /mnt/packtest 2>/dev/null; sleep 1; "
            "for d in immutable-*; do [ -f \"$d/nbdmini3.pid\" ] && kill $(cat $d/nbdmini3.pid) 2>/dev/null; done; sleep 2; "
            "lsblk -o NAME,SIZE,TYPE,FSTYPE | grep nbd0 || echo nbd_gone; "
            "sudo -n rmmod nbd 2>/dev/null && echo nbd_unloaded || echo nbd_unload_rc=$?; "
            "nvidia-smi --query-compute-apps=pid,process_name --format=csv,noheader", timeout=120)
        self.log(f"transport-down guest:\n{r.stdout}")
        return r

    def up(self, pack_host, published_dir, *, slots=1):
        if sha256_file(pack_host) != PACK_SHA256:
            raise BridgeError(500, "host pack digest != pinned artifact; refusing transport")
        self.build_image(pack_host)
        self.start_qemu_nbd()
        try:
            if not self.guest_verify_staged():
                self.guest_stage(published_dir)
            self.guest_transport_up(slots=slots)
        except Exception:
            self.down(remove_image=True)
            raise

    def down(self, *, remove_image=True):
        errors = []
        try:
            self.guest_transport_down()
        except Exception as exc:
            errors.append(str(exc))
        try:
            self.stop_qemu_nbd()
        except Exception as exc:
            errors.append(str(exc))
        if remove_image and self.built_image:
            self.image.unlink(missing_ok=True)
            _run(["rm", "-rf", str(self.src)], timeout=120)
            self.built_image = False
        return errors


# --------------------------------------------------------------------------
# OpenAI HTTP layer
# --------------------------------------------------------------------------

def _error_body(message, kind, code=None):
    err = {"message": message, "type": kind}
    if code:
        err["code"] = code
    return {"error": err}


class _StopBuffer:
    """Streaming stop filter: withholds a suffix that may be a stop prefix."""

    def __init__(self, stops):
        self.stops = [s for s in (stops or []) if s]
        self.held = ""
        self.matched = None

    def feed(self, text):
        if not self.stops:
            return text
        buf = self.held + text
        self.held = ""
        for stop in self.stops:
            idx = buf.find(stop)
            if idx >= 0:
                self.matched = stop
                return buf[:idx]
        hold = 0
        for stop in self.stops:
            for k in range(1, min(len(stop), len(buf)) + 1):
                if buf.endswith(stop[:k]):
                    hold = max(hold, k)
        if hold:
            self.held = buf[-hold:]
            return buf[:-hold]
        return buf

    def flush(self):
        tail, self.held = self.held, ""
        return tail


def _sanitize_json_content(text):
    stripped = text.strip()
    if stripped.startswith("```"):
        lines = stripped.splitlines()
        if lines and lines[0].startswith("```"):
            lines = lines[1:]
        if lines and lines[-1].strip().startswith("```"):
            lines = lines[:-1]
        stripped = "\n".join(lines).strip()
    return stripped


def build_completion_payload(supervisor_result, usage_prompt, *, reasoning, content, wants_logprobs, tokenizer):
    done = supervisor_result.get("done") or {}
    finish_raw = str(done.get("finish") or "length")
    finish = "stop" if finish_raw == "stop" else "length"
    message = {"role": "assistant", "content": content}
    if reasoning:
        message["reasoning_content"] = reasoning
    payload = {
        "id": "chatcmpl-" + uuid.uuid4().hex, "object": "chat.completion",
        "created": int(time.time()), "model": MODEL_ID,
        "choices": [{"index": 0, "message": message, "finish_reason": finish}],
        "usage": {"prompt_tokens": int(usage_prompt),
                  "completion_tokens": int(done.get("generated") or len(supervisor_result.get("tokens") or [])),
                  "total_tokens": int(usage_prompt) + int(done.get("generated") or len(supervisor_result.get("tokens") or []))},
    }
    if wants_logprobs:
        payload["choices"][0]["logprobs"] = {
            "content": [_logprob_entry(e, tokenizer) for e in supervisor_result.get("logprobs") or []]
        }
    return payload


def _logprob_entry(entry, tokenizer):
    def one(tid, lp):
        return {"token": tokenizer.token_text(tid), "logprob": float(lp),
                "bytes": list(tokenizer.token_bytes(tid)) if tokenizer else []}
    top = [one(tid, lp) for tid, lp in (entry.get("top") or [])]
    return {**one(entry["id"], entry["logprob"]), "top_logprobs": top}


def make_handler(supervisor, tokenizer, config):
    serve_source_root = config.get("serve_source_root")

    class Handler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"
        server_version = "basalt-volta-bridge"

        def log_message(self, fmt, *args):
            pass

        def _send_json(self, status, body):
            data = json.dumps(body, ensure_ascii=False).encode("utf-8")
            self.send_response(status)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def _send_error_json(self, status, message, kind="server_error"):
            self._send_json(status, _error_body(message, kind))

        def do_GET(self):
            try:
                if self.path == "/health":
                    if supervisor.ready:
                        self._send_json(200, {"status": "ok", "service": SERVICE_NAME, "model": MODEL_ALIAS})
                    else:
                        self._send_json(503, {"status": "loading", "service": SERVICE_NAME, "model": MODEL_ALIAS})
                elif self.path == "/props":
                    self._send_json(200, {"total_slots": supervisor.slots,
                                          "default_generation_settings": {"n_ctx": CONTEXT_TOKENS}})
                elif self.path == "/v1/models":
                    self._send_json(200, {"object": "list", "data": [
                        {"id": MODEL_ID, "object": "model", "created": 0,
                         "owned_by": "dulche", "context_length": CONTEXT_TOKENS},
                        {"id": MODEL_ALIAS, "object": "model", "created": 0,
                         "owned_by": "dulche", "context_length": CONTEXT_TOKENS},
                    ]})
                elif self.path.startswith("/v1/models/"):
                    want = self.path[len("/v1/models/"):]
                    if want in (MODEL_ID, MODEL_ALIAS):
                        self._send_json(200, {"id": want, "object": "model", "created": 0,
                                              "owned_by": "dulche", "context_length": CONTEXT_TOKENS})
                    else:
                        self._send_error_json(404, f"unknown model: {want}", "invalid_request_error")
                else:
                    self._send_error_json(404, "unknown route", "invalid_request_error")
            except (BrokenPipeError, ConnectionResetError):
                pass

        def do_POST(self):
            try:
                length = int(self.headers.get("Content-Length") or 0)
                if length <= 0 or length > 64 * 1024 * 1024:
                    raise BridgeError(400, "request body missing or excessive", "invalid_request_error")
                body = json.loads(self.rfile.read(length))
                if self.path == "/v1/chat/completions":
                    self._chat(body)
                elif self.path == "/tokenize":
                    rendered_ids = tokenizer.encode_specials(str(body.get("content", ""))) \
                        if body.get("parse_special") else tokenizer.encode_plain(str(body.get("content", "")))
                    self._send_json(200, {"tokens": rendered_ids})
                elif self.path == "/apply-template":
                    segs, _ = render_chat(body.get("messages") or [],
                                          tools=body.get("tools"),
                                          enable_thinking=body.get("enable_thinking"),
                                          reasoning_effort=body.get("reasoning_effort"),
                                          serve_source_root=serve_source_root)
                    self._send_json(200, {"prompt": "".join(t for t, _ in segs)})
                else:
                    self._send_error_json(404, "unknown route", "invalid_request_error")
            except BridgeError as exc:
                self._send_error_json(exc.status, str(exc), exc.kind)
            except (BrokenPipeError, ConnectionResetError):
                pass
            except Exception as exc:  # never leak prompt data in errors
                self._send_error_json(500, f"internal bridge error: {type(exc).__name__}")

        def _chat(self, body):
            if not isinstance(body, dict):
                raise BridgeError(400, "request must be an object", "invalid_request_error")
            model = body.get("model")
            if model is not None and model not in (MODEL_ID, MODEL_ALIAS):
                raise BridgeError(404, f"unknown model: {model}", "invalid_request_error")
            messages = body.get("messages")
            if not isinstance(messages, list) or not messages:
                raise BridgeError(400, "messages must be a non-empty list", "invalid_request_error")
            max_new = body.get("max_tokens", body.get("max_completion_tokens", 1024))
            if type(max_new) is not int or max_new < 1:
                raise BridgeError(400, "max_tokens must be a positive integer", "invalid_request_error")
            params = {}
            for key in ("temperature", "top_p", "seed", "repetition_penalty",
                        "frequency_penalty", "presence_penalty"):
                if body.get(key) is not None:
                    params[key] = body[key]
            if params.get("temperature") is not None and not (isinstance(params["temperature"], (int, float)) and params["temperature"] >= 0):
                raise BridgeError(400, "temperature must be >= 0", "invalid_request_error")
            if params.get("top_p") is not None and not (isinstance(params["top_p"], (int, float)) and 0 < params["top_p"] <= 1):
                raise BridgeError(400, "top_p must be in (0, 1]", "invalid_request_error")
            template_kwargs = body.get("chat_template_kwargs") or {}
            enable_thinking = template_kwargs.get("enable_thinking", body.get("enable_thinking"))
            reasoning_effort = body.get("reasoning_effort")
            if reasoning_effort == "none":
                enable_thinking = False
                reasoning_effort = None
            segs, in_reasoning = render_chat(
                messages, tools=body.get("tools"), enable_thinking=enable_thinking,
                reasoning_effort=reasoning_effort,
                preserve_thinking=template_kwargs.get("preserve_thinking", True),
                serve_source_root=serve_source_root)
            prompt_ids = tokenizer.encode_segments(segs)
            if len(prompt_ids) > CONTEXT_TOKENS:
                raise BridgeError(400, "request exceeds the context window: prompt leaves no room to answer; requests are never truncated",
                                  "invalid_request_error")
            max_new = min(max_new, CONTEXT_TOKENS - len(prompt_ids)) or 1
            params["logprobs"] = bool(body.get("logprobs"))
            stream = bool(body.get("stream"))
            include_usage = bool((body.get("stream_options") or {}).get("include_usage"))
            stops = body.get("stop")
            if isinstance(stops, str):
                stops = [stops]
            if stops is not None and (not isinstance(stops, list)
                                      or not all(isinstance(s, str) for s in stops)):
                raise BridgeError(400, "stop must be a string or list of strings", "invalid_request_error")
            response_format = body.get("response_format") or {}
            json_mode = response_format.get("type") == "json_object"
            decoder = OutputDecoder(tokenizer, in_reasoning)
            if stream:
                self._chat_stream(prompt_ids, max_new, params, decoder, stops,
                                  include_usage, json_mode, body)
            else:
                self._collect(prompt_ids, max_new, params, decoder, stops, json_mode)

        def _collect(self, prompt_ids, max_new, params, decoder, stops, json_mode):
            collected = {"reasoning": "", "content": ""}
            stop_hit = threading.Event()

            def on_token(kind, payload):
                if kind != "token":
                    return
                channel, text = decoder.feed(payload)
                if channel and text:
                    collected[channel] += text
                    for stop in (stops or []):
                        if stop and stop in collected[channel]:
                            stop_hit.set()

            result = supervisor.generate(prompt_ids=prompt_ids, max_new=max_new,
                                         params=params, on_token=on_token,
                                         cancel_event=stop_hit if stops else None)
            tail = decoder.flush()
            for channel, text in tail.items():
                collected[channel] += text
            if stops:
                for channel in ("content", "reasoning"):
                    for stop in stops:
                        idx = collected[channel].find(stop) if stop else -1
                        if idx >= 0:
                            collected[channel] = collected[channel][:idx]
            content = collected["content"]
            if json_mode:
                content = _sanitize_json_content(content)
            payload = build_completion_payload(result, len(prompt_ids),
                                               reasoning=collected["reasoning"], content=content,
                                               wants_logprobs=bool(params.get("logprobs")),
                                               tokenizer=tokenizer)
            if stop_hit.is_set():
                payload["choices"][0]["finish_reason"] = "stop"
            self._send_json(200, payload)
            return result

        def _chat_stream(self, prompt_ids, max_new, params, decoder, stops,
                         include_usage, json_mode, body):
            self.send_response(200)
            self.send_header("Content-Type", "text/event-stream")
            self.send_header("Cache-Control", "no-cache")
            self.send_header("Connection", "close")
            self.end_headers()
            cid = "chatcmpl-" + uuid.uuid4().hex
            created = int(time.time())
            wants_logprobs = bool(params.get("logprobs"))
            buffers = {"reasoning": _StopBuffer(stops), "content": _StopBuffer(stops)}
            state = {"stopped": None, "generated": 0, "saw_think": decoder.saw_think}

            def emit(delta, finish=None, usage=None, logprobs_entry=None):
                choice = {"index": 0, "delta": delta, "finish_reason": finish}
                if logprobs_entry is not None:
                    choice["logprobs"] = {"content": [logprobs_entry]}
                chunk = {"id": cid, "object": "chat.completion.chunk", "created": created,
                         "model": MODEL_ID, "choices": [choice]}
                if usage is not None:
                    chunk["usage"] = usage
                data = f"data: {json.dumps(chunk, ensure_ascii=False)}\n\n".encode("utf-8")
                self.wfile.write(data)
                self.wfile.flush()

            def emit_text(channel, text):
                if not text:
                    return
                delta = {"reasoning_content": text} if channel == "reasoning" else {"content": text}
                emit(delta)

            emit({"role": "assistant", "content": ""})
            cancel = threading.Event()

            def on_token(kind, payload):
                if kind == "logprobs":
                    if wants_logprobs and state["stopped"] is None:
                        emit({}, logprobs_entry=_logprob_entry(payload, tokenizer))
                    return
                if state["stopped"] is not None:
                    return
                state["generated"] += 1
                channel, text = decoder.feed(payload)
                if not channel or not text:
                    return
                buf = buffers[channel]
                emit_text(channel, buf.feed(text))
                if buf.matched is not None:
                    state["stopped"] = buf.matched
                    cancel.set()

            result = None
            try:
                result = supervisor.generate(prompt_ids=prompt_ids, max_new=max_new,
                                             params=params, on_token=on_token,
                                             cancel_event=cancel)
            except BridgeError as exc:
                # Headers (and possibly chunks) are already gone; close the
                # stream truthfully instead of emitting a second response.
                self.log_message("stream generation failed: %s", exc)
                emit({}, finish="stop")
                self.wfile.write(b"data: [DONE]\n\n")
                self.wfile.flush()
                return None
            tail = decoder.flush()
            for channel, text in tail.items():
                if state["stopped"] is None and text:
                    emit_text(channel, buffers[channel].feed(text))
            if state["stopped"] is None:
                for channel in ("reasoning", "content"):
                    emit_text(channel, buffers[channel].flush())
            done = result.get("done") or {}
            finish_raw = str(done.get("finish") or "length")
            finish = "stop" if (finish_raw == "stop" or state["stopped"] is not None) else "length"
            usage = None
            if include_usage:
                generated = int(done.get("generated") or state["generated"])
                usage = {"prompt_tokens": len(prompt_ids), "completion_tokens": generated,
                         "total_tokens": len(prompt_ids) + generated}
            emit({}, finish=finish, usage=usage)
            self.wfile.write(b"data: [DONE]\n\n")
            self.wfile.flush()
            return result

    return Handler


def run_bridge(config, *, log=None):
    transport = Transport(config, log=log)
    supervisor = None
    server = None
    state = {"stopped": False}

    def shutdown(signum=None, frame=None):
        if state["stopped"]:
            return
        state["stopped"] = True
        if server is not None:
            threading.Thread(target=server.shutdown, daemon=True).start()

    def logline(line):
        if log:
            log(line)

    try:
        receipt = preflight(home=config.get("home"))
        logline(f"preflight ok={receipt['ok']} errors={receipt['errors']}")
        if not receipt["ok"] and not config.get("skip_preflight"):
            raise BridgeError(500, "V100 preflight gate refused launch: " + "; ".join(receipt["errors"][:4]))
        if config.get("manage_transport", True):
            transport.up(config["pack_host"], config["published_dir"],
                         slots=int(config.get("max_running", DEFAULT_MAX_RUNNING)))
        tokenizer = PackTokenizer.load(config["pack_host"])
        supervisor = Supervisor(config, log=logline)
        supervisor.tokenizer = tokenizer
        if not supervisor.start():
            raise BridgeError(500, "guest basalt-volta --serve did not reach READY; see bridge log")
        logline(f"serve ready: {supervisor.serve.info}")
        handler = make_handler(supervisor, tokenizer, config)
        server = ThreadingHTTPServer(("127.0.0.1", int(config.get("port", PORT))), handler)
        server.daemon_threads = True
        signal.signal(signal.SIGTERM, shutdown)
        signal.signal(signal.SIGINT, shutdown)
        logline(f"basalt-volta bridge listening on 127.0.0.1:{config.get('port', PORT)}")
        try:
            server.serve_forever(poll_interval=0.25)
        finally:
            server.server_close()
    finally:
        if supervisor is not None:
            try:
                supervisor.stop()
            except Exception:
                pass
        if config.get("manage_transport", True):
            try:
                transport.down()
            except Exception:
                pass
    return 0


# --------------------------------------------------------------------------
# CLI
# --------------------------------------------------------------------------

def _load_config(path):
    if not path:
        return {}
    return json.loads(Path(path).read_text())


def main(argv=None):
    parser = argparse.ArgumentParser(description="Basalt Volta sm_70 OpenAI bridge")
    sub = parser.add_subparsers(dest="cmd", required=True)

    def add_common(p):
        p.add_argument("--config", help="owned bridge config JSON (Dulche-written)")
        p.add_argument("--pack", help="host .basalt pack path")
        p.add_argument("--published-dir", help="set-n published dir (basalt-volta, libvolta_cuda.a)")
        p.add_argument("--port", type=int, default=None)
        p.add_argument("--expert-cache-mib", type=int, default=None)
        p.add_argument("--max-running", type=int, default=None)
        p.add_argument("--serve-source", dest="serve_source_root", default=None,
                       help="basalt source root carrying serve/models/qwen4_encoding.py")
        p.add_argument("--ssh-key", default=None)
        p.add_argument("--workdir", default=None)
        p.add_argument("--skip-preflight", action="store_true",
                       help="development only: skip V100 gates (refused in Dulche launch configs)")

    p_serve = sub.add_parser("serve")
    add_common(p_serve)
    p_pre = sub.add_parser("preflight")
    add_common(p_pre)
    p_up = sub.add_parser("transport-up")
    add_common(p_up)
    p_down = sub.add_parser("transport-down")
    add_common(p_down)
    p_stage = sub.add_parser("stage")
    add_common(p_stage)

    args = parser.parse_args(argv)
    config = _load_config(getattr(args, "config", None))

    def override(key, value, cfg_key=None):
        if value is not None:
            config[cfg_key or key] = value

    override("pack", args.pack, "pack_host")
    override("published_dir", args.published_dir)
    override("port", args.port)
    override("expert_cache_mib", args.expert_cache_mib)
    override("max_running", args.max_running)
    override("serve_source_root", args.serve_source_root)
    override("ssh_key", args.ssh_key)
    override("workdir", args.workdir)
    if args.skip_preflight:
        config["skip_preflight"] = True
    config.setdefault("port", PORT)
    config.setdefault("expert_cache_mib", EXPERT_CACHE_MIB)
    config.setdefault("max_running", DEFAULT_MAX_RUNNING)
    config.setdefault("workdir", DEFAULT_WORKDIR)
    config.setdefault("pack_host", str(Path.home() / ".local/state/9to1-basalt-qualification-20261209/downloads" / PACK_NAME))
    config.setdefault("published_dir", str(Path.home() / ".local/state/9to1-basalt-volta-20261209/published-20261210n-perf-devroute2"))
    config.setdefault("ssh_key", str(Path(DEFAULT_SSH_KEY).expanduser()))

    def log(line):
        print(f"[basalt-volta-bridge] {line}", flush=True)

    if args.cmd == "preflight":
        receipt = preflight(home=config.get("home"))
        print(json.dumps(receipt, indent=2))
        return 0 if receipt["ok"] else 1
    if args.cmd == "stage":
        transport = Transport(config, log=log)
        transport.guest_stage(config["published_dir"])
        return 0
    if args.cmd == "transport-up":
        transport = Transport(config, log=log)
        transport.up(config["pack_host"], config["published_dir"],
                     slots=int(config.get("max_running", DEFAULT_MAX_RUNNING)))
        log("transport up")
        return 0
    if args.cmd == "transport-down":
        transport = Transport(config, log=log)
        transport.built_image = transport.image.exists()
        errors = transport.down()
        print(json.dumps({"transport_down_errors": errors}))
        return 1 if errors else 0
    return run_bridge(config, log=log)


if __name__ == "__main__":
    raise SystemExit(main())
