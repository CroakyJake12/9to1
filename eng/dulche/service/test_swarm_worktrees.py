"""Real temporary Git repositories; no model, network or external test execution."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

from swarm_worktrees import PatchSyntaxError, Refused, combine, git, stage, metadata_lock, validate_patch


# Exact bytes produced by the real bounded V5 worker, including the missing
# terminal newline. This is failure evidence, not a human-corrected candidate.
V5_MALFORMED_PATCH = b'''diff --git a/intervals.py b/intervals.py
index 0000000..1111111 100644
--- a/intervals.py
+++ b/intervals.py
@@ -1,3 +1,15 @@
 def merge_intervals(intervals):
     """Merge overlapping closed integer intervals without changing the input."""
-    raise NotImplementedError
+    if len(intervals) == 0:
+        return []
+    normalized = []
+    for pair in intervals:
+        a = pair[0]
+        b = pair[1]
+        if a <= b:
+            normalized += [(a, b)]
+        else:
+            normalized += [(b, a)]
+    ordered = sorted(normalized)
+    result = [ordered[0]]
+    for start, end in ordered[1:]:
+        if start <= result[-1][1] + 1:
+            if end > result[-1][1]:
+                result[-1] = (result[-1][0], end)
+        else:
+            result += [(start, end)]
+    return result'''


class PatchSyntaxTests(unittest.TestCase):
    HEADER = b"diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n"
    PATCH = HEADER + b"@@ -1 +1 @@\n-old\n+new\n"

    def test_exact_real_v5_patch_fails_at_first_ignored_line(self):
        self.assertEqual(hashlib.sha256(V5_MALFORMED_PATCH).hexdigest(),
                         "e6c666c8f032446d8401cdd0c93539c4b8604dd95caab27bf3f3939bb6f9abc2")
        with self.assertRaisesRegex(PatchSyntaxError, "Patch line 22: unconsumed content after hunk at line 5"):
            validate_patch(V5_MALFORMED_PATCH)

    def test_complete_hunks_context_zero_counts_and_no_newline_markers(self):
        bodies = [
            b"@@ -1 +1 @@\n-old\n+new\n",
            b"@@ -1,3 +1,4 @@ function\n first\n-old\n+new\n+extra\n last\n",
            b"@@ -0,0 +1,2 @@\n+first\n+second\n",
            b"@@ -1,2 +0,0 @@\n-first\n-second\n",
            b"@@ -1 +1 @@\n-old\n\\ No newline at end of file\n+new\n\\ No newline at end of file\n",
            b"@@ -1,2 +1,2 @@\n-old\n+new\n last\n\\ No newline at end of file\n",
            b"@@ -1 +1 @@\n-old\n+new\n@@ -10 +10 @@\n-other\n+changed\n",
            # CR is retained as source content; only LF frames patch records.
            b"@@ -1 +1 @@\n-old\r\n+new\r\n",
        ]
        for body in bodies:
            with self.subTest(body=body):
                validate_patch(self.HEADER + body)
        validate_patch(self.PATCH + self.PATCH.replace(b"a.txt", b"b.txt"))

    def test_structural_only_git_changes_remain_supported(self):
        for body in (b"old mode 100644\nnew mode 100755\n",
                     b"new file mode 100644\nindex 0000000..e69de29\n",
                     b"deleted file mode 100644\nindex e69de29..0000000\n",
                     b"similarity index 100%\nrename from a.txt\nrename to b.txt\n",
                     b"similarity index 100%\ncopy from a.txt\ncopy to b.txt\n"):
            with self.subTest(body=body):
                validate_patch(b"diff --git a/a.txt b/b.txt\n" + body)

    def test_all_trailing_or_miscounted_input_is_rejected(self):
        cases = [
            self.PATCH + b"+silently ignored\n",
            self.PATCH + b"-silently ignored\n",
            self.PATCH + b" context ignored\n",
            self.PATCH + b"\nprose after the patch\n",
            self.PATCH + b"index 0000000..1111111\n",
            self.PATCH + b"diff --git a/b.txt b/b.txt\nindex 0000000..1111111\n",
            self.PATCH.replace(b"-1 +1", b"-1,2 +1,2"),
            self.PATCH.replace(b"-1 +1", b"-1,0 +1"),
            self.HEADER + b"@@ -1 +1,2 @@\n-old\n+new\n@@ -3 +3 @@\n-x\n+y\n",
            self.HEADER + b"@@ -1 +1,2 @@\n-old\n+new\ndiff --git a/b b/b\n",
            self.HEADER + b"@@ -1 +1 @@\n?old\n+new\n",
            self.HEADER + b"@@ -1 +1 @@\n\\ No newline at end of file\n-old\n+new\n",
            self.HEADER + b"@@ -1 +1 @@\n-old\n+new\n\\ No newline at end of file\n\\ No newline at end of file\n",
            self.HEADER + b"@@ -1,2 +1 @@\n-old\n\\ No newline at end of file\n-more\n+new\n",
            self.HEADER + b"@@ -1 +1 @@\n-old\n+new\n\\ No newline at end of file\n@@ -2 +2 @@\n-x\n+y\n",
            self.HEADER + b"@@ -1,0 +1,0 @@\n",
            self.HEADER + b"@@ -1," + b"9" * 5000 + b" +1 @@\n-old\n+new\n",
            self.PATCH[:-1],
            self.PATCH.replace(b"+++ b/a.txt\n", b""),
        ]
        for patch in cases:
            with self.subTest(patch=patch[:100]), self.assertRaises(PatchSyntaxError):
                validate_patch(patch)


@unittest.skipUnless(shutil.which("git"), "Git executable required")
class WorktreeTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.repo = self.root / "repo"
        self.repo.mkdir()
        self.output = self.root / "work"
        git(self.repo, "init", "-q")
        for name in ("a.txt", "b.txt"):
            (self.repo / name).write_text("old\n")
        git(self.repo, "add", ".")
        git(self.repo, "commit", "-m", "base")
        self.base = git(self.repo, "rev-parse", "HEAD").decode().strip()

    def artifact(self, task, name, replacement="new"):
        patch = (f"diff --git a/{name} b/{name}\n--- a/{name}\n+++ b/{name}\n"
                 f"@@ -1 +1 @@\n-old\n+{replacement}\n")
        return {"swarm_id": "s1", "task_id": task, "deliverable": patch,
                "artifact_sha256": hashlib.sha256(patch.encode()).hexdigest()}

    def stage(self, task, name, replacement="new"):
        return stage(self.repo, self.output, self.base, [name],
                     self.artifact(task, name, replacement))

    def assert_base_untouched(self):
        self.assertEqual(self.base, git(self.repo, "rev-parse", "HEAD").decode().strip())
        self.assertEqual(b"", git(self.repo, "status", "--porcelain"))
        self.assertEqual("old\n", (self.repo / "a.txt").read_text())

    def artifact_bytes(self, task, patch):
        return {"swarm_id": "s1", "task_id": task, "deliverable": patch.decode(),
                "artifact_sha256": hashlib.sha256(patch).hexdigest()}

    def test_malformed_real_patch_creates_no_attempt_and_preserves_exact_bytes(self):
        artifact = self.artifact_bytes("bad-count", V5_MALFORMED_PATCH)
        with self.assertRaisesRegex(PatchSyntaxError, "unconsumed content"):
            stage(self.repo, self.output, self.base, ["intervals.py"], artifact)
        self.assertEqual([], list(self.output.iterdir()))
        self.assertEqual(V5_MALFORMED_PATCH, artifact["deliverable"].encode())
        self.assertFalse((self.repo / ".git" / "9to1-swarm-worktrees.lock").exists())
        self.assertEqual(1, git(self.repo, "worktree", "list", "--porcelain").count(b"worktree "))
        self.assert_base_untouched()

    def test_real_mode_only_rename_and_empty_file_candidates_integrate_exactly(self):
        patches = [
            ("mode", ["a.txt"], b"diff --git a/a.txt b/a.txt\nold mode 100644\nnew mode 100755\n"),
            ("rename", ["a.txt", "renamed.txt"], b"diff --git a/a.txt b/renamed.txt\nsimilarity index 100%\nrename from a.txt\nrename to renamed.txt\n"),
            ("empty", ["empty.txt"], b"diff --git a/empty.txt b/empty.txt\nnew file mode 100644\nindex 0000000..e69de29\n"),
        ]
        for task, allowed, patch in patches:
            with self.subTest(task=task):
                candidate = stage(self.repo, self.output, self.base, allowed,
                                  self.artifact_bytes(task, patch))
                integrated = combine(self.repo, self.output, self.base, allowed,
                                     [candidate["candidate_commit"]])
                self.assertEqual(git(self.repo, "rev-parse", candidate["candidate_commit"] + "^{tree}"),
                                 git(self.repo, "rev-parse", integrated["candidate_commit"] + "^{tree}"))
        self.assert_base_untouched()

    def test_real_no_newline_source_and_multifile_changes_keep_byte_identity(self):
        (self.repo / "a.txt").write_bytes(b"old")
        git(self.repo, "add", ".")
        git(self.repo, "commit", "-m", "no final newline")
        base = git(self.repo, "rev-parse", "HEAD").decode().strip()
        patch = (b"diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n"
                 b"@@ -1 +1 @@\n-old\n\\ No newline at end of file\n+new\n\\ No newline at end of file\n"
                 b"diff --git a/b.txt b/b.txt\n--- a/b.txt\n+++ b/b.txt\n@@ -1 +1 @@\n-old\n+second\n")
        candidate = stage(self.repo, self.output, base, ["a.txt", "b.txt"], self.artifact_bytes("no-newline", patch))
        self.assertEqual(b"new", git(self.repo, "show", candidate["candidate_commit"] + ":a.txt"))
        self.assertEqual(b"second\n", git(self.repo, "show", candidate["candidate_commit"] + ":b.txt"))
        self.assertEqual(b"old", (self.repo / "a.txt").read_bytes())
        self.assertEqual(b"", git(self.repo, "status", "--porcelain"))

    def test_real_add_and_delete_file_headers_apply_complete_body(self):
        patch = (b"diff --git a/a.txt b/a.txt\ndeleted file mode 100644\n--- a/a.txt\n+++ /dev/null\n"
                 b"@@ -1 +0,0 @@\n-old\n"
                 b"diff --git a/new.txt b/new.txt\nnew file mode 100644\n--- /dev/null\n+++ b/new.txt\n"
                 b"@@ -0,0 +1,2 @@\n+one\n+two\n")
        candidate = stage(self.repo, self.output, self.base, ["a.txt", "new.txt"], self.artifact_bytes("add-delete", patch))
        self.assertEqual(b"one\ntwo\n", git(self.repo, "show", candidate["candidate_commit"] + ":new.txt"))
        self.assertEqual(b"", git(self.repo, "ls-tree", candidate["candidate_commit"], "--", "a.txt"))
        self.assert_base_untouched()

    def test_git_generated_multiple_hunks_and_quoted_paths_preserve_exact_bytes(self):
        paths = ["space name.txt", 'quote"name.txt', "unicode-α.txt"]
        original = b"one\ntwo\nthree\nfour\nfive\nsix\nseven\neight\nnine\nten\n"
        replacement = original.replace(b"two\n", b"second\n").replace(b"nine\n", b"ninth\n")
        for name in paths:
            (self.repo/name).write_bytes(original)
        git(self.repo, "add", ".")
        git(self.repo, "commit", "-m", "quoted paths")
        self.base = git(self.repo, "rev-parse", "HEAD").decode().strip()
        for name in paths:
            (self.repo/name).write_bytes(replacement)
        patch = git(self.repo, "diff", "--no-ext-diff", "--no-textconv", "--no-renames", "--unified=1")
        self.assertEqual(6, sum(line.startswith(b"@@ ") for line in patch.splitlines()))
        for name in paths:
            (self.repo/name).write_bytes(original)
        candidate = stage(self.repo, self.output, self.base, paths, self.artifact_bytes("quoted-multihunk", patch))
        for name in paths:
            self.assertEqual(replacement, (Path(candidate["worktree"])/name).read_bytes())
            self.assertEqual(original, (self.repo/name).read_bytes())
        self.assert_base_untouched()

    def test_separate_candidates_and_explicit_integration(self):
        a, b = self.stage("a", "a.txt"), self.stage("b", "b.txt")
        self.assertNotEqual(a["worktree"], b["worktree"])
        self.assertFalse(a["verified"])
        result = combine(self.repo, self.output, self.base, ["a.txt", "b.txt"],
                         [a["candidate_commit"], b["candidate_commit"]])
        self.assertEqual(["a.txt", "b.txt"], result["paths"])
        self.assertEqual("new\n", (Path(result["worktree"]) / "a.txt").read_text())
        self.assertEqual("new\n", (Path(result["worktree"]) / "b.txt").read_text())
        self.assertFalse(result["promoted"])
        self.assert_base_untouched()

    def test_independent_worker_processes_can_stage_concurrently(self):
        from concurrent.futures import ThreadPoolExecutor
        with ThreadPoolExecutor(max_workers=2) as pool:
            a = pool.submit(self.stage, "a", "a.txt")
            b = pool.submit(self.stage, "b", "b.txt")
            a, b = a.result(), b.result()
        self.assertEqual(["a.txt"], a["paths"])
        self.assertEqual(["b.txt"], b["paths"])
        self.assertNotEqual(a["candidate_commit"], b["candidate_commit"])
        self.assert_base_untouched()

    def test_separate_worker_processes_and_output_roots_share_registration_lock(self):
        # Independent interpreters and output roots must coordinate through the
        # repository, not a per-process threading lock or one output directory.
        children = []
        source = ("import json,sys;from swarm_worktrees import stage;"
                  "value=json.loads(sys.stdin.readline());sys.stdin.readline();"
                  "print(json.dumps(stage(*value)))")
        env = dict(os.environ, PYTHONPATH=str(Path(__file__).resolve().parent),
                   PYTHONDONTWRITEBYTECODE="1")
        try:
            for n in range(8):
                name = "a.txt" if n % 2 == 0 else "b.txt"
                child = subprocess.Popen([sys.executable, "-c", source], stdin=subprocess.PIPE,
                                         stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                         text=True, env=env)
                children.append((child, name))
                child.stdin.write(json.dumps([str(self.repo), str(self.root/("output-"+str(n))),
                    self.base, [name], self.artifact("process-"+str(n), name)])+"\n")
                child.stdin.flush()
            for child, _ in children:
                child.stdin.write("start\n")
                child.stdin.flush()
            results = []
            for child, name in children:
                out, err = child.communicate(timeout=30)
                self.assertEqual(0, child.returncode, err)
                result = json.loads(out)
                self.assertEqual([name], result["paths"])
                results.append(result)
            self.assertEqual(8, len({r["worktree"] for r in results}))
            self.assert_base_untouched()
        finally:
            for child, _ in children:
                if child.poll() is None:
                    child.kill()
                    child.communicate()

    def test_patch_work_remains_parallel_after_registration(self):
        from concurrent.futures import ThreadPoolExecutor
        import threading
        from unittest import mock
        import swarm_worktrees
        original = swarm_worktrees.apply_patch
        both_ready = threading.Barrier(2, timeout=10)
        def apply(target, patch):
            both_ready.wait()  # A lock spanning patch/commit work would deadlock.
            return original(target, patch)
        with mock.patch.object(swarm_worktrees, "apply_patch", side_effect=apply):
            with ThreadPoolExecutor(max_workers=2) as pool:
                pending = [pool.submit(self.stage, "parallel-a", "a.txt"),
                           pool.submit(self.stage, "parallel-b", "b.txt")]
                self.assertEqual(2, len([f.result(timeout=20) for f in pending]))
        self.assert_base_untouched()

    def test_linked_repository_uses_same_persistent_lock_and_process_exit_releases_it(self):
        first = self.stage("linked", "a.txt")
        linked = Path(first["worktree"])
        source = ("import sys;from swarm_worktrees import metadata_lock;"
                  "lock=metadata_lock(sys.argv[1]);lock.__enter__();"
                  "print('held',flush=True);sys.stdin.readline()")
        env = dict(os.environ, PYTHONPATH=str(Path(__file__).resolve().parent),
                   PYTHONDONTWRITEBYTECODE="1")
        child = subprocess.Popen([sys.executable, "-c", source, str(linked)],
                                 stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                 stderr=subprocess.PIPE, text=True, env=env)
        try:
            import select
            self.assertTrue(select.select([child.stdout], [], [], 5)[0])
            self.assertEqual("held", child.stdout.readline().strip())
            import fcntl
            lock = self.repo/".git/9to1-swarm-worktrees.lock"
            identity = lock.stat().st_ino
            with lock.open("rb") as stream:
                with self.assertRaises(BlockingIOError):
                    fcntl.flock(stream.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
            child.kill()  # Only this test-owned idle helper, never a service.
            child.communicate(timeout=5)
            with metadata_lock(self.repo):
                self.assertEqual(identity, lock.stat().st_ino)
            self.assert_base_untouched()
        finally:
            if child.poll() is None:
                child.kill()
                child.communicate()

    def test_parent_exit_keeps_lock_in_its_live_metadata_child_through_exec(self):
        # Hold only this test-owned child before it execs the actual Git add.
        # Killing its Python parent must not release the operation's descriptor.
        import fcntl
        import signal
        import time
        gate, witness = self.root/"go", self.root/"child.json"
        command = ("import os,sys,time;from pathlib import Path;"
                   "p=Path(sys.argv[1]);until=time.monotonic()+15;"
                   "exec('while not p.exists():\\n if time.monotonic()>until: raise SystemExit(91)\\n time.sleep(.01)');"
                   "os.execv(sys.argv[2],sys.argv[2:])")
        source = """import json,os,subprocess,sys
