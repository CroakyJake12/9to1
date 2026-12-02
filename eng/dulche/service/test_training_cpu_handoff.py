"""CPU-only custody regressions. Native inference and system services are not started."""
from __future__ import annotations

import contextlib
import hashlib
import json
import os
from pathlib import Path
import socket
import sqlite3
import struct
import subprocess
import sys
import tempfile
import threading
from concurrent.futures import ThreadPoolExecutor
from types import SimpleNamespace
import unittest
from unittest import mock

import engines
from engine_profiles import EngineBusy, atomic_json
from engine_readiness import ReadinessReceipts
from resource_transitions import ResourceWindows
from state import Fault, State
import training_cpu_handoff as cpu
import training_handoff as handoff
import training_park as legacy
from test_resource_transitions import Context


class CpuCustodyTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.manager = mock.Mock(root=self.root)
        self.manager._change.side_effect = lambda **_: contextlib.nullcontext()
        self.process = {"pid": 123, "exec_main_pid": 123, "starttime_ticks": 200,
                        "invocation_id": "a"*32, "unit_started_monotonic": 2,
                        "cgroup": "/user.slice/cpu.service",
                        "cgroup_identity": {"device": 10, "inode": 20}}
        self.rec = {"port": 18700, "key": "private-fixture-key", "path": "/fixture.gguf", "adapter_paths": []}
        self.prior = {"backend": cpu.BACKEND, "model": "cpu", "unit": "cpu.service",
                      "process": self.process, "record_sha256": "b"*64, "profile_sha256": "c"*64,
                      "resource_owner": "cycle:fixture", "port": 18700,
                      "before_memory": {"rss_bytes": 12*1024**3},
                      "weights": [{"path": "/fixture.gguf", "stat": {
                          "size_bytes": 8*1024**3, "device": os.makedev(8, 1), "inode": 42}}]}
        self.frozen = False
        self.effects = []
        self.owned = self.patch(cpu, "_owned", return_value=(self.rec, {"idle_seconds": 5}, self.process, "b"*64))
        self.patch(cpu, "_group", side_effect=lambda p: contextlib.nullcontext(17))
        self.patch(cpu, "_frozen", side_effect=lambda fd: self.frozen)
        def freeze(fd, value):
            self.assertEqual(fd, 17)
            self.effects.append(("freeze", value))
            self.frozen = value
        self.freeze = self.patch(cpu, "_freeze", side_effect=freeze)
        self.request = self.patch(cpu, "_request", return_value={"build_info": cpu.BUILD, "is_sleeping": True})
        self.sockets = self.patch(cpu, "_socket_evidence", return_value={"1": 99})
        self.memory = {"rss_bytes": 64*cpu.MiB, "anonymous_bytes": 32*cpu.MiB,
                       "kernel_bytes": 4*cpu.MiB, "file_cache_bytes": 8*1024**3,
                       "cgroup_current_bytes": 8*1024**3, "swap_bytes": 0}
        self.released = self.patch(cpu, "_released", return_value=self.memory)
        self.wake = self.patch(cpu, "wake")
        self.patch(engines, "_memory", return_value={"MemAvailable": 64*1024**2})

    def patch(self, target, name, **kwargs):
        p = mock.patch.object(target, name, **kwargs)
        value = p.start()
        self.addCleanup(p.stop)
        return value

    def journal(self):
        atomic_json(cpu._journal_path(self.manager, self.prior),
                    {**cpu._binding(self.prior), "phase": "sleep-observed"})

    def test_native_sleep_freezes_retained_owner_and_measures_actual_capacity(self):
        result = cpu.park(self.manager, self.prior)
        self.assertTrue(result["release_verified"])
        self.assertEqual(result["released_vram_mib"], 0)
        self.assertTrue(result["server_retained"])
        self.assertFalse(result["kv_preserved"])
        self.assertEqual(result["retained_memory"]["file_cache_bytes"], 8*1024**3)
        self.assertEqual(self.effects, [("freeze", True)])
        self.assertEqual(cpu._journal(self.manager, self.prior)["phase"], "frozen")
        self.assertEqual({c.args[2] for c in self.request.call_args_list}, {"/props"})
        self.wake.assert_not_called()

    def test_busy_native_queue_never_reaches_freeze(self):
        self.request.return_value["is_sleeping"] = False
        with mock.patch.object(cpu.time, "monotonic", side_effect=[0, 100]):
            with self.assertRaisesRegex(Fault, "idle sleep"):
                cpu.park(self.manager, self.prior)
        self.freeze.assert_not_called()

    def test_a_wake_race_that_remaps_weights_always_thaws(self):
        self.released.side_effect = Fault(409, "model mapping remains")
        with self.assertRaisesRegex(Fault, "mapping"):
            cpu.park(self.manager, self.prior)
        self.assertEqual(self.effects, [("freeze", True), ("freeze", False)])
        self.wake.assert_not_called()

    def test_process_replacement_after_freeze_thaws_only_original_descriptor(self):
        self.owned.side_effect = [(self.rec, {"idle_seconds": 5}, self.process, "b"*64),
                                  Fault(409, "invocation changed")]
        with self.assertRaisesRegex(Fault, "invocation"):
            cpu.park(self.manager, self.prior)
        self.assertEqual(self.effects, [("freeze", True), ("freeze", False)])

    def test_stop_after_freeze_thaws_without_retiring_the_model(self):
        checks = mock.Mock(side_effect=[None, None, Fault(409, "Stop generation changed")])
        with mock.patch.object(cpu.signal, "pidfd_send_signal") as signal_process:
            with self.assertRaisesRegex(Fault, "Stop"):
                cpu.park(self.manager, self.prior, check=checks)
        signal_process.assert_not_called()
        self.assertEqual(self.effects, [("freeze", True), ("freeze", False)])

    def test_frozen_recovery_requires_exact_durable_owner_and_revalidates_release(self):
        self.journal()
        self.frozen = True
        result = cpu.park(self.manager, self.prior)
        self.assertTrue(result["recovered_after_interruption"])
        self.freeze.assert_not_called()
        self.request.assert_not_called()

    def test_frozen_interrupted_release_with_unsettled_memory_is_thawed(self):
        self.journal()
        self.frozen = True
        self.released.side_effect = Fault(409, "retained RAM")
        with self.assertRaisesRegex(Fault, "RAM"):
            cpu.park(self.manager, self.prior)
        self.assertEqual(self.effects, [("freeze", False)])

    def test_unknown_frozen_owner_is_never_thawed_or_claimed(self):
        self.frozen = True
        with self.assertRaises(FileNotFoundError):
            cpu.park(self.manager, self.prior)
        self.freeze.assert_not_called()
        self.assertFalse(cpu.parked(self.manager, self.prior))

    def test_disconnected_or_unknown_request_socket_refuses_before_freeze(self):
        self.sockets.side_effect = Fault(409, "request still owns work")
        with self.assertRaisesRegex(Fault, "request"):
            cpu.park(self.manager, self.prior)
        self.freeze.assert_not_called()

    def test_restore_reuses_original_owner_and_only_explicit_wake(self):
        self.journal()
        self.frozen = True
        result = cpu.restore(self.manager, self.prior)
        self.assertTrue(result["restored"])
        self.assertEqual(result["process"], self.process)
        self.assertFalse(result["kv_preserved"])
        self.assertEqual(self.effects, [("freeze", False)])
        self.wake.assert_called_once_with(self.manager, self.rec)

    def test_restore_without_ram_preserves_the_frozen_owner(self):
        self.journal()
        self.frozen = True
        with mock.patch.object(engines, "_memory", return_value={"MemAvailable": 1024}):
            with self.assertRaisesRegex(Fault, "RAM"):
                cpu.restore(self.manager, self.prior)
        self.freeze.assert_not_called()
        self.wake.assert_not_called()

    def test_manual_suspend_retires_only_the_proven_empty_original_pidfd(self):
        self.journal()
        self.frozen = True
        with mock.patch.object(cpu.os, "pidfd_open", return_value=10001) as open_pid, \
             mock.patch.object(cpu.os, "close") as close_pid, \
             mock.patch.object(cpu.signal, "pidfd_send_signal") as send, \
             mock.patch.object(cpu.custody, "process_drained", return_value={"verified": True}):
            result = cpu.restore(self.manager, self.prior, load=False)
        self.assertTrue(result["operator_suspended"])
        open_pid.assert_called_once_with(123)
        send.assert_called_once_with(10001, cpu.signal.SIGTERM)
        close_pid.assert_called_once_with(10001)
        self.wake.assert_not_called()

    def test_manual_override_during_restore_prevents_wake(self):
        self.journal()
        self.frozen = True
        check = mock.Mock(side_effect=[True, True, False])
        with self.assertRaisesRegex(Fault, "before thaw"):
            cpu.restore(self.manager, self.prior, check=check)
        self.assertTrue(self.frozen)
        self.wake.assert_not_called()

    def test_refused_handoff_rolls_back_to_same_live_owner_without_replay(self):
        self.request.return_value["is_sleeping"] = False
        result = cpu.restore(self.manager, self.prior)
        self.assertTrue(result["restored"])
        self.assertTrue(result["not_parked"])
        self.freeze.assert_not_called()
        self.wake.assert_not_called()


