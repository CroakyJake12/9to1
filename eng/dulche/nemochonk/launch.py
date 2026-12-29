"""Translate the pinned Thunder IQ3_S profile for Strata's NCX engine."""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import runpy
import sys
from typing import NamedTuple

HOME = Path.home()
ROOT = HOME / ".local/state/9to1/dulche/engines"
SERVICE = HOME / ".local/share/9to1/dulche-service/current"
COMPONENTS = HOME / ".local/share/strata/components"
CONTROL = COMPONENTS / "control/0.1.96"
ENGINE = COMPONENTS / "shapes/nemochonk/engine/0.1.96-linux-x86_64-cuda-cuda13"
PYTHON = CONTROL / "python/bin/python3.12"


class PinnedCandidateDescriptor(NamedTuple):
    """Immutable candidate asset pins, not an installed runtime or admission receipt."""

    model_id: str
    pack_name: str
    pack_bytes: int
    pack_sha256: str
    engine_manifest_sha256: str
    tokenizer_pins: tuple[tuple[str, str], ...]
    control_pins: tuple[tuple[str, str], ...]

    def matches_pack_name(self, observed: str) -> bool:
        return observed == self.pack_name

    def matches_pack_size(self, observed: int) -> bool:
        return observed == self.pack_bytes

    def matches_pack_sha256(self, observed: str) -> bool:
        return observed == self.pack_sha256

    def matches_engine_manifest_sha256(self, observed: str) -> bool:
        return observed == self.engine_manifest_sha256


PINNED_CANDIDATE = PinnedCandidateDescriptor(
    model_id="mistral-5-nano-gsq-iq3-s",
    pack_name="NemoChonk-Nano-95B-A7B-Preview-GSQ-RCO-IQ3_S.gguf",
    pack_bytes=39965122144,
    pack_sha256="39f1a2f2c07d827973a198e65a7ede995d5e137cf6562e0012c11c0c21276409",
    engine_manifest_sha256="fb063ab5fb1bf69c88d562d40a9f470845aee6a42feb2299efeb8d93f8063f23",
    tokenizer_pins=(
        ("chat_template.jinja", "e4e23e1b23855c04f60e1b70371cf91e6d1f925e7e720b816a5df4ec5bcbf093"),
        ("merges.txt", "fbb29af5ffc68022ec99acc73d194c4e446d2e8e8942d278c257888a025f6761"),
        ("token_type.json", "cf1535b8654973dc25d79657adcdddc5af657d9d0181eb75bea958a1fcf1246a"),
        ("tokenizer.json", "7ba85d372ad0faf4ac0ddbe1c3d9ca524d9fb1c9ada33b33d2677cb185cf52e9"),
        ("vocab.json", "d672caf0307106d7679a72eeb3dc4b2ed97fbaacd773029725f8e8271a0ebf16"),
    ),
    control_pins=(
        ("serve/server.py", "fcdfdf92f283631ed0a1d45506085e4f5b51239c9e7ec7efbea267fc44ae45d1"),
        ("serve/nemochonk_kind.py", "b57984c4b00a0c69678b4f2770b32395a18f75fd4403092b8709405c98f4f948"),
    ),
)

# Preserve the existing installer/launcher metadata names.
MODEL = PINNED_CANDIDATE.model_id
PACK = PINNED_CANDIDATE.pack_name
PACK_BYTES = PINNED_CANDIDATE.pack_bytes
PACK_SHA = PINNED_CANDIDATE.pack_sha256
ENGINE_SHA = PINNED_CANDIDATE.engine_manifest_sha256
TOKENIZER = dict(PINNED_CANDIDATE.tokenizer_pins)


def check(condition, message):
    if not condition:
        raise RuntimeError(message)


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def identity(path):
    st = path.stat()
    return [st.st_dev, st.st_ino, st.st_size, st.st_mtime_ns, st.st_ctime_ns]


def verify_assets(pack, previous=None):
    candidate = PINNED_CANDIDATE
    check(candidate.matches_pack_name(pack.name) and pack.is_file()
          and candidate.matches_pack_size(pack.stat().st_size),
          "Choose the complete GSQ-RCO IQ3_S pack")
    receipt = identity(pack)
    # Reuse only a digest bound to the exact registered inode and both timestamps.
    if previous != receipt:
        check(candidate.matches_pack_sha256(sha(pack)) and identity(pack) == receipt,
              "IQ3_S verification failed")
    manifest = ENGINE / "engine-component.json"
    check(candidate.matches_engine_manifest_sha256(sha(manifest)), "Strata CUDA engine manifest changed")
    for row in json.loads(manifest.read_bytes())["files"]:
        path = ENGINE / row["path"]
        check(path.stat().st_size == row["bytes"] and sha(path) == row["sha256"],
              "Strata CUDA component changed")
    for name, digest in candidate.tokenizer_pins:
        check(sha(pack.parent / "tokenizer-serve" / name) == digest, "IQ3_S tokenizer changed")
    check(all(sha(CONTROL / name) == digest for name, digest in candidate.control_pins),
          "Strata control component changed")
    return receipt


