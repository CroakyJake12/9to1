#!/usr/bin/python3
"""Opt-in compressed maintenance backup; never changes or restores the source.

The archive and its verification receipt are published together in a new,
read-only directory. Only this attempt's private tmpfs scratch is removed.
Failed disk attempts are retained and never presented as completed backups.
"""
from __future__ import annotations

import argparse
from contextlib import ExitStack
import ctypes
import errno
import fcntl
import gzip
import hashlib
import json
import os
from pathlib import Path
import shutil
import signal
import sqlite3
import stat
import struct
import sys
import time
from urllib.parse import quote
import uuid

GIB = 1024 ** 3
MAX_SOURCE = 2 * GIB
MAX_ARCHIVE = 512 * 1024 ** 2
RAM_FLOOR = 8 * GIB
DISK_FLOOR = 70 * GIB
DISK_MARGIN = 128 * 1024 ** 2
SQLITE_ALLOWANCE = 16 * 1024 ** 2
METADATA_ALLOWANCE = 1024 ** 2
MAX_SECONDS = 120
CHUNK = 1024 ** 2
RAM_ROOT = Path('/dev/shm')
SCHEMA = 'dulche-compressed-maintenance-backup-v1'


class BackupRefused(RuntimeError):
    def __init__(self, message, *, outcome=None):
        super().__init__(message)
        self.outcome = outcome


def _path(value):
    path = Path(value)
    if (not path.is_absolute() or '..' in path.parts or path.name in ('', '.', '..')
            or any(ord(c) < 32 or ord(c) == 127 for c in str(path))):
        raise BackupRefused('Use an ordinary absolute path without traversal')
    return path


def _directory(path):
    """Anchor all later operations to open, no-follow directory descriptors."""
    fd = os.open('/', os.O_RDONLY | os.O_DIRECTORY | os.O_CLOEXEC)
    try:
        for part in path.parts[1:]:
            child = os.open(part, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=fd)
            os.close(fd)
            fd = child
        return fd
    except BaseException:
        os.close(fd)
        raise


def _exists(fd, name):
    try:
        os.stat(name, dir_fd=fd, follow_symlinks=False)
        return True
    except FileNotFoundError:
        return False


def _regular(fd, *, private=False):
    info = os.fstat(fd)
    if (not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid() or info.st_nlink != 1
            or (private and info.st_mode & 0o077)):
        raise BackupRefused('File must be ordinary, singly linked and owned by this account')
    return info


def _mount(fd):
    """Observe the actual open mount, not a path name or a capacity assumption."""
    fields = dict(line.split(':', 1) for line in Path(f'/proc/self/fdinfo/{fd}').read_text().splitlines())
    mount_id = fields.get('mnt_id', '').strip()
    device = os.fstat(fd).st_dev
    matches = []
    for line in Path('/proc/self/mountinfo').read_text().splitlines():
        left, right = line.split(' - ', 1)
        columns = left.split()
        if columns[0] == mount_id:
            matches.append((columns[2], right.split()[0]))
    if len(matches) != 1 or matches[0][0] != f'{os.major(device)}:{os.minor(device)}':
        raise BackupRefused('Open directory mount identity is not observable')
    return {'mount_id': mount_id, 'device': device, 'filesystem': matches[0][1]}


def _tmpfs(fd):
    mount = _mount(fd)
    if mount['filesystem'] != 'tmpfs':
        raise BackupRefused('The selected /dev/shm descriptor is not an observed tmpfs mount')
    return mount


def _resources(disk_fd, ram_fd):
    fields = {}
    for line in Path('/proc/meminfo').read_text().splitlines():
        parts = line.split()
        if parts[0] == 'MemAvailable:':
            if len(parts) != 3 or parts[2] != 'kB':
                raise BackupRefused('Host RAM availability is not observable')
            fields['ram_available'] = int(parts[1]) * 1024
    if 'ram_available' not in fields:
        raise BackupRefused('Host RAM availability is not observable')
    for name, fd in (('disk_free', disk_fd), ('tmpfs_free', ram_fd)):
        usage = os.fstatvfs(fd)
        fields[name] = usage.f_bavail * usage.f_frsize
    return fields


