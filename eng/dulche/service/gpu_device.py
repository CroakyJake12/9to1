"""Resolve a physical NVIDIA UUID to its Linux device node before granting access.

Driver indices are not device minors. Prefer NVIDIA's kernel metadata and use
its documented XML detail query only when proc metadata is unavailable:
https://docs.nvidia.com/datacenter/tesla/mig-user-guide/620/device-nodes-and-capabilities.html
No CUDA context, privilege change, device creation or enumeration-index guess.
"""
from __future__ import annotations

import hashlib
import os
from pathlib import Path
import re
import stat
import xml.etree.ElementTree as ET

_GPU = re.compile(r"GPU-[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\Z")
_BDF = re.compile(r"(?:[0-9a-fA-F]{4}|[0-9a-fA-F]{8}):[0-9a-fA-F]{2}:[0-9a-fA-F]{2}\.[0-7]\Z")
PROC_LIMIT = 16 * 1024
XML_LIMIT = 2 * 1024 * 1024


def _minor(value):
    if not isinstance(value, str) or not re.fullmatch(r"[0-9]{1,3}", value.strip()):
        raise ValueError("NVIDIA driver did not report an ordinary device minor")
    number = int(value.strip())
    if not 0 <= number < 256:
        raise ValueError("NVIDIA device minor exceeds the worker isolation contract")
    return number


def _device_node(number, root):
    path = Path(root) / ("nvidia" + str(number))
    info = path.lstat()
    if (not stat.S_ISCHR(info.st_mode) or os.major(info.st_rdev) != 195
            or os.minor(info.st_rdev) != number):
        raise ValueError("Selected NVIDIA node is not the expected character device")
    return str(path)


def _proc_record(device, root):
    root = Path(root)
    matches = []
    entries = list(root.iterdir())
    if len(entries) > 256:
        raise ValueError("NVIDIA kernel device inventory exceeds its bound")
    for entry in entries:
        if not _BDF.fullmatch(entry.name) or entry.is_symlink() or not entry.is_dir():
            continue
        path = entry / "information"
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC)
        with os.fdopen(fd, "rb") as stream:
            if not stat.S_ISREG(os.fstat(stream.fileno()).st_mode):
                raise ValueError("NVIDIA kernel metadata is not a regular proc file")
            raw = stream.read(PROC_LIMIT + 1)
        if len(raw) > PROC_LIMIT:
            raise ValueError("NVIDIA kernel metadata exceeds its bound")
        fields = {}
        for line in raw.decode("utf-8").splitlines():
            key, separator, value = line.partition(":")
            if separator:
                if key in fields:
                    raise ValueError("NVIDIA kernel metadata has duplicate fields")
                fields[key] = value.strip()
        if fields.get("GPU UUID", "").casefold() != device.casefold():
            continue
        reported_bus = fields.get("Bus Location")
        if reported_bus is not None and reported_bus.casefold() != entry.name.casefold():
            raise ValueError("NVIDIA kernel PCI identity differs from its location")
        matches.append({"uuid": fields["GPU UUID"], "minor": _minor(fields.get("Device Minor")),
                        "pci": entry.name, "source": "nvidia-driver-proc",
                        "metadata_sha256": hashlib.sha256(raw).hexdigest()})
    if len(matches) != 1:
        raise ValueError("Selected physical GPU is absent or ambiguous in NVIDIA kernel metadata")
    return matches[0]


def _xml_record(device, query):
    result = query(["nvidia-smi", "--id=" + device, "-q", "-x"])
    raw = result.stdout.encode("utf-8") if isinstance(result.stdout, str) else result.stdout
    if not isinstance(raw, bytes) or not 0 < len(raw) <= XML_LIMIT:
        raise ValueError("NVIDIA XML device query exceeds its bound")
    if b"<!ENTITY" in raw.upper():
        raise ValueError("NVIDIA XML device query contains an unexpected entity declaration")
    try:
        root = ET.fromstring(raw)
    except ET.ParseError as exc:
        raise ValueError("NVIDIA XML device query is malformed") from exc
    if root.tag != "nvidia_smi_log":
        raise ValueError("NVIDIA XML device query has an unexpected root")
    matches = [item for item in root.findall("gpu")
               if (item.findtext("uuid") or "").strip().casefold() == device.casefold()]
    if len(matches) != 1:
        raise ValueError("Selected physical GPU is absent or ambiguous in NVIDIA XML metadata")
    item = matches[0]
    pci = item.get("id", "")
    if not _BDF.fullmatch(pci):
        raise ValueError("NVIDIA XML PCI identity is invalid")
    return {"uuid": item.findtext("uuid").strip(), "minor": _minor(item.findtext("minor_number")),
            "pci": pci, "source": "nvidia-smi-xml",
            "metadata_sha256": hashlib.sha256(raw).hexdigest()}


def resolve_gpu_device(device, query, *, proc_root=Path("/proc/driver/nvidia/gpus"),
                       device_root=Path("/dev")):
    if not isinstance(device, str) or not _GPU.fullmatch(device):
        raise ValueError("An exact physical NVIDIA GPU UUID is required")
    try:
        record = _proc_record(device, proc_root)
    except (FileNotFoundError, PermissionError):
        # A documented alternative for absent/unreadable proc metadata. An
        # ambiguous or conflicting identity is never converted into a guess.
        record = _xml_record(device, query)
    record["device_node"] = _device_node(record["minor"], device_root)
    return {"schema": "dulche-physical-gpu-device-v1", **record}
