"""Existing ResourceWindows uses a real fresh archive child before fake model park."""
import contextlib
import hashlib
import json
import os
from pathlib import Path
import tempfile
import types
import unittest
from unittest import mock

import maintenance_backup
from resource_transitions import ResourceWindows
from state import Fault, State
import training_context_snapshot as snapshot
import training_cpu_handoff as cpu
import training_handoff as handoff


class FormatTests(unittest.TestCase):
    def test_legacy_receipts_keep_plain_format_and_unknown_formats_refuse(self):
        prior = {'backend': cpu.BACKEND, 'model': 'cpu'}
        with mock.patch.object(cpu, 'checkpoint', return_value={'path': 'legacy.sqlite3'}) as plain, \
                mock.patch.object(snapshot, 'capture') as archive:
            self.assertEqual(handoff.checkpoint('/fixture', 'owner', prior), {'path': 'legacy.sqlite3'})
            plain.assert_called_once()
            archive.assert_not_called()
            with self.assertRaisesRegex(Fault, 'Unknown CPU context'):
                handoff.checkpoint('/fixture', 'owner', {**prior, 'context_format': 'foreign'})
            self.assertEqual(plain.call_count, 1)
            archive.assert_not_called()

    def test_fresh_inspected_receipt_and_capabilities_advertise_compressed_context(self):
        manager = mock.Mock()
        cfg = {'idle_seconds': 5, 'profile_sha256': 'a'*64}
        rec = {'port': 1, 'key': 'fixture-only', 'path': '/fixture/model',
               'cpu_sleep_profile': 'a'*64, 'native_sleep_seconds': 5}
        with mock.patch.object(cpu, '_owned', return_value=(rec, cfg, {'pid': 1}, 'b'*64)), \
                mock.patch.object(cpu, '_group', return_value=contextlib.nullcontext(1)), \
                mock.patch.object(cpu, '_frozen', return_value=False), \
                mock.patch.object(cpu, '_members_only'), mock.patch.object(cpu, '_memory', return_value={}), \
                mock.patch.object(cpu, '_request', return_value={'build_info': cpu.BUILD, 'is_sleeping': True}), \
                mock.patch.object(cpu, 'file_identity', return_value={}), \
                mock.patch.object(cpu, 'profile', return_value=cfg), \
                mock.patch.object(cpu, '_policy', return_value='never'), \
                mock.patch.object(cpu, 'private_bytes', return_value=json.dumps(rec).encode()):
            self.assertEqual(cpu.inspect(manager, 'cpu')['context_format'], snapshot.FORMAT)
            capability = cpu.capabilities(manager, 'cpu')
            self.assertTrue(capability['supported'])
            self.assertEqual(capability['context_format'], snapshot.FORMAT)
            self.assertEqual(capability['context_archive_max_bytes'], 512*1024**2)


class WindowTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=Path(__file__).resolve().parents[3])
        self.root = Path(self.temp.name)
        state = State(self.root/'state')
        state.set('retained-objective', {'phase': 'baseline'})
        model = {'id': 'cpu', 'gpu': 'CPU', 'managed': True, 'state': 'loaded', 'settings': {}}
        engine = mock.Mock()
        engine.status.return_value = model
        engine._spec.side_effect = lambda mid: {'id': mid, 'gpu': 'CPU'}
        engine.physical_devices.return_value = []
        self.ctx = types.SimpleNamespace(state=state, lock=state.lock, engines=engine,
            phase='ready', transitions={}, jobs=types.SimpleNamespace(active={}),
            model=lambda _: model, _prefs=lambda _: {}, refresh=lambda: None)
        self.window = ResourceWindows(self.ctx)
        self.native = {'backend': cpu.BACKEND, 'model': 'cpu', 'context_format': snapshot.FORMAT,
                       'process': {'pid': 123, 'starttime_ticks': 456}, 'profile_sha256': 'a'*64}
        self.helper = self.root/'fixture_maintenance.py'
        self.helper.write_bytes(Path(maintenance_backup.__file__).read_bytes()+b'''\n_real_resources=_resources
def _resources(disk_fd,ram_fd):
    return {**_real_resources(disk_fd,ram_fd),'disk_free':150*GIB,'ram_available':32*GIB}
''')
        def sources():
            paths = {'context': Path(snapshot.__file__).resolve(), 'maintenance': self.helper}
            raws = {key: path.read_bytes() for key, path in paths.items()}
            return ({key: {'path': str(paths[key]), 'sha256': snapshot.digest(value)}
                     for key, value in raws.items()}, raws)
        self.patches = contextlib.ExitStack()
        self.patches.enter_context(mock.patch.object(snapshot, '_sources', side_effect=sources))
        self.patches.enter_context(mock.patch.object(handoff, 'inspect', return_value=self.native))
        self.patches.enter_context(mock.patch.object(handoff, 'owner_active', return_value=False))
        self.patches.enter_context(mock.patch.object(handoff, 'parked', return_value=True))
        self.patches.enter_context(mock.patch.object(handoff, 'direct_waiting', return_value=False))
        def park(manager, prior, **kwargs):
            entry = next(value for value in state.get('training-resource-window')['models']
                         if value['id'] == prior['model'])
            record = entry['checkpoint']
            self.assertTrue(record['process_stop_verified'])
            self.assertFalse(snapshot._same_process(record['process']))
            self.assertEqual(record['format'], snapshot.FORMAT)
            self.assertEqual(hashlib.sha256(Path(record['path']).read_bytes()).hexdigest(), record['sha256'])
            return {'release_verified': True}
        self.park = self.patches.enter_context(mock.patch.object(handoff, 'park', side_effect=park))

    def tearDown(self):
        if self.window.worker:
            self.window.worker.join(5)
        self.patches.close()
        self.ctx.state.db.close()
        for path in self.root.rglob('*'):
            if path.is_dir() and not path.is_symlink(): path.chmod(0o700)
        self.temp.cleanup()

    def finish(self):
        self.window.worker.join(5)
        self.assertFalse(self.window.worker.is_alive())
        return self.window.status('fixture-window')

    def test_real_archive_is_durable_and_child_settled_before_model_park(self):
        self.window.acquire('fixture-window', ['cpu'])
        result = self.finish()
        self.assertEqual(result['phase'], 'held', result)
        self.park.assert_called_once()
        checkpoint = result['models'][0]['checkpoint']
        self.assertEqual(checkpoint['owner'], 'fixture-window')
        self.assertEqual(checkpoint['handoff_sha256'],
                         snapshot.digest(snapshot.canonical(result['models'][0]['native'])))
        self.assertEqual(self.ctx.state.get('retained-objective'), {'phase': 'baseline'})

    def test_two_cpu_models_have_distinct_exact_settled_checkpoints_before_each_park(self):
        physical = self.ctx.engines.status.return_value
        self.ctx.engines.status.side_effect = lambda mid: {**physical, 'id': mid}
        self.ctx.model = lambda mid: {**physical, 'id': mid}
        with mock.patch.object(handoff, 'inspect', side_effect=lambda manager, mid: {**self.native, 'model': mid}):
            self.window.acquire('fixture-window', ['cpu-a', 'cpu-b'])
            result = self.finish()
        self.assertEqual(result['phase'], 'held', result)
        self.assertEqual(self.park.call_count, 2)
        checkpoints = [entry['checkpoint'] for entry in result['models']]
        self.assertEqual(len({value['path'] for value in checkpoints}), 2)
        self.assertEqual(len({value['request_sha256'] for value in checkpoints}), 2)
        for entry in result['models']:
            self.assertEqual(entry['stage'], 'parked')
            self.assertEqual(entry['checkpoint']['owner'], 'fixture-window')
            self.assertEqual(entry['checkpoint']['model'], entry['id'])
            self.assertEqual(entry['checkpoint']['handoff_sha256'],
                             snapshot.digest(snapshot.canonical(entry['native'])))
        directories = set((self.ctx.state.directory/'training-context').iterdir())
        with mock.patch.object(snapshot.subprocess, 'Popen', side_effect=AssertionError('No second capture')):
            for entry in result['models']:
                self.assertEqual(snapshot.capture(self.ctx.state.directory, 'fixture-window', entry['native']),
                                 entry['checkpoint'])
                with self.assertRaisesRegex(snapshot.CaptureRefused, 'another source'):
                    snapshot.capture(self.ctx.state.directory, 'fixture-window',
                                     {**entry['native'], 'profile_sha256': 'b'*64})
        self.assertEqual(set((self.ctx.state.directory/'training-context').iterdir()), directories)

    def test_stop_then_clear_after_archive_does_not_park_or_discard_checkpoint(self):
        original = snapshot.capture
        def stopped(*args, **kwargs):
            result = original(*args, **kwargs)
            self.ctx.state.set('stop_generation', 1)
            self.ctx.state.set('stop_all', False)
            return result
        with mock.patch.object(snapshot, 'capture', side_effect=stopped):
            self.window.acquire('fixture-window', ['cpu'])
            result = self.finish()
        self.assertEqual(result['phase'], 'blocked')
        self.assertIn('Stop', result['error'])
        self.park.assert_not_called()
        self.assertTrue(result['models'][0]['checkpoint']['process_stop_verified'])
        self.assertTrue(Path(result['models'][0]['checkpoint']['path']).is_file())


if __name__ == '__main__': unittest.main()
