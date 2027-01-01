import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import games_restart_bytes as subject


class ProjectPathBindingTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.nested = self.root / 'scenes' / 'level'
        self.nested.mkdir(parents=True)
        self.file = self.nested / 'main.scene'
        self.file.write_bytes(b'original scene')
        self.fd = os.open(self.root, os.O_RDONLY | os.O_DIRECTORY)
        self.addCleanup(os.close, self.fd)

    def observe_then(self, mutate, target='main.scene'):
        original = subject.observe

        def run(path, **kwargs):
            result = original(path, **kwargs)
            if path == target:
                mutate()
            return result

        return patch.object(subject, 'observe', side_effect=run)

    def test_stable_nested_file_and_missing_file(self):
        self.assertEqual(subject.project_file(self.fd, 'scenes/level/main.scene'), subject.observe(self.file))
        self.assertIsNone(subject.project_file(self.fd, 'scenes/level/new.cs'))
        self.assertIsNone(subject.project_file(self.fd, 'scenes/new/new.cs'))

    def test_replaced_parent_rejected(self):
        def mutate():
            self.nested.rename(self.nested.with_name('retired'))
            self.nested.mkdir()
            self.file.write_bytes(b'new scene')

        with self.observe_then(mutate):
            with self.assertRaises((OSError, ValueError)):
                subject.project_file(self.fd, 'scenes/level/main.scene')

    def test_replaced_ancestor_rejected_even_when_leaf_parent_survives(self):
        def mutate():
            scenes = self.nested.parent
            retired = scenes.with_name('retired')
            scenes.rename(retired)
            scenes.mkdir()
            (retired / 'level').rename(self.nested)

        with self.observe_then(mutate):
            with self.assertRaises((OSError, ValueError)):
                subject.project_file(self.fd, 'scenes/level/main.scene')

    def test_symlink_replacement_rejected(self):
        def mutate():
            retired = self.nested.with_name('retired')
            self.nested.rename(retired)
            self.nested.symlink_to(retired, target_is_directory=True)

        with self.observe_then(mutate):
            with self.assertRaises((OSError, ValueError)):
                subject.project_file(self.fd, 'scenes/level/main.scene')

    def test_missing_leaf_created_during_observation_rejected(self):
        with self.observe_then(lambda: (self.nested / 'new.cs').write_bytes(b'new'), 'new.cs'):
            with self.assertRaises((OSError, ValueError)):
                subject.project_file(self.fd, 'scenes/level/new.cs')

    def test_missing_ancestor_created_during_observation_rejected(self):
        original = subject.os.open
        triggered = False

        def run(path, *args, **kwargs):
            nonlocal triggered
            try:
                return original(path, *args, **kwargs)
            except FileNotFoundError:
                if path == 'new' and not triggered:
                    triggered = True
                    (self.nested / 'new').mkdir()
                    (self.nested / 'new' / 'main.cs').write_bytes(b'new')
                raise

        with patch.object(subject.os, 'open', side_effect=run):
            with self.assertRaises((OSError, ValueError)):
                subject.project_file(self.fd, 'scenes/level/new/main.cs')
        self.assertTrue(triggered)

    def test_in_place_change_after_read_rejected(self):
        with self.observe_then(lambda: self.file.write_bytes(b'changed scene!')):
            with self.assertRaises((OSError, ValueError)):
                subject.project_file(self.fd, 'scenes/level/main.scene')

    def test_removed_leaf_after_read_rejected(self):
        with self.observe_then(self.file.unlink):
            with self.assertRaises((OSError, ValueError)):
                subject.project_file(self.fd, 'scenes/level/main.scene')

    def test_deep_path_remains_supported(self):
        folder = self.root.joinpath(*(['d'] * 64))
        folder.mkdir(parents=True)
        file = folder / 'main.cs'
        file.write_bytes(b'extends Node2D\n')
        self.assertEqual(subject.project_file(self.fd, file.relative_to(self.root).as_posix()), subject.observe(file))


if __name__ == '__main__':
    unittest.main()
