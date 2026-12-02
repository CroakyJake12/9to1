"""Local software fixtures only; no real models or training data."""
import hashlib
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from custody.artifacts import _open_regular
from alora.verified_reload import verify_open_shard


class VerifiedReloadTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.path = Path(self.tmp.name) / "shard.gguf"
        self.data = b"software fixture" * 100
        self.path.write_bytes(self.data)
        self.pin = hashlib.sha256(self.data).hexdigest()
        self.scope = {"boot": "test", "namespace": [1, 2], "mount_id": "3",
                      "filesystem": "ext4", "device": "8:1"}
        self.scope_patch = patch("alora.verified_reload._local_scope",
                                 return_value=self.scope)
        self.scope_patch.start()
        self.addCleanup(self.scope_patch.stop)

    def run_verify(self, **kw):
        args = dict(expected_sha256=self.pin, expected_size=len(self.data),
                    guard=lambda: None, trusted_local=True)
        args.update(kw)
        with _open_regular(self.path) as stream:
            return verify_open_shard(self.path, stream, **args)

    def prior(self, first):
        return {"prior_receipt": first["receipt"], "prior_sha256": first["receipt_sha256"]}

    def test_full_then_pinned_reuse(self):
        first = self.run_verify()
        self.assertEqual(first["bytes_hashed"], len(self.data))
        self.assertTrue(first["fresh_full_file_hash_verified"])
        later = self.run_verify(**self.prior(first))
        self.assertEqual(later["bytes_hashed"], 0)
        self.assertFalse(later["fresh_full_file_hash_verified"])
        self.assertEqual(later["receipt"], first["receipt"])

    def test_mtime_restored_content_mutation_refuses(self):
        first = self.run_verify()
        info = self.path.stat()
        self.path.write_bytes(b"!" + self.data[1:])
        os.utime(self.path, ns=(info.st_atime_ns, info.st_mtime_ns))
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            self.run_verify(**self.prior(first))

    def test_replaced_inode_same_bytes_rehashes(self):
        first = self.run_verify()
        replacement = self.path.with_name("replacement")
        replacement.write_bytes(self.data)
        os.replace(replacement, self.path)
        later = self.run_verify(**self.prior(first))
        self.assertEqual(later["bytes_hashed"], len(self.data))
        self.assertNotEqual(later["receipt"], first["receipt"])

    def test_new_boot_or_mount_rehashes(self):
        first = self.run_verify()
        for scope in ({**self.scope, "boot": "different"},
                      {**self.scope, "mount_id": "different"}, None):
            with self.subTest(scope=scope), patch("alora.verified_reload._local_scope", return_value=scope):
                self.assertEqual(self.run_verify(**self.prior(first))["bytes_hashed"], len(self.data))

    def test_untrusted_or_missing_proof_rehashes(self):
        first = self.run_verify()
        for kw in ({"trusted_local": False},
                   {"prior_sha256": "0" * 64},
                   {"prior_receipt": b"corrupt"},
                   {"prior_sha256": None}):
            with self.subTest(kw=kw):
                self.assertEqual(self.run_verify(**{**self.prior(first), **kw})["bytes_hashed"], len(self.data))

    def test_guard_revocation_prevents_even_receipt_reuse(self):
        first = self.run_verify()
        with self.assertRaisesRegex(RuntimeError, "withdrawn"):
            self.run_verify(**self.prior(first), guard=lambda: False)

    def test_mutation_during_guarded_hash_refuses(self):
        count = 0
        def guard():
            nonlocal count
            count += 1
            if count == 3:
                self.path.write_bytes(b"!" + self.data[1:])
        with self.assertRaisesRegex(ValueError, "identity changed"):
            self.run_verify(guard=guard)

    def test_actual_descriptor_path_replacement_refuses(self):
        with _open_regular(self.path) as stream:
            replacement = self.path.with_name("replacement")
            replacement.write_bytes(self.data)
            os.replace(replacement, self.path)
            with self.assertRaises(ValueError):
                verify_open_shard(self.path, stream, expected_sha256=self.pin,
                                  expected_size=len(self.data), guard=lambda: None)

    def test_symlink_hardlink_and_size_refused(self):
        with self.assertRaises(ValueError):
            self.run_verify(expected_size=len(self.data) + 1)
        alias = self.path.with_name("alias")
        os.link(self.path, alias)
        with self.assertRaises(ValueError):
            self.run_verify()
        alias.unlink()
        target = self.path.with_name("target")
        self.path.rename(target)
        self.path.symlink_to(target)
        with self.assertRaises(ValueError):
            self.run_verify()

    def test_actual_local_filesystem_reuse_or_conservative_fallback(self):
        self.scope_patch.stop()
        first = self.run_verify()
        second = self.run_verify(**self.prior(first))
        import json
        scope = json.loads(first["receipt"])["scope"]
        self.assertEqual(first["bytes_hashed"], len(self.data))
        self.assertEqual(second["bytes_hashed"], 0 if scope else len(self.data))
        print("Actual mount receipt: " + ("trusted local reuse" if scope else "full-hash fallback"))

    def test_stream_position_preserved(self):
        with _open_regular(self.path) as stream:
            stream.seek(7)
            verify_open_shard(self.path, stream, expected_sha256=self.pin,
                              expected_size=len(self.data), guard=lambda: None)
            self.assertEqual(stream.tell(), 7)


if __name__ == "__main__":
    unittest.main()
