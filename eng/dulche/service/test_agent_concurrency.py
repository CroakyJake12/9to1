import unittest

from agent_concurrency import plan_agent_concurrency, policy_from_settings, validate_profile_settings

GIB = 1024 * 1024 * 1024


def device(device_id, available_gib, weights_gib=1):
    return {"device_id": device_id, "available_bytes": available_gib * GIB,
            "resident_weight_bytes": weights_gib * GIB, "headroom_bytes": 0}


def policy(mode="dynamic", maximum=8, floor=8192, minimum=None, context=None, requests=None):
    return {"mode": mode, "maximum_workers": maximum,
            "minimum_context_tokens_per_worker": floor, "minimum_workers": minimum,
            "context_tokens_per_worker": context, "requests_per_endpoint": requests}


class AgentConcurrencyTests(unittest.TestCase):
    def test_dynamic_admits_within_measured_budget_and_caps(self):
        plan = plan_agent_concurrency(policy(maximum=4, floor=4096, minimum=2, requests=3),
                                      [device("gpu0", 32)], kv_bytes_per_token=4096)
        self.assertTrue(plan["admitted"])
        self.assertEqual(3, plan["confirmed_slots"])  # requests-per-endpoint cap binds
        self.assertEqual(4096, plan["guaranteed_context_tokens_per_worker"])
        self.assertEqual("requests-per-endpoint", plan["limiting_factor"])

    def test_impossible_floor_refuses_instead_of_shrinking(self):
        # Two 8GiB devices must not be summed: best single budget 8-1-0.5=6.5GiB admits 3
        # at 260_000*8192 ~= 2.13GB/slot, below the 4-worker minimum -> refuse, no shrink.
        hardware = [device("gpu0", 8), device("gpu1", 8)]
        plan = plan_agent_concurrency(policy(maximum=8, floor=8192, minimum=4), hardware,
                                      kv_bytes_per_token=260_000)
        self.assertFalse(plan["admitted"])
        self.assertEqual(0, plan["confirmed_slots"])
        self.assertEqual("minimum-workers", plan["limiting_factor"])

    def test_no_measured_kv_cost_refuses(self):
        plan = plan_agent_concurrency(policy(), [device("gpu0", 32)], kv_bytes_per_token=None)
        self.assertFalse(plan["admitted"])
        self.assertEqual("kv-cost", plan["limiting_factor"])

    def test_fixed_mode_requires_exact_count(self):
        plan = plan_agent_concurrency(policy(mode="fixed", maximum=6, floor=8192),
                                      [device("gpu0", 8)], kv_bytes_per_token=260_000)
        self.assertFalse(plan["admitted"])
        self.assertIn("Fixed mode requested exactly 6", plan["reason"])

    def test_pooled_devices_only_when_named(self):
        hardware = [device("gpu0", 8), device("gpu1", 8)]
        single = plan_agent_concurrency(policy(maximum=8, floor=8192, minimum=6), hardware,
                                        kv_bytes_per_token=260_000)
        self.assertFalse(single["admitted"])  # unpooled: best device alone admits < 6
        pooled = plan_agent_concurrency(policy(maximum=8, floor=8192, minimum=6), hardware,
                                        kv_bytes_per_token=260_000,
                                        pooled_device_ids=["gpu0", "gpu1"])
        self.assertTrue(pooled["admitted"])
        self.assertEqual(["gpu0", "gpu1"], pooled["admitted_device_ids"])

    def test_profile_settings_round_trip_and_validation(self):
        self.assertIsNone(policy_from_settings({"context": 32768}))
        built = policy_from_settings({
            "agent_concurrency_mode": "dynamic", "agent_maximum_workers": 4,
            "agent_minimum_context_tokens": 4096, "agent_minimum_workers": 2,
            "requests_per_endpoint": 3})
        self.assertEqual(4, built["maximum_workers"])
        error = validate_profile_settings({
            "agent_concurrency_mode": "dynamic", "agent_maximum_workers": 4,
            "agent_minimum_context_tokens": 4096, "agent_context_tokens": 1024})
        self.assertIsNotNone(error)
        self.assertIn("below the guaranteed", error)


if __name__ == "__main__":
    unittest.main()
