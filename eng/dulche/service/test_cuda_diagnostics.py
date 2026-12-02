"""CPU fixtures only: no CUDA library, model, service or device is started."""
from __future__ import annotations

import ctypes
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import unittest
from unittest import mock

import cuda_diagnostics as diagnostic
import cuda_diagnostic_worker as worker
import pooled_runtime as physical
import training_jobs as jobs
import training_gate_resources as custody
from engine_profiles import atomic_json
from state import State


class RuntimeQueryTests(unittest.TestCase):
    def test_real_error_code_is_reported_without_success_or_training_claim(self):
        operation = mock.Mock(return_value=304)
        runtime = mock.Mock(cudaGetDeviceCount=operation)
        loader = mock.Mock(return_value=runtime)
        result = worker.query_runtime("/fixture/libcudart.so.13", loader=loader)
        self.assertEqual(result, {"operation": "cudaGetDeviceCount", "cuda_error_code": 304,
                                  "device_count": None, "cuda_query_succeeded": False})
        loader.assert_called_once_with("/fixture/libcudart.so.13")
        operation.assert_called_once()
        self.assertEqual(operation.argtypes, [ctypes.POINTER(ctypes.c_int)])

    def test_successful_count_uses_only_the_one_declared_call(self):
        def count(pointer):
            pointer._obj.value = 1
            return 0
        operation = mock.Mock(side_effect=count)
        runtime = mock.Mock(cudaGetDeviceCount=operation)
        result = worker.query_runtime("/fixture/library", loader=lambda _: runtime)
        self.assertEqual(result["device_count"], 1)
        self.assertIs(result["cuda_query_succeeded"], True)
        self.assertEqual(runtime.mock_calls, [mock.call.cudaGetDeviceCount(mock.ANY)])

    def test_stop_and_expired_permits_never_allow_cuda_entry(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp)/"control.json"
            atomic_json(path, {"job": "fixture", "action": "stop"})
            with self.assertRaises(InterruptedError):
                worker.wait_for_permit(path, "fixture", 5, clock=lambda: 1, sleep=lambda _: None)
            atomic_json(path, {"job": "fixture", "action": "run", "permit_until_monotonic": 1})
            with self.assertRaises(TimeoutError):
                worker.wait_for_permit(path, "fixture", 2, clock=lambda: 3, sleep=lambda _: None)
            atomic_json(path, {"job": "another", "action": "run", "permit_until_monotonic": 100})
            with self.assertRaisesRegex(ValueError, "another task"):
                worker.wait_for_permit(path, "fixture", 5, clock=lambda: 1, sleep=lambda _: None)

    def test_pins_reject_changed_bytes_and_symlink_parents(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root/"real").mkdir()
            path = root/"real/input"
            path.write_bytes(b"original")
            reference = diagnostic.pin(path)
            self.assertEqual(worker.read_pin(reference), b"original")
            path.write_bytes(b"replacement")
            with self.assertRaisesRegex(ValueError, "pin changed"):
                worker.read_pin(reference)
            (root/"alias").symlink_to(root/"real", target_is_directory=True)
            reference = {"path": str(root/"alias/input"), "sha256": jobs.digest(path)}
            with self.assertRaises(OSError):
                worker.read_pin(reference)


class DiagnosticTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.state = self.root/"state"
        self.state.mkdir()
        self.venv = self.root/"native"
        runtime = self.venv/"lib/python3.12/site-packages/nvidia/cu13/lib/libcudart.so.13"
        runtime.parent.mkdir(parents=True)
        runtime.write_bytes(b"CPU fixture, never loaded")
        cfg = self.venv/"pyvenv.cfg"
        cfg.write_text("fixture")
        lock = self.root/"distribution.json"
        lock.write_text("{}")
        bridge = self.root/"original/bridge"
        bridge.mkdir(parents=True)
        for name in ("alora_backend.py", "alora_backend_worker.py"):
            (bridge/name).write_bytes(Path(diagnostic.__file__).with_name(name).read_bytes())
        self.cache_sources = {key: diagnostic.pin(bridge/name) for key, name in
                              (("backend", "alora_backend.py"), ("worker", "alora_backend_worker.py"))}
        self.spec = {"device": "GPU-6cc11d2c-f0b1-4c95-d8f6-bfc3832655c2",
                     "python": {"path": sys.executable, "sha256": jobs.digest(Path(sys.executable).resolve())},
                     "deployment": {"venv_root": str(self.venv), "root": str(bridge.parent),
                                    "sources": list(self.cache_sources.values())},
                     "recovered_backend": {"pyvenv_cfg": diagnostic.pin(cfg),
                                           "distribution_lock": diagnostic.pin(lock)}}
        deployment = self.root/"deployment.json"
        deployment.write_text(json.dumps(self.spec))
        self.limits = {"ram_mib": 49152, "min_free_ram_mib": 16384, "vram_mib": 8192,
                       "max_gpu_temperature_c": 68, "checkpoint_reserve_bytes": jobs.GiB,
                       "max_checkpoint_bytes": 64*jobs.MiB, "wall_seconds": 180,
                       "startup_timeout_seconds": 150, "progress_timeout_seconds": 120,
                       "checkpoint_grace_seconds": 30}
        self.source = {"id": "source-fixture", "device": self.spec["device"], "limits": self.limits,
                       "arguments": ["--spec", str(deployment), "--spec-sha256", jobs.digest(deployment)],
                       "inputs": [diagnostic.pin(deployment)], "read_only_roots": [str(self.venv)]}
        self.source_sha = "a"*64
        self.workflow_patch = mock.patch.object(jobs.TrainingJobs, "workflow",
                                               return_value=(self.source, self.source_sha))
        self.workflow_patch.start()
        self.addCleanup(self.workflow_patch.stop)
        collector = self.root/"collector.py"
        collector.write_text("raise SystemExit('CPU fixture only')\n")
        with mock.patch("alora_backend.verify_deployment", return_value=self.spec):
            self.task_pin = diagnostic.prepare(self.state, "source-fixture", self.root/"bundle", collector)
        self.task, self.config, _ = diagnostic.verify_task(self.state, self.task_pin)
        self.w = diagnostic.worker_spec(self.task, self.config, self.source)
        self.owner = diagnostic.Diagnostic(self.state, "b"*32)
        (self.owner.root/"output").mkdir(parents=True)
        self.s = {"schema": worker.SCHEMA, "purpose": "cuda-init-diagnostic", "id": self.owner.id,
                  "configuration": self.task["configuration"], "task": self.task_pin,
                  "phase": "waiting", "device": self.spec["device"], "stop_generation": 0,
                  "admission_deadline": time.time()+120, "checkpoint": None,
                  "supervisor_unit": "dulche-cuda-diagnostic-"+self.owner.id+".service",
                  "worker_unit": "dulche-cuda-diagnostic-"+self.owner.id+"-worker.service",
                  "training_started": False, "optimizer_updates": 0, "promotion": False}
        self.owner.save(self.s)
        self.runtime = self.root/"runtime"
        self.runtime.mkdir(mode=0o700)
        self.runtime_patch = mock.patch.object(physical, "_runtime_directory", return_value=self.runtime)
        self.runtime_patch.start()
        self.addCleanup(self.runtime_patch.stop)
        self.process = {"invocation_id": "c"*32, "exec_main_pid": 4242,
                        "unit_started_monotonic": 100, "cgroup": "/user.slice/"+self.s["worker_unit"],
                        "pid": 4242, "starttime_ticks": 500, "cgroup_identity": {"device": 1, "inode": 2}}
        self.props = {"LoadState": "loaded", "ActiveState": "inactive", "SubState": "dead",
                      "MainPID": "0", "ExecMainPID": "4242", "InvocationID": "c"*32,
                      "ExecMainStartTimestampMonotonic": "100", "ControlGroup": self.process["cgroup"]}

    def arm(self, process=True):
        self.owner.arm(self.s)
        if process:
            self.s["process"] = dict(self.process)
            atomic_json(self.owner.root/"launch.json", {"fixture": True})
        self.owner.save(self.s)

    def settle_patches(self, *, drained=True, gpu_released=True):
        patches = [
            mock.patch.object(custody, "unit_properties", return_value=self.props),
            mock.patch.object(custody, "cgroup_state", return_value={"empty": drained}),
            mock.patch.object(custody, "process_drained",
                              return_value={"verified": drained, "process_gone": drained, "cgroup_empty": drained}),
            mock.patch.object(jobs, "gpu_sample", return_value={"visible_gpu_pids": [] if gpu_released else [4242],
                                                               "worker_vram_mib": 0 if gpu_released else 1}),
            mock.patch.object(jobs, "run", return_value=None)]
        stack = __import__("contextlib").ExitStack()
        for patch in patches:
            stack.enter_context(patch)
        return stack

    def test_preparation_is_inert_and_full_resource_limits_are_preserved(self):
        self.assertFalse((self.state/"training/jobs").exists())
        self.assertEqual(self.w["limits"]["ram_mib"], 49152)
        self.assertEqual(self.w["limits"]["min_free_ram_mib"], 16384)
        self.assertEqual(self.w["limits"]["vram_mib"], 8192)
        self.assertEqual(self.w["limits"]["max_gpu_temperature_c"], 68)
        self.assertEqual(self.w["limits"]["checkpoint_reserve_bytes"], jobs.GiB)
        self.assertEqual(self.w["limits"]["wall_seconds"], 20)
        self.assertEqual(self.w["read_only_roots"], self.source["read_only_roots"])
        refs = {p["path"] for p in self.w["inputs"]}
        for key in ("runtime_library", "collector", "worker_source", "distribution_lock", "strace"):
            self.assertIn(self.config[key]["path"], refs)
        for reference in self.cache_sources.values():
            self.assertIn(reference["path"], refs)
        self.assertEqual(self.config["cache_configuration"], self.cache_sources)
        self.assertFalse((self.root/"bundle/cache").exists())
        self.assertNotIn("/home/jacob/.local/share/alora-accelerated-kernels", self.w["read_only_roots"])

    def test_frozen_bootstrap_executes_verified_source_and_refuses_unknown_operation(self):
        result = subprocess.run([self.task["executable"]["path"], "--not-a-mode"],
                                capture_output=True, text=True, timeout=5)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("immutable diagnostic operation", result.stderr)

    def test_changed_resource_provenance_refuses_before_launch(self):
        self.source["limits"] = {**self.limits, "max_gpu_temperature_c": 69}
        with self.assertRaisesRegex(ValueError, "provenance changed"):
            diagnostic.verify_task(self.state, self.task_pin)

    def test_changed_cuda_library_is_refused_before_launch(self):
        Path(self.config["runtime_library"]["path"]).write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "pin changed"):
            diagnostic.verify_task(self.state, self.task_pin)

    def test_cache_source_drift_is_refused_before_launch(self):
        Path(self.cache_sources["worker"]["path"]).write_text("raise RuntimeError('replacement')\n")
        with mock.patch.object(jobs, "run") as run:
            with self.assertRaisesRegex(ValueError, "pin changed"):
                diagnostic.launch(self.state, self.task_pin)
            run.assert_not_called()

    def test_cache_binding_must_match_the_original_workflow_source(self):
        spec = {**self.spec, "deployment": {**self.spec["deployment"],
                "sources": [self.cache_sources["backend"], self.cache_sources["backend"]]}}
        with self.assertRaisesRegex(ValueError, "unavailable or ambiguous"):
            diagnostic.cache_sources(spec)

    def test_original_cache_configuration_runs_before_the_only_cuda_call(self):
        output = self.owner.root/"output"
        control = self.owner.root/"control.json"
        atomic_json(control, {"job": self.owner.id, "action": "run",
                              "permit_until_monotonic": time.monotonic()+10})
        atomic_json(output/"trace-setup.json", {"pid": os.getpid(),
                    "configuration": self.task["configuration"], "purpose": "cuda-init-diagnostic"})
        original_read = Path.read_text
        def read(path, *args, **kwargs):
            if path == Path("/proc/self/status"):
                return "TracerPid: 123\n"
            return original_read(path, *args, **kwargs)
        expected = {"USE_HUB_KERNELS": "NO", "NVIDIA_TF32_OVERRIDE": "0",
                    "OMP_NUM_THREADS": "2", "MKL_NUM_THREADS": "2",
                    "TORCH_HOME": str(output/"cache/torch"), "TORCH_EXTENSIONS_DIR": str(output/"cache/torch"),
                    "TRITON_CACHE_DIR": str(output/"cache/triton"), "CUDA_CACHE_PATH": str(output/"cache/cuda"),
                    "HF_HOME": str(output/"cache/huggingface"), "HF_HUB_OFFLINE": "1",
                    "TRANSFORMERS_OFFLINE": "1", "PYTHONDONTWRITEBYTECODE": "1"}
        def query(path):
            self.assertEqual(path, self.config["runtime_library"]["path"])
            self.assertEqual({key: os.environ[key] for key in expected}, expected)
            for name in ("torch", "triton", "cuda", "huggingface"):
                self.assertEqual((output/"cache"/name).stat().st_mode & 0o777, 0o700)
            return {"operation": "cudaGetDeviceCount", "cuda_error_code": 304,
                    "device_count": None, "cuda_query_succeeded": False}
        with mock.patch.dict(os.environ, {}, clear=False), mock.patch.object(sys, "dont_write_bytecode", False), \
             mock.patch.object(worker, "context", return_value=(self.owner.id, output, control)), \
             mock.patch.object(Path, "read_text", new=read), \
             mock.patch.object(worker, "query_runtime", side_effect=query) as operation:
            worker.probe(self.config, self.task["configuration"])
            self.assertTrue(sys.dont_write_bytecode)
            operation.assert_called_once()
        result = jobs.json_file(output/"result.json")
        self.assertEqual(result["cache_configuration"], self.cache_sources)
        self.assertEqual(result["cache_environment"], expected)
        self.assertEqual(result["optimizer_updates"], 0)
        self.assertFalse(result["training_started"])

    def test_cache_loader_executes_verified_functions_without_top_level_donor_actions(self):
        marker = self.root/"must-not-exist"
        source = Path(self.cache_sources["worker"]["path"])
        source.write_text("from pathlib import Path\nPath("+repr(str(marker))+").touch()\n" +
                          source.read_text().replace("from __future__ import annotations\n", ""))
        references = {**self.cache_sources, "worker": diagnostic.pin(source)}
        output = self.root/"cache-fixture"
        output.mkdir()
        with mock.patch.dict(os.environ, {}, clear=False), mock.patch.object(sys, "dont_write_bytecode", False):
            worker.configure_caches({"cache_configuration": references}, output)
        self.assertFalse(marker.exists())
        self.assertTrue((output/"cache/cuda").is_dir())

    def test_lost_owner_ack_does_not_overwrite_owner_progress_or_duplicate(self):
        created = []
        def lose(args, **kwargs):
            ident = args[-1]
            owner = diagnostic.Diagnostic(self.state, ident)
            status = jobs.json_file(owner.file)
            self.assertEqual(status["phase"], "waiting")
            self.assertFalse((owner.root/"launch.json").exists())
            status["phase"] = "running"
            owner.save(status)
            created.append(owner)
            raise RuntimeError("fixture lost acknowledgement")
        with mock.patch.object(jobs, "run", side_effect=lose):
            result = diagnostic.launch(self.state, self.task_pin)
        self.assertEqual(len(created), 1)
        self.assertEqual(jobs.json_file(created[0].file)["phase"], "running")
        self.assertEqual(jobs.json_file(created[0].root/"owner-dispatch.json")["acknowledgement"], "unknown")
        self.assertFalse(result["training_started"])

    def test_global_stop_prevents_even_owner_dispatch(self):
        db = State(self.state)
        self.addCleanup(db.db.close)
        db.set("stop_all", True)
        with mock.patch.object(jobs, "run") as run:
            with self.assertRaisesRegex(ValueError, "Global Stop"):
                diagnostic.launch(self.state, self.task_pin)
            run.assert_not_called()

    def test_stop_then_clear_during_expensive_preflight_cannot_adopt_new_generation(self):
        db = State(self.state)
        self.addCleanup(db.db.close)
        original = diagnostic.verify_task
        def stopped_preflight(*args):
            value = original(*args)
            db.set("stop_all", True)
            db.set("stop_generation", 1)
            db.set("stop_all", False)
            return value
        with mock.patch.object(diagnostic, "verify_task", side_effect=stopped_preflight), \
             mock.patch.object(jobs, "run") as run:
            with self.assertRaisesRegex(ValueError, "Stop changed"):
                diagnostic.launch(self.state, self.task_pin)
            run.assert_not_called()

    def test_stop_at_owner_dispatch_boundary_records_proven_no_effect(self):
        db = State(self.state)
        self.addCleanup(db.db.close)
        original = diagnostic.Diagnostic.save
        changed = [False]
        def stopped_publication(owner, value):
            original(owner, value)
            if not changed[0]:
                changed[0] = True
                db.set("stop_generation", 1)
        with mock.patch.object(diagnostic.Diagnostic, "save", new=stopped_publication), \
             mock.patch.object(jobs, "run") as run:
            result = diagnostic.launch(self.state, self.task_pin)
            run.assert_not_called()
        owner = diagnostic.Diagnostic(self.state, result["id"])
        self.assertEqual(jobs.json_file(owner.file)["phase"], "cancelled")
        self.assertTrue(jobs.json_file(owner.file)["owner_process_never_dispatched"])
        self.assertEqual(jobs.json_file(owner.root/"owner-dispatch.json")["acknowledgement"], "not-issued")

    def test_final_stop_generation_fence_prevents_worker_dispatch(self):
        db = State(self.state)
        self.addCleanup(db.db.close)
        db.set("stop_generation", 1)
        with mock.patch.object(self.owner, "arm") as arm, mock.patch.object(self.owner.trainer, "_start_worker") as start:
            result = self.owner.run_claimed(self.s, self.task, self.config, self.w)
        arm.assert_not_called()
        start.assert_not_called()
        self.assertEqual(result["phase"], "cancelled")

    def test_replacement_invocation_is_not_stopped_or_unfenced(self):
        self.arm()
        self.props.update(InvocationID="d"*32, ExecMainPID="999", ExecMainStartTimestampMonotonic="999")
        with self.settle_patches(), mock.patch.object(jobs, "run") as run:
            with self.assertRaisesRegex(ValueError, "identity changed"):
                self.owner.settle(self.s)
            run.assert_not_called()
        self.assertTrue(Path(self.s["physical_fence"]["path"]).exists())

    def test_live_failed_process_keeps_physical_fence(self):
        self.arm()
        self.props.update(ActiveState="failed", SubState="failed", MainPID="4242")
        with self.settle_patches(drained=False):
            self.assertFalse(self.owner.settle(self.s))
        self.assertEqual(self.s["phase"], "outcome-unknown")
        self.assertFalse(self.s["worker_stop_verified"])
        self.assertTrue(Path(self.s["physical_fence"]["path"]).exists())

    def test_process_drain_without_device_release_keeps_physical_fence(self):
        self.arm()
        with self.settle_patches(gpu_released=False):
            self.assertFalse(self.owner.settle(self.s))
        self.assertTrue(self.s["worker_stop_verified"])
        self.assertFalse(self.s["worker_gpu_release_verified"])
        self.assertTrue(Path(self.s["physical_fence"]["path"]).exists())

    def test_exact_settlement_retires_only_its_existing_physical_fence(self):
        self.arm()
        with self.settle_patches():
            self.assertTrue(self.owner.settle(self.s))
        self.assertTrue(self.s["worker_stop_verified"])
        self.assertTrue(self.s["worker_gpu_release_verified"])
        self.assertFalse(Path(self.s["physical_fence"]["path"]).exists())

    def test_no_spawn_boundary_after_arming_can_be_reconciled(self):
        self.arm(process=False)
        with mock.patch.object(custody, "unit_properties", return_value={"LoadState": "not-found"}), \
             mock.patch.object(jobs, "run") as run:
            self.assertTrue(self.owner.settle(self.s))
            run.assert_not_called()
        self.assertTrue(self.s["process_never_dispatched"])
        self.assertFalse(Path(self.s["physical_fence"]["path"]).exists())

    def test_unknown_dispatch_without_witness_retains_custody(self):
        self.arm(process=False)
        atomic_json(self.owner.root/"launch.json", {"fixture": True})
        with mock.patch.object(custody, "unit_properties", return_value={"LoadState": "not-found"}):
            self.assertFalse(self.owner.settle(self.s))
        self.assertEqual(self.s["phase"], "outcome-unknown")
        self.assertTrue(Path(self.s["physical_fence"]["path"]).exists())

    def test_foreign_fence_content_is_not_retired_even_with_updated_hash(self):
        self.arm()
        path = Path(self.s["physical_fence"]["path"])
        record = jobs.json_file(path)
        record["id"] = "f"*32
        atomic_json(path, record)
        self.s["physical_fence"]["sha256"] = jobs.digest(path)
        with self.assertRaisesRegex(ValueError, "fence owner differs"):
            self.owner.settle(self.s)
        self.assertTrue(path.exists())

    def result(self, **changes):
        value = {"schema": worker.SCHEMA, "purpose": "cuda-init-diagnostic",
                 "configuration": self.task["configuration"], "job": self.owner.id,
                 "pid": 4242, "starttime_ticks": 500, "operation": "cudaGetDeviceCount",
                 "runtime_library": self.config["runtime_library"],
                 "cache_configuration": self.config["cache_configuration"], "cuda_error_code": 304,
                 "device_count": None, "cuda_query_succeeded": False, "training_started": False,
                 "optimizer_updates": 0, "promotion": False, "process_stop_verified": False}
        value.update(changes)
        return value

    def run_result(self, *, lost_ack=False, **changes):
        def start(w, s, job):
            atomic_json(job/"launch.json", {"fixture": True})
            atomic_json(job/"output/result.json", self.result(**changes))
            if lost_ack:
                raise RuntimeError("fixture lost worker acknowledgement")
            return 4242, time.time()
        def observe(s, w):
            s["process"] = dict(self.process)
            self.owner.save(s)
            return self.props
        with self.settle_patches(), \
             mock.patch.object(self.owner.trainer, "_start_worker", side_effect=start) as started, \
             mock.patch.object(self.owner, "observe", side_effect=observe):
            result = self.owner.run_claimed(self.s, self.task, self.config, self.w)
        self.assertEqual(started.call_count, 1)
        return result

    def test_cuda304_is_a_completed_measurement_with_zero_training_claim(self):
        result = self.run_result()
        self.assertEqual(result["phase"], "completed")
        self.assertEqual(result["result"]["cuda_error_code"], 304)
        self.assertFalse(result["result"]["cuda_query_succeeded"])
        self.assertFalse(result["training_started"])
        self.assertEqual(result["optimizer_updates"], 0)
        self.assertFalse(result["promotion"])
        self.assertTrue(result["physical_fence_retired"])

    def test_lost_worker_ack_reconciles_only_observed_same_effect(self):
        result = self.run_result(lost_ack=True)
        self.assertEqual(result["phase"], "completed")
        self.assertFalse(result["start_acknowledged"])
        self.assertEqual(result["process"]["pid"], 4242)
        self.assertTrue(result["worker_gpu_release_verified"])

    def test_invalid_training_claim_in_diagnostic_result_is_rejected(self):
        result = self.run_result(training_started=True)
        self.assertEqual(result["phase"], "failed")
        self.assertIn("truthfulness differs", result["reason"])
        self.assertTrue(result["physical_fence_retired"])

    def test_wrong_configuration_result_is_rejected_after_safe_settlement(self):
        result = self.run_result(configuration={"path": "/foreign", "sha256": "f"*64})
        self.assertEqual(result["phase"], "failed")
        self.assertTrue(result["worker_stop_verified"])
        self.assertTrue(result["physical_fence_retired"])

    def test_telemetry_failure_is_explicit_and_has_no_gpu_effect(self):
        with mock.patch.object(self.owner.trainer, "_resource_sample", side_effect=RuntimeError("fixture")):
            with self.assertRaises(RuntimeError):
                self.owner.sample(self.source, self.s)
        with mock.patch.object(self.owner.trainer, "_resource_sample", side_effect=ValueError("pmon unavailable")):
            value = self.owner.sample(self.source, self.s)
        self.assertEqual(value["causes"], ["telemetry-unavailable"])
        self.assertFalse((self.owner.root/"launch.json").exists())

    def test_cancelled_waiting_task_never_takes_a_physical_claim(self):
        atomic_json(self.owner.root/"cancel.json", {})
        with mock.patch.object(custody, "unit_properties", return_value={"MainPID": str(os.getpid())}), \
             mock.patch.object(diagnostic, "training_claim") as claim:
            result = self.owner.supervise()
        claim.assert_not_called()
        self.assertEqual(result["phase"], "cancelled")

    def test_busy_admission_expires_without_worker_or_physical_claim(self):
        now = [100.]
        self.s["admission_deadline"] = 104.
        self.owner.save(self.s)
        def sleep(seconds):
            now[0] += seconds
        with mock.patch.object(custody, "unit_properties", return_value={"MainPID": str(os.getpid())}), \
             mock.patch.object(self.owner, "sample", return_value={"causes": ["gpu-competing-work"]}), \
             mock.patch.object(diagnostic.time, "time", side_effect=lambda: now[0]), \
             mock.patch.object(diagnostic.time, "sleep", side_effect=sleep), \
             mock.patch.object(diagnostic, "training_claim") as claim:
            result = self.owner.supervise()
        claim.assert_not_called()
        self.assertEqual(result["phase"], "expired")
        self.assertFalse((self.owner.root/"launch.json").exists())

    def test_restart_reconciles_old_effect_and_never_runs_cuda_again(self):
        self.arm()
        self.s["dispatch_monotonic"] = 10.
        self.owner.save(self.s)
        def settle(s):
            s["physical_fence_retired"] = True
            return True
        with mock.patch.object(custody, "unit_properties", return_value={"MainPID": str(os.getpid())}), \
             mock.patch.object(self.owner, "settle", side_effect=settle), \
             mock.patch.object(self.owner, "run_claimed") as run:
            result = self.owner.supervise()
        run.assert_not_called()
        self.assertEqual(result["phase"], "interrupted")


if __name__ == "__main__":
    unittest.main()
