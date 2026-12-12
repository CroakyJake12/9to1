"""Discover installed engine artifacts. Only saved Strata profiles may describe executables."""

from __future__ import annotations

import json
import os
from pathlib import Path
import re
import tempfile
import secrets
import hashlib

PRIMARY = "qwen3.8-flash-next-unsloth-ud-iq4_xs"
INKLING = "inkling-2-mini-strata-sq-10"
INKLING_POOL = "inkling-2-mini-pooled-5080-v100"
V100 = "qwen3.8-27b-v100"
CPU = "qwen3.8-27b-cpu"
BASALT = "qwen4-35b-a3b-basalt-nvfp4"
GPU_RTX = "RTX 5080"
GPU_V100 = "Tesla V100"
GPU_POOL = "RTX 5080 + Tesla V100"
CONTROL_MOUNT = re.compile(r"^/tmp/\.mount_Strata[^/]+/usr/lib/Strata/control(?=/|$)")


class EngineError(RuntimeError):
    """An actionable runtime refusal, safe to display to a local client."""


class EngineHTTPError(EngineError):
    """Retain the endpoint's refusal status without copying private response data."""

    def __init__(self, status, message="Inference request failed"):
        self.status = status
        super().__init__(f"{message} (HTTP {status})")


class EngineBusy(EngineError):
    """Temporary resource contention. The requester may retry after a cooldown."""


def atomic_json(path, value):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True, mode=0o700)
    fd, tmp = tempfile.mkstemp(dir=path.parent, prefix="." + path.name + "-")
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as handle:
            json.dump(value, handle, indent=2)
            handle.flush()
            os.fsync(handle.fileno())
        os.replace(tmp, path)
    finally:
        Path(tmp).unlink(missing_ok=True)


def load_json(path):
    return json.loads(Path(path).read_text())


def native_config_identity(config):
    """Identify the exact source choices, excluding ephemeral log/authentication fields."""
    value = {k: v for k, v in config.items() if k not in ("log", "api_key")}
    return hashlib.sha256(json.dumps(value, sort_keys=True, separators=(",", ":"),
                                     allow_nan=False).encode()).hexdigest()


def native_tuning_path(state_dir, model_id):
    key = hashlib.sha256(model_id.encode()).hexdigest()[:32]
    return Path(state_dir) / ("native-tuning-" + key + ".json")


def validate_native_tuning(config, settings):
    """Only exact-answer performance choices may overlay a protected source profile.

    Model files, adapter, context, KV precision, reserve floors, device placement,
    drafting and existing environment guards are deliberately outside this contract.
    """
    if not isinstance(settings, dict) or set(settings) - {"args", "env", "per_request"}:
        raise EngineError("Invalid native optimisation settings")
    args, env = settings.get("args", {}), settings.get("env", {})
    if not isinstance(args, dict) or not isinstance(env, dict) or settings.get("per_request"):
        raise EngineError("This serving route cannot apply per-request tuning presets")
    permitted = {"--kv-resident", "--prefill", "--pool-workers", "--host-core",
                 "--trim-stage-weights", "--kv-grow"}
    if set(args) - permitted or set(env) - {"STRATA_PIN_BY_NEED"}:
        raise EngineError("Optimisation attempted to change a protected or unsupported choice")
    original = config.get("args", [])
    if not isinstance(original, list) or not all(isinstance(x, str) for x in original):
        raise EngineError("Native source arguments must be strings")
    try:
        context = int(original[original.index("--max-context") + 1])
    except (ValueError, IndexError) as exc:
        raise EngineError("Native source has no explicit context length") from exc
    for flag, value in args.items():
        if flag in config.get("user_args", []):
            raise EngineError("Optimisation conflicts with an explicit user argument: " + flag)
        if flag in ("--trim-stage-weights", "--kv-grow"):
            valid = value is True
        elif flag == "--kv-resident":
            valid = type(value) is int and 512 <= value <= context
        elif flag == "--pool-workers":
            valid = type(value) is int and 1 <= value <= min(256, os.cpu_count() or 1)
        elif flag == "--host-core":
            valid = value == "last" or type(value) is int and 0 <= value < (os.cpu_count() or 1)
        else:
            valid = (type(value) is int and 1 <= value <= context or
                     isinstance(value, str) and re.fullmatch(r"auto(?::[1-9][0-9]{0,6})?", value)
                     and (":" not in value or int(value.split(":")[1]) <= context))
        if not valid:
            raise EngineError("Invalid optimisation value for " + flag)
    for key, value in env.items():
        if value not in ("0", "1") or key in config.get("env", {}) and config["env"][key] != value:
            raise EngineError("Optimisation cannot overwrite an existing environment guard")
    return {"args": dict(args), "env": dict(env), "per_request": {}}


