"""The separately frozen trainer must carry its physical-claim dependencies."""
import ast
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

import training_release
from training_release_dependencies import snapshot_modules


class FrozenClaimTests(unittest.TestCase):
    def test_frozen_supervisor_contains_local_lazy_import_dependencies(self):
        service = Path(training_release.__file__).parent
        bundled = set(snapshot_modules(service, training_release.SUPERVISOR_MODULES))
        missing = []
        for name in sorted(bundled):
            tree = ast.parse((service / name).read_bytes(), filename=name)
            for node in ast.walk(tree):
                imports = ([alias.name for alias in node.names] if isinstance(node, ast.Import)
                           else [node.module] if isinstance(node, ast.ImportFrom) and node.module
                           else [])
                for imported in imports:
                    local = imported.split(".")[0] + ".py"
                    if (service / local).is_file() and local not in bundled:
                        missing.append(f"{name}:{node.lineno} requires {local}")
        self.assertEqual(missing, [], "Frozen supervisor omits a reachable local dependency")

    def test_frozen_supervisor_claim_works_without_service_source_imports(self):
        with tempfile.TemporaryDirectory() as raw:
            root = Path(raw)
            source = root / "source"
            source.mkdir()
            service = Path(training_release.__file__).parent
            expected = snapshot_modules(service, training_release.SUPERVISOR_MODULES)
            for name, blob in expected.items():
                (source / name).write_bytes(blob)
            custody = service / "custody"
            if not custody.is_dir():
                custody = service.parents[2] / "9to1 Models/Dulche Alpha/Training/custody"
            (source / "custody").mkdir()
            for name in ("__init__.py", "artifacts.py", "provenance.py"):
                self.assertTrue((custody / name).is_file(), "Missing real custody dependency: " + name)
                shutil.copyfile(custody / name, source / "custody" / name)
            release = Path(training_release.prepare(source, root / "releases")["path"])
            self.assertEqual({path.name for path in release.glob("*.py")}, set(expected))
            self.assertTrue((release / "jobs.py").is_file())
            self.assertTrue((release / "recipe_inputs.py").is_file())
            runtime = root / "run"
            runtime.mkdir(mode=0o700)
            script = """import os, sys
from pathlib import Path
sys.path.insert(0, str(Path.cwd()))
import training_api, training_conversion, jobs, recipe_inputs
import physical_admission, pooled_runtime, pooled_backend, pooled_budget, pooled_health
import training_mentor_review, training_gate_resources, gpu_device, gpu_process_utilization
assert training_mentor_review.validate_policy(training_mentor_review.DEFAULT_POLICY,
    mode="exclusive-cpu-v1") == training_mentor_review.DEFAULT_POLICY
for module in (training_api, training_conversion, jobs, recipe_inputs,
               physical_admission, pooled_runtime, pooled_backend, pooled_budget, pooled_health,
               training_mentor_review, training_gate_resources, gpu_device, gpu_process_utilization):
    assert Path(module.__file__).parent == Path.cwd()
with physical_admission.training_claim(pooled_runtime.RTX_UUID):
    try:
        pooled_runtime.assert_devices_available(['rtx5080'])
    except RuntimeError:
        pass
    else:
        raise AssertionError('Frozen trainer did not retain its GPU claim')
pooled_runtime.assert_devices_available(['rtx5080'])
"""
            result = subprocess.run([sys.executable, "-I", "-B", "-c", script], cwd=release,
                                    env={**os.environ, "PYTHONPATH": "/not-a-service-source",
                                         "XDG_RUNTIME_DIR": str(runtime)},
                                    capture_output=True, text=True, timeout=10)
            self.assertEqual(result.returncode, 0, result.stderr)


if __name__ == "__main__":
    unittest.main()
