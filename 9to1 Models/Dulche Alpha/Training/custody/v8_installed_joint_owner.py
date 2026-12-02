"""Application-owned v8 worker binding and a local peer-credential lease channel.

A registered supervisor calls run_owned_binding() in the supervised worker
(or its broker-owned bootstrap). Bare CLI/SSH cannot create a binding. The
application never decides that an unobserved GPU or a missing Flash socket
is safe. Local grant server takes the live authority, not client flags.
"""
from contextlib import contextmanager
from contextvars import ContextVar
from dataclasses import dataclass, replace
import math
import os
import selectors
import socket
import struct
from threading import Lock
from time import monotonic
from uuid import UUID

from .artifacts import CustodyError, canonical_id
from .v8_joint_registration import JointRegistration, RankProcessReceipt
from .v8_linux_process_owner import LinuxProcess as LinuxOwnedProcess, _read_process

_REQ = struct.Struct("!4s16sBQQ")  # op, attempt, logical rank, actual step, sequence
_ACK = struct.Struct("!4sQd")      # op, sequence, same-machine monotonic deadline
_MAX_GRANT_SECONDS = .5
_DEFAULT_EXCHANGE_SECONDS = 1.0
_MAX_EXCHANGE_SECONDS = 5.0
_CURRENT = ContextVar("registered joint v8 worker", default=None)


def _identity(attempt):
    value = UUID(canonical_id(attempt))
    if value.int == 0:
        raise CustodyError("Invalid zero v8 owner attempt.")
    return value.bytes


def observe_process(pid):
    if type(pid) is not int or pid < 2:
        raise CustodyError("Invalid local owned process PID.")
    return _read_process(pid)


def _peer(connection):
    if (type(connection) is not socket.socket or connection.family != socket.AF_UNIX
            or connection.type != socket.SOCK_STREAM):
        raise CustodyError("A private, already-owned local Unix connection is required.")
    pid, uid, _ = struct.unpack("3i", connection.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))
    observed = observe_process(pid)
    if observed.uid != uid:
        raise CustodyError("The local process UID changed during owner binding.")
    return observed


def _exchange_budget(value):
    # Check the bounded comparison before isfinite: JSON can contain an integer
    # larger than float can represent. Invalid configuration must fail closed.
    if (type(value) not in (int, float) or not 0 < value <= _MAX_EXCHANGE_SECONDS
            or not math.isfinite(value)):
        raise CustodyError("A finite local grant exchange budget of at most five seconds is required.")
    return float(value)


def _retire_socket(connection):
    # Only this already-owned transport is closed. This is not rank-process,
    # cgroup, GPU-release or mentor-restoration evidence.
    try:
        connection.shutdown(socket.SHUT_RDWR)
    except OSError:
        pass
    connection.close()


class _GrantChannel:
    """One exclusive stream with an absolute monotonic I/O budget.

    Do not use socket.makefile here: a buffered read can block after a readiness
    sample or retain a partial acknowledgement after a timeout. Nonblocking
    send/recv and one unchanged deadline bound all fragments together.
    """

    def __init__(self, connection):
        self.socket = connection
        connection.setblocking(False)

    def _wait(self, event, deadline):
        with selectors.DefaultSelector() as selector:
            selector.register(self.socket, event)
            while True:
                remaining = None if deadline is None else deadline - monotonic()
                if remaining is not None and remaining <= 0:
                    raise CustodyError("The local grant exchange exceeded its total deadline.")
                if selector.select(remaining):
                    if deadline is not None and monotonic() >= deadline:
                        raise CustodyError("The local grant exchange exceeded its total deadline.")
                    return

    def receive(self, length, deadline, *, allow_eof=False):
        data = bytearray()
        while len(data) < length:
            self._wait(selectors.EVENT_READ, deadline)
            try:
                chunk = self.socket.recv(length - len(data))
            except BlockingIOError:
                continue
            if not chunk:
                if allow_eof and not data:
                    return None
                raise CustodyError("The local grant stream ended before its complete frame.")
            data.extend(chunk)
        return bytes(data)

    def send(self, data, deadline):
        pending = memoryview(data)
        while pending:
            self._wait(selectors.EVENT_WRITE, deadline)
            try:
                count = self.socket.send(pending)
            except BlockingIOError:
                continue
            if count <= 0:
                raise CustodyError("The local grant stream did not accept its complete frame.")
            pending = pending[count:]


