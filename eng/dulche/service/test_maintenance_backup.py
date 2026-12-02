"""Real SQLite/tmpfs/gzip tests; capacity observations are explicit CPU fixtures."""
import gzip
import fcntl
import hashlib
import json
import os
from pathlib import Path
import signal
import sqlite3
import stat
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from unittest import mock

import maintenance_backup as backup


class ArchiveWriterLifetimeTests(unittest.TestCase):
    def test_failed_gzip_construction_cannot_late_write_to_reused_archive_descriptor(self):
        # Some Python gzip versions retain a partly constructed compressor
        # after header failure. Reproduce that ownership boundary explicitly,
        # without depending on garbage-collector timing or the host version.
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            snapshot = root/'snapshot'
            snapshot.write_bytes(b'exact snapshot bytes')
            snapshot_fd = os.open(snapshot, os.O_RDONLY)
            archive_fd = os.open(root/'archive', os.O_RDWR | os.O_CREAT | os.O_EXCL, 0o600)
            replacement_fd = os.open(root/'replacement', os.O_RDWR | os.O_CREAT | os.O_EXCL, 0o600)
            sentinel = b'replacement owner bytes must survive'
            os.write(replacement_fd, sentinel)
            os.lseek(replacement_fd, 0, os.SEEK_SET)
            guard = mock.Mock()
            retained = []
            original = gzip.GzipFile
            def interrupted_constructor(*args, **kwargs):
                retained.append(original(*args, **kwargs))
                raise OSError('simulated gzip header construction interruption')
            try:
                with mock.patch.object(backup.gzip, 'GzipFile', side_effect=interrupted_constructor), \
                        self.assertRaisesRegex(OSError, 'construction interruption'):
                    backup._compress(snapshot_fd, archive_fd, guard)
                # Transfer this numeric descriptor to another exact fixture
                # file, as can occur after the caller releases its archive.
                os.dup2(replacement_fd, archive_fd)
                refused = None
                try:
                    retained[0].close()
                except backup.BackupRefused as error:
                    refused = error
                self.assertEqual(sentinel, (root/'replacement').read_bytes())
                self.assertIsInstance(refused, backup.BackupRefused)
            finally:
                for compressed in retained:
                    compressed.close()
                os.close(replacement_fd)
                os.close(archive_fd)
                os.close(snapshot_fd)

    def test_completed_compression_retires_writer_but_preserves_caller_descriptor(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            snapshot = root/'snapshot'
            snapshot.write_bytes(b'exact snapshot bytes')
            snapshot_fd = os.open(snapshot, os.O_RDONLY)
            archive_fd = os.open(root/'archive', os.O_RDWR | os.O_CREAT | os.O_EXCL, 0o600)
            writers = []
            original = gzip.GzipFile
            def capture(*args, **kwargs):
                writers.append(kwargs['fileobj'])
                return original(*args, **kwargs)
            try:
                with mock.patch.object(backup.gzip, 'GzipFile', side_effect=capture):
                    receipt = backup._compress(snapshot_fd, archive_fd, mock.Mock())
                before = (root/'archive').read_bytes()
                self.assertEqual(b'exact snapshot bytes', gzip.decompress(before))
                self.assertEqual(receipt['sha256'], hashlib.sha256(before).hexdigest())
                self.assertEqual(receipt['bytes'], os.fstat(archive_fd).st_size)
                with self.assertRaises(backup.BackupRefused):
                    writers[0].write(b'late bytes')
                with self.assertRaises(backup.BackupRefused):
                    writers[0].flush()
                self.assertEqual(before, (root/'archive').read_bytes())
            finally:
                os.close(archive_fd)
                os.close(snapshot_fd)


class _Rows:
    def __init__(self, rows):
        self.rows = [tuple(row) for row in rows]

    def fetchone(self):
        return self.rows[0] if self.rows else None

    def fetchall(self):
        return list(self.rows)

    def __iter__(self):
        return iter(self.rows)


class _ExternalDatabase:
    """Keep the real source WAL writer outside the one-shot backup process."""
    PROGRAM = r'''
import json,sqlite3,sys
db=sqlite3.connect(sys.argv[1],isolation_level=None,timeout=5)
try:
    for line in sys.stdin:
        request=json.loads(line)
        if request.get('close'):
            print(json.dumps({'rows':[]}),flush=True)
            break
        try:
            params=[bytes.fromhex(x['bytes']) if isinstance(x,dict) else x for x in request.get('params',[])]
            rows=db.execute(request['sql'],params).fetchall()
            print(json.dumps({'rows':rows}),flush=True)
        except BaseException as error:
            print(json.dumps({'error':str(error)}),flush=True)
finally:
    db.close()
'''

    def __init__(self, path):
        self.process = subprocess.Popen([sys.executable, '-B', '-c', self.PROGRAM, str(path)],
                                        stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                        stderr=subprocess.PIPE, text=True)
        self.closed = False

    def execute(self, sql, params=()):
        self.process.stdin.write(json.dumps({'sql': sql, 'params': [
            {'bytes': x.hex()} if isinstance(x, bytes) else x for x in params]}) + '\n')
        self.process.stdin.flush()
        reply = json.loads(self.process.stdout.readline())
        if 'error' in reply:
            raise RuntimeError(reply['error'])
        return _Rows(reply['rows'])

    def executemany(self, sql, rows):
        for row in rows:
            self.execute(sql, row)

    def close(self):
        if self.closed:
            return
        self.closed = True
        try:
            self.process.stdin.write('{"close":true}\n')
            self.process.stdin.flush()
            output, error = self.process.communicate(timeout=5)
            if self.process.returncode:
                raise RuntimeError(error)
        finally:
            if self.process.poll() is None:
                self.process.kill()
                self.process.communicate(timeout=5)


class MaintenanceBackupTests(unittest.TestCase):
    def setUp(self):
        # The cloud's /tmp is also tmpfs. Exercise the real disk -> RAM -> disk
        # topology on the repository's ext4 mount, matching the selected PC.
        self.temporary = tempfile.TemporaryDirectory(dir=Path(__file__).resolve().parents[3])
        self.root = Path(self.temporary.name)
        self.source = self.root / 'live.sqlite3'
        self.destination = self.root / 'verified-backup'
        self.live = _ExternalDatabase(self.source)
        self.addCleanup(self.live.close)
        self.live.execute('PRAGMA journal_mode=WAL')
        self.live.execute('CREATE TABLE runs(id TEXT PRIMARY KEY, payload BLOB)')
        self.ids = ['first', 'second', 'unicode-α', 'with space']
        self.live.executemany('INSERT INTO runs VALUES(?,?)', [(value, b'x' * 8192) for value in self.ids])
        self.real_resources = backup._resources
        self.pressure = {}
        def observed(disk_fd, ram_fd):
            # Only test observations are replaced. Actual file I/O, SQLite WAL,
            # tmpfs identity, gzip, atomic publication and permissions are real.
            return {**self.real_resources(disk_fd, ram_fd),
                    'disk_free': 150 * backup.GIB, 'ram_available': 32 * backup.GIB,
                    **self.pressure}
        self.observations = mock.patch.object(backup, '_resources', side_effect=observed)
        self.observations.start()
        self.ram_before = set(backup.RAM_ROOT.glob('9to1-maintenance-*'))

    def tearDown(self):
        self.observations.stop()
        self.live.close()
        # Only this test's read-only published bundles need chmod for removal.
        for entry in self.root.iterdir():
            if entry.is_dir() and not entry.is_symlink():
                os.chmod(entry, 0o700)
        self.temporary.cleanup()

    def assert_source(self, extra=()):
        self.assertEqual('wal', self.live.execute('PRAGMA journal_mode').fetchone()[0])
        self.assertEqual(sorted([*self.ids, *extra]), [row[0] for row in self.live.execute('SELECT id FROM runs ORDER BY id')])
        self.assertEqual([('ok',)], self.live.execute('PRAGMA integrity_check').fetchall())

    def receipt(self):
        return json.loads((self.destination / 'receipt.json').read_text())

    def restored_rows(self):
        image = gzip.decompress((self.destination / 'state.sqlite3.gz').read_bytes())
        with tempfile.TemporaryDirectory(dir=backup.RAM_ROOT) as directory:
            path = Path(directory)/'readback.sqlite3'
            path.write_bytes(image)
            connection = sqlite3.connect(f'file:{path}?mode=ro', uri=True)
            try:
                self.assertEqual([('ok',)], connection.execute('PRAGMA integrity_check').fetchall())
                self.assertEqual('delete', connection.execute('PRAGMA journal_mode').fetchone()[0])
                return image, [row[0] for row in connection.execute('SELECT id FROM runs ORDER BY id')]
            finally:
                connection.close()

    def failures(self):
        return list(self.root.glob('.verified-backup.*.incomplete/failure.json'))

    def assert_failed(self, caught, *, complete=False, verified=False):
        self.assertFalse(self.destination.exists())
        result = caught.exception.outcome
        self.assertIsNotNone(result)
        self.assertFalse(result['published'])
        self.assertEqual(complete, result['archive_complete'])
        self.assertEqual(verified, result['archive_verified'])
        self.assertFalse(result['automatic_restore'])
        self.assertEqual(1, len(self.failures()))
        self.assertEqual(result, json.loads(self.failures()[0].read_text()))
        self.assertEqual(self.ram_before, set(backup.RAM_ROOT.glob('9to1-maintenance-*')))
        self.assert_source()

    def test_real_wal_backup_roundtrip_inventory_and_atomic_readonly_bundle(self):
        before = {name: (self.root/name).read_bytes() for name in ('live.sqlite3', 'live.sqlite3-wal')}
        original_rename = backup._rename_new
        def publication(fd, temporary, final):
            self.assertFalse(self.destination.exists())
            pending = self.root/temporary
            self.assertEqual(['receipt.json', 'state.sqlite3.gz'], sorted(p.name for p in pending.iterdir()))
            self.assertTrue(json.loads((pending/'receipt.json').read_text())['verification_complete'])
            return original_rename(fd, temporary, final)
        with mock.patch.object(backup, '_rename_new', side_effect=publication):
            result = backup.backup(self.source, self.destination)
        self.assertTrue(result['ok'])
        receipt = self.receipt()
        image, ids = self.restored_rows()
        self.assertEqual(sorted(self.ids), ids)
        self.assertEqual(len(image), receipt['snapshot']['bytes'])
        self.assertEqual(hashlib.sha256(image).hexdigest(), receipt['snapshot']['sha256'])
        self.assertEqual(result['archive']['sha256'], hashlib.sha256((self.destination/'state.sqlite3.gz').read_bytes()).hexdigest())
        self.assertEqual(result['receipt_sha256'], hashlib.sha256((self.destination/'receipt.json').read_bytes()).hexdigest())
        self.assertEqual(len(self.ids), receipt['runs']['count'])
        self.assertTrue(all(receipt['checks'].values()))
        binding = receipt['source_connection_binding']
        self.assertEqual('new-sqlite-main-descriptor-v1', binding['method'])
        self.assertEqual(receipt['source_identity'], {key: binding[key] for key in ('device', 'inode')})
        self.assertTrue(binding['read_only'] and binding['descriptor_pool_refused'])
        self.assertEqual({'wal', 'shm'}, {entry['kind'] for entry in binding['auxiliary_descriptors']})
        self.assertEqual((8*backup.GIB, 70*backup.GIB, 128*1024**2),
                         tuple(receipt['limits'][key] for key in ('host_ram_floor', 'disk_floor', 'disk_margin')))
        self.assertEqual(0o500, stat.S_IMODE(self.destination.stat().st_mode))
        self.assertTrue(all(stat.S_IMODE(p.stat().st_mode) == 0o400 for p in self.destination.iterdir()))
        self.assertEqual(before, {name: (self.root/name).read_bytes() for name in before})
        self.assertEqual(self.ram_before, set(backup.RAM_ROOT.glob('9to1-maintenance-*')))
        self.assert_source()

    def test_real_concurrent_writer_cannot_change_the_held_snapshot_inventory(self):
        write_now, written = threading.Event(), threading.Event()
        errors = []
        def writer():
            try:
                if not write_now.wait(3):
                    raise AssertionError('Source transaction was not observed')
                connection = _ExternalDatabase(self.source)
                try:
                    connection.execute('INSERT INTO runs VALUES(?,?)', ('later', b'concurrent data'))
                finally:
                    connection.close()
            except BaseException as error:
                errors.append(error)
            finally:
                written.set()
        thread = threading.Thread(target=writer)
        thread.start()
        original_inventory = backup._inventory
        first = True
        def inventory(connection, guard):
            nonlocal first
            result = original_inventory(connection, guard)
            if first:
                first = False
                write_now.set()
                self.assertTrue(written.wait(3))
                self.assertEqual([], errors)
            return result
        try:
            with mock.patch.object(backup, '_inventory', side_effect=inventory):
                backup.backup(self.source, self.destination)
        finally:
            write_now.set()
            thread.join(3)
        self.assertFalse(thread.is_alive())
        self.assertEqual([], errors)
        self.assertEqual(sorted(self.ids), self.restored_rows()[1])
        self.assert_source(extra=('later',))

    def test_delete_journal_source_is_preserved(self):
        self.live.execute('PRAGMA journal_mode=DELETE')
        original = self.source.read_bytes()
        backup.backup(self.source, self.destination)
        self.assertEqual(original, self.source.read_bytes())
        self.assertEqual('delete', self.live.execute('PRAGMA journal_mode').fetchone()[0])
        self.assertEqual('delete', self.receipt()['source_journal_mode'])
        self.assertEqual(sorted(self.ids), self.restored_rows()[1])

    def test_existing_destination_file_directory_or_symlink_is_never_overwritten(self):
        outside = self.root/'outside.txt'
        outside.write_text('retained')
        for kind in ('file', 'directory', 'symlink'):
            with self.subTest(kind=kind):
                if kind == 'file': self.destination.write_text('retained')
                elif kind == 'directory': self.destination.mkdir()
                else: self.destination.symlink_to(outside)
                before = self.destination.lstat()
                with self.assertRaisesRegex(backup.BackupRefused, 'already exists'):
                    backup.backup(self.source, self.destination)
                self.assertEqual(before.st_ino, self.destination.lstat().st_ino)
                self.assertEqual('retained', outside.read_text())
                if kind == 'directory': self.destination.rmdir()
                else: self.destination.unlink()
        self.assert_source()

    def test_existing_maintenance_owner_prevents_overlapping_backup(self):
        lock = os.open(self.root/'.9to1-maintenance-backup.lock', os.O_RDWR | os.O_CREAT | os.O_EXCL, 0o600)
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            with self.assertRaises(BlockingIOError):
                backup.backup(self.source, self.destination)
            self.assertFalse(self.destination.exists())
            self.assertEqual(self.ram_before, set(backup.RAM_ROOT.glob('9to1-maintenance-*')))
        finally:
            os.close(lock)
        self.assert_source()

    def test_source_and_directory_symlinks_refuse_without_following(self):
        alias = self.root/'alias.sqlite3'
        alias.symlink_to(self.source)
        parent_link = self.root/'parent-link'
        parent_link.symlink_to(self.root, target_is_directory=True)
        for source, destination in ((alias, self.destination), (parent_link/self.source.name, self.destination),
                                    (self.source, parent_link/'backup')):
            with self.subTest(source=source, destination=destination), self.assertRaises(OSError):
                backup.backup(source, destination)
        self.assertFalse(self.destination.exists())
        self.assert_source()

    def test_ram_root_must_be_actual_tmpfs(self):
        with mock.patch.object(backup, 'RAM_ROOT', self.root), self.assertRaisesRegex(backup.BackupRefused, 'tmpfs'):
            backup.backup(self.source, self.destination)
        self.assertFalse(self.destination.exists())
        self.assertEqual([], self.failures())

    def test_ram_destination_cannot_be_published_as_a_durable_disk_backup(self):
        with tempfile.TemporaryDirectory(dir=backup.RAM_ROOT) as directory:
            with self.assertRaisesRegex(backup.BackupRefused, 'ext4'):
                backup.backup(self.source, Path(directory)/'bundle')
            self.assertEqual([], list(Path(directory).iterdir()))

    def test_destination_parent_must_be_private(self):
        public = self.root/'public'
        public.mkdir(mode=0o755)
        public.chmod(0o755)  # A preceding suite may retain a restrictive process umask.
        with self.assertRaisesRegex(backup.BackupRefused, 'private directory'):
            backup.backup(self.source, public/'bundle')
        self.assertEqual([], list(public.iterdir()))

    def test_existing_sqlite_connections_refuse_including_same_source_descriptor_pool(self):
        for target in (self.source, self.root/'unrelated.sqlite3'):
            with self.subTest(target=target):
                connection = sqlite3.connect(target)
                try:
                    connection.execute('CREATE TABLE IF NOT EXISTS fixture(value)')
                    connection.commit()
                    with self.assertRaisesRegex(backup.BackupRefused, 'without existing SQLite'):
                        backup.backup(self.source, self.destination)
                finally:
                    connection.close()
                self.assertFalse(self.destination.exists())

    def test_unreadable_descriptor_inventory_refuses_without_copy(self):
        original = os.listdir
        def unavailable(path):
            if path == '/proc/self/fd':
                raise PermissionError('fixture descriptor inventory is unavailable')
            return original(path)
        with mock.patch.object(os, 'listdir', side_effect=unavailable), \
                self.assertRaisesRegex(backup.BackupRefused, 'inventory is unavailable'):
            backup.backup(self.source, self.destination)
        self.assertFalse(self.destination.exists())

    def test_missing_new_native_main_descriptor_is_not_inferred_from_pathname(self):
        original = backup._database_descriptors
        baseline = None
        def no_new_main():
            nonlocal baseline
            if baseline is None:
                baseline = original()
            return baseline
        with mock.patch.object(backup, '_database_descriptors', side_effect=no_new_main), \
                self.assertRaisesRegex(backup.BackupRefused, 'newly acquired SQLite main'):
            backup.backup(self.source, self.destination)
        self.assertFalse(self.destination.exists())

    def test_acquired_native_descriptor_reuse_refuses_before_copy(self):
        foreign = self.root/'foreign-descriptor'
        foreign.write_bytes(b'Owned fixture data that must never become a database backup')
        original_inventory = backup._inventory
        changed = False
        def reused(connection, guard):
            nonlocal changed
            if changed:
                return original_inventory(connection, guard)
            changed = True
            retained = os.dup(guard.source_native_fd)
            different = os.open(foreign, os.O_RDONLY)
            try:
                os.dup2(different, guard.source_native_fd)
                guard.check()
            finally:
                os.dup2(retained, guard.source_native_fd)
                os.close(different)
                os.close(retained)
        with mock.patch.object(backup, '_inventory', side_effect=reused), \
                self.assertRaisesRegex(backup.BackupRefused, 'source descriptor changed or was reused'):
            backup.backup(self.source, self.destination)
        self.assertTrue(changed)
        self.assertFalse(self.destination.exists())
        self.assert_source()

    def test_new_regular_descriptor_outside_exact_source_set_is_not_ignored(self):
        original = sqlite3.connect
        unrelated = self.root/'unrelated-readable-file'
        unrelated.write_bytes(b'Private fixture descriptor, not source WAL or shared memory')
        extra = []
        def extra_descriptor(*args, **kwargs):
            connection = original(*args, **kwargs)
            extra.append(os.open(unrelated, os.O_RDONLY))
            return connection
        try:
            with mock.patch.object(sqlite3, 'connect', side_effect=extra_descriptor), \
                    self.assertRaisesRegex(backup.BackupRefused, 'outside the exact source main/WAL/SHM'):
                backup.backup(self.source, self.destination)
        finally:
            for fd in extra:
                os.close(fd)
        self.assertFalse(self.destination.exists())
        self.assert_source()

    def test_real_symlink_and_rename_swaps_at_sqlite_open_cannot_substitute_database(self):
        self.live.execute('PRAGMA journal_mode=DELETE')
        original_connect = sqlite3.connect
        for kind in ('symlink', 'rename'):
            with self.subTest(kind=kind):
                foreign = self.root/('foreign-' + kind + '.sqlite3')
                connection = original_connect(foreign)
                try:
                    connection.execute('CREATE TABLE runs(id TEXT PRIMARY KEY,payload BLOB)')
                    connection.execute('INSERT INTO runs VALUES(?,?)', ('other-owner-run', b'other bytes'))
                    connection.commit()
                finally:
                    connection.close()
                retained = self.root/'temporarily-retained.sqlite3'
                invoked = False
                def swapped(*args, **kwargs):
                    nonlocal invoked
                    if invoked:
                        return original_connect(*args, **kwargs)
                    invoked = True
                    self.source.rename(retained)
                    if kind == 'symlink':
                        self.source.symlink_to(foreign)
                    else:
                        foreign.rename(self.source)
                    try:
                        actual = original_connect(*args, **kwargs)
                        self.assertEqual('other-owner-run', actual.execute('SELECT id FROM runs').fetchone()[0])
                        return actual
                    finally:
                        if kind == 'symlink':
                            self.source.unlink()
                        else:
                            self.source.rename(foreign)
                        retained.rename(self.source)
                with mock.patch.object(sqlite3, 'connect', side_effect=swapped), \
                        self.assertRaisesRegex(backup.BackupRefused, 'Actual SQLite main descriptor'):
                    backup.backup(self.source, self.destination)
                self.assertTrue(invoked)
                self.assertFalse(self.destination.exists())
                self.assertEqual(sorted(self.ids), [row[0] for row in self.live.execute('SELECT id FROM runs ORDER BY id')])

    def test_capacity_floors_are_checked_before_attempt_creation(self):
        cases = {'ram_available': backup.RAM_FLOOR-1,
                 'disk_free': backup.DISK_FLOOR+backup.DISK_MARGIN+backup.MAX_ARCHIVE-1,
                 'tmpfs_free': backup.SQLITE_ALLOWANCE-1}
        for key, value in cases.items():
            with self.subTest(key=key):
                self.pressure = {key: value}
                with self.assertRaisesRegex(backup.BackupRefused, key):
                    backup.backup(self.source, self.destination)
                self.assertFalse(self.destination.exists())
                self.assertEqual([], self.failures())
        self.assertEqual(self.ram_before, set(backup.RAM_ROOT.glob('9to1-maintenance-*')))

    def test_two_images_and_sqlite_headroom_are_reserved_before_copy(self):
        logical = self.live.execute('PRAGMA page_size').fetchone()[0] * self.live.execute('PRAGMA page_count').fetchone()[0]
        self.pressure['ram_available'] = backup.RAM_FLOOR + 3*logical + backup.SQLITE_ALLOWANCE-1
        with self.assertRaisesRegex(backup.BackupRefused, 'ram_available'):
            backup.backup(self.source, self.destination)
        self.assertEqual([], self.failures())

    def test_oversized_source_refuses_without_allocating_its_image(self):
        huge = self.root/'oversized.sqlite3'
        with huge.open('wb') as stream:
            stream.truncate(backup.MAX_SOURCE+1)  # Sparse size witness, not a 2 GiB allocation.
        with self.assertRaisesRegex(backup.BackupRefused, '2 GiB'):
            backup.backup(huge, self.destination)
        self.assertFalse(self.destination.exists())
        self.assertEqual(self.ram_before, set(backup.RAM_ROOT.glob('9to1-maintenance-*')))

    def test_archive_byte_cap_retains_only_an_unverified_partial_attempt(self):
        self.live.execute('INSERT INTO runs VALUES(?,?)', ('random', os.urandom(256*1024)))
        self.ids.append('random')
        with mock.patch.object(backup, 'MAX_ARCHIVE', 1024), self.assertRaisesRegex(backup.BackupRefused, 'Compressed archive') as caught:
            backup.backup(self.source, self.destination)
        self.assert_failed(caught)
        partial = self.failures()[0].parent/'state.sqlite3.gz'
        self.assertLessEqual(partial.stat().st_size, 1024)
        self.assertGreater(partial.stat().st_size, 0)

    def test_archive_corruption_refuses_before_publication(self):
        original = backup._roundtrip
        def corrupt(fd, *args):
            os.pwrite(fd, b'broken', 0)
            return original(fd, *args)
        with mock.patch.object(backup, '_roundtrip', side_effect=corrupt), self.assertRaises(backup.BackupRefused) as caught:
            backup.backup(self.source, self.destination)
        self.assert_failed(caught, complete=True)

    def test_archive_verification_is_independent_of_another_duplicate_cursor(self):
        original_hash, original_check = backup._hash, backup._Guard.check
        hashing_archive = False
        moved = []
        expected = None
        original_compress = backup._compress
        def compress(snapshot, archive, guard):
            nonlocal expected
            expected = original_compress(snapshot, archive, guard)
            return expected
        def checked(guard):
            original_check(guard)
            if hashing_archive:
                alias = os.dup(guard.archive_fd)
                try:
                    moved.append(os.lseek(alias, 0, os.SEEK_END))
                finally:
                    os.close(alias)
        def hashed(fd, guard, maximum):
            nonlocal hashing_archive
            hashing_archive = fd == guard.archive_fd
            try:
                return original_hash(fd, guard, maximum)
            finally:
                hashing_archive = False
        with mock.patch.object(backup, '_compress', side_effect=compress), \
                mock.patch.object(backup, '_hash', side_effect=hashed), \
                mock.patch.object(backup._Guard, 'check', checked):
            result = backup.backup(self.source, self.destination)
        self.assertTrue(moved)
        self.assertEqual(set(moved), {expected['bytes']})
        self.assertEqual(result['archive'], expected)
        raw = (self.destination/'state.sqlite3.gz').read_bytes()
        self.assertEqual((len(raw), hashlib.sha256(raw).hexdigest()),
                         (expected['bytes'], expected['sha256']))
        self.assertEqual(sorted(self.ids), self.restored_rows()[1])
        self.assertTrue(self.receipt()['verification_complete'])
        self.assert_source()

    def test_changed_compressed_bytes_after_valid_roundtrip_still_refuse(self):
        original = backup._roundtrip
        changed = []
        def mutate(fd, *args):
            result = original(fd, *args)
            before = os.pread(fd, 1, 4)  # Gzip mtime: decoded SQLite bytes stay identical.
            replacement = bytes([before[0] ^ 1])
            self.assertEqual(os.pwrite(fd, replacement, 4), 1)
            changed.append((before, os.pread(fd, 1, 4)))
            return result
        with mock.patch.object(backup, '_roundtrip', side_effect=mutate), \
                self.assertRaisesRegex(backup.BackupRefused, 'Compressed bytes changed') as caught:
            backup.backup(self.source, self.destination)
        self.assertTrue(changed)
        self.assertNotEqual(*changed[0])
        self.assert_failed(caught, complete=True)
        self.assertFalse(caught.exception.outcome['archive_verified'])

    def test_inventory_mismatch_never_publishes(self):
        original, calls = backup._inventory, 0
        def wrong(connection, guard):
            nonlocal calls
            calls += 1
            value = original(connection, guard)
            return {**value, 'count': value['count']+1} if calls == 2 else value
        with mock.patch.object(backup, '_inventory', side_effect=wrong), self.assertRaisesRegex(backup.BackupRefused, 'inventory') as caught:
            backup.backup(self.source, self.destination)
        self.assert_failed(caught)

    def test_midstream_pressure_preserves_partial_archive_and_source(self):
        original = backup._ArchiveWriter.write
        def write(writer, raw):
            count = original(writer, raw)
            self.pressure['ram_available'] = backup.RAM_FLOOR-1
            return count
        with mock.patch.object(backup._ArchiveWriter, 'write', write), self.assertRaisesRegex(backup.BackupRefused, 'ram_available') as caught:
            backup.backup(self.source, self.destination)
        self.assert_failed(caught)

    def test_midstream_disk_pressure_preserves_the_floor_and_partial_state(self):
        original = backup._ArchiveWriter.write
        def write(writer, raw):
            count = original(writer, raw)
            self.pressure['disk_free'] = backup.DISK_FLOOR + backup.DISK_MARGIN + backup.METADATA_ALLOWANCE + 1
            return count
        with mock.patch.object(backup._ArchiveWriter, 'write', write), self.assertRaisesRegex(backup.BackupRefused, 'disk_free') as caught:
            backup.backup(self.source, self.destination)
        self.assert_failed(caught)
        self.assertGreater(caught.exception.outcome['minimum_observed']['disk_free'], backup.DISK_FLOOR)

    def test_source_inode_replacement_refuses_without_touching_new_owner_file(self):
        original = backup._ArchiveWriter.write
        retained = self.root/'retained-original.sqlite3'
        changed = False
        def replace(writer, raw):
            nonlocal changed
            count = original(writer, raw)
            if not changed:
                changed = True
                self.source.rename(retained)
                self.source.write_bytes(b'New owner file; never overwrite it.')
            return count
        with mock.patch.object(backup._ArchiveWriter, 'write', replace), self.assertRaisesRegex(backup.BackupRefused, 'Source identity') as caught:
            backup.backup(self.source, self.destination)
        self.assert_failed(caught)
        self.assertTrue(retained.exists())
        self.assertEqual(b'New owner file; never overwrite it.', self.source.read_bytes())

    def test_invalid_run_identity_is_not_silently_truncated_from_inventory(self):
        self.live.execute('INSERT INTO runs VALUES(?,?)', ('x'*4097, b'oversized identity'))
        with self.assertRaisesRegex(backup.BackupRefused, 'identity exceeds'):
            backup.backup(self.source, self.destination)
        self.assertFalse(self.destination.exists())
        self.assertEqual(4097, self.live.execute('SELECT max(length(id)) FROM runs').fetchone()[0])

    def test_cooperative_cancel_and_original_deadline_do_not_publish(self):
        cancel = threading.Event()
        original = backup._compress
        def cancelled(*args):
            cancel.set()
            return original(*args)
        with mock.patch.object(backup, '_compress', side_effect=cancelled), self.assertRaisesRegex(backup.BackupRefused, 'cancelled') as caught:
            backup.backup(self.source, self.destination, cancel=cancel)
        self.assert_failed(caught)
        deadline_target = self.root/'deadline'
        original_check = backup._Guard.check
        def expired(guard):
            if guard.phase == 'sqlite-backup': guard.deadline = 0
            return original_check(guard)
        with mock.patch.object(backup._Guard, 'check', expired), self.assertRaisesRegex(backup.BackupRefused, 'duration'):
            backup.backup(self.source, deadline_target)
        self.assertFalse(deadline_target.exists())

    def test_publication_race_cannot_replace_another_owned_directory(self):
        original = backup._rename_new
        def collide(parent, source, destination):
            self.destination.mkdir()
            (self.destination/'sentinel').write_text('other owner')
            return original(parent, source, destination)
        with mock.patch.object(backup, '_rename_new', side_effect=collide), self.assertRaises(backup.BackupRefused) as caught:
            backup.backup(self.source, self.destination)
        self.assertFalse(caught.exception.outcome['published'])
        self.assertTrue(caught.exception.outcome['archive_verified'])
        self.assertEqual('other owner', (self.destination/'sentinel').read_text())
        self.assertEqual(1, len(self.failures()))

    def test_parent_fsync_failure_truthfully_retains_already_published_bundle(self):
        original_fsync, original_rename = os.fsync, backup._rename_new
        published_parent = None
        def rename(parent, source, destination):
            nonlocal published_parent
            original_rename(parent, source, destination)
            published_parent = parent
        def fsync(fd):
            if fd == published_parent: raise OSError('simulated directory durability failure')
            return original_fsync(fd)
        with mock.patch.object(backup, '_rename_new', side_effect=rename), mock.patch.object(os, 'fsync', side_effect=fsync), \
                self.assertRaisesRegex(backup.BackupRefused, 'durability') as caught:
            backup.backup(self.source, self.destination)
        self.assertTrue(caught.exception.outcome['published'])
        self.assertTrue(caught.exception.outcome['archive_verified'])
        self.assertEqual(sorted(self.ids), self.restored_rows()[1])
        self.assertEqual([], self.failures())

    def test_lost_rename_acknowledgement_reconciles_without_mutating_final_bundle(self):
        original = backup._rename_new
        def rename_then_raise(parent, source, destination):
            original(parent, source, destination)
            raise BackupRefusedAfterEffect('simulated lost rename acknowledgement')
        class BackupRefusedAfterEffect(backup.BackupRefused):
            pass
        with mock.patch.object(backup, '_rename_new', side_effect=rename_then_raise), \
                self.assertRaisesRegex(backup.BackupRefused, 'lost rename acknowledgement') as caught:
            backup.backup(self.source, self.destination)
        self.assertTrue(caught.exception.outcome['published'])
        self.assertTrue(caught.exception.outcome['publication_attempted'])
        self.assertEqual(['receipt.json', 'state.sqlite3.gz'], sorted(p.name for p in self.destination.iterdir()))
        self.assertEqual(0o500, stat.S_IMODE(self.destination.stat().st_mode))
        self.assertTrue(all(stat.S_IMODE(p.stat().st_mode) == 0o400 for p in self.destination.iterdir()))
        self.assertEqual(sorted(self.ids), self.restored_rows()[1])
        self.assert_source()

    def test_unobservable_rename_outcome_remains_unknown_without_failure_writes(self):
        original_rename, original_stat = backup._rename_new, os.stat
        changed = False
        def rename_then_raise(parent, source, destination):
            nonlocal changed
            original_rename(parent, source, destination)
            changed = True
            raise OSError('simulated lost rename acknowledgement')
        def unobservable(path, *args, **kwargs):
            if changed and path == self.destination.name and kwargs.get('dir_fd') is not None:
                raise PermissionError('simulated unobservable final directory')
            return original_stat(path, *args, **kwargs)
        with mock.patch.object(backup, '_rename_new', side_effect=rename_then_raise), \
                mock.patch.object(os, 'stat', side_effect=unobservable), self.assertRaises(backup.BackupRefused) as caught:
            backup.backup(self.source, self.destination)
        self.assertIsNone(caught.exception.outcome['published'])
        self.assertTrue(caught.exception.outcome['publication_attempted'])
        self.assertTrue(caught.exception.outcome['archive_verified'])
        self.assertEqual(['receipt.json', 'state.sqlite3.gz'], sorted(p.name for p in self.destination.iterdir()))
        self.assertEqual(0o500, stat.S_IMODE(self.destination.stat().st_mode))
        self.assertEqual(sorted(self.ids), self.restored_rows()[1])
        self.assert_source()

    def test_interrupted_rename_reconciliation_preserves_unknown_effect(self):
        original_rename, original_stat = backup._rename_new, os.stat
        changed = False
        def rename_then_raise(parent, source, destination):
            nonlocal changed
            original_rename(parent, source, destination)
            changed = True
            raise OSError('simulated lost rename acknowledgement')
        def interrupted(path, *args, **kwargs):
            if changed and path == self.destination.name and kwargs.get('dir_fd') is not None:
                raise backup.BackupRefused('Interrupted by a signal during outcome observation')
            return original_stat(path, *args, **kwargs)
        with mock.patch.object(backup, '_rename_new', side_effect=rename_then_raise), \
                mock.patch.object(os, 'stat', side_effect=interrupted), self.assertRaises(backup.BackupRefused) as caught:
            backup.backup(self.source, self.destination)
        self.assertIsNone(caught.exception.outcome['published'])
        self.assertEqual(['receipt.json', 'state.sqlite3.gz'], sorted(p.name for p in self.destination.iterdir()))
        self.assertEqual(0o500, stat.S_IMODE(self.destination.stat().st_mode))
        self.assertEqual(sorted(self.ids), self.restored_rows()[1])
        self.assert_source()

    def test_real_sigterm_retains_failure_and_cleans_only_owned_ram_scratch(self):
        marker = self.root/'child-ready'
        source = r'''
import os,signal,sys,time
from pathlib import Path
import maintenance_backup as b
actual=b._resources
b._resources=lambda disk,ram: {**actual(disk,ram),'disk_free':150*b.GIB,'ram_available':32*b.GIB}
write=b._ArchiveWriter.write
def hold(self,raw):
    result=write(self,raw)
    if self.size>10:
        Path(sys.argv[3]).write_text('own fixture ready')
        while True: signal.pause()
    return result
b._ArchiveWriter.write=hold
raise SystemExit(b.main(['--source',sys.argv[1],'--output',sys.argv[2]]))
'''
        environment = dict(os.environ, PYTHONPATH=str(Path(backup.__file__).parent), PYTHONDONTWRITEBYTECODE='1')
        child = subprocess.Popen([sys.executable, '-c', source, str(self.source), str(self.destination), str(marker)],
                                 stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, env=environment)
        try:
            deadline = time.monotonic()+5
            while not marker.exists() and child.poll() is None and time.monotonic()<deadline:
                time.sleep(0.01)
            self.assertTrue(marker.exists())
            child.send_signal(signal.SIGTERM)
            output, error = child.communicate(timeout=5)
            self.assertEqual(1, child.returncode, (output, error))
            result = json.loads(error)
            self.assertFalse(result['ok'] or result['published'] or result['archive_verified'])
            self.assertIn('Interrupted by signal', result['reason'])
            self.assertFalse(self.destination.exists())
            self.assertEqual(1, len(self.failures()))
            self.assertEqual(self.ram_before, set(backup.RAM_ROOT.glob('9to1-maintenance-*')))
            self.assert_source()
        finally:
            if child.poll() is None:
                child.kill()
            child.communicate(timeout=5)

    def test_invalid_duration_has_no_backup_effect(self):
        for duration in (0, -1, 121, 10**400, True, None, float('nan'), float('inf')):
            with self.subTest(duration=duration), self.assertRaisesRegex(backup.BackupRefused, 'Duration'):
                backup.backup(self.source, self.destination, timeout=duration)
        self.assertFalse(self.destination.exists())


class PositionalHashTests(unittest.TestCase):
    def test_hash_covers_every_byte_and_limit_despite_duplicate_cursor_changes(self):
        raw = b'fixture archive bytes\x00' * ((2*backup.CHUNK)//22+1)
        with tempfile.TemporaryFile() as stream:
            stream.write(raw); stream.flush()
            alias = os.dup(stream.fileno())
            offsets = []
            class Guard:
                def check(self):
                    offset = (len(raw), 0, 3)[len(offsets) % 3]
                    os.lseek(alias, offset, os.SEEK_SET)
                    offsets.append(offset)
            try:
                actual = backup._hash(stream.fileno(), Guard(), len(raw))
                self.assertEqual(actual, (len(raw), hashlib.sha256(raw).hexdigest()))
                self.assertGreaterEqual(len(offsets), 3)
                self.assertEqual(os.lseek(alias, 0, os.SEEK_CUR), offsets[-1])
                self.assertEqual(os.pread(stream.fileno(), len(raw)+1, 0), raw)
                with self.assertRaisesRegex(backup.BackupRefused, 'supported byte bound'):
                    backup._hash(stream.fileno(), Guard(), len(raw)-1)
            finally:
                os.close(alias)


if __name__ == '__main__':
    unittest.main()
