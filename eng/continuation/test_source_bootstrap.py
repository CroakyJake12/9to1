"""Real filesystem/archive witnesses; no project source snapshot is generated."""
import base64
import gzip
import io
import json
from pathlib import Path
import random
import tarfile
import tempfile
import unittest

import source_bootstrap as bootstrap


class BootstrapTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.source = self.root / "source"
        self.source.mkdir()
        for name in bootstrap.REQUIRED_FILES:
            path = self.source / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text("# Synthetic source fixture only\n")
        for prefix in bootstrap.PYTHON_ROOTS:
            path = self.source / prefix / "fixture.py"
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text("VALUE = 'retained source'\n")
        self.executable = self.source / bootstrap.PYTHON_ROOTS[0] / "fixture.py"
        self.executable.chmod(0o755)
        self.manifest = self.root / "reviewed.json"
        self.bundle = self.root / "bundle"

    def prepare(self):
        manifest = bootstrap.inventory(self.source, "a" * 40)
        self.manifest.write_bytes(bootstrap.encoded(manifest))
        return bootstrap.build(self.source, self.manifest, self.bundle)

    def test_round_trip_preserves_source_modes_and_excludes_state_and_credentials(self):
        for relative in ("eng/dulche/service/state/private.py",
                         "eng/dulche/service/__pycache__/private.py",
                         "eng/dulche/service/profile.json",
                         "eng/development/local-swarm/installation-receipt.json",
                         "9to1 Models/Dulche Alpha/Training/model.safetensors",
                         "9to1 Models/Dulche Alpha/Training/.env"):
            path = self.source / relative
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text("excluded fixture sentinel")
        result = self.prepare()
        destination = self.root / "restored"
        receipt = bootstrap.restore(self.bundle, result["index_git_blob_sha1"], destination)
        self.assertFalse(receipt["git_history_restored"] or receipt["runtime_state_restored"]
                         or receipt["production_qualified"])
        self.assertEqual(bootstrap.collect(self.source)[0], bootstrap.collect(destination)[0])
        self.assertEqual(0o755, (destination / self.executable.relative_to(self.source)).stat().st_mode & 0o777)
        self.assertEqual(result["file_count"], receipt["files_verified"])
        self.assertTrue(bootstrap.verify_source(self.bundle, result["index_git_blob_sha1"], destination)["source_verified"])
        self.assertFalse((destination / "eng/dulche/service/state").exists())
        self.assertFalse((destination / "9to1 Models/Dulche Alpha/Training/.env").exists())

    def test_repeated_build_is_byte_identical_and_source_drift_refuses_before_output(self):
        result = self.prepare()
        second = self.root / "second"
        other = bootstrap.build(self.source, self.manifest, second)
        self.assertEqual(result["index_git_blob_sha1"], other["index_git_blob_sha1"])
        self.assertEqual({p.name: p.read_bytes() for p in self.bundle.iterdir()},
                         {p.name: p.read_bytes() for p in second.iterdir()})
        self.executable.write_text("changed after review\n")
        with self.assertRaisesRegex(ValueError, "changed since inventory"):
            bootstrap.build(self.source, self.manifest, self.root / "drifted")
        self.assertFalse((self.root / "drifted").exists())

    def test_multiple_parts_reassemble_exactly_and_missing_part_refuses(self):
        rng = random.Random(918)
        raw = ("VALUES = " + repr([rng.randbytes(60).hex() for _ in range(2000)]) + "\n").encode()
        (self.executable.parent / "wide.py").write_bytes(raw)
        result = self.prepare()
        self.assertGreater(result["parts"], 1)
        target = self.root / "multiple"
        bootstrap.restore(self.bundle, result["index_git_blob_sha1"], target)
        self.assertEqual(raw, (target / self.executable.parent.relative_to(self.source) / "wide.py").read_bytes())
        parts = sorted(self.bundle.glob("*.b64"))
        parts[-1].unlink()
        with self.assertRaises(OSError):
            bootstrap.restore(self.bundle, result["index_git_blob_sha1"], self.root / "incomplete")
        self.assertFalse((self.root / "incomplete").exists())

    def test_new_module_after_review_is_not_silently_omitted(self):
        self.prepare()
        (self.executable.parent / "new.py").write_text("# new source\n")
        with self.assertRaisesRegex(ValueError, "changed since inventory"):
            bootstrap.build(self.source, self.manifest, self.root / "drifted")

    def test_missing_donor_or_source_symlink_is_refused(self):
        donor = self.source / bootstrap.DONOR_FILES[0]
        donor.unlink()
        with self.assertRaises(OSError):
            bootstrap.inventory(self.source, "a" * 40)
        donor.symlink_to(self.executable)
        with self.assertRaisesRegex(ValueError, "symlink"):
            bootstrap.inventory(self.source, "a" * 40)

    def test_corrupted_parts_or_index_cannot_create_destination(self):
        result = self.prepare()
        with self.assertRaisesRegex(ValueError, "Index differs"):
            bootstrap.restore(self.bundle, "b" * 40, self.root / "wrong-index")
        part = next(self.bundle.glob("*.b64"))
        raw = part.read_bytes()
        part.write_bytes(b"A" + raw[1:])
        with self.assertRaisesRegex(ValueError, "part text changed"):
            bootstrap.restore(self.bundle, result["index_git_blob_sha1"], self.root / "corrupt")
        self.assertFalse((self.root / "corrupt").exists())
        self.assertFalse((self.root / "wrong-index").exists())

    def test_existing_destination_and_files_are_preserved(self):
        result = self.prepare()
        destination = self.root / "existing"
        destination.mkdir()
        sentinel = destination / "owner-edit.py"
        sentinel.write_text("preserve")
        with self.assertRaisesRegex(ValueError, "existing work"):
            bootstrap.restore(self.bundle, result["index_git_blob_sha1"], destination)
        self.assertEqual("preserve", sentinel.read_text())

    def repack(self, transform):
        index = json.loads((self.bundle / "index.json").read_text())
        packed = b"".join(base64.b64decode((self.bundle / part["path"]).read_bytes())
                          for part in index["parts"])
        buffer = io.BytesIO()
        with tarfile.open(fileobj=io.BytesIO(gzip.decompress(packed)), mode="r:") as source:
            members = [(member, source.extractfile(member).read()) for member in source]
        with tarfile.open(fileobj=buffer, mode="w", format=tarfile.USTAR_FORMAT) as target:
            for member, raw in transform(members):
                target.addfile(member, io.BytesIO(raw) if member.isreg() else None)
        packed = gzip.compress(buffer.getvalue(), mtime=0)
        self.assertLessEqual(len(packed), bootstrap.PART_BYTES)
        text = base64.b64encode(packed) + b"\n"
        name = index["parts"][0]["path"]
        (self.bundle / name).write_bytes(text)
        index.update(archive_bytes=len(packed), archive_sha256=bootstrap.sha256(packed),
                     parts=[{"path": name, "decoded_bytes": len(packed), "sha256": bootstrap.sha256(packed),
                             "text_bytes": len(text), "git_blob_sha1": bootstrap.git_blob(text)}])
        raw = bootstrap.encoded(index)
        (self.bundle / "index.json").write_bytes(raw)
        return bootstrap.git_blob(raw)

    def test_tar_link_traversal_or_extra_member_is_refused_before_writes(self):
        self.prepare()
        original = {p.name: p.read_bytes() for p in self.bundle.iterdir()}
        for kind in ("symlink", "escape", "extra"):
            for name, raw in original.items():
                (self.bundle / name).write_bytes(raw)
            def alter(members):
                member, raw = members[0]
                if kind == "symlink":
                    member.type = tarfile.SYMTYPE
                    member.linkname = "/tmp/elsewhere"
                    member.size = 0
                elif kind == "escape":
                    member.name = "../escape.py"
                else:
                    # Keep the declared tar size so this exercises duplicate
                    # membership rather than the earlier expansion bound.
                    members[-1] = (member, raw)
                return members
            pinned = self.repack(alter)
            destination = self.root / ("bad-" + kind)
            with self.subTest(kind=kind), self.assertRaisesRegex(ValueError, "unexpected, duplicate or nonregular"):
                bootstrap.restore(self.bundle, pinned, destination)
            self.assertFalse(destination.exists())

    def test_member_data_mismatch_is_refused_even_with_consistent_outer_hashes(self):
        self.prepare()
        def alter(members):
            member, raw = members[0]
            members[0] = (member, b"X" + raw[1:])
            return members
        pinned = self.repack(alter)
        with self.assertRaisesRegex(ValueError, "source bytes differ"):
            bootstrap.restore(self.bundle, pinned, self.root / "changed-source")
        self.assertFalse((self.root / "changed-source").exists())


if __name__ == "__main__":
    unittest.main()