class EvidenceTests(unittest.TestCase):
    def test_reset_socket_fd_is_not_mistaken_for_no_request(self):
        child_source = ("import socket,sys; listener=socket.socket(); "
            "listener.bind(('127.0.0.1',0)); listener.listen(); "
            "print(listener.getsockname()[1],flush=True); "
            "accepted,_=listener.accept(); print('accepted',flush=True); "
            "sys.stdin.readline(); accepted.close(); listener.close()")
        child = subprocess.Popen([sys.executable, "-B", "-u", "-c", child_source],
                                 stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        try:
            port = int(child.stdout.readline())
            client = socket.create_connection(("127.0.0.1", port), timeout=2)
            self.assertEqual(child.stdout.readline().strip(), "accepted")
            client.setsockopt(socket.SOL_SOCKET, socket.SO_LINGER, struct.pack("ii", 1, 0))
            client.close()
            # This independent process retains the accepted descriptor after
            # the peer reset, even when its TCP row has disappeared.
            with self.assertRaisesRegex(Fault, "request|connected|socket"):
                cpu._socket_evidence(child.pid, port)
        finally:
            child.communicate("done\n", timeout=5)
        self.assertEqual(child.returncode, 0)

    def test_absent_mapping_is_insufficient_when_actual_residual_ram_is_high(self):
        prior = {"weights": [{"stat": {"device": os.makedev(8, 1), "inode": 42}}]}
        memory = {"rss_bytes": 2*cpu.WRAPPER_LIMIT, "anonymous_bytes": 1, "kernel_bytes": 1,
                  "swap_bytes": 0}
        with mock.patch.object(cpu, "_members_only"), \
             mock.patch.object(cpu, "_proc_bytes", return_value=b"1-2 r--p 0 08:01 7 /other\n"), \
             mock.patch.object(cpu, "_memory", return_value=memory):
            with self.assertRaisesRegex(Fault, "wrapper bound"):
                cpu._released(123, 17, prior)

    def test_original_inode_still_mapped_blocks_even_if_its_path_was_renamed(self):
        prior = {"weights": [{"stat": {"device": os.makedev(8, 1), "inode": 42}}]}
        with mock.patch.object(cpu, "_members_only"), \
             mock.patch.object(cpu, "_proc_bytes", return_value=b"1-2 r--p 0 08:01 42 /renamed.gguf (deleted)\n"), \
             mock.patch.object(cpu, "_memory") as memory:
            with self.assertRaisesRegex(Fault, "mapping"):
                cpu._released(123, 17, prior)
        memory.assert_not_called()

    def test_runtime_identity_refuses_symlinks_and_changes_during_hash(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)/"runtime"
            path.write_bytes(b"original")
            link = Path(directory)/"link"
            link.symlink_to(path)
            with self.assertRaises(OSError):
                cpu.file_identity(link, digest=True)
            original = hashlib.file_digest
            def mutate(stream, algo):
                result = original(stream, algo)
                path.write_bytes(b"replacement")
                return result
            with mock.patch.object(cpu.hashlib, "file_digest", side_effect=mutate):
                with self.assertRaisesRegex(Fault, "changed"):
                    cpu.file_identity(path, digest=True)

    def test_real_sqlite_context_checkpoint_is_private_and_recovers_durable_objectives(self):
        with tempfile.TemporaryDirectory() as directory:
            state = State(directory)
            self.addCleanup(state.db.close)
            state.set("objective:fixture", {"phase": "baseline", "checkpoint": "exact"})
            with mock.patch.object(cpu.shutil, "disk_usage", return_value=SimpleNamespace(free=100*1024**3)):
                receipt = cpu.checkpoint(state.directory, "cycle:fixture")
            self.assertFalse(receipt["kv_preserved"])
            self.assertEqual(receipt["integrity_check"], "ok")
            path = Path(receipt["path"])
            self.assertEqual(path.stat().st_mode & 0o777, 0o600)
            self.assertEqual(hashlib.sha256(path.read_bytes()).hexdigest(), receipt["sha256"])
            with sqlite3.connect(path) as db:
                value = json.loads(db.execute("SELECT value FROM config WHERE k='objective:fixture'").fetchone()[0])
            self.assertEqual(value, {"phase": "baseline", "checkpoint": "exact"})

    def test_context_backup_stop_preserves_source_and_publishes_no_false_checkpoint(self):
        with tempfile.TemporaryDirectory() as directory:
            state = State(directory)
            self.addCleanup(state.db.close)
            state.set("fixture", 1)
            with mock.patch.object(cpu.shutil, "disk_usage", return_value=SimpleNamespace(free=100*1024**3)):
                with self.assertRaisesRegex(Fault, "Stop"):
                    cpu.checkpoint(state.directory, "cycle:fixture",
                                   check=mock.Mock(side_effect=Fault(409, "Stop")))
            self.assertEqual(state.get("fixture"), 1)
            self.assertEqual(list((Path(directory)/"training-context").iterdir()), [])
    def test_checkpoint_hash_checks_the_shared_cooperative_deadline(self):
        with tempfile.TemporaryDirectory() as directory:
            state = State(directory)
            self.addCleanup(state.db.close)
            state.set("fixture", "durable")
            clock = [0]
            original = hashlib.sha256
            class TimedHash:
                def __init__(self):
                    self.inner = original()
                def update(self, raw):
                    self.inner.update(raw)
                    clock[0] = 46
                def hexdigest(self):
                    return self.inner.hexdigest()
            def make_hash(*args):
                return original(*args) if args else TimedHash()
            with mock.patch.object(cpu.shutil, "disk_usage", return_value=SimpleNamespace(free=100*1024**3)), \
                 mock.patch.object(cpu.time, "monotonic", side_effect=lambda: clock[0]), \
                 mock.patch.object(cpu.hashlib, "sha256", side_effect=make_hash):
                with self.assertRaisesRegex(Fault, "deadline"):
                    cpu.checkpoint(state.directory, "cycle:fixture")
            self.assertEqual(state.get("fixture"), "durable")
            self.assertEqual(list((Path(directory)/"training-context").iterdir()), [])

    def test_checkpoint_size_admission_precedes_copy_and_preserves_existing_context(self):
        with tempfile.TemporaryDirectory() as directory:
            state = State(directory)
            self.addCleanup(state.db.close)
            state.set("fixture", "durable")
            with mock.patch.object(cpu, "MAX_CONTEXT_BYTES", 128), \
                 mock.patch.object(cpu.sqlite3, "connect") as backup:
                with self.assertRaisesRegex(Fault, "bound"):
                    cpu.checkpoint(state.directory, "cycle:fixture")
            backup.assert_not_called()
            self.assertEqual(state.get("fixture"), "durable")



class IntegrationTests(unittest.TestCase):
    def test_cpu_dispatch_never_refreshes_the_unrelated_primary_cli_context(self):
        receipt = {"backend": cpu.BACKEND, "model": "cpu"}
        with mock.patch.object(legacy, "owner_turn_active") as cli, \
             mock.patch.object(legacy, "refresh_mentor_checkpoint") as backup, \
             mock.patch.object(cpu, "checkpoint", return_value={"kind": "broker"}) as own:
            self.assertFalse(handoff.owner_active(Path("/fixture"), "cpu"))
            result = handoff.checkpoint(Path("/fixture"), "owner", receipt)
        self.assertEqual(result["kind"], "broker")
        cli.assert_not_called()
        backup.assert_not_called()
        own.assert_called_once()

    def test_other_residency_policies_keep_the_original_cpu_launch(self):
        manager = mock.Mock()
        with mock.patch.object(cpu, "profile", return_value={"profile_sha256": "p", "idle_seconds": 30}) as prof:
            for policy in ("always", "resources", "active"):
                with self.subTest(policy=policy), mock.patch.object(cpu, "_policy", return_value=policy):
                    self.assertEqual(cpu.launch_options(manager, "cpu"), ({}, []))
            self.assertEqual(prof.call_count, 3)

    def test_never_profile_adds_only_the_supported_sleep_and_slots_flags(self):
        manager = mock.Mock()
        with mock.patch.object(cpu, "profile", return_value={"profile_sha256": "p", "idle_seconds": 30}), \
             mock.patch.object(cpu, "_policy", return_value="never"):
            record, args = cpu.launch_options(manager, "cpu")
        self.assertEqual(record, {"cpu_sleep_profile": "p", "native_sleep_seconds": 30})
        self.assertEqual(args, ["--sleep-idle-seconds", "30", "--load-mode", "mmap", "--slots"])

    def test_policy_change_cannot_claim_always_for_a_live_sleep_enabled_process(self):
        with tempfile.TemporaryDirectory() as directory:
            manager = engines.EngineManager(directory)
            name = manager._name("cpu")
            (manager.root/(name+".cpu-sleep.json")).write_text("{}")
            atomic_json(manager._record("cpu"), {"native_sleep_seconds": 30})
            with mock.patch.object(engines, "_unit", return_value={"ActiveState": "active"}):
                manager.validate_residency_policy("never")
                for policy in ("always", "resources", "active"):
                    with self.subTest(policy=policy), self.assertRaisesRegex(EngineBusy, "Unload"):
                        manager.validate_residency_policy(policy)
            with mock.patch.object(engines, "_unit", return_value={"ActiveState": "inactive"}):
                manager.validate_residency_policy("always")

    def test_policy_and_frontend_connect_never_block_adapter_state_during_cpu_launch(self):
        from controller import Controller
        for via_frontend in (False, True):
            with self.subTest(frontend=via_frontend), tempfile.TemporaryDirectory() as directory:
                state = State(directory)
                self.addCleanup(state.db.close)
                state.set("policy", "never")
                manager = engines.EngineManager(directory)
                name = manager._name("cpu")
                (manager.root/(name+".cpu-sleep.json")).write_text("{}")
                ctx = Controller.__new__(Controller)
                ctx.lock, ctx.state, ctx.engines = state.lock, state, manager
                ctx.previous_gpu_free, ctx.healthy_since, ctx.bad_samples = {}, None, 0
                ctx.sessions, ctx.leases, ctx.phase, ctx.boot = {}, {}, "ready", "fixture"
                admitted, read_adapters, changed = threading.Event(), threading.Event(), threading.Event()
                active = []
                def launch(*args):
                    self.assertEqual(cpu._policy(manager), "never")
                    admitted.set()
                    self.assertTrue(read_adapters.wait(3))
                    # This is the real State.lock required by adapter_paths.
                    # Bound the probe so the pre-fix inversion fails, not hangs.
                    acquired = state.lock.acquire(timeout=0.5)
                    self.assertTrue(acquired, "Policy blocked adapter State while waiting for launch")
                    try:
                        self.assertEqual(state.get("policy"), "never")
                    finally:
                        state.lock.release()
                    atomic_json(manager._record("cpu"), {"native_sleep_seconds": 30})
                    active.append(True)
                def set_policy():
                    try:
                        if via_frontend:
                            return ctx.frontend("connect", {"session_id": "fixture", "policy": "always"}, os.getpid())
                        return ctx.set_policy("always")
                    finally:
                        changed.set()
                with mock.patch.object(manager, "_launch_under_policy_fence", side_effect=launch), \
                     mock.patch.object(engines, "_unit", side_effect=lambda name: {
                         "ActiveState": "active" if active else "inactive"}), \
                     ThreadPoolExecutor(max_workers=2) as pool:
                    load = pool.submit(manager._launch, {"gpu": "CPU"}, 2048, 4, "verified")
                    self.assertTrue(admitted.wait(3))
                    change = pool.submit(set_policy)
                    changed.wait(0.1)
                    read_adapters.set()
                    load.result(3)
                    with self.assertRaisesRegex(Fault, "admission is active"):
                        change.result(3)
                self.assertEqual(state.get("policy"), "never")
                with mock.patch.object(engines, "_unit", return_value={"ActiveState": "active"}), \
                     self.assertRaisesRegex(Fault, "Unload"):
                    ctx.set_policy("always")

    def test_native_sleep_retires_prior_readiness_without_claiming_a_crash(self):
        with tempfile.TemporaryDirectory() as directory:
            ready = ReadinessReceipts(directory)
            actual = {"managed": True, "state": "unloaded", "native_sleeping": True}
            with mock.patch.object(ready, "_forget_parked") as retire:
                ready.observe({"id": "cpu"}, "cpu.service", {}, {}, actual, None)
            retire.assert_called_once()
            self.assertEqual(actual["state"], "unloaded")

    def test_model_status_observes_sleep_without_using_waking_slots_endpoint(self):
        with tempfile.TemporaryDirectory() as directory:
            manager = engines.EngineManager(directory)
            model = Path(directory)/"model.gguf"
            model.write_bytes(b"GGUF")
            spec = {"id": "fixture", "name": "Fixture", "gpu": "CPU", "engine": "Lightning / llama.cpp",
                    "context": 2048, "slots": 1, "quantization": "Q4", "path": str(model)}
            rec = {"gpu": "CPU", "native_sleep_seconds": 30, "context": 2048}
            atomic_json(manager._record("fixture"), rec)
            requests = []
            def payload(port, path="/health", key=None):
                requests.append(path)
                return {"status": "ok"} if path == "/health" else {"is_sleeping": True}
            with mock.patch.object(engines, "_unit", return_value={"MainPID": "123", "ActiveState": "active"}), \
                 mock.patch.object(manager, "_owns", return_value=True), \
                 mock.patch.object(manager, "_connection", return_value=(18700, "private", "dulche", 123)), \
                 mock.patch.object(cpu, "frozen_unit", return_value=False), \
                 mock.patch.object(cpu, "capabilities", return_value={"supported": True}), \
                 mock.patch.object(engines, "_payload", side_effect=payload), \
                 mock.patch.object(engines, "model_placements", return_value={}):
                actual, _, _ = manager._observe(spec)
            self.assertEqual(actual["state"], "unloaded")
            self.assertTrue(actual["native_sleeping"])
            self.assertEqual(requests, ["/health", "/props"])

    def test_intentional_sleep_does_not_trigger_periodic_crash_recovery_or_wake(self):
        from controller import Controller
        from test_service import Engines, Catalog
        with tempfile.TemporaryDirectory() as directory:
            engine = Engines()
            engine.loaded = False
            original = engine.models
            def models():
                return [{**original()[0], "gpu": "CPU", "managed": True,
                         "native_sleeping": True, "native_sleep_seconds": 30}]
            engine.models = models
            with mock.patch("jobs.shutil.disk_usage", return_value=SimpleNamespace(free=100*1024**3)):
                ctx = Controller(directory, engine, Catalog(), interval=1000)
                try:
                    ctx.set_policy("never")
                    ctx.state.set("model:q", {"want": True, "recovery_owned": True})
                    for _ in range(3):
                        ctx._poll()
                    self.assertEqual(engine.load_count, 0)
                    self.assertFalse(ctx.state.get("recovery:q", {}).get("pending", False))
                finally:
                    ctx.close()
                    ctx.state.db.close()

    def test_window_captures_stop_generation_and_does_not_restore_after_stop_clear(self):
        with tempfile.TemporaryDirectory() as directory:
            ctx = Context(directory)
            self.addCleanup(ctx.state.db.close)
            window = ResourceWindows(ctx)
            doc = {"owner": "fixture", "stop_generation": 7, "phase": "held", "models": []}
            ctx.state.set("training-resource-window", doc)
            ctx.state.set("stop_generation", 8)
            ctx.state.set("stop_all", False)
            with self.assertRaisesRegex(Fault, "Stop"):
                window._check(doc, "cpu", "releasing")
            self.assertFalse(window._check(doc, "cpu", "restoring"))

    def test_capability_discovery_is_the_existing_resource_window_route(self):
        with tempfile.TemporaryDirectory() as directory:
            ctx = Context(directory)
            self.addCleanup(ctx.state.db.close)
            with mock.patch.object(handoff, "capabilities", return_value={"supported": False, "reason": "reload"}):
                code, result = ResourceWindows(ctx).handle("GET", "capabilities", {}, {"model": ["cpu"]})
            self.assertEqual(code, 200)
            self.assertEqual(result["models"][0]["reason"], "reload")


if __name__ == "__main__":
    unittest.main()
