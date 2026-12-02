"""Real CPU-only Landlock witnesses for the narrow CUDA thread-name opt-in."""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import platform
import subprocess
import sys
import tempfile
import textwrap
import unittest
from unittest import mock

import training_worker_exec as worker

PROGRAM = r'''
import json, os, sys, threading
from pathlib import Path
source, root, foreign, enabled, reexec, phase, original_pid, held = sys.argv[1:]
source, root = Path(source), Path(root)
output = root/"output"
outside = root/"outside"
if phase == "initial":
    sys.path.insert(0, str(source.parent))
    import training_worker_exec as worker
    original_pid = str(os.getpid())
    held = os.open(outside, os.O_RDONLY | os.O_CLOEXEC)
    os.set_inheritable(held, True)
    abi = worker.restrict_files(
        [Path("/usr"), Path("/lib"), Path("/lib64"), Path("/proc"), Path(__file__), source],
        output, [], allow_own_task_writes=enabled == "yes")
    if reexec == "yes":
        os.execve(sys.executable, [sys.executable, "-I", "-S", "-B", __file__, str(source), str(root),
                  foreign, enabled, reexec, "after", original_pid, str(held)], os.environ)
else:
    held = int(held)
    # The original restriction is inherited; adding another layer would hide
    # whether the exact original task-directory rule survived exec.
    abi = 0
ready, finish = threading.Event(), threading.Event()
thread = threading.Thread(target=lambda: (ready.set(), finish.wait(5)))
thread.start()
assert ready.wait(2)
tid, pid = thread.native_id, os.getpid()
def denied(path):
    try:
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
    except PermissionError:
        return True
    else:
        os.close(fd)
        return False
named = False
comm = Path("/proc/self/task")/str(tid)/"comm"
try:
    try:
        fd = os.open(comm, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o666)
    except PermissionError:
        pass
    else:
        try:
            os.write(fd, b"cuda-name-test")
        finally:
            os.close(fd)
        named = comm.read_text().strip() == "cuda-name-test"
    task = Path("/proc")/str(pid)/"task"/str(tid)
    results = {
        "named_new_thread": named, "new_thread_created_after_isolation": tid != pid,
        "pid_preserved": pid == int(original_pid), "landlock_abi": abi,
        "foreign_task_denied": denied(Path("/proc")/foreign/"task"/foreign/"comm"),
        "foreign_process_denied": denied(Path("/proc")/foreign/"comm"),
        "outside_denied": denied(outside),
        "root_symlink_denied": denied(str(task/"root")+str(outside)),
        "fd_symlink_denied": denied(task/"fd"/str(held)),
        "broad_self_proc_denied": denied(Path("/proc/self/oom_score_adj")),
        "sysctl_denied": denied(Path("/proc/sys/vm/mmap_min_addr")),
        # No bytes are written. This makes the broader own-task-file scope
        # explicit instead of pretending the directory rule is comm-only.
        "own_task_other_writable_file_exposed": not denied(task/"oom_score_adj"),
    }
    (output/"allowed-output").write_text("owned output")
    results["output_write_preserved"] = True
finally:
    finish.set()
    thread.join(timeout=2)
    os.close(held)
print(json.dumps(results, sort_keys=True))
'''


@unittest.skipUnless(sys.platform == "linux" and platform.machine() == "x86_64",
                     "Actual maintained Landlock isolation targets x86-64 Linux")
class ThreadNameIsolationTests(unittest.TestCase):
    def run_fixture(self, *, enabled, reexec=False):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root/"output").mkdir()
            (root/"outside").write_text("unchanged outside bytes")
            script = root/"witness.py"
            script.write_text(textwrap.dedent(PROGRAM))
            result = subprocess.run(
                [sys.executable, "-I", "-S", "-B", str(script), str(Path(worker.__file__).resolve()), str(root),
                 str(os.getpid()), "yes" if enabled else "no", "yes" if reexec else "no",
                 "initial", "0", "0"],
                capture_output=True, text=True, timeout=10)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual((root/"outside").read_text(), "unchanged outside bytes")
            value = json.loads(result.stdout)
        for key in ("foreign_task_denied", "foreign_process_denied", "outside_denied",
                    "root_symlink_denied", "fd_symlink_denied", "broad_self_proc_denied",
                    "sysctl_denied", "output_write_preserved", "pid_preserved",
                    "new_thread_created_after_isolation"):
            self.assertIs(value[key], True, (key, value))
        if not reexec:
            self.assertGreaterEqual(value["landlock_abi"], 5)
        return value

    def test_opt_in_names_a_future_thread_and_denies_foreign_and_outside_paths(self):
        result = self.run_fixture(enabled=True)
        self.assertTrue(result["named_new_thread"])
        self.assertTrue(result["own_task_other_writable_file_exposed"])

    def test_default_cpu_policy_does_not_gain_any_own_task_write_permission(self):
        result = self.run_fixture(enabled=False)
        self.assertFalse(result["named_new_thread"])
        self.assertFalse(result["own_task_other_writable_file_exposed"])

    def test_numeric_own_task_rule_survives_exec_and_still_names_only_owned_threads(self):
        result = self.run_fixture(enabled=True, reexec=True)
        self.assertTrue(result["named_new_thread"])
        self.assertTrue(result["own_task_other_writable_file_exposed"])


class WorkerOptInTests(unittest.TestCase):
    def test_only_explicit_gpu_worker_enables_the_compatibility_rule(self):
        class ReachedIsolation(Exception):
            pass
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root/"output").mkdir()
            executable = Path("/usr/bin/true").resolve()
            for device, expected in (("cpu", False), ("GPU-fixture", True)):
                with self.subTest(device=device):
                    manifest = {"executable": {"path": str(executable),
                                 "sha256": hashlib.sha256(executable.read_bytes()).hexdigest()},
                                "cwd": str(root), "read_roots": [], "device": device, "gpu_minor": 0}
                    (root/"launch.json").write_text(json.dumps(manifest))
                    with mock.patch.object(sys, "argv", [worker.__file__, str(root)]), \
                         mock.patch.object(worker, "restrict_files", side_effect=ReachedIsolation) as restricted:
                        with self.assertRaises(ReachedIsolation):
                            worker.main()
                    self.assertIs(restricted.call_args.kwargs["allow_own_task_writes"], expected)


if __name__ == "__main__":
    unittest.main()
