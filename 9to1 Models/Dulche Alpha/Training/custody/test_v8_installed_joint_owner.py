from dataclasses import asdict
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
from uuid import uuid4

from .artifacts import CustodyError
from .v8_installed_joint_owner import LocalRankGrant, bind_worker, observe_process, serve_local_rank_grants
from .v8_owned_endpoints import _V100


@unittest.skipUnless(sys.platform.startswith("linux") and hasattr(socket, "SO_PEERCRED"),
                     "Requires Linux local peer credentials and /proc cgroup v2.")
class InstalledOwnerTests(unittest.TestCase):
    def test_no_cli_or_naked_python_binding(self):
        with self.assertRaisesRegex(CustodyError, "no immutable"):
            with bind_worker("early", str(uuid4()), _V100):
                self.fail("executed unowned rank")

    def test_local_socketpair_observes_kernel_peer_and_actual_grants(self):
        left, right = socket.socketpair()
        attempt = str(uuid4())
        identity = observe_process(os.getpid())
        events = []
        errors = []

        def authority():
            try:
                def allowed(process, request_attempt, rank, step):
                    events.append((process, request_attempt, rank, step))
                    return monotonic() + 0.4 if step == 1 else None

                with left:
                    left.settimeout(3)
                    serve_local_rank_grants(left, attempt=attempt, rank=0,
                                            expected_worker=identity, authorize_live=allowed)
            except BaseException as e:
                errors.append(e)

        t = Thread(target=authority, daemon=True)
        t.start()
        try:
            right.settimeout(3)
            grant = LocalRankGrant(right, attempt=attempt, rank=0, expected_authority=identity)
            try:
                self.assertTrue(grant.check_admission(0, 1))
                self.assertTrue(grant.mentor_quiesced())
                with self.assertRaisesRegex(CustodyError, "outside"):
                    grant.check_admission(1, 1)
                with self.assertRaisesRegex(CustodyError, "No current"):
                    grant.check_admission(0, 2)
                self.assertFalse(grant.mentor_quiesced())
            finally:
                grant.close()
        finally:
            right.close()
            t.join(3)
        self.assertFalse(t.is_alive())
        self.assertEqual(errors, [])
        self.assertEqual(events, [(identity, attempt, 0, 1), (identity, attempt, 0, 2)])

    def test_bound_registered_worker_invokes_actual_application_entry_through_server(self):
        from io import BytesIO
        from unittest.mock import Mock, patch
        from .v8_guest_main_channel import FrozenGuestMainChannel
        from .v8_installed_joint_owner import BoundRankWorker, run_owned_binding
        from .v8_joint_registration import JointRegistration, RankProcessReceipt, _GPU_ROWS
        from .v8_joint_step import JointV8Ports
        from .v8_registered_rank import PinnedRankInputs, RegisteredRankRun

        left, right = socket.socketpair()
        attempt = str(uuid4())
        process = observe_process(os.getpid())
        calls, errors = [], []
        bindings = tuple((*row, "a" * 64, "b" * 64) for row in _GPU_ROWS)
        registry = JointRegistration("c" * 64, "d" * 64, "e" * 64, "a" * 64, "b" * 64,
                                     "f" * 64, ("a" * 64, "b" * 64), bindings)
        receipt = RankProcessReceipt(attempt, 0, "guest", "owner", _V100, "a" * 64, "b" * 64,
                                     process.pid, process.start_ticks, process.cgroup, (7, 0), 1)
        report = Mock()

        def authority():
            try:
                with left:
                    left.settimeout(3)
                    serve_local_rank_grants(left, attempt=attempt, rank=0, expected_worker=process,
                                            authorize_live=lambda p, a, r, s: (
                                                monotonic() + 0.4 if (p, a, r, s) ==
                                                (process, attempt, 0, 19) else None))
            except BaseException as exc:
                errors.append(exc)

        t = Thread(target=authority, daemon=True)
        t.start()
        try:
            right.settimeout(3)
            grant = LocalRankGrant(right, attempt=attempt, rank=0, expected_authority=process)
            try:
                ports = JointV8Ports(Mock(), Mock(), Mock(), Mock(), Mock(), Mock())
                start = (BytesIO(b"G"), BytesIO())
                channel = FrozenGuestMainChannel(rank=0, attempt_id=attempt, step=19, owner="owner",
                                                 grad_accum=8, seq_cap=2048, vocab_size=256,
                                                 inbound=start[0], outbound=start[1])
                inputs = PinnedRankInputs(Path("/config"), "a"*64, Path("/plan"), "a"*64,
                                          Path("/manifest"), "a"*64, Path("/adapter"), "a"*64)
                admission = RegisteredRankRun(attempt, 19, "owner", "early", _V100,
                                              inputs, ports, None, 256, channel)
                worker = BoundRankWorker(registry, receipt, admission, grant,
                                         lambda r: r == receipt, report, start)

                def use_bound_runtime(authorized, *, verify_owner):
                    self.assertTrue(verify_owner(authorized))
                    self.assertTrue(authorized.ports.mentor_quiesced())
                    self.assertIs(authorized.local_control, grant)
                    calls.append(authorized.step)
                    return "synthetic proof"

                from dataclasses import replace
                for bad in (replace(worker, admission=replace(admission, owner="foreign")),
                            replace(worker, admission=replace(admission, inputs=replace(
                                inputs, rank_manifest_sha256="f"*64))),
                            replace(worker, receipt=replace(receipt, attempt_id=str(uuid4())),
                                    admission=replace(admission, attempt_id=str(uuid4())))):
                    with self.assertRaisesRegex(CustodyError, "does not own"):
                        run_owned_binding(bad)
                # Exact same foreign attempt in both records must still fail:
                # the authenticated local grant is bound to the original attempt.
                foreign = str(uuid4())
                with self.assertRaisesRegex(CustodyError, "does not own"):
                    run_owned_binding(replace(worker, receipt=replace(receipt, attempt_id=foreign),
                                              admission=replace(admission, attempt_id=foreign)))
                with patch("custody.v8_registered_rank.execute_owned_rank", side_effect=use_bound_runtime):
                    self.assertEqual(run_owned_binding(worker), 0)
                self.assertIn(attempt.encode(), start[1].getvalue())
            finally:
                grant.close()
        finally:
            right.close()
            t.join(3)
        self.assertFalse(t.is_alive())
        self.assertEqual(errors, [])
        self.assertEqual(calls, [19])
        report.assert_called_once_with("synthetic proof")

    def test_exact_owned_child_gets_short_step_grant_but_cannot_continue_after_revocation(self):
        code = """
import json, socket, sys
sys.path.insert(0, sys.argv[4])
from custody.artifacts import CustodyError
from custody.v8_installed_joint_owner import LinuxOwnedProcess, LocalRankGrant
path, attempt, supervisor = sys.argv[1:4]
with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as connection:
    connection.settimeout(3)
    connection.connect(path)
    grant = LocalRankGrant(connection, attempt=attempt, rank=0,
                           expected_authority=LinuxOwnedProcess(**json.loads(supervisor)))
    assert grant.check_admission(0, 17) and grant.mentor_quiesced()
    try:
        grant.check_admission(0, 18)
    except CustodyError:
        print('properly revoked')
    else:
        raise AssertionError('continued without active admission')
    finally:
        grant.close()
"""
        attempt = str(uuid4())
        requests = []
        try:
            listener = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        except PermissionError:
            self.skipTest("Sandbox does not allow a separate AF_UNIX listener")
        with TemporaryDirectory() as temp, listener:
            os.chmod(temp, 0o700)
            sock = str(Path(temp) / "lease")
            listener.bind(sock)
            listener.listen(1)
            listener.settimeout(3)
            process = subprocess.Popen(
                [sys.executable, "-B", "-c", code, sock, attempt,
                 json.dumps(asdict(observe_process(os.getpid()))), str(Path(__file__).resolve().parents[1])],
                stdout=subprocess.PIPE, stderr=subprocess.PIPE, shell=False)
            try:
                with listener.accept()[0] as conn:
                    conn.settimeout(3)
                    worker = observe_process(process.pid)

                    def authorize(receipt, run, rank, step):
                        requests.append((receipt.pid, run, rank, step))
                        return monotonic() + 0.4 if step == 17 else None

                    serve_local_rank_grants(conn, attempt=attempt, rank=0,
                                            expected_worker=worker, authorize_live=authorize)
                stdout, stderr = process.communicate(timeout=3)
                self.assertEqual(process.returncode, 0, stderr)
                self.assertEqual(stdout, b"properly revoked\n")
                self.assertEqual(requests, [(process.pid, attempt, 0, 17), (process.pid, attempt, 0, 18)])
            finally:
                if process.poll() is None:
                    process.kill()
                    process.communicate(timeout=3)


