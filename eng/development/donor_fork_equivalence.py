"""Record and verify tree equivalence between a loose vendored donor tree and its controlled fork.

A loose vendored tree has no gitlink, so the donor gate cannot compare "the checkout's HEAD" with the
pinned revision. This tool gives that case a real check: it compares blobs path-by-path between the
repository's committed tree for the vendored path and a fork branch, and records the result. Verify then
re-measures the repository side always, and re-measures the fork side whenever a clone is supplied.
"""

import argparse
import json
import re
from pathlib import Path
import subprocess
import sys
import tempfile


def git(cwd, *args):
    return subprocess.run(["git", "-C", str(cwd), *args], capture_output=True, text=True)


def ls_tree(cwd, spec):
    res = git(cwd, "ls-tree", "-r", "--format=%(objectname) %(path)", spec)
    if res.returncode:
        raise RuntimeError(f"ls-tree {spec}: {res.stderr.strip()}")
    out = {}
    for line in res.stdout.splitlines():
        blob, _, path = line.partition(" ")
        out[path] = blob
    return out


def compare(ours, fork):
    shared = sorted(set(ours) & set(fork))
    differing = [p for p in shared if ours[p] != fork[p]]
    return {"shared_paths": len(shared), "identical_blobs": len(shared) - len(differing),
            "differing_paths": differing, "only_in_repository_tree": sorted(set(ours) - set(fork)),
            "only_in_fork_branch": sorted(set(fork) - set(ours))}


def record(repo, path, fork_repo, fork_ref, out_path):
    repo = Path(repo)
    ours = ls_tree(repo, f"HEAD:{path}")
    our_tree = git(repo, "rev-parse", f"HEAD:{path}").stdout.strip()
    if fork_repo and Path(fork_repo).is_dir():
        fork = ls_tree(fork_repo, fork_ref)
        fork_tree = git(fork_repo, "rev-parse", f"{fork_ref}^{{tree}}").stdout.strip()
        fork_commit = git(fork_repo, "rev-parse", fork_ref).stdout.strip()
        side = "both-sides-measured"
    else:
        fork = fork_tree = fork_commit = None
        side = "repository-side-only (no fork clone supplied)"
    result = {"schema": "9to1.donor-fork-equivalence/v1", "path": path,
              "repository_tree": our_tree, "repository_files": len(ours),
              "fork_ref": fork_ref, "fork_commit": fork_commit, "fork_tree": fork_tree,
              "fork_files": None if fork is None else len(fork),
              "measurement": side,
              "equivalence": None if fork is None else compare(ours, fork)}
    out = Path(out_path)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(result, indent=2, ensure_ascii=False) + "\n")
    return result


def maintained_baseline(repo, receipt):
    """Reverse only the pinned regular-file changes and prove the entire original tree.

    Use an isolated Git index. The pre-change blobs need not be in a shallow checkout.
    Modes, other files, gitlinks and wrapper records all participate in write-tree.
    CI independently re-reads the pinned fork to verify those original blob IDs.
    """
    change_set = receipt["maintained_source"]
    path = receipt["path"]
    revision = f"HEAD:{path}"
    actual = git(repo, "rev-parse", revision).stdout.strip()
    if not isinstance(change_set, dict) or not actual or actual != change_set.get("tree"):
        raise ValueError("maintained source tree changed since the receipt")
    changes = change_set.get("changes")
    if not isinstance(changes, list) or not changes:
        raise ValueError("missing maintained source changes")
    raw = subprocess.check_output(["git", "-C", str(repo), "ls-tree", "-rz", revision])
    entries = {}
    for row in raw.rstrip(b"\0").split(b"\0"):
        meta, name = row.split(b"\t", 1)
        entries[name] = meta
    baseline = ls_tree(repo, revision)
    for change in changes:
        if not isinstance(change, dict) or not isinstance(change.get("path"), str) or not change.get("purpose"):
            raise ValueError("incomplete maintained source record")
        name = change["path"]
        before, after = change["before"], change["after"]
        key = name.encode()
        if (not isinstance(after, str) or not re.fullmatch("[0-9a-f]{40}", after)
                or entries.get(key) != b"100644 blob " + after.encode() or before == after
                or name in receipt["equivalence"]["only_in_repository_tree"]):
            raise ValueError(f"unmatched maintained change at {name}")
        if before is None:
            del entries[key]
            del baseline[name]
        else:
            if not isinstance(before, str) or not re.fullmatch("[0-9a-f]{40}", before):
                raise ValueError(f"invalid original blob at {name}")
            entries[key] = b"100644 blob " + before.encode()
            baseline[name] = before
    with tempfile.TemporaryDirectory(prefix="donor-index-") as work:
        subprocess.run(["git", "init", "-q", work], check=True)
        data = b"".join(meta + b"\t" + name + b"\0" for name, meta in entries.items())
        subprocess.run(["git", "-C", work, "update-index", "-z", "--index-info"], input=data, check=True)
        restored = subprocess.check_output(["git", "-C", work, "write-tree", "--missing-ok"], text=True).strip()
    if restored != receipt["repository_tree"] or len(baseline) != receipt["repository_files"]:
        raise ValueError("maintained changes do not recover the original measured tree")
    return baseline


