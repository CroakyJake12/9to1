"""CPU file/process fixtures for managed benchmark provenance; no service starts."""

from copy import deepcopy
import hashlib
import json
import os
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import benchmark_provenance as provenance
from engine_profiles import EngineError


class ManagedFixture:
    """A declared loaded wrapper; engine and device evidence are mocked separately."""

    def __init__(self, root, cfg, inventory, *, name="fixture"):
        self.mid = name
        self.cfg = deepcopy(cfg)
        self.profile = {"unit": "dulche-provenance-fixture.service"}
        self.unit = {"ActiveState": "active", "MainPID": "4101",
                     "ControlGroup": "/user.slice/dulche-provenance-fixture.service",
                     "InvocationID": "a" * 32}
        self.row = {"id": name, "state": "loaded", "pid": 4101,
                    "engine": "Thunder", "gpu": "fixture GPU",
                    "path": cfg["args"][cfg["args"].index("--native") + 1]}
        if "--alora-merged" in cfg["args"]:
            self.row.update(fixed_adapter="fixture-training-export", active_adapter="fixture-training-export",
                            adapter_path=str(root / "original-export.gguf"),
                            runtime_adapter_path=cfg["args"][cfg["args"].index("--alora-merged") + 1])
        self.receipt_path = root / (name + "-launch.json")
        self.receipt = {"schema": "dulche-managed-launch/v1", "model": name,
                        "unit": self.profile["unit"], "invocation_id": self.unit["InvocationID"],
                        "instance_id": "b" * 32, "pid": 4101,
                        "control_group": self.unit["ControlGroup"], "configuration_sha256": "c" * 64,
                        "artifacts": deepcopy(inventory)}
        self.save_receipt()

    def save_receipt(self):
        self.receipt_path.write_text(json.dumps(self.receipt))
        self.receipt_path.chmod(0o600)

    def status(self, mid):
        assert mid == self.mid
        return deepcopy(self.row)

    def _profile(self, mid):
        assert mid == self.mid
        return deepcopy(self.profile), deepcopy(self.cfg)

    def _unit(self, name):
        assert name == self.profile["unit"]
        return deepcopy(self.unit)

    def _launch_receipt_path(self, mid):
        assert mid == self.mid
        return self.receipt_path

    def _unchanged_profile(self, mid, profile, cfg):
        if self._profile(mid) != (profile, cfg):
            raise EngineError("Fixture registration changed during observation")


