"""Offline checks for the reviewed persistent V100 RAM profile and boot choice."""

import contextlib
import hashlib
import json
import os
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import v100_recover as recovery


class PersistentMemoryProfileTests(unittest.TestCase):
    def setUp(self):
        self.stack = contextlib.ExitStack()
        self.addCleanup(self.stack.close)
        self.root = Path(self.stack.enter_context(tempfile.TemporaryDirectory())).resolve()
        self.vm = self.root / "vm"
        self.vm.mkdir()
        self.unit = self.root / "user" / recovery.GUEST_UNIT
        self.unit.parent.mkdir()
        self.drop = self.unit.with_name(recovery.GUEST_UNIT + ".d") / "80-qualification-ram8g.conf"
        self.drop.parent.mkdir()
        self.registration = self.vm / "9to1-memory-profile.json"
        for name, value in (("VM", self.vm), ("USER_VM_UNIT", self.unit),
                            ("MEMORY_PROFILE", self.registration)):
            self.stack.enter_context(patch.object(recovery, name, value))
        for path, content in ((self.unit, b"reviewed baseline\n"),
                              (self.drop, b"reviewed RAM override\n")):
            path.write_bytes(content)
            path.chmod(0o600)
        self.cfg = {
            "schema": "9to1.v100-memory-profile/v1",
            "unit": recovery.GUEST_UNIT,
            "ram_mib": 8192,
            "memory_max_bytes": 10 * 1024**3,
            "memory_swap_max_bytes": 0,
            "base_unit": {"path": str(self.unit),
                          "sha256": hashlib.sha256(self.unit.read_bytes()).hexdigest()},
            "drop_in": {"path": str(self.drop),
                        "sha256": hashlib.sha256(self.drop.read_bytes()).hexdigest()},
            "argv": recovery._guest_arguments(8192, self.vm / "serial-reviewed.log"),
        }
        self.properties = {
            "FragmentPath": str(self.unit), "DropInPaths": str(self.drop),
            "NeedDaemonReload": "no", "Transient": "no", "Type": "exec",
            "MemoryMax": str(10 * 1024**3), "MemorySwapMax": "0",
        }
        self.command = self.stack.enter_context(
            patch.object(recovery, "run", side_effect=self.show))
        self.save()

    def save(self):
        self.registration.write_text(json.dumps(self.cfg))
        self.registration.chmod(0o600)

    def show(self, args):
        self.assertEqual(args[:4], ["systemctl", "--user", "show", recovery.GUEST_UNIT])
        return SimpleNamespace(stdout="".join(k + "=" + v + "\n"
                                              for k, v in self.properties.items()))

    def test_valid_registration_accepts_exact_loaded_profile(self):
        self.assertEqual(recovery.persistent_memory_profile(), self.cfg)
        self.command.assert_called_once()

    def test_absent_profile_retains_legacy_only_without_persistent_unit(self):
        self.registration.unlink()
        with self.assertRaisesRegex(RuntimeError, "unregistered persistent"):
            recovery.persistent_memory_profile()
        self.unit.unlink()
        self.assertIsNone(recovery.persistent_memory_profile())
        self.command.assert_not_called()

    def test_unit_and_override_are_both_hash_bound(self):
        for path in (self.unit, self.drop):
            with self.subTest(path=path.name):
                original = path.read_bytes()
                path.write_bytes(original + b"changed\n")
                with self.assertRaisesRegex(RuntimeError, "content changed"):
                    recovery.persistent_memory_profile()
                path.write_bytes(original)
        self.command.assert_not_called()

    def test_symlink_and_group_writable_registration_are_refused(self):
        saved = self.registration.read_bytes()
        target = self.vm / "elsewhere.json"
        target.write_bytes(saved)
        self.registration.unlink()
        self.registration.symlink_to(target)
        with self.assertRaisesRegex(RuntimeError, "protected regular"):
            recovery.persistent_memory_profile()
        self.registration.unlink()
        self.registration.write_bytes(saved)
        self.registration.chmod(0o660)
        with self.assertRaisesRegex(RuntimeError, "protected regular"):
            recovery.persistent_memory_profile()
        self.command.assert_not_called()

    def test_unowned_or_writable_unit_files_are_refused(self):
        self.drop.chmod(0o662)
        with self.assertRaisesRegex(RuntimeError, "protected regular"):
            recovery.persistent_memory_profile()
        self.drop.chmod(0o600)
        with patch.object(recovery.os, "getuid", return_value=os.getuid() + 1):
            with self.assertRaisesRegex(RuntimeError, "protected regular"):
                recovery.persistent_memory_profile()
        self.command.assert_not_called()

    def test_limits_are_exact_integers_and_no_unknown_registration_fields(self):
        for key, value in (("ram_mib", 2560), ("memory_max_bytes", 12 * 1024**3),
                           ("memory_swap_max_bytes", False), ("schema", "unknown")):
            with self.subTest(key=key):
                original = self.cfg[key]
                self.cfg[key] = value
                self.save()
                with self.assertRaisesRegex(RuntimeError, "reviewed 8 GiB"):
                    recovery.persistent_memory_profile()
                self.cfg[key] = original
        self.cfg["ignored_extra"] = True
        self.save()
        with self.assertRaisesRegex(RuntimeError, "Invalid persistent"):
            recovery.persistent_memory_profile()
        self.command.assert_not_called()

    def test_registered_argv_cannot_redirect_disk_port_or_add_devices(self):
        original = list(self.cfg["argv"])
        cases = []
        disk = list(original)
        at = next(i for i, arg in enumerate(disk) if "v100-vm.qcow2" in arg)
        disk[at] = "file=/unrelated.qcow2,if=virtio,format=qcow2"
        cases.append(disk)
        network = list(original)
        at = network.index("-netdev") + 1
        network[at] = network[at].replace("127.0.0.1:2222", "0.0.0.0:2222")
        cases.append(network)
        cases.append(original + ["-device", "vfio-pci,host=0000:01:00.0"])
        serial = list(original)
        serial[serial.index("-serial") + 1] = "file:/tmp/not-owned.log"
        cases.append(serial)
        for argv in cases:
            with self.subTest(argv=argv[-2:]):
                self.cfg["argv"] = argv
                self.save()
                with self.assertRaisesRegex(RuntimeError, "topology changed"):
                    recovery.persistent_memory_profile()
        self.command.assert_not_called()

    def test_loaded_manager_properties_must_match_without_extra_overrides(self):
        for key, value in (("FragmentPath", "/etc/systemd/user/other.service"),
                           ("DropInPaths", str(self.drop) + " /other.conf"),
                           ("NeedDaemonReload", "yes"), ("Transient", "yes"),
                           ("Type", "simple"), ("MemoryMax", "3984588800"),
                           ("MemorySwapMax", "infinity")):
            with self.subTest(key=key):
                original = self.properties[key]
                self.properties[key] = value
                with self.assertRaisesRegex(RuntimeError, "Loaded persistent"):
                    recovery.persistent_memory_profile()
                self.properties[key] = original


