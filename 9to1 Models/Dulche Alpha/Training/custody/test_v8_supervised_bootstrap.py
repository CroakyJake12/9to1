"""Real CPU interpreter/pipe custody, with an explicitly synthetic adapter.

No model, CUDA, systemd scope, SSH, thermal broker or GPU-release qualification
is performed here. The fixture substitutes only the numerical operation and
its owner-provided inputs; the sealed bootstrap and typed binding are real.
"""
from copy import deepcopy
from dataclasses import replace
import fcntl
import hashlib
import io
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
from tempfile import TemporaryDirectory
from threading import Thread
from time import monotonic
import unittest
from uuid import UUID, uuid4
from zipfile import ZipFile

from .artifacts import CustodyError, _encode_record
from .v8_installed_joint_owner import _ACK, _REQ, observe_process
from .v8_joint_jobs import _close_owned_child, _hello
from .v8_joint_registration import (DATASET_MANIFEST_SHA256, LEGACY_RECIPE_SHA256,
                                    PROTOCOL, SCHEMA, _GPU_ROWS, _SETTINGS)
from .v8_owned_endpoints import (_BOOTSTRAP, _GUEST_SITE, _NATIVE_RUNTIME_REL,
                                 _RTX, _V100, RegisteredEndpoint, WORKER_ID)
from .v8_supervised_bootstrap import (ABI, ADAPTER_FILE, decode_installation,
                                      dispatch_installed, encode_installation, register_supervisor)


DECLARATIONS = f'''V8_SUPERVISOR_ABI = {ABI!r}
V8_BACKEND_ID = {WORKER_ID!r}
V8_ROLES = ("early", "tail", "weights")
'''
INERT_ADAPTER = DECLARATIONS + '''
def open_worker(request):
    raise RuntimeError("No production adapter is installed in this CPU fixture")
'''


def source_bundle(adapter=INERT_ADAPTER, *, omit=()):
    output = io.BytesIO()
    with ZipFile(output, "w") as archive:
        for path in sorted(Path(__file__).parent.glob("*.py")):
            name = "custody/" + path.name
            if not path.name.startswith("test_") and name not in omit:
                archive.writestr(name, path.read_bytes())
        if ADAPTER_FILE not in omit:
            archive.writestr(ADAPTER_FILE, adapter)
    return output.getvalue()


def registered(bundle):
    digest = hashlib.sha256(bundle).hexdigest()
    document = dict(schema=SCHEMA, purpose="real_training", id=WORKER_ID, protocol=PROTOCOL,
                    source_recipe_sha256=LEGACY_RECIPE_SHA256,
                    dataset_manifest_sha256=DATASET_MANIFEST_SHA256,
                    pager_sha256="c"*64, cutoff_sha256="d"*64, tokenizer_sha256="e"*64,
                    rank_manifest_sha256=["a"*64, "b"*64], settings=dict(_SETTINGS),
                    ranks=[dict(logical_rank=r, physical_lane=p, kind=k, gpu_uuid=g,
                                runtime_sha256=str(r)*64, bundle_sha256=digest)
                           for r, p, k, g in _GPU_ROWS])
    trusted = hashlib.sha256(_encode_record(document)).hexdigest()
    guest = register_supervisor(document, trusted_record_sha256=trusted, logical_rank=0, bundle=bundle)
    native = register_supervisor(document, trusted_record_sha256=trusted, logical_rank=1, bundle=bundle)
    return document, guest, native


def registered_endpoints():
    _, guest, native = registered(source_bundle())
    return (native.registration(),
            RegisteredEndpoint("/home/jacob" + _NATIVE_RUNTIME_REL, "/approved/native.zip",
                               native.bundle_sha256, "/pinned/site", _RTX, native),
            RegisteredEndpoint("/usr/bin/python3", "/approved/guest.zip", guest.bundle_sha256,
                               _GUEST_SITE, _V100, guest))