from pathlib import Path
import swarm_worktrees as work
value=json.loads(sys.stdin.read())
actual=subprocess.run
def intercept(argv,**kw):
    if 'worktree' not in argv or 'add' not in argv:
        return actual(argv,**kw)
    with open(value['log'],'wb') as output:
        child=subprocess.Popen([sys.executable,'-c',value['command'],value['gate'],*argv],
            stdin=subprocess.DEVNULL,stdout=output,stderr=output,env=kw['env'],
            pass_fds=kw.get('pass_fds',()))
    stat=Path('/proc',str(child.pid),'stat').read_text().split(') ',1)[1].split()
    Path(value['witness']).write_text(json.dumps({'pid':child.pid,'start':stat[19]}))
    child.wait(timeout=20)
    return subprocess.CompletedProcess(argv,child.returncode,b'',b'')
work.subprocess.run=intercept
work.stage(*value['stage'])
"""
        env = dict(os.environ, PYTHONPATH=str(Path(__file__).resolve().parent),
                   PYTHONDONTWRITEBYTECODE="1")
        parent = subprocess.Popen([sys.executable, "-c", source], stdin=subprocess.PIPE,
                                  stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, env=env)
        child = None
        try:
            parent.stdin.write(json.dumps({"command":command,"gate":str(gate),"witness":str(witness),
                "log":str(self.root/"child.log"),"stage":[str(self.repo),str(self.output),self.base,
                    ["a.txt"],self.artifact("orphaned-add","a.txt")]}))
            parent.stdin.close(); parent.stdin = None
            deadline = time.monotonic()+5
            while not witness.exists() and parent.poll() is None and time.monotonic()<deadline:
                time.sleep(.01)
            self.assertTrue(witness.exists(), parent.communicate(timeout=1) if parent.poll() is not None else "no witness")
            child = json.loads(witness.read_text())
            parent.kill(); parent.communicate(timeout=5)
            lock = self.repo/".git/9to1-swarm-worktrees.lock"
            with lock.open("rb") as stream:
                with self.assertRaises(BlockingIOError):
                    fcntl.flock(stream.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
                gate.touch()
                deadline = time.monotonic()+5
                while True:
                    try:
                        fcntl.flock(stream.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
                        break
                    except BlockingIOError:
                        self.assertLess(time.monotonic(), deadline, "owned Git child did not settle")
                        time.sleep(.01)
            targets = list(self.output.iterdir())
            self.assertEqual(1, len(targets))
            self.assertEqual(self.base, git(targets[0], "rev-parse", "HEAD").decode().strip())
            self.assert_base_untouched()
        finally:
            if parent.poll() is None:
                parent.kill(); parent.communicate()
            if child is not None:
                try:
                    current = Path('/proc',str(child['pid']),'stat').read_text().split(') ',1)[1].split()
                    if current[19] == child['start'] and current[0] != 'Z':
                        os.kill(child['pid'], signal.SIGKILL)
                except FileNotFoundError:
                    pass

    def test_metadata_lock_refuses_symlink_or_nonprivate_file(self):
        target = self.root/"foreign"
        target.write_text("")
        lock = self.repo/".git/9to1-swarm-worktrees.lock"
        lock.symlink_to(target)
        with self.assertRaises(OSError):
            self.stage("symlink-lock", "a.txt")
        lock.unlink()
        lock.touch(mode=0o666)
        lock.chmod(0o666)
        with self.assertRaisesRegex(Refused, "private"):
            self.stage("public-lock", "a.txt")
        self.assertEqual([], list(self.output.iterdir()))
        self.assert_base_untouched()

    def test_overlap_refused_before_integration_worktree(self):
        a, b = self.stage("a", "a.txt"), self.stage("b", "a.txt", "different")
        with self.assertRaisesRegex(Refused, "overlap"):
            combine(self.repo, self.output, self.base, ["a.txt"],
                    [a["candidate_commit"], b["candidate_commit"]])
        self.assertEqual(2, len(list(self.output.iterdir())))
        self.assert_base_untouched()

    def test_scope_violation_retains_uncertain_attempt_without_commit(self):
        artifact = self.artifact("a", "b.txt")
        with self.assertRaisesRegex(Refused, "outside"):
            stage(self.repo, self.output, self.base, ["a.txt"], artifact)
        with self.assertRaisesRegex(Refused, "already exists"):
            stage(self.repo, self.output, self.base, ["a.txt"], artifact)
        path = next(self.output.iterdir())
        self.assertEqual(self.base, git(path, "rev-parse", "HEAD").decode().strip())
        self.assert_base_untouched()

    def test_duplicate_attempt_never_resets_successful_candidate(self):
        a = self.stage("a", "a.txt")
        with self.assertRaisesRegex(Refused, "already exists"):
            self.stage("a", "a.txt")
        self.assertEqual(a["candidate_commit"],
                         git(Path(a["worktree"]), "rev-parse", "HEAD").decode().strip())
        self.assert_base_untouched()

    def test_tampered_artifact_and_wrong_parent(self):
        artifact = self.artifact("a", "a.txt")
        artifact["deliverable"] += "tamper"
        with self.assertRaisesRegex(Refused, "exact unified"):
            stage(self.repo, self.output, self.base, ["a.txt"], artifact)
        with self.assertRaisesRegex(Refused, "common base"):
            combine(self.repo, self.output, self.base, ["a.txt"], [self.base])
        self.assert_base_untouched()

    def test_nonregular_file_refused(self):
        patch = ("diff --git a/link b/link\nnew file mode 120000\n"
                 "--- /dev/null\n+++ b/link\n@@ -0,0 +1 @@\n+a.txt\n")
        artifact = {"swarm_id": "s1", "task_id": "link", "deliverable": patch,
                    "artifact_sha256": hashlib.sha256(patch.encode()).hexdigest()}
        with self.assertRaisesRegex(Refused, "ordinary file"):
            stage(self.repo, self.output, self.base, ["link"], artifact)
        self.assert_base_untouched()
