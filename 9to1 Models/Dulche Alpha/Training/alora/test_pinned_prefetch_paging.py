from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

import numpy as np
import torch

from . import paging


class PagingTests(unittest.TestCase):
    def test_prefetched_materialization_does_not_decode_twice(self):
        store, ref = Mock(), Mock()
        pipeline = Mock(device=torch.device("cuda:0"))
        with patch.object(paging, "current_prefetch", return_value=pipeline), \
                patch.object(paging, "current_cache", return_value=None):
            result = paging._materialize(store, ref, device="cuda:0", dtype=torch.float32)
        self.assertIs(result, pipeline.take.return_value)
        store.read.assert_not_called()

    def test_next_row_staged_before_next_linear(self):
        store = Mock()
        store.read.return_value = np.ones((2, 3), dtype=np.float32)
        refs = (SimpleNamespace(shape=(2, 3)), SimpleNamespace(shape=(2, 3)))
        layer = SimpleNamespace(in_features=3, device=torch.device("cuda:0"),
                                dtype=torch.float32, store=store, _refs=refs)
        order = []
        pipeline = Mock(device=layer.device)
        def stage(s, r, prepare):
            order.append("stage")
            self.assertIs(r, refs[1])
            self.assertTrue(torch.equal(prepare(), torch.ones(2, 3)))
        pipeline.stage.side_effect = stage
        def linear(x, s, r):
            order.append("linear")
            return torch.ones(1, 2)
        with patch.object(paging, "current_prefetch", return_value=pipeline), \
                patch.object(paging, "current_cache", return_value=None), \
                patch.object(paging, "_input"), patch.object(paging, "frozen_linear", side_effect=linear):
            result = paging.PagedLinear.forward(layer, torch.ones(1, 3))
        self.assertEqual(order, ["linear", "stage", "linear"])
        self.assertTrue(torch.equal(result, torch.ones(1, 4)))
        store.read.assert_called_once_with(refs[1])

    def test_cache_path_does_not_reserve_extra_prefetch(self):
        pipeline = Mock(device=torch.device("cuda:0"))
        layer = SimpleNamespace(in_features=3, device=pipeline.device, dtype=torch.float32,
                                store=Mock(), _refs=(Mock(), Mock()))
        with patch.object(paging, "current_prefetch", return_value=pipeline), \
                patch.object(paging, "current_cache", return_value=Mock()), \
                patch.object(paging, "_input"), patch.object(paging, "frozen_linear", return_value=torch.ones(1, 2)):
            self.assertEqual(tuple(paging.PagedLinear.forward(layer, torch.ones(1, 3)).shape), (1, 4))
        pipeline.stage.assert_not_called()