def serve_local_rank_grants(connection, *, attempt, rank, expected_worker, authorize_live,
                            clock=monotonic, exchange_timeout_seconds=_DEFAULT_EXCHANGE_SECONDS):
    """Run by the local independent weight/thermal authority, not training rank.

    authorize_live(worker, attempt, rank, step) is the installed current
    cutoff, active guarded lease and both-model Flash absence proof, arriving
    through the supervisor's control channel as an absolute local expiry.
    It can return None to deny and must not use another machine's clock.
    This method grants ≤0.5s and never restores/reloads anything.

    Owns the supplied stream. An idle worker may compute between requests;
    after the first request byte, all remaining I/O shares one deadline.
    An existing positive socket timeout remains the idle bound and also caps
    the exchange budget; taking nonblocking ownership cannot lengthen it.
    authorize_live remains an independently supervised callback: it cannot be
    preempted here, but a late return cannot publish a grant. Client waiting is
    bounded separately even when that callback is stalled.
    """
    budget = _exchange_budget(exchange_timeout_seconds)
    candidate = _peer(connection)
    if type(expected_worker) is not LinuxOwnedProcess or expected_worker != candidate:
        raise CustodyError("The request does not come from the original owned worker.")
    if type(rank) is not int or rank not in (0, 1) or not callable(authorize_live):
        raise CustodyError("No independently owned live admission policy.")
    identity = _identity(attempt)
    caller_timeout = connection.gettimeout()
    if caller_timeout is not None and caller_timeout > 0:
        budget = min(budget, caller_timeout)
    else:
        caller_timeout = None
    try:
        channel = _GrantChannel(connection)
        seq, previous_step = 0, 0
        while True:
            idle_deadline = None if caller_timeout is None else monotonic() + caller_timeout
            prefix = channel.receive(1, idle_deadline, allow_eof=True)
            if prefix is None:
                return
            deadline = monotonic() + budget
            op, got, target, step, ordinal = _REQ.unpack(prefix + channel.receive(_REQ.size - 1, deadline))
            if (op != b"DVR1" or got != identity or target != rank or ordinal != seq or step == 0
                    or step < previous_step or observe_process(candidate.pid) != candidate):
                raise CustodyError("The live v8 grant request is stale or outside its assigned rank.")
            authorized_end = authorize_live(candidate, attempt, rank, step)
            now = clock()
            # A huge integer must not reach float conversion/isfinite. A valid
            # authorization can be longer than this protocol's short grant.
            if (type(authorized_end) not in (int, float) or not now < authorized_end < 2**53
                    or not math.isfinite(authorized_end)):
                channel.send(_ACK.pack(b"DVE1", seq, 0), deadline)
                return
            if observe_process(candidate.pid) != candidate:
                raise CustodyError("The original local worker changed during grant authorization.")
            channel.send(_ACK.pack(b"DVA1", seq, min(authorized_end, now + _MAX_GRANT_SECONDS)), deadline)
            seq += 1
            previous_step = step
    except CustodyError:
        raise
    except (OSError, ValueError) as error:
        raise CustodyError("The local grant transport failed and was retired.") from error
    finally:
        _retire_socket(connection)


