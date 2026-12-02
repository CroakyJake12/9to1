"""Cross-branch hold admission checks; no physical device or daemon access."""
from unittest.mock import patch
import unittest
import test_held_native_observation as held


class LeadHoldStatusTests(unittest.TestCase):
    setUp = held.HeldObservationTests.setUp

    def test_old_owner_cannot_grant(self):
        self.window.current.return_value = {"owner": "cycle:2", "phase": "held"}
        result = self.window.status("cycle:1")
        self.assertIs(result["release_valid"], False)
        self.assertIs(result["direct_inference_waiting"], True)
        self.handoff.parked.assert_not_called()

    def test_empty_native_cannot_grant(self):
        self.doc["models"] = []
        result = self.window.status()
        self.assertIs(result["release_valid"], False)
        self.assertIs(result["direct_inference_waiting"], True)

    def test_unsealed_receipt_cannot_grant(self):
        self.doc["models"][0]["release"] = {"release_verified": 1}
        result = self.window.status()
        self.assertIs(result["release_valid"], False)
        self.assertIs(result["direct_inference_waiting"], True)
        self.handoff.parked.assert_not_called()

    def test_unreadable_marker_is_demand(self):
        with patch("pathlib.Path.lstat", side_effect=PermissionError("fixture")):
            result = self.window.status()
        self.assertIs(result["broker_inference_waiting"], True)
