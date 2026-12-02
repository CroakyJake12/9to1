"""Actual temporary Git histories test the read-only sprint report, not production acceptance."""

from __future__ import annotations

import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


SCRIPT = Path(__file__).with_name("sprint_integration_preflight.py")
SPEC = importlib.util.spec_from_file_location("inspect_sprint_integration", SCRIPT)
MODULE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MODULE)


from sprint_integration_preflight import inspect, PRIVATE_URLS


class SprintPreflightTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.git("init", "-q", "-b", "sprint/integration")
        self.git("config", "user.email", "test@example.invalid")
        self.git("config", "user.name", "Test")
        self.git("remote", "add", "overnight-recovery", sorted(PRIVATE_URLS)[0])
        self.commit("shared", "base")
        self.base = self.git("rev-parse", "HEAD").strip()
        self.pin("integration", self.base)

    def git(self, *args):
        return subprocess.check_output(["git", "-C", str(self.root), *args],
                                       stderr=subprocess.PIPE, text=True)

    def commit(self, name, content):
        (self.root / name).write_text(content + "\n")
        self.git("add", name)
        self.git("commit", "-qm", content)

    def pin(self, name, ref):
        self.git("update-ref", f"refs/remotes/overnight-recovery/sprint/{name}", ref)

    def test_missing_and_contained(self):
        self.pin("games", self.base)
        report = inspect(self.root)
        self.assertEqual(report["workers"]["games"]["state"], "ALREADY_CONTAINED")
        self.assertEqual(report["workers"]["build"]["state"], "MISSING_FETCHED_REF")
        self.assertEqual(report["qualification"], "NOT_ASSESSED")

    def test_overlap_and_no_mutation(self):
        self.git("switch", "-qc", "worker")
        self.commit("shared", "worker edit")
        self.pin("games", "HEAD")
        self.git("switch", "-q", "sprint/integration")
        self.commit("shared", "integrator edit")
        self.pin("integration", "HEAD")
        before = self.git("show-ref")
        report = inspect(self.root)
        self.assertEqual(report["workers"]["games"]["overlapping_paths"], ["shared"])
        self.assertEqual(report["workers"]["games"]["state"], "REVIEW_REQUIRED")
        self.assertEqual(before, self.git("show-ref"))
        self.assertFalse(self.git("status", "--porcelain"))

    def test_unrelated_history(self):
        self.git("switch", "--orphan", "unrelated")
        self.commit("other", "unrelated")
        self.pin("haven", "HEAD")
        self.git("switch", "-q", "sprint/integration")
        self.assertEqual(inspect(self.root)["workers"]["haven"]["state"], "NO_COMMON_ANCESTRY")

    def test_dirty_and_unpublished_are_visible(self):
        self.commit("local", "local")
        (self.root / "untracked").write_text("unfinished")
        report = inspect(self.root)
        self.assertTrue(report["dirty"])
        self.assertFalse(report["publication_current_at_last_fetch"])

    def test_public_push_override_refused(self):
        self.git("remote", "set-url", "--push", "overnight-recovery",
                 "https://github.com/CroakyJake12/9to1.git")
        with self.assertRaisesRegex(ValueError, "Private remote"):
            inspect(self.root)

    def test_wrong_branch_refused(self):
        self.git("switch", "-qc", "sprint/games")
        with self.assertRaisesRegex(ValueError, "integration branch"):
            inspect(self.root)



