"""Populate pinned inputs in a disposable CI checkout. Never execute donor code."""

import importlib.util
import json
from pathlib import Path
import re
import subprocess
import tempfile

from donor_fork_equivalence import verify


ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("gate", ROOT / "eng/check-donor-sources.py")
gate = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(gate)
OWNER = "https://github.com/CroakyJake12/"
# Both the destination and the public repository must agree with the binding.
# Never follow a URL or destination chosen by a received archive or submodule.
LINKS = {
    "Boards/Source/AppFlowyBoard": "appflowy-board",
    "Boards/Source/Rnote": "rnote",
    "Canvas/Source/Rnote": "rnote",
    "Browse/Source/FirefoxGecko": "gecko-dev",
    "Data/Source/DuckDB": "duckdb",
    "Terminal/Source/libvterm": "libvterm",
}
SNAPSHOTS = {
    "Boards/Source/AppFlowy": "donor-appflowy",
    "Write/Source/LibreOffice": "donor-libreoffice-write",
    "Present/Source/LibreOffice": "donor-libreoffice-present",
    "Data/Source/LibreOffice": "donor-libreoffice-data",
    "Dev/Source/CodeOSS": "donor-dev-code-oss",
}


def git(repo, *args):
    return subprocess.check_output(["git", "-C", repo, *args], text=True).strip()


def fetch(repo, name, revision):
    if name not in (*LINKS.values(), *SNAPSHOTS.values(), "Avalonia") or not re.fullmatch("[0-9a-f]{40}", revision):
        raise ValueError("Unrecognised public donor or missing exact commit")
    git(repo, "init", "-q")
    git(repo, "fetch", "--quiet", "--no-tags", "--no-recurse-submodules", "--depth=1", OWNER + name + ".git", revision)
    if git(repo, "rev-parse", "FETCH_HEAD^{commit}") != revision:
        raise ValueError(f"{name}: fetch returned a different revision")


def export_snapshot(repo, stage, entry, record):
    """Export the preserved tree byte-for-byte, without Git conversion filters."""
    pin = entry["snapshot"]
    remote = pin["remotePreservation"]
    if remote["files"] != pin["fileCount"] or remote["contentDigest"] != pin["contentDigest"]:
        raise ValueError("Preserved snapshot disagrees with its app-local pin")
    modes = git(repo, "ls-tree", "-r", "--format=%(objectmode)", remote["commit"])
    if set(modes.splitlines()) - {"100644", "100755"}:
        raise ValueError("Snapshot contains links or unsupported entries")
    (repo / ".git/info/attributes").write_text("* -text -filter -working-tree-encoding -ident\n")
    git(repo, "read-tree", remote["commit"])
    stage.mkdir()
    git(repo, "checkout-index", "--all", f"--prefix={stage}/")
    # Added only by preserve_donor_snapshot.py, never part of the upstream digest.
    (stage / "DONOR-PRESERVATION.md").unlink(missing_ok=True)
    problems = gate.snapshot_verification_problems(entry, record, entry["path"], stage)
    if problems:
        raise ValueError(f"{entry['path']}: {problems}")


def target(root, relative):
    path = root / "9to1 Workspace" / relative
    if relative not in (LINKS | SNAPSHOTS) or path.resolve() != path or path.is_symlink():
        raise ValueError(f"Unsafe donor path: {path}")
    if path.exists() and (not path.is_dir() or any(path.iterdir())):
        raise ValueError(f"Refusing to replace an existing donor: {path}")
    return path


def materialise(root, relative, name, entry, record):
    path = target(root, relative)
    if entry["path"] != path.relative_to(root).as_posix():
        raise ValueError("Donor binding changed")
    if relative in LINKS:
        revision, _, problems = gate.resolved_pin(entry, record)
        if (problems or record["fork"] != OWNER + name or
                git(root, "ls-tree", "HEAD", "--", entry["path"]) != f"160000 commit {revision}\t{entry['path']}"):
            raise ValueError(f"{name}: controlled fork, binding and committed gitlink must agree")
    else:
        remote = entry["snapshot"]["remotePreservation"]
        revision = remote["commit"]
        if remote["repo"] != OWNER + name:
            raise ValueError(f"{name}: unexpected preservation repository")
    with tempfile.TemporaryDirectory(dir=path.parent, prefix=".audit-") as temporary:
        repo = Path(temporary) / "source"
        repo.mkdir()
        fetch(repo, name, revision)
        if relative in LINKS:
            git(repo, "checkout", "--quiet", "--detach", revision)
            stage = repo
        else:
            stage = Path(temporary) / "snapshot"
            export_snapshot(repo, stage, entry, record)
        for notice in record["licenseFiles"]:
            if not (stage / notice).is_file() or not (stage / notice).resolve().is_relative_to(stage):
                raise ValueError(f"{name}: missing licence or notice {notice}")
        stage.rename(target(root, relative))
    print(f"{entry['path']} @ {revision}", flush=True)


def main():
    registry = json.loads(gate.LOCK.read_text())
    entries = {entry["path"]: entry for entry in registry["bindings"]}
    cui = entries["framework/CUI/vendor/Avalonia"]
    fork = registry["upstreams"][cui["donor"]]
    if fork["fork"] != OWNER + "Avalonia":
        raise ValueError("CUI fork changed")
    with tempfile.TemporaryDirectory(prefix="audit-cui-") as temp:
        repo = Path(temp)
        fetch(repo, "Avalonia", fork["commit"])
        result = verify(ROOT, ROOT / cui["equivalenceReceipt"], repo, wrappers=cui["wrapperPaths"], ref=fork["commit"])
        if result["problems"]:
            raise ValueError(result["problems"])
        print(f"Verified CUI maintained source against fork commit {fork['commit']}", flush=True)
    for relative, name in (LINKS | SNAPSHOTS).items():
        entry = entries["9to1 Workspace/" + relative]
        materialise(ROOT, relative, name, entry, registry["upstreams"][entry["donor"]])


if __name__ == "__main__":
    main()
