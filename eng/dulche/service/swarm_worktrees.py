"""Operator-granted Swarm patch staging and detached integration.

No generated command execution, test execution, branch promotion or network.
The repository and its local Git configuration must be operator-trusted.
A worktree is isolation of edits, not an OS security sandbox.
"""
import argparse
from contextlib import contextmanager
import fcntl
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import stat
import subprocess
import sys
import time

SHA = re.compile(r"[0-9a-f]{40}")
ID = re.compile(r"[A-Za-z0-9_-]{1,128}")
LIMIT = 65536


class Refused(ValueError):
    pass


class PatchSyntaxError(Refused):
    """Pure, complete-input validation failed before any Git operation."""


def validate_patch(patch):
    """Consume every byte of a bounded textual Git patch without rewriting it.

    Git apply can accept a short hunk and ignore the remaining +/- lines. Its
    applicability check therefore cannot prove that the whole artifact applied.
    This parser checks framing/counts only; Git still owns path applicability,
    whitespace, index matching and the resulting exact granted file set.
    """
    if (not isinstance(patch, bytes) or not 0 < len(patch) <= LIMIT
            or b"\x00" in patch or not patch.startswith(b"diff --git ")):
        raise PatchSyntaxError("Expected a bounded textual Git patch starting with diff --git")
    lines = patch.split(b"\n")
    terminated = lines[-1] == b""
    if terminated:
        lines.pop()

    def refuse(index, reason):
        raise PatchSyntaxError(f"Patch line {index + 1}: {reason}; regenerate the exact patch, do not replay this artifact")

    def line(index):
        if index == len(lines) - 1 and not terminated:
            refuse(index, "unterminated patch line (use a no-newline marker for source files without a final newline)")
        return lines[index]

    def count(value, index):
        # A bounded artifact cannot contain more lines than bytes. Avoid parsing
        # an attacker-sized integer even on Python versions with no digit cap.
        value = (value or b"1").lstrip(b"0") or b"0"
        maximum = str(len(lines)).encode()
        if len(value) > len(maximum) or (len(value) == len(maximum) and value > maximum):
            refuse(index, "declared hunk count exceeds the complete patch body")
        return int(value)

    hunk = re.compile(rb"@@ -[0-9]+(?:,([0-9]+))? \+[0-9]+(?:,([0-9]+))? @@(?: .*)?")
    metadata = re.compile(
        rb"(?:(old mode|new mode|deleted file mode|new file mode) [0-7]{6}"
        rb"|(index) [0-9a-f]{1,64}\.\.[0-9a-f]{1,64}(?: [0-7]{6})?"
        rb"|(similarity index|dissimilarity index) (?:100|[0-9]{1,2})%"
        rb"|(rename from|rename to|copy from|copy to) .+)")
    i = 0
    while i < len(lines):
        if not line(i).startswith(b"diff --git ") or not line(i)[11:]:
            refuse(i, "expected the next diff --git file header")
        i += 1
        headers, hunks, keys, closed = False, 0, set(), set()
        while i < len(lines) and not lines[i].startswith(b"diff --git "):
            current = line(i)
            match = hunk.fullmatch(current)
            if match:
                if not headers:
                    refuse(i, "hunk has no paired --- and +++ file headers")
                start = i
                old, new = count(match[1], i), count(match[2], i)
                if old == new == 0:
                    refuse(i, "empty hunk declares no source or destination lines")
                i += 1
                while old or new:
                    if i == len(lines):
                        refuse(i, f"hunk at line {start + 1} is incomplete (remaining old={old}, new={new})")
                    body = line(i)
                    prefix = body[:1]
                    sides = ({"old", "new"} if prefix == b" " else
                             {"old"} if prefix == b"-" else {"new"} if prefix == b"+" else set())
                    if not sides:
                        refuse(i, f"hunk at line {start + 1} ended early (remaining old={old}, new={new})")
                    if sides & closed:
                        refuse(i, "hunk continues a source/destination already marked without a final newline")
                    if ("old" in sides and not old) or ("new" in sides and not new):
                        refuse(i, f"hunk at line {start + 1} exceeds its declared old/new line counts")
                    old -= "old" in sides
                    new -= "new" in sides
                    i += 1
                    if i < len(lines) and lines[i] == b"\\ No newline at end of file":
                        line(i)
                        closed.update(sides)
                        i += 1
                hunks += 1
                # After counts are exhausted, only another hunk/file may follow.
                # Do not let Git silently discard overlong body lines or prose.
                if i < len(lines) and not lines[i].startswith((b"@@ ", b"diff --git ")):
                    refuse(i, f"unconsumed content after hunk at line {start + 1}; declared old/new line counts are exhausted")
                continue
            if current.startswith(b"--- ") and not headers and not hunks:
                if (not current[4:] or i + 1 == len(lines)
                        or not line(i + 1).startswith(b"+++ ") or not lines[i + 1][4:]):
                    refuse(i, "missing paired +++ destination header")
                headers = True
                i += 2
                continue
            match = metadata.fullmatch(current)
            if match and not headers and not hunks:
                key = next(value for value in match.groups() if value is not None)
                if key in keys:
                    refuse(i, "duplicate extended file header")
                keys.add(key)
                i += 1
                continue
            refuse(i, "unexpected content outside a complete unified hunk")
        if headers and not hunks:
            refuse(i, "file headers have no hunk body")
        structural = (bool(keys & {b"new file mode", b"deleted file mode"})
                      or {b"old mode", b"new mode"} <= keys
                      or {b"rename from", b"rename to"} <= keys
                      or {b"copy from", b"copy to"} <= keys)
        if not hunks and not structural:
            refuse(i, "file section has neither a hunk nor a complete structural change")