def apply_native_tuning(state_dir, model_id, runtime, *, source_config=None):
    """Apply a validated Dulche overlay without editing the user's saved source."""
    path = native_tuning_path(state_dir, model_id)
    if not path.exists():
        return runtime
    if path.is_symlink() or path.stat().st_uid != os.getuid() or path.stat().st_mode & 0o077:
        raise EngineError("Native optimisation receipt must be a private owned file")
    receipt = load_json(path)
    if receipt.get("state") != "active":
        return runtime
    source = source_config if source_config is not None else runtime
    if receipt.get("model") != model_id or receipt.get("base_identity") != native_config_identity(source):
        raise EngineError("The saved optimisation belongs to a different source configuration; restore it first")
    settings = validate_native_tuning(source, receipt.get("settings"))
    result = {**runtime, "args": list(runtime["args"]), "env": dict(runtime.get("env", {}))}
    boolean = {"--trim-stage-weights", "--kv-grow"}
    for flag, value in settings["args"].items():
        while flag in result["args"]:
            index = result["args"].index(flag)
            del result["args"][index:index + (1 if flag in boolean else 2)]
        result["args"].append(flag)
        if flag not in boolean:
            result["args"].append(str(value))
    result["env"].update(settings["env"])
    return result


def local_data():
    return Path(os.environ.get("XDG_DATA_HOME", Path.home() / ".local/share"))


def strata_home():
    return local_data() / "strata"


def find_native_profile():
    root = Path.home() / ".strata/data/native-instances"
    for path in sorted(
        root.glob("*.json"), key=lambda p: p.stat().st_mtime_ns, reverse=True
    ):
        if path.is_symlink() or path.stat().st_uid != os.getuid():
            continue
        try:
            cfg = load_json(path)
        except (OSError, ValueError):
            continue
        if (
            cfg.get("model_name") == PRIMARY
            and cfg.get("exe") == "component:strata-engine"
        ):
            return path, cfg
    raise EngineError(
        "The saved primary Strata profile is unavailable; open the installed Strata model configuration."
    )


def prepare_native(state_dir):
    source, cfg = find_native_profile()
    controls = strata_home() / "components/control"
    active = load_json(controls / "active.json")
    control = (controls / active["folder"]).resolve()
    if control.parent != controls.resolve():
        raise EngineError("Invalid installed Strata control directory")
    interpreter = control / "python/bin/python3.12"
    engine = Path(cfg["vision"]["exe"]).resolve().with_name("strata")
    engine_root = (strata_home() / "components/engine").resolve()
    if (
        engine_root not in engine.parents
        or not engine.is_file()
        or not interpreter.is_file()
    ):
        raise EngineError(
            "The saved Strata engine or its installed Python runtime is missing"
        )
    if cfg.get("gpu") != 0 or cfg.get("host") != "127.0.0.1" or not cfg.get("api_key"):
        raise EngineError(
            "The saved preferred profile must identify its loopback host, GPU and authentication"
        )

    # Resolve the paths formerly inside the desktop AppImage to identical installed control assets.
    # All generation, vision, reserve, KV, context, expert, and drafting choices remain in the saved profile.
    def relocate(item):
        if isinstance(item, dict):
            return {k: relocate(v) for k, v in item.items()}
        if isinstance(item, list):
            return [relocate(v) for v in item]
        return CONTROL_MOUNT.sub(str(control), item) if isinstance(item, str) else item

    runtime = relocate(cfg)
    runtime["exe"] = str(engine)
    runtime["lib_dirs"] = list(
        dict.fromkeys([str(engine.parent), *runtime.get("lib_dirs", [])])
    )
    runtime["log"] = str(state_dir / "strata-runtime.log")
    args = runtime["args"]
    for flag in ("--pack", "--native", "--expert-profile", "--mtp"):
        if flag not in args or not Path(args[args.index(flag) + 1]).exists():
            raise EngineError("Missing local asset for the saved Strata option " + flag)
    runtime = apply_native_tuning(state_dir, PRIMARY, runtime, source_config=cfg)
    profile = state_dir / "strata-owned.json"
    atomic_json(profile, runtime)
    return source, profile, control, interpreter, runtime


