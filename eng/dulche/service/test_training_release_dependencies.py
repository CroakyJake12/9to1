"""Execute immutable dependency-capture checks without a model or GPU."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import training_release_dependencies as dependencies


class SupervisorDependencyTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.root = Path(self.directory.name)
        self.source = self.root / "source"
        self.source.mkdir()

    def write(self, name, code):
        path = self.source / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(code, encoding="utf-8")
        return path

    def test_lazy_transitive_import_runs_from_frozen_bytes_without_source(self):
        self.write("entry.py", "def run():\n    from helper import value\n    return value()\n")
        self.write("helper.py", "def value():\n    from leaf import ANSWER\n    return ANSWER\n")
        self.write("leaf.py", "ANSWER = 73\n")
        self.write("unrelated.py", "this is intentionally not valid Python @\n")
        blobs = dependencies.snapshot_modules(self.source, ("entry.py",))
        self.assertEqual(list(blobs), ["entry.py", "helper.py", "leaf.py"])
        frozen = self.root / "frozen"
        frozen.mkdir()
        for name, raw in blobs.items():
            (frozen / name).write_bytes(raw)
        # Destroy the live dependencies after capture: isolated execution must
        # use its immutable snapshot and must not rediscover development code.
        for name in blobs:
            (self.source / name).unlink()
        command = ("import sys; from pathlib import Path; "
                   "sys.path.insert(0, str(Path.cwd())); import entry; "
                   "assert entry.run() == 73; "
                   "assert Path(sys.modules['leaf'].__file__).parent == Path.cwd()")
        run = subprocess.run([sys.executable, "-I", "-B", "-c", command], cwd=frozen,
                             capture_output=True, text=True, timeout=10)
        self.assertEqual(run.returncode, 0, run.stderr)

    def test_dependency_cycles_are_finite_and_order_independent(self):
        self.write("entry.py", "import helper\n")
        self.write("helper.py", "import entry\n")
        first = dependencies.snapshot_modules(self.source, ("entry.py", "helper.py"))
        second = dependencies.snapshot_modules(self.source, ("helper.py", "entry.py", "entry.py"))
        self.assertEqual(first, second)
        self.assertEqual(list(first), ["entry.py", "helper.py"])

    def test_capture_does_not_execute_project_imports(self):
        marker = self.root / "executed"
        self.write("entry.py", "from pathlib import Path\nPath(" + repr(str(marker)) + ").touch()\n")
        self.assertEqual(set(dependencies.snapshot_modules(self.source, ("entry.py",))), {"entry.py"})
        self.assertFalse(marker.exists())

    def test_external_standard_library_imports_are_not_copied(self):
        self.write("entry.py", "import json, os.path\nfrom pathlib import Path\n")
        self.assertEqual(set(dependencies.snapshot_modules(self.source, ("entry.py",))), {"entry.py"})

    def test_symlinked_dependency_is_refused(self):
        self.write("entry.py", "import helper\n")
        outside = self.root / "outside.py"
        outside.write_text("VALUE = 1\n")
        (self.source / "helper.py").symlink_to(outside)
        with self.assertRaises(OSError):
            dependencies.snapshot_modules(self.source, ("entry.py",))

    def test_nonregular_dependency_never_waits_for_a_writer(self):
        import os
        self.write("entry.py", "import helper\n")
        os.mkfifo(self.source / "helper.py")
        with self.assertRaisesRegex(ValueError, "bounded regular file"):
            dependencies.snapshot_modules(self.source, ("entry.py",))

    def test_oversized_dependency_is_refused(self):
        self.write("entry.py", "import helper\n")
        self.write("helper.py", "#" * 65)
        with patch.object(dependencies, "MAX_MODULE_BYTES", 64):
            with self.assertRaisesRegex(ValueError, "bounded regular file"):
                dependencies.snapshot_modules(self.source, ("entry.py",))

    def test_missing_empty_and_nonmodule_entry_points_are_refused(self):
        self.write("entry.py", "VALUE = 1\n")
        for names in ((), ("missing.py",), ("../entry.py",), ("entry",), (None,)):
            with self.subTest(names=names), self.assertRaises(ValueError):
                dependencies.snapshot_modules(self.source, names)

    def test_relative_import_requires_an_explicit_package_contract(self):
        self.write("entry.py", "from . import helper\n")
        with self.assertRaisesRegex(ValueError, "relative import"):
            dependencies.snapshot_modules(self.source, ("entry.py",))

    def test_local_package_requires_an_explicit_release_contract(self):
        self.write("entry.py", "from extension import helper\n")
        self.write("extension/__init__.py", "VALUE = 1\n")
        with self.assertRaisesRegex(ValueError, "explicit release contract"):
            dependencies.snapshot_modules(self.source, ("entry.py",))

    def test_existing_custody_contract_is_left_to_the_release_owner(self):
        self.write("entry.py", "from custody import artifacts\n")
        self.write("custody/__init__.py", "VALUE = 1\n")
        self.assertEqual(set(dependencies.snapshot_modules(self.source, ("entry.py",))), {"entry.py"})

    def test_dependency_count_is_bounded(self):
        self.write("entry.py", "import helper\n")
        self.write("helper.py", "import leaf\n")
        self.write("leaf.py", "VALUE = 1\n")
        with patch.object(dependencies, "MAX_MODULES", 2):
            with self.assertRaisesRegex(ValueError, "module bound"):
                dependencies.snapshot_modules(self.source, ("entry.py",))


if __name__ == "__main__":
    unittest.main()
