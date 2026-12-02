"""Real fresh-child SQLite/gzip/lease fixtures; capacity observations are explicit."""
import contextlib
import errno
import gzip
import hashlib
import json
import os
from pathlib import Path
import signal
import sqlite3
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from unittest import mock

import maintenance_backup
import training_context_snapshot as context


class PublicationTests(unittest.TestCase):
    def test_visible_permit_and_ready_do_not_change_metadata_during_reader_verification(self):
        for name in ('permit.json', 'ready.json'):
            with self.subTest(name=name), tempfile.TemporaryDirectory() as directory:
                fd = context._directory(Path(directory))
                visible, reading, finished = threading.Event(), threading.Event(), threading.Event()
                errors, observed = {}, {}
                real_fsync, real_read = os.fsync, os.read
                def fsync(item):
                    result = real_fsync(item)
                    if item == fd and threading.current_thread().name == 'context-publisher':
                        visible.set()
                        if not reading.wait(3): raise RuntimeError('reader did not reach its pinned read')
                        time.sleep(.005)  # Distinct filesystem timestamp even on a fast tmpfs.
                    return result
                def read(item, size):
                    if threading.current_thread().name == 'context-reader':
                        reading.set()
                        if not finished.wait(3): raise RuntimeError('publisher did not finish cleanup')
                    return real_read(item, size)
                def publish():
                    try: context._publish(fd, name, {'original':'exact value'})
                    except BaseException as error: errors['writer'] = repr(error)
                    finally: finished.set()
                def consume():
                    try: observed['value'] = context._document(fd, name)
                    except BaseException as error: errors['reader'] = repr(error)
                writer = threading.Thread(target=publish, name='context-publisher')
                reader = threading.Thread(target=consume, name='context-reader')
                try:
                    with mock.patch.object(context.os, 'fsync', side_effect=fsync), \
                            mock.patch.object(context.os, 'read', side_effect=read):
                        writer.start()
                        self.assertTrue(visible.wait(3))
                        reader.start()
                        writer.join(4); reader.join(4)
                    self.assertFalse(writer.is_alive() or reader.is_alive())
                    self.assertEqual(errors, {})
                    self.assertEqual(observed['value'], {'original':'exact value'})
                    self.assertEqual(os.stat(name, dir_fd=fd).st_nlink, 1)
                    self.assertEqual(sorted(os.listdir(directory)), [name])
                finally:
                    reading.set(); finished.set()
                    if writer.is_alive(): writer.join(4)
                    if reader.is_alive(): reader.join(4)
                    os.close(fd)

    def test_no_replace_collision_and_lost_rename_ack_preserve_original_inode(self):
        with tempfile.TemporaryDirectory() as directory:
            fd = context._directory(Path(directory))
            real = context._rename_new
            def lost(parent, source, target):
                real(parent, source, target)
                raise OSError('lost rename acknowledgement')
            try:
                with mock.patch.object(context, '_rename_new', side_effect=lost), \
                        self.assertRaisesRegex(OSError, 'lost rename'):
                    context._publish(fd, 'permit.json', {'exact':True})
                before = os.stat('permit.json', dir_fd=fd)
                self.assertEqual(context._document(fd, 'permit.json'), {'exact':True})
                context._publish(fd, 'permit.json', {'exact':True})
                with self.assertRaisesRegex(context.CaptureRefused, 'Existing context artifact differs'):
                    context._publish(fd, 'permit.json', {'exact':False})
                after = os.stat('permit.json', dir_fd=fd)
                fields = lambda info: (info.st_dev,info.st_ino,info.st_size,info.st_mtime_ns,info.st_ctime_ns,info.st_nlink)
                self.assertEqual(fields(before), fields(after))
                self.assertEqual(sorted(os.listdir(directory)), ['permit.json'])
            finally: os.close(fd)

    def test_a_genuine_metadata_mutation_during_read_still_refuses(self):
        with tempfile.TemporaryDirectory() as directory:
            fd = context._directory(Path(directory))
            context._publish(fd, 'ready.json', {'exact':True})
            real = os.read
            changed = False
            def mutate(item, maximum):
                nonlocal changed
                if not changed:
                    changed = True
                    os.chmod('ready.json', 0o600, dir_fd=fd, follow_symlinks=False)
                return real(item, maximum)
            try:
                with mock.patch.object(context.os, 'read', side_effect=mutate), \
                        self.assertRaisesRegex(context.CaptureRefused, 'changed while read'):
                    context._document(fd, 'ready.json')
            finally: os.close(fd)

    def test_unavailable_atomic_publication_refuses_without_a_link_fallback(self):
        def unsupported(*args):
            context.ctypes.set_errno(errno.ENOSYS)
            return -1
        for library, expected in ((object(), context.CaptureRefused),
                                  (mock.Mock(renameat2=unsupported), OSError)):
            with self.subTest(expected=expected), tempfile.TemporaryDirectory() as directory:
                fd = context._directory(Path(directory))
                try:
                    with mock.patch.object(context.ctypes, 'CDLL', return_value=library), \
                            mock.patch.object(context.os, 'link', side_effect=AssertionError('No fallback')), \
                            self.assertRaises(expected):
                        context._publish(fd, 'permit.json', {'exact':True})
                    self.assertEqual(os.listdir(directory), [])
                finally: os.close(fd)


class ContextTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=Path(__file__).resolve().parents[3])
        self.root = Path(self.temp.name)
        self.state = self.root/'state'
        self.state.mkdir(mode=0o700)
        self.db = sqlite3.connect(self.state/'service.sqlite3')
        self.db.execute('PRAGMA journal_mode=WAL')
        self.db.execute('CREATE TABLE runs(id TEXT PRIMARY KEY, payload BLOB)')
        self.db.executemany('INSERT INTO runs VALUES(?,?)', [('retained-a', b'a'*8192), ('retained-b', b'b'*8192)])
        self.db.execute('CREATE TABLE config(k TEXT PRIMARY KEY, value TEXT)')
        self.db.execute('INSERT INTO config VALUES(?,?)', ('objective', '{"phase":"baseline","updates":0}'))
        self.db.commit()
        self.owner = 'gate-context-fixture'
        self.handoff = {'context_format': context.FORMAT, 'resource_owner': self.owner,
                        'model': 'fixture-cpu', 'process': {'pid': 123, 'starttime_ticks': 456},
                        'profile_sha256': 'a'*64}
        self.context_source = Path(context.__file__).read_bytes()
        self.helper = self.root/'fixture_maintenance.py'
        self.helper_base = Path(maintenance_backup.__file__).read_bytes()
        # Only admitted headroom observations are replaced. ext4/tmpfs, WAL,
        # descriptor custody, subprocesses, gzip, hashes, and integrity are real.
        self.helper_extra = b'''\n_real_resources = _resources
def _resources(disk_fd, ram_fd):
    return {**_real_resources(disk_fd, ram_fd), 'disk_free':150*GIB, 'ram_available':32*GIB}
'''
        self.helper.write_bytes(self.helper_base+self.helper_extra)
        self.sources = mock.patch.object(context, '_sources', side_effect=self.source_inputs)
        self.sources.start()

    def tearDown(self):
        self.sources.stop()
        self.db.close()
        for path in self.root.rglob('*'):
            if path.is_dir() and not path.is_symlink():
                path.chmod(0o700)
        self.temp.cleanup()

    def source_inputs(self):
        raws = {'context': self.context_source, 'maintenance': self.helper.read_bytes()}
        paths = {'context': Path(context.__file__).resolve(), 'maintenance': self.helper}
        return ({key: {'path': str(paths[key]), 'sha256': context.digest(value)}
                 for key, value in raws.items()}, raws)

    @property
    def folder(self):
        identity = {'owner': self.owner, 'model': self.handoff['model']}
        return self.state/'training-context'/(context.digest(context.canonical(identity))+'.gzip')

    def capture(self, **kwargs):
        return context.capture(self.state, self.owner, self.handoff, **kwargs)

    def read(self, name):
        return json.loads((self.folder/name).read_text())

    def assert_settled(self):
        witness = self.read('ready.json')
        fd = context._directory(self.folder)
        try:
            self.assertTrue(context._settled(fd, witness))
        finally:
            os.close(fd)
        return witness

    def test_real_fresh_child_archives_exact_wal_context_before_return(self):
        result = self.capture()
        witness = self.assert_settled()
        self.assertEqual(result['process'], witness)
        self.assertEqual(result['format'], context.FORMAT)
        self.assertEqual(result['owner'], self.owner)
        self.assertEqual(result['model'], self.handoff['model'])
        self.assertTrue(result['process_stop_verified'])
        self.assertFalse(result['automatic_restore'] or result['kv_preserved'])
        encoded = Path(result['path']).read_bytes()
        self.assertEqual(hashlib.sha256(encoded).hexdigest(), result['sha256'])
        raw = gzip.decompress(encoded)
        self.assertEqual((hashlib.sha256(raw).hexdigest(), len(raw)),
                         (result['decoded_sha256'], result['decoded_bytes']))
        restored = self.root/'readback.sqlite3'
        restored.write_bytes(raw)
        with contextlib.closing(sqlite3.connect(restored)) as db:
            self.assertEqual(db.execute('PRAGMA integrity_check').fetchone(), ('ok',))
            self.assertEqual(db.execute('SELECT id FROM runs ORDER BY id').fetchall(),
                             [('retained-a',), ('retained-b',)])
            self.assertEqual(db.execute('SELECT value FROM config').fetchone(),
                             ('{"phase":"baseline","updates":0}',))
        proof = json.loads(Path(result['maintenance_receipt']['path']).read_text())
        self.assertTrue(proof['source_connection_binding']['descriptor_pool_refused'])
        self.assertEqual(proof['source_connection_binding']['method'], 'new-sqlite-main-descriptor-v1')
        self.assertEqual(self.db.execute('PRAGMA journal_mode').fetchone(), ('wal',))
        self.assertEqual(self.db.execute('SELECT count(*) FROM runs').fetchone(), (2,))

    def test_completed_restart_reconciles_without_another_child_or_copy(self):
        first = self.capture()
        with mock.patch.object(context.subprocess, 'Popen', side_effect=AssertionError('No redispatch')):
            second = self.capture()
        self.assertEqual(first, second)
        self.assertEqual(len(list(self.folder.glob('bundle'))), 1)
        self.assert_settled()

    def test_lost_checkpoint_publication_ack_reconciles_exact_existing_bytes(self):
        original = context._publish
        def lost(fd, name, value, **kwargs):
            answer = original(fd, name, value, **kwargs)
            if name == 'checkpoint.json':
                raise OSError('lost checkpoint acknowledgement')
            return answer
        with mock.patch.object(context, '_publish', side_effect=lost), self.assertRaisesRegex(OSError, 'lost checkpoint'):
            self.capture()
        self.assert_settled()
        retained = self.read('checkpoint.json')
        self.assertFalse((self.folder/'cancel.json').exists())
        with mock.patch.object(context.subprocess, 'Popen', side_effect=AssertionError('No redispatch')):
            self.assertEqual(self.capture(), retained)

    def test_start_then_raise_never_permits_capture_and_settles_exact_child(self):
        original = subprocess.Popen
        issued = []
        def lost(*args, **kwargs):
            child = original(*args, **kwargs)
            issued.append(child)
            raise OSError('lost start acknowledgement')
        with mock.patch.object(context.subprocess, 'Popen', side_effect=lost), self.assertRaisesRegex(OSError, 'lost start'):
            self.capture()
        self.assertEqual(len(issued), 1)
        issued[0].wait(timeout=3)
        self.assert_settled()
        self.assertFalse((self.folder/'permit.json').exists())
        self.assertFalse((self.folder/'bundle').exists())
        with mock.patch.object(context.subprocess, 'Popen', side_effect=AssertionError('No redispatch')):
            with self.assertRaisesRegex(context.CaptureRefused, 'cancelled'):
                self.capture()

    def test_descriptor_permission_race_after_child_exit_preserves_original_start_error(self):
        original_popen, original_open = subprocess.Popen, os.open
        issued, denied = [], []
        def lost(*args, **kwargs):
            child = original_popen(*args, **kwargs)
            issued.append(child)
            cutoff = time.monotonic()+3
            while not (self.folder/'ready.json').exists() and time.monotonic() < cutoff:
                time.sleep(0.001)
            self.assertTrue((self.folder/'ready.json').exists())
            raise OSError('lost start acknowledgement')
        def exiting_open(path, flags, *args, **kwargs):
            if issued and str(path).startswith(f'/proc/{issued[0].pid}/fd/'):
                # The real child observes cancel.json and exits after its live
                # command check, before the parent's sealed-descriptor open.
                cutoff = time.monotonic()+3
                while time.monotonic() < cutoff:
                    identity = context._identity(issued[0].pid)
                    if identity and identity['state'] == 'Z':
                        break
                    time.sleep(0.001)
                self.assertEqual(identity['state'], 'Z')
                try:
                    return original_open(path, flags, *args, **kwargs)
                except PermissionError as error:
                    denied.append(error.errno)
                    raise
            return original_open(path, flags, *args, **kwargs)
        try:
            with mock.patch.object(context.subprocess, 'Popen', side_effect=lost), \
                    mock.patch.object(context.os, 'open', side_effect=exiting_open), \
                    self.assertRaisesRegex(OSError, 'lost start'):
                self.capture()
        finally:
            for child in issued:
                if child.poll() is None:
                    child.terminate()
                child.wait(timeout=3)
        self.assertEqual(denied, [errno.EACCES])
        self.assert_settled()
        self.assertFalse((self.folder/'permit.json').exists())
        self.assertFalse((self.folder/'bundle').exists())

    def test_descriptor_permission_denial_for_live_child_remains_unverified(self):
        original_popen, original_open = subprocess.Popen, os.open
        issued, denied = [], []
        def lost(*args, **kwargs):
            child = original_popen(*args, **kwargs)
            issued.append(child)
            cutoff = time.monotonic()+3
            while not (self.folder/'ready.json').exists() and time.monotonic() < cutoff:
                time.sleep(0.001)
            self.assertTrue((self.folder/'ready.json').exists())
            child.send_signal(signal.SIGSTOP)
            while time.monotonic() < cutoff:
                identity = context._identity(child.pid)
                if identity and identity['state'] in ('T', 't'):
                    break
                time.sleep(0.001)
            self.assertIn(identity['state'], ('T', 't'))
            raise OSError('lost start acknowledgement')
        def denied_open(path, flags, *args, **kwargs):
            if issued and str(path).startswith(f'/proc/{issued[0].pid}/fd/'):
                denied.append(str(path))
                raise PermissionError(errno.EACCES, 'fixture live descriptor denied', str(path))
            return original_open(path, flags, *args, **kwargs)
        try:
            with mock.patch.object(context.subprocess, 'Popen', side_effect=lost), \
                    mock.patch.object(context.os, 'open', side_effect=denied_open), \
                    mock.patch.object(context, '_signal', side_effect=AssertionError('Unverified child must not receive a signal')), \
                    self.assertRaisesRegex(PermissionError, 'fixture live descriptor denied'):
                self.capture()
            self.assertGreater(len(denied), 1, 'A live denial must remain uncertain through bounded retries')
            self.assertIsNone(issued[0].poll())
            fd = context._directory(self.folder)
            try:
                self.assertFalse(context._settled(fd, self.read('ready.json')))
            finally:
                os.close(fd)
        finally:
            for child in issued:
                child.send_signal(signal.SIGCONT)
                child.wait(timeout=3)
        self.assert_settled()
        self.assertEqual(len(issued), 1)
        self.assertTrue((self.folder/'cancel.json').is_file())
        self.assertFalse((self.folder/'permit.json').exists())
        self.assertFalse((self.folder/'bundle').exists())
        self.assertFalse((self.folder/'checkpoint.json').exists())
        with mock.patch.object(context.subprocess, 'Popen', side_effect=AssertionError('No redispatch')):
            with self.assertRaisesRegex(context.CaptureRefused, 'cancelled'):
                self.capture()

    def _failed_live_verification_then_exact_settlement(self, escalation, command_mismatch=False, pidfd_exit=False):
        """Force a real still-live observation before a later exact child exit."""
        original_popen, original_open = subprocess.Popen, os.open
        original_read_bytes = Path.read_bytes
        original_pidfd_open, original_pidfd_send_signal = os.pidfd_open, signal.pidfd_send_signal
        original_settled, original_verify, original_signal = context._settled, context._verify_live, context._signal
        issued, denied, observations, verified, signals = [], [], [], [], []
        lookup_errors = []
        opened = 0
        released = False

        def lost(*args, **kwargs):
            child = original_popen(*args, **kwargs)
            issued.append(child)
            cutoff = time.monotonic()+3
            while not (self.folder/'ready.json').exists() and time.monotonic() < cutoff:
                time.sleep(0.001)
            self.assertTrue((self.folder/'ready.json').exists())
            child.send_signal(signal.SIGSTOP)
            while time.monotonic() < cutoff:
                identity = context._identity(child.pid)
                if identity and identity['state'] in ('T', 't'):
                    break
                time.sleep(0.001)
            self.assertIn(identity['state'], ('T', 't'))
            raise OSError('lost start acknowledgement before delayed settlement')

        def denied_open(path, flags, *args, **kwargs):
            nonlocal opened
            if not command_mismatch and not pidfd_exit and issued and str(path).startswith(f'/proc/{issued[0].pid}/fd/'):
                opened += 1
                # Escalation first permits the complete live verification and
                # TERM. All later descriptor probes remain denied: no KILL may
                # be sent based on a previous successful verification.
                if not escalation or opened > 1:
                    denied.append(str(path))
                    raise PermissionError(errno.EACCES, 'fixture descriptor not yet settled', str(path))
            return original_open(path, flags, *args, **kwargs)

        def changed_command(path):
            if command_mismatch and issued and str(path) == f'/proc/{issued[0].pid}/cmdline':
                denied.append(str(path))
                return b''
            return original_read_bytes(path)

        def exiting_pidfd(pid, *args, **kwargs):
            nonlocal released
            if pidfd_exit and issued and pid == issued[0].pid:
                witness = self.read('ready.json')
                self.assertTrue(context._same_process(witness))
                self.assertIn(context._identity(pid)['state'], ('T', 't'))
                denied.append('exact child exited before pidfd_open')
                released = True
                issued[0].send_signal(signal.SIGCONT)
                issued[0].wait(timeout=3)
                try:
                    return original_pidfd_open(pid, *args, **kwargs)
                except ProcessLookupError as error:
                    lookup_errors.append(error.errno)
                    raise
            return original_pidfd_open(pid, *args, **kwargs)

        def checked_pidfd_signal(*args, **kwargs):
            self.assertFalse(pidfd_exit, 'An exited child must not receive any pidfd signal')
            return original_pidfd_send_signal(*args, **kwargs)

        def settle_after_observed_false(fd, witness):
            nonlocal released
            result = original_settled(fd, witness)
            if denied:
                observations.append(result)
                if not result and not released:
                    # Do not fabricate a True settlement result. This is the
                    # actual False observed while the exact child holds its
                    # lock. Advance the real child only after that observation,
                    # then return it so Stop must perform a later exact check.
                    self.assertEqual(witness['pid'], issued[0].pid)
                    self.assertTrue(context._same_process(witness))
                    self.assertIn(context._identity(witness['pid'])['state'], ('T', 't'))
                    released = True
                    issued[0].send_signal(signal.SIGCONT)
                    issued[0].wait(timeout=3)
            return result

        def verify(*args, **kwargs):
            answer = original_verify(*args, **kwargs)
            verified.append(True)
            return answer

        def signal_only_after_full_verification(witness, number):
            self.assertGreater(len(verified), len(signals), 'No signal without a fresh complete verification')
            signals.append(number)
            return original_signal(witness, number)

        try:
            with mock.patch.object(context.subprocess, 'Popen', side_effect=lost), \
                    mock.patch.object(context.os, 'open', side_effect=denied_open), \
                    mock.patch.object(context.os, 'pidfd_open', side_effect=exiting_pidfd), \
                    mock.patch.object(context.signal, 'pidfd_send_signal', side_effect=checked_pidfd_signal), \
                    mock.patch.object(Path, 'read_bytes', new=changed_command), \
                    mock.patch.object(context, '_settled', side_effect=settle_after_observed_false), \
                    mock.patch.object(context, '_verify_live', side_effect=verify), \
                    mock.patch.object(context, '_signal', side_effect=signal_only_after_full_verification), \
                    self.assertRaisesRegex(OSError, 'lost start acknowledgement before delayed settlement'):
                self.capture()
        finally:
            for child in issued:
                if child.poll() is None:
                    child.send_signal(signal.SIGCONT)
                    child.terminate()
                child.wait(timeout=3)
        self.assertTrue(denied)
        self.assertEqual(observations, [True] if pidfd_exit else [False, True])
        self.assertEqual(signals, [signal.SIGTERM] if escalation or pidfd_exit else [])
        self.assertEqual(len(verified), 1 if escalation or pidfd_exit else 0)
        self.assertEqual(lookup_errors, [errno.ESRCH] if pidfd_exit else [])
        self.assertEqual(len(issued), 1)
        self.assert_settled()
        self.assertTrue((self.folder/'cancel.json').is_file())
        self.assertFalse((self.folder/'permit.json').exists())
        self.assertFalse((self.folder/'bundle').exists())
        self.assertFalse((self.folder/'checkpoint.json').exists())
        with mock.patch.object(context.subprocess, 'Popen', side_effect=AssertionError('No redispatch')):
            with self.assertRaisesRegex(context.CaptureRefused, 'cancelled'):
                self.capture()

    def test_descriptor_denial_retries_after_still_live_observation_until_exact_settlement(self):
        self._failed_live_verification_then_exact_settlement(escalation=False)

    def test_escalation_descriptor_denial_waits_for_exact_settlement_without_unverified_kill(self):
        self._failed_live_verification_then_exact_settlement(escalation=True)

    def test_empty_command_observation_retries_until_exact_child_settlement(self):
        self._failed_live_verification_then_exact_settlement(escalation=False, command_mismatch=True)

    def test_exit_before_pidfd_open_preserves_original_error_after_exact_settlement(self):
        self._failed_live_verification_then_exact_settlement(escalation=False, pidfd_exit=True)

    def test_persistent_live_command_mismatch_remains_unverified_without_signal(self):
        original_popen, original_read_bytes = subprocess.Popen, Path.read_bytes
        issued, mismatched = [], []
        def lost(*args, **kwargs):
            child = original_popen(*args, **kwargs)
            issued.append(child)
            cutoff = time.monotonic()+3
            while not (self.folder/'ready.json').exists() and time.monotonic() < cutoff:
                time.sleep(0.001)
            self.assertTrue((self.folder/'ready.json').exists())
            child.send_signal(signal.SIGSTOP)
            while time.monotonic() < cutoff:
                identity = context._identity(child.pid)
                if identity and identity['state'] in ('T', 't'):
                    break
                time.sleep(0.001)
            self.assertIn(identity['state'], ('T', 't'))
            raise OSError('lost start acknowledgement')
        def wrong_command(path):
            if issued and str(path) == f'/proc/{issued[0].pid}/cmdline':
                mismatched.append(str(path))
                return b'/different/command\0unrelated-argument\0'
            return original_read_bytes(path)
        try:
            with mock.patch.object(context.subprocess, 'Popen', side_effect=lost), \
                    mock.patch.object(Path, 'read_bytes', new=wrong_command), \
                    mock.patch.object(context, '_signal', side_effect=AssertionError('Mismatched live child must not receive a signal')), \
                    self.assertRaisesRegex(context.CaptureRefused, 'command differs'):
                self.capture()
            self.assertGreater(len(mismatched), 1, 'A persistent mismatch must retain its error through bounded retries')
            self.assertIsNone(issued[0].poll())
            fd = context._directory(self.folder)
            try:
                self.assertFalse(context._settled(fd, self.read('ready.json')))
            finally:
                os.close(fd)
        finally:
            for child in issued:
                if child.poll() is None:
                    child.send_signal(signal.SIGCONT)
                child.wait(timeout=3)
        self.assertEqual(len(issued), 1)
        self.assert_settled()
        self.assertTrue((self.folder/'cancel.json').is_file())
        self.assertFalse((self.folder/'permit.json').exists())
        self.assertFalse((self.folder/'bundle').exists())
        self.assertFalse((self.folder/'checkpoint.json').exists())
        with mock.patch.object(context.subprocess, 'Popen', side_effect=AssertionError('No redispatch')):
            with self.assertRaisesRegex(context.CaptureRefused, 'cancelled'):
                self.capture()

    def test_changed_owner_handoff_or_helper_refuses_without_new_effects(self):
        self.capture()
        with mock.patch.object(context.subprocess, 'Popen', side_effect=AssertionError('No redispatch')):
            self.handoff['profile_sha256'] = 'b'*64
            with self.assertRaisesRegex(context.CaptureRefused, 'another source'):
                self.capture()
            self.handoff['profile_sha256'] = 'a'*64
            self.helper.write_bytes(self.helper.read_bytes()+b'\n# changed source\n')
            with self.assertRaisesRegex(context.CaptureRefused, 'another source'):
                self.capture()

    def test_tampered_archive_is_not_reconciled_or_replaced(self):
        result = self.capture()
        path = Path(result['path'])
        path.chmod(0o600)
        path.write_bytes(path.read_bytes()+b'changed')
        path.chmod(0o400)
        with mock.patch.object(context.subprocess, 'Popen', side_effect=AssertionError('No redispatch')):
            with self.assertRaisesRegex(context.CaptureRefused, 'bytes differ'):
                self.capture()
        self.assertTrue(path.read_bytes().endswith(b'changed'))

    def test_stop_during_capture_retires_child_and_is_persistent(self):
        self.helper.write_bytes(self.helper.read_bytes()+b'''\n_original_backup=backup
def backup(*args, **kwargs):
    while not kwargs['cancel'].is_set(): time.sleep(0.01)
    raise BackupRefused('fixture capture observed cancellation')
''')
        def check():
            if (self.folder/'permit.json').exists():
                raise RuntimeError('exact global Stop')
        with self.assertRaisesRegex(RuntimeError, 'global Stop'):
            self.capture(check=check)
        self.assert_settled()
        self.assertFalse((self.folder/'bundle').exists())
        with mock.patch.object(context.subprocess, 'Popen', side_effect=AssertionError('No redispatch')):
            with self.assertRaisesRegex(context.CaptureRefused, 'cancelled'):
                self.capture()

    def test_actual_child_deadline_stops_without_publication_or_redispatch(self):
        self.helper.write_bytes(self.helper.read_bytes()+b'''\ndef backup(*args, **kwargs):
    while True: time.sleep(0.01)
''')
        with mock.patch.object(context, 'CAPTURE_SECONDS', 0.4):
            with self.assertRaisesRegex(context.CaptureRefused, 'cutoff|signal|archive'):
                self.capture()
        self.assert_settled()
        self.assertFalse((self.folder/'bundle').exists())
        with mock.patch.object(context.subprocess, 'Popen', side_effect=AssertionError('No redispatch')):
            with self.assertRaises(context.CaptureRefused):
                self.capture()

    def test_lost_archive_ack_adopts_only_verified_publication_after_child_exit(self):
        self.helper.write_bytes(self.helper.read_bytes()+b'''\n_backup=backup
def backup(*args, **kwargs):
    _backup(*args, **kwargs)
    raise OSError('lost immutable archive acknowledgement')
''')
        result = self.capture()
        self.assertFalse(result['publication_acknowledged'])
        self.assertTrue(result['process_stop_verified'])
        self.assertIn('lost immutable', self.read('worker-result.json')['error'])
        self.assert_settled()
        with mock.patch.object(context.subprocess, 'Popen', side_effect=AssertionError('No redispatch')):
            self.assertEqual(self.capture(), result)

    def test_source_inode_replacement_before_child_open_refuses_before_backup(self):
        self.db.close()
        original = subprocess.Popen
        retained = self.state/'original.sqlite3'
        def replace(*args, **kwargs):
            os.rename(self.state/'service.sqlite3', retained)
            with contextlib.closing(sqlite3.connect(self.state/'service.sqlite3')) as db:
                db.execute('CREATE TABLE runs(id TEXT PRIMARY KEY)')
                db.execute("INSERT INTO runs VALUES('foreign')")
                db.commit()
            return original(*args, **kwargs)
        with mock.patch.object(context.subprocess, 'Popen', side_effect=replace):
            with self.assertRaisesRegex(context.CaptureRefused, 'source was replaced'):
                self.capture()
        self.assert_settled()
        self.assertFalse((self.folder/'bundle').exists())
        with contextlib.closing(sqlite3.connect(retained)) as db:
            self.assertEqual(db.execute('SELECT id FROM runs ORDER BY id').fetchall(),
                             [('retained-a',), ('retained-b',)])

    def test_foreign_ready_pid_cannot_receive_an_owner_signal(self):
        self.capture()
        unrelated = subprocess.Popen([sys.executable, '-I', '-B', '-c', 'import time;time.sleep(20)'])
        try:
            original = self.read('ready.json')
            fake = {**original, 'pid': unrelated.pid,
                    'starttime_ticks': context._identity(unrelated.pid)['starttime_ticks']}
            path = self.folder/'ready.json'
            path.chmod(0o600)
            path.write_bytes(context.canonical(fake)+b'\n')
            request = self.read('request.json')
            checksum = context.digest((self.folder/'request.json').read_bytes())
            fd = context._directory(self.folder)
            try:
                with mock.patch.object(context, '_signal', wraps=context._signal) as signals:
                    with self.assertRaisesRegex(context.CaptureRefused, 'command differs'):
                        context._stop(fd, request, checksum)
                    signals.assert_not_called()
            finally:
                os.close(fd)
            self.assertIsNone(unrelated.poll())
        finally:
            unrelated.terminate(); unrelated.wait(timeout=3)

    def test_actual_parent_loss_cancels_child_and_retains_no_replay_identity(self):
        self.helper.write_bytes(self.helper.read_bytes()+b'''\ndef backup(*args, **kwargs):
    (Path(args[1]).parent/'fixture-helper-entered').write_text('entered original permit')
    while not kwargs['cancel'].is_set(): time.sleep(0.01)
    raise BackupRefused('capture parent disappeared')
''')
        code = '''import sys,json
from pathlib import Path
sys.path.insert(0,sys.argv[1])
import training_context_snapshot as c
runtime=Path(c.__file__)
helper=Path(sys.argv[3])
def sources():
    raw={'context':runtime.read_bytes(),'maintenance':helper.read_bytes()}
    paths={'context':runtime,'maintenance':helper}
    return ({k:{'path':str(paths[k]),'sha256':c.digest(v)} for k,v in raw.items()},raw)
c._sources=sources
c.capture(Path(sys.argv[2]),sys.argv[4],json.loads(sys.argv[5]))
'''
        parent = subprocess.Popen([sys.executable, '-I', '-B', '-c', code,
            str(Path(context.__file__).parent), str(self.state), str(self.helper), self.owner,
            json.dumps(self.handoff)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            cutoff = time.monotonic()+5
            while not (self.folder/'fixture-helper-entered').exists() and parent.poll() is None and time.monotonic()<cutoff:
                time.sleep(0.01)
            self.assertTrue((self.folder/'fixture-helper-entered').exists())
            parent.kill(); parent.wait(timeout=3)
            witness = self.read('ready.json')
            cutoff = time.monotonic()+5
            while context._same_process(witness) and time.monotonic()<cutoff:
                time.sleep(0.02)
            self.assert_settled()
            self.assertFalse((self.folder/'bundle').exists())
            self.assertIn('parent disappeared', self.read('worker-result.json')['error'])
            with mock.patch.object(context.subprocess, 'Popen', side_effect=AssertionError('No redispatch')):
                with self.assertRaisesRegex(context.CaptureRefused, 'parent disappeared'):
                    self.capture()
        finally:
            if parent.poll() is None:
                parent.kill(); parent.wait(timeout=3)


if __name__ == '__main__':
    unittest.main()
