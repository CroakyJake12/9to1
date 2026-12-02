"""Isolated qualification/guard fixtures; never starts hardware or systemd units."""
import contextlib
import copy
import hashlib
import io
import json
import os
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

from engine_profiles import atomic_json, INKLING_POOL, EngineError
from engines import EngineManager
import pool_qualification as qualification
import pooled_engine
import pooled_runtime
import pooled_guard
import native_guard
import volta_forever as vf
from v100_recover import V100_UUID


class CandidateTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.directory = self.root / "candidate"
        self.guard_runtime = self.root / "guard-runtime"
        (self.guard_runtime / "serve").mkdir(parents=True)
        (self.guard_runtime / "serve/thermal_guard.py").write_text("# frozen fixture")
        (self.guard_runtime / "serve/thermal_guard.py").chmod(0o600)
        self.rtx = {"id": "rtx5080", "thermal_policy_version": "active-cooling-v1",
                    "warn_c": 75, "stop_c": 80, "core_grace_s": 10, "core_emergency_c": 85,
                    "memory_stop_c": 80, "allow_simulated": False, "jump_min_c": 75}
        self.v100 = {**self.rtx, "id": "v100", "core_emergency_c": 82,
                     "memory_stop_c": 68, "power_limit_w": 165, "rise_min_c": 75,
                     "jump_c": 10, "rise_c_per_min": 15, "telemetry_timeout_s": 15,
                     "unreadable_timeout_s": 5}
        self.source = {"schema": "dulche-pool-source/v1", "alias": INKLING_POOL,
                       "physical_devices": ["rtx5080", "v100"], "v100_uuid": V100_UUID,
                       "context": 32768, "threads": 4, "split_weights": [1, 3],
                       "backend_sha256": "b" * 64, "rpc_sha256": "c" * 64,
                       "rpc_library_dirs": ["/home/v100/strata/lib"],
                       "model_identity": {"sha256": "d" * 64, "bytes": 100}}
        atomic_json(self.root / "source.json", self.source)
        atomic_json(self.root / "rtx.json", {"devices": [self.rtx]})
        atomic_json(self.root / "v100.json", {"devices": [self.v100]})
        with contextlib.redirect_stdout(io.StringIO()), patch("subprocess.run", side_effect=AssertionError("Preparation must not start any process")):
            qualification.prepare(self.directory, self.root / "source.json", self.guard_runtime,
                                  self.root / "rtx.json", self.root / "v100.json",
                                  "/home/v100/volta-forever", "/home/v100/strata/lib",
                                  ["rtx-fixture.service", "v100-fixture.service"])

    def capture(self):
        observed = {"driver_version": "580.178.04",
                    "cuda12_files_sha256": {"libcublas.so.12": "a" * 64}, "cuda12_symlinks": {}}
        with (patch("v100_recover.owned_vm", return_value=True),
              patch("v100_recover.ssh", return_value=SimpleNamespace(stdout=json.dumps(observed))) as ssh,
              contextlib.redirect_stdout(io.StringIO())):
            qualification.capture_dependencies(self.directory)
        self.assertEqual(ssh.call_args.args, ("python3 -",))
        self.assertNotIn("/home/v100/strata/lib", ssh.call_args.args[0])
        return qualification._read(self.directory / "vf-source.json")

    def test_prepare_preserves_policies_and_only_retargets_candidate_controls(self):
        guard = qualification._read(self.directory / "thermal-config.json")
        for original, row in zip((self.rtx, self.v100), guard["devices"]):
            self.assertEqual(original, {key: row[key] for key in original})
            for field in ("stop_cmd", "kill_cmd", "verify_cmd"):
                self.assertIn("--state-dir", row[field])
                self.assertIn(str(self.directory / "state"), row[field])
                self.assertTrue(row[field][1].startswith(str(self.directory / "service")))
        self.assertEqual(qualification._read(self.root / "source.json"), self.source)
        self.assertEqual(guard["retained_guard_units"], ["rtx-fixture.service", "v100-fixture.service"])
        with self.assertRaisesRegex(ValueError, "never overwrites"):
            qualification.prepare(self.directory, None, None, None, None, None, None,
                                  ["a.service", "b.service"])

    def test_candidate_intent_does_not_grant_production_qualification(self):
        recipe = self.capture()
        intent = self.directory / "state/qualification-intent.json"
        vf.require_candidate(recipe, intent)
        with self.assertRaisesRegex(ValueError, "model qualification"):
            vf.require_pool(recipe)
        with self.assertRaisesRegex(ValueError, "isolated recipe"):
            vf.require_candidate({**recipe, "context": 65536}, intent)
        intent.chmod(0o644)
        with self.assertRaisesRegex(ValueError, "private owned"):
            vf.require_candidate(recipe, intent)

    def test_guard_coverage_requires_exact_candidate_helpers_and_state(self):
        path = self.directory / "thermal-config.json"
        cfg = qualification._read(path)
        pin = SimpleNamespace(config_path=str(path), unit=cfg["guard_unit"])
        with (patch.object(pooled_runtime, "capture_guard", return_value=pin),
              patch.object(pooled_runtime, "guard_policies"),
              patch.object(pooled_engine, "__file__", str(self.directory / "service/pooled_engine.py"))):
            self.assertIs(pooled_engine.guard_coverage(path, state_dir=self.directory / "state"), pin)
            with self.assertRaisesRegex(EngineError, "different state"):
                pooled_engine.guard_coverage(path, state_dir=self.root / "other")
            cfg["devices"][0]["kill_cmd"][1] = "/other/native_guard.py"
            atomic_json(path, cfg)
            with self.assertRaisesRegex(EngineError, "stop path"):
                pooled_engine.guard_coverage(path, state_dir=self.directory / "state")

    def test_modified_snapshot_is_rejected_before_run(self):
        (self.directory / "service/pooled_runtime.py").chmod(0o600)
        (self.directory / "service/pooled_runtime.py").write_text("# changed")
        with self.assertRaisesRegex(ValueError, "service changed"):
            qualification._candidate(self.directory)

    def _results(self):
        recipe = self.capture()
        cfg = qualification._read(self.directory / "candidate.json")
        output = {"content": "READY", "reasoning_content": None, "tool_calls": None}
        result = {"schema": qualification.SCHEMA, "recipe_sha256": vf.pool_fingerprint(recipe),
                  "executed_recipe_sha256": vf.pool_fingerprint(recipe), "finish_reason": "stop",
                  "dual_allocations_observed": True, "stop_verified": True,
                  "seed": cfg["seed"], "max_tokens": cfg["max_tokens"],
                  "completion_tokens": 1, "output": output,
                  "output_sha256": hashlib.sha256(json.dumps(output, sort_keys=True, separators=(",", ":")).encode()).hexdigest(),
                  "prompt_sha256": hashlib.sha256(cfg["prompt"].encode()).hexdigest()}
        for variant in ("baseline", "vf"):
            atomic_json(self.directory / (variant + "-result.json"), {**result, "variant": variant})
        return result

    def test_exact_comparison_produces_scoped_receipt_without_installing(self):
        self._results()
        with contextlib.redirect_stdout(io.StringIO()):
            qualification.finalize(self.directory)
        qualified = qualification._read(self.directory / "qualified-source.json")
        vf.require_pool(qualified)
        self.assertEqual(qualification._read(self.root / "source.json"), self.source)

    def test_comparison_rejects_changed_output_missing_dual_or_unverified_stop(self):
        result = self._results()
        for changes in ({"stop_verified": False}, {"dual_allocations_observed": False},
                        {"variant": "baseline"}, {"output": {"content": "different"}}):
            atomic_json(self.directory / "vf-result.json", {**result, "variant": "vf", **changes})
            with self.subTest(changes=changes), self.assertRaises(ValueError):
                qualification.finalize(self.directory)
        self.assertFalse((self.directory / "qualified-source.json").exists())

    def test_candidate_guard_pin_requires_retained_bindings_and_exact_module(self):
        path = self.directory / "thermal-config.json"
        cfg = qualification._read(path)
        procroot = self.root / "proc"
        proc = procroot / "321"
        proc.mkdir(parents=True)
        (proc / "exe").symlink_to(Path("/usr/bin/python3").resolve())
        (proc / "cwd").symlink_to(self.guard_runtime)
        (proc / "cmdline").write_bytes(b"/usr/bin/python3\0-B\0-m\0serve.thermal_guard\0--config\0" + os.fsencode(path) + b"\0")
        (proc / "stat").write_text("321 (python) " + " ".join(["S"] + ["0"] * 18 + ["123"] + ["0"] * 3))
        group = "/user.slice/user-1000.slice/user@1000.service/app.slice/" + cfg["guard_unit"]
        (proc / "cgroup").write_text("0::" + group + "\n")
        unit = {"MainPID": "321", "ActiveState": "active", "InvocationID": "a" * 32,
                "ControlGroup": group, "BindsTo": " ".join(cfg["retained_guard_units"])}
        realpath = Path
        def paths(value):
            text = str(value)
            if text == "/proc":
                return procroot
            return realpath(value)
        with patch.object(pooled_runtime, "_guard_unit", return_value=unit), patch.object(pooled_runtime, "Path", side_effect=paths):
            pin = pooled_runtime.capture_guard(path)
            self.assertEqual(pin.unit, cfg["guard_unit"])
            module = self.guard_runtime / "serve/thermal_guard.py"
            module.chmod(0o660)
            with self.assertRaisesRegex(RuntimeError, "module differs"):
                pooled_runtime.capture_guard(path)
            module.chmod(0o600)
            unit["BindsTo"] = "rtx-fixture.service"
            with self.assertRaisesRegex(RuntimeError, "both existing"):
                pooled_runtime.capture_guard(path)
            unit["BindsTo"] = " ".join(cfg["retained_guard_units"])
            (self.guard_runtime / "serve/thermal_guard.py").write_text("# replaced")
            with self.assertRaisesRegex(RuntimeError, "module differs"):
                pooled_runtime.capture_guard(path)

    def test_replacement_fence_during_scoped_rpc_observation_is_never_adopted(self):
        manager = EngineManager(state_dir=self.directory / "state")
        record = {"schema": "dulche-pool-runtime/v1", "alias": INKLING_POOL,
                  "physical_devices": ["rtx5080", "v100"], "launch_id": "a" * 32}
        atomic_json(manager._record(INKLING_POOL), record)
        runtime = self.root / "runtime"
        runtime.mkdir()
        fence = runtime / (pooled_runtime.LOCK_NAMES["v100"] + ".unverified.json")
        atomic_json(fence, {"schema": pooled_runtime.RPC_START_SCHEMA, "launch_id": "a" * 32})
        original = pooled_guard.paired_guest_action
        def swap(action, owner, *, expected_record):
            # The old candidate releases after scoped_guest_action's immutable
            # record observation; another state owner acquires the same GPUs.
            atomic_json(fence, {"schema": pooled_runtime.RPC_START_SCHEMA, "launch_id": "b" * 32})
            return original(action, owner, expected_record=expected_record)
        with (patch.dict(os.environ, {"XDG_RUNTIME_DIR": str(runtime)}),
              patch.object(pooled_guard, "paired_guest_action", side_effect=swap),
              patch.object(pooled_runtime, "recover_pooled_rpc") as recover,
              patch.object(pooled_runtime, "stop_pooled_rpc") as stop):
            with self.assertRaisesRegex(EngineError, "another pool owner"):
                pooled_guard.scoped_guest_action("stop", manager)
            recover.assert_not_called()
            stop.assert_not_called()

    def test_reasoning_only_or_wrong_baseline_fingerprint_cannot_finalize(self):
        result = self._results()
        for changes in ({"output": {"content": "", "reasoning_content": "Thinking"}},
                        {"finish_reason": "length"}, {"executed_recipe_sha256": "f" * 64}):
            changed = {**result, "variant": "vf", **changes}
            changed["output_sha256"] = hashlib.sha256(json.dumps(changed["output"], sort_keys=True, separators=(",", ":")).encode()).hexdigest()
            atomic_json(self.directory / "vf-result.json", changed)
            with self.subTest(changes=changes), self.assertRaises(ValueError):
                qualification.finalize(self.directory)

    def test_scoped_guard_never_uses_legacy_vm_escalation(self):
        manager = EngineManager(state_dir=self.directory / "state")
        with (patch.object(pooled_guard, "owns_guest_fences", return_value=False),
              patch.object(pooled_guard, "paired_guest_action") as paired,
              patch.object(pooled_guard, "legacy_guest_action") as legacy,
              patch.object(native_guard, "control_host") as host):
            native_guard.control("stop", manager, scoped=True)
            host.assert_called_once_with("stop", manager, (INKLING_POOL,))
            paired.assert_not_called()
            legacy.assert_not_called()
        atomic_json(manager._record(INKLING_POOL), {"schema": "dulche-pool-runtime/v1",
                    "alias": INKLING_POOL, "physical_devices": ["rtx5080", "v100"], "launch_id": "a" * 32})
        runtime = self.root / "runtime"
        runtime.mkdir()
        fence = runtime / (pooled_runtime.LOCK_NAMES["v100"] + ".unverified.json")
        atomic_json(fence, {"schema": pooled_runtime.RPC_START_SCHEMA, "launch_id": "b" * 32})
        with patch.dict(os.environ, {"XDG_RUNTIME_DIR": str(runtime)}):
            with self.assertRaisesRegex(EngineError, "another pool"):
                pooled_guard.owns_guest_fences(manager)
            atomic_json(fence, {"schema": pooled_runtime.RPC_START_SCHEMA, "launch_id": "a" * 32})
            self.assertTrue(pooled_guard.owns_guest_fences(manager))


if __name__ == "__main__":
    unittest.main()
