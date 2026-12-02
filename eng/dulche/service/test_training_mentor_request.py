"""Exact fresh-request admission over real SQLite/Cycle, with CPU inference fixtures."""
import copy
import json
import unittest
from unittest.mock import patch

import training_mentor_review as review
import training_jobs as jobs
import test_training_mentor_review as fixtures
from test_task_schedules import SimulatedCrash


class ConciseMentorTests(unittest.TestCase):
    route = fixtures.MentorReviewTests.route
    read = fixtures.MentorReviewTests.read
    build_gate = fixtures.MentorReviewTests.build_gate
    publish = fixtures.MentorReviewTests.publish
    dispatch = fixtures.MentorReviewTests.dispatch
    output = fixtures.MentorReviewTests.output
    complete = fixtures.MentorReviewTests.complete

    def setUp(self):
        fixtures.MentorReviewTests.setUp(self)
        self.observed = {"id": "mentor", "state": "loaded", "gpu": "CPU",
                         "engine": "Lightning / llama.cpp", "training_handoff": {
                             "backend": "llama-cpu-native-sleep-v1", "supported": True,
                             "profile_sha256": "a" * 64}}
        self.scheduler.engines.status = lambda _: copy.deepcopy(self.observed)

    def request(self):
        return jobs.json_file(self.publish()["request"]["path"])

    def test_fresh_supported_request_is_concise_json_with_same_semantics(self):
        before = self.read()["plan"]
        run = self.dispatch()
        payload = self.state.status(run, full=True)["request"]["steps"][0]["payload"]
        self.assertEqual(384, payload["max_tokens"])
        self.assertEqual("none", payload["reasoning_effort"])
        self.assertEqual({"enable_thinking": False}, payload["chat_template_kwargs"])
        schema = payload["response_format"]["json_schema"]["schema"]
        self.assertEqual({"decision", "rationale", "observations", "recommendations"}, set(schema["required"]))
        self.assertFalse(schema["additionalProperties"])
        self.assertEqual(["continue", "finish", "pause"], schema["properties"]["decision"]["enum"])
        self.assertEqual(before, self.read()["plan"])
        self.assertEqual("a" * 64, self.service.get("fixture")["request_format"]["profile_sha256"])
        self.complete(run, self.output("pause"))
        self.service.tick()
        self.assertEqual("paused", self.owner.tick()["phase"])
        self.assertEqual(0, len(self.trainer.starts))

    def test_lower_declared_token_cap_is_preserved(self):
        req = self.request()
        req["policy"]["max_output_tokens"] = 256
        intent = self.service._intent(req, request_format=self.service._request_format(req))
        self.assertEqual(256, intent["steps"][0]["payload"]["max_tokens"])

    def test_review_stage_also_allows_rollback(self):
        req = self.request()
        req["stage"] = "review"
        intent = self.service._intent(req, request_format=self.service._request_format(req))
        choices = intent["steps"][0]["payload"]["response_format"]["json_schema"]["schema"]["properties"]["decision"]["enum"]
        self.assertEqual({"continue", "finish", "pause", "rollback"}, set(choices))

    def test_unadmitted_or_unrelated_backends_keep_legacy_payload(self):
        req = self.request()
        original = copy.deepcopy(self.observed)
        variants = [{"engine": "Thunder / Strata"}, {"gpu": "RTX"}, {"id": "other"},
                    {"training_handoff": {}}, {"training_handoff": {**original["training_handoff"], "supported": 1}},
                    {"training_handoff": {**original["training_handoff"], "backend": "other"}},
                    {"training_handoff": {**original["training_handoff"], "profile_sha256": "invalid"}}]
        for changes in variants:
            with self.subTest(changes=changes):
                self.observed = {**original, **changes}
                fmt = self.service._request_format(req)
                self.assertEqual("legacy", fmt["mode"])
                payload = self.service._intent(req, request_format=fmt)["steps"][0]["payload"]
                self.assertEqual(req["policy"]["max_output_tokens"], payload["max_tokens"])
                self.assertNotIn("response_format", payload)
                self.assertNotIn("reasoning_effort", payload)
                self.assertNotIn("chat_template_kwargs", payload)

    def test_capability_observation_failure_is_visible_and_does_not_claim_json(self):
        self.publish()
        calls = []
        def observed(_):
            calls.append(1)
            if len(calls) == 1:
                raise OSError("fixture observation unavailable")
            return self.observed
        self.scheduler.engines.status = observed
        self.service.tick()
        row = self.service.get("fixture")
        self.assertEqual("legacy", row["request_format"]["mode"])
        self.assertIn("OSError", row["request_format"]["reason"])
        self.assertNotIn("response_format", self.state.status(row["run"], full=True)["request"]["steps"][0]["payload"])

    def test_saved_legacy_intent_is_not_rewritten_after_restart(self):
        self.observed["training_handoff"]["supported"] = False
        self.publish()
        self.scheduler.crash = "before"
        with self.assertRaises(SimulatedCrash):
            self.service.tick()
        identity = self.read()["mentor_review"]["request_id"]
        record = self.service._read(identity)
        original = copy.deepcopy(record["intent"])
        record.pop("request_format")  # exact legacy record shape, before this additive field existed
        self.service._save(record)
        self.observed["training_handoff"]["supported"] = True
        self.service = review.TrainingMentorReview(self.api, self.scheduler)
        self.api.mentor_review = self.service
        self.service.tick()
        row = self.service.get("fixture")
        self.assertNotIn("request_format", row)
        self.assertEqual(original, self.state.status(row["run"], full=True)["request"])
        self.assertEqual(1, self.state.db.execute("SELECT COUNT(*) FROM runs").fetchone()[0])

    def test_concise_intent_survives_lost_ack_without_duplicate(self):
        self.publish()
        self.scheduler.crash = "after"
        with self.assertRaises(SimulatedCrash):
            self.service.tick()
        identity = self.read()["mentor_review"]["request_id"]
        before = self.service._read(identity)
        self.service = review.TrainingMentorReview(self.api, self.scheduler)
        self.api.mentor_review = self.service
        self.service.tick()
        row = self.service.get("fixture")
        self.assertEqual(before["intent"], self.state.status(row["run"], full=True)["request"])
        self.assertEqual(before["request_format"], row["request_format"])
        self.assertEqual(1, self.scheduler.calls)

    def test_profile_change_before_known_enqueue_refuses_without_downgrade(self):
        self.publish()
        self.scheduler.crash = "before"
        with self.assertRaises(SimulatedCrash):
            self.service.tick()
        identity = self.read()["mentor_review"]["request_id"]
        saved = self.service._read(identity)["intent"]
        self.observed["training_handoff"]["profile_sha256"] = "b" * 64
        self.service.tick()
        self.assertEqual("cancelled", self.service.get("fixture")["state"])
        self.assertEqual(saved, self.service._read(identity)["intent"])
        self.assertEqual(0, self.state.db.execute("SELECT COUNT(*) FROM runs").fetchone()[0])

    def test_stop_during_capability_recheck_prevents_admission(self):
        self.publish()
        original = self.service._request_format
        calls = []
        def stopped(req):
            result = original(req)
            calls.append(1)
            if len(calls) == 2:
                self.state.set("stop_all", True)
                self.state.set("stop_generation", 1)
                self.state.set("stop_all", False)
            return result
        with patch.object(self.service, "_request_format", side_effect=stopped):
            self.service.tick()
        self.assertEqual(0, self.scheduler.calls)
        self.assertEqual("cancelled", self.service.get("fixture")["state"])

    def test_explicit_resume_creates_new_review_for_unchanged_measurement(self):
        first = self.dispatch()
        old = self.service.get("fixture")
        request = jobs.json_file(old["request"]["path"])
        saved_request = jobs.digest(old["request"]["path"])
        old_intent = copy.deepcopy(self.service._read(old["id"])["intent"])
        plan = copy.deepcopy(self.read()["plan"])
        self.now = request["cutoff"] + 1
        self.service.tick()
        self.assertEqual("paused", self.owner.tick()["phase"])
        self.owner.control("resume")
        self.owner.tick()
        self.publish()
        self.service.tick()
        new = self.service.get("fixture")
        new_request = jobs.json_file(new["request"]["path"])
        self.assertNotEqual(old["id"], new["id"])
        self.assertNotEqual(first, new["run"])
        self.assertEqual(request["sources"], new_request["sources"])
        self.assertEqual(request["gate_id"], new_request["gate_id"])
        self.assertEqual(request["policy"], new_request["policy"])
        self.assertEqual(plan, self.read()["plan"])
        self.assertEqual(saved_request, jobs.digest(old["request"]["path"]))
        self.assertEqual(old_intent, self.service._read(old["id"])["intent"])
        self.assertEqual("cancelled", self.service._read(old["id"])["state"])
        self.assertEqual("stopped", self.state.status(first)["state"])
        self.assertEqual(0, len(self.trainer.starts))

    def test_partial_json_is_not_truncated_or_accepted_as_review(self):
        run = self.dispatch()
        self.complete(run, self.output("pause"), finish="length")
        self.service.tick()
        self.assertNotEqual("completed", self.service.get("fixture")["state"])
        self.assertEqual("baseline", self.read()["phase"])
        self.assertEqual(0, len(self.trainer.starts))


if __name__ == "__main__":
    unittest.main()
