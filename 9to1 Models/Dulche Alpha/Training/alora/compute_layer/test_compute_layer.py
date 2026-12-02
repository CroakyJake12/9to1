"""CPU-only contract tests for the dedicated compute layer.

Run:
  python3 -m unittest "9to1 Models/Dulche Alpha/Training/alora/compute_layer/test_compute_layer.py"
These tests never import Torch, allocate GPU memory or touch a live trainer.
"""
from __future__ import annotations

import threading
import time
import unittest

from .backend import CpuBackend, Sm120Backend, VoltaBackend, backend_for
from .capabilities import (
    Admission, Cpu, Gpu, Pool, RTX_UUID, Storage, VOLTA_UUID, admit, parse_nvidia_smi,
)
from .prefetch import DoubleBufferedPrefetcher
from .profile_step import StepProfiler
from .residency import plan_from_profile, plan_residency

CSV = "\n".join([
    f"{RTX_UUID}, NVIDIA GeForce RTX 5080, 37, 2808, 16303, 12, 43.9, 360.0",
    f"{VOLTA_UUID}, Tesla V100-PCIE-16GB, 29, 240, 16384, 0, 22.6, 165.0",
])
GOOD = Pool(
    gpus=parse_nvidia_smi(CSV),
    cpu=Cpu(threads=32, available_ram_mib=68_000, total_ram_mib=96_000),
    storage=Storage(free_bytes=89 << 30, read_bytes=0, write_bytes=0),
    thermal_halted=False,
)


class CapabilityTests(unittest.TestCase):
    def test_parse_and_free(self) -> None:
        gpus = parse_nvidia_smi(CSV)
        self.assertEqual(len(gpus), 2)
        self.assertEqual(gpus[0].free_mib, 16303 - 2808)
        self.assertEqual(gpus[1].power_limit_w, 165.0)

    def test_sm120_choice(self) -> None:
        a = admit(GOOD)
        self.assertTrue(a.allowed)
        self.assertEqual(a.backend, "sm120")
        self.assertEqual(a.device_uuid, RTX_UUID)

    def test_ram_floor_blocks(self) -> None:
        bad = Pool(GOOD.gpus, Cpu(32, 1000, 96_000), GOOD.storage, False)
        a = admit(bad)
        self.assertFalse(a.allowed)
        self.assertEqual(a.backend, "cpu")
        self.assertIn("RAM", a.reasons[0])

    def test_thermal_halt_blocks(self) -> None:
        a = admit(Pool(GOOD.gpus, GOOD.cpu, GOOD.storage, True))
        self.assertFalse(a.allowed)

    def test_cpu_fallback_when_rtx_hot(self) -> None:
        hot = Pool(
            tuple(g for g in GOOD.gpus if g.uuid != RTX_UUID),
            GOOD.cpu, GOOD.storage, False,
        )
        a = admit(hot)
        self.assertTrue(a.allowed)
        self.assertEqual(a.backend, "cpu")
        self.assertTrue(a.reasons)

    def test_volta_only_if_allowed(self) -> None:
        no_rtx = Pool(
            tuple(g for g in GOOD.gpus if g.uuid != RTX_UUID),
            GOOD.cpu, GOOD.storage, False,
        )
        self.assertEqual(admit(no_rtx).backend, "cpu")
        self.assertEqual(admit(no_rtx, allow_volta=True).backend, "volta")