def git(repo, *args, data=None, lock_fd=None):
    env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
    env.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL="/dev/null",
               GIT_TERMINAL_PROMPT="0", GIT_AUTHOR_NAME="9to1 Swarm",
               GIT_AUTHOR_EMAIL="swarm@localhost", GIT_COMMITTER_NAME="9to1 Swarm",
               GIT_COMMITTER_EMAIL="swarm@localhost")
    result = subprocess.run(
        ["/usr/bin/git", "-c", "core.hooksPath=/dev/null", "-c",
         "core.fsmonitor=false", "-c", "commit.gpgsign=false",
         "--literal-pathspecs", "-C", str(repo), *args],
        input=data, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
        env=env, timeout=60, check=False,
        pass_fds=() if lock_fd is None else (lock_fd,),
    )
    if result.returncode:
        raise Refused("Git refused " + args[0] + ": " +
                      result.stderr.decode("utf-8", "replace")[-1500:])
    return result.stdout


def oid(value):
    if not isinstance(value, str) or not SHA.fullmatch(value):
        raise Refused("An exact SHA-1 commit identity is required")
    return value


def exact_paths(values):
    if not 1 <= len(values) <= 256:
        raise Refused("Select 1–256 exact paths")
    paths = set()
    for value in values:
        p = PurePosixPath(value)
        if (not value or p.is_absolute() or p.as_posix() != value
                or any(s in (".", "..", ".git") for s in p.parts)
                or any(ord(c) < 32 or ord(c) == 127 for c in value)):
            raise Refused("Invalid exact path")
        paths.add(value)
    if len(paths) != len(values):
        raise Refused("Duplicate allowed path")
    return paths


def setup(repo, output, base, paths):
    repo = Path(repo).resolve(strict=True)
    if Path(os.fsdecode(git(repo, "rev-parse", "--show-toplevel").rstrip(b"\n"))) != repo:
        raise Refused("Select the exact repository root")
    base = oid(base)
    if git(repo, "cat-file", "-t", base).strip() != b"commit":
        raise Refused("Base must be a commit")
    root = Path(output)
    if not root.is_absolute() or root.is_symlink():
        raise Refused("Select an absolute private output directory")
    root.mkdir(mode=0o700, parents=False, exist_ok=True)
    root = root.resolve(strict=True)
    info = root.stat()
    if (not root.is_dir() or info.st_uid != os.getuid() or info.st_mode & 0o077
            or root.is_relative_to(repo) or repo.is_relative_to(root)):
        raise Refused("Worktree output must be private and outside the repository")
    return repo, root, base, exact_paths(paths)


