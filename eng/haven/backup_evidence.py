"""Read-only re-verification of a retained maintenance-backup v1 archive.

The caller owns the private, stable archive descriptor and existing resource
and cancellation guard. This does not extract, open SQLite, or authorize a
restore. The receipt digest must come from independent retained evidence.
"""
import gzip
import hashlib
import json
import re
import zlib

# Existing maintenance_backup.py v1 format bounds, not new runtime limits.
MAX_RECEIPT = 1024**2
MAX_ARCHIVE = 512 * 1024**2
MAX_SNAPSHOT = 2 * 1024**3
CHUNK = 1024**2
CHECKS = ('snapshot_quick_check', 'roundtrip_integrity_check',
          'roundtrip_full_sha256', 'exact_run_inventory')


class EvidenceRefused(ValueError):
    pass


def _require(condition, reason):
    if not condition:
        raise EvidenceRefused(reason)


def _digest(value):
    return type(value) is str and re.fullmatch(r'[0-9a-f]{64}', value) is not None


def _unique(pairs):
    result = {}
    for key, value in pairs:
        _require(key not in result, 'Duplicate receipt field')
        result[key] = value
    return result


def _record(value, maximum):
    _require(type(value) is dict, 'Missing file identity')
    size = value.get('bytes')
    _require(type(size) is int and 0 < size <= maximum and
             _digest(value.get('sha256')), 'Invalid file identity')
    return size, value['sha256']


class _MeasuredReader:
    def __init__(self, stream, expected, check):
        self.stream, self.expected, self.check = stream, expected, check
        self.count, self.digest = 0, hashlib.sha256()

    def read(self, size=-1):
        self.check()
        # Read at most one extra byte to detect an oversized archive.
        remaining = self.expected - self.count + 1
        limit = min(remaining, CHUNK, size if size >= 0 else CHUNK)
        data = self.stream.read(limit)
        _require(type(data) is bytes and len(data) <= limit, 'Invalid archive read')
        self.count += len(data)
        _require(self.count <= self.expected, 'Archive exceeds pinned size')
        self.digest.update(data)
        return data


def verify_archive(receipt_bytes, archive_stream, expected_receipt_sha256, *, check):
    """Check exact receipt, compressed bytes and expanded bytes without writes.

    archive_stream must start at byte zero. check() must raise on loss of
    existing resource/custody/cancellation guards. Never pass a live DB.
    """
    check()
    _require(type(receipt_bytes) is bytes and 0 < len(receipt_bytes) <= MAX_RECEIPT,
             'Invalid receipt size')
    _require(_digest(expected_receipt_sha256) and
             hashlib.sha256(receipt_bytes).hexdigest() == expected_receipt_sha256,
             'Receipt digest mismatch')
    try:
        receipt = json.loads(receipt_bytes, object_pairs_hook=_unique)
    except (UnicodeError, json.JSONDecodeError, RecursionError) as exc:
        raise EvidenceRefused('Malformed receipt') from exc
    _require(type(receipt) is dict and receipt.get('schema') ==
             'dulche-compressed-maintenance-backup-v1' and
             receipt.get('verification_complete') is True and
             receipt.get('automatic_restore') is False and
             receipt.get('source_consistency') == 'sqlite-read-transaction-and-backup',
             'Receipt is not a completed v1 backup')
    checks = receipt.get('checks')
    _require(type(checks) is dict and all(checks.get(k) is True for k in CHECKS),
             'Missing recorded backup checks')
    archive, snapshot, runs = (receipt.get(k) for k in ('archive', 'snapshot', 'runs'))
    archive_size, archive_hash = _record(archive, MAX_ARCHIVE)
    snapshot_size, snapshot_hash = _record(snapshot, MAX_SNAPSHOT)
    _require(archive.get('name') == 'state.sqlite3.gz' and archive.get('format') == 'gzip'
             and snapshot.get('journal_mode') == 'delete', 'Unsupported backup format')
    _require(type(runs) is dict and type(runs.get('count')) is int and runs['count'] >= 0
             and _digest(runs.get('sha256')) and
             runs.get('encoding') == 'sorted-utf8-u64be-length-v1', 'Invalid run inventory')
    measured = _MeasuredReader(archive_stream, archive_size, check)
    expanded, digest = 0, hashlib.sha256()
    try:
        with gzip.GzipFile(fileobj=measured, mode='rb') as stream:
            while True:
                check()
                data = stream.read(min(CHUNK, snapshot_size - expanded + 1))
                if not data:
                    break
                expanded += len(data)
                _require(expanded <= snapshot_size, 'Expanded image exceeds pinned size')
                digest.update(data)
    except (EOFError, gzip.BadGzipFile, zlib.error) as exc:
        raise EvidenceRefused('Invalid compressed archive') from exc
    check()
    _require((measured.count, measured.digest.hexdigest()) == (archive_size, archive_hash),
             'Archive identity mismatch')
    _require((expanded, digest.hexdigest()) == (snapshot_size, snapshot_hash),
             'Expanded image identity mismatch')
    return {'archive_bytes_verified': True, 'snapshot_bytes_verified': True,
            'recorded_run_inventory': dict(runs), 'sqlite_integrity_rechecked': False,
            'run_inventory_rechecked': False, 'application_restore_verified': False,
            'restore_authorized': False}