class _Guard:
    def __init__(self, source_fd, source_parent, source_name, disk_fd, ram_fd, deadline, cancel):
        self.source_fd, self.source_parent, self.source_name = source_fd, source_parent, source_name
        self.source_identity = _regular(source_fd)
        self.disk_fd, self.ram_fd = disk_fd, ram_fd
        self.deadline, self.cancel = deadline, cancel
        self.phase = 'admission'
        self.ram_budget, self.tmp_fd, self.archive_fd = SQLITE_ALLOWANCE, None, None
        self.archive_complete = False
        self.minimum = {'ram_available': None, 'disk_free': None, 'tmpfs_free': None}
        self.interruption = None
        self.source_native_fd = None
        self.source_auxiliary_fds = []
        self.source_binding = None

    def check(self):
        if self.cancel is not None and self.cancel.is_set():
            raise BackupRefused('Backup cancelled; no source restoration is performed')
        if time.monotonic() >= self.deadline:
            raise BackupRefused('Backup exceeded its original duration bound')
        info = _regular(self.source_fd)
        current = os.stat(self.source_name, dir_fd=self.source_parent, follow_symlinks=False)
        if ((info.st_dev, info.st_ino) != (current.st_dev, current.st_ino)
                or not stat.S_ISREG(current.st_mode) or info.st_size > MAX_SOURCE):
            raise BackupRefused('Source identity changed or source exceeds 2 GiB')
        if self.source_native_fd is not None:
            native = os.fstat(self.source_native_fd)
            if ((native.st_dev, native.st_ino) != (info.st_dev, info.st_ino)
                    or fcntl.fcntl(self.source_native_fd, fcntl.F_GETFL) & os.O_ACCMODE != os.O_RDONLY):
                raise BackupRefused('The acquired SQLite source descriptor changed or was reused')
            for fd, name, identity in self.source_auxiliary_fds:
                native = os.fstat(fd)
                current = os.stat(name, dir_fd=self.source_parent, follow_symlinks=False)
                if (not stat.S_ISREG(current.st_mode)
                        or (native.st_dev, native.st_ino) != identity
                        or (current.st_dev, current.st_ino) != identity):
                    raise BackupRefused('An acquired SQLite source sidecar descriptor changed')
        used_ram = 0
        if self.tmp_fd is not None:
            for name in os.listdir(self.tmp_fd):
                entry = os.stat(name, dir_fd=self.tmp_fd, follow_symlinks=False)
                if not stat.S_ISREG(entry.st_mode) or entry.st_uid != os.getuid() or entry.st_nlink != 1:
                    raise BackupRefused('Unexpected object in private RAM scratch')
                used_ram += min(entry.st_size, entry.st_blocks * 512)
            if used_ram > self.ram_budget:
                raise BackupRefused('Private RAM scratch exceeded its reserved capacity')
        archive = os.fstat(self.archive_fd) if self.archive_fd is not None else None
        used_disk = min(archive.st_size, archive.st_blocks * 512) if archive is not None else 0
        sample = _resources(self.disk_fd, self.ram_fd)
        remaining_ram = max(0, self.ram_budget - used_ram)
        remaining_archive = 0 if self.archive_complete else max(0, MAX_ARCHIVE - used_disk)
        required = {'ram_available': RAM_FLOOR + remaining_ram,
                    'tmpfs_free': remaining_ram,
                    'disk_free': DISK_FLOOR + DISK_MARGIN + remaining_archive + METADATA_ALLOWANCE}
        for key, minimum in required.items():
            value = sample[key]
            if type(value) is not int or value < 0:
                raise BackupRefused(f'Invalid {key} observation')
            self.minimum[key] = value if self.minimum[key] is None else min(value, self.minimum[key])
            if value < minimum:
                raise BackupRefused(f'{key} capacity would cross its retained floor/reservation')

    def progress(self):
        try:
            self.check()
            return 0
        except BaseException as error:
            self.interruption = error
            return 1


