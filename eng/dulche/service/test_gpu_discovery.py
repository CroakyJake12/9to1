import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock, patch
from gpu_discovery import discover_gpu_routes, V100_PCI, v100_pci_present
from v100_recover import RTX_UUID, V100_UUID

class DiscoveryTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(); self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name); self.vm = self.root / 'vm'; self.vm.mkdir()
        self.query = Mock(return_value=SimpleNamespace(returncode=0, stdout=f'RTX 5080, {RTX_UUID}\n'))
        self.owned = Mock(return_value=False); self.ssh = Mock()
        for key, val in [('VM', self.vm), ('owned_vm', self.owned), ('ssh', self.ssh)]:
            p = patch('v100_recover.' + key, val); p.start(); self.addCleanup(p.stop)
    def pci(self):
        p = self.root / V100_PCI; p.mkdir(); driver = self.root / 'vfio-pci'; driver.mkdir()
        for key, value in [('vendor','0x10de'),('device','0x1db4'),('class','0x030200')]:
            (p/key).write_text(value)
        (p/'driver').symlink_to(driver, target_is_directory=True)
    def read(self): return discover_gpu_routes(query=self.query, pci_root=self.root)
    def test_first_use_vfio_without_guest_credentials_is_visible_but_unavailable(self):
        self.pci(); rows = self.read(); self.assertTrue(v100_pci_present(self.root))
        self.assertEqual([row['id'] for row in rows], [RTX_UUID,V100_UUID]); self.assertFalse(rows[1]['available'])
        self.assertIn('physically present', rows[1]['reason']); self.owned.assert_not_called(); self.ssh.assert_not_called()
    def test_guest_exact_identity_only(self):
        self.pci(); (self.vm/'id_ed25519').touch(); self.owned.return_value=True
        self.ssh.return_value=SimpleNamespace(stdout=f'Tesla V100, {RTX_UUID}\n')
        self.assertFalse(self.read()[1]['available'])
        self.ssh.return_value=SimpleNamespace(stdout=f'Tesla V100, {V100_UUID}\n')
        self.assertTrue(self.read()[1]['available'])
    def test_native_v100_not_duplicated_or_relabelled(self):
        self.query.return_value.stdout += f'Tesla V100, {V100_UUID}\n'; self.pci()
        rows=self.read(); self.assertEqual(len(rows),2); self.assertEqual(rows[1]['location'],'host'); self.ssh.assert_not_called()
    def test_no_fabricated_guest_for_absent_hardware_and_no_registration(self):
        self.assertEqual(len(self.read()),1)
    def test_failed_nvml_does_not_erase_vfio_inventory(self):
        self.pci(); self.query.return_value.returncode=1
        rows=self.read(); self.assertEqual(len(rows),1); self.assertFalse(rows[0]['available'])