def fixture_adapter(fd, parent_pid, marker, *, mode="valid"):
    # This source is approved as part of the entire fixture archive. The
    # inherited socket is a test-only parent channel, not a deployed authority
    # locator. Its kernel peer is the actual parent; the parent separately
    # observes the exact Popen child before returning each synthetic grant.
    return DECLARATIONS + f'''
from contextlib import contextmanager
from dataclasses import replace
from io import BytesIO
import json, os, socket, sys
from pathlib import Path
from time import monotonic
from custody.artifacts import CustodyError
from custody.v8_guest_main_channel import FrozenGuestMainChannel
from custody.v8_installed_joint_owner import BoundRankWorker, BoundWeightWorker, LocalRankGrant, observe_process
from custody.v8_joint_registration import RankProcessReceipt
from custody.v8_joint_step import JointV8Ports
from custody import v8_registered_rank as rank_module
from custody.v8_registered_rank import PinnedRankInputs, RegisteredRankRun
MODE = {mode!r}
MARKER = Path({str(marker)!r})

@contextmanager
def open_worker(request):
    connection = socket.socket(fileno={fd})
    connection.settimeout(3)
    parent = observe_process({parent_pid})
    registration, process = request.registration, request.process
    rank = request.installation.logical_rank
    runtime, bundle = registration.runtime_bindings[rank][4:]
    receipt = RankProcessReceipt(request.attempt_id, rank, "synthetic-cpu-host", "synthetic-owner",
        request.gpu_uuid, runtime, bundle, process.pid, process.start_ticks, process.cgroup,
        ((7, 0), (12, 0))[rank], 1)
    def complete(value):
        MARKER.write_text(json.dumps(value, sort_keys=True))
    if request.role == "weights":
        early = replace(receipt, pid=parent.pid, start_ticks=parent.start_ticks, cgroup=parent.cgroup)
        try:
            yield BoundWeightWorker(registration, request.attempt_id, request.gpu_uuid, 19,
                process, early, connection, request.startup_streams, monotonic()+3,
                lambda actual, peer, attempt, step: MODE != "revoked" and actual == observe_process(os.getpid())
                    and parent == observe_process(parent.pid) and attempt == request.attempt_id and step == 19,
                complete)
        finally:
            connection.close()
        return
    grant = LocalRankGrant(connection, attempt=request.attempt_id, rank=rank, expected_authority=parent)
    inputs = PinnedRankInputs(Path("/synthetic/config"), "a"*64, Path("/synthetic/plan"), "a"*64,
        Path("/synthetic/manifest"), registration.rank_manifest_sha256[rank], Path("/synthetic/adapter"), "a"*64)
    streams = request.startup_streams
    class UnusedCpuSampler:
        def microbatch(self, *args):
            raise AssertionError("A CPU bootstrap fixture cannot sample model inputs")
    channel = FrozenGuestMainChannel(rank=rank, attempt_id=request.attempt_id, step=19,
        owner="synthetic-owner", grad_accum=8, seq_cap=2048, vocab_size=256,
        inbound=streams[0], outbound=streams[1], sampler=UnusedCpuSampler() if rank else None)
    ports = JointV8Ports(None, None, None, None, None, None)
    admission = RegisteredRankRun(request.attempt_id, 19, "synthetic-owner", request.role,
        request.gpu_uuid, inputs, ports, None, 256, channel)
    original = rank_module.execute_owned_rank
    def cpu_operation(admitted, *, verify_owner):
        assert verify_owner(admitted) and admitted.ports.mentor_quiesced()
        assert "torch" not in sys.modules
        from custody.v8_supervised_bootstrap import dispatch_installed, encode_installation
        archive = __spec__.origin.rsplit("/custody/", 1)[0]
        code = os.pread(int(archive.rsplit("/", 1)[1]), 32*1024**2+1, 0)
        try:
            dispatch_installed(encode_installation(request.installation), bundle=code, archive_path=archive,
                role=request.role, attempt_id=request.attempt_id, gpu_uuid=request.gpu_uuid,
                inbound=streams[0], outbound=streams[1])
        except CustodyError as error:
            assert "already consumed" in str(error)
        else:
            raise AssertionError("Reentered the consumed original process")
        return {{"cpu_fixture_only": True, "pid": os.getpid(), "authority_pid": parent.pid,
            "step": admitted.step, "role": admitted.role, "cuda_visible": os.environ["CUDA_VISIBLE_DEVICES"],
            "source_origin": __spec__.origin, "reentry_refused": True, "gpu_release_verified": False}}
    rank_module.execute_owned_rank = cpu_operation
    binding = BoundRankWorker(registration, receipt, admission, grant,
        lambda row: row == receipt and process == observe_process(os.getpid()), complete, streams)
    if MODE == "foreign-process":
        binding = replace(binding, receipt=replace(receipt, pid=parent.pid))
    elif MODE == "replaced-stream":
        binding = replace(binding, startup_streams=(BytesIO(b"G"), streams[1]))
    elif MODE == "wrong-owner":
        binding = replace(binding, admission=replace(admission, owner="foreign-owner"))
    try:
        yield binding
    finally:
        rank_module.execute_owned_rank = original
        grant.close()
'''