def _connection(directory_fd, name, guard, *, readonly):
    # The directory stays open and all created scratch is private. Recheck the
    # source leaf before/throughout use; a replaced source is never published.
    uri = f'file:/proc/self/fd/{directory_fd}/{quote(name, safe="")}?mode={"ro" if readonly else "rw"}'
    connection = sqlite3.connect(uri, uri=True, isolation_level=None, timeout=0)
    try:
        connection.set_progress_handler(guard.progress, 10000)
        if readonly:
            connection.execute('PRAGMA query_only=ON')
        connection.execute('PRAGMA temp_store=MEMORY')
        return connection
    except BaseException:
        connection.close()
        raise


def _database_descriptors():
    """Observe real readable SQLite descriptors, not just their path names.

    This opt-in maintenance helper refuses a shared SQLite process. The default
    Unix VFS may retain unused descriptors while another connection owns locks;
    a clean descriptor baseline avoids attributing that pool to this connection.
    """
    try:
        names = os.listdir('/proc/self/fd')
    except OSError as error:
        raise BackupRefused('SQLite descriptor inventory is unavailable') from error
    result = {}
    for name in names:
        if not name.isdigit():
            raise BackupRefused('Unexpected process descriptor inventory entry')
        fd = int(name)
        try:
            before = os.fstat(fd)
            flags = fcntl.fcntl(fd, fcntl.F_GETFL)
        except OSError as error:
            if error.errno == errno.EBADF:
                # /proc enumeration itself has a temporary descriptor. A live
                # SQLite main descriptor cannot disappear before attribution.
                continue
            raise BackupRefused('SQLite descriptor identity is unobservable') from error
        kind = None
        if stat.S_ISREG(before.st_mode) and not flags & getattr(os, 'O_PATH', 0) and flags & os.O_ACCMODE != os.O_WRONLY:
            try:
                prefix = os.pread(fd, 16, 0)
                after = os.fstat(fd)
            except OSError as error:
                raise BackupRefused('Readable descriptor contents are unobservable') from error
            if (before.st_dev, before.st_ino) != (after.st_dev, after.st_ino):
                raise BackupRefused('Descriptor was reused during SQLite attribution')
            if prefix == b'SQLite format 3\x00':
                kind = 'main'
            elif prefix[:4] in (b'\x37\x7f\x06\x82', b'\x37\x7f\x06\x83'):
                kind = 'wal'
        result[fd] = {'device': before.st_dev, 'inode': before.st_ino,
                      'flags': flags, 'kind': kind, 'regular': stat.S_ISREG(before.st_mode)}
    return result


def _bind_source(connection, baseline, guard):
    observed = _database_descriptors()
    identity = (guard.source_identity.st_dev, guard.source_identity.st_ino)
    mains = [(fd, entry) for fd, entry in observed.items()
             if entry['kind'] == 'main' and fd != guard.source_fd]
    if len(mains) != 1 or mains[0][0] in baseline:
        raise BackupRefused('Exactly one newly acquired SQLite main descriptor is required')
    native_fd, native = mains[0]
    if ((native['device'], native['inode']) != identity
            or native['flags'] & os.O_ACCMODE != os.O_RDONLY):
        raise BackupRefused('Actual SQLite main descriptor differs from pinned read-only source')
    if guard.source_native_fd not in (None, native_fd):
        raise BackupRefused('SQLite main descriptor changed during transaction acquisition')
    filename = connection.execute('PRAGMA database_list').fetchall()
    expected_name = str(Path(os.readlink(f'/proc/self/fd/{guard.source_parent}')) / guard.source_name)
    if filename != [(0, 'main', expected_name)]:
        raise BackupRefused('SQLite canonical main filename differs from the anchored source')
    auxiliary = []
    for fd, entry in observed.items():
        if fd in baseline or fd == native_fd or not entry['regular']:
            continue
        match = None
        for suffix in ('-wal', '-shm'):
            name = guard.source_name + suffix
            try:
                current = os.stat(name, dir_fd=guard.source_parent, follow_symlinks=False)
            except FileNotFoundError:
                continue
            if (stat.S_ISREG(current.st_mode) and current.st_uid == os.getuid() and current.st_nlink == 1
                    and (entry['device'], entry['inode']) == (current.st_dev, current.st_ino)):
                match = (fd, name, (current.st_dev, current.st_ino))
                break
        if match is None:
            raise BackupRefused('New SQLite descriptor is outside the exact source main/WAL/SHM set')
        auxiliary.append(match)
    guard.source_native_fd = native_fd
    guard.source_auxiliary_fds = auxiliary
    guard.source_binding = {'method': 'new-sqlite-main-descriptor-v1', 'device': identity[0],
                            'inode': identity[1], 'read_only': True, 'descriptor_pool_refused': True,
                            'auxiliary_descriptors': [{'kind': name.rsplit('-', 1)[-1],
                                                       'device': item[0], 'inode': item[1]}
                                                      for _, name, item in auxiliary]}
    guard.check()


