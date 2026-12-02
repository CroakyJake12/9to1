"""CPU device-identity regressions; never create or open a GPU context."""
import os
from pathlib import Path
import stat
from types import SimpleNamespace
import tempfile
import unittest
from unittest import mock

import gpu_device

RTX = "GPU-6cc11d2c-f0b1-4c95-d8f6-bfc3832655c2"
OTHER = "GPU-b15521a1-14ac-96c1-7166-44abeb5db769"


class GpuIdentityTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.proc = self.root / "proc"
        self.proc.mkdir()
        self.query = mock.Mock(side_effect=AssertionError("No query expected"))
        patcher = mock.patch.object(gpu_device, "_device_node",
            side_effect=lambda number, root: str(Path(root) / ("nvidia" + str(number))))
        patcher.start()
        self.addCleanup(patcher.stop)

    def metadata(self, bus, uuid, minor, extra=""):
        p = self.proc / bus
        p.mkdir(exist_ok=True)
        (p / "information").write_text(
            "Model: CPU fixture\nGPU UUID: " + uuid + "\nBus Location: " + bus +
            "\nDevice Minor: " + str(minor) + "\n" + extra)

    def resolve(self):
        return gpu_device.resolve_gpu_device(RTX, self.query, proc_root=self.proc,
                                             device_root=self.root / "dev")

    def xml(self, uuid=RTX, minor="7", extra=""):
        return '<nvidia_smi_log><gpu id="00000000:01:00.0"><uuid>' + uuid + \
            '</uuid><minor_number>' + minor + '</minor_number></gpu>' + extra + '</nvidia_smi_log>'

    def test_uuid_selects_kernel_minor_without_assuming_enumeration_index(self):
        self.metadata("0000:01:00.0", OTHER, 1)
        self.metadata("0000:05:00.0", RTX, 7)
        value = self.resolve()
        self.assertEqual((value["uuid"], value["minor"], value["pci"]), (RTX, 7, "0000:05:00.0"))
        self.assertEqual(value["source"], "nvidia-driver-proc")
        self.assertTrue(value["device_node"].endswith("/nvidia7"))
        self.query.assert_not_called()

    def test_zero_is_a_valid_minor(self):
        self.metadata("0000:01:00.0", RTX, 0)
        self.assertEqual(self.resolve()["minor"], 0)

    def test_missing_proc_uses_uuid_bound_xml_detail_query(self):
        self.proc.rmdir()
        self.query.side_effect = None
        self.query.return_value = SimpleNamespace(stdout=self.xml())
        value = self.resolve()
        self.assertEqual(value["minor"], 7)
        self.assertEqual(value["source"], "nvidia-smi-xml")
        self.query.assert_called_once_with(["nvidia-smi", "--id=" + RTX, "-q", "-x"])

    def test_absent_or_duplicate_uuid_never_falls_back_to_an_index(self):
        for duplicate in (False, True):
            with self.subTest(duplicate=duplicate):
                self.metadata("0000:01:00.0", RTX if duplicate else OTHER, 1)
                if duplicate:
                    self.metadata("0000:05:00.0", RTX, 7)
                with self.assertRaisesRegex(ValueError, "absent or ambiguous"):
                    self.resolve()
                self.query.assert_not_called()

    def test_invalid_minor_is_not_replaced_by_gpu_index(self):
        for value in ("N/A", "-1", "256", "7.0", "0x7", ""):
            with self.subTest(value=value):
                self.metadata("0000:01:00.0", RTX, value)
                with self.assertRaises(ValueError):
                    self.resolve()
                self.query.assert_not_called()

    def test_conflicting_kernel_pci_or_duplicate_fields_are_refused(self):
        self.metadata("0000:01:00.0", RTX, 7, "Device Minor: 0\n")
        with self.assertRaisesRegex(ValueError, "duplicate"):
            self.resolve()
        self.metadata("0000:01:00.0", RTX, 7)
        p = self.proc / "0000:01:00.0/information"
        p.write_text(p.read_text().replace("Bus Location: 0000:01:00.0", "Bus Location: 0000:05:00.0"))
        with self.assertRaisesRegex(ValueError, "PCI identity"):
            self.resolve()

    def test_xml_requires_one_exact_physical_uuid(self):
        self.proc.rmdir()
        duplicate = '<gpu id="00000000:05:00.0"><uuid>' + RTX + '</uuid><minor_number>1</minor_number></gpu>'
        self.query.side_effect = None
        for raw in (self.xml(OTHER), self.xml(extra=duplicate)):
            with self.subTest(raw=raw):
                self.query.return_value = SimpleNamespace(stdout=raw)
                with self.assertRaisesRegex(ValueError, "absent or ambiguous"):
                    self.resolve()

    def test_xml_shape_size_entities_and_minor_are_bounded(self):
        self.proc.rmdir()
        self.query.side_effect = None
        for raw in ("<bad>", "<other/>", "x" * (gpu_device.XML_LIMIT+1),
                    '<!DOCTYPE a [<!ENTITY x "bad">]>' + self.xml(), self.xml(minor="N/A")):
            with self.subTest(size=len(raw)):
                self.query.return_value = SimpleNamespace(stdout=raw)
                with self.assertRaises(ValueError):
                    self.resolve()

    def test_metadata_size_is_bounded(self):
        self.metadata("0000:01:00.0", RTX, 7, "x" * gpu_device.PROC_LIMIT)
        with self.assertRaisesRegex(ValueError, "bound"):
            self.resolve()

    def test_unqualified_device_selectors_are_refused(self):
        for value in ("0", "cpu", "GPU-wrong", "MIG-" + RTX, None):
            with self.subTest(value=value):
                with self.assertRaisesRegex(ValueError, "exact physical"):
                    gpu_device.resolve_gpu_device(value, self.query, proc_root=self.proc)
        self.query.assert_not_called()


class GpuNodeTests(unittest.TestCase):
    def test_only_matching_nvidia_character_node_is_admitted(self):
        good = SimpleNamespace(st_mode=stat.S_IFCHR | 0o660, st_rdev=os.makedev(195, 7))
        with mock.patch.object(Path, "lstat", return_value=good):
            self.assertEqual(gpu_device._device_node(7, Path("/dev")), "/dev/nvidia7")
        bad = [
            SimpleNamespace(st_mode=stat.S_IFREG, st_rdev=0),
            SimpleNamespace(st_mode=stat.S_IFLNK, st_rdev=os.makedev(195, 7)),
            SimpleNamespace(st_mode=stat.S_IFCHR, st_rdev=os.makedev(1, 7)),
            SimpleNamespace(st_mode=stat.S_IFCHR, st_rdev=os.makedev(195, 0)),
        ]
        for info in bad:
            with self.subTest(info=info), mock.patch.object(Path, "lstat", return_value=info):
                with self.assertRaisesRegex(ValueError, "expected character"):
                    gpu_device._device_node(7, Path("/dev"))


if __name__ == "__main__":
    unittest.main()