def verify(repo, receipt_path, fork_repo=None, *, wrappers=(), ref=None):
    receipt = json.loads(Path(receipt_path).read_text())
    repo = Path(repo)
    path = receipt["path"]
    problems = []
    ours = ls_tree(repo, f"HEAD:{path}")
    our_tree = git(repo, "rev-parse", f"HEAD:{path}").stdout.strip()
    if "maintained_source" in receipt:
        try:
            ours = maintained_baseline(repo, receipt)
        except (ValueError, KeyError, TypeError, subprocess.CalledProcessError) as exc:
            problems.append(f"invalid maintained source receipt: {exc}")
    elif our_tree != receipt["repository_tree"]:
        problems.append(f"repository tree for {path} changed since the receipt: recorded "
                        f"{str(receipt['repository_tree'])[:12]} now {our_tree[:12]}")
    if fork_repo and Path(fork_repo).is_dir():
        ref = ref or receipt["fork_ref"]
        fork = ls_tree(fork_repo, ref)
        pinned = git(fork_repo, "rev-parse", ref).stdout.strip()
        if pinned != receipt["fork_commit"]:
            problems.append("controlled fork ref differs from the recorded commit")
        now = compare(ours, fork)
        if now != receipt["equivalence"]:
            problems.append("measured fork comparison differs from the receipt")
        if now["differing_paths"]:
            problems.append(f"{len(now['differing_paths'])} paths differ between the vendored tree and "
                            f"the fork branch: " + ", ".join(now["differing_paths"][:8]))
        unexplained = sorted(set(now["only_in_repository_tree"]) - set(wrappers))
        if unexplained:
            problems.append(f"{len(unexplained)} paths exist only in the vendored tree and are not "
                            f"explained by the fork: " + ", ".join(unexplained[:8]))
        return {"checked": "both-sides", "problems": problems, "equivalence": now}
    return {"checked": "repository-side only (pass a --fork clone to re-measure the fork side)",
            "problems": problems, "equivalence": None}


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("verb", choices=["record", "verify"])
    ap.add_argument("--repo", default=".")
    ap.add_argument("--path", required=True)
    ap.add_argument("--fork", help="path to a clone of the controlled fork")
    ap.add_argument("--ref", help="fork branch or commit to compare against")
    ap.add_argument("--receipt", required=True)
    args = ap.parse_args(argv)

    if args.verb == "record":
        if not args.ref:
            print("REFUSED: record needs --ref", file=sys.stderr)
            return 2
        result = record(args.repo, args.path, args.fork, args.ref, args.receipt)
        print(json.dumps(result, indent=2, ensure_ascii=False))
        eq = result["equivalence"]
        if eq is None:
            print("\nPARTIAL: fork side not measured", file=sys.stderr)
            return 2
        if eq["differing_paths"] or eq["only_in_repository_tree"]:
            print("\nEQUIVALENCE NOT CLEAN: differing or repository-only paths exist", file=sys.stderr)
            return 1
        print("\nequivalence recorded: every vendored path matches the fork branch, byte for byte")
        return 0

    receipt = json.loads(Path(args.receipt).read_text())
    if receipt["path"] != args.path:
        ap.error("--path is different from the receipt")
    if args.fork and not Path(args.fork).is_dir():
        ap.error("--fork must point to a Git checkout")
    # Apply the same wrapper exception list as the source gate, but only
    # for the reviewed binding. An arbitrary receipt cannot approve extras.
    registry = Path(args.repo) / "eng/donor-sources.json"
    wrappers = ()
    if registry.is_file():
        for entry in json.loads(registry.read_text())["bindings"]:
            if (entry["path"] == args.path and entry.get("equivalenceReceipt")
                    and (Path(args.repo) / entry["equivalenceReceipt"]).resolve() == Path(args.receipt).resolve()):
                wrappers = entry.get("wrapperPaths", ())
                break
    out = verify(args.repo, args.receipt, args.fork, wrappers=wrappers, ref=args.ref)
    print(json.dumps(out, indent=2, ensure_ascii=False))
    if out["problems"]:
        for p in out["problems"]:
            print("PROBLEM: " + p, file=sys.stderr)
        return 1
    print(f"verified ({out['checked']})")
    return 0


if __name__ == "__main__":
    sys.exit(main())
