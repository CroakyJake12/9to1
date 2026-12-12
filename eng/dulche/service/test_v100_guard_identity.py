"""Regression for the live -B guard command and rejection of unrelated commands."""

import unittest
from pathlib import Path

import v100_recover as recovery
from v100_recover import (
    guard_command_matches,
    guard_config_path,
    v100_only_detached_status_ok,
    v100_only_guard_policy_ok,
)


class GuardCommandIdentityTests(unittest.TestCase):
    def test_real_launcher_variants_match_the_same_guard_and_config(self):
        path = Path('/private/v100-guard.json')
        tail = [b'-m', b'serve.thermal_guard', b'--config', bytes(path)]
        for flags in ([], [b'-B']):
            with self.subTest(flags=flags):
                self.assertTrue(guard_command_matches([b'/usr/bin/python3', *flags, *tail], path))

    def test_wrong_guard_config_or_extra_arguments_are_rejected(self):
        path = Path('/private/v100-guard.json')
        tail = [b'-m', b'serve.thermal_guard', b'--config', bytes(path)]
        cases = [
            [b'-c', b'print("serve.thermal_guard")', *tail],
            [b'-m', b'other.thermal_guard', b'--config', bytes(path)],
            [b'-m', b'serve.thermal_guard', b'--config', b'/other/config.json'],
            [*tail, b'--config', b'/other/config.json'],
            [b'-B', b'-B', *tail],
            [b'-I', *tail],
            [],
        ]
        for args in cases:
            with self.subTest(args=args):
                self.assertFalse(guard_command_matches([b'/usr/bin/python3', *args], path))

    def test_guard_config_path_extracts_only_the_verified_launcher_shape(self):
        path = Path('/private/v100-only-guard-20261130.json')
        tail = [b'-m', b'serve.thermal_guard', b'--config', bytes(path)]
        for flags in ([], [b'-B']):
            with self.subTest(flags=flags):
                self.assertEqual(
                    guard_config_path([b'/usr/bin/python3', *flags, *tail]), path
                )
        for args in ([b'-I', *tail], [*tail, b'extra'], [b'-m', b'other'], []):
            with self.subTest(args=args):
                self.assertIsNone(guard_config_path([b'/usr/bin/python3', *args]))

    def test_detached_authority_accepts_only_unbound_or_vfio_states(self):
        from unittest.mock import patch

        for driver, expected in ((None, True), ('vfio-pci', True), ('nvidia', False)):
            with self.subTest(driver=driver):
                with patch.object(
                    recovery, 'authority', return_value={'ok': True, 'driver': driver}
                ):
                    self.assertEqual(recovery.detached_authority_ok(), expected)
        with patch.object(
            recovery, 'authority', return_value={'ok': False, 'driver': None}
        ):
            self.assertFalse(recovery.detached_authority_ok())

    def test_v100_only_policy_requires_one_approved_rule(self):
        rule = {
            'id': 'v100', 'stop_c': 68, 'warn_c': 60, 'power_limit_w': 165,
            'allow_simulated': False, 'standby_file': str(recovery.STANDBY),
        }
        cfg = {'devices': [rule], 'status_file': str(recovery.GUARD)}
        self.assertTrue(v100_only_guard_policy_ok(cfg))
        for mutated in (
            {**cfg, 'devices': [{**rule, 'power_limit_w': 210}]},
            {**cfg, 'devices': [{**rule, 'allow_simulated': True}]},
            {**cfg, 'devices': [{**rule, 'stop_c': 80}]},
            {**cfg, 'devices': [rule, {**rule, 'id': 'rtx5080'}]},
            {**cfg, 'status_file': '/elsewhere/status.json'},
        ):
            with self.subTest(cfg=mutated):
                self.assertFalse(v100_only_guard_policy_ok(mutated))

    def test_v100_only_detached_status_requires_fresh_halted_no_telemetry(self):
        now = 1000.0
        status = {
            'ts': now, 'halted': True,
            'devices': {'v100': {
                'stopped': True, 'telemetry_ok': False, 'reading_full': None,
                'last_telemetry_ts': 900.0,
            }},
        }
        self.assertTrue(v100_only_detached_status_ok(status, now))
        for mutated in (
            {**status, 'ts': now - 30},
            {**status, 'halted': False},
            {**status, 'devices': {'v100': {**status['devices']['v100'], 'telemetry_ok': True}}},
            {**status, 'devices': {'v100': {**status['devices']['v100'], 'reading_full': {'temp': 30}}}},
        ):
            with self.subTest(status=mutated):
                self.assertFalse(v100_only_detached_status_ok(mutated, now))


if __name__ == '__main__':
    unittest.main()
