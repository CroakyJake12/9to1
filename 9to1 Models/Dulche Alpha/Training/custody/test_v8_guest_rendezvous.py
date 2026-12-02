import os
import socket
from threading import Thread
from time import monotonic
import unittest

from .artifacts import CustodyError
from .v8_guest_rendezvous import relay_weight_channel


class GuestWeightRelayTests(unittest.TestCase):
    def test_real_unix_pipe_duplex_relay_holds_original_bytes_across_chunks(self):
        guest, relay = socket.socketpair()
        rx, producer = os.pipe()
        consumer, tx = os.pipe()
        sent = bytes(range(256)) * 1025
        errors = []

        def send():
            with os.fdopen(producer, "wb") as f:
                f.write(sent)

        def echo():
            with guest:
                while data := guest.recv(4096):
                    guest.sendall(data)
                guest.shutdown(socket.SHUT_WR)

        def bridge():
            try:
                with relay, os.fdopen(rx, "rb", buffering=0) as inbound, os.fdopen(tx, "wb", buffering=0) as outbound:
                    relay_weight_channel(relay, inbound, outbound, deadline=monotonic() + 3,
                                         still_owned=lambda: True)
            except BaseException as e:
                errors.append(e)

        threads = [Thread(target=f, daemon=True) for f in (send, echo, bridge)]
        for t in threads:
            t.start()
        with os.fdopen(consumer, "rb") as f:
            self.assertEqual(f.read(), sent)
        for t in threads:
            t.join(3)
            self.assertFalse(t.is_alive())
        self.assertEqual(errors, [])

    def test_revoked_relay_does_not_read_or_forward(self):
        guest, relay = socket.socketpair()
        rx, producer = os.pipe()
        consumer, tx = os.pipe()
        try:
            with guest, relay, os.fdopen(rx, "rb", buffering=0) as inbound, os.fdopen(
                    tx, "wb", buffering=0) as outbound:
                with self.assertRaisesRegex(CustodyError, "lost"):
                    relay_weight_channel(relay, inbound, outbound, deadline=monotonic() + 3,
                                         still_owned=lambda: False)
                self.assertTrue(os.get_blocking(inbound.fileno()))
                self.assertTrue(os.get_blocking(outbound.fileno()))
        finally:
            os.close(producer)
            os.close(consumer)