def _source_connection(guard):
    baseline = _database_descriptors()
    if (baseline.get(guard.source_fd, {}).get('kind') != 'main'
            or any(entry['kind'] in ('main', 'wal') and fd != guard.source_fd
                   for fd, entry in baseline.items())):
        raise BackupRefused('Run maintenance backup in a process without existing SQLite connections/descriptors')
    connection = _connection(guard.source_parent, guard.source_name, guard, readonly=True)
    try:
        _bind_source(connection, baseline, guard)
        connection.execute('BEGIN')
        # Begin a real source read before the second FD observation, including
        # any lazily opened WAL. Never infer source ownership from a pathname.
        connection.execute('PRAGMA page_count').fetchone()
        _bind_source(connection, baseline, guard)
        return connection
    except BaseException:
        connection.close()
        guard.source_native_fd = None
        raise


def _close_source(connection, guard):
    try:
        connection.close()
    finally:
        guard.source_native_fd = None
        guard.source_auxiliary_fds = []


def _inventory(connection, guard):
    digest = hashlib.sha256(b'9to1-runs-inventory-v1\0')
    count = 0
    previous = None
    for identity, size, kind in connection.execute(
        'SELECT substr(id,1,4097), length(CAST(id AS BLOB)), typeof(id) FROM runs ORDER BY id COLLATE BINARY'
    ):
        if kind != 'text' or not isinstance(identity, str) or not identity or identity == previous:
            raise BackupRefused('The runs table has an invalid or duplicate identity')
        if size > 4096:
            raise BackupRefused('Run identity exceeds the supported inventory bound')
        raw = identity.encode('utf-8')
        if len(raw) != size:
            raise BackupRefused('Run identity could not be read exactly')
        digest.update(struct.pack('>Q', len(raw)))
        digest.update(raw)
        count += 1
        previous = identity
        if count % 512 == 0:
            guard.check()
    guard.check()
    return {'count': count, 'sha256': digest.hexdigest(), 'encoding': 'sorted-utf8-u64be-length-v1'}


def _integrity(connection, guard, *, full=False):
    guard.check()
    result = list(connection.execute('PRAGMA ' + ('integrity_check' if full else 'quick_check')))
    if result != [('ok',)]:
        raise BackupRefused('SQLite integrity verification failed')
    guard.check()


def _new_file(directory_fd, name):
    return os.open(name, os.O_RDWR | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW | os.O_CLOEXEC, 0o600, dir_fd=directory_fd)


def _write_all(fd, raw):
    view = memoryview(raw)
    while view:
        count = os.write(fd, view)
        if count <= 0:
            raise OSError('Incomplete file write')
        view = view[count:]


def _json_new(directory_fd, name, value):
    raw = (json.dumps(value, sort_keys=True, indent=2, allow_nan=False) + '\n').encode()
    if len(raw) > METADATA_ALLOWANCE:
        raise BackupRefused('Maintenance metadata exceeds its bound')
    fd = _new_file(directory_fd, name)
    try:
        _write_all(fd, raw)
        os.fsync(fd)
    finally:
        os.close(fd)
    return hashlib.sha256(raw).hexdigest()