class LocalRankGrant:
    """Worker client, permanently retired after any uncertain exchange.

    A cached grant is a short original-authority observation, not a recovery
    permission. Timeout, protocol error, close or overlapping callers clears
    it and shuts down this exact socket. Never resend an uncertain sequence or
    create a replacement connection here; the supervised attempt must settle.
    """

    def __init__(self, connection, *, attempt, rank, expected_authority, clock=monotonic,
                 exchange_timeout_seconds=_DEFAULT_EXCHANGE_SECONDS):
        budget = _exchange_budget(exchange_timeout_seconds)
        if (type(rank) is not int or rank not in (0, 1)
                or type(expected_authority) is not LinuxOwnedProcess or _peer(connection) != expected_authority):
            raise CustodyError("The rank grant peer is not the pinned local supervisory owner.")
        self._identity = _identity(attempt)
        caller_timeout = connection.gettimeout()
        if caller_timeout is not None and caller_timeout > 0:
            budget = min(budget, caller_timeout)
        self._sock, self._authority = connection, expected_authority
        self.rank, self._clock, self._budget = rank, clock, budget
        self._seq, self._step, self._expiry, self._closed = 0, None, 0.0, False
        self._state, self._operation = Lock(), Lock()
        self._channel = _GrantChannel(connection)

    def close(self):
        with self._state:
            first_close = not self._closed
            self._closed, self._expiry = True, 0.0
        if first_close:
            try:
                self._sock.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass
        # Shutdown wakes the operation; closing its descriptor while epoll is
        # waiting can remove that wakeup. The original operation owns final
        # close until it settles. No new operation is admitted after _closed.
        if not self._operation.locked():
            self._sock.close()

    @contextmanager
    def _exclusive_operation(self):
        if not self._operation.acquire(blocking=False):
            self.close()
            raise CustodyError("Concurrent local grant requests retired the ambiguous channel.")
        try:
            with self._state:
                if self._closed:
                    raise CustodyError("The original local grant channel is retired.")
            yield
        except CustodyError:
            self.close()
            raise
        except (OSError, ValueError) as error:
            self.close()
            raise CustodyError("The local grant transport failed and was retired.") from error
        except BaseException:
            self.close()
            raise
        finally:
            # Final descriptor custody and lock handoff are one state-locked
            # transition. An old finalizer must never close a new operation's
            # socket after releasing _operation. Holding _state through release
            # also prevents close() from missing the last descriptor owner.
            with self._state:
                try:
                    if self._closed:
                        self._sock.close()
                finally:
                    self._operation.release()

    def _request(self):
        # Caller holds _operation; close() can still cancel the exact transport
        # without waiting for this exchange or any process-local callback.
        deadline = monotonic() + self._budget
        with self._state:
            step, sequence = self._step, self._seq
            self._expiry = 0.0
        if step is None or observe_process(self._authority.pid) != self._authority:
            raise CustodyError("The original live grant authority is no longer available.")
        self._channel.send(_REQ.pack(b"DVR1", self._identity, self.rank, step, sequence), deadline)
        op, seq, end = _ACK.unpack(self._channel.receive(_ACK.size, deadline))
        if (op != b"DVA1" or seq != sequence
                or not 0 < end - self._clock() <= _MAX_GRANT_SECONDS):
            raise CustodyError("No current original joint compute grant.")
        if observe_process(self._authority.pid) != self._authority or monotonic() >= deadline:
            raise CustodyError("The original grant owner or total exchange deadline changed.")
        with self._state:
            if self._closed:
                raise CustodyError("The original local grant channel is retired.")
            self._seq += 1
            self._expiry = end
        return end

    def check_admission(self, rank, step):
        if type(rank) is not int or rank != self.rank or type(step) is not int or not 0 < step < 2**64:
            raise CustodyError("Request outside the owned v8 rank step.")
        with self._exclusive_operation():
            with self._state:
                if self._step is not None and step < self._step:
                    raise CustodyError("Stale v8 rank step cannot be granted.")
                if self._step != step:
                    self._step, self._expiry = step, 0.0
                expired = self._clock() >= self._expiry
            if expired:
                self._request()
            with self._state:
                if self._closed or not self._clock() < self._expiry:
                    raise CustodyError("The original local grant is no longer current.")
            return True

    def mentor_quiesced(self):
        with self._state:
            return not self._closed and self._step is not None and self._clock() < self._expiry

    def wait_for_compute(self):
        with self._exclusive_operation():
            return self._request()


