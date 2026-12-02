"""CPU numeric tests only; never initialize CUDA or use model weights."""
from dataclasses import dataclass
import unittest

import torch

from alora.frozen_cache import FrozenMatrixCache, borrow_matrix, current_cache, frozen_cache_scope


@dataclass(frozen=True)
class Ref:
    tensor_name: str
    source_identity: str = "a" * 64
    shape: tuple = (2, 2)


class Store:
    source_identity = "a" * 64

    def __init__(self):
        self.verifications = []
        self.loads = []
        self.fail = False

    def verify_matrix(self, ref):
        self.verifications.append(ref)
        if self.fail:
            raise ValueError("Changed encoded bytes")

    def load(self, ref):
        self.loads.append(ref)
        return torch.tensor([[1., 2.], [3., 4.]])


class FrozenCacheTests(unittest.TestCase):
    def setUp(self):
        self.store = Store()
        self.budget = 32
        self.cache = FrozenMatrixCache(self.store, device="cpu", dtype=torch.float32,
                                       allowance=lambda: self.budget)
        self.addCleanup(self.cache.close)
        self.a, self.b, self.c = (Ref(name) for name in "abc")

    def borrow(self, ref, **kwargs):
        return self.cache.borrow(self.store, ref, device="cpu", dtype=torch.float32,
                                 load=lambda: self.store.load(ref), **kwargs)

    def test_hit_revalidates_without_rematerialization(self):
        with self.borrow(self.a) as first:
            with self.borrow(self.a) as second:
                self.assertIs(first, second)
                self.assertEqual(self.cache.stats["leased_entries"], 1)
        self.assertEqual(self.store.loads, [self.a])
        self.assertEqual(self.store.verifications, [self.a])
        self.assertEqual(self.cache.stats["resident_payload_bytes"], 16)
        self.assertEqual(self.cache.stats["hits"], 1)

    def test_lru_and_live_lease_are_respected(self):
        with self.borrow(self.a):
            with self.borrow(self.b):
                with self.borrow(self.c):
                    self.assertEqual(self.cache.stats["resident_payload_bytes"], 32)
                    self.assertEqual(self.cache.stats["bypasses"], 1)
            with self.borrow(self.c):
                self.assertEqual(self.cache.stats["resident_payload_bytes"], 32)
                self.assertEqual(self.cache.stats["evictions"], 1)
            with self.borrow(self.a):
                pass
        self.assertEqual(self.store.loads, [self.a, self.b, self.c, self.c])

    def test_budget_shrink_refuses_new_work_while_pinned(self):
        with self.borrow(self.a):
            self.budget = 0
            with self.assertRaises(MemoryError):
                with self.borrow(self.b):
                    pass
        with self.borrow(self.b):
            self.assertEqual(self.cache.stats["resident_payload_bytes"], 0)
        self.assertEqual(self.cache.stats["bypasses"], 1)

    def test_changed_bytes_and_identity_fail_closed(self):
        with self.borrow(self.a):
            pass
        self.store.fail = True
        with self.assertRaisesRegex(ValueError, "Changed encoded"):
            with self.borrow(self.a):
                pass
        self.assertEqual(self.cache.stats["entries"], 0)
        self.store.source_identity = "b" * 64
        with self.assertRaisesRegex(ValueError, "identity changed|source, reference"):
            with self.borrow(self.a):
                pass
        self.assertEqual(self.store.loads, [self.a])

    def test_mutation_and_exception_retire_lease(self):
        with self.assertRaisesRegex(ValueError, "modified"):
            with self.borrow(self.a) as value:
                value.add_(1)
        self.assertEqual(self.cache.stats["entries"], 0)
        with self.assertRaisesRegex(RuntimeError, "cancel"):
            with self.borrow(self.b):
                raise RuntimeError("cancel")
        self.assertEqual(self.cache.stats["leased_entries"], 0)
        self.assertEqual(self.cache.stats["entries"], 1)

    def test_close_refuses_live_work_and_falls_back_after_release(self):
        with self.borrow(self.a):
            with self.assertRaisesRegex(RuntimeError, "live or unsettled"):
                self.cache.close()
            with self.assertRaisesRegex(RuntimeError, "unsettled"):
                with self.borrow(self.b):
                    pass
        self.cache.close()
        with self.borrow(self.b):
            self.assertEqual(self.cache.stats["entries"], 0)

    def test_failed_loader_not_cached_and_scope_restored(self):
        def fail():
            raise RuntimeError("load failure")
        self.assertIsNone(current_cache())
        with self.assertRaisesRegex(RuntimeError, "load failure"):
            with frozen_cache_scope(self.cache):
                self.assertIs(current_cache(), self.cache)
                with borrow_matrix(current_cache(), self.store, self.a, device="cpu",
                                   dtype=torch.float32, load=fail):
                    pass
        self.assertIsNone(current_cache())
        self.assertEqual(self.cache.stats["entries"], 0)

    def test_wrong_dtype_device_and_budget_fail_before_loading(self):
        for device, dtype in (("cpu", torch.float64), ("cuda:0", torch.float32)):
            with self.assertRaises(ValueError):
                with self.cache.borrow(self.store, self.a, device=device, dtype=dtype,
                                       load=lambda: self.store.load(self.a)):
                    pass
        self.budget = True
        with self.assertRaises(ValueError):
            with self.borrow(self.a):
                pass
        self.assertEqual(self.store.loads, [])

    def test_pending_completion_protects_entry_from_eviction(self):
        class Event:
            done = False
            def query(self):
                return self.done
        event = Event()
        with self.borrow(self.a):
            self.cache._entries[self.a].events.append(event)
        self.budget = 0
        with self.assertRaises(MemoryError):
            with self.borrow(self.b):
                pass
        event.done = True
        with self.borrow(self.b):
            pass
        self.assertEqual(self.cache.stats["resident_payload_bytes"], 0)

    def test_no_cache_scope_keeps_legacy_path(self):
        with borrow_matrix(None, self.store, self.a, device="cpu", dtype=torch.float32,
                           load=lambda: self.store.load(self.a)) as value:
            self.assertEqual(value.shape, (2, 2))
        self.assertEqual(self.cache.stats["entries"], 0)
        self.assertFalse(torch.cuda.is_initialized())

    def test_actual_pager_forward_backward_reuse_and_parity(self):
        import numpy as np
        from alora.paging import frozen_linear
        from alora.compute import compute_scope

        class NumericStore(Store):
            def read(self, ref):
                return self.load(ref).numpy().copy()

        store = NumericStore()
        legacy_store = NumericStore()
        cache = FrozenMatrixCache(store, device="cpu", dtype=torch.float32,
                                  allowance=lambda: 32)
        self.addCleanup(cache.close)
        ref = self.a
        x = torch.tensor([[2., 5.], [-3., 7.]], requires_grad=True)
        reference = x.detach().clone().requires_grad_()
        checks = []
        with compute_scope(lambda: checks.append(True), device="cpu"):
            with frozen_cache_scope(cache):
                actual = frozen_linear(x, store, ref)
            expected = frozen_linear(reference, legacy_store, ref)
            self.assertEqual(actual.grad_fn.saved_tensors, ())
            torch.testing.assert_close(actual, expected, rtol=0, atol=0)
            actual.square().sum().backward()
            expected.square().sum().backward()
        torch.testing.assert_close(x.grad, reference.grad, rtol=0, atol=0)
        self.assertEqual(store.loads, [ref])
        self.assertEqual(store.verifications, [ref])
        self.assertEqual(legacy_store.loads, [ref, ref])
        self.assertGreater(len(checks), 0)
        self.assertFalse(torch.cuda.is_initialized())