def verified_sq10(path):
    import stat
    p = Path(path)
    expected = Path.home() / "Models/Inkling-2-Mini-SQ-10/Inkling-2-Mini-SQ-10.strata"
    if p != expected or p.is_symlink() or not p.is_file():
        raise EngineError("The exact SQ-10 artifact is required")
    receipt_path = p.with_suffix(p.suffix + ".verified.json")
    if receipt_path.is_symlink() or receipt_path.stat().st_uid != os.getuid() or receipt_path.stat().st_mode & 0o077:
        raise EngineError("SQ-10 requires a private verification receipt")
    receipt = load_json(receipt_path)
    st = p.lstat()
    fingerprint = dict(device=st.st_dev,inode=st.st_ino,size=st.st_size,mtime_ns=st.st_mtime_ns,ctime_ns=st.st_ctime_ns)
    if (not stat.S_ISREG(st.st_mode) or st.st_uid != os.getuid() or st.st_size != 10471526400
            or receipt.get("sha256") != "ac4d452ad03e4930abd9d46f9c5eec22b2f75a1da45a1e49bd24ccd58b065934"
            or receipt.get("fingerprint") != fingerprint or receipt.get("path") != str(p)
            or receipt.get("model_id") != INKLING):
        raise EngineError("SQ-10 verification or artifact fingerprint changed")
    return p


def find_inkling_profile(state_dir):
    """Read the explicitly installed native Inkling profile; never substitute a model."""
    pointer = Path(state_dir) / "inkling-source.json"
    if pointer.is_symlink() or not pointer.is_file() or pointer.stat().st_uid != os.getuid():
        raise EngineError("The native Inkling profile has not been registered")
    source = Path(load_json(pointer)["profile"])
    if source.is_symlink() or not source.is_file() or source.stat().st_uid != os.getuid():
        raise EngineError("Native Inkling profile must be an owned regular file")
    cfg = load_json(source)
    if cfg.get("arch") != "inkling2_loop" or cfg.get("exe") != "component:strata-inkling":
        raise EngineError("Native Inkling needs its own installed shape engine")
    args = cfg.get("args")
    if not isinstance(args, list) or not all(isinstance(x, str) for x in args):
        raise EngineError("Invalid native Inkling arguments")
    try:
        model = verified_sq10(args[args.index("--native") + 1])
        context = int(args[args.index("--max-context") + 1])
    except (ValueError, IndexError) as exc:
        raise EngineError("Native Inkling profile lacks its model/context") from exc
    if model.name != "Inkling-2-Mini-SQ-10.strata":
        raise EngineError("This temporary native benchmark adapter owns only verified SQ-10")
    parallel = cfg.get("parallel", 1)
    if not 512 <= context <= 1048576 or type(parallel) is not int or not 1 <= parallel <= 64:
        raise EngineError("Native Inkling context or slot count exceeds engine limits")
    if "--parallel" in args:
        try:
            if int(args[args.index("--parallel") + 1]) != parallel:
                raise ValueError("parallel mismatch")
        except (ValueError, IndexError) as exc:
            raise EngineError("Native Inkling profile has conflicting slot counts") from exc
    if cfg.get("gpu") != 0 or cfg.get("backend") not in (None, "cuda") or cfg.get("host", "127.0.0.1") != "127.0.0.1":
        raise EngineError("Native Inkling profile must use the configured local RTX CUDA device")
    if not Path(cfg.get("tokenizer", "")).is_dir():
        raise EngineError("Native Inkling tokenizer assets are missing")
    return source, cfg