def _hash(fd, guard, maximum):
    # A duplicate descriptor shares a cursor; verification owns its byte offset.
    digest, count = hashlib.sha256(), 0
    while True:
        guard.check()
        raw = os.pread(fd, CHUNK, count)
        if not raw:
            break
        count += len(raw)
        if count > maximum:
            raise BackupRefused('File exceeds its supported byte bound')
        digest.update(raw)
    return count, digest.hexdigest()


class _ArchiveWriter:
    def __init__(self, fd, guard):
        self.fd, self.guard = fd, guard
        self.size, self.digest = 0, hashlib.sha256()

    def write(self, raw):
        if self.fd is None:
            raise BackupRefused('Compressed archive writer is closed')
        self.guard.check()
        if self.size + len(raw) > MAX_ARCHIVE:
            raise BackupRefused('Compressed archive exceeds 512 MiB; partial archive retained')
        _write_all(self.fd, raw)
        self.size += len(raw)
        self.digest.update(raw)
        return len(raw)

    def flush(self):
        if self.fd is None:
            raise BackupRefused('Compressed archive writer is closed')
        os.fsync(self.fd)

    def close(self):
        # The caller owns the descriptor. Retire this borrowed writer even if
        # gzip construction fails and its finalizer runs after descriptor reuse.
        self.fd = None


def _compress(snapshot_fd, archive_fd, guard):
    guard.phase = 'compression'
    os.lseek(snapshot_fd, 0, os.SEEK_SET)
    writer = _ArchiveWriter(archive_fd, guard)
    try:
        with gzip.GzipFile(filename='', mode='wb', fileobj=writer, mtime=0, compresslevel=6) as compressed:
            while True:
                guard.check()
                raw = os.read(snapshot_fd, CHUNK)
                if not raw:
                    break
                compressed.write(raw)
    finally:
        writer.close()
    os.fsync(archive_fd)
    return {'bytes': writer.size, 'sha256': writer.digest.hexdigest(), 'format': 'gzip'}


def _roundtrip(archive_fd, tmp_fd, snapshot, expected_runs, guard):
    guard.phase = 'roundtrip'
    restored_fd = _new_file(tmp_fd, 'roundtrip.sqlite3')
    try:
        os.lseek(archive_fd, 0, os.SEEK_SET)
        with os.fdopen(os.dup(archive_fd), 'rb', closefd=True) as stream, gzip.GzipFile(fileobj=stream, mode='rb') as compressed:
            size, digest = 0, hashlib.sha256()
            while True:
                guard.check()
                raw = compressed.read(CHUNK)
                if not raw:
                    break
                size += len(raw)
                if size > snapshot['bytes'] or size > MAX_SOURCE:
                    raise BackupRefused('Round-trip image exceeds its exact expected size')
                _write_all(restored_fd, raw)
                digest.update(raw)
            os.fsync(restored_fd)
        if size != snapshot['bytes'] or digest.hexdigest() != snapshot['sha256']:
            raise BackupRefused('Round-trip uncompressed image differs from the verified snapshot')
        connection = _connection(tmp_fd, 'roundtrip.sqlite3', guard, readonly=True)
        try:
            if connection.execute('PRAGMA journal_mode').fetchone() != ('delete',):
                raise BackupRefused('Round-trip image is not a standalone DELETE-journal database')
            _integrity(connection, guard, full=True)
            if _inventory(connection, guard) != expected_runs:
                raise BackupRefused('Round-trip exact run-ID inventory differs')
        finally:
            connection.close()
    finally:
        os.close(restored_fd)


def _rename_new(parent_fd, source, destination):
    libc = ctypes.CDLL(None, use_errno=True)
    rename = getattr(libc, 'renameat2', None)
    if rename is None:
        raise BackupRefused('Atomic no-replace directory publication is unavailable')
    rename.argtypes = [ctypes.c_int, ctypes.c_char_p, ctypes.c_int, ctypes.c_char_p, ctypes.c_uint]
    rename.restype = ctypes.c_int
    if rename(parent_fd, os.fsencode(source), parent_fd, os.fsencode(destination), 1) != 0:
        error = ctypes.get_errno()
        raise OSError(error, 'No-replace backup publication refused: ' + os.strerror(error))


