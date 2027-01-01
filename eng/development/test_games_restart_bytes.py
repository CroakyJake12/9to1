import copy
from datetime import datetime, timedelta, timezone
import json
import os
from pathlib import Path
import tempfile
import subprocess
import sys
import unittest
from unittest.mock import patch

import games_restart_bytes as subject


class RestartEvidenceTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.project = self.root / "fixture"
        self.project.mkdir()
        (self.project / "project.9to1game").write_text("config_version=5\n")
        (self.project / "scene.scene").write_text('[gd_scene format=3]\n[node name="Root" type="Node2D"]\n')
        self.t = datetime.now(timezone.utc) - timedelta(minutes=1)
        self.old = self.launch("first", 100, 1000, self.t)
        self.new = self.launch("second", 101, 2000, self.t + timedelta(seconds=30))
        self.old_path = self.root / "old.json"
        self.new_path = self.root / "new.json"
        self.old_path.write_text(json.dumps(self.old))
        self.new_path.write_text(json.dumps(self.new))
        self.old_pin = subject.observe(self.old_path, metadata=True)[1]
        self.new_pin = subject.observe(self.new_path, metadata=True)[1]
        self.exit = {"run_id": "first", "process": self.old["process"], "exit_code": 0,
                     "ended_at": (self.t + timedelta(seconds=20)).isoformat()}
        self.paths = ["scene.scene", "scripts/new.cs"]

    def launch(self, run, pid, ticks, when):
        return {"run_id": run, "process": {"pid": pid, "pgid": pid, "session": pid, "start_ticks": ticks, "state": "S"},
                "data_directory": str(self.root / "profile"), "source_revision": "a" * 40,
                "runtime_directory": str(self.root / "runtime"), "executable": str(self.root / "runtime/Haven"),
                "manifest_sha256": "b" * 64, "runtime_hashes": {"Haven": "c" * 64, "Haven.dll": "d" * 64},
                "started_at": when.isoformat()}

    def sample(self, path, seconds):
        record = subject.capture(self.project, path, self.paths)
        # These are synthetic launcher/time receipts; actual project bytes are read.
        record["at"] = (self.t + timedelta(seconds=seconds)).isoformat()
        return record

    def triplet(self):
        before = self.sample(self.old_path, 5)
        (self.project / "scene.scene").write_text('[gd_scene format=3]\n[node name="Edited" type="Node2D"]\n')
        (self.project / "scripts").mkdir()
        (self.project / "scripts/new.cs").write_text('extends Node2D\n')
        saved = self.sample(self.old_path, 10)
        reopened = self.sample(self.new_path, 40)
        return before, saved, reopened

    def compare(self, samples):
        return subject.compare(*samples, self.old, self.old_pin, self.exit, self.new, self.new_pin)

    def test_changed_scene_and_created_script_bytes_retained(self):
        samples = self.triplet()
        self.assertIsNone(samples[0]["files"]["scripts/new.cs"])
        result = self.compare(samples)
        self.assertEqual(result["status"], "PROJECT_BYTES_RETAINED")
        self.assertEqual(result["changed_files"], self.paths)
        self.assertIs(result["full_application_restart_verified"], False)

    def test_reopened_content_differs(self):
        before, saved, _ = self.triplet()
        (self.project / "scene.scene").write_text("different")
        with self.assertRaisesRegex(ValueError, "bytes differ"):
            self.compare((before, saved, self.sample(self.new_path, 40)))

    def test_no_edit_refused(self):
        with self.assertRaisesRegex(ValueError, "No authored"):
            self.compare((self.sample(self.old_path, 5), self.sample(self.old_path, 10), self.sample(self.new_path, 40)))

    def test_foreign_or_failed_exit_refused(self):
        samples = self.triplet()
        original = copy.deepcopy(self.exit)
        for field, value in (("run_id", "foreign"), ("exit_code", False), ("exit_code", 1), ("process", self.new["process"])):
            with self.subTest(field=field, value=value):
                self.exit = {**original, field: value}
                with self.assertRaisesRegex(ValueError, "clean original exit"):
                    self.compare(samples)

    def test_same_run_or_profile_or_runtime_change_refused(self):
        samples = self.triplet()
        original = copy.deepcopy(self.new)
        for field, value in (("run_id", "first"), ("data_directory", "/other"), ("manifest_sha256", "e" * 64), ("profile_reset", {"path": "reset"})):
            with self.subTest(field=field):
                self.new = {**original, field: value}
                with self.assertRaises(ValueError):
                    self.compare(samples)

    def test_bad_snapshot_pins_and_time_refused(self):
        samples = self.triplet()
        for field, value in (("launch_sha256", "f" * 64), ("root_identity", [0, 0]), ("at", self.t.isoformat()), ("files", {"project.9to1game": samples[1]["files"]["project.9to1game"]})):
            with self.subTest(field=field):
                bad = {**samples[2], field: value}
                with self.assertRaises(ValueError):
                    self.compare((*samples[:2], bad))

    def test_links_traversal_and_fifo_refused(self):
        (self.project / "link.cs").symlink_to(self.old_path)
        (self.project / "linked").symlink_to(self.root, target_is_directory=True)
        os.mkfifo(self.project / "pipe")
        for path in ("../old.json", "linked/old.json", "link.cs", ".9to1/cache", "pipe"):
            with self.subTest(path=path):
                with self.assertRaises((OSError, ValueError)):
                    subject.capture(self.project, self.old_path, [path])

    def test_disappearing_file_not_reported_as_absent(self):
        with patch.object(subject.os, "stat", side_effect=FileNotFoundError("replaced during read")):
            with self.assertRaises(FileNotFoundError):
                subject.observe(self.project / "scene.scene", allow_missing=True)

    def test_cli_compare_pins_all_inputs_and_reports_blocked(self):
        samples = self.triplet()
        inputs = dict(zip(("before", "saved", "reopened"), samples))
        inputs["old-exit"] = self.exit
        arguments = [sys.executable, str(Path(subject.__file__)), "compare",
                     "--old-launch", str(self.old_path), "--new-launch", str(self.new_path)]
        for name, record in inputs.items():
            path = self.root / (name + ".json")
            path.write_text(json.dumps(record))
            arguments.extend(("--" + name, str(path)))
        result = subprocess.run(arguments, capture_output=True, text=True, check=True)
        receipt = json.loads(result.stdout)
        self.assertEqual(receipt["status"], "PROJECT_BYTES_RETAINED")
        self.assertEqual(len(receipt["input_sha256"]), 6)
        self.assertEqual(receipt["input_sha256"]["old_launch"], self.old_pin)
        (self.root / "old-exit.json").write_text('{}')
        result = subprocess.run(arguments, capture_output=True, text=True)
        self.assertEqual(result.returncode, 2)
        self.assertEqual(json.loads(result.stdout)["status"], "BLOCKED")

    def test_metadata_capacity_does_not_cap_project_files(self):
        path = self.project / "texture.bin"
        path.write_bytes(b"x" * (4 * 1024 * 1024 + 1))
        self.assertEqual(subject.observe(path)["bytes"], path.stat().st_size)
        with self.assertRaisesRegex(ValueError, "Metadata exceeds"):
            subject.observe(path, metadata=True)


if __name__ == "__main__":
    unittest.main()
