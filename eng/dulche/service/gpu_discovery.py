"""Read-only physical inventory. PCI presence and guest runtime identity are distinct."""
from pathlib import Path
import re
import subprocess

_UUID = re.compile(r"GPU-[a-fA-F0-9]{8}(?:-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}\Z")
# Existing protected V100 launcher is pinned to this host PCI assignment. A
# PCI product match alone is NOT proof of the registered physical UUID.
V100_PCI = "0000:05:00.0"


def v100_pci_present(root=Path('/sys/bus/pci/devices')):
    device = root / V100_PCI
    try:
        return ((device / 'vendor').read_text().strip().lower() == '0x10de'
                and (device / 'device').read_text().strip().lower() == '0x1db4'
                and (device / 'class').read_text().strip().lower() == '0x030200'
                and (device / 'driver').resolve(strict=True).name == 'vfio-pci')
    except (OSError, RuntimeError):
        return False


def parse_host_rows(raw):
    result = []
    for line in raw.splitlines()[:64]:
        parts = [part.strip() for part in line.split(',')]
        if len(parts) != 2 or not _UUID.fullmatch(parts[1]) or not parts[0] or len(parts[0]) > 200:
            continue
        result.append({'id': parts[1], 'uuid': parts[1], 'name': parts[0], 'location': 'host', 'available': True})
    return result


def discover_gpu_routes(*, query, pci_root=Path('/sys/bus/pci/devices')):
    from v100_recover import V100_UUID, VM, owned_vm, ssh
    rows = []
    try:
        # Inventory must not disappear because utilisation or thermal telemetry
        # is temporarily N/A. Those remain separate admission/safety checks.
        result = query(['nvidia-smi', '--query-gpu=name,uuid', '--format=csv,noheader'], timeout=3, check=False)
        if result.returncode == 0:
            rows = parse_host_rows(result.stdout)
    except (OSError, subprocess.SubprocessError):
        pass
    # A native-bound V100 is not the isolated VM route; don't duplicate its UUID.
    if any(row['id'].casefold() == V100_UUID.casefold() for row in rows):
        return rows
    physical = v100_pci_present(pci_root)
    registered = (VM / 'id_ed25519').is_file()
    if not (physical or registered):
        return rows
    reason = ('A Tesla V100 is physically present at ' + V100_PCI + ' (VFIO); '
              'the registered guest UUID and runtime are not verified.' if physical else
              'The registered isolated V100 VM is offline or its identity is unavailable.')
    guest = {'id': V100_UUID, 'name': 'Tesla V100 (registered VM route)', 'location': 'vm',
             'available': False, 'reason': reason}
    # Expose the registered route as unavailable until the existing trusted
    # running guest proves the exact UUID. Never start/wake it for discovery.
    if registered:
        try:
            if owned_vm():
                raw = ssh('nvidia-smi --query-gpu=name,uuid --format=csv,noheader', timeout=5).stdout
                matches = [row for row in parse_host_rows(raw) if row['id'] == V100_UUID and 'V100' in row['name']]
                if len(matches) == 1:
                    guest.update(name=matches[0]['name'], available=True, reason=None)
        except (OSError, ValueError, RuntimeError, subprocess.SubprocessError):
            pass
    rows.append(guest)
    return rows