def changed(repo, *diff_args):
    raw = git(repo, "diff", "--raw", "--no-renames", "-z",
              "--no-ext-diff", "--no-textconv", *diff_args)
    fields = raw.split(b"\0")
    if fields.pop() != b"" or len(fields) % 2:
        raise Refused("Malformed Git change list")
    paths = set()
    for header, name in zip(fields[::2], fields[1::2]):
        modes = header.split()
        if (len(modes) != 5 or not modes[0].startswith(b":")
                or any(m not in (b"000000", b"100644", b"100755")
                       for m in (modes[0][1:], modes[1]))):
            raise Refused("Only ordinary file changes are supported")
        path = name.decode("utf-8", "strict")
        if path in paths:
            raise Refused("Duplicate changed path")
        paths.add(path)
    return paths


def check_scope(paths, allowed):
    if not paths or not paths <= allowed:
        raise Refused("Empty change or changed path outside explicit grant")


@contextmanager
def metadata_lock(repo):
    """Serialize our worktree registrations across processes and output roots.

    Git can scan another new worktree before its commondir file is published.
    The lock belongs to the common Git directory, including linked repositories.
    Never unlink it: replacing a live lock inode would split its ownership.
    Candidate edits, index updates, commits and verification remain independent.
    """
    common = Path(os.fsdecode(git(repo, "rev-parse", "--git-common-dir").rstrip(b"\n")))
    if not common.is_absolute():
        common = Path(repo) / common
    directory = os.open(common.resolve(strict=True), os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC)
    fd = None
    try:
        name = "9to1-swarm-worktrees.lock"
        fd = os.open(name, os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC,
                     0o600, dir_fd=directory)
        info = os.fstat(fd)
        if (not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid() or
                info.st_mode & 0o077 or info.st_nlink != 1 or info.st_size != 0):
            raise Refused("Worktree metadata lock must be an empty private owned file")
        deadline = time.monotonic() + 60
        while True:
            try:
                fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
                break
            except BlockingIOError:
                if time.monotonic() >= deadline:
                    raise Refused("Worktree metadata is busy; no new attempt was created")
                time.sleep(0.01)
        current = os.stat(name, dir_fd=directory, follow_symlinks=False)
        if (current.st_dev, current.st_ino) != (info.st_dev, info.st_ino) or current.st_nlink != 1:
            raise Refused("Worktree metadata lock identity changed")
        yield fd
    finally:
        if fd is not None:
            os.close(fd)
        os.close(directory)


def worktree(repo, root, name, base):
    target = root / name
    with metadata_lock(repo) as lock_fd:
        # mkdir is an exclusive attempt claim. Never reset/reuse an uncertain attempt.
        try:
            target.mkdir(mode=0o700)
        except FileExistsError as exc:
            raise Refused("Attempt already exists; inspect retained worktree") from exc
        # Keep the same flock open in the Git operation itself. If this Python
        # owner dies, a still-running Git child must retain metadata custody.
        git(repo, "worktree", "add", "--detach", "--", str(target), base, lock_fd=lock_fd)
    return target


def apply_patch(target, patch):
    validate_patch(patch)
    git(target, "apply", "--index", "--check", "--whitespace=error-all", "-", data=patch)
    git(target, "apply", "--index", "--whitespace=error-all", "-", data=patch)


def finish(target, base, allowed, message):
    paths = changed(target, "--cached", base)
    check_scope(paths, allowed)
    if git(target, "diff", "--name-only", "-z"):
        raise Refused("Unexpected unstaged changes")
    expected_tree = git(target, "write-tree").strip()
    git(target, "commit", "--no-verify", "-m", message)
    candidate = oid(git(target, "rev-parse", "HEAD").decode().strip())
    if git(target, "rev-list", "--parents", "-n", "1", candidate).decode().split() != [candidate, base]:
        raise Refused("Candidate parent does not match base")
    if (changed(target, base, candidate) != paths
            or git(target, "rev-parse", candidate + "^{tree}").strip() != expected_tree):
        raise Refused("Committed tree differs from staged changes")
    return {"base_commit": base, "candidate_commit": candidate,
            "paths": sorted(paths), "worktree": str(target),
            "verified": False, "promoted": False}