class BootChoiceTests(unittest.TestCase):
    class BootStarted(Exception):
        pass

    def setUp(self):
        self.stack = contextlib.ExitStack()
        self.addCleanup(self.stack.close)
        self.vm = Path(self.stack.enter_context(tempfile.TemporaryDirectory()))
        for name in ("v100-vm.qcow2", "vm_vars.fd", "seed.img", "id_ed25519"):
            (self.vm / name).touch()
        self.stack.enter_context(patch.object(recovery, "VM", self.vm))
        self.stack.enter_context(patch.object(recovery, "identity", return_value=Path("/18")))
        self.stack.enter_context(patch.object(recovery.time, "time", return_value=1234))
        self.mem = 32 * 1024**2
        original_read = Path.read_text

        def read_text(path, *args, **kwargs):
            if path == Path("/proc/meminfo"):
                return "MemAvailable: " + str(self.mem) + " kB\n"
            return original_read(path, *args, **kwargs)

        self.stack.enter_context(patch.object(Path, "read_text", read_text))
        self.command = self.stack.enter_context(patch.object(recovery, "run", side_effect=self.run_command))
        self.stack.enter_context(patch.object(recovery, "wait_for", side_effect=self.BootStarted))
        self.attach = self.stack.enter_context(patch.object(recovery, "authority"))
        self.ssh = self.stack.enter_context(patch.object(recovery, "ssh"))
        self.starts = []

    def run_command(self, args, **kwargs):
        if args[0] == "ss":
            return SimpleNamespace(stdout="")
        if args[0] == "nvidia-smi":
            return SimpleNamespace(stdout=recovery.RTX_UUID + "\n")
        if args[0] == "systemd-run" or args[:3] == ["systemctl", "--user", "start"]:
            self.starts.append(args)
            return SimpleNamespace(stdout="")
        self.fail("Unexpected command " + repr(args))

    def test_registered_profile_starts_existing_unit_without_replacing_it(self):
        profile = {"argv": recovery._guest_arguments(8192, self.vm / "serial-reviewed.log")}
        progress = {}
        with patch.object(recovery, "persistent_memory_profile", return_value=profile):
            with self.assertRaises(self.BootStarted):
                recovery.boot_guest(progress)
        self.assertEqual(self.starts, [["systemctl", "--user", "start", recovery.GUEST_UNIT]])
        self.assertEqual(progress, {"memory_profile": "8gib-persistent", "created_vm": True})
        self.attach.assert_not_called()
        self.ssh.assert_not_called()

    def test_absent_profile_preserves_original_transient_limits_and_topology(self):
        with patch.object(recovery, "persistent_memory_profile", return_value=None):
            with self.assertRaises(self.BootStarted):
                recovery.boot_guest({})
        self.assertEqual(len(self.starts), 1)
        args = self.starts[0]
        self.assertEqual(args[0], "systemd-run")
        self.assertIn("MemoryMax=3800M", args)
        self.assertIn("MemorySwapMax=0", args)
        qemu = args.index("/usr/bin/qemu-system-x86_64")
        self.assertEqual(args[qemu:], recovery._guest_arguments(2560, self.vm / "serial-dulche-1234.log"))
        self.attach.assert_not_called()
        self.ssh.assert_not_called()

    def test_persistent_profile_keeps_eight_gib_host_margin_before_start(self):
        self.mem = 18 * 1024**2 - 1
        with patch.object(recovery, "persistent_memory_profile", return_value={"argv": []}):
            with self.assertRaisesRegex(RuntimeError, "18 GiB"):
                recovery.boot_guest({})
        self.assertEqual(self.starts, [])
        self.attach.assert_not_called()

    def test_external_completed_guard_cannot_be_rearmed_by_memory_registration(self):
        with (patch.object(recovery, "STANDBY", self.vm / "standby"),
              patch.object(recovery, "active", return_value=False),
              patch.object(recovery, "other_guard", return_value=True)):
            with self.assertRaisesRegex(RuntimeError, "external watchdog"):
                with recovery.detached_boot_standby(self.vm, {}):
                    self.fail("External guard requires an owned handover")
        self.assertFalse((self.vm / "standby").exists())
        self.assertEqual(self.starts, [])


if __name__ == "__main__":
    unittest.main()
