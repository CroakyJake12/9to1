"""GPU settings/admission and VF dependency integrity; no hardware or live services."""
import copy
import json
from pathlib import Path
import tempfile
import threading
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

from engine_profiles import EngineBusy, GPU_RTX, GPU_POOL, INKLING_POOL, PRIMARY, V100
from engines import EngineManager
from gpu_connections import GPUConnections, KEY
from pooled_backend import RTX_UUID
from state import Fault, State
from v100_recover import V100_UUID
import volta_forever as vf


def wrapper():
    return {"schema": "9to1.volta-forever-guest/v1", "root": "/home/v100/volta-forever",
            "cuda12": "/home/v100/strata/lib", "source_commit": vf.SOURCE_COMMIT,
            "release_sha256": vf.RELEASE_SHA256, "payload_sha256": vf.PAYLOAD_TREE,
            "driver_version": "580.178.04", "cuda12_files_sha256": {"libcublas.so.12": "a" * 64},
            "cuda12_symlinks": {}}


class SettingsTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.state = State(Path(self.temp.name) / "state")
        self.addCleanup(self.state.db.close)
        self.rows = [
            {"id": RTX_UUID, "name": "NVIDIA GeForce RTX 5080", "location": "host", "available": True},
            {"id": V100_UUID, "name": "Tesla V100-PCIE-16GB", "location": "vm", "available": True},
        ]
        self.engines = SimpleNamespace(root=Path(self.temp.name), thread_lock=threading.RLock(),
                                       physical_devices=EngineManager.physical_devices)
        self.ctx = SimpleNamespace(state=self.state, engines=self.engines, jobs=SimpleNamespace(active={}),
                                   transitions={}, phase="ready")
        self.inventory = Mock(side_effect=lambda: copy.deepcopy(self.rows))
        self.gpus = GPUConnections(self.ctx, inventory=self.inventory)
        # The pool itself is unqualified in production. Individual intent tests
        # inject an independently qualified route, without toggling the vendor lock.
        self.pool = patch.object(self.gpus, "_pool", return_value={"v100_uuid": V100_UUID})
        self.pool.start()
        self.addCleanup(self.pool.stop)

    def body(self, **enabled):
        view = self.gpus.view()
        return {"revision": view["revision"],
                "devices": [{key: (enabled.get(row["id"], row["enabled"]) if key == "enabled" else row[key])
                             for key in ("id", "connection_kind", "enabled")} for row in view["devices"]]}

    def test_full_response_defaults_and_uuid_persistence_survive_reorder(self):
        view = self.gpus.view()
        self.assertEqual([x["label"] for x in view["options"]], ["Modern Generation", "Tesla V100"])
        self.assertEqual(view["selection_state"], "automatic")
        self.assertTrue(view["can_apply"])
        first = self.gpus.update(self.body(**{RTX_UUID: False, V100_UUID: True}))
        self.assertEqual(first["revision"], 1)
        self.assertEqual(first["apply"], "next-start")
        self.assertEqual(first["selection_state"], "configured")
        self.rows.reverse()
        reboot = GPUConnections(self.ctx, inventory=self.inventory)
        with patch.object(reboot, "_pool", return_value={"v100_uuid": V100_UUID}):
            restored = {row["id"]: row for row in reboot.view()["devices"]}
        self.assertFalse(restored[RTX_UUID]["enabled"])
        self.assertTrue(restored[V100_UUID]["enabled"])
        self.assertEqual(self.state.logs(0)[-1]["action"], "inference.gpus.update")

    def test_stale_revision_and_inventory_changes_do_not_write(self):
        original = self.body()
        self.gpus.update(original)
        with self.assertRaisesRegex(Fault, "changed; refresh") as error:
            self.gpus.update(original)
        self.assertEqual(error.exception.status, 409)
        self.assertEqual(self.state.get(KEY)["revision"], 1)
        body = self.body()
        body["devices"].pop()
        with self.assertRaisesRegex(Fault, "complete refreshed"):
            self.gpus.update(body)
        self.assertEqual(self.state.get(KEY)["revision"], 1)

    def test_invalid_identity_duplicates_modes_and_types_are_rejected(self):
        mutations = [
            lambda b: b["devices"].append(dict(b["devices"][0])),
            lambda b: b["devices"][0].update(id="GPU-unknown"),
            lambda b: b["devices"][0].update(connection_kind=[]),
            lambda b: b["devices"][0].update(enabled=1),
            lambda b: b.update(revision=True),
            lambda b: b["devices"][0].update(connection_kind="unreviewed"),
            lambda b: b["devices"][0].update(extra=True),
        ]
        for mutate in mutations:
            body = self.body()
            mutate(body)
            with self.subTest(body=body), self.assertRaises(Fault) as error:
                self.gpus.update(body)
            self.assertEqual(error.exception.status, 400)
            self.assertIsNone(self.state.get(KEY))

    def test_v100_cannot_be_mislabeled_modern_or_host_mislabeled_vm(self):
        for uid, mode in ((V100_UUID, "modern"), (RTX_UUID, "tesla-v100-vm")):
            body = self.body()
            next(row for row in body["devices"] if row["id"] == uid)["connection_kind"] = mode
            with self.assertRaisesRegex(Fault, "does not match"):
                self.gpus.update(body)

    def test_offline_saved_identity_is_retained_and_not_used(self):
        self.gpus.update(self.body(**{V100_UUID: True}))
        self.rows = self.rows[:1]
        self.gpus._sampled = 0
        row = next(row for row in self.gpus.view()["devices"] if row["id"] == V100_UUID)
        self.assertFalse(row["available"])
        self.assertTrue(row["enabled"])
        self.gpus.update(self.body())
        with self.assertRaisesRegex(EngineBusy, "offline or absent"):
            self.gpus.demand({"id": INKLING_POOL, "gpu": GPU_POOL})

    def test_busy_and_queued_work_reject_updates_atomically(self):
        body = self.body()
        for attribute, busy, clear in (("transitions", {"m": "loading"}, {}),
                                        ("phase", "draining", "ready")):
            setattr(self.ctx, attribute, busy)
            self.assertFalse(self.gpus.view()["can_apply"])
            with self.assertRaises(Fault) as error:
                self.gpus.update(body)
            self.assertEqual(error.exception.status, 409)
            setattr(self.ctx, attribute, clear)
        self.ctx.jobs.active = {"run": {"phase": "tool"}}
        with self.assertRaises(Fault):
            self.gpus.update(body)
        self.ctx.jobs.active.clear()
        self.state.db.execute("INSERT INTO runs(id,request,model,state,created,updated) VALUES('r','{}','m','queued',0,0)")
        self.assertIn("queued", self.gpus.view()["apply_reason"])
        with self.assertRaises(Fault):
            self.gpus.update(body)
        self.assertIsNone(self.state.get(KEY))

    def test_maintenance_and_optimisation_are_safe_boundaries(self):
        body = self.body()
        self.state.set("training-resource-window", {"phase": "held"})
        with self.assertRaisesRegex(Fault, "resource window"):
            self.gpus.update(body)
        self.state.set("training-resource-window", {})
        self.state.set("inference:operations", ["op"])
        self.state.set("inference:operation:op", {"state": "applying"})
        with self.assertRaisesRegex(Fault, "inference operation"):
            self.gpus.update(body)

    def test_actual_engine_admission_honours_disabled_selection(self):
        self.gpus.update(self.body(**{RTX_UUID: False}))
        manager = EngineManager(state_dir=Path(self.temp.name) / "engine-state")
        manager.gpu_connections = self.gpus
        with patch("pooled_runtime.assert_devices_available") as claim:
            with self.assertRaisesRegex(EngineBusy, "disabled"):
                manager._admit_devices({"id": PRIMARY, "gpu": GPU_RTX})
            claim.assert_not_called()
        self.gpus.update(self.body(**{RTX_UUID: True}))
        with patch("pooled_runtime.assert_devices_available") as claim:
            manager._admit_devices({"id": PRIMARY, "gpu": GPU_RTX})
            claim.assert_called_once_with(["rtx5080"])

    def test_vm_mode_requires_guest_identity_and_blocks_legacy_launcher(self):
        self.gpus.update(self.body(**{V100_UUID: True}))
        with self.assertRaisesRegex(EngineBusy, "does not support"):
            self.gpus.demand({"id": V100, "gpu": "Tesla V100"})
        self.rows[1]["location"] = "host"
        with self.assertRaisesRegex(EngineBusy, "isolated guest"):
            self.gpus.demand({"id": INKLING_POOL, "gpu": GPU_POOL})

    def test_generated_native_text_and_vision_environments_pin_uuid(self):
        config = {"gpu": 0, "env": {"OTHER": "preserved"},
                  "vision": {"cuda_device": 0, "env": {"VISION": "preserved"}}}
        self.gpus.update(self.body())
        pinned = self.gpus.native_config(config)
        self.assertEqual(pinned["env"]["CUDA_VISIBLE_DEVICES"], RTX_UUID)
        self.assertEqual(pinned["vision"]["env"]["CUDA_VISIBLE_DEVICES"], RTX_UUID)
        self.assertEqual(pinned["env"]["OTHER"], "preserved")
        self.assertNotIn("CUDA_VISIBLE_DEVICES", config["env"])

    def test_managed_registration_cannot_fall_back_to_cuda_ordinal(self):
        self.gpus.update(self.body())
        cfg = {"gpu": 0, "env": {}, "vision": {}}
        self.engines._managed_serving = lambda: SimpleNamespace(_profile=lambda _: ({}, cfg))
        spec = {"id": "managed", "gpu": GPU_RTX, "kind": "managed-strata"}
        with self.assertRaisesRegex(EngineBusy, "physical GPU UUID"):
            self.gpus.demand(spec)
        cfg["env"]["CUDA_VISIBLE_DEVICES"] = RTX_UUID
        self.gpus.demand(spec)
        cfg["vision"]["cuda_device"] = 1
        with self.assertRaisesRegex(EngineBusy, "physical GPU UUID"):
            self.gpus.demand(spec)

    def test_http_route_uses_owned_manager_and_complete_post_response(self):
        import struct
        from daemon import Handler
        handler = Handler.__new__(Handler)
        self.ctx.gpu_connections = self.gpus
        handler.server = SimpleNamespace(controller=self.ctx)
        handler.path, handler.command, handler.headers = "/v1/inference/gpus", "GET", {}
        handler.connection = SimpleNamespace(getsockopt=lambda *args: struct.pack("3i", 1, 1, 1))
        handler._body = lambda: {}
        handler.send_json = lambda status, value: (status, value)
        code, result = handler.handle_api()
        self.assertEqual(code, 200)
        self.assertEqual(result["revision"], 0)
        body = self.body()
        handler.command, handler._body = "POST", lambda: body
        code, result = handler.handle_api()
        self.assertEqual((code, result["revision"], result["schema"]), (200, 1, 1))
        self.assertIn("qualification", result)
        handler.command = "DELETE"
        with self.assertRaises(Fault) as error:
            handler.handle_api()
        self.assertEqual(error.exception.status, 405)

    def test_unqualified_vf_route_is_visible_and_cannot_launch(self):
        self.pool.stop()
        body = self.body(**{V100_UUID: True})
        self.gpus.update(body)  # Persisting an intention does not start a process.
        view = self.gpus.view()
        row = next(row for row in view["devices"] if row["id"] == V100_UUID)
        self.assertFalse(row["available"])
        self.assertFalse(view["qualification"]["native_thunder"]["ready"])
        self.assertFalse(view["qualification"]["mixed_gpu"]["ready"])
        with self.assertRaises(EngineBusy):
            self.gpus.demand({"id": INKLING_POOL, "gpu": GPU_POOL})

    def test_no_uuid_or_duplicate_observation_cannot_bind_a_device(self):
        self.rows = [{"name": "RTX 5080", "index": 0}]
        self.assertEqual(self.gpus.view()["devices"], [])
        self.rows = [{"id": RTX_UUID, "name": "RTX 5080"}] * 2
        with self.assertRaisesRegex(Fault, "duplicate physical"):
            self.gpus._discover(fresh=True)