def _publication_state(parent_fd, attempt, destination, attempt_fd):
    """Reconcile a lost rename acknowledgement without writing through its FD."""
    try:
        owned = os.fstat(attempt_fd)
        def same(name):
            try:
                observed = os.stat(name, dir_fd=parent_fd, follow_symlinks=False)
            except FileNotFoundError:
                return False
            return (stat.S_ISDIR(observed.st_mode)
                    and (observed.st_dev, observed.st_ino) == (owned.st_dev, owned.st_ino))
        if same(destination):
            return True
        if same(attempt):
            return False
    except BaseException:
        pass
    return None  # Unknown effect; never mutate either possible published name.


def backup(source, destination, *, timeout=MAX_SECONDS, cancel=None):
    """Publish a verified new bundle. Never overwrites, restores, or deletes data."""
    source, destination = _path(source), _path(destination)
    if type(timeout) not in (int, float) or not 0 < timeout <= MAX_SECONDS:
        raise BackupRefused('Duration must be positive and no more than 120 seconds')
    started = time.monotonic()
    published, complete, verified = False, False, False
    publication_attempted = False
    attempt, tmp_path, guard, attempt_fd = None, None, None, None
    cleanup_attempted = False
    with ExitStack() as stack:
        source_parent = _directory(source.parent)
        stack.callback(os.close, source_parent)
        source_fd = os.open(source.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=source_parent)
        stack.callback(os.close, source_fd)
        parent = _directory(destination.parent)
        stack.callback(os.close, parent)
        info = os.fstat(parent)
        if info.st_uid != os.getuid() or info.st_mode & 0o077:
            raise BackupRefused('Destination parent must be a private directory owned by this account')
        destination_mount = _mount(parent)
        if destination_mount['filesystem'] != 'ext4':
            raise BackupRefused('Maintenance archive destination must be an observed ext4 filesystem')
        ram = _directory(RAM_ROOT)
        stack.callback(os.close, ram)
        tmpfs = _tmpfs(ram)
        guard = _Guard(source_fd, source_parent, source.name, parent, ram, started + timeout, cancel)
        guard.check()
        lock = os.open('.9to1-maintenance-backup.lock', os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC,
                       0o600, dir_fd=parent)
        stack.callback(os.close, lock)
        lock_info = _regular(lock, private=True)
        if lock_info.st_size != 0:
            raise BackupRefused('Maintenance lock is not an empty private file')
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        lock_current = os.stat('.9to1-maintenance-backup.lock', dir_fd=parent, follow_symlinks=False)
        if (lock_current.st_dev, lock_current.st_ino, lock_current.st_nlink) != (lock_info.st_dev, lock_info.st_ino, 1):
            raise BackupRefused('Maintenance lock identity changed')
        if _exists(parent, destination.name):
            raise BackupRefused('Backup destination already exists; nothing will be overwritten')
        try:
            with ExitStack() as databases:
                live = _source_connection(guard)
                databases.callback(_close_source, live, guard)
                page_size = live.execute('PRAGMA page_size').fetchone()[0]
                pages = live.execute('PRAGMA page_count').fetchone()[0]
                logical = page_size * pages
                if not 0 < logical <= MAX_SOURCE:
                    raise BackupRefused('Logical source snapshot exceeds 2 GiB or is empty')
                # Two images plus one image's possible SQLite journal headroom.
                guard.ram_budget = 3 * logical + SQLITE_ALLOWANCE
                guard.check()
                expected_runs = _inventory(live, guard)
                snapshot_at = time.time()
                journal = live.execute('PRAGMA journal_mode').fetchone()[0]
                token = uuid.uuid4().hex
                ram_name = '9to1-maintenance-' + token
                os.mkdir(ram_name, 0o700, dir_fd=ram)
                tmp_path = RAM_ROOT / ram_name
                tmp_fd = os.open(ram_name, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=ram)
                stack.callback(os.close, tmp_fd)
                guard.tmp_fd = tmp_fd
                attempt = '.' + destination.name + '.' + token + '.incomplete'
                os.mkdir(attempt, 0o700, dir_fd=parent)
                attempt_fd = os.open(attempt, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=parent)
                stack.callback(os.close, attempt_fd)
                _json_new(attempt_fd, 'attempt.json', {'schema': SCHEMA, 'source': str(source), 'destination': str(destination),
                          'phase': 'incomplete', 'pid': os.getpid(),
                          'process_start_ticks': int(Path('/proc/self/stat').read_text().rpartition(')')[2].split()[19]),
                          'boot_id': Path('/proc/sys/kernel/random/boot_id').read_text().strip(),
                          'ram_scratch': str(tmp_path), 'verified': False})
                os.fsync(parent)
                copy_fd = _new_file(tmp_fd, 'snapshot.sqlite3')
                os.close(copy_fd)
                copied = _connection(tmp_fd, 'snapshot.sqlite3', guard, readonly=False)
                try:
                    guard.phase = 'sqlite-backup'
                    def progress(status, remaining, total):
                        if total * page_size > MAX_SOURCE:
                            raise BackupRefused('Backup page count exceeds the source bound')
                        guard.check()
                    live.backup(copied, pages=256, progress=progress, sleep=0.01)
                    guard.phase = 'snapshot-verification'
                    if copied.execute('PRAGMA journal_mode=DELETE').fetchone() != ('delete',):
                        raise BackupRefused('SQLite did not make the private copy standalone')
                    _integrity(copied, guard)
                    if _inventory(copied, guard) != expected_runs:
                        raise BackupRefused('Backup exact run-ID inventory differs from its source transaction')
                finally:
                    copied.close()
                live.execute('ROLLBACK')  # End only this read transaction, not the source writer.
                guard.check()
            snapshot_fd = os.open('snapshot.sqlite3', os.O_RDONLY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=tmp_fd)
            stack.callback(os.close, snapshot_fd)
            _regular(snapshot_fd, private=True)
            size, digest = _hash(snapshot_fd, guard, MAX_SOURCE)
            snapshot = {'bytes': size, 'sha256': digest, 'journal_mode': 'delete'}
            archive_fd = _new_file(attempt_fd, 'state.sqlite3.gz')
            stack.callback(os.close, archive_fd)
            guard.archive_fd = archive_fd
            archive = _compress(snapshot_fd, archive_fd, guard)
            complete = True
            guard.archive_complete = True
            _roundtrip(archive_fd, tmp_fd, snapshot, expected_runs, guard)
            archive_size, archive_hash = _hash(archive_fd, guard, MAX_ARCHIVE)
            if (archive_size, archive_hash) != (archive['bytes'], archive['sha256']):
                raise BackupRefused('Compressed bytes changed during verification')
            verified = True
            reserved_ram = guard.ram_budget
            guard.phase = 'ram-cleanup'
            cleanup_attempted = True
            shutil.rmtree(tmp_path)
            tmp_path = None
            guard.ram_budget = SQLITE_ALLOWANCE  # No further image allocation is possible.
            guard.phase = 'publication'
            guard.check()
            receipt = {'schema': SCHEMA, 'verification_complete': True, 'source': str(source),
                       'source_identity': {'device': guard.source_identity.st_dev, 'inode': guard.source_identity.st_ino},
                       'source_connection_binding': guard.source_binding,
                       'source_journal_mode': journal, 'source_consistency': 'sqlite-read-transaction-and-backup',
                       'snapshot_observed_unix': snapshot_at,
                       'snapshot': snapshot, 'archive': {**archive, 'name': 'state.sqlite3.gz'}, 'runs': expected_runs,
                       'checks': {'snapshot_quick_check': True, 'roundtrip_integrity_check': True,
                                  'roundtrip_full_sha256': True, 'exact_run_inventory': True},
                       'limits': {'source_bytes': MAX_SOURCE, 'archive_bytes': MAX_ARCHIVE, 'seconds': timeout,
                                  'host_ram_floor': RAM_FLOOR, 'disk_floor': DISK_FLOOR, 'disk_margin': DISK_MARGIN,
                                  'reserved_ram_bytes': reserved_ram},
                       'tmpfs': tmpfs, 'destination_mount': destination_mount,
                       'minimum_observed': guard.minimum, 'sqlite_version': sqlite3.sqlite_version,
                       'elapsed_seconds': time.monotonic() - started, 'automatic_restore': False}
            receipt_hash = _json_new(attempt_fd, 'receipt.json', receipt)
            os.unlink('attempt.json', dir_fd=attempt_fd)
            os.fchmod(archive_fd, 0o400)
            os.chmod('receipt.json', 0o400, dir_fd=attempt_fd, follow_symlinks=False)
            os.fsync(archive_fd)
            os.fsync(attempt_fd)
            guard.check()
            os.fchmod(attempt_fd, 0o500)
            publication_attempted = True
            _rename_new(parent, attempt, destination.name)
            published = True
            os.fsync(parent)
            return {'ok': True, 'bundle': str(destination), 'archive': archive,
                    'receipt_sha256': receipt_hash, 'runs': expected_runs, 'duration_seconds': time.monotonic() - started}
        except BaseException as error:
            actual = guard.interruption or error
            if publication_attempted and not published:
                published = _publication_state(parent, attempt, destination.name, attempt_fd)
            failure = {'schema': SCHEMA, 'ok': False, 'phase': guard.phase, 'reason': str(actual)[:2048],
                       'published': published, 'publication_attempted': publication_attempted,
                       'archive_complete': complete, 'archive_verified': verified,
                       'destination': str(destination), 'attempt': str(destination.parent/attempt) if attempt else None,
                       'ram_scratch': str(tmp_path) if tmp_path else None,
                       'minimum_observed': guard.minimum, 'automatic_restore': False}
            if attempt_fd is not None and published is False:
                try:
                    os.fchmod(attempt_fd, 0o700)
                    # Never consume the retained disk margin just to write a diagnostic.
                    if _resources(parent, ram)['disk_free'] >= DISK_FLOOR + DISK_MARGIN + METADATA_ALLOWANCE:
                        _json_new(attempt_fd, 'failure.json', failure)
                        os.fsync(attempt_fd)
                        os.fsync(parent)
                except BaseException:
                    pass  # Incomplete name and caller error still carry no success claim.
            refused = BackupRefused(str(actual), outcome=failure)
            raise refused from actual
        finally:
            if tmp_path is not None and not cleanup_attempted:
                # Fresh attempt-owned RAM scratch only; never archive/source/runtime data.
                try:
                    shutil.rmtree(tmp_path)
                except OSError:
                    pass  # Retained private scratch is identified by the failure receipt.


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', required=True)
    parser.add_argument('--output', required=True, help='New immutable bundle directory in a private existing parent')
    parser.add_argument('--timeout-seconds', type=float, default=MAX_SECONDS)
    args = parser.parse_args(argv)
    def interrupted(signum, frame):
        raise BackupRefused(f'Interrupted by signal {signum}; no automatic restore')
    signal.signal(signal.SIGTERM, interrupted)
    signal.signal(signal.SIGALRM, interrupted)
    if 0 < args.timeout_seconds <= MAX_SECONDS:
        signal.setitimer(signal.ITIMER_REAL, args.timeout_seconds)
    try:
        result = backup(args.source, args.output, timeout=args.timeout_seconds)
        signal.setitimer(signal.ITIMER_REAL, 0)
        print(json.dumps(result, sort_keys=True))
        return 0
    except (BackupRefused, OSError, sqlite3.Error, KeyboardInterrupt) as error:
        print(json.dumps(getattr(error, 'outcome', None) or {'ok': False, 'reason': str(error)}, sort_keys=True), file=sys.stderr)
        return 1
    finally:
        signal.setitimer(signal.ITIMER_REAL, 0)


if __name__ == '__main__':
    raise SystemExit(main())