def stage(repo, output, base, allowed, artifact):
    repo, root, base, allowed = setup(repo, output, base, allowed)
    sid, tid = artifact.get("swarm_id"), artifact.get("task_id")
    patch = artifact.get("deliverable")
    if not all(isinstance(v, str) and ID.fullmatch(v) for v in (sid, tid)):
        raise Refused("Invalid artifact identities")
    if not isinstance(patch, str):
        raise Refused("Patch must be textual")
    data = patch.encode("utf-8")
    digest = hashlib.sha256(data).hexdigest()
    if (not data.startswith(b"diff --git ") or not 0 < len(data) <= LIMIT
            or b"\x00" in data or b"\nGIT binary patch\n" in data
            or digest != artifact.get("artifact_sha256")):
        raise Refused("Expected a bounded exact unified Git patch artifact")
    validate_patch(data)  # Before claiming an attempt or registering a worktree.
    name = "task-" + hashlib.sha256((sid + ":" + tid).encode()).hexdigest()
    target = worktree(repo, root, name, base)
    apply_patch(target, data)
    result = finish(target, base, allowed, "Swarm candidate " + tid)
    return dict(result, kind="swarm_patch_candidate", swarm_id=sid, task_id=tid,
                artifact_sha256=digest)


def combine(repo, output, base, allowed, candidates):
    """Explicit operator-selected exact candidates; never move a target ref."""
    repo, root, base, allowed = setup(repo, output, base, allowed)
    if not 1 <= len(candidates) <= 12 or len(set(candidates)) != len(candidates):
        raise Refused("Select 1–12 distinct candidate commits")
    seen, patches, expected_entries = set(), [], {}
    for candidate in candidates:
        candidate = oid(candidate)
        if git(repo, "rev-list", "--parents", "-n", "1", candidate).decode().split() != [candidate, base]:
            raise Refused("Each candidate must have the exact common base as sole parent")
        paths = changed(repo, base, candidate)
        check_scope(paths, allowed)
        if seen & paths:
            raise Refused("Candidate paths overlap; independent review required")
        seen.update(paths)
        for path in paths:
            expected_entries[path] = git(repo, "ls-tree", "-z", candidate, "--", path)
        patch = git(repo, "diff", "--no-ext-diff", "--no-textconv", "--no-renames",
                    "--binary", base, candidate)
        if len(patch) > LIMIT or b"\nGIT binary patch\n" in patch:
            raise Refused("Candidate exceeds supported textual patch bounds")
        validate_patch(patch)  # Refuse malformed input before integration custody.
        patches.append(patch)
    name = "integration-" + hashlib.sha256((" ".join([base, *candidates])).encode()).hexdigest()
    target = worktree(repo, root, name, base)
    for patch in patches:
        apply_patch(target, patch)
    if changed(target, "--cached", base) != seen:
        raise Refused("Integration staged paths differ from reviewed selection")
    result = finish(target, base, allowed, "Swarm integration candidate")
    for path, expected in expected_entries.items():
        if git(target, "ls-tree", "-z", result["candidate_commit"], "--", path) != expected:
            raise Refused("Integrated file identity differs from selected candidate")
    return dict(result, kind="swarm_integration_candidate", selected_candidates=candidates)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("stage", "combine"))
    parser.add_argument("--repo", required=True)
    parser.add_argument("--output", required=True)
    parser.add_argument("--base", required=True)
    parser.add_argument("--allow-path", action="append", required=True)
    parser.add_argument("--candidate", action="append", default=[])
    args = parser.parse_args(argv)
    try:
        common = (args.repo, args.output, args.base, args.allow_path)
        if args.action == "stage":
            if args.candidate:
                raise Refused("Stage accepts only the scheduled artifact")
            data = sys.stdin.buffer.read(8 * 1024**2 + 1)
            if len(data) > 8 * 1024**2:
                raise Refused("Artifact exceeds input limit")
            artifact = json.loads(data)
            if not isinstance(artifact, dict):
                raise Refused("Artifact must be an object")
            result = stage(*common, artifact)
        else:
            result = combine(*common, args.candidate)
        print(json.dumps(result, sort_keys=True))
        return 0
    except (ValueError, OSError, subprocess.TimeoutExpired) as exc:
        print("Worktree candidate refused: " + str(exc), file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