class PinTests(unittest.TestCase):
    def test_vendored_source_and_payload_manifests_are_frozen(self):
        lock = vf.load_lock(verify_source=True)
        self.assertEqual(lock["source"]["commit"], vf.SOURCE_COMMIT)
        self.assertEqual(len(lock["release"]["files_sha256"]), 53)
        self.assertFalse(lock["qualification"]["mixed_gpu"])

    def test_changed_file_map_rejects_even_with_correct_release_label(self):
        lock = vf.load_lock()
        lock["release"]["files_sha256"]["bin/vf"] = "0" * 64
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "lock.json"
            path.write_text(json.dumps(lock))
            with self.assertRaisesRegex(ValueError, "file manifest differs"):
                vf.load_lock(path)

    def test_guest_recipe_cannot_replace_proxy_or_escape_package(self):
        good = wrapper()
        parsed = vf.guest_recipe(good)
        self.assertIn("lib/libcuda.so.1", parsed["files_sha256"])
        for key, value in (("source_commit", "0" * 40), ("release_sha256", "0" * 64),
                           ("root", "/home/v100/../other"), ("cuda12", "/tmp/lib:/evil"),
                           ("files_sha256", {"bin/vf": "0" * 64})):
            with self.subTest(key=key), self.assertRaises(ValueError):
                vf.guest_recipe({**good, key: value})

    def test_guest_recipe_requires_the_volta_supported_driver_branch(self):
        good = wrapper()
        for version in ("535.183.01", "570.86.10", "590.1", "5800.178.04", "0580.178.04"):
            with self.subTest(version=version), self.assertRaisesRegex(ValueError, "R580"):
                vf.guest_recipe({**good, "driver_version": version})
        for version in ("580.173.02", "580.178.04", "580.196.07"):
            with self.subTest(version=version):
                parsed = vf.guest_recipe({**good, "driver_version": version})
                self.assertEqual(parsed["driver_version"], version)

    def test_primitive_cuda_results_do_not_qualify_model_runtime(self):
        import hashlib
        recipe = {"alias": INKLING_POOL, "physical_devices": ["rtx5080", "v100"],
                  "v100_uuid": V100_UUID, "volta_forever": wrapper(),
                  "rpc_library_dirs": ["/home/v100/strata/lib"],
                  "backend_sha256": "b" * 64, "rpc_sha256": "c" * 64,
                  "model_identity": {"sha256": "d" * 64, "bytes": 100},
                  "context": 32768}
        with self.assertRaisesRegex(ValueError, "model qualification"):
            vf.require_pool(recipe)
        lock = vf.load_lock()
        lock["qualification"]["mixed_gpu"] = True
        with patch.object(vf, "load_lock", return_value=lock), self.assertRaisesRegex(ValueError, "model qualification"):
            vf.require_pool(recipe)  # A broad flag cannot qualify a different recipe.
        with tempfile.TemporaryDirectory() as directory:
            fingerprint = vf.pool_fingerprint(recipe)
            path = Path(directory) / "evidence.json"
            proof = {"schema": "9to1.volta-forever-pool-qualification/v1", "recipe_sha256": fingerprint,
                     "qualification_scope": "fixed-inkling-completed-greedy-fixture",
                     "finish_reason": "stop", "final_content": "READY", "expected_final": "READY",
                     "completion_tokens": 1, "max_tokens": 128,
                     "greedy_match": True, "dual_allocations_observed": True, "stop_verified": True,
                     "baseline_output_sha256": "e" * 64, "candidate_output_sha256": "e" * 64}
            path.write_text(json.dumps(proof))
            path.chmod(0o600)
            recipe["volta_forever_qualification"] = {
                "schema": proof["schema"], "recipe_sha256": fingerprint,
                "evidence_path": str(path), "evidence_sha256": hashlib.sha256(path.read_bytes()).hexdigest()}
            self.assertEqual(vf.require_pool(recipe)["payload_sha256"], vf.PAYLOAD_TREE)
            path.chmod(0o660)
            with self.assertRaisesRegex(ValueError, "owned, protected and bounded"):
                vf.require_pool(recipe)
            path.chmod(0o600)
            for changes in ({"context": 65536}, {"rpc_sha256": "f" * 64},
                            {"volta_forever": {**wrapper(), "driver_version": "580.199.01"}},
                            {"volta_forever": {**wrapper(), "cuda12_files_sha256": {"libcublas.so.12": "f" * 64}}}):
                with self.subTest(changes=changes), self.assertRaisesRegex(ValueError, "model qualification"):
                    vf.require_pool({**recipe, **changes})
            path.write_text(json.dumps({**proof, "greedy_match": False}))
            with self.assertRaisesRegex(ValueError, "evidence changed"):
                vf.require_pool(recipe)

    def test_rpc_wire_recipe_carries_verified_payload_and_rejects_substitution(self):
        import pooled_runtime
        recipe = {"alias": INKLING_POOL, "physical_devices": ["rtx5080", "v100"],
                  "launch_id": "a" * 32, "rpc_path": "/home/v100/strata/bin/ggml-rpc-server",
                  "rpc_sha256": "b" * 64, "rpc_library_dirs": ["/home/v100/strata/lib"],
                  "v100_uuid": V100_UUID, "volta_forever": wrapper()}
        wire = pooled_runtime._rpc_recipe(recipe)
        self.assertEqual(wire["volta_forever"]["files_sha256"], vf.load_lock()["release"]["files_sha256"])
        recipe["volta_forever"]["payload_sha256"] = "0" * 64
        with self.assertRaises(pooled_runtime.RuntimeError_):
            pooled_runtime._rpc_recipe(recipe)


if __name__ == "__main__":
    unittest.main()
