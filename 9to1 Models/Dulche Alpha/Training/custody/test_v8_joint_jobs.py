from contextlib import ExitStack
import json
import os
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryFile
from time import monotonic
import unittest
from unittest.mock import patch
from uuid import uuid4

from .artifacts import CustodyError
from .v8_joint_jobs import _close_owned_child, _hello, _launch
from .v8_owned_endpoints import _V100
from .test_v8_supervised_bootstrap import registered_endpoints


class V8JointJobsTests(unittest.TestCase):
    def test_owned_popen_hello_waits_for_explicit_parent_proceed(self):
        code = """
import os, sys
sys.path.insert(0, sys.argv[3])
from custody.v8_joint_jobs import identify_owned_worker
from custody.v8_joint_registration import RankProcessReceipt
r = RankProcessReceipt(sys.argv[1], 0, 'fixture-guest', 'fixture-owner', sys.argv[2],
                       'a' * 64, 'b' * 64, os.getpid(), 9, '/test-scope', (7, 0), 1)
identify_owned_worker(r, sys.stdin.buffer, sys.stdout.buffer)
sys.stdout.buffer.write(b'after-parent\n')
sys.stdout.buffer.flush()
"""
        # Keep the literal newline escaped in this synthetic interpreter input.
        code = code.replace("b'after-parent\n'", "b'after-parent\\n'")
        attempt = str(uuid4())
        with TemporaryFile() as errors, ExitStack() as cleanup:
            p = _launch((sys.executable, "-B", "-c", code, attempt, _V100,
                         str(Path(__file__).resolve().parents[1])), errors)
            cleanup.callback(_close_owned_child, p)
            try:
                row = _hello(p, monotonic() + 3)
            except CustodyError:
                errors.seek(0)
                self.fail(errors.read(4096).decode(errors='replace'))
            self.assertEqual((row.attempt_id, row.pid, row.gpu_uuid), (attempt, p.pid, _V100))
            self.assertIsNone(p.poll())   # no startup auto-admission
            p.stdin.write(b"G")
            self.assertEqual(p.stdout.read(), b"after-parent\n")
            self.assertEqual(p.wait(timeout=3), 0)

    def test_oversized_startup_is_never_accepted(self):
        code = "import sys;sys.stdout.buffer.write((8193).to_bytes(4,'big'));sys.stdout.buffer.flush()"
        with TemporaryFile() as errors, ExitStack() as cleanup:
            p = _launch((sys.executable, "-B", "-c", code), errors)
            cleanup.callback(_close_owned_child, p)
            with self.assertRaisesRegex(CustodyError, "oversized"):
                _hello(p, monotonic() + 3)

    def test_endpoint_bundle_mismatch_refused_before_launch(self):
        from dataclasses import replace
        from .v8_joint_jobs import verify_registered_endpoints
        from .v8_owned_endpoints import _RTX
        registry, native, guest = registered_endpoints()
        self.assertTrue(verify_registered_endpoints(registry, native, guest))
        for n, g in ((replace(native, archive_sha256="f"*64), guest),
                     (native, replace(guest, gpu_uuid=_RTX)), (guest, native)):
            with self.assertRaisesRegex(CustodyError, "registered GPU or bundle"):
                verify_registered_endpoints(registry, n, g)

    def test_cutoff_rechecked_after_independent_callback_before_spawn(self):
        from .v8_joint_jobs import JointTrainingJobs
        from .v8_scoped_linux import ApprovedScopeLimits
        registry, native, guest = registered_endpoints()
        # Construct the type only: startup must fail before scope arguments are read.
        limits = object.__new__(ApprovedScopeLimits)
        owner = JointTrainingJobs(registry, native=native, guest=guest, owner_home="/home/jacob",
                                  known_hosts="/known", native_uid=1000, native_scope_limits=limits,
                                  live_admission=lambda *_: True, observe_guest=lambda *_: True,
                                  verify_weight_peer=lambda *_: True, native_log=None, guest_log=None,
                                  weight_log=None)
        with patch("custody.v8_joint_jobs.monotonic", side_effect=[1, 2, 11]), \
                patch("custody.v8_joint_jobs._launch") as launch:
            with self.assertRaisesRegex(CustodyError, "cutoff"):
                owner.run(str(uuid4()), launch_deadline=10, serve_owned_step=lambda *_: None,
                          independent_teardown=lambda *_: None)
            launch.assert_not_called()

    def test_first_launch_lost_acknowledgement_keeps_independent_teardown(self):
        from .v8_joint_jobs import JointTrainingJobs
        from .v8_scoped_linux import ApprovedScopeLimits
        registry, native, guest = registered_endpoints()
        with TemporaryFile() as errors:
            owner = JointTrainingJobs(registry, native=native, guest=guest, owner_home="/home/jacob",
                                      known_hosts="/known", native_uid=os.getuid(),
                                      native_scope_limits=ApprovedScopeLimits(1024**3, 16, 100, 10),
                                      live_admission=lambda *_: True, observe_guest=lambda *_: True,
                                      verify_weight_peer=lambda *_: True,
                                      native_log=errors, guest_log=errors, weight_log=errors)
            live, settled = [], []
            attempt = str(uuid4())

            def uncertain_launch(argv, log):
                # Real owned child exists before the caller loses its handle.
                child = _launch((sys.executable, "-B", "-c", "import sys;sys.stdin.buffer.read()"), log)
                live.append(child)
                raise OSError("synthetic lost Popen acknowledgement")

            def reconcile(run, acknowledged):
                self.assertEqual((run, acknowledged), (attempt, ()))
                self.assertEqual(len(live), 1)
                self.assertIsNone(live[0].poll())
                _close_owned_child(live[0])
                settled.append(live[0].poll())

            try:
                with patch("custody.v8_joint_jobs._launch", side_effect=uncertain_launch) as launch:
                    with self.assertRaisesRegex(OSError, "lost Popen"):
                        owner.run(attempt, launch_deadline=monotonic()+3,
                                  serve_owned_step=lambda *_: self.fail("unowned execution"),
                                  independent_teardown=reconcile)
                    self.assertEqual(launch.call_count, 1)
            finally:
                for child in live:
                    _close_owned_child(child)
            self.assertEqual(len(settled), 1)
            self.assertIsNotNone(settled[0])

    def test_duplicate_hello_fields_refused(self):
        from unittest.mock import Mock
        payload = b'{"cuda_capability":[7,0],"cuda_capability":[12,0]}'
        with patch("custody.v8_joint_jobs._read_bounded",
                   side_effect=[len(payload).to_bytes(4, "big"), payload]):
            with self.assertRaisesRegex(CustodyError, "Malformed"):
                _hello(Mock(), monotonic()+3)