class GuestWeightRelayDeadlineTests(unittest.TestCase):
    """Real local transport with controlled admission, never GPU qualification."""

    def setUp(self):
        self.guest, self.relay = socket.socketpair()
        rx, self.producer = os.pipe()
        self.consumer, tx = os.pipe()
        self.inbound = os.fdopen(rx, "rb", buffering=0)
        self.outbound = os.fdopen(tx, "wb", buffering=0)
        for stream in (self.guest, self.relay, self.inbound, self.outbound):
            self.addCleanup(stream.close)
        for fd in (self.producer, self.consumer):
            self.addCleanup(os.close, fd)

    @staticmethod
    def available(fd):
        before = os.get_blocking(fd)
        os.set_blocking(fd, False)
        try:
            try:
                return os.read(fd, 4096)
            except BlockingIOError:
                return b""
        finally:
            os.set_blocking(fd, before)

    def assert_modes_restored(self):
        for fd in (self.inbound.fileno(), self.outbound.fileno(), self.relay.fileno()):
            self.assertTrue(os.get_blocking(fd))

    def run_relay(self, *, deadline, still_owned):
        return relay_weight_channel(self.relay, self.inbound, self.outbound,
                                    deadline=deadline, still_owned=still_owned)

    def test_slow_owner_observation_cannot_reuse_the_pre_callback_deadline(self):
        from unittest.mock import patch
        state = {"time": 0., "calls": 0}
        data = b"late-weight-request"
        os.write(self.producer, data)
        def owned():
            state["calls"] += 1
            if state["calls"] == 2:
                state["time"] = 2.
            return True
        with patch("custody.v8_guest_rendezvous.monotonic", side_effect=lambda: state["time"]):
            with self.assertRaisesRegex(CustodyError, "lost"):
                self.run_relay(deadline=1., still_owned=owned)
        self.assertEqual(self.available(self.guest.fileno()), b"")
        self.assert_modes_restored()

    def test_a_real_stalled_callback_cannot_forward_after_its_deadline(self):
        from threading import Event
        entered, release = Event(), Event()
        calls, errors = [], []
        os.write(self.producer, b"must-not-forward")
        deadline = monotonic() + .2
        def owned():
            calls.append(True)
            if len(calls) == 2:
                entered.set()
                if not release.wait(2):
                    raise AssertionError("fixture callback was not released")
            return True
        def relay():
            try:
                self.run_relay(deadline=deadline, still_owned=owned)
            except BaseException as error:
                errors.append(error)
        worker = Thread(target=relay, daemon=True)
        worker.start()
        try:
            self.assertTrue(entered.wait(1))
            Event().wait(max(0, deadline - monotonic()) + .03)
            release.set()
            worker.join(1)
            self.assertFalse(worker.is_alive())
            self.assertEqual(len(errors), 1)
            self.assertIsInstance(errors[0], CustodyError)
            self.assertEqual(self.available(self.guest.fileno()), b"")
            self.assert_modes_restored()
        finally:
            release.set()
            worker.join(1)

    def test_revocation_after_readiness_does_not_consume_unadmitted_source_bytes(self):
        import selectors
        from unittest.mock import patch
        original_selector = selectors.DefaultSelector
        state = {"owned": True}
        data = b"unconsumed"
        os.write(self.producer, data)
        class RevokingSelector(original_selector):
            def select(self, timeout=None):
                ready = super().select(timeout)
                if ready:
                    state["owned"] = False
                return ready
        with patch("custody.v8_guest_rendezvous.selectors.DefaultSelector", RevokingSelector):
            with self.assertRaisesRegex(CustodyError, "lost"):
                self.run_relay(deadline=monotonic() + 1, still_owned=lambda: state["owned"])
        self.assertEqual(self.available(self.inbound.fileno()), data)
        self.assertEqual(self.available(self.guest.fileno()), b"")
        self.assert_modes_restored()

    def test_buffered_requests_and_replies_do_not_flush_after_readiness_revocation(self):
        self.check_buffered_write_boundary(expire=False, direction="to-guest")

    def test_buffered_replies_do_not_flush_after_readiness_revocation(self):
        self.check_buffered_write_boundary(expire=False, direction="to-host")

    def test_buffered_requests_do_not_flush_after_readiness_deadline(self):
        self.check_buffered_write_boundary(expire=True, direction="to-guest")

    def test_buffered_replies_do_not_flush_after_readiness_deadline(self):
        self.check_buffered_write_boundary(expire=True, direction="to-host")

    def check_buffered_write_boundary(self, *, expire, direction):
        import selectors
        from unittest.mock import patch
        original_selector = selectors.DefaultSelector
        state = {"time": 0., "owned": True, "boundary": False}
        if direction == "to-guest":
            os.write(self.producer, b"request")
            destination = self.relay.fileno()
            observer = self.guest.fileno()
        else:
            self.guest.sendall(b"reply")
            destination = self.outbound.fileno()
            observer = self.consumer
        class ChangedSelector(original_selector):
            def select(self, timeout=None):
                ready = super().select(timeout)
                if any(key.fd == destination and flags & selectors.EVENT_WRITE for key, flags in ready):
                    state["boundary"] = True
                    if expire:
                        state["time"] = 2.
                    else:
                        state["owned"] = False
                return ready
        with (patch("custody.v8_guest_rendezvous.selectors.DefaultSelector", ChangedSelector),
              patch("custody.v8_guest_rendezvous.monotonic", side_effect=lambda: state["time"])):
            with self.assertRaisesRegex(CustodyError, "lost"):
                self.run_relay(deadline=1., still_owned=lambda: state["owned"])
        self.assertTrue(state["boundary"], "fixture must reach a real buffered write boundary")
        self.assertEqual(self.available(observer), b"")
        self.assert_modes_restored()

    def test_invalid_deadline_is_refused_before_observing_or_changing_transport(self):
        from unittest.mock import Mock
        for deadline in (True, None, "1", float("nan"), float("inf"), 10**400):
            with self.subTest(deadline=str(deadline)):
                owned = Mock(return_value=True)
                with self.assertRaisesRegex(CustodyError, "finite deadline"):
                    self.run_relay(deadline=deadline, still_owned=owned)
                owned.assert_not_called()
                self.assert_modes_restored()


    def test_owner_observation_error_is_not_swallowed_as_channel_backpressure(self):
        error = BlockingIOError("controlled owner observation unavailable")
        data, calls = b"preserved-source", []
        os.write(self.producer, data)
        def owned():
            calls.append(True)
            if len(calls) == 2:
                raise error
            return True
        with self.assertRaises(BlockingIOError) as caught:
            self.run_relay(deadline=monotonic() + .1, still_owned=owned)
        self.assertIs(caught.exception, error)
        self.assertEqual(self.available(self.inbound.fileno()), data)
        self.assertEqual(self.available(self.guest.fileno()), b"")
        self.assert_modes_restored()