class InstalledBootstrapTests(unittest.TestCase):
    def test_missing_adapter_or_operation_refuses_before_endpoint_dispatch(self):
        for bundle in (source_bundle(omit=(ADAPTER_FILE,)),
                       source_bundle(INERT_ADAPTER.replace('"early", "tail", "weights"', '"early", "tail"'))):
            with self.subTest(size=len(bundle)), self.assertRaises(CustodyError):
                registered(bundle)

    def test_source_closure_missing_dependency_or_syntax_refuses_before_dispatch(self):
        with self.assertRaisesRegex(CustodyError, "missing an imported"):
            registered(source_bundle(omit=("custody/v8_joint_jobs.py",)))
        with self.assertRaisesRegex(CustodyError, "Malformed installed"):
            registered(source_bundle(INERT_ADAPTER + "\nthis is not valid Python !"))

    def test_source_inspection_does_not_execute_factory_or_top_level_code(self):
        with TemporaryDirectory() as root:
            marker = Path(root) / "executed"
            bundle = source_bundle(INERT_ADAPTER + f'\nopen({str(marker)!r}, "w").write("unadmitted")\n')
            _, guest, _ = registered(bundle)
            self.assertEqual(decode_installation(encode_installation(guest), bundle), guest)
            self.assertFalse(marker.exists())

    def test_unsealed_or_different_source_descriptor_cannot_enter_factory(self):
        bundle = source_bundle()
        _, guest, _ = registered(bundle)
        for sealed in (False, True):
            with self.subTest(sealed=sealed):
                fd = os.memfd_create("v8-source-refusal-fixture", os.MFD_CLOEXEC | os.MFD_ALLOW_SEALING)
                try:
                    wrong = bundle[:-1] + bytes([bundle[-1] ^ 1]) if sealed else bundle
                    with os.fdopen(os.dup(fd), "wb") as output:
                        output.write(wrong)
                    if sealed:
                        fcntl.fcntl(fd, getattr(fcntl, "F_ADD_SEALS", 1033), 0x0f)
                    with self.assertRaisesRegex(CustodyError, "not the exact immutable source"):
                        dispatch_installed(encode_installation(guest), bundle=bundle,
                            archive_path=f"/proc/self/fd/{fd}", role="early", attempt_id=str(uuid4()),
                            gpu_uuid=_V100, inbound=io.BytesIO(), outbound=io.BytesIO())
                finally:
                    os.close(fd)

    def test_original_recipe_role_source_and_installed_record_remain_exact(self):
        bundle = source_bundle()
        document, guest, _ = registered(bundle)
        changed = deepcopy(document)
        changed["settings"]["method"] = "alora"
        with self.assertRaises(CustodyError):
            register_supervisor(changed, trusted_record_sha256=hashlib.sha256(_encode_record(changed)).hexdigest(),
                                logical_rank=0, bundle=bundle)
        for change in (replace(guest, logical_rank=True), replace(guest, roles=("tail",)),
                       replace(guest, bundle_sha256="f"*64)):
            with self.subTest(value=change), self.assertRaises(CustodyError):
                encode_installation(change)
        with self.assertRaises(CustodyError):
            decode_installation(encode_installation(guest), bundle+b"drift")

    def start_fixture(self, root, *, role="early", mode="valid", allow=True):
        left, right = socket.socketpair()
        self.addCleanup(left.close)
        self.addCleanup(right.close)
        marker, archive = Path(root)/"result.json", Path(root)/"source.zip"
        bundle = source_bundle(fixture_adapter(right.fileno(), os.getpid(), marker, mode=mode))
        archive.write_bytes(bundle)
        _, guest, native = registered(bundle)
        installed = native if role == "tail" else guest
        attempt = str(uuid4())
        gpu = _RTX if role == "tail" else _V100
        argv = [sys.executable, "-I", "-S", "-B", "-c", _BOOTSTRAP, str(archive),
                installed.bundle_sha256, root, role, attempt, gpu, encode_installation(installed)]
        child = subprocess.Popen(argv, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                 pass_fds=(right.fileno(),), bufsize=0)
        self.addCleanup(_close_owned_child, child)
        self.addCleanup(child.stderr.close)
        right.close()
        events, errors = [], []
        if role != "weights":
            actual = observe_process(child.pid)
            def authority():
                try:
                    left.settimeout(4)
                    while True:
                        raw = bytearray()
                        while len(raw) < _REQ.size:
                            part = left.recv(_REQ.size-len(raw))
                            if not part:
                                if raw:
                                    raise AssertionError("Partial synthetic grant request")
                                return
                            raw.extend(part)
                        op, identity, rank, step, ordinal = _REQ.unpack(raw)
                        self.assertEqual(observe_process(child.pid), actual)
                        self.assertEqual((op, identity, rank, step, ordinal),
                                         (b"DVR1", UUID(attempt).bytes, installed.logical_rank, 19, len(events)))
                        events.append((child.pid, rank, step, ordinal))
                        left.sendall(_ACK.pack(b"DVA1" if allow else b"DVE1", ordinal,
                                              monotonic()+.4 if allow else 0))
                except BaseException as error:
                    errors.append(error)
            thread = Thread(target=authority, daemon=True)
            thread.start()
            self.addCleanup(thread.join, 5)
        else:
            thread = None
        return child, marker, archive, left, events, errors, thread

    def finish(self, child, thread):
        out, err = child.communicate(timeout=5)
        if thread is not None:
            thread.join(5)
            self.assertFalse(thread.is_alive())
        return out, err

    def test_actual_sealed_bootstrap_enters_owned_rank_only_after_parent_proceed(self):
        for role in ("early", "tail"):
            with self.subTest(role=role), TemporaryDirectory() as root:
                child, marker, archive, _, events, errors, thread = self.start_fixture(root, role=role)
                receipt = _hello(child, monotonic()+4)
                self.assertEqual(receipt.pid, child.pid)
                self.assertIsNone(child.poll())
                self.assertFalse(marker.exists())
                self.assertEqual(events, [])
                # The immutable descriptor, not this now-replaced path, owns
                # every later import and the already admitted operation.
                archive.write_bytes(b"replaced mutable source path")
                child.stdin.write(b"G")
                out, err = self.finish(child, thread)
                self.assertEqual((child.returncode, out, errors), (0, b"", []), err)
                result = json.loads(marker.read_text())
                self.assertTrue(result["cpu_fixture_only"])
                self.assertTrue(result["reentry_refused"])
                self.assertEqual((result["pid"], result["authority_pid"], result["role"]),
                                 (child.pid, os.getpid(), role))
                self.assertTrue(result["source_origin"].startswith("/proc/self/fd/"))
                self.assertEqual(result["cuda_visible"], _RTX if role == "tail" else _V100)
                self.assertFalse(result["gpu_release_verified"])
                self.assertTrue(events)

    def test_lost_original_parent_pipe_before_proceed_has_no_operation(self):
        with TemporaryDirectory() as root:
            child, marker, _, _, events, errors, thread = self.start_fixture(root)
            _hello(child, monotonic()+4)
            child.stdin.close()
            child.stdin = None
            _, err = self.finish(child, thread)
            self.assertNotEqual(child.returncode, 0, err)
            self.assertFalse(marker.exists())
            self.assertEqual((events, errors), ([], []))

    def test_current_grant_refusal_does_not_execute_the_synthetic_operation(self):
        with TemporaryDirectory() as root:
            child, marker, _, _, events, errors, thread = self.start_fixture(root, allow=False)
            _hello(child, monotonic()+4)
            child.stdin.write(b"G")
            _, err = self.finish(child, thread)
            self.assertNotEqual(child.returncode, 0)
            self.assertIn(b"No current original joint compute grant", err)
            self.assertFalse(marker.exists())
            self.assertEqual(len(events), 1)
            self.assertEqual(errors, [])

    def test_foreign_process_stream_or_owner_never_reaches_startup_admission(self):
        for mode in ("foreign-process", "replaced-stream", "wrong-owner"):
            with self.subTest(mode=mode), TemporaryDirectory() as root:
                child, marker, _, _, events, errors, thread = self.start_fixture(root, mode=mode)
                out, err = self.finish(child, thread)
                self.assertNotEqual(child.returncode, 0, err)
                self.assertEqual(out, b"")
                self.assertFalse(marker.exists())
                self.assertEqual((events, errors), ([], []))

    def test_actual_weight_relay_uses_its_own_pid_and_retains_no_gpu_release_claim(self):
        with TemporaryDirectory() as root:
            child, marker, _, peer, _, _, thread = self.start_fixture(root, role="weights")
            peer.settimeout(4)
            payload = b"synthetic CPU weight bytes"
            child.stdin.write(payload)
            child.stdin.close()
            child.stdin = None
            received = bytearray()
            while True:
                part = peer.recv(1024)
                if not part:
                    break
                received.extend(part)
            peer.sendall(bytes(received)[::-1])
            peer.shutdown(socket.SHUT_WR)
            out, err = self.finish(child, thread)
            self.assertEqual((child.returncode, out, bytes(received)), (0, payload[::-1], payload), err)
            receipt = json.loads(marker.read_text())
            self.assertEqual(receipt["pid"], child.pid)
            self.assertTrue(receipt["relay_complete"])
            self.assertFalse(receipt["gpu_release_verified"])

    def test_revoked_weight_owner_publishes_no_completion(self):
        with TemporaryDirectory() as root:
            child, marker, _, _, _, _, thread = self.start_fixture(root, role="weights", mode="revoked")
            out, err = self.finish(child, thread)
            self.assertNotEqual(child.returncode, 0)
            self.assertIn(b"current joint authority", err)
            self.assertEqual(out, b"")
            self.assertFalse(marker.exists())
