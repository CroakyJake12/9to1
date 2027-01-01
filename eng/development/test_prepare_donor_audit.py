"""Local Git fixtures for clean-checkout donor custody. No external remotes."""

import importlib.util
import json
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import donor_fork_equivalence as equivalence
import prepare_donor_audit as audit


class PreparationTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name).resolve()
        self.repo = self.root / "repo"
        self.repo.mkdir()
        audit.git(self.repo, "init", "-q")
        self.stage = self.root / "stage"

    def commit(self):
        audit.git(self.repo, "add", "-f", ".")
        audit.git(self.repo, "-c", "user.name=test", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture")
        return audit.git(self.repo, "rev-parse", "HEAD")

    def snapshot(self):
        # Preservation metadata is additional to the app-local snapshot.
        (self.repo / "LICENSE").write_bytes(b"copyright\r\n")
        (self.repo / "DONOR-PRESERVATION.md").write_bytes(b"metadata")
        (self.repo / ".gitattributes").write_text("LICENSE export-ignore\n")
        original = self.root / "original"
        original.mkdir()
        for name in ("LICENSE", ".gitattributes"):
            (original / name).write_bytes((self.repo / name).read_bytes())
        digest = audit.gate.snapshot_digest(original)
        remote = {"commit": self.commit(), "files": 2, "contentDigest": digest}
        return {"path": "fixture", "snapshot": {"ref": "v1", "commit": "a" * 40, "fetched": "2026-01-01",
                "fileCount": 2, "contentDigest": digest, "remotePreservation": remote, "reason": "fixture"}}

    def test_snapshot_is_remeasured_without_text_filters_or_extra_metadata(self):
        entry = self.snapshot()
        audit.export_snapshot(self.repo, self.stage, entry, {})
        self.assertEqual((self.stage / "LICENSE").read_bytes(), b"copyright\r\n")
        self.assertFalse((self.stage / "DONOR-PRESERVATION.md").exists())
        self.assertEqual(audit.gate.snapshot_digest(self.stage), entry["snapshot"]["contentDigest"])

    def test_consistent_but_incorrect_snapshot_digests_are_refused(self):
        entry = self.snapshot()
        pin = entry["snapshot"]
        pin["remotePreservation"]["contentDigest"] = pin["contentDigest"] = "b" * 64
        with self.assertRaisesRegex(ValueError, "content digest"):
            audit.export_snapshot(self.repo, self.stage, entry, {})

    def test_symlinks_never_enter_a_preserved_tree(self):
        (self.repo / "link").symlink_to("../outside")
        entry = self.snapshot()
        with self.assertRaisesRegex(ValueError, "links"):
            audit.export_snapshot(self.repo, self.stage, entry, {})
        self.assertFalse(self.stage.exists())

    def test_populated_or_redirected_destinations_are_untouched(self):
        relative = next(iter(audit.LINKS))
        dest = audit.target(self.root, relative)
        dest.mkdir(parents=True)
        (dest / "existing").write_text("keep")
        with self.assertRaisesRegex(ValueError, "replace"):
            audit.target(self.root, relative)
        self.assertEqual((dest / "existing").read_text(), "keep")
        alt = self.root / "9to1 Workspace" / next(iter(audit.SNAPSHOTS))
        alt.parent.mkdir(parents=True, exist_ok=True)
        alt.symlink_to(dest)
        with self.assertRaisesRegex(ValueError, "Unsafe"):
            audit.target(self.root, next(iter(audit.SNAPSHOTS)))
        with self.assertRaisesRegex(ValueError, "Unsafe"):
            audit.target(self.root, "../outside")

    def test_no_floating_refs_or_external_urls(self):
        with patch.object(audit, "git") as command:
            for name, revision in [("gecko-dev", "main"), ("other", "a" * 40), ("../repo", "b" * 40)]:
                with self.assertRaises(ValueError):
                    audit.fetch(self.repo, name, revision)
            command.assert_not_called()

    def test_exact_source_delta_must_restore_the_complete_base_in_an_isolated_index(self):
        source = self.repo / "vendor"
        source.mkdir()
        (source / "input.cs").write_text("original\n")
        (source / "fixed").write_text("unchanged\n")
        self.commit()
        base = audit.git(self.repo, "rev-parse", "HEAD:vendor")
        before = equivalence.ls_tree(self.repo, base)
        (source / "input.cs").write_text("maintained\n")
        (source / "extra.cs").write_text("new\n")
        self.commit()
        tree = audit.git(self.repo, "rev-parse", "HEAD:vendor")
        after = equivalence.ls_tree(self.repo, tree)
        changes = [{"path": p, "before": before.get(p), "after": after[p], "purpose": "test"}
                   for p in ("input.cs", "extra.cs")]
        record = {"path": "vendor", "repository_tree": base, "repository_files": len(before),
                  "equivalence": {"only_in_repository_tree": []},
                  "maintained_source": {"tree": tree, "changes": changes}}
        self.assertEqual(equivalence.maintained_baseline(self.repo, record), before)
        changes[0]["before"] = "f" * 40
        with self.assertRaisesRegex(ValueError, "original measured tree"):
            equivalence.maintained_baseline(self.repo, record)
        changes[0]["after"] = "c" * 40
        with self.assertRaisesRegex(ValueError, "unmatched"):
            equivalence.maintained_baseline(self.repo, record)
        self.assertEqual(audit.git(self.repo, "status", "--porcelain"), "")

    def test_cli_only_applies_declared_wrappers_to_the_bound_receipt(self):
        source = self.repo / "vendor"
        source.mkdir()
        (source / "wrapper.txt").write_text("wrapper\n")
        upstream = self.commit()
        receipt = self.repo / "receipt.json"
        equivalence.record(self.repo, "vendor", self.repo, upstream, receipt)
        registry = self.repo / "eng/donor-sources.json"
        registry.parent.mkdir()
        registry.write_text(json.dumps({"bindings": [{"path": "vendor", "equivalenceReceipt": receipt.name,
                                                      "wrapperPaths": ["wrapper.txt"]}]}))
        command = ["verify", "--repo", str(self.repo), "--path", "vendor", "--fork", str(self.repo),
                   "--ref", upstream, "--receipt"]
        with patch("builtins.print"):
            self.assertEqual(equivalence.main([*command, str(receipt)]), 0)
            copy = self.repo / "unbound.json"
            copy.write_bytes(receipt.read_bytes())
            self.assertEqual(equivalence.main([*command, str(copy)]), 1)

    def test_a_crashed_gate_cannot_be_counted_as_zero_issues(self):
        script = audit.ROOT / ".github/scripts/record-donor-audit-baselines.py"
        spec = importlib.util.spec_from_file_location("ratchet", script)
        ratchet = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(ratchet)
        for code in (0, 1, 2):
            with patch.object(ratchet, "run", return_value=subprocess.CompletedProcess([], code, "", "incomplete")):
                with self.assertRaisesRegex(RuntimeError, "did not complete"):
                    ratchet.measure()
