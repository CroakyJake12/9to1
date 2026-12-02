"""Pure CPU tests for production training profile evidence."""
import copy
import math
import unittest
from unittest.mock import patch

from alora.training_performance import STAGES, UpdateProfile, verified_checkpoint_performance


class TrainingPerformanceTests(unittest.TestCase):
    def profile(self, *, with_row=True):
        with patch("alora.training_performance.time.monotonic_ns",
                   side_effect=[0] + [100_000_000 * i for i in range(1, 8)]):
            profiler = UpdateProfile()
            if with_row:
                profiler.count_row({"input_ids": [0, 1, 2, 3, 0],
                                    "attention_mask": [1, 1, 1, 1, 0],
                                    "labels": [0, -100, 2, 3, -100]})
                profiler.mark("row_validation")
            for stage in STAGES[1:]:
                profiler.mark(stage)
            return profiler.record()

    def test_padded_and_unshifted_labels_not_counted_as_targets(self):
        p = self.profile()
        self.assertEqual((p["input_positions"], p["nonpadding_input_tokens"],
                          p["supervised_target_tokens"]), (5, 4, 2))
        self.assertAlmostEqual(p["wall_seconds"], 0.7)
        result = verified_checkpoint_performance(p, 0.3)
        self.assertAlmostEqual(result["through_verified_checkpoint_seconds"], 1.0)
        self.assertAlmostEqual(result["input_tokens_per_second"], 4.0)
        self.assertAlmostEqual(result["supervised_targets_per_second"], 2.0)

    def test_software_only_never_claims_dataset_rate(self):
        result = verified_checkpoint_performance(self.profile(with_row=False), 0.1)
        self.assertIsNone(result["input_tokens_per_second"])
        self.assertIsNone(result["supervised_targets_per_second"])

    def test_zero_duration_never_fabricates_rate(self):
        p = self.profile()
        p["stage_seconds"] = dict.fromkeys(STAGES, 0)
        p["wall_seconds"] = 0
        result = verified_checkpoint_performance(p, 0)
        self.assertIsNone(result["input_tokens_per_second"])
        self.assertIsNone(result["supervised_targets_per_second"])

    def test_corrupt_or_incomplete_timings_and_counts_are_rejected(self):
        for mutate in (
            lambda p: p.update(schema=True),
            lambda p: p.update(clock="gpu_kernel"),
            lambda p: p["stage_seconds"].pop("snapshot"),
            lambda p: p["stage_seconds"].update(forward_loss=-1),
            lambda p: p["stage_seconds"].update(forward_loss=math.nan),
            lambda p: p["stage_seconds"].update(other=0),
            lambda p: p.update(wall_seconds=2),
            lambda p: p.update(supervised_target_tokens=True),
            lambda p: p.update(supervised_target_tokens=5),
            lambda p: p.update(nonpadding_input_tokens=6),
            lambda p: p.update(input_positions=None),
            lambda p: p.update(input_positions=None, nonpadding_input_tokens=None,
                               supervised_target_tokens=None),
        ):
            p = copy.deepcopy(self.profile())
            mutate(p)
            with self.subTest(mutation=mutate), self.assertRaises(ValueError):
                verified_checkpoint_performance(p, 0.2)
        for value in (None, True, -0.1, math.nan, math.inf):
            with self.subTest(seal=value), self.assertRaises(ValueError):
                verified_checkpoint_performance(self.profile(), value)

    def test_unbounded_rate_is_not_published(self):
        p = self.profile()
        p["stage_seconds"] = dict.fromkeys(STAGES, 0)
        p["stage_seconds"]["snapshot"] = 5e-324
        p["wall_seconds"] = 5e-324
        with self.assertRaises(ValueError):
            verified_checkpoint_performance(p, 0)

    def test_duplicate_or_unknown_phase_is_rejected(self):
        profiler = UpdateProfile()
        profiler.mark("admission_prepare")
        for phase in ("admission_prepare", "unknown"):
            with self.subTest(phase=phase), self.assertRaises(ValueError):
                profiler.mark(phase)


if __name__ == "__main__":
    unittest.main()