def prepare_inkling(state_dir):
    source, cfg = find_inkling_profile(state_dir)
    controls = strata_home() / "components/control"
    control = (controls / load_json(controls / "active.json")["folder"]).resolve()
    interpreter = control / "python/bin/python3.12"
    if control.parent != controls.resolve() or not interpreter.is_file() or not (control / "serve/inkling_kind.py").is_file():
        raise EngineError("The installed Strata Control cannot serve native Inkling")
    # serve.server resolves component:strata-inkling and verifies its signed component hashes.
    # It never downloads on this startup path. Preserve the installer's measured placement.
    runtime = dict(cfg)
    runtime.update(model_name=INKLING, backend="cuda", host="127.0.0.1", port=19042, parallel=cfg.get("parallel", 1),
                   api_key=cfg.get("api_key") or secrets.token_hex(32),
                   cwd=str(control), log=str(Path(state_dir) / "inkling-runtime.log"))
    profile = Path(state_dir) / "inkling-owned.json"
    atomic_json(profile, runtime)
    return source, profile, control, interpreter, runtime


# --- Basalt verified installation (Blackwell RTX 5080 only) -----------------
# Pinned identity from candidate calibration
# (eng/dulche/basalt-qualification/candidate-calibration-20261209.json,
# itself measured 2026-12-09 against the source-built donor v0.7.2 at
# submodule c696074aa). Basalt is a Blackwell (sm_120) backend: it is never
# offered for the Volta V100, which keeps its own llama.cpp/Strata path.
BASALT_ALIAS = "Qwen4-35B-A3B"
BASALT_PACK_NAME = "Qwen4-35B-A3B-NVFP4.basalt"
BASALT_PACK_SHA256 = "09bc931b1a7b8e2544fcc2b9d8c567f72e778fd4b4cbad0d7c21f7a74e3d07c0"
BASALT_PACK_BYTES = 34384266513
BASALT_SERVER_SHA256 = "79f7d7d5078d0fe10f1b35692e2b4c28f86d7dca8e3feb2a16852a752c22fa84"
BASALT_SERVER_BYTES = 191543336
BASALT_DONOR_VERSION = "0.7.2"
BASALT_DONOR_REVISION = "c696074aa19b348df8efcdf2ce5da31f3a61293e"
BASALT_GPU_UUID = "GPU-6cc11d2c-f0b1-4c95-d8f6-bfc3832655c2"
BASALT_GPU_PCI = "0000:01:00.0"
BASALT_PORT = 18762
# Owner floor: every worker guarantees >=65536 tokens; never shrunk.
BASALT_CONTEXT_TOKENS = 65536
BASALT_SLOTS = 8
BASALT_KV_TYPE = "int8"
BASALT_QUANTIZATION = "NVFP4"
BASALT_ENGINE_LABEL = "Thunder / Basalt"
# Measured admission inputs for the canonical planner (calibration receipts).
BASALT_KV_BYTES_PER_TOKEN = 12902
BASALT_WEIGHT_RESIDENT_BYTES = 2415919104
BASALT_HEADROOM_BYTES = 1244659712
# RAM needed to launch beside the desktop: 10.73 GiB ple table is locked in
# RAM plus the mmap-backed expert pages the donor streams; require ample
# headroom rather than swapping the resident workload.
BASALT_MIN_AVAILABLE_MIB = 20 * 1024
BASALT_MAX_LAUNCH_TEMP_C = 75


