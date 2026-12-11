#!/usr/bin/env python3
"""Broker admission tests (owner bridge 1348): live-fix parity + cross-process behaviour.

Run: python3 -m unittest eng.development.tests.test_sdk_lane_broker (from repo root)
or:  python3 eng/development/tests/test_sdk_lane_broker.py
"""
from __future__ import annotations

import fcntl
import importlib.util
import json
import os
import subprocess
import sys
import tempfile
import time
import unittest
import uuid
from pathlib import Path
from unittest import mock

BROKER_PATH = Path(__file__).resolve().parents[1] / "sdk_lane_broker.py"
spec = importlib.util.spec_from_file_location("sdk_lane_broker", BROKER_PATH)
broker_mod = importlib.util.module_from_spec(spec)
spec.loader.exec_module(broker_mod)


def make_ticket(root: Path, priority=0, enqueued_offset_ms=0):
    return {
        "id": uuid.uuid4().hex,
        "tree_key": broker_mod.tree_key(root),
        "tree_root": str(root.resolve()),
        "pid": os.getpid(),
        "priority": priority,
        "enqueued_unix_ms": int(time.time() * 1000) + enqueued_offset_ms,
        "slot": 0,
        "detail": None,
    }


class BrokerTestCase(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(prefix="sdk-broker-test-")
        self.root = Path(self.tmp.name)
        self.state = self.root / "state"
        self.tree_a = self.root / "tree-a"; self.tree_a.mkdir()
        self.tree_b = self.root / "tree-b"; self.tree_b.mkdir()
        # Isolate from any real legacy lock on this machine.
        self.legacy = self.root / "legacy-nonexistent.lock"
        patcher = mock.patch.object(broker_mod, "legacy_lock_path", lambda: self.legacy)
        patcher.start()
        self.addCleanup(patcher.stop)
        self.addCleanup(self.tmp.cleanup)

    def broker(self, max_slots=8):
        return broker_mod.Broker(self.state, max_slots, guard_mib=1, reserve_mib=1)


class TestLiveFixes(BrokerTestCase):
    def test_memory_unavailable_fails_closed(self):
        ticket = make_ticket(self.tree_a)
        b = self.broker()
        b._write_ticket(ticket)
        with mock.patch.object(broker_mod, "mem_available_mib", return_value=None):
            slot, _, _ = b.admit(ticket)
        self.assertEqual(0, slot)
        detail = b._read_ticket(ticket["id"])["detail"]
        self.assertIn("MemAvailable unavailable", detail)

    def test_transitional_slot_holder_is_counted(self):
        # A shell lane holding lane-1.lock without any ticket occupies the only slot.
        b = self.broker(max_slots=1)
        fd = os.open(self.state / "lane-1.lock", os.O_RDWR | os.O_CREAT, 0o600)
        fcntl.flock(fd, fcntl.LOCK_EX)
        self.addCleanup(os.close, fd)
        ticket = make_ticket(self.tree_a)
        b._write_ticket(ticket)
        slot, _, _ = b.admit(ticket)
        self.assertEqual(0, slot)
        self.assertIn("occupied", b._read_ticket(ticket["id"])["detail"])

    def test_other_ticket_reservation_is_not_persisted(self):
        b = self.broker(max_slots=2)
        other = make_ticket(self.tree_b, priority=2, enqueued_offset_ms=-1000)
        mine = make_ticket(self.tree_a, priority=0)
        b._write_ticket(other)
        b._write_ticket(mine)
        slot, tree_fd, slot_fd = b.admit(mine)
        try:
            self.assertEqual(2, slot)  # earlier priority ticket reserved slot 1 in-memory
            self.assertEqual(0, b._read_ticket(other["id"])["slot"])  # not persisted
        finally:
            if tree_fd is not None:
                os.close(tree_fd)
            if slot_fd is not None:
                os.close(slot_fd)


class TestCrossProcess(BrokerTestCase):
    def _run_broker(self, extra, timeout_s):
        cmd = [sys.executable, str(BROKER_PATH), "run",
               "--state-dir", str(self.state), "--guard-mib", "1", "--reserve-mib", "1",
               "--floor-mib", "1", "--timeout", str(timeout_s)] + extra
        return subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)

    def test_same_tree_second_process_defers_75_other_tree_admits(self):
        holder = self._run_broker(
            ["--tree-root", str(self.tree_a), "--", "/bin/sleep", "4"], timeout_s=10)
        try:
            # Wait until holder publishes admission.
            deadline = time.time() + 10
            admitted = []
            while time.time() < deadline and not admitted:
                time.sleep(0.2)
                admitted = [t for t in self.broker()._read_all() if t.get("slot")]
            self.assertTrue(admitted, "holder broker never admitted")

            second = self._run_broker(
                ["--tree-root", str(self.tree_a), "--", "/bin/echo", "SHOULD_NOT_RUN"], timeout_s=1)
            out, _ = second.communicate(timeout=20)
            self.assertEqual(75, second.returncode, out)
            self.assertIn("deferred", out)

            other = self._run_broker(
                ["--tree-root", str(self.tree_b), "--", "/bin/echo", "OTHER_TREE_OK"], timeout_s=5)
            out, _ = other.communicate(timeout=20)
            self.assertEqual(0, other.returncode, out)
        finally:
            holder.wait(timeout=20)


if __name__ == "__main__":
    unittest.main(verbosity=2)
