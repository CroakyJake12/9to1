"""Basalt managed-engine spec: verified installation, protected 65536x8 profile,
planner admission from candidate calibration, independent dual-endpoint planning
and truthful topology. No GPU, model load or systemd unit is touched."""

import hashlib
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import engine_profiles
from agent_concurrency import plan_agent_concurrency, plan_endpoints, policy_from_settings
from controller import Controller
from engine_profiles import (
    BASALT,
    BASALT_ALIAS,
    EngineError,
    basalt_candidate_settings,
    find_basalt_installation,
    register_basalt_installation,
)
from engines import EngineManager, _pool_chat_payload
from test_inference_lifecycle import LifecycleEngine
from test_service import Catalog

GIB = 1024 * 1024 * 1024


def _sha256(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


class FakeInstallation:
    """Tiny stand-in donor tree + pack; pinned constants are patched to it."""

    def __init__(self, test):
        self.dir = Path(tempfile.mkdtemp(prefix="basalt-install-"))
        test.addCleanup(lambda: __import__("shutil").rmtree(self.dir, ignore_errors=True))
        self.server_root = self.dir / "basalt-donor"
        (self.server_root / "bin").mkdir(parents=True)
        (self.server_root / "serve").mkdir()
        (self.server_root / "serve" / "server.py").write_text("# donor\n")
        (self.server_root / "serve" / "handler.py").write_text("# donor\n")
        self.server_bin = self.server_root / "bin" / "basalt"
        self.server_bin.write_bytes(b"fake-source-built-server")
        self.pack = self.dir / "Qwen4-35B-A3B-NVFP4.basalt"
        self.pack.write_bytes(b"fake-nvfp4-pack")
        self.cuda_lib = self.dir / "cuda-lib64"
        self.cuda_lib.mkdir()
        self.serve_pythonpath = self.dir / "site-packages"
        self.serve_pythonpath.mkdir()
        for package in engine_profiles.BASALT_SERVE_PACKAGES:
            (self.serve_pythonpath / package).mkdir()
        self.patches = [
            patch.object(engine_profiles, "BASALT_PACK_SHA256", _sha256(self.pack)),
            patch.object(engine_profiles, "BASALT_PACK_BYTES", self.pack.stat().st_size),
            patch.object(engine_profiles, "BASALT_SERVER_SHA256", _sha256(self.server_bin)),
            patch.object(engine_profiles, "BASALT_SERVER_BYTES", self.server_bin.stat().st_size),
        ]
        for item in self.patches:
            item.start()
            test.addCleanup(item.stop)

    def register(self, engine_root):
        return register_basalt_installation(
            engine_root, self.server_root, self.pack, self.cuda_lib,
            self.serve_pythonpath)


class BasaltVerifiedInstallationTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="dulche-basalt-")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name) / "engines"
        self.root.mkdir()
        self.fake = FakeInstallation(self)

    def test_unregistered_refuses_closed(self):
        with self.assertRaises(EngineError):
            find_basalt_installation(self.root)

    def test_register_then_find_round_trip(self):
        installation = self.fake.register(self.root)
        self.assertEqual(installation["pack"], self.fake.pack.resolve())
        receipt = Path(str(self.fake.pack) + ".verified.json")
        self.assertEqual(receipt.stat().st_mode & 0o077, 0)
        pointer = self.root / "basalt-source.json"
        self.assertEqual(pointer.stat().st_mode & 0o077, 0)

    def test_pack_tamper_refused_by_fingerprint(self):
        self.fake.register(self.root)
        with self.fake.pack.open("ab") as handle:
            handle.write(b"x")
        with self.assertRaises(EngineError):
            find_basalt_installation(self.root)

    def test_server_tamper_refused_by_fingerprint(self):
        self.fake.register(self.root)
        self.fake.server_bin.write_bytes(b"different-server-binary!")
        with self.assertRaises(EngineError):
            find_basalt_installation(self.root)

    def test_missing_serve_pythonpath_refused_at_registration(self):
        with self.assertRaises(EngineError):
            register_basalt_installation(
                self.root, self.fake.server_root, self.fake.pack, self.fake.cuda_lib)

    def test_wrong_pack_name_refused_at_registration(self):
        renamed = self.dir_copy = self.fake.pack.with_name("other.basalt")
        renamed.write_bytes(self.fake.pack.read_bytes())
        with self.assertRaises(EngineError):
            register_basalt_installation(self.root, self.fake.server_root, renamed)


class BasaltSpecTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="dulche-basalt-manager-")
        self.addCleanup(self.temp.cleanup)
        self.fake = FakeInstallation(self)
        self.manager = EngineManager(state_dir=Path(self.temp.name) / "state")
        self.fake.register(self.manager.root)

    def test_spec_is_protected_candidate(self):
        spec = self.manager._spec(BASALT)
        self.assertEqual(spec["context"], 65536)
        self.assertEqual(spec["slots"], 8)
        self.assertEqual(spec["port"], 18762)
        self.assertEqual(spec["format"], "basalt")
        self.assertEqual(spec["quantization"], "NVFP4")
        self.assertEqual(spec["kv_type"], "int8")
        self.assertEqual(spec["gpu"], "RTX 5080")
        self.assertEqual(self.manager.physical_devices(spec), ["rtx5080"])

    def test_settings_protect_context_and_strip_agent_keys(self):
        spec = self.manager._spec(BASALT)
        ctx, _ = self.manager._settings(spec, basalt_candidate_settings())
        self.assertEqual(ctx, 65536)
        with self.assertRaises(EngineError):
            self.manager._settings(spec, {"context": 32768})
        with self.assertRaises(EngineError):
            self.manager._settings(spec, {"context": 65536, "threads": 4})
        validated = self.manager.validate_settings(BASALT, basalt_candidate_settings())
        self.assertNotIn("threads", validated)
        self.assertEqual(validated["context"], 65536)

    def test_generate_payload_uses_donor_alias(self):
        payload = _pool_chat_payload(BASALT, {"model": BASALT, "messages": []})
        self.assertEqual(payload["model"], BASALT_ALIAS)

    def test_candidate_settings_admit_eight_at_floor(self):
        policy = policy_from_settings(basalt_candidate_settings())
        plan = plan_agent_concurrency(
            policy,
            [{
                "device_id": "rtx5080",
                "available_bytes": 17094934528,
                "resident_weight_bytes": 2415919104,
                "headroom_bytes": 1244659712,
            }],
            12902,
            backend_slot_cap=8,
        )
        self.assertTrue(plan["admitted"], plan["reason"])
        self.assertEqual(plan["confirmed_slots"], 8)
        self.assertEqual(plan["guaranteed_context_tokens_per_worker"], 65536)
        # requests_per_endpoint (8) and the donor backend cap (8) bind together.
        self.assertEqual(plan["limiting_factor"], "requests-per-endpoint")


class DualEndpointPlanningTests(unittest.TestCase):
    def _endpoint(self, endpoint_id, device_id, available, kv, cap, floor=65536):
        return {
            "endpoint_id": endpoint_id,
            "policy": {
                "mode": "dynamic",
                "maximum_workers": 12,
                "minimum_context_tokens_per_worker": floor,
                "context_tokens_per_worker": floor,
            },
            "kv_bytes_per_token": kv,
            "backend_slot_cap": cap,
            "devices": [{
                "device_id": device_id,
                "available_bytes": available,
                "resident_weight_bytes": 0,
                "headroom_bytes": 0,
            }],
        }

    def test_endpoints_plan_independently_never_summed(self):
        result = plan_endpoints([
            self._endpoint("rtx-basalt", "rtx5080", 16 * GIB, 12902, 8),
            self._endpoint("v100-llama", "v100", 16 * GIB, 12902, 2),
        ])
        self.assertEqual(result["endpoints"]["rtx-basalt"]["confirmed_slots"], 8)
        self.assertEqual(result["endpoints"]["v100-llama"]["confirmed_slots"], 2)
        self.assertEqual(result["combined_confirmed_slots"], 10)
        self.assertTrue(result["all_admitted"])

    def test_one_starved_endpoint_does_not_change_the_other(self):
        full = self._endpoint("rtx-basalt", "rtx5080", 16 * GIB, 12902, 8)
        starved = self._endpoint("v100-llama", "v100", 600 * 1024 * 1024, 12902, 2)
        result = plan_endpoints([full, starved])
        self.assertFalse(result["endpoints"]["v100-llama"]["admitted"])
        self.assertEqual(result["endpoints"]["rtx-basalt"]["confirmed_slots"], 8)
        self.assertFalse(result["all_admitted"])


class BasaltTopologyTests(unittest.TestCase):
    def test_topology_separates_endpoints_and_blocks_unobserved_v100(self):
        class TopologyEngine(LifecycleEngine):
            def models(self):
                return [
                    {"id": BASALT, "engine": "Thunder / Basalt", "gpu": "RTX 5080",
                     "physical_devices": ["rtx5080"], "state": "unloaded",
                     "context": 65536, "slots": 8, "capacity": 8,
                     "settings": {"context": 65536}},
                    {"id": "qwen-v100", "engine": "Lightning / llama.cpp RPC",
                     "gpu": "Tesla V100", "physical_devices": ["v100"],
                     "state": "unloaded", "context": 32768, "slots": 2,
                     "capacity": 2, "settings": {"context": 32768}},
                ]

            def resources(self):
                return {"gpus": [{"name": "NVIDIA GeForce RTX 5080", "uuid": "g0",
                                   "free_mib": 14000, "total_mib": 16303}]}

        with tempfile.TemporaryDirectory(prefix="dulche-topology-") as directory:
            ctx = Controller(directory, TopologyEngine(), Catalog(), interval=1000)
            try:
                topology = ctx.endpoint_topology()
                by_id = {row["model_id"]: row for row in topology["endpoints"]}
                self.assertIsNone(by_id[BASALT]["blocked"])
                self.assertEqual(by_id[BASALT]["physical_devices"], ["rtx5080"])
                self.assertIn("no compute admitted", by_id["qwen-v100"]["blocked"])
            finally:
                ctx.close()
                ctx.state.db.close()


if __name__ == "__main__":
    unittest.main()
