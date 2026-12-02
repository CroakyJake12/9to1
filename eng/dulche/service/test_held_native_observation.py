"""Continuing resource custody must cover original allocations and unknown demand."""
import tempfile
import threading
import unittest
from contextlib import ExitStack
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock, patch

import resource_transitions as rt
import training_park as park


class NativeCustodyTests(unittest.TestCase):
    def setUp(self):
        self.prior = {"model": "model", "resident_pids": [10, 20]}
        stack = ExitStack()
        self.addCleanup(stack.close)
        self.native = stack.enter_context(patch.object(park, "_native",
            return_value=("unit", {}, 10, "key", "digest")))
        self.freeze = stack.enter_context(patch.object(park, "_freeze_state",
            return_value="frozen"))
        self.members = stack.enter_context(patch.object(park, "_members",
            return_value={10}))
        self.attributed = stack.enter_context(patch.object(park, "_attributed",
            return_value=0))

    def test_verified_original_release(self):
        self.assertIs(park.parked_native(object(), self.prior), True)
        self.attributed.assert_called_once_with({10, 20})

    def test_former_child_still_holds_memory(self):
        self.attributed.side_effect = lambda pids: 512 if 20 in pids else 0
        self.assertIs(park.parked_native(object(), self.prior), False)

    def test_missing_or_invalid_original_owners(self):
        for value in (None, [], [20], [10, True], [10, -1], "10"):
            with self.subTest(value=value):
                self.prior["resident_pids"] = value
                self.assertIs(park.parked_native(object(), self.prior), False)
        del self.prior["resident_pids"]
        self.assertIs(park.parked_native(object(), self.prior), False)
        self.attributed.assert_not_called()

    def test_new_child_during_memory_probe(self):
        self.members.side_effect = [{10}, {10, 30}]
        self.assertIs(park.parked_native(object(), self.prior), False)

    def test_thawed_during_memory_probe(self):
        self.freeze.side_effect = ["frozen", "running"]
        self.assertIs(park.parked_native(object(), self.prior), False)

    def test_unobservable_allocation(self):
        self.attributed.side_effect = OSError("fixture")
        self.assertIs(park.parked_native(object(), self.prior), False)


class HeldObservationTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.doc = {"owner": "cycle:1", "phase": "held", "models": [
            {"id": mid, "native": {"model": mid}, "stage": "parked",
             "release": {"release_verified": True}} for mid in ("a", "b")]}
        ctx = SimpleNamespace(lock=threading.RLock(), engines=object(),
            state=SimpleNamespace(directory=Path(tmp.name), get=Mock(return_value=self.doc)))
        self.window = rt.ResourceWindows(ctx)
        self.window.current = Mock(return_value=self.doc)
        self.handoff = Mock()
        self.handoff.parked.return_value = True
        self.handoff.direct_waiting.return_value = False
        patcher = patch.object(rt, "handoff", self.handoff)
        patcher.start()
        self.addCleanup(patcher.stop)

    def test_healthy_observations(self):
        out = self.window.status()
        self.assertIs(out["release_valid"], True)
        self.assertIs(out["direct_inference_waiting"], False)
        self.assertEqual(self.handoff.direct_waiting.call_count, 2)

    def test_unknown_direct_demand_is_not_idle(self):
        for value in (None, 0, "", [], {}):
            with self.subTest(value=value):
                self.handoff.direct_waiting.side_effect = [False, value]
                out = self.window.status()
                self.assertIs(out["release_valid"], True)
                self.assertIs(out["direct_inference_waiting"], True)

    def test_direct_probe_failure_preserves_custody_observation(self):
        self.handoff.direct_waiting.side_effect = [False, OSError("fixture")]
        out = self.window.status()
        self.assertIs(out["release_valid"], True)
        self.assertIs(out["direct_inference_waiting"], True)
        self.assertEqual(out["phase"], "held")

    def test_physical_probe_failure_does_not_hide_demand(self):
        self.handoff.parked.side_effect = rt.Fault(409, "fixture")
        self.handoff.direct_waiting.side_effect = [False, True]
        out = self.window.status()
        self.assertIs(out["release_valid"], False)
        self.assertIs(out["direct_inference_waiting"], True)
        self.assertEqual(out["models"], self.doc["models"])

    def test_physical_failure_and_known_idle_remain_distinct(self):
        self.handoff.parked.side_effect = OSError("fixture")
        out = self.window.status()
        self.assertIs(out["release_valid"], False)
        self.assertIs(out["direct_inference_waiting"], False)


if __name__ == "__main__":
    unittest.main()
