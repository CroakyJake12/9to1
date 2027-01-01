"""Exercise the packaging boundary with disposable files, without running Haven."""
import hashlib
import io
import json
import os
import runpy
import shutil
from pathlib import Path
import subprocess
import sys
import tarfile
import tempfile
import unittest

SCRIPT = Path(__file__).with_name("build-deb.py")


class HavenDeb(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="haven deb ")
        self.addCleanup(temp.cleanup)
        self.work = Path(temp.name)
        self.root = self.work / "publish"
        self.root.mkdir()
        self.output = self.work / "result.deb"
        self.host = self.root / "Haven"
        # Use the host's native ELF toolchain. Neither fixture is ever executed.
        subprocess.run(["cc", "-x", "c", "-", "-o", self.host], check=True,
                       input=b'const char entry[] = "Haven.dll"; int main(void) {return 0;}')
        self.lib = self.root / "libcakeos_canvas_rnote_poc.so"
        subprocess.run(["cc", "-x", "c", "-shared", "-fPIC", "-", "-o", self.lib],
                       check=True, input=b"int fixture;")
        machine = int.from_bytes(self.host.read_bytes()[18:20], "little")
        rid, self.arch = {62: ("linux-x64", "amd64"), 183: ("linux-arm64", "arm64")}[machine]
        self.manifest = {"schema": 1, "runtime_identifier": rid, "target_framework": "net10.0",
                         "source_revision": "a" * 40, "self_contained": False,
                         "apphost": {"path": "Haven", "elf_machine": machine}}
        self.framework = {"name": "Microsoft.NETCore.App", "version": "10.0.0"}
        self.save("9to1-package-manifest.json", self.manifest)
        self.save("Haven.runtimeconfig.json", {"runtimeOptions": {"tfm": "net10.0", "framework": self.framework}})
        self.save("Haven.deps.json", {"runtimeTarget": {"name": f".NETCoreApp,Version=v10.0/{rid}"}})
        for name in ("Haven.dll", "HavenOS.Spaces.dll"):
            (self.root / name).write_bytes(b"Packaging fixture only")
        self.docs = self.root / "docs/canvas-native"
        self.docs.mkdir(parents=True)
        for name in ("LICENSE-GPL-3.0-or-later.txt", "PROVENANCE.md"):
            (self.docs / name).write_text("Fixture only")
        self.stage = {"schema": "9to1.canvas-linux-stage/v1", "rid": rid, "staged_for_head": "a" * 40,
                      "library": {"bytes": self.lib.stat().st_size, "sha256": hashlib.sha256(self.lib.read_bytes()).hexdigest()},
                      "build_receipt": {"bytes": 10, "sha256": "b" * 64},
                      "corresponding_source": {"bytes": 100, "sha256": "c" * 64}}
        self.record = self.docs / "native-stage.json"
        self.save(self.record, self.stage)
        self.boards = self.root / "Tools/Boards"
        self.office = self.root / "Tools/Office"
        if self.arch == "amd64":
            # Tiny fixture workers exercise receipt checks without running them.
            scripts = SCRIPT.resolve().parents[1] / "eng/development"
            builder = runpy.run_path(str(scripts / "build_boards_linux_x64.py"))
            self.boards.mkdir(parents=True)
            shutil.copy(self.host, self.boards / "nine-boards")
            for name in ("AppFlowy-LICENSE", "THIRD-PARTY.md", "Cargo.lock"):
                (self.boards / name).write_text("Fixture only")
            self.save(self.boards / "source-build.json", {
                "target": builder["TARGET"], "upstream": builder["REVISION"], "client": builder["CLIENT_REVISION"],
                "inputs": builder["inputs"](), "outputs": builder["outputs"](self.boards),
            })
            producer = runpy.run_path(str(scripts / "build_office_linux_x64.py"))
            program = self.office / "engine/program"
            program.mkdir(parents=True)
            shutil.copy(self.host, self.office / "nine-office")
            for name in ("libmergedlo.so", "libuno_sal.so.3"):
                shutil.copy(self.lib, program / name)
            for name in ("LICENSE", "NOTICE", "program/versionrc"):
                (self.office / "engine" / name).write_text("Fixture only")
            self.save(self.office / producer["RECEIPT"], {
                "upstream": producer["REVISION"], "inputs": producer["inputs"](),
                "archives": producer["ARCHIVES"], "outputs": producer["inventory"](self.office),
            })
        self.host.chmod(0o700)
        (self.root / "Haven.dll").chmod(0o600)

    def save(self, name, obj):
        (self.root / name).write_text(json.dumps(obj))

    def build(self, output=None, version="0.1.0~local1"):
        return subprocess.run([sys.executable, SCRIPT, "--publish-dir", self.root, "--version", version,
                               "--output", output or self.output], capture_output=True, text=True,
                              env={**os.environ, "SOURCE_DATE_EPOCH": "1700000000"}, umask=0o077)

    def refuse(self, expected, **kwargs):
        result = self.build(**kwargs)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn(expected, result.stderr)
        self.assertFalse(self.output.exists())
        self.assertFalse(list(self.work.glob(".haven-deb-*")))

    def test_reproducible_framework_dependent_archive(self):
        result = self.build()
        self.assertEqual(result.returncode, 0, result.stderr)
        for path in self.root.iterdir():
            os.utime(path, (1234567890, 1234567890))
        other = self.work / "again.deb"
        result = self.build(output=other)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.output.read_bytes(), other.read_bytes())
        self.assertIn(hashlib.sha256(other.read_bytes()).hexdigest(), result.stdout)
        control = subprocess.check_output(["dpkg-deb", "-f", self.output], text=True)
        self.assertIn("Package: haven\n", control)
        self.assertIn(f"Architecture: {self.arch}\n", control)
        self.assertIn("dotnet-runtime-10.0 (>= 10.0.0)", control)
        if self.arch == "amd64":
            for dependency in ("libnss3", "libnspr4", "libcups2t64 | libcups2", "libavahi-client3",
                               "libmp3lame0", "libvpx9"):
                self.assertIn(dependency, control)
        archive = subprocess.check_output(["dpkg-deb", "--fsys-tarfile", self.output])
        with tarfile.open(fileobj=io.BytesIO(archive)) as contents:
            for member in contents:
                self.assertEqual((member.uid, member.gid), (0, 0))
                self.assertTrue(member.isfile() or member.isdir())
                self.assertIn(member.mode, (0o755, 0o644))
        extracted = self.work / "extracted"
        subprocess.run(["dpkg-deb", "-R", self.output, extracted], check=True)
        self.assertEqual([p.name for p in (extracted / "DEBIAN").iterdir()], ["control"])
        self.assertEqual((extracted / "usr/lib/haven/Haven").read_bytes(), self.host.read_bytes())
        self.assertEqual((extracted / "usr/lib/haven/Haven").stat().st_mode & 0o777, 0o755)
        self.assertEqual((extracted / "usr/lib/haven/Haven.dll").stat().st_mode & 0o777, 0o644)
        self.assertTrue(os.access(extracted / "usr/bin/haven", os.X_OK))
        self.assertTrue((extracted / "usr/share/icons/hicolor/192x192/apps/haven.png").is_file())
        subprocess.run(["desktop-file-validate", extracted / "usr/share/applications/haven.desktop"], check=True)
        subprocess.run(["sha256sum", "--strict", "--quiet", "-c", "usr/share/doc/haven/SHA256SUMS"],
                       cwd=extracted, check=True)
        self.assertNotEqual(self.build().returncode, 0)
        self.assertEqual(self.output.read_bytes(), other.read_bytes())

    def test_changed_native_bytes_revision_and_incomplete_notices_are_refused(self):
        self.save(self.record, {**self.stage, "staged_for_head": "d" * 40})
        self.refuse("stage receipt")
        self.save(self.record, {**self.stage, "corresponding_source": {}})
        self.refuse("corresponding_source")
        self.save(self.record, self.stage)
        notice = self.docs / "PROVENANCE.md"
        notice.write_bytes(b"")
        self.refuse("Empty Canvas notice")
        notice.write_text("Fixture")
        original = self.lib.read_bytes()
        self.lib.write_bytes(original[:-1] + bytes([original[-1] ^ 1]))
        self.refuse("stage receipt")

    def test_unqualified_or_changed_boards_worker_is_refused(self):
        if self.arch != "amd64":
            self.boards.mkdir(parents=True)
            self.refuse("on x64 only")
            return
        (self.boards / "nine-boards").chmod(0o644)
        self.refuse("not executable")
        (self.boards / "nine-boards").chmod(0o755)
        (self.boards / "Cargo.lock").write_text("Changed")
        self.refuse("Boards files or revision")
        shutil.rmtree(self.boards)
        self.refuse("source-build.json")

    def test_unqualified_or_changed_office_worker_is_refused(self):
        if self.arch != "amd64":
            self.office.mkdir(parents=True)
            self.refuse("on x64 only")
            return
        worker = self.office / "nine-office"
        worker.chmod(0o644)
        self.refuse("Office worker package differs")
        worker.chmod(0o755)
        (self.office / "engine/NOTICE").unlink()
        self.refuse("Office worker package differs")
        shutil.rmtree(self.office)
        self.refuse("source-build.json")

    def test_self_contained_requires_runtime_and_matching_manifest(self):
        self.manifest.update(self_contained=True, browser_engine=None, games_engine=None,
                             games={"engine": "UE6", "provisioning": "external"})
        self.save("9to1-package-manifest.json", self.manifest)
        self.refuse("self-contained status")
        self.save("Haven.runtimeconfig.json", {"runtimeOptions": {"tfm": "net10.0",
                                                                "includedFrameworks": [self.framework]}})
        self.refuse("libcoreclr.so")
        for lib in ("libcoreclr.so", "libhostfxr.so", "libhostpolicy.so"):
            (self.root / lib).write_bytes(self.lib.read_bytes())
        (self.root / "System.Private.CoreLib.dll").write_bytes(b"Fixture")
        result = self.build()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertNotIn("dotnet-runtime", subprocess.check_output(["dpkg-deb", "-f", self.output], text=True))

    def test_unsafe_paths_permissions_and_metadata(self):
        for version in ("1.0\nDepends: injected", "1/../other", "1.0-"):
            self.refuse("failed", version=version)
        alias = self.work / "alias"
        alias.symlink_to(self.root)
        self.refuse("outside the publish", output=alias / "nested/result.deb")
        self.assertFalse((self.root / "nested").exists())
        link = self.root / "nested"
        link.symlink_to(self.work)
        self.refuse("Link or special file")
        link.unlink()
        os.mkfifo(link)
        self.refuse("Link or special file")
        link.unlink()
        self.host.chmod(0o4755)
        self.refuse("Special permission bits")
        self.host.chmod(0o644)
        self.refuse("executable apphost")

    def test_incomplete_or_ambiguous_publish(self):
        manifest = self.root / "9to1-package-manifest.json"
        manifest.unlink()
        self.refuse("9to1-package-manifest.json")
        manifest.write_text('{"schema": 1, "schema": 2}')
        self.refuse("Duplicate metadata field")
        for field, value, diagnostic in (
            ("browser_engine", {"path": "browser"}, "separate Browse"),
            ("games_engine", {"path": "editor"}, "Bundled Games"),
            ("games", {"engine": "UE6", "provisioning": "bundled"}, "external UE6"),
            ("games", {"engine": "other", "provisioning": "external"}, "external UE6"),
        ):
            self.save(manifest.name, {**self.manifest, field: value})
            self.refuse(diagnostic)
        self.save(manifest.name, self.manifest)
        (self.root / "engines").mkdir()
        self.refuse("separately")
        (self.root / "engines").rmdir()
        (self.root / "libcoreclr.so").write_bytes(self.lib.read_bytes())
        self.refuse("Unexpected private .NET runtime")

    def test_target_mismatch(self):
        raw = self.host.read_bytes()
        self.host.write_bytes(raw[:18] + b"\0\0" + raw[20:])
        self.refuse("wrong-architecture")
        self.host.write_bytes(raw)
        self.save("Haven.deps.json", {"runtimeTarget": {"name": ".NETCoreApp,Version=v10.0/win-x64"}})
        self.refuse("Dependency target")


if __name__ == "__main__":
    unittest.main()
