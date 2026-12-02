"""Real CPU process checks for pinned recipe custody; no inference or GPU work."""
import errno
import fcntl
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from jobs import Scheduler
import recipe_inputs
from recipe_inputs import sealed_execution, validate_inputs
from state import Fault
import test_run_recovery as recovery_fixtures
from test_service import wait


def pin(path):
    return {"path": str(path), "sha256": hashlib.sha256(path.read_bytes()).hexdigest()}


def script(path, body):
    path.write_text("#!" + sys.executable + " -I\n" + body)
    path.chmod(0o700)
    return pin(path)


class SnapshotTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.exe = self.root / "approved"
        self.exe_pin = script(self.exe, "print('approved bytes')\n")
        self.recipe = {"argv": [str(self.exe)], "input_pins": [self.exe_pin]}

    def test_snapshot_keeps_verified_bytes_and_all_four_seals(self):
        original = self.exe.read_bytes()
        with sealed_execution(self.recipe) as execution:
            fd = execution["pass_fds"][0]
            self.assertEqual(os.read(fd, 8192), original)
            self.assertEqual(execution["sha256"], self.exe_pin["sha256"])
            seals = fcntl.F_SEAL_WRITE | fcntl.F_SEAL_GROW | fcntl.F_SEAL_SHRINK | fcntl.F_SEAL_SEAL
            self.assertEqual(fcntl.fcntl(fd, fcntl.F_GET_SEALS) & seals, seals)
            for mutate in (lambda: os.write(fd, b"x"),
                           lambda: os.ftruncate(fd, 0),
                           lambda: fcntl.fcntl(fd, fcntl.F_ADD_SEALS, fcntl.F_SEAL_WRITE)):
                with self.assertRaises(OSError) as raised:
                    mutate()
                self.assertEqual(raised.exception.errno, errno.EPERM)
        with self.assertRaises(OSError) as raised:
            os.fstat(fd)
        self.assertEqual(raised.exception.errno, errno.EBADF)

    def test_invalid_pin_contracts_are_rejected(self):
        for value in (None, [], [self.exe_pin] * 33,
                      [{**self.exe_pin, "unexpected": True}],
                      [self.exe_pin, self.exe_pin],
                      [{"path": "relative", "sha256": "a" * 64}],
                      [{"path": str(self.exe), "sha256": "A" * 64}]):
            with self.subTest(value=value), self.assertRaises(Fault) as raised:
                validate_inputs({**self.recipe, "input_pins": value})
            self.assertEqual(raised.exception.status, 400)

    def test_executable_must_be_pinned(self):
        other = self.root / "input.json"
        other.write_text("{}")
        with self.assertRaises(Fault):
            validate_inputs({**self.recipe, "input_pins": [pin(other)]})

    def test_linked_leaf_and_parent_are_refused(self):
        alias = self.root / "alias"
        alias.symlink_to(self.exe)
        parent = self.root / "alias-parent"
        parent.symlink_to(self.root, target_is_directory=True)
        for path in (alias, parent / self.exe.name):
            recipe = {"argv": [str(path)], "input_pins": [{"path": str(path), "sha256": self.exe_pin["sha256"]}]}
            with self.subTest(path=path), self.assertRaises(Fault) as raised:
                with sealed_execution(recipe):
                    self.fail("A symlink entered the execution contract")
            self.assertEqual(raised.exception.status, 409)

    def test_snapshot_does_not_grant_execute_permission(self):
        self.exe.chmod(0o600)
        with self.assertRaises(Fault) as raised:
            with sealed_execution(self.recipe):
                self.fail("Non-executable source was promoted")
        self.assertEqual(raised.exception.status, 403)

    def test_snapshot_does_not_bypass_noexec_source_mount(self):
        class Mount:
            f_flag = os.ST_NOEXEC
        with patch("recipe_inputs.os.fstatvfs", return_value=Mount()), self.assertRaises(Fault) as raised:
            with sealed_execution(self.recipe):
                self.fail("Noexec source was promoted")
        self.assertEqual(raised.exception.status, 403)

    def test_changed_input_is_rejected(self):
        self.exe.write_text("#!" + sys.executable + "\nprint('changed')\n")
        with self.assertRaises(Fault) as raised:
            with sealed_execution(self.recipe):
                self.fail("Changed bytes were admitted")
        self.assertEqual(raised.exception.status, 409)

    def test_file_and_aggregate_byte_limits_are_enforced(self):
        large = self.root / "large"
        with large.open("wb") as stream:
            stream.truncate(recipe_inputs.MAX_FILE_BYTES + 1)
        oversized = {"path": str(large), "sha256": "0" * 64}
        with self.assertRaises(Fault):
            with sealed_execution({**self.recipe, "input_pins": [self.exe_pin, oversized]}):
                self.fail("Oversized input was admitted")
        checksum = hashlib.sha256(b"\0" * recipe_inputs.MAX_FILE_BYTES).hexdigest()
        inputs = [self.exe_pin]
        for number in range(4):
            path = self.root / ("aggregate-" + str(number))
            with path.open("wb") as stream:
                stream.truncate(recipe_inputs.MAX_FILE_BYTES)
            inputs.append({"path": str(path), "sha256": checksum})
        with self.assertRaises(Fault):
            with sealed_execution({**self.recipe, "input_pins": inputs}):
                self.fail("Aggregate input allowance was exceeded")

    def test_unavailable_sealing_has_no_path_execution_fallback(self):
        with patch("recipe_inputs.os.memfd_create", None), self.assertRaises(Fault) as raised:
            with sealed_execution(self.recipe):
                self.fail("Unsealed execution was admitted")
        self.assertEqual(raised.exception.status, 503)

    def test_pinned_executable_must_be_an_absolute_interpreter_script(self):
        self.exe.write_bytes(b"\x7fELF-not-a-script")
        with self.assertRaises(Fault) as raised:
            with sealed_execution({**self.recipe, "input_pins": [pin(self.exe)]}):
                self.fail("Unsupported executable format was admitted")
        self.assertEqual(raised.exception.status, 400)

    def test_legacy_recipe_has_no_new_execution_semantics(self):
        with sealed_execution({"argv": ["/usr/bin/true"]}) as execution:
            self.assertIsNone(execution)


