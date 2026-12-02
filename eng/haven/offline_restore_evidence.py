"""Read-only qualification of an already expanded, isolated backup candidate.

No extraction, promotion, live-state replacement, or task replay is performed.
The caller must establish exclusive offline custody and resource admission for
both the archive and candidate; check() must raise if either is lost.
"""
import hashlib
import json
import os
import sqlite3
import stat
import struct
from contextlib import closing

from backup_evidence import CHUNK, EvidenceRefused, verify_archive

NAME = 'state.sqlite3'
SIDECARS = tuple(NAME + suffix for suffix in ('-wal', '-shm', '-journal'))


def _require(condition, reason):
    if not condition:
        raise EvidenceRefused(reason)


def _identity(info):
    return (info.st_dev, info.st_ino, info.st_mode, info.st_uid, info.st_nlink,
            info.st_size, info.st_mtime_ns, info.st_ctime_ns)


def verify_offline_candidate(receipt_bytes, archive_stream, expected_receipt_sha256,
                             candidate_directory_fd, *, check):
    """Verify an existing standalone state.sqlite3 in an admitted private directory.

    The directory descriptor must belong to a NEW, exclusively held offline
    candidate, never a live state directory. The caller owns that descriptor
    and the stable archive stream. No writer may access the candidate during
    this call. Results are evidence only, not permission to activate it.
    """
    result = verify_archive(receipt_bytes, archive_stream, expected_receipt_sha256,
                            check=check)
    snapshot = json.loads(receipt_bytes)['snapshot']
    directory = os.fstat(candidate_directory_fd)
    _require(stat.S_ISDIR(directory.st_mode) and directory.st_uid == os.getuid()
             and not directory.st_mode & 0o077, 'Candidate directory is not owner-private')
    check()
    try:
        fd = os.open(NAME, os.O_RDONLY | os.O_NOFOLLOW | os.O_CLOEXEC | os.O_NONBLOCK,
                     dir_fd=candidate_directory_fd)
    except OSError as exc:
        raise EvidenceRefused('Cannot open an ordinary offline candidate') from exc
    try:
        info = os.fstat(fd)
        _require(stat.S_ISREG(info.st_mode) and info.st_uid == os.getuid()
                 and info.st_nlink == 1 and not info.st_mode & 0o077,
                 'Candidate is not an ordinary private singly linked file')
        baseline = _identity(info)

        def guard():
            check()
            try:
                named = os.stat(NAME, dir_fd=candidate_directory_fd, follow_symlinks=False)
                _require(_identity(named) == baseline == _identity(os.fstat(fd)),
                         'Candidate identity changed')
                for name in SIDECARS:
                    try:
                        os.stat(name, dir_fd=candidate_directory_fd, follow_symlinks=False)
                    except FileNotFoundError:
                        continue
                    raise EvidenceRefused('Candidate has SQLite sidecars')
            except OSError as exc:
                raise EvidenceRefused('Candidate custody is no longer observable') from exc

        guard()
        _require(info.st_size == snapshot['bytes'], 'Candidate size differs from pinned snapshot')
        digest = hashlib.sha256()
        offset = 0
        while offset < info.st_size:
            guard()
            data = os.pread(fd, min(CHUNK, info.st_size - offset), offset)
            _require(bool(data), 'Candidate ended before pinned size')
            offset += len(data)
            digest.update(data)
        _require(digest.hexdigest() == snapshot['sha256'], 'Candidate digest differs from pinned snapshot')
        header = os.pread(fd, 100, 0)
        _require(header[:16] == b'SQLite format 3\0' and header[18:20] == b'\x01\x01',
                 'Candidate is not a standalone rollback-journal SQLite image')
        guard()
        # Immutable read-only mode is safe ONLY with the exclusive offline
        # custody above. Never let this connection recover WAL or write state.
        uri = f'file:/proc/self/fd/{fd}?mode=ro&immutable=1'
        interrupted = []

        def progress():
            try:
                guard()
                return 0
            except Exception as exc:
                interrupted.append(exc)
                return 1

        try:
            with closing(sqlite3.connect(uri, uri=True, isolation_level=None, timeout=0)) as db:
                db.set_progress_handler(progress, 10000)
                db.execute('PRAGMA query_only=ON')
                db.execute('PRAGMA trusted_schema=OFF')
                db.execute('PRAGMA temp_store=MEMORY')
                _require(db.execute('PRAGMA journal_mode').fetchone() == ('delete',),
                         'Candidate journal mode differs')
                integrity = db.execute('PRAGMA integrity_check')
                _require(integrity.fetchone() == ('ok',) and integrity.fetchone() is None,
                         'Candidate SQLite integrity check failed')
                guard()
                tables = db.execute("PRAGMA main.table_list('runs')").fetchall()
                _require(len(tables) == 1 and tables[0][:3] == ('main', 'runs', 'table'),
                         'Candidate has no ordinary runs table')
                inventory = hashlib.sha256(b'9to1-runs-inventory-v1\0')
                count, previous = 0, None
                for identity, size, kind in db.execute(
                    'SELECT substr(id,1,4097), length(CAST(id AS BLOB)), typeof(id) '
                    'FROM main.runs ORDER BY id COLLATE BINARY'
                ):
                    _require(kind == 'text' and type(identity) is str and identity
                             and identity != previous and type(size) is int and 0 < size <= 4096,
                             'Candidate run identity is invalid or duplicate')
                    raw = identity.encode('utf-8')
                    _require(len(raw) == size, 'Candidate run identity is not exact UTF-8')
                    inventory.update(struct.pack('>Q', len(raw)))
                    inventory.update(raw)
                    count += 1
                    previous = identity
                    if count % 512 == 0:
                        guard()
                expected = result['recorded_run_inventory']
                _require((count, inventory.hexdigest()) == (expected['count'], expected['sha256']),
                         'Candidate run inventory differs from pinned receipt')
        except sqlite3.Error as exc:
            if interrupted:
                raise interrupted[0] from exc
            raise EvidenceRefused('Candidate SQLite verification failed') from exc
        guard()
        return {**result, 'candidate_bytes_verified': True,
                'sqlite_integrity_rechecked': True, 'run_inventory_rechecked': True,
                'schema_compatibility_verified': False, 'post_snapshot_effects_reconciled': False}
    finally:
        os.close(fd)
