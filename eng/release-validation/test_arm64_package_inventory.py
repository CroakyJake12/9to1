#!/usr/bin/env python3
"""Unit tests for eng/release-validation/arm64_package_inventory.py."""

import json
import struct
import tempfile
import unittest
from pathlib import Path

import arm64_package_inventory as inv


def write_games_manifest(root: Path, rid: str) -> None:
    (root / "9to1-package-manifest.json").write_text(json.dumps({
        "schema": 1, "runtime_identifier": rid, "games_engine": None,
        "games": {"engine": "UE6", "provisioning": "external"}
    }))


def write_fake_elf(path: Path, machine: int) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    # Minimal 20-byte little-endian 64-bit ELF header with specified e_machine
    hdr = bytearray(20)
    hdr[0:4] = b"\x7fELF"
    hdr[4] = 2  # 64-bit
    hdr[5] = 1  # little-endian
    hdr[6] = 1  # ELF version
    struct.pack_into("<H", hdr, 16, 3)  # ET_DYN
    struct.pack_into("<H", hdr, 18, machine)
    path.write_bytes(bytes(hdr))


class Arm64PackageInventoryTests(unittest.TestCase):
    def test_plain_desktop_publish_is_rejected_and_flagged(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for core in ["Haven", "libSkiaSharp.so", "libHarfBuzzSharp.so", "libe_sqlite3.so", "libonnxruntime.so"]:
                write_fake_elf(root / core, 183)
            report = inv.audit_package(root, "linux-arm64")
            self.assertFalse(report["releaseAccepted"])
            self.assertTrue(report["plainDesktopPublishDetected"])
            self.assertEqual(
                report["verdict"],
                "REJECTED_PLAIN_DESKTOP_PUBLISH_MISSING_PLATFORM_AND_DONOR_ARTIFACTS",
            )
            by_name = {c["name"]: c for c in report["checks"]}
            self.assertEqual(by_name["Haven"]["status"], "ok")
            self.assertEqual(by_name["home-root-launcher"]["status"], "missing")
            self.assertEqual(by_name["libcakeos_canvas_rnote_poc.so"]["status"], "missing")
            self.assertEqual(by_name["games-editor"]["status"], "missing")

    def test_x86_64_rnote_binary_in_arm64_package_is_rejected_as_wrong_architecture(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for core in [
                "Haven",
                "home-root-launcher",
                "libSkiaSharp.so",
                "libHarfBuzzSharp.so",
                "libe_sqlite3.so",
                "libonnxruntime.so",
            ]:
                write_fake_elf(root / core, 183)
            write_games_manifest(root, "linux-arm64")
            # Wrong architecture: x86-64 (62) instead of AArch64 (183)
            write_fake_elf(root / "libcakeos_canvas_rnote_poc.so", 62)

            report = inv.audit_package(root, "linux-arm64")
            self.assertFalse(report["releaseAccepted"])
            by_name = {c["name"]: c for c in report["checks"]}
            self.assertEqual(by_name["libcakeos_canvas_rnote_poc.so"]["status"], "wrong_architecture")
            self.assertEqual(by_name["libcakeos_canvas_rnote_poc.so"]["detected_machine"], "x86-64")
            self.assertEqual(report["foreignElfCount"], 1)

    def test_complete_aarch64_platform_package_is_accepted(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for core in [
                "Haven",
                "home-root-launcher",
                "libSkiaSharp.so",
                "libHarfBuzzSharp.so",
                "libe_sqlite3.so",
                "libonnxruntime.so",
                "libcakeos_canvas_rnote_poc.so",
            ]:
                write_fake_elf(root / core, 183)
            write_games_manifest(root, "linux-arm64")

            report = inv.audit_package(root, "linux-arm64")
            self.assertTrue(report["releaseAccepted"])
            self.assertFalse(report["plainDesktopPublishDetected"])
            self.assertEqual(report["verdict"], "RELEASE_ACCEPTED")
            self.assertEqual(report["requiredFailureCount"], 0)
            self.assertEqual(report["foreignElfCount"], 0)


    def test_games_editor_contract_rejects_other_abis_and_embedded_engines(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_games_manifest(root, "linux-arm64")
            self.assertEqual(inv._check_games_editor(root, "linux-arm64").status, "ok")
            self.assertEqual(inv._check_games_editor(root, "linux-x64").status, "invalid")
            write_fake_elf(root / "engines/extra/editor", 183)
            self.assertEqual(inv._check_games_editor(root, "linux-arm64").status, "invalid")

    def test_mixed_arch_copies_of_required_artifact_are_rejected(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for core in [
                "Haven",
                "home-root-launcher",
                "libSkiaSharp.so",
                "libHarfBuzzSharp.so",
                "libe_sqlite3.so",
                "libonnxruntime.so",
            ]:
                write_fake_elf(root / core, 183)
            write_games_manifest(root, "linux-arm64")
            # Correct copy present, but a foreign copy of the same required
            # artifact is also bundled: the check must not pass on "any match".
            write_fake_elf(root / "libcakeos_canvas_rnote_poc.so", 183)
            write_fake_elf(root / "vendor/libcakeos_canvas_rnote_poc.so", 62)

            report = inv.audit_package(root, "linux-arm64")
            self.assertFalse(report["releaseAccepted"])
            self.assertTrue(report["foreignElfPresent"])
            by_name = {c["name"]: c for c in report["checks"]}
            self.assertEqual(by_name["libcakeos_canvas_rnote_poc.so"]["status"], "wrong_architecture")

    def test_stray_foreign_elf_rejects_otherwise_complete_package(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for core in [
                "Haven",
                "home-root-launcher",
                "libSkiaSharp.so",
                "libHarfBuzzSharp.so",
                "libe_sqlite3.so",
                "libonnxruntime.so",
                "libcakeos_canvas_rnote_poc.so",
            ]:
                write_fake_elf(root / core, 183)
            write_games_manifest(root, "linux-arm64")
            write_fake_elf(root / "tools/x86-helper", 62)

            report = inv.audit_package(root, "linux-arm64")
            self.assertFalse(report["releaseAccepted"])
            self.assertEqual(report["verdict"], "REJECTED_FOREIGN_ARCHITECTURE_ELFS_PRESENT")
            self.assertEqual(report["requiredFailureCount"], 0)
            self.assertEqual(report["foreignElfCount"], 1)


    def test_prune_foreign_runtimes_removes_only_foreign_rid_elves(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_fake_elf(root / "runtimes/linux-arm64/libtarget.so", 183)
            write_fake_elf(root / "runtimes/linux-x64/libforeign.so", 62)
            write_fake_elf(root / "runtimes/linux-arm/libforeign32.so", 40)
            write_fake_elf(root / "tools/Haven.Updater/runtimes/noavx/linux-x64/libforeign.so", 62)
            (root / "runtimes/linux-x64/README.txt").parent.mkdir(parents=True, exist_ok=True)
            (root / "runtimes/linux-x64/README.txt").write_text("keep: not an ELF")

            removed = inv.prune_foreign_runtimes(root, "linux-arm64")

            self.assertEqual(
                removed,
                [
                    "runtimes/linux-arm/libforeign32.so",
                    "runtimes/linux-x64/libforeign.so",
                    "tools/Haven.Updater/runtimes/noavx/linux-x64/libforeign.so",
                ],
            )
            self.assertTrue((root / "runtimes/linux-arm64/libtarget.so").exists())
            self.assertTrue((root / "runtimes/linux-x64/README.txt").exists())


def write_bundled_chromium(root: Path, tamper: bool = False) -> None:
    import hashlib
    import json
    import os
    engine = root / "engines" / "chromium"
    binary = engine / "chrome-linux64" / "chrome"
    write_fake_elf(binary, 62)
    os.chmod(binary, 0o755)
    data = binary.read_bytes()
    if tamper:
        data = data + b"x"
        binary.write_bytes(data)
        os.chmod(binary, 0o755)
    sandbox = engine / "chrome-linux64" / "chrome-sandbox"
    write_fake_elf(sandbox, 62)
    os.chmod(sandbox, 0o4755)
    sandbox_data = sandbox.read_bytes()
    entries = [{
        "path": "chrome-linux64/chrome",
        "bytes": len(data) if not tamper else len(data) - 1,
        "sha256": hashlib.sha256(data if not tamper else data[:-1]).hexdigest(),
    }]
    if not tamper or True:
        entries.append({
            "path": "chrome-linux64/chrome-sandbox",
            "bytes": len(sandbox_data),
            "sha256": hashlib.sha256(sandbox_data).hexdigest(),
        })
    manifest = {
        "schema": "9to1.chromium-explicit-runtime/v1",
        "platform": "linux-x64",
        "binary": "chrome-linux64/chrome",
        "files": entries,
    }
    (engine / "runtime-manifest.json").write_text(json.dumps(manifest))


def write_complete_x64_core(root: Path) -> None:
    write_games_manifest(root, "linux-x64")
    for core in [
        "Haven",
        "home-root-launcher",
        "libSkiaSharp.so",
        "libHarfBuzzSharp.so",
        "libe_sqlite3.so",
        "libonnxruntime.so",
        "libcakeos_canvas_rnote_poc.so",
    ]:
        write_fake_elf(root / core, 62)


class BundledChromiumInventoryTests(unittest.TestCase):
    def test_x64_package_without_chromium_bundle_is_rejected(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_complete_x64_core(root)
            report = inv.audit_package(root, "linux-x64")
            self.assertFalse(report["releaseAccepted"])
            by_name = {c["name"]: c for c in report["checks"]}
            self.assertEqual(by_name["engines/chromium"]["status"], "directory_missing")
            self.assertTrue(by_name["engines/chromium"]["required_for_release"])

    def test_x64_package_with_verified_chromium_bundle_is_accepted(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_complete_x64_core(root)
            write_bundled_chromium(root)
            report = inv.audit_package(root, "linux-x64")
            self.assertTrue(report["releaseAccepted"], report)
            by_name = {c["name"]: c for c in report["checks"]}
            self.assertEqual(by_name["engines/chromium"]["status"], "ok")

    def test_x64_package_without_sandbox_helper_is_rejected(self) -> None:
        import hashlib
        import json
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_complete_x64_core(root)
            write_bundled_chromium(root)
            engine = root / "engines" / "chromium"
            manifest = json.loads((engine / "runtime-manifest.json").read_text())
            manifest["files"] = [f for f in manifest["files"] if not f["path"].endswith("chrome-sandbox")]
            (engine / "runtime-manifest.json").write_text(json.dumps(manifest))
            (engine / "chrome-linux64" / "chrome-sandbox").unlink()
            report = inv.audit_package(root, "linux-x64")
            self.assertFalse(report["releaseAccepted"])
            by_name = {c["name"]: c for c in report["checks"]}
            self.assertIn("chrome-sandbox", by_name["engines/chromium"]["remediation"])

    def test_x64_package_with_tampered_chromium_bundle_is_rejected(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_complete_x64_core(root)
            write_bundled_chromium(root, tamper=True)
            report = inv.audit_package(root, "linux-x64")
            self.assertFalse(report["releaseAccepted"])
            by_name = {c["name"]: c for c in report["checks"]}
            self.assertEqual(by_name["engines/chromium"]["status"], "missing")
            self.assertIn("verification failed", by_name["engines/chromium"]["remediation"])


if __name__ == "__main__":
    unittest.main()