@dataclass(frozen=True, slots=True)
class BoundRankWorker:
    registration: JointRegistration
    receipt: RankProcessReceipt
    admission: object
    grant: LocalRankGrant
    attest_process: object
    publish_completion: object
    startup_streams: tuple

    def verify_owner(self, admission):
        return (self.admission is admission and self.attest_process(self.receipt) is True
                and self.grant.check_admission(self.receipt.logical_rank, admission.step) is True)


@dataclass(frozen=True, slots=True)
class BoundWeightWorker:
    """One supervised CPU relay to the exact already-owned V100 rank.

    The relay has its own real process identity. It never borrows a CUDA
    identity from the early rank or treats SSH-client exit as guest release.
    The adapter owns this connection and the independent current grant source.
    """
    registration: JointRegistration
    attempt_id: str
    gpu_uuid: str
    step: int
    process: LinuxOwnedProcess
    early_receipt: RankProcessReceipt
    connection: socket.socket
    startup_streams: tuple
    deadline: float
    authorize_live: object
    publish_completion: object

    def verify_owner(self):
        if (type(self.registration) is not JointRegistration
                or type(self.process) is not LinuxOwnedProcess
                or type(self.early_receipt) is not RankProcessReceipt
                or type(self.step) is not int or not 1 <= self.step <= 400
                or type(self.deadline) not in (int, float)
                or not monotonic() < self.deadline < 2**53 or not math.isfinite(self.deadline)
                or not callable(self.authorize_live) or not callable(self.publish_completion)
                or type(self.startup_streams) is not tuple or len(self.startup_streams) != 2
                or any(not callable(getattr(stream, "fileno", None)) for stream in self.startup_streams)):
            raise CustodyError("No bounded installed weight-relay ownership.")
        _identity(self.attempt_id)
        rank, _, _, gpu, runtime, bundle = self.registration.runtime_bindings[0]
        receipt = self.early_receipt
        original = observe_process(os.getpid())
        peer = _peer(self.connection)
        if (rank != 0 or original != self.process or original.pid == peer.pid or original.uid != peer.uid
                or self.gpu_uuid != gpu or receipt.attempt_id != self.attempt_id
                or receipt.logical_rank != 0 or receipt.gpu_uuid != gpu
                or receipt.runtime_sha256 != runtime or receipt.bundle_sha256 != bundle
                or (receipt.pid, receipt.start_ticks, receipt.cgroup) != (peer.pid, peer.start_ticks, peer.cgroup)
                or self.authorize_live(original, receipt, self.attempt_id, self.step) is not True
                or observe_process(original.pid) != original or _peer(self.connection) != peer
                or not monotonic() < self.deadline):
            raise CustodyError("The installed relay lost its exact peer or current joint authority.")
        return True

    def relay_owned_weight_channel(self):
        from .v8_guest_rendezvous import relay_weight_channel

        self.verify_owner()
        relay_weight_channel(self.connection, *self.startup_streams,
                             deadline=self.deadline, still_owned=self.verify_owner)
        self.verify_owner()
        self.publish_completion({"schema": "v8-owned-weight-relay-result-v1",
                                 "attempt_id": self.attempt_id, "step": self.step,
                                 "pid": self.process.pid, "start_ticks": self.process.start_ticks,
                                 "cgroup": self.process.cgroup, "relay_complete": True,
                                 "gpu_release_verified": False})
        return 0


