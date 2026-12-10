"""The loose runtime UI files must match the exact stamped Git source."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


PILOT = Path(__file__).with_name("operation-live-pilot.sh")
ASSETS = ("Home.cui", "ModelPicker.cui", "Onboarding.cui")


class PreviewAssetProvenanceTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        base = Path(scratch.name)
        self.repo = base / "source"
        self.stage = base / "stage"
        self.profile = base / "profile"
        self.script = self.repo / "eng/development/operation-live-pilot.sh"
        self.script.parent.mkdir(parents=True)
        shutil.copyfile(PILOT, self.script)
        self.source_ui = self.repo / "9to1 Workspace/Home/UI"
        self.source_ui.mkdir(parents=True)
        (self.stage / "UI").mkdir(parents=True)
        for name in ASSETS:
            payload = f"<Cui id='{name}'/>\n"
            (self.source_ui / name).write_text(payload)
            (self.stage / "UI" / name).write_text(payload)
        self.git("init", "-q")
        self.git("add", ".")
        self.git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                 "-c", "commit.gpgsign=false", "commit", "-qm", "fixture baseline")
        self.revision = self.git("rev-parse", "HEAD").stdout.strip()

    def git(self, *args):
        return subprocess.run(["git", "-C", str(self.repo), *args],
                              text=True, capture_output=True, check=True)

    def run_pilot(self, *args):
        return subprocess.run(["bash", str(self.script), *map(str, args)],
                              env={**os.environ, "XDG_STATE_HOME": str(self.profile),
                                   "DISPLAY": ":999"}, capture_output=True, text=True)

    def verify(self):
        return self.run_pilot("verify-assets", self.stage, self.revision)

    def test_uses_exact_git_object_not_worktree_and_does_not_create_profile(self):
        (self.source_ui / "ModelPicker.cui").write_text("uncommitted change")
        result = self.verify()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("Verified three loose Home CUI assets", result.stdout)
        self.assertFalse(self.profile.exists())

    def test_changed_or_missing_picker_prevents_verified_acceptance(self):
        picker = self.stage / "UI/ModelPicker.cui"
        picker.write_text("the older design")
        self.assertIn("UI/ModelPicker.cui does not match", self.verify().stderr)
        picker.unlink()
        result = self.verify()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("UI/ModelPicker.cui does not match", result.stderr)

    def test_symlink_and_mismatching_stamp_are_rejected(self):
        original = self.source_ui / "ModelPicker.cui"
        picker = self.stage / "UI/ModelPicker.cui"
        picker.unlink()
        picker.symlink_to(original)
        self.assertIn("UI/ModelPicker.cui does not match", self.verify().stderr)
        (self.stage / "preview-source-commit.txt").write_text("f" * 40 + "\n")
        self.assertIn("stamp does not match", self.verify().stderr)

    def test_stamped_launch_rejects_before_starting_the_application(self):
        app = self.stage / "Haven"
        app.write_text("#!/bin/sh\nexit 88\n")
        app.chmod(0o755)
        (self.stage / "Haven.deps.json").write_text("{}")
        (self.stage / "preview-source-commit.txt").write_text(self.revision + "\n")
        (self.stage / "UI/Onboarding.cui").write_text("wrong bytes")
        result = self.run_pilot("launch", self.stage)
        self.assertEqual(result.returncode, 2)
        self.assertIn("UI/Onboarding.cui does not match", result.stderr)


if __name__ == "__main__":
    unittest.main()