def _sha256_file(path):
    digest = hashlib.sha256()
    with Path(path).open("rb") as handle:
        for chunk in iter(lambda: handle.read(8 * 1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def _fingerprint(path):
    import stat

    st = Path(path).lstat()
    if not stat.S_ISREG(st.st_mode):
        raise EngineError("Verified artifact must be a regular file: " + str(path))
    return dict(device=st.st_dev, inode=st.st_ino, size=st.st_size,
                mtime_ns=st.st_mtime_ns, ctime_ns=st.st_ctime_ns)


def _basalt_receipt_path(pack):
    return Path(str(pack) + ".verified.json")


BASALT_SERVE_PACKAGES = ("regex", "jinja2", "numpy", "yaml", "tqdm", "PIL", "pypdf", "psutil", "markupsafe")


def register_basalt_installation(engine_root, server_root, pack, cuda_lib_dir=None, serve_pythonpath=None):
    """Register the exact pinned Basalt installation after full digest proof.

    Hashes both artifacts now (the pack is multi-GiB; this is an explicit,
    owner-initiated operation), then records a private fingerprint receipt
    beside the pack and a private pointer in the engine state root. Loads
    re-check the fingerprint and the server digest; anything else is refused.
    Returns the verified installation dict. Never downloads or substitutes.
    """
    root = Path(server_root).resolve()
    pack = Path(pack).resolve()
    server = root / "bin" / "basalt"
    if pack.name != BASALT_PACK_NAME or pack.is_symlink() or not pack.is_file():
        raise EngineError("The exact pinned Basalt pack artifact is required")
    if pack.stat().st_size != BASALT_PACK_BYTES:
        raise EngineError("Basalt pack size does not match the pinned artifact")
    if (
        root.is_symlink()
        or not server.is_file()
        or server.is_symlink()
        or server.stat().st_size != BASALT_SERVER_BYTES
        or not (root / "serve" / "server.py").is_file()
        or not (root / "serve" / "handler.py").is_file()
    ):
        raise EngineError("The pinned Basalt donor tree (bin/basalt + serve/) is required")
    if cuda_lib_dir is not None:
        cuda_lib_dir = Path(cuda_lib_dir).resolve()
        if not cuda_lib_dir.is_dir():
            raise EngineError("Basalt CUDA library directory is missing")
    # The donor launcher execs python3 -m serve.server; its pinned serving
    # packages (donor requirements.txt) must be importable by that python.
    # Registration requires an explicit site-packages directory carrying
    # them — validated here, recorded in the pointer, set at launch.
    if serve_pythonpath is None:
        raise EngineError(
            "Basalt registration requires serve_pythonpath: a site-packages directory "
            "with the donor's pinned requirements installed (regex, jinja2, numpy, ...)"
        )
    serve_pythonpath = Path(serve_pythonpath).resolve()
    if not serve_pythonpath.is_dir() or any(
        not (serve_pythonpath / package).is_dir() for package in BASALT_SERVE_PACKAGES
    ):
        raise EngineError(
            "Basalt serve_pythonpath does not contain the donor's pinned serving packages"
        )
    if _sha256_file(server) != BASALT_SERVER_SHA256:
        raise EngineError("Basalt server binary digest does not match the pinned source build")
    if _sha256_file(pack) != BASALT_PACK_SHA256:
        raise EngineError("Basalt pack digest does not match the pinned NVFP4 artifact")
    receipt = {
        "sha256": BASALT_PACK_SHA256,
        "size": BASALT_PACK_BYTES,
        "fingerprint": _fingerprint(pack),
        "path": str(pack),
        "model_id": BASALT,
        "server_sha256": BASALT_SERVER_SHA256,
        "server_bytes": BASALT_SERVER_BYTES,
        "server_fingerprint": _fingerprint(server),
        "server_root": str(root),
        "donor_version": BASALT_DONOR_VERSION,
        "donor_revision": BASALT_DONOR_REVISION,
    }
    atomic_json(_basalt_receipt_path(pack), receipt)
    pointer = {
        "server_root": str(root),
        "pack": str(pack),
        "cuda_lib_dir": str(cuda_lib_dir) if cuda_lib_dir else None,
        "serve_pythonpath": str(serve_pythonpath),
    }
    atomic_json(Path(engine_root) / "basalt-source.json", pointer)
    return find_basalt_installation(engine_root)


def find_basalt_installation(engine_root):
    """Resolve the registered Basalt installation, fail-closed on any drift.

    The pointer and the pack receipt must be private owned regular files;
    pack and server fingerprints must match the receipt, sizes must match
    the pinned constants, and the server binary identity is re-proven by
    digest at launch time (see engines._launch Basalt branch).
    """
    import stat

    pointer_path = Path(engine_root) / "basalt-source.json"
    if pointer_path.is_symlink() or not pointer_path.is_file() or pointer_path.stat().st_uid != os.getuid():
        raise EngineError("The Basalt verified installation has not been registered")
    pointer = load_json(pointer_path)
    root = Path(pointer.get("server_root", "")).resolve()
    pack = Path(pointer.get("pack", "")).resolve()
    server = root / "bin" / "basalt"
    receipt_path = _basalt_receipt_path(pack)
    if (
        pack.name != BASALT_PACK_NAME
        or pack.is_symlink()
        or not pack.is_file()
        or receipt_path.is_symlink()
        or not receipt_path.is_file()
        or receipt_path.stat().st_uid != os.getuid()
        or receipt_path.stat().st_mode & 0o077
        or not server.is_file()
        or not (root / "serve" / "server.py").is_file()
    ):
        raise EngineError("Basalt verified installation receipt or artifacts are invalid")
    receipt = load_json(receipt_path)
    if (
        receipt.get("sha256") != BASALT_PACK_SHA256
        or receipt.get("size") != BASALT_PACK_BYTES
        or receipt.get("path") != str(pack)
        or receipt.get("model_id") != BASALT
        or receipt.get("server_sha256") != BASALT_SERVER_SHA256
        or receipt.get("server_root") != str(root)
        or receipt.get("fingerprint") != _fingerprint(pack)
        or receipt.get("server_fingerprint") != _fingerprint(server)
        or Path(server).stat().st_size != BASALT_SERVER_BYTES
    ):
        raise EngineError("Basalt verified installation fingerprints changed; refusing to load")
    cuda_lib_dir = pointer.get("cuda_lib_dir")
    serve_pythonpath = pointer.get("serve_pythonpath")
    if not serve_pythonpath or not Path(serve_pythonpath).is_dir():
        raise EngineError("Basalt verified installation has no serving Python path; re-register")
    return {
        "server_root": root,
        "server_bin": server,
        "pack": pack,
        "cuda_lib_dir": Path(cuda_lib_dir) if cuda_lib_dir else None,
        "serve_pythonpath": Path(serve_pythonpath),
        "pack_sha256": BASALT_PACK_SHA256,
        "server_sha256": BASALT_SERVER_SHA256,
    }


def basalt_candidate_settings():
    """The persisted profile settings for the qualified candidate (65536x8).

    Agent-concurrency keys carry the measured planner inputs; the engine
    profile itself is protected (context/slots/precision are not overrides).
    """
    return {
        "context": BASALT_CONTEXT_TOKENS,
        "gpu": GPU_RTX,
        "engine": BASALT_ENGINE_LABEL,
        "quantization": BASALT_QUANTIZATION,
        "profile": "verified",
        "agent_concurrency_mode": "dynamic",
        "agent_maximum_workers": 12,
        "agent_minimum_workers": 1,
        "agent_minimum_context_tokens": BASALT_CONTEXT_TOKENS,
        "agent_context_tokens": BASALT_CONTEXT_TOKENS,
        "requests_per_endpoint": BASALT_SLOTS,
        "agent_kv_bytes_per_token": BASALT_KV_BYTES_PER_TOKEN,
        "agent_weight_resident_bytes": BASALT_WEIGHT_RESIDENT_BYTES,
        "agent_headroom_bytes": BASALT_HEADROOM_BYTES,
    }


# --- Basalt Volta verified installation (Tesla V100 sm_70, guest serve) --
# Pinned set-n identity from the qualified custody receipts
# (endpoint-descriptor-0755.json, WORKER-RUNBOOK-20261210). Unlike the
# Blackwell donor above, the Volta serve binary replaces only the guest
# compute device: it runs inside the isolated V100 VM against the pack
# carried read-only over NBD, and the host bridge (basalt_volta_bridge.py)
# owns transport, launch and teardown. Registration hashes the published
# host artifacts now and fingerprints them; launch re-verifies the guest
# copy digest. Expert cache is the Owner conservative 6144 MiB basis.
BASALT_VOLTA = "basalt-volta-sm70"
BASALT_VOLTA_LABEL = "Thunder / Basalt · Tesla V100"
BASALT_VOLTA_ALIAS = "Qwen4-35B-A3B"
BASALT_VOLTA_PORT = 18763
BASALT_VOLTA_CONTEXT_TOKENS = 65536
BASALT_VOLTA_SLOTS = 2
BASALT_VOLTA_EXPERT_CACHE_MIB = 6144
BASALT_VOLTA_SERVE_SHA256 = "2da4995533e8c29f61541e158aec1b9b4743279cf534cfd6e13f6fc99824c4fc"
BASALT_VOLTA_LIB_SHA256 = "0c128452693cf6712ee823126e6f351557d93453d77aef3e2ff3ada058cab86a"
BASALT_VOLTA_PCI = "0000:05:00.0"
BASALT_VOLTA_POWER_CAP_W = 165.0
BASALT_VOLTA_THERMAL_WARN_C = 75
BASALT_VOLTA_THERMAL_STOP_C = 80
BASALT_VOLTA_THERMAL_MEMORY_STOP_C = 68
BASALT_VOLTA_MIN_AVAILABLE_MIB = 20 * 1024
BASALT_VOLTA_KV_BYTES_PER_TOKEN = 10560
BASALT_VOLTA_WEIGHT_RESIDENT_BYTES = 11999641600
BASALT_VOLTA_HEADROOM_BYTES = 536870912
BASALT_VOLTA_GUEST_LABEL = "immutable-n-perf-devroute2"
BASALT_VOLTA_DEFAULT_PUBLISHED = (
    "~/.local/state/9to1-basalt-volta-20261209/published-20261210n-perf-devroute2"
)


def _basalt_volta_receipt_path(pack):
    # Distinct from the RTX Basalt receipt: both installations pin the
    # same pack file, and neither receipt may overwrite the other.
    return Path(str(pack) + ".basalt-volta.verified.json")


def register_basalt_volta_installation(engine_root, published_dir, pack,
                                       serve_source_root=None, ssh_key=None):
    """Register the exact pinned Volta installation after digest proof.

    Hashes the published basalt-volta binary (and lib) and the pack now,
    records private fingerprint receipts, and writes the engine-root
    pointer the bridge launch consumes. Never downloads or substitutes.
    `serve_source_root` (optional) is the donor basalt tree carrying
    serve/models/qwen4_encoding.py; the bridge reuses its Qwen4 encoder
    when present and otherwise renders with its built-in mirror.
    """
    published = Path(published_dir).expanduser().resolve()
    pack = Path(pack).expanduser().resolve()
    serve_bin = published / "basalt-volta"
    lib = published / "libvolta_cuda.a"
    if published.is_symlink() or not serve_bin.is_file() or serve_bin.is_symlink() \
            or not lib.is_file() or lib.is_symlink():
        raise EngineError("The pinned published Volta artifacts (basalt-volta + libvolta_cuda.a) are required")
    if pack.name != BASALT_PACK_NAME or pack.is_symlink() or not pack.is_file():
        raise EngineError("The exact pinned Basalt pack artifact is required")
    if pack.stat().st_size != BASALT_PACK_BYTES:
        raise EngineError("Basalt pack size does not match the pinned artifact")
    if _sha256_file(serve_bin) != BASALT_VOLTA_SERVE_SHA256:
        raise EngineError("Volta basalt-volta digest does not match pinned set-n")
    if _sha256_file(lib) != BASALT_VOLTA_LIB_SHA256:
        raise EngineError("Volta libvolta_cuda.a digest does not match pinned set-n")
    if _sha256_file(pack) != BASALT_PACK_SHA256:
        raise EngineError("Basalt pack digest does not match the pinned NVFP4 artifact")
    source_root = None
    if serve_source_root:
        candidate = Path(serve_source_root).expanduser().resolve()
        if not (candidate / "serve" / "models" / "qwen4_encoding.py").is_file():
            raise EngineError("serve_source_root does not carry serve/models/qwen4_encoding.py")
        source_root = candidate
    receipt = {
        "sha256": BASALT_PACK_SHA256,
        "size": BASALT_PACK_BYTES,
        "fingerprint": _fingerprint(pack),
        "path": str(pack),
        "model_id": BASALT_VOLTA,
        "serve_sha256": BASALT_VOLTA_SERVE_SHA256,
        "serve_fingerprint": _fingerprint(serve_bin),
        "lib_sha256": BASALT_VOLTA_LIB_SHA256,
        "lib_fingerprint": _fingerprint(lib),
        "published_dir": str(published),
        "guest_label": BASALT_VOLTA_GUEST_LABEL,
    }
    atomic_json(_basalt_volta_receipt_path(pack), receipt)
    pointer = {
        "published_dir": str(published),
        "pack": str(pack),
        "serve_source_root": str(source_root) if source_root else None,
        "ssh_key": str(Path(ssh_key).expanduser()) if ssh_key else None,
        "expert_cache_mib": BASALT_VOLTA_EXPERT_CACHE_MIB,
        "slots": BASALT_VOLTA_SLOTS,
    }
    atomic_json(Path(engine_root) / "basalt-volta-source.json", pointer)
    return find_basalt_volta_installation(engine_root)


def find_basalt_volta_installation(engine_root):
    """Resolve the registered Volta installation, fail-closed on drift."""
    pointer_path = Path(engine_root) / "basalt-volta-source.json"
    if pointer_path.is_symlink() or not pointer_path.is_file() or pointer_path.stat().st_uid != os.getuid():
        raise EngineError("The Basalt Volta verified installation has not been registered")
    pointer = load_json(pointer_path)
    published = Path(pointer.get("published_dir", "")).expanduser().resolve()
    pack = Path(pointer.get("pack", "")).expanduser().resolve()
    serve_bin = published / "basalt-volta"
    lib = published / "libvolta_cuda.a"
    receipt_path = _basalt_volta_receipt_path(pack)
    if (
        pack.name != BASALT_PACK_NAME
        or pack.is_symlink()
        or not pack.is_file()
        or receipt_path.is_symlink()
        or not receipt_path.is_file()
        or receipt_path.stat().st_uid != os.getuid()
        or receipt_path.stat().st_mode & 0o077
        or serve_bin.is_symlink() or not serve_bin.is_file()
        or lib.is_symlink() or not lib.is_file()
    ):
        raise EngineError("Basalt Volta verified installation receipt or artifacts are invalid")
    receipt = load_json(receipt_path)
    if (
        receipt.get("sha256") != BASALT_PACK_SHA256
        or receipt.get("size") != BASALT_PACK_BYTES
        or receipt.get("path") != str(pack)
        or receipt.get("model_id") != BASALT_VOLTA
        or receipt.get("serve_sha256") != BASALT_VOLTA_SERVE_SHA256
        or receipt.get("lib_sha256") != BASALT_VOLTA_LIB_SHA256
        or receipt.get("published_dir") != str(published)
        or receipt.get("fingerprint") != _fingerprint(pack)
        or receipt.get("serve_fingerprint") != _fingerprint(serve_bin)
        or receipt.get("lib_fingerprint") != _fingerprint(lib)
    ):
        raise EngineError("Basalt Volta verified installation fingerprints changed; refusing to load")
    return {
        "published_dir": published,
        "serve_bin": serve_bin,
        "lib": lib,
        "pack": pack,
        "serve_source_root": Path(pointer["serve_source_root"]) if pointer.get("serve_source_root") else None,
        "ssh_key": pointer.get("ssh_key"),
        "pack_sha256": BASALT_PACK_SHA256,
        "serve_sha256": BASALT_VOLTA_SERVE_SHA256,
        "lib_sha256": BASALT_VOLTA_LIB_SHA256,
        "expert_cache_mib": BASALT_VOLTA_EXPERT_CACHE_MIB,
        "slots": BASALT_VOLTA_SLOTS,
        "context": BASALT_VOLTA_CONTEXT_TOKENS,
        "port": BASALT_VOLTA_PORT,
    }


def basalt_volta_candidate_settings():
    """Persisted profile settings for the qualified Volta candidate."""
    return {
        "context": BASALT_VOLTA_CONTEXT_TOKENS,
        "gpu": GPU_V100,
        "engine": BASALT_VOLTA_LABEL,
        "quantization": BASALT_QUANTIZATION,
        "profile": "verified",
        "agent_concurrency_mode": "dynamic",
        "agent_maximum_workers": 4,
        "agent_minimum_workers": 1,
        "agent_minimum_context_tokens": BASALT_VOLTA_CONTEXT_TOKENS,
        "agent_context_tokens": BASALT_VOLTA_CONTEXT_TOKENS,
        "requests_per_endpoint": BASALT_VOLTA_SLOTS,
        "agent_kv_bytes_per_token": BASALT_VOLTA_KV_BYTES_PER_TOKEN,
        "agent_weight_resident_bytes": BASALT_VOLTA_WEIGHT_RESIDENT_BYTES,
        "agent_headroom_bytes": BASALT_VOLTA_HEADROOM_BYTES,
    }


def dense_files():
    root = Path(
        os.environ.get(
            "DULCHE_LLAMA_ROOT",
            Path.home() / "Documents/Default Project/strata/build-rpc-cuda/bin",
        )
    ).resolve()
    exe = root / "llama-server"
    model = Path.home() / "Documents/Default Project/models/Qwen3.8-27B-UD-IQ4_XS.gguf"
    return exe, model


def read_signature(path):
    path = Path(path)
    if not path.is_file() or path.suffix.casefold() != ".gguf":
        raise EngineError("A regular GGUF model file is required")
    with path.open("rb") as handle:
        if handle.read(4) != b"GGUF":
            raise EngineError("The selected file does not contain a GGUF header")
    return path.resolve()
