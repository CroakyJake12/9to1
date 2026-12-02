import os
from pathlib import Path
import shlex
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest
from uuid import uuid4

from .artifacts import CustodyError
from .v8_owned_endpoints import (_BOOTSTRAP, _GUEST_SITE, _RTX, _V100,
                                 WORKER_ID, owned_endpoint_argv)
from .test_v8_supervised_bootstrap import registered, registered_endpoints, source_bundle
from .v8_supervised_bootstrap import encode_installation


class OwnedEndpointTests(unittest.TestCase):
    def options(self):
        _, native, guest = registered_endpoints()
        return dict(registration_id=WORKER_ID, attempt_id=str(uuid4()),
                    native=native, guest=guest,
                    approved_home="/home/jacob", known_hosts="/pinned/sealed guests",
                    verified_joint_launch=lambda *_: True)

    def test_exact_lanes_and_independent_pinned_ssh(self):
        opt = self.options()
        tail, early, weights = owned_endpoint_argv(**opt)
        self.assertEqual(tail[-4:-1], ("tail", opt["attempt_id"], _RTX))
        self.assertEqual(tail[-1], encode_installation(opt["native"].installed_supervisor))
        self.assertEqual(early[:-1], weights[:-1])
        self.assertEqual(early[-2], "v100@127.0.0.1")
        self.assertIn("StrictHostKeyChecking=yes", early)
        self.assertIn("UserKnownHostsFile=/pinned/sealed guests", early)
        self.assertEqual(shlex.split(early[-1])[-5:-1], [_GUEST_SITE, "early", opt["attempt_id"], _V100])
        self.assertEqual(shlex.split(weights[-1])[-4:-1], ["weights", opt["attempt_id"], _V100])
        self.assertEqual(shlex.split(weights[-1])[-1], encode_installation(opt["guest"].installed_supervisor))
        with self.assertRaises(CustodyError):
            owned_endpoint_argv(**(opt | {"registration_id": "old-native-v8"}))
        with self.assertRaises(CustodyError):
            owned_endpoint_argv(**(opt | {"verified_joint_launch": lambda *_: False}))

    @unittest.skipUnless(hasattr(os, "memfd_create"), "Linux sealed code bootstrap required")
    def test_changed_archive_never_imports_the_registered_supervisor(self):
        with TemporaryDirectory() as root:
            archive = Path(root) / "source.zip"
            bundle = source_bundle()
            _, installed, _ = registered(bundle)
            archive.write_bytes(bundle+b"drift")
            args = [sys.executable, "-I", "-S", "-B", "-c", _BOOTSTRAP, str(archive),
                    installed.bundle_sha256, root, "early", str(uuid4()), _V100,
                    encode_installation(installed)]
            result = subprocess.run(args, check=False, capture_output=True, timeout=10)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn(b"Registered joint source archive differs", result.stderr)
            self.assertFalse(result.stdout)

    def test_endpoint_without_installed_supervisor_remains_unavailable(self):
        from dataclasses import replace
        opt = self.options()
        opt["guest"] = replace(opt["guest"], installed_supervisor=None)
        with self.assertRaisesRegex(CustodyError, "installed v8 supervisor"):
            owned_endpoint_argv(**opt)