class ArtifactFixture(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.engine = self.write("engine", b"native-engine-cpu-fixture")
        self.base = self.write("base.strata", b"base-weights-cpu-fixture")
        self.adapter = self.write("merged.sidecar", b"applied-sidecar-cpu-fixture")
        self.cfg = {"exe": str(self.engine), "model_name": "fixture",
                    "api_key": "DO-NOT-EXPOSE-fixture-secret", "host": "127.0.0.1", "port": 19001,
                    "log": str(self.root / "private-output.log"),
                    "args": ["--native", str(self.base), "--max-context", "32768",
                             "--alora-merged", str(self.adapter), "--threads", "4"]}

    def write(self, name, value):
        path = self.root / name
        path.write_bytes(value)
        path.chmod(0o600)
        return path

    def replace(self, path, value):
        replacement = self.write("replacement-" + path.name, value)
        replacement.replace(path)

    def inventory(self, cfg=None):
        inventory = provenance.capture_launch_files(self.cfg if cfg is None else cfg)
        self.assertTrue(inventory["complete"], inventory.get("issues"))
        return inventory


class FileIdentityTests(ArtifactFixture):
    def test_atomic_replacement_invalidates_admitted_identity(self):
        saved = provenance.file_identity(self.base, "base")
        self.replace(self.base, self.base.read_bytes())
        with self.assertRaises(EngineError):
            provenance.validate_files({"files": [saved]})

    def test_symlink_retarget_invalidates_admitted_identity(self):
        link = self.root / "selected-model"
        link.symlink_to(self.base)
        saved = provenance.file_identity(link, "base")
        other = self.write("other-base.strata", self.base.read_bytes())
        link.unlink()
        link.symlink_to(other)
        with self.assertRaises(EngineError):
            provenance.validate_files({"files": [saved]})

    def test_same_size_rewrite_with_restored_mtime_invalidates_identity(self):
        saved = provenance.file_identity(self.base, "base")
        before = self.base.stat()
        self.base.write_bytes(b"X" * before.st_size)
        os.utime(self.base, ns=(before.st_atime_ns, before.st_mtime_ns))
        self.assertEqual(self.base.stat().st_mtime_ns, before.st_mtime_ns)
        self.assertEqual(self.base.stat().st_size, before.st_size)
        with self.assertRaises(EngineError):
            provenance.validate_files({"files": [saved]})

    def test_permission_change_invalidates_identity(self):
        saved = provenance.file_identity(self.base, "base")
        self.base.chmod(0o640)
        with self.assertRaises(EngineError):
            provenance.validate_files({"files": [saved]})

    def test_group_writable_artifact_cannot_be_admitted(self):
        self.base.chmod(0o660)
        with self.assertRaises(EngineError):
            provenance.file_identity(self.base, "base")

    def test_unchanged_cache_hit_skips_payload_hashing_but_replacement_is_rejected(self):
        cache = provenance.ContentCache()
        saved = provenance.file_identity(self.base, "base")
        expected = hashlib.sha256(self.base.read_bytes()).hexdigest()
        self.assertEqual(cache.digest(saved), expected)
        with patch.object(provenance.hashlib, "sha256", side_effect=AssertionError("cached file was rehashed")):
            self.assertEqual(cache.digest(saved), expected)
        self.replace(self.base, b"different-base-payload")
        with self.assertRaises(EngineError):
            cache.digest(saved)
        fresh = provenance.file_identity(self.base, "base")
        self.assertEqual(cache.digest(fresh), hashlib.sha256(self.base.read_bytes()).hexdigest())

    def test_changes_during_hash_never_publish_a_digest(self):
        for change in ("rewrite", "replace"):
            with self.subTest(change=change):
                path = self.write("racing-model", b"abcdefgh")
                saved = provenance.file_identity(path, "base")
                cache = provenance.ContentCache()
                real_sha256 = hashlib.sha256
                changed = []

                class ChangingHash:
                    def __init__(inner):
                        inner.digest = real_sha256()

                    def update(inner, chunk):
                        inner.digest.update(chunk)
                        if not changed:
                            changed.append(True)
                            if change == "rewrite":
                                path.write_bytes(b"ABCDEFGH")
                            else:
                                self.replace(path, b"ABCDEFGH")

                    def hexdigest(inner):
                        return inner.digest.hexdigest()

                with patch.object(provenance, "CHUNK", 4), patch.object(provenance.hashlib, "sha256", ChangingHash):
                    with self.assertRaises(EngineError):
                        cache.digest(saved)
                self.assertTrue(changed)
                fresh = provenance.file_identity(path, "base")
                self.assertEqual(cache.digest(fresh), real_sha256(b"ABCDEFGH").hexdigest())

    def test_unknown_config_and_argument_assets_make_inventory_incomplete(self):
        cases = [
            {"unreviewed_bundle": {"weights": str(self.adapter)}},
            {"unreviewed_manifest": str(self.adapter)},
            {"args": [*self.cfg["args"], "--unknown-weights", str(self.adapter)]},
            {"args": [*self.cfg["args"], "--unknown-weights=" + str(self.adapter)]},
        ]
        for update in cases:
            with self.subTest(update=update):
                inventory = provenance.capture_launch_files({**deepcopy(self.cfg), **update})
                self.assertFalse(inventory["complete"])
                self.assertTrue(inventory["issues"])

    def test_missing_or_ambiguous_assets_never_form_complete_inventory(self):
        for args in (["--max-context", "32768"],
                     [*self.cfg["args"], "--native", str(self.base)],
                     [*self.cfg["args"], "--alora-merged", str(self.adapter)],
                     ["--native", str(self.root / "missing.strata")]):
            with self.subTest(args=args):
                inventory = provenance.capture_launch_files({**self.cfg, "args": args})
                self.assertFalse(inventory["complete"])
                self.assertTrue(inventory["issues"])


class ProcessIdentityTests(ArtifactFixture):
    def setUp(self):
        super().setUp()
        self.proc = self.root / "proc"
        self.proc.mkdir()
        self.group = "/user.slice/dulche-provenance-fixture.service"
        self.executable = provenance.file_identity(self.engine, "executable")
        self.pid = 42001
        self.make_process(self.pid)
        self.proc_patch = patch.object(provenance, "PROC_ROOT", self.proc)
        self.proc_patch.start()
        self.addCleanup(self.proc_patch.stop)

    def make_process(self, pid, *, start="12345", args=None, group=None):
        proc = self.proc / str(pid)
        proc.mkdir(exist_ok=True)
        (proc / "stat").write_text(f"{pid} (engine (CPU fixture)) " + " ".join(["S", *(["0"] * 18), start, "0"]))
        (proc / "cgroup").write_text("0::" + (self.group if group is None else group) + "\n")
        (proc / "cmdline").write_bytes(b"\0".join(s.encode() for s in [str(self.engine), *(self.cfg["args"] if args is None else args)]) + b"\0")
        if not (proc / "exe").exists():
            (proc / "exe").symlink_to(self.engine)
        return proc

    def identity(self):
        return provenance._process_identity(self.pid, self.group, self.executable, self.cfg["args"])

    def test_exact_child_identity_includes_process_start(self):
        before = self.identity()
        self.assertEqual(before["pid"], self.pid)
        self.assertEqual(before["start_ticks"], "12345")
        self.make_process(self.pid, start="54321")
        self.assertNotEqual(before, self.identity())

    def test_child_arguments_cannot_substitute_sidecar(self):
        args = list(self.cfg["args"])
        args[args.index("--alora-merged") + 1] = str(self.root / "other-sidecar")
        self.make_process(self.pid, args=args)
        with self.assertRaises(EngineError):
            self.identity()

    def test_process_owner_and_exact_cgroup_are_required(self):
        owner = os.getuid()
        with patch.object(provenance.os, "getuid", return_value=owner + 1):
            with self.assertRaises(EngineError):
                self.identity()
        self.make_process(self.pid, group=self.group + "-replacement")
        with self.assertRaises(EngineError):
            self.identity()

    def test_other_executable_instance_and_missing_start_are_rejected(self):
        link = self.proc / str(self.pid) / "exe"
        other = self.write("other-engine", self.engine.read_bytes())
        link.unlink()
        link.symlink_to(other)
        with self.assertRaises(EngineError):
            self.identity()
        link.unlink()
        link.symlink_to(self.engine)
        self.make_process(self.pid, start="unknown")
        with self.assertRaises(EngineError):
            self.identity()

    def test_engine_selection_requires_one_matching_child(self):
        self.make_process(self.pid + 1)
        unit = {"ControlGroup": self.group}
        with patch("engines._members", return_value=[self.pid, self.pid + 1]):
            with self.assertRaises(EngineError):
                provenance._engine_child(unit, self.executable, self.cfg["args"])
        with patch("engines._members", return_value=[self.pid]):
            self.assertEqual(provenance._engine_child(unit, self.executable, self.cfg["args"])["pid"], self.pid)


class ManagedObservationTests(ArtifactFixture):
    def setUp(self):
        super().setUp()
        self.child = {"pid": 42001, "start_ticks": "12345",
                      "control_group": "/user.slice/dulche-provenance-fixture.service",
                      "executable_instance": provenance.file_identity(self.engine, "executable")["instance"]}
        self.runtime_evidence = {"schema": "explicit-cpu-test-double", "environment_sha256": "d" * 64,
                                 "device": {"uuid": "GPU-fixture", "driver": "fixture-driver"},
                                 "libraries": []}
        self.child_patch = patch.object(provenance, "_engine_child", return_value=deepcopy(self.child))
        self.child_mock = self.child_patch.start()
        self.addCleanup(self.child_patch.stop)
        self.runtime_patch = patch.object(provenance, "_runtime_evidence", return_value=deepcopy(self.runtime_evidence), create=True)
        self.runtime_mock = self.runtime_patch.start()
        self.addCleanup(self.runtime_patch.stop)

    def managed(self, cfg=None, *, name="fixture"):
        cfg = self.cfg if cfg is None else cfg
        return ManagedFixture(self.root, cfg, self.inventory(cfg), name=name)

    def observe(self, managed, cache=None):
        return provenance.observe_managed(managed, managed.mid, cache or provenance.ContentCache())

    def test_exact_prelaunch_files_supply_separate_base_and_sidecar_hashes(self):
        row = self.observe(self.managed())
        self.assertEqual(row["runtime_sha256"], hashlib.sha256(self.engine.read_bytes()).hexdigest())
        self.assertEqual([(f["path"], f["sha256"]) for f in row["model_files"]],
                         [(str(self.base), hashlib.sha256(self.base.read_bytes()).hexdigest())])
        self.assertEqual(row["runtime_adapter_sha256"], hashlib.sha256(self.adapter.read_bytes()).hexdigest())
        self.assertEqual(row["adapter_path"], str(self.root / "original-export.gguf"))
        self.assertEqual(row["runtime_adapter_path"], str(self.adapter))
        self.assertEqual(row["benchmark_launch"]["child"], self.child)

    def test_incomplete_inventory_never_acquires_provenance_by_hashing(self):
        managed = self.managed()
        for inventory in (None, {"complete": False, "files": managed.receipt["artifacts"]["files"],
                                  "issues": ["Unreviewed asset"]}):
            with self.subTest(inventory=inventory):
                managed.receipt["artifacts"] = deepcopy(inventory)
                managed.save_receipt()
                cache = provenance.ContentCache()
                with patch.object(cache, "digest", side_effect=AssertionError("incomplete inventory was hashed")):
                    row = self.observe(managed, cache)
                self.assertNotIn("runtime_sha256", row)
                self.assertNotIn("model_files", row)
                self.assertTrue(row["benchmark_provenance_issues"])
        self.child_mock.assert_not_called()

    def test_unloaded_observation_does_not_collect_or_load_anything(self):
        managed = self.managed()
        managed.row["state"] = "unloaded"
        with patch.object(managed, "_profile", side_effect=AssertionError("unloaded runtime inspected")):
            self.assertEqual(self.observe(managed)["state"], "unloaded")
        self.child_mock.assert_not_called()

    def test_full_inventory_is_rechecked_after_later_files_are_hashed(self):
        managed = self.managed()
        cache = provenance.ContentCache()
        original_digest = cache.digest

        def digest(saved):
            result = original_digest(saved)
            if saved["kind"] == "adapter":
                self.base.write_bytes(b"X" * self.base.stat().st_size)
            return result

        with patch.object(cache, "digest", side_effect=digest):
            with self.assertRaises(EngineError):
                self.observe(managed, cache)

    def test_changed_invocation_and_changed_child_start_are_rejected(self):
        managed = self.managed()
        managed.unit["InvocationID"] = "e" * 32
        with self.assertRaises(EngineError):
            self.observe(managed)
        managed.unit["InvocationID"] = managed.receipt["invocation_id"]
        self.child_mock.side_effect = [deepcopy(self.child), {**self.child, "start_ticks": "54321"}]
        with self.assertRaises(EngineError):
            self.observe(managed)

    def test_receipt_replacement_during_observation_is_rejected(self):
        managed = self.managed()
        cache = provenance.ContentCache()
        original_digest = cache.digest

        def digest(saved):
            result = original_digest(saved)
            managed.receipt["instance_id"] = "f" * 32
            managed.save_receipt()
            return result

        with patch.object(cache, "digest", side_effect=digest):
            with self.assertRaises(EngineError):
                self.observe(managed, cache)

    def test_compute_environment_change_during_observation_is_rejected(self):
        managed = self.managed()
        changed = {**self.runtime_evidence, "environment_sha256": "e" * 64}
        self.runtime_mock.side_effect = [deepcopy(self.runtime_evidence), changed]
        with self.assertRaises(EngineError):
            self.observe(managed)

    def test_whole_alora_pair_is_removed_without_removing_other_runtime_options(self):
        base_cfg = deepcopy(self.cfg)
        pair = base_cfg["args"].index("--alora-merged")
        del base_cfg["args"][pair:pair + 2]
        baseline = self.observe(self.managed(base_cfg, name="base"))["benchmark_runtime"]
        for position in (0, 2, len(base_cfg["args"])):
            with self.subTest(position=position):
                cfg = deepcopy(base_cfg)
                cfg.update(model_name="trained", api_key="different-private-key", port=19002,
                           log=str(self.root / "different-private.log"))
                cfg["args"][position:position] = ["--alora-merged", str(self.adapter)]
                trained = self.observe(self.managed(cfg, name="trained"))
                self.assertEqual(trained["benchmark_runtime"], baseline)
        changed = deepcopy(base_cfg)
        changed["args"][changed["args"].index("--threads") + 1] = "8"
        self.assertNotEqual(self.observe(self.managed(changed, name="changed"))["benchmark_runtime"], baseline)

    def test_source_secrets_and_raw_private_config_are_not_exposed(self):
        row = self.observe(self.managed())
        public = json.dumps(row, sort_keys=True)
        for secret in (self.cfg["api_key"], self.cfg["log"], "api_key"):
            self.assertNotIn(secret, public)
        self.assertIn("configuration_sha256", row["benchmark_runtime"])


class RuntimeEvidenceTests(ArtifactFixture):
    """Real runtime observer and hashing; GPU query functions return CPU fixtures."""

    UUID = "GPU-00000000-0000-0000-0000-000000000001"
    OTHER_UUID = "GPU-00000000-0000-0000-0000-000000000002"

    def setUp(self):
        super().setUp()
        self.library = self.write("a-fixture.so", b"\x7fELF-first-cpu-test-library")
        self.extra_library = self.write("z-fixture.so", b"\x7fELF-second-cpu-test-library")
        self.launch_inventory = self.inventory()
        self.pid = 42001
        self.child = {"pid": self.pid, "start_ticks": "12345", "control_group": "/fixture"}
        self.proc = self.root / "proc"
        process = self.proc / str(self.pid)
        process.mkdir(parents=True)
        self.maps = process / "maps"
        self.initial_maps = self.mapping(self.engine) + self.mapping(self.library)
        self.maps.write_text(self.initial_maps)
        self.environ = process / "environ"
        self.secret = "private-runtime-token-DO-NOT-EXPOSE"
        self.environ.write_bytes(b"PATH=/fixture/bin\0PRIVATE_TOKEN=" + self.secret.encode()
                                 + b"\0INVOCATION_ID=first-invocation\0")
        self.cpuinfo = self.proc / "cpuinfo"
        self.cpuinfo.write_text("processor : 0\nvendor_id : FixtureCPU\nmodel name : CPU fixture\n"
                                "cpu cores : 2\nflags : fixture_flag\n")
        self.query_output = f"{self.UUID}, CPU test GPU, 580.178.04\n"
        self.proc_patch = patch.object(provenance, "PROC_ROOT", self.proc)
        self.proc_patch.start()
        self.addCleanup(self.proc_patch.stop)
        self.allocation_patch = patch("engines._gpu_allocations", return_value=[
            (self.pid, self.UUID, 16), (self.pid + 1, self.OTHER_UUID, 128)])
        self.allocations = self.allocation_patch.start()
        self.addCleanup(self.allocation_patch.stop)
        self.command_patch = patch("engines._command", side_effect=self.gpu_query)
        self.command = self.command_patch.start()
        self.addCleanup(self.command_patch.stop)

    def gpu_query(self, args, **kwargs):
        self.assertEqual(args, ["nvidia-smi", "--query-gpu=uuid,name,driver_version", "--format=csv,noheader,nounits"])
        return SimpleNamespace(stdout=self.query_output)

    def mapping(self, path, *, inode=None, device=None, suffix=""):
        info = path.stat()
        device = device if device is not None else f"{os.major(info.st_dev):x}:{os.minor(info.st_dev):x}"
        inode = info.st_ino if inode is None else inode
        address = {self.engine: 0x1000, self.library: 0x3000, self.extra_library: 0x5000}[path]
        return f"{address:x}-{address + 0x1000:x} r-xp 00000000 {device} {inode} {path}{suffix}\n"

    def evidence(self, cache=None):
        return provenance._runtime_evidence(self.child, self.launch_inventory, cache or provenance.ContentCache())

    def test_actual_file_hashes_gpu_and_cpu_evidence_are_collected(self):
        result = self.evidence()
        self.assertEqual(result["gpu_devices"], [{"uuid": self.UUID, "name": "CPU test GPU", "driver": "580.178.04"}])
        self.assertEqual({row["path"]: row["sha256"] for row in result["mapped_runtime_files"]},
                         {str(path): hashlib.sha256(path.read_bytes()).hexdigest() for path in (self.engine, self.library)})
        self.assertRegex(result["cpu_sha256"], r"^[0-9a-f]{64}$")
        self.assertTrue(result["kernel"])
        self.command.assert_called_once()

    def test_gpu_uuid_driver_and_unique_observation_are_required(self):
        for output in (f"{self.OTHER_UUID}, CPU test GPU, 580.178.04\n",
                       f"{self.UUID}, CPU test GPU, \n",
                       f"{self.UUID}, CPU test GPU\n", self.query_output * 2):
            with self.subTest(output=output):
                self.query_output = output
                with self.assertRaises(EngineError):
                    self.evidence()

    def test_another_process_gpu_allocation_does_not_identify_the_child(self):
        self.allocations.return_value = [(self.pid + 1, self.UUID, 16)]
        with self.assertRaises(EngineError):
            self.evidence()
        self.command.assert_not_called()

    def test_deleted_mapping_is_rejected_even_if_its_old_path_exists(self):
        self.maps.write_text(self.mapping(self.engine) + self.mapping(self.library, suffix=" (deleted)"))
        with self.assertRaisesRegex(EngineError, "deleted"):
            self.evidence()

    def test_mapping_device_and_inode_must_match_the_file(self):
        info = self.library.stat()
        for mapping in (self.mapping(self.library, inode=info.st_ino + 1),
                        self.mapping(self.library, device=f"{os.major(info.st_dev):x}:{os.minor(info.st_dev) + 1:x}")):
            with self.subTest(mapping=mapping):
                self.maps.write_text(self.mapping(self.engine) + mapping)
                with self.assertRaises(EngineError):
                    self.evidence()

    def test_library_changed_after_prelaunch_capture_is_rejected(self):
        self.library.write_bytes(b"X" * self.library.stat().st_size)
        self.assertGreater(self.library.stat().st_ctime_ns, self.launch_inventory["captured_ns"])
        with self.assertRaises(EngineError):
            self.evidence()

    def test_duplicate_and_malformed_environment_entries_are_rejected(self):
        for value in (b"PRIVATE_TOKEN=first\0PRIVATE_TOKEN=second\0",
                      b"INVOCATION_ID=first\0INVOCATION_ID=second\0", b"NO_SEPARATOR\0"):
            with self.subTest(value=value):
                self.environ.write_bytes(value)
                with self.assertRaises(EngineError):
                    self.evidence()

    def test_proc_maps_environment_and_cpuinfo_reads_are_bounded(self):
        for path, limit in ((self.maps, 16 * 1024 * 1024),
                            (self.environ, 1024 * 1024), (self.cpuinfo, 4 * 1024 * 1024)):
            with self.subTest(path=path.name):
                original = path.read_bytes()
                try:
                    with path.open("wb") as stream:
                        stream.truncate(limit + 1)
                    with self.assertRaisesRegex(EngineError, "bounded"):
                        self.evidence()
                finally:
                    path.write_bytes(original)

    def test_environment_secret_is_hashed_stably_without_exposure(self):
        before = self.evidence()
        public = json.dumps(before, sort_keys=True)
        self.assertNotIn(self.secret, public)
        self.assertNotIn(self.secret.encode().hex(), public)
        self.assertNotIn("PRIVATE_TOKEN", public)
        self.assertRegex(before["environment_sha256"], r"^[0-9a-f]{64}$")
        self.environ.write_bytes(b"INVOCATION_ID=second-invocation\0PRIVATE_TOKEN=" + self.secret.encode()
                                 + b"\0PATH=/fixture/bin\0")
        reordered = self.evidence()
        self.assertEqual(before["environment_sha256"], reordered["environment_sha256"])
        self.environ.write_bytes(b"PATH=/fixture/bin\0PRIVATE_TOKEN=changed-private-token\0")
        self.assertNotEqual(before["environment_sha256"], self.evidence()["environment_sha256"])

    def test_new_library_mapping_before_final_reread_is_rejected(self):
        def query_with_new_mapping(args, **kwargs):
            self.maps.write_text(self.initial_maps + self.mapping(self.extra_library))
            return self.gpu_query(args, **kwargs)

        self.command.side_effect = query_with_new_mapping
        with self.assertRaisesRegex(EngineError, "mappings changed"):
            self.evidence()
        self.command.assert_called_once()

    def test_anonymous_map_churn_is_accepted(self):
        before = self.evidence()

        def query_with_anonymous_churn(args, **kwargs):
            self.maps.write_text(self.initial_maps
                                 + "7000-8000 rw-p 00000000 00:00 0 [heap]\n"
                                 + "9000-a000 rwxp 00000000 00:00 0\n")
            return self.gpu_query(args, **kwargs)

        self.command.side_effect = query_with_anonymous_churn
        self.assertEqual(before, self.evidence())

    def test_library_changed_after_its_hash_is_rejected_by_final_inventory_check(self):
        self.maps.write_text(self.initial_maps + self.mapping(self.extra_library))
        hashed = []

        class ChangeEarlierLibrary(provenance.ContentCache):
            def digest(inner, saved):
                value = super().digest(saved)
                hashed.append(saved["path"])
                if saved["path"] == str(self.extra_library):
                    self.library.write_bytes(b"Y" * self.library.stat().st_size)
                return value

        with self.assertRaises(EngineError):
            self.evidence(ChangeEarlierLibrary())
        self.assertIn(str(self.extra_library), hashed)
        self.assertLess(hashed.index(str(self.library)), hashed.index(str(self.extra_library)))


class ContentCacheConcurrencyTests(ArtifactFixture):
    def test_growth_does_not_hash_beyond_admitted_bytes(self):
        saved = provenance.file_identity(self.base, "base")
        cache = provenance.ContentCache()
        original = hashlib.sha256
        hashed = []
        path = self.base

        class GrowingHash:
            def __init__(self):
                self.inner = original()

            def update(self, chunk):
                hashed.append(len(chunk))
                if sum(hashed) > saved["instance"]["bytes"]:
                    raise AssertionError("Hashed beyond the admitted length")
                self.inner.update(chunk)
                with path.open("ab") as stream:
                    stream.write(b"x" * 64)

            def hexdigest(self):
                return self.inner.hexdigest()

        with patch.object(provenance, "CHUNK", 4), patch.object(provenance.hashlib, "sha256", GrowingHash):
            with self.assertRaisesRegex(EngineError, "changed while hashing"):
                cache.digest(saved)
        self.assertEqual(saved["instance"]["bytes"], sum(hashed))
        self.assertFalse(cache.cache)
        self.assertFalse(cache.inflight)

    def test_concurrent_same_identity_reads_once_without_serializing_other_files(self):
        from concurrent.futures import ThreadPoolExecutor
        import threading

        cache = provenance.ContentCache()
        saved = provenance.file_identity(self.base, "base")
        other = provenance.file_identity(self.adapter, "adapter")
        entered, release, waiting = threading.Event(), threading.Event(), threading.Event()
        calls = []
        original = cache._read_digest

        def held(record):
            calls.append(record)
            if record == saved:
                entered.set()
                if not release.wait(5):
                    raise AssertionError("Test did not release the reader")
            return original(record)

        with patch.object(cache, "_read_digest", side_effect=held), ThreadPoolExecutor(max_workers=3) as pool:
            first = pool.submit(cache.digest, saved)
            try:
                self.assertTrue(entered.wait(2))
                with cache.lock:
                    event = cache.inflight[provenance._canonical(saved)]
                real_wait = event.wait

                def observe_wait():
                    waiting.set()
                    return real_wait(5)

                with patch.object(event, "wait", side_effect=observe_wait):
                    second = pool.submit(cache.digest, saved)
                    self.assertTrue(waiting.wait(2))
                    self.assertEqual(pool.submit(cache.digest, other).result(2),
                                     hashlib.sha256(self.adapter.read_bytes()).hexdigest())
                    release.set()
                    expected = hashlib.sha256(self.base.read_bytes()).hexdigest()
                    self.assertEqual(first.result(2), expected)
                    self.assertEqual(second.result(2), expected)
            finally:
                release.set()
        self.assertEqual([saved, other], calls)
        self.assertFalse(cache.inflight)

    def test_failed_reader_releases_waiters_without_caching_failure(self):
        from concurrent.futures import ThreadPoolExecutor
        import threading

        cache = provenance.ContentCache()
        saved = provenance.file_identity(self.base, "base")
        entered, release, waiting = threading.Event(), threading.Event(), threading.Event()
        original = cache._read_digest
        calls = []

        def fail_once(record):
            calls.append(record)
            if len(calls) == 1:
                entered.set()
                if not release.wait(5):
                    raise AssertionError("Test did not release the reader")
                raise EngineError("Fixture read failure")
            return original(record)

        with patch.object(cache, "_read_digest", side_effect=fail_once), ThreadPoolExecutor(max_workers=2) as pool:
            first = pool.submit(cache.digest, saved)
            try:
                self.assertTrue(entered.wait(2))
                with cache.lock:
                    event = cache.inflight[provenance._canonical(saved)]
                real_wait = event.wait

                def observe_wait():
                    waiting.set()
                    return real_wait(5)

                with patch.object(event, "wait", side_effect=observe_wait):
                    second = pool.submit(cache.digest, saved)
                    self.assertTrue(waiting.wait(2))
                    release.set()
                    with self.assertRaisesRegex(EngineError, "Fixture read failure"):
                        first.result(2)
                    self.assertEqual(second.result(2), hashlib.sha256(self.base.read_bytes()).hexdigest())
            finally:
                release.set()
        self.assertEqual([saved, saved], calls)
        self.assertFalse(cache.inflight)


if __name__ == "__main__":
    unittest.main()