@contextmanager
def bind_worker(role, attempt, gpu_uuid):
    binding = _CURRENT.get()
    if role == "weights":
        if (type(binding) is not BoundWeightWorker or binding.attempt_id != attempt
                or binding.gpu_uuid != gpu_uuid or binding.verify_owner() is not True):
            raise CustodyError("This executable has no immutable registered weight owner.")
        yield binding
        return
    if (type(binding) is not BoundRankWorker or binding.admission.role != role
            or binding.receipt.attempt_id != attempt or binding.receipt.gpu_uuid != gpu_uuid
            or binding.verify_owner(binding.admission) is not True):
        raise CustodyError("This executable has no immutable registered joint owner.")
    yield binding


def run_owned_weight_binding(binding):
    """Enter the fixed weight role only after the installed adapter's proof."""
    from .v8_registered_rank import main

    if type(binding) is not BoundWeightWorker or binding.verify_owner() is not True:
        raise CustodyError("No supervised original weight-relay binding.")
    if _CURRENT.get() is not None:
        raise CustodyError("The original process is already bound to a joint role.")
    token = _CURRENT.set(binding)
    try:
        return main(["weights", "--attempt", binding.attempt_id, "--gpu-uuid", binding.gpu_uuid])
    finally:
        _CURRENT.reset(token)


def run_owned_binding(binding):
    """Entry invoked from the exact pinned native/guest supervisor.

    Uses the actual prepared publisher inputs, RNG and owned channel ports
    carried by RegisteredRankRun. Applies the authenticated same-machine
    grant client to every rank gate, then calls the rank application.
    """
    from .v8_guest_main_channel import FrozenGuestMainChannel
    from .v8_joint_jobs import identify_owned_worker
    from .v8_registered_rank import PinnedRankInputs, RegisteredRankRun, main

    if (type(binding) is not BoundRankWorker or type(binding.registration) is not JointRegistration
            or type(binding.receipt) is not RankProcessReceipt or type(binding.admission) is not RegisteredRankRun
            or type(binding.grant) is not LocalRankGrant or not callable(binding.attest_process)
            or not callable(binding.publish_completion) or type(binding.startup_streams) is not tuple
            or len(binding.startup_streams) != 2):
        raise CustodyError("No supervised joint rank binding.")
    admission, receipt = binding.admission, binding.receipt
    rank = 0 if admission.role == "early" else 1
    _, _, _, gpu, runtime, bundle = binding.registration.runtime_bindings[rank]
    if (admission.role not in ("early", "tail") or receipt.logical_rank != rank
            or receipt.gpu_uuid != admission.gpu_uuid or receipt.gpu_uuid != gpu
            or receipt.runtime_sha256 != runtime or receipt.bundle_sha256 != bundle
            or receipt.cuda_capability != ((7, 0), (12, 0))[rank] or receipt.visible_cuda_count != 1
            or receipt.attempt_id != admission.attempt_id or binding.grant.rank != rank
            or binding.grant._identity != _identity(admission.attempt_id)
            or receipt.ownership_id != admission.owner
            or type(admission.inputs) is not PinnedRankInputs
            or admission.inputs.rank_manifest_sha256 != binding.registration.rank_manifest_sha256[rank]):
        raise CustodyError("The process grant does not own the admitted rank or GPU.")
    channel = admission.main_channel
    if (type(channel) is not FrozenGuestMainChannel
            or channel._in is not binding.startup_streams[0]
            or channel._out is not binding.startup_streams[1]
            or binding.attest_process(receipt) is not True):
        raise CustodyError("The startup and data pipe must be the same originally owned process channel.")
    identify_owned_worker(receipt, *binding.startup_streams)
    ports = replace(admission.ports, check_admission=binding.grant.check_admission,
                    mentor_quiesced=binding.grant.mentor_quiesced)
    admission = replace(admission, ports=ports, local_control=binding.grant)
    scoped = replace(binding, admission=admission)
    token = _CURRENT.set(scoped)
    try:
        return main([admission.role, "--attempt", admission.attempt_id, "--gpu-uuid", admission.gpu_uuid])
    finally:
        _CURRENT.reset(token)