def start():
    target = Path(__file__).resolve()
    directory = target.parent
    sys.path.insert(0, str(SERVICE.resolve(strict=True)))
    from engine_profiles import atomic_json
    from managed_serving import ManagedServing
    from managed_guards import ManagedGuardAdmission, _snapshot, _rtx_identity
    from pooled_runtime import (RTX_UUID, capture_display, claim_devices, host_compute_allocations,
                                nvml_snapshot)
    owner = ManagedServing(ROOT)
    profile, cfg = owner._profile(MODEL)
    pack = Path(owner._arg(cfg, "--native"))
    context = owner._arg(cfg, "--max-context")
    workers = cfg["cpu_experts"]
    check(profile["launcher"] == str(target) and cfg["exe"] == str(ENGINE / "strata-nemochonk")
          and cfg["env"] == {"CUDA_VISIBLE_DEVICES": RTX_UUID} and workers in (0, 4, 8, 12, 16, 20)
          and cfg["args"] == ["--native", str(pack), "--max-context", "32768"] and pack.is_absolute()
          and Path(sys.executable).resolve() == PYTHON.resolve(), "Invalid NCX launch profile")
    with claim_devices(("rtx5080",)):
        verify_assets(pack, cfg["pack_identity"])
        plan, = ManagedGuardAdmission(ROOT).validate(profile)
        _rtx_identity(_snapshot(plan["config"]), RTX_UUID)
        display = capture_display()
        gpu = nvml_snapshot(RTX_UUID, 4)
        check(not host_compute_allocations(gpu["allocations"], display_pin=display),
              "The RTX is already serving another compute workload")
        available_kib = next(int(line.split()[1]) for line in Path("/proc/meminfo").read_text().splitlines()
                             if line.startswith("MemAvailable:"))
        check(available_kib >= 52 * 1024**2 and gpu["memory"]["mem_free"] >= 9 * 1024**3,
              "IQ3_S needs 52 GiB available RAM and 9 GiB free GPU memory")
        # NCX has one decoder. Keep the reusable prefix in that slot, leave
        # queueing to Dulche and cap the pinned expert store independently.
        # Strata subtracts allocations on the card from the whole-card cap.
        # Budget at least 3 GiB for the desktop, plus driver overhead.
        vram = min(gpu["memory"]["mem_total"] / 1024**3 - 3.5,
                   gpu["memory"]["mem_used"] / 1024**3 + 6.0)
        options = ["--vram-gib", f"{vram:.2f}", "--ram-gib", "36", "--prefix-cache", "1"]
        if workers:
            options += ["--cpu-experts", str(workers)]
        launch = {"exe": cfg["exe"], "arch": "nemochonk", "family": "nemochonk", "backend": "cuda",
                  "model_name": MODEL, "api_key": cfg["api_key"], "cwd": str(CONTROL),
                  "args": ["--model", str(pack), "--ctx", context], "user_args": options,
                  "env": cfg["env"], "drafting": "off", "gpu": 0,
                  "tokenizer": str(pack.parent / "tokenizer-serve"), "log": "/dev/null"}
        config = directory / "native.json"
        atomic_json(config, launch)
        owner._unchanged_profile(MODEL, profile, cfg)
        os.chdir(CONTROL)
        sys.path[0] = str(CONTROL)
        for name in list(os.environ):
            if name.startswith("STRATA_"):
                del os.environ[name]
        os.environ["STRATA_KEEP_LEFTOVERS"] = "1"
        os.environ.update(cfg["env"])
        os.environ["LD_LIBRARY_PATH"] = str(ENGINE)
        sys.argv = ["serve.server", "--engine", "strata", "--config", str(config),
                    "--host", cfg["host"], "--port", str(cfg["port"]),
                    "--ready-file", profile["ready_file"], "--max-queue", "2", "--offline"]
        # Keep the same main PID and the exclusive lease through server shutdown.
        runpy.run_module("serve.server", run_name="__main__")


if __name__ == "__main__":
    try:
        start()
    except BaseException as error:
        # Save only the exception type and call sites, never argv, prompts,
        # native stderr or configuration values.
        import traceback
        if not isinstance(error, SystemExit) or error.code:
            frames = traceback.extract_tb(error.__traceback__)
            path = Path(__file__).resolve().parent / "failure.json"
            path.write_text(json.dumps({"type": type(error).__name__,
                                        "frames": [(Path(f.filename).name, f.lineno) for f in frames]}))
        raise
