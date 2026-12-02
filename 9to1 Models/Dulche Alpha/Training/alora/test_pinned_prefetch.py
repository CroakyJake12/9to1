from contextlib import nullcontext
from dataclasses import dataclass
import unittest
from unittest.mock import Mock, patch

import torch

from . import pinned_prefetch as p


@dataclass(frozen=True)
class Ref:
    source_identity: str = "a" * 64
    shape: tuple = (2, 3)
    row: int = 0


class Tests(unittest.TestCase):
    def setUp(self):
        self.store = Mock(source_identity="a" * 64)
        self.allowance = Mock(return_value=(24, 24))
        self.pipeline = p.PinnedWeightPrefetch(self.store, device="cuda:0",
                                               dtype=torch.float32, allowance=self.allowance)
        self.ref = Ref()
        self.prepare = Mock(return_value=torch.ones(2, 3))
        self.host, self.destination = Mock(), Mock()
        self.host.to.return_value = self.destination
        self.event, self.stream = Mock(), Mock()
        self.event.query.return_value = True
        self.consumer = Mock()
        patches = [patch.object(p, "check_compute"),
                   patch.object(torch.Tensor, "pin_memory", return_value=self.host),
                   patch.object(torch.cuda, "Stream", return_value=self.stream),
                   patch.object(torch.cuda, "stream", return_value=nullcontext()),
                   patch.object(torch.cuda, "Event", return_value=self.event),
                   patch.object(torch.cuda, "current_stream", return_value=self.consumer)]
        self.mocks = [x.start() for x in patches]
        for x in patches:
            self.addCleanup(x.stop)

    def test_stage_take(self):
        self.assertTrue(self.pipeline.stage(self.store, self.ref, self.prepare))
        self.host.to.assert_called_once_with(device=torch.device("cuda:0"), non_blocking=True)
        self.event.record.assert_called_once_with(self.stream)
        self.assertIs(self.pipeline.take(self.store, self.ref), self.destination)
        self.store.verify_matrix.assert_called_once_with(self.ref)
        self.consumer.wait_event.assert_called_once_with(self.event)
        self.destination.record_stream.assert_called_once_with(self.consumer)
        self.assertEqual((self.pipeline.staged, self.pipeline.hits), (1, 1))
        self.assertIsNone(self.pipeline._slot)

    def test_budget_bypass(self):
        self.allowance.return_value = (23, 24)
        self.assertFalse(self.pipeline.stage(self.store, self.ref, self.prepare))
        self.prepare.assert_not_called()
        self.mocks[0].assert_not_called()

    def test_budget_revoked_before_submit(self):
        self.allowance.side_effect = [(24, 24), (24, 24), (0, 24)]
        self.assertFalse(self.pipeline.stage(self.store, self.ref, self.prepare))
        self.host.to.assert_not_called()
        self.assertIsNone(self.pipeline._slot)

    def test_budget_revoked_before_consume(self):
        self.pipeline.stage(self.store, self.ref, self.prepare)
        self.allowance.return_value = (0, 24)
        self.assertIsNone(self.pipeline.take(self.store, self.ref))
        self.event.synchronize.assert_called_once()
        self.consumer.wait_event.assert_not_called()

    def test_mutation_rejected_and_drained(self):
        self.pipeline.stage(self.store, self.ref, self.prepare)
        self.store.verify_matrix.side_effect = ValueError("changed")
        with self.assertRaisesRegex(ValueError, "changed"):
            self.pipeline.take(self.store, self.ref)
        self.event.synchronize.assert_called_once()
        self.assertIsNone(self.pipeline._slot)

    def test_stop_before_copy(self):
        self.mocks[0].side_effect = [None, None, RuntimeError("Stop")]
        with self.assertRaisesRegex(RuntimeError, "Stop"):
            self.pipeline.stage(self.store, self.ref, self.prepare)
        self.host.to.assert_not_called()
        self.assertIsNone(self.pipeline._slot)

    def test_event_record_failure_drains_stream(self):
        self.event.record.side_effect = RuntimeError("record failed")
        with self.assertRaisesRegex(RuntimeError, "record failed"):
            self.pipeline.stage(self.store, self.ref, self.prepare)
        self.stream.synchronize.assert_called_once()
        self.assertIsNone(self.pipeline._slot)

    def test_failed_drain_retains_host(self):
        self.pipeline.stage(self.store, self.ref, self.prepare)
        self.event.synchronize.side_effect = RuntimeError("uncertain")
        with self.assertRaisesRegex(RuntimeError, "uncertain"):
            self.pipeline.close()
        self.assertIs(self.pipeline._slot.host, self.host)
        with self.assertRaisesRegex(RuntimeError, "closed"):
            self.pipeline.stage(self.store, self.ref, self.prepare)

    def test_uncertain_submit_failure_disables_pipeline(self):
        self.event.record.side_effect = RuntimeError("record failed")
        self.stream.synchronize.side_effect = RuntimeError("uncertain")
        with self.assertRaisesRegex(RuntimeError, "uncertain"):
            self.pipeline.stage(self.store, self.ref, self.prepare)
        self.assertIs(self.pipeline._slot.host, self.host)
        with self.assertRaisesRegex(RuntimeError, "closed"):
            self.pipeline.stage(self.store, self.ref, self.prepare)

    def test_mismatched_ref_drains(self):
        self.pipeline.stage(self.store, self.ref, self.prepare)
        self.assertIsNone(self.pipeline.take(self.store, Ref(row=1)))
        self.event.synchronize.assert_called_once()
        self.consumer.wait_event.assert_not_called()

    def test_scope_cancellation(self):
        with self.assertRaisesRegex(RuntimeError, "cancel"):
            with p.pinned_prefetch_scope(self.pipeline):
                self.assertIs(p.current_prefetch(), self.pipeline)
                self.pipeline.stage(self.store, self.ref, self.prepare)
                raise RuntimeError("cancel")
        self.assertIsNone(p.current_prefetch())
        self.event.synchronize.assert_called_once()
        self.assertIsNone(self.pipeline._slot)