@unittest.skipUnless(shutil.which("git"), "Git is required")
class SprintInspectionTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="9to1 sprint inspect ")
        self.addCleanup(self.temp.cleanup)
        self.repo = Path(self.temp.name) / "repo with spaces"
        self.repo.mkdir()
        self.env = os.environ.copy()
        for key in ("GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY",
                    "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_NAMESPACE", "GIT_COMMON_DIR"):
            self.env.pop(key, None)
        self.git("init", "--initial-branch=sprint/integration")
        self.git("remote", "add", "overnight-recovery", sorted(MODULE.PRIVATE_URLS)[0])
        self.git("config", "user.name", "Sprint Inspector Test")
        self.git("config", "user.email", "sprint-inspector@example.invalid")
        self.git("config", "core.filemode", "true")
        self.write("file with spaces.txt", "original\n")
        self.write("remove me.txt", "remove\n")
        self.write("runner.sh", "#!/bin/sh\nexit 0\n")
        self.base = self.commit("initial")

    def git(self, *args, input=None):
        result = subprocess.run(["git", *args], cwd=self.repo, env=self.env,
                                capture_output=True, input=input, timeout=15)
        self.assertEqual(result.returncode, 0, result.stderr.decode(errors="replace"))
        return result.stdout.decode().strip()

    def write(self, path, text):
        target = self.repo / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text, encoding="utf-8")

    def commit(self, message):
        self.git("add", "--all")
        self.git("commit", "-m", message)
        head = self.git("rev-parse", "HEAD")
        self.git("update-ref", "refs/remotes/overnight-recovery/sprint/integration", head)
        return head

    def report(self, base=None, head="HEAD", compare=(), owner=None, exit_code=0):
        command = [sys.executable, str(SCRIPT), "--root", str(self.repo),
                   "--base=" + (self.base if base is None else base), "--head=" + head]
        for value in compare:
            command.extend(["--compare", value])
        if owner:
            command.extend(["--declared-owner", owner])
        result = subprocess.run(command, env=self.env, capture_output=True, timeout=20)
        self.assertEqual(result.returncode, exit_code, result.stdout.decode(errors="replace") + result.stderr.decode(errors="replace"))
        if not result.stdout:
            return {"status": "error", "error": result.stderr.decode()}
        report = json.loads(result.stdout)
        return report.get("explicit_delta", report)

    def commit_tree(self, message, parents=()):
        tree = self.git("rev-parse", self.base + "^{tree}")
        args = ["commit-tree", tree]
        for parent in parents:
            args.extend(["-p", parent])
        return self.git(*args, input=(message + "\n").encode())

    def test_exact_objects_spaces_and_dirty_state_without_index_or_ref_changes(self):
        self.write("file with spaces.txt", "changed\n")
        head = self.commit("candidate")
        self.write("runner.sh", "#!/bin/sh\nexit 1\n")
        self.write("new staged file.txt", "staged\n")
        self.git("add", "new staged file.txt")
        self.write("untracked note.txt", "untracked\n")
        index = self.repo / ".git/index"
        before_index = hashlib.sha256(index.read_bytes()).hexdigest()
        before_refs = self.git("show-ref")
        report = self.report(exit_code=2)
        self.assertEqual(report["base"]["commit"], self.base)
        self.assertEqual(report["head"]["commit"], head)
        self.assertEqual(report["ancestry"]["relation"], "base_is_ancestor")
        self.assertEqual(len(report["changes"]), 1)
        changed = report["changes"][0]
        self.assertEqual(changed["path"], "file with spaces.txt")
        self.assertEqual(changed["before"]["object_id"], self.git("rev-parse", self.base + ":file with spaces.txt"))
        self.assertEqual(changed["after"]["object_id"], self.git("rev-parse", head + ":file with spaces.txt"))
        self.assertEqual(changed["before"]["mode"], "100644")
        self.assertTrue(report["worktree"]["tracked_dirty"])
        self.assertTrue(report["worktree"]["untracked_present"])
        self.assertEqual(report["worktree"]["tracked_entry_count"], 2)
        self.assertEqual(report["worktree"]["untracked_entry_count"], 1)
        self.assertEqual(hashlib.sha256(index.read_bytes()).hexdigest(), before_index)
        self.assertEqual(self.git("show-ref"), before_refs)
        self.assertFalse(report["merge_authorized"])
        self.assertFalse(report["production_qualified"])

    def test_deletion_executable_mode_and_rename_are_exact_not_inferred(self):
        (self.repo / "remove me.txt").unlink()
        (self.repo / "file with spaces.txt").rename(self.repo / "renamed with spaces.txt")
        os.chmod(self.repo / "runner.sh", 0o755)
        self.commit("delete rename chmod")
        rows = {row["path"]: row for row in self.report()["changes"]}
        self.assertEqual(rows["remove me.txt"]["change"], "D")
        self.assertIsNone(rows["remove me.txt"]["after"])
        self.assertEqual(rows["file with spaces.txt"]["change"], "D")
        self.assertEqual(rows["renamed with spaces.txt"]["change"], "A")
        self.assertIsNone(rows["renamed with spaces.txt"]["before"])
        self.assertEqual(rows["runner.sh"]["before"]["mode"], "100644")
        self.assertEqual(rows["runner.sh"]["after"]["mode"], "100755")
        self.assertEqual(rows["runner.sh"]["before"]["object_id"], rows["runner.sh"]["after"]["object_id"])

    def test_overlap_separates_same_postimage_from_different_edit(self):
        self.write("file with spaces.txt", "candidate\n")
        candidate = self.commit("candidate")
        self.git("checkout", "-b", "other", self.base)
        self.write("file with spaces.txt", "other\n")
        self.write("other only.txt", "extra\n")
        other = self.commit("other")
        self.git("switch", "sprint/integration")
        self.git("update-ref", "refs/remotes/overnight-recovery/sprint/integration", candidate)
        report = self.report(head=candidate, compare=("other=" + other, "same=" + candidate))
        self.assertEqual(report["comparisons"][0]["changed_path_count"], 2)
        self.assertEqual(report["comparisons"][0]["overlap_count"], 1)
        self.assertFalse(report["overlaps"][0]["paths"][0]["same_postimage"])
        self.assertTrue(report["overlaps"][1]["paths"][0]["same_postimage"])

    def test_unrelated_history_is_blocked_even_for_identical_trees(self):
        unrelated = self.commit_tree("unrelated")
        report = self.report(head=unrelated, exit_code=1)
        self.assertEqual(report["status"], "blocked")
        self.assertEqual(report["ancestry"]["relation"], "unrelated")
        self.assertEqual(report["ancestry"]["merge_bases"], [])
        self.assertEqual(report["changes"], [])

    def test_ambiguous_crisscross_merge_bases_are_reported_and_blocked(self):
        left = self.commit_tree("left", (self.base,))
        right = self.commit_tree("right", (self.base,))
        left_merge = self.commit_tree("left merge", (left, right))
        right_merge = self.commit_tree("right merge", (right, left))
        report = self.report(base=left_merge, head=right_merge, exit_code=1)
        self.assertEqual(report["ancestry"]["relation"], "ambiguous_merge_bases")
        self.assertEqual(report["ancestry"]["merge_bases"], sorted([left, right]))

    def test_missing_noncommit_and_option_like_refs_fail_without_execution(self):
        for ref in ("missing-branch", self.base + "^{tree}", "--help"):
            with self.subTest(ref=ref):
                report = self.report(head=ref, exit_code=2)
                self.assertEqual(report["status"], "error")
                self.assertIn("Cannot resolve commit ref", report["error"])
        duplicate = self.report(compare=("duplicate=" + self.base, "duplicate=HEAD"), exit_code=2)
        self.assertIn("unique", duplicate["error"])

    def test_shared_hotspots_and_owner_routing_are_review_hints(self):
        game_path = MODULE.DESKTOP + "Services/GamesBrowseAppContentFactory.cs"
        shell_path = MODULE.DESKTOP + "App.UnifiedWorkspaceHost.cs"
        self.write(game_path, "// new game registration\n")
        self.write(shell_path, "// shared composition\n")
        self.commit("route changes")
        report = self.report(owner="games")
        rows = {row["path"]: row for row in report["changes"]}
        self.assertTrue(rows[game_path]["declared_owner_matches"])
        self.assertIn("authenticated app lifecycle", rows[game_path]["shared_hotspots"])
        self.assertIn("native composition and registration", rows[shell_path]["shared_hotspots"])
        self.assertFalse(rows[shell_path]["declared_owner_matches"])
        self.assertEqual(report["status"], "review_required")

    def test_status_rename_preserves_both_paths_and_no_mutation_commands_are_called(self):
        self.git("mv", "file with spaces.txt", "new name.txt")
        repository = MODULE.Repository(str(self.repo))
        calls = []
        original = repository.git

        def observed(*args, **kwargs):
            calls.append(args)
            return original(*args, **kwargs)

        repository.git = observed
        report = MODULE.inspect_delta(repository, self.base, "HEAD", [], None)
        row = report["worktree"]["entries"][0]
        self.assertEqual(row["path"], "new name.txt")
        self.assertEqual(row["original_path"], "file with spaces.txt")
        self.assertEqual({call[0] for call in calls}, {"rev-parse", "merge-base", "diff-tree", "status"})


if __name__ == "__main__":
    unittest.main()
