import gzip
import hashlib
import io
import json
import sqlite3
import tempfile
import unittest
from pathlib import Path

from backup_evidence import EvidenceRefused, verify_archive, CHECKS


def digest(data):
    return hashlib.sha256(data).hexdigest()


class BackupEvidenceTests(unittest.TestCase):
    def setUp(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / 'fixture.sqlite3'
            db = sqlite3.connect(path)
            db.execute('CREATE TABLE runs(id TEXT PRIMARY KEY)')
            db.execute("INSERT INTO runs VALUES ('fixture')")
            db.commit()
            db.close()
            self.image = path.read_bytes()
        self.archive = gzip.compress(self.image, mtime=0)
        self.receipt = {
            'schema': 'dulche-compressed-maintenance-backup-v1',
            'verification_complete': True, 'automatic_restore': False,
            'source_consistency': 'sqlite-read-transaction-and-backup',
            'checks': dict.fromkeys(CHECKS, True),
            'archive': {'name': 'state.sqlite3.gz', 'format': 'gzip',
                        'bytes': len(self.archive), 'sha256': digest(self.archive)},
            'snapshot': {'journal_mode': 'delete', 'bytes': len(self.image),
                         'sha256': digest(self.image)},
            'runs': {'count': 1, 'sha256': 'a' * 64,
                     'encoding': 'sorted-utf8-u64be-length-v1'},
        }

    def verify(self, *, archive=None, raw=None, pin=None, check=lambda: None):
        raw = json.dumps(self.receipt).encode() if raw is None else raw
        return verify_archive(raw, io.BytesIO(self.archive if archive is None else archive),
                              digest(raw) if pin is None else pin, check=check)

    def test_exact_bytes_do_not_qualify_restore(self):
        result = self.verify()
        self.assertTrue(result['archive_bytes_verified'] and result['snapshot_bytes_verified'])
        for key in ('sqlite_integrity_rechecked', 'run_inventory_rechecked',
                    'application_restore_verified', 'restore_authorized'):
            self.assertIs(result[key], False)

    def test_receipt_pin_mismatch(self):
        with self.assertRaisesRegex(EvidenceRefused, 'Receipt digest'):
            self.verify(pin='0' * 64)

    def test_duplicate_receipt_fields(self):
        with self.assertRaisesRegex(EvidenceRefused, 'Duplicate'):
            self.verify(raw=b'{"schema":1,"schema":2}')

    def test_nonliteral_check_is_refused(self):
        self.receipt['checks']['exact_run_inventory'] = 1
        with self.assertRaisesRegex(EvidenceRefused, 'Missing recorded'):
            self.verify()

    def test_truncated_or_appended_archive_refused(self):
        for data in (self.archive[:-2], self.archive + b'\0'):
            with self.subTest(length=len(data)), self.assertRaises(EvidenceRefused):
                self.verify(archive=data)

    def test_wrong_archive_digest_even_when_snapshot_matches(self):
        self.receipt['archive']['sha256'] = '0' * 64
        with self.assertRaisesRegex(EvidenceRefused, 'Archive identity'):
            self.verify()

    def test_oversized_expanded_image_refused(self):
        self.receipt['snapshot']['bytes'] -= 1
        with self.assertRaisesRegex(EvidenceRefused, 'Expanded image exceeds'):
            self.verify()

    def test_guard_loss_propagates(self):
        calls = 0
        def check():
            nonlocal calls
            calls += 1
            if calls == 4:
                raise RuntimeError('fixture guard lost')
        with self.assertRaisesRegex(RuntimeError, 'fixture guard lost'):
            self.verify(check=check)


if __name__ == '__main__':
    unittest.main()