class ResidencyTests(unittest.TestCase):
    def setUp(self) -> None:
        self.topology = {f"layer.{i}": 8 for i in range(6)}
        self.selected = {f"layer.{i}": (i % 4,) for i in range(6)}
        self.bytes = {f"layer.{i}": 100 for i in range(6)}

    def test_bounded_and_selected_only(self) -> None:
        plan = plan_residency(
            self.topology, self.selected, self.bytes,
            cache_bytes=250, activation_order=tuple(self.topology),
        )
        self.assertLessEqual(plan.resident_bytes, 250)
        self.assertEqual(len(plan.hot) + len(plan.warm) + len(plan.cold), 6)
        for layer, experts in plan.hot:
            self.assertEqual(experts, (self.selected[layer][0],))

    def test_deterministic(self) -> None:
        a = plan_residency(self.topology, self.selected, self.bytes,
                           cache_bytes=250, activation_order=tuple(reversed(self.topology)))
        b = plan_residency(self.topology, self.selected, self.bytes,
                           cache_bytes=250, activation_order=tuple(reversed(self.topology)))
        self.assertEqual(a, b)

    def test_expert_out_of_range(self) -> None:
        bad = dict(self.selected)
        bad["layer.0"] = (8,)
        with self.assertRaises(ValueError):
            plan_residency(self.topology, bad, self.bytes, cache_bytes=250,
                           activation_order=tuple(self.topology))

    def test_profile_topology(self) -> None:
        profile = {"layers": {k: {"routing_mass_sum": [0.0] * 8} for k in self.topology}}
        plan = plan_from_profile(profile, selected=self.selected, expert_bytes=self.bytes,
                                 cache_bytes=250)
        self.assertEqual(len(plan.hot) + len(plan.warm) + len(plan.cold), 6)


class PrefetchTests(unittest.TestCase):
    def test_dedupe_and_hits(self) -> None:
        calls = []

        def load(key):
            calls.append(key)
            return b"x" * 10

        with DoubleBufferedPrefetcher(load, max_in_flight=2, buffer_bytes=100) as p:
            self.assertEqual(p.prefetch(["a", "a", "b", "c"]), 2)
            self.assertLessEqual(p.in_flight, 2)
            self.assertEqual(p.get("a"), b"x" * 10)
            self.assertEqual(p.get("a"), b"x" * 10)
            self.assertEqual(calls.count("a"), 1)
            self.assertGreaterEqual(p.stats.hits, 1)

    def test_bounded_resident_bytes(self) -> None:
        def load(key):
            return b"y" * 10

        with DoubleBufferedPrefetcher(load, max_in_flight=4, buffer_bytes=25) as p:
            for key in "abcdef":
                p.get(key)
            self.assertLessEqual(p.resident_bytes, 25)
            self.assertGreaterEqual(p.stats.evictions, 1)

    def test_cancel_is_clean(self) -> None:
        def load(key):
            time.sleep(0.01)
            return b"z"

        p = DoubleBufferedPrefetcher(load, max_in_flight=4, buffer_bytes=100)
        p.prefetch(["a", "b", "c", "d"])
        p.cancel()
        self.assertEqual(p.in_flight, 0)
        self.assertEqual(p.resident_bytes, 0)


class ProfilerTests(unittest.TestCase):
    def test_metrics(self) -> None:
        clock_values = iter([10.0, 12.0])
        io_values = iter([(0, 0), (1000, 500)])
        profiler = StepProfiler(
            clock=lambda: next(clock_values),
            io_reader=lambda: next(io_values),
            mem_reader=lambda: 42_000.0,
            gpu_reader=lambda: (55.0, 3000.0, 40.0, 180.0),
        )
        with profiler.step(tokens=1000) as ctx:
            pass
        m = ctx.metrics
        self.assertIsNotNone(m)
        self.assertEqual(m.wall_s, 2.0)
        self.assertEqual(m.tokens_per_s, 500.0)
        self.assertEqual(m.read_bytes, 1000)
        self.assertEqual(m.write_bytes, 500)
        self.assertEqual(m.temp_c, 55.0)


class BackendTests(unittest.TestCase):
    def test_choices(self) -> None:
        a = admit(GOOD)
        self.assertIsInstance(backend_for(a), Sm120Backend)
        no_rtx = Pool(tuple(g for g in GOOD.gpus if g.uuid != RTX_UUID),
                      GOOD.cpu, GOOD.storage, False)
        self.assertIsInstance(backend_for(admit(no_rtx)), CpuBackend)
        self.assertIsInstance(backend_for(admit(no_rtx, allow_volta=True)), VoltaBackend)

    def test_contract(self) -> None:
        a = Admission(True, "sm120", RTX_UUID, 8192, 2, (), GOOD)
        b = backend_for(a)
        self.assertEqual(b.supports(), {"load", "prefetch"})
        self.assertTrue(callable(b.prefetch_factory(lambda k: b"x")))


if __name__ == "__main__":
    unittest.main()