class SchedulerPinTests(unittest.TestCase):
    setUp = recovery_fixtures.RecoveryTests.setUp
    close_schedulers = recovery_fixtures.RecoveryTests.close_schedulers

    def scheduler(self, capacity=1):
        result = Scheduler(self.state, self.engine, lambda *a, **k: None, lambda _: capacity)
        self.schedulers.append(result)
        return result

    def fixture(self, *, pinned=True):
        self.root = Path(self.temp.name)
        self.marker = self.root / "approved-ran"
        self.replacement = self.root / "replacement-ran"
        self.exe = self.root / "converter"
        self.exe_pin = script(self.exe, "from pathlib import Path\nPath(" + repr(str(self.marker)) + ").write_text('approved')\n")
        self.data = self.root / "input.json"
        self.data.write_text('{"identity":"approved"}')
        recipe = {"argv": [str(self.exe)], "cwd": str(self.root), "timeout_s": 3, "retry_safe": False}
        if pinned:
            recipe["input_pins"] = [self.exe_pin, pin(self.data)]
        path = self.root / "approved-recipes.json"
        path.write_text(json.dumps({"convert": recipe}))
        path.chmod(0o600)
        return recipe

    def queue(self, scheduler):
        request = scheduler.prepare({"kind": "agent", "model": "fixture",
            "objective": "Execute one approved CPU script",
            "recovery": {"resume_on_restart": True, "max_retries": 2, "backoff_seconds": 0.05},
            "steps": [{"type": "recipe", "name": "convert"}]})
        return scheduler.create(request, "pinned-conversion")

    def settled(self, scheduler, run):
        wait(lambda: run not in scheduler.active and self.state.status(run)["state"] in
             {"completed", "failed", "review", "stopped"})
        return self.state.status(run, full=True)

    def replace_script(self):
        script(self.exe, "from pathlib import Path\nPath(" + repr(str(self.replacement)) + ").write_text('replacement')\n")

    def test_queued_executable_drift_after_restart_has_no_process_effect(self):
        self.fixture()
        before = self.scheduler(capacity=0)
        run = self.queue(before)
        before.shutdown()
        self.replace_script()
        after = self.scheduler()
        status = self.settled(after, run)
        self.assertEqual(status["state"], "failed")
        self.assertFalse(self.marker.exists())
        self.assertFalse(self.replacement.exists())
        self.assertFalse(any(e["kind"] == "dispatch" for e in self.state.events(run)))
        self.assertEqual(self.engine.calls, [])

    def test_queued_input_drift_after_restart_has_no_process_effect(self):
        self.fixture()
        before = self.scheduler(capacity=0)
        run = self.queue(before)
        before.shutdown()
        self.data.write_text('{"identity":"changed after queue"}')
        after = self.scheduler()
        status = self.settled(after, run)
        self.assertEqual(status["state"], "failed")
        self.assertFalse(self.marker.exists())
        self.assertFalse(any(e["kind"] == "dispatch" for e in self.state.events(run)))

    def test_original_bytes_execute_when_path_is_replaced_at_final_popen(self):
        self.fixture()
        scheduler = self.scheduler(capacity=0)
        run = self.queue(scheduler)
        scheduler.shutdown()
        original_popen = subprocess.Popen
        witnessed = []
        def replace_at_spawn(*args, **kwargs):
            self.replace_script()
            self.assertEqual(args[0][0], str(self.exe))
            self.assertTrue(kwargs["executable"].startswith("/proc/self/fd/"))
            fd = kwargs["pass_fds"][0]
            with self.assertRaises(OSError) as raised:
                os.write(fd, b"altered")
            self.assertEqual(raised.exception.errno, errno.EPERM)
            witnessed.append(True)
            return original_popen(*args, **kwargs)
        with patch("jobs.subprocess.Popen", side_effect=replace_at_spawn):
            after = self.scheduler()
            status = self.settled(after, run)
        self.assertEqual(status["state"], "completed", status)
        self.assertEqual(witnessed, [True])
        self.assertEqual(self.marker.read_text(), "approved")
        self.assertFalse(self.replacement.exists())
        receipt = status["completed_steps"][0]
        self.assertEqual(receipt["execution"], "sealed-memfd-script-v1")
        self.assertEqual(receipt["executable_sha256"], self.exe_pin["sha256"])

    def test_stop_before_dispatch_prevents_pinned_process(self):
        self.fixture()
        before = self.scheduler(capacity=0)
        run = self.queue(before)
        before.stop(run=run)
        before.shutdown()
        after = self.scheduler()
        self.assertEqual(self.state.status(run)["state"], "stopped")
        self.assertNotIn(run, after.active)
        self.assertFalse(self.marker.exists())
        self.assertFalse(any(e["kind"] == "dispatch" for e in self.state.events(run)))

    def test_legacy_unpinned_script_keeps_path_execution(self):
        self.fixture(pinned=False)
        scheduler = self.scheduler()
        with patch("jobs.subprocess.Popen", wraps=subprocess.Popen) as spawn:
            run = self.queue(scheduler)
            status = self.settled(scheduler, run)
        self.assertEqual(status["state"], "completed")
        self.assertEqual(self.marker.read_text(), "approved")
        self.assertNotIn("execution", status["completed_steps"][0])
        self.assertNotIn("executable", spawn.call_args.kwargs)
        self.assertNotIn("pass_fds", spawn.call_args.kwargs)

    def test_scheduler_declares_execution_pin_capability(self):
        self.assertIs(Scheduler.supports_pinned_recipe_inputs, True)


if __name__ == "__main__":
    unittest.main()
