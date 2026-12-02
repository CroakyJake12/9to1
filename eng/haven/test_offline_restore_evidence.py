import gzip
import hashlib
import io
import json
import os
import sqlite3
import struct
import tempfile
import unittest
from unittest.mock import patch
from pathlib import Path

from backup_evidence import CHECKS, EvidenceRefused
from offline_restore_evidence import verify_offline_candidate


def sha(data):
    return hashlib.sha256(data).hexdigest()


class OfflineRestoreTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.path = Path(self.directory.name) / 'state.sqlite3'
        with sqlite3.connect(self.path) as db:
            db.execute('CREATE TABLE runs(id TEXT PRIMARY KEY)')
            db.executemany('INSERT INTO runs VALUES (?)', [('z',), ('a',), ('é',)])
        db.close()
        self.path.chmod(0o600)
        self.fd = os.open(self.directory.name, os.O_RDONLY | os.O_DIRECTORY)
        self.addCleanup(os.close, self.fd)
        self.pin_image()

    def pin_image(self):
        self.image = self.path.read_bytes()
        self.archive = gzip.compress(self.image, mtime=0)
        inventory = hashlib.sha256(b'9to1-runs-inventory-v1\0')
        for item in ('a', 'z', 'é'):
            raw = item.encode()
            inventory.update(struct.pack('>Q', len(raw)) + raw)
        self.receipt = {'schema': 'dulche-compressed-maintenance-backup-v1',
                        'verification_complete': True, 'automatic_restore': False,
                        'source_consistency': 'sqlite-read-transaction-and-backup',
                        'checks': dict.fromkeys(CHECKS, True),
                        'archive': {'name': 'state.sqlite3.gz', 'format': 'gzip',
                                    'bytes': len(self.archive), 'sha256': sha(self.archive)},
                        'snapshot': {'journal_mode': 'delete', 'bytes': len(self.image),
                                     'sha256': sha(self.image)},
                        'runs': {'count': 3, 'sha256': inventory.hexdigest(),
                                 'encoding': 'sorted-utf8-u64be-length-v1'}}

    def verify(self, check=lambda: None):
        receipt = json.dumps(self.receipt).encode()
        return verify_offline_candidate(receipt, io.BytesIO(self.archive), sha(receipt),
                                        self.fd, check=check)

    def test_exact_candidate_checks_integrity_inventory_but_not_activation(self):
        before = self.path.stat()
        result = self.verify()
        for key in ('candidate_bytes_verified', 'sqlite_integrity_rechecked', 'run_inventory_rechecked'):
            self.assertIs(result[key], True)
        for key in ('application_restore_verified', 'restore_authorized',
                    'schema_compatibility_verified', 'post_snapshot_effects_reconciled'):
            self.assertIs(result[key], False)
        self.assertEqual(self.path.read_bytes(), self.image)
        self.assertEqual(self.path.stat().st_mtime_ns, before.st_mtime_ns)
        self.assertEqual(list(self.path.parent.iterdir()), [self.path])

    def test_candidate_hash_mismatch(self):
        changed = bytearray(self.image)
        changed[-1] ^= 1
        self.path.write_bytes(changed)
        with self.assertRaisesRegex(EvidenceRefused, 'Candidate digest'):
            self.verify()

    def test_inventory_mismatch(self):
        self.receipt['runs']['sha256'] = '0' * 64
        with self.assertRaisesRegex(EvidenceRefused, 'run inventory differs'):
            self.verify()

    def test_sidecar_even_dangling_symlink_refused(self):
        for suffix in ('-wal', '-shm', '-journal'):
            sidecar = Path(str(self.path) + suffix)
            sidecar.symlink_to(self.path.parent / 'missing')
            with self.subTest(suffix=suffix), self.assertRaisesRegex(EvidenceRefused, 'sidecars'):
                self.verify()
            sidecar.unlink()

    def test_symlink_and_hardlink_refused(self):
        target = self.path.with_name('other.sqlite3')
        self.path.rename(target)
        self.path.symlink_to(target)
        with self.assertRaisesRegex(EvidenceRefused, 'ordinary offline'):
            self.verify()
        self.path.unlink()
        os.link(target, self.path)
        with self.assertRaisesRegex(EvidenceRefused, 'singly linked'):
            self.verify()

    def test_nonprivate_candidate_refused(self):
        self.path.chmod(0o644)
        with self.assertRaisesRegex(EvidenceRefused, 'private singly linked'):
            self.verify()

    def test_wal_header_not_misreported_as_standalone(self):
        changed = bytearray(self.image)
        changed[18:20] = b'\x02\x02'
        self.path.write_bytes(changed)
        self.pin_image()
        with self.assertRaisesRegex(EvidenceRefused, 'standalone rollback-journal'):
            self.verify()

    def test_matching_corrupt_image_is_not_integrity_evidence(self):
        changed = bytearray(self.image)
        changed[4096] = 0
        self.path.write_bytes(changed)
        self.pin_image()
        with self.assertRaisesRegex(EvidenceRefused, 'SQLite'):
            self.verify()

    def test_guard_loss_propagates(self):
        calls = 0
        def check():
            nonlocal calls
            calls += 1
            if calls == 10:
                raise RuntimeError('guard lost')
        with self.assertRaisesRegex(RuntimeError, 'guard lost'):
            self.verify(check)

    def test_replacement_with_equal_bytes_is_refused(self):
        original_pread = os.pread
        replaced = False
        def pread(fd, size, offset):
            nonlocal replaced
            data = original_pread(fd, size, offset)
            if not replaced:
                replaced = True
                self.path.rename(self.path.with_name('old.sqlite3'))
                self.path.write_bytes(self.image)
                self.path.chmod(0o600)
            return data
        with patch('offline_restore_evidence.os.pread', side_effect=pread):
            with self.assertRaisesRegex(EvidenceRefused, 'Candidate identity changed'):
                self.verify()

    def test_nonprivate_directory_refused(self):
        self.path.parent.chmod(0o755)
        with self.assertRaisesRegex(EvidenceRefused, 'directory is not owner-private'):
            self.verify()

    def test_missing_runs_table_refused(self):
        with sqlite3.connect(self.path) as db:
            db.execute('DROP TABLE runs')
            db.execute('CREATE VIEW runs AS SELECT 1 AS id')
        db.close()
        self.pin_image()
        with self.assertRaisesRegex(EvidenceRefused, 'ordinary runs table'):
            self.verify()


if __name__ == '__main__':
    unittest.main()