class LocalGrantRecoveryTests(unittest.TestCase):
    """Real local CPU streams; no CUDA, model, training or release evidence."""

    def pair(self, *, budget=.08):
        left, right = socket.socketpair()
        left.settimeout(1)
        process = observe_process(os.getpid())
        attempt = str(uuid4())
        grant = LocalRankGrant(right, attempt=attempt, rank=0, expected_authority=process,
                               exchange_timeout_seconds=budget)
        self.addCleanup(left.close)
        self.addCleanup(grant.close)
        return left, grant, process, attempt

    @staticmethod
    def receive(peer, count):
        data = bytearray()
        while len(data) < count:
            chunk = peer.recv(count - len(data))
            if not chunk:
                raise AssertionError("fixture stream ended before the request")
            data.extend(chunk)
        return bytes(data)

    def start(self, action):
        result = []
        def run():
            try:
                result.append(("return", action()))
            except BaseException as error:
                result.append(("error", error))
        thread = Thread(target=run, daemon=True)
        thread.start()
        return thread, result

    def settled_error(self, thread, result, pattern):
        thread.join(1)
        self.assertFalse(thread.is_alive(), "owned fixture did not settle within its bounded exchange")
        self.assertEqual(len(result), 1)
        kind, error = result[0]
        self.assertEqual(kind, "error")
        self.assertIsInstance(error, CustodyError)
        self.assertRegex(str(error), pattern)

    def test_held_open_authority_has_total_deadline_and_cannot_receive_retry(self):
        from .v8_installed_joint_owner import _REQ, _ACK
        peer, grant, _, _ = self.pair()
        thread, result = self.start(lambda: grant.check_admission(0, 1))
        self.assertEqual(_REQ.unpack(self.receive(peer, _REQ.size))[4], 0)
        self.settled_error(thread, result, "total deadline")
        self.assertFalse(grant.mentor_quiesced())
        with self.assertRaisesRegex(CustodyError, "retired"):
            grant.check_admission(0, 1)
        with self.assertRaisesRegex(CustodyError, "retired"):
            grant.wait_for_compute()
        self.assertEqual(peer.recv(1), b"")
        with self.assertRaises(OSError):
            peer.sendall(_ACK.pack(b"DVA1", 0, monotonic() + .4))

    def test_acknowledgement_fragments_do_not_restart_the_total_budget(self):
        from time import sleep
        from .v8_installed_joint_owner import _REQ, _ACK
        peer, grant, _, _ = self.pair(budget=.06)
        thread, result = self.start(lambda: grant.check_admission(0, 1))
        self.receive(peer, _REQ.size)
        sent = []
        def trickle():
            for byte in _ACK.pack(b"DVA1", 0, monotonic() + .4):
                try:
                    peer.sendall(bytes([byte]))
                except OSError:
                    return
                sent.append(byte)
                sleep(.015)
        sender, sender_result = self.start(trickle)
        self.settled_error(thread, result, "total deadline")
        sender.join(1)
        self.assertFalse(sender.is_alive())
        self.assertEqual(sender_result, [("return", None)])
        self.assertLess(len(sent), _ACK.size)
        self.assertFalse(grant.mentor_quiesced())

    def test_blocked_request_write_obeys_the_same_deadline(self):
        peer, grant, _, _ = self.pair(budget=.04)
        # Fill only this fixture's own stream. Its authority deliberately does
        # not read; no kernel buffer-size or timing-performance claim is made.
        while True:
            try:
                grant._sock.send(b"x" * 4096)
            except BlockingIOError:
                break
        thread, result = self.start(lambda: grant.check_admission(0, 1))
        self.settled_error(thread, result, "total deadline")
        self.assertFalse(grant.mentor_quiesced())
        with self.assertRaisesRegex(CustodyError, "retired"):
            grant.wait_for_compute()

    def test_partial_but_complete_acknowledgement_is_accepted_once(self):
        from .v8_installed_joint_owner import _REQ, _ACK
        peer, grant, _, _ = self.pair(budget=.5)
        thread, result = self.start(lambda: grant.check_admission(0, 1))
        self.receive(peer, _REQ.size)
        ack = _ACK.pack(b"DVA1", 0, monotonic() + .4)
        for chunk in (ack[:3], ack[3:9], ack[9:]):
            peer.sendall(chunk)
        thread.join(1)
        self.assertFalse(thread.is_alive())
        self.assertEqual(result, [("return", True)])
        self.assertTrue(grant.mentor_quiesced())
        self.assertTrue(grant.check_admission(0, 1))
        peer.settimeout(.02)
        with self.assertRaises(TimeoutError):
            peer.recv(1)  # Cached unexpired grant produces no extra request.
        grant.close()
        self.assertFalse(grant.mentor_quiesced())
        with self.assertRaisesRegex(CustodyError, "retired"):
            grant.check_admission(0, 1)

    def test_invalid_acknowledgement_permanently_retires_the_channel(self):
        from .v8_installed_joint_owner import _REQ, _ACK
        for operation, sequence, expiry in ((b"DVE1", 0, .4), (b"DVA1", 1, .4),
                                             (b"DVA1", 0, float("nan")), (b"DVA1", 0, 2.0)):
            with self.subTest(operation=operation, sequence=sequence, expiry=expiry):
                peer, grant, _, _ = self.pair(budget=.5)
                thread, result = self.start(lambda: grant.check_admission(0, 1))
                self.receive(peer, _REQ.size)
                peer.sendall(_ACK.pack(operation, sequence, monotonic() + expiry))
                self.settled_error(thread, result, "No current")
                self.assertFalse(grant.mentor_quiesced())
                with self.assertRaisesRegex(CustodyError, "retired"):
                    grant.check_admission(0, 1)
                self.assertEqual(peer.recv(1), b"")

    def test_concurrent_requests_do_not_duplicate_an_uncertain_sequence(self):
        from .v8_installed_joint_owner import _REQ
        peer, grant, _, _ = self.pair(budget=.5)
        thread, result = self.start(lambda: grant.check_admission(0, 1))
        self.receive(peer, _REQ.size)
        with self.assertRaisesRegex(CustodyError, "Concurrent"):
            grant.wait_for_compute()
        self.settled_error(thread, result, "retired|ended")
        self.assertFalse(grant.mentor_quiesced())
        self.assertEqual(peer.recv(1), b"")

    def test_explicit_close_interrupts_the_exact_inflight_transport(self):
        from .v8_installed_joint_owner import _REQ
        peer, grant, _, _ = self.pair(budget=1)
        thread, result = self.start(lambda: grant.check_admission(0, 1))
        self.receive(peer, _REQ.size)
        grant.close()
        self.settled_error(thread, result, "retired|ended")
        self.assertFalse(grant.mentor_quiesced())

    def test_server_retires_partial_requests_without_authorizing(self):
        from unittest.mock import Mock
        left, right = socket.socketpair()
        self.addCleanup(left.close)
        self.addCleanup(right.close)
        right.settimeout(1)
        authorize = Mock()
        thread, result = self.start(lambda: serve_local_rank_grants(
            left, attempt=str(uuid4()), rank=0, expected_worker=observe_process(os.getpid()),
            authorize_live=authorize, exchange_timeout_seconds=.04))
        right.sendall(b"D")
        self.settled_error(thread, result, "total deadline")
        authorize.assert_not_called()
        self.assertEqual(right.recv(1), b"")

    def test_slow_authorization_cannot_send_a_late_grant(self):
        from time import sleep
        left, right = socket.socketpair()
        self.addCleanup(left.close)
        self.addCleanup(right.close)
        process, attempt = observe_process(os.getpid()), str(uuid4())
        grant = LocalRankGrant(right, attempt=attempt, rank=0, expected_authority=process,
                               exchange_timeout_seconds=.04)
        self.addCleanup(grant.close)
        calls = []
        def slow(*args):
            calls.append(args)
            sleep(.12)
            return monotonic() + .4
        server, errors = self.start(lambda: serve_local_rank_grants(
            left, attempt=attempt, rank=0, expected_worker=process, authorize_live=slow,
            exchange_timeout_seconds=.04))
        with self.assertRaisesRegex(CustodyError, "total deadline"):
            grant.check_admission(0, 1)
        self.settled_error(server, errors, "total deadline")
        self.assertEqual(len(calls), 1)
        self.assertFalse(grant.mentor_quiesced())

    def test_healthy_worker_can_compute_between_exchanges(self):
        from time import sleep
        peer, grant, process, attempt = self.pair(budget=.04)
        calls = []
        def allowed(*args):
            calls.append(args)
            return monotonic() + .4
        server, result = self.start(lambda: serve_local_rank_grants(
            peer, attempt=attempt, rank=0, expected_worker=process, authorize_live=allowed,
            exchange_timeout_seconds=.04))
        self.assertTrue(grant.check_admission(0, 1))
        sleep(.08)  # Idle time before a new request is not a partial exchange.
        self.assertTrue(grant.check_admission(0, 2))
        grant.close()
        server.join(1)
        self.assertFalse(server.is_alive())
        self.assertEqual(result, [("return", None)])
        self.assertEqual([args[-1] for args in calls], [1, 2])

    def test_invalid_budget_and_nonstream_socket_are_refused_before_exchange(self):
        process = observe_process(os.getpid())
        for budget in (0, -1, True, float("nan"), float("inf"), 10**400, 5.01):
            with self.subTest(budget=str(budget)):
                left, right = socket.socketpair()
                with left, right:
                    with self.assertRaisesRegex(CustodyError, "budget"):
                        LocalRankGrant(left, attempt=str(uuid4()), rank=0, expected_authority=process,
                                       exchange_timeout_seconds=budget)
        left, right = socket.socketpair(type=socket.SOCK_DGRAM)
        with left, right, self.assertRaisesRegex(CustodyError, "Unix connection"):
            LocalRankGrant(left, attempt=str(uuid4()), rank=0, expected_authority=process)

    def test_huge_authorization_is_a_known_denial_not_float_overflow(self):
        peer, grant, process, attempt = self.pair(budget=.5)
        server, result = self.start(lambda: serve_local_rank_grants(
            peer, attempt=attempt, rank=0, expected_worker=process,
            authorize_live=lambda *args: 10**400))
        with self.assertRaisesRegex(CustodyError, "No current"):
            grant.check_admission(0, 1)
        server.join(1)
        self.assertFalse(server.is_alive())
        self.assertEqual(result, [("return", None)])
        self.assertFalse(grant.mentor_quiesced())


    def test_existing_shorter_socket_limit_caps_client_exchange(self):
        from .v8_installed_joint_owner import _REQ
        left, right = socket.socketpair()
        self.addCleanup(left.close)
        self.addCleanup(right.close)
        left.settimeout(1)
        right.settimeout(.04)
        grant = LocalRankGrant(right, attempt=str(uuid4()), rank=0,
                               expected_authority=observe_process(os.getpid()),
                               exchange_timeout_seconds=.5)
        self.addCleanup(grant.close)
        self.assertEqual(grant._budget, .04)
        thread, result = self.start(lambda: grant.check_admission(0, 1))
        self.receive(left, _REQ.size)
        self.settled_error(thread, result, "total deadline")
        self.assertFalse(grant.mentor_quiesced())

    def test_existing_server_timeout_remains_an_idle_and_partial_request_bound(self):
        from unittest.mock import Mock
        for initial in (b"", b"D"):
            with self.subTest(initial=initial):
                left, right = socket.socketpair()
                self.addCleanup(left.close)
                self.addCleanup(right.close)
                left.settimeout(.04)
                right.settimeout(1)
                authorize = Mock()
                thread, result = self.start(lambda: serve_local_rank_grants(
                    left, attempt=str(uuid4()), rank=0, expected_worker=observe_process(os.getpid()),
                    authorize_live=authorize, exchange_timeout_seconds=.5))
                if initial:
                    right.sendall(initial)
                thread.join(.3)  # Must not substitute the longer configured 0.5s budget.
                self.assertFalse(thread.is_alive())
                self.settled_error(thread, result, "total deadline")
                authorize.assert_not_called()
                self.assertEqual(right.recv(1), b"")

    def test_retiring_operation_cannot_close_its_replacement_after_lock_handoff(self):
        from threading import Event, Lock, get_ident
        from .v8_installed_joint_owner import _REQ, _ACK
        peer, grant, _, _ = self.pair(budget=.5)
        released, finish_release = Event(), Event()
        pause_replacement, replacement_waiting, finish_read = Event(), Event(), Event()
        closes_by_retired_owner = []
        original_wait = grant._channel._wait
        def paused_read(event, deadline):
            from selectors import EVENT_READ
            if event == EVENT_READ and pause_replacement.is_set():
                replacement_waiting.set()
                if not finish_read.wait(2):
                    raise AssertionError("fixture did not release the retained replacement read")
            return original_wait(event, deadline)
        grant._channel._wait = paused_read

        class HandoffLock:
            def __init__(self):
                self.inner, self.meta = Lock(), Lock()
                self.owner, self.first_release = None, True

            def acquire(self, *, blocking):
                acquired = self.inner.acquire(blocking=blocking)
                if acquired:
                    with self.meta:
                        self.owner = get_ident()
                return acquired

            def locked(self):
                return self.inner.locked()

            def release(self):
                with self.meta:
                    self.owner = None
                    pause, self.first_release = self.first_release, False
                self.inner.release()
                if pause:
                    released.set()
                    if not finish_release.wait(2):
                        raise AssertionError("fixture did not finish the retained lock handoff")

        class CloseObserver:
            def __init__(self, original, operation):
                self.original, self.operation = original, operation

            def shutdown(self, how):
                return self.original.shutdown(how)

            def close(self):
                with self.operation.meta:
                    holder = self.operation.owner
                if holder is not None and holder != get_ident() and get_ident() == first.ident:
                    closes_by_retired_owner.append((get_ident(), holder))
                return self.original.close()

        operation = HandoffLock()
        grant._operation = operation
        grant._sock = CloseObserver(grant._sock, operation)
        first, first_result = self.start(lambda: grant.check_admission(0, 1))
        second = closer = None
        try:
            self.receive(peer, _REQ.size)
            peer.sendall(_ACK.pack(b"DVA1", 0, monotonic() + .4))
            self.assertTrue(released.wait(1))
            pause_replacement.set()
            second, second_result = self.start(lambda: grant.check_admission(0, 2))
            # The old implementation admits the replacement while its former
            # owner's finalizer is suspended here. Correct code retains the
            # state lock through handoff, so no new request is sent yet.
            peer.settimeout(.08)
            try:
                request = self.receive(peer, _REQ.size)
            except TimeoutError:
                request = None
            if request is not None:
                self.assertEqual(_REQ.unpack(request)[4], 1)
                self.assertTrue(replacement_waiting.wait(1))
            closer, close_result = self.start(grant.close)
            closer.join(.08)
            finish_release.set()
            first.join(1)
            finish_read.set()
            second.join(1)
            closer.join(1)
            self.assertFalse(first.is_alive())
            self.assertFalse(second.is_alive())
            self.assertFalse(closer.is_alive())
            self.assertEqual(first_result, [("return", True)])
            self.assertEqual(close_result, [("return", None)])
            self.assertEqual(second_result[0][0], "error")
            self.assertIsInstance(second_result[0][1], CustodyError)
            self.assertFalse(grant.mentor_quiesced())
            self.assertEqual(closes_by_retired_owner, [],
                             "the old finalizer closed a descriptor owned by a replacement operation")
        finally:
            finish_release.set()
            finish_read.set()
            grant.close()
            for thread in (first, second, closer):
                if thread is not None:
                    thread.join(1)
