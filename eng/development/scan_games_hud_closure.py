#!/usr/bin/env python3
"""Fail-closed Games HUD package/closure privacy and exact manifest check. Does not sign or package."""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path, PurePosixPath
import stat
import struct
import sys
import zipfile

MAX_BYTES = 128 * 1024 * 1024
MAX_CLOSURE = 512 * 1024 * 1024
MAX_MEMBERS = 2048
AUTHORED_PINS = {
    "runtime_source": "3e3c9b6bf433eddc4b11a1af69e3672e7eab2306",
    "avalonia_tree": "eddc64923d8ab3f08fe5e5f2118212c119c4b8e8",
    "avalonia_upstream": "fe2741d62a467c3efa4f0c5f68f7861bc338c99f",
    "avalonia_fork": "1c465a47b097e849250f3928a8ea8c475a02ec32",
    "dbus": "864a05282841bf04006890f04d11d60d1a046aa9",
    "xamlx": "009d4815470cf4bf71d1adbb633a5d81dcb2bb52",
    "engine_sha256": "fc1bd592b5e771c65d52968f99835b4f2b7fe7b7cbc141e202cb63e01c95ec4d",
    "microcom_source": "28850f85fb586488828ab7267ed4a87e8c970b51",
    "microcom_local_binary_sha256": "08b8d1fd8c3d1aa780cdc4ba431412e4cbb4219d3efe5da4cff2e44345e8f4e6",
    "microcom_two_root_receipt_sha256": "4e3e8a7a98c9d4141e05b9187fbdae4f6bb80ae3d450a41460e4532c12b9c536",
    "companion_sha256": "bd7b3f615706cf3de5773bf989c444464cc8b89c2e73764df5730f150be7a2a7",
}
BASE_DENY = ("/home/", "/Users/", "/tmp/", "/var/tmp/", "/private/var/", "/workspace/",
             "/workspaces/", "/builds/", "/run/user/", "\\Users\\", "\\agent\\_work\\")
REQUIRED = {"CakeOS.Cui.Runtime.dll", "CakeOS.Cui.Core.dll", "CakeOS.Cui.Language.dll", "CakeOS.Cui.Themes.dll",
            "Avalonia.Base.dll", "Avalonia.Controls.dll", "Avalonia.Skia.dll", "Avalonia.Headless.dll",
            "SkiaSharp.dll", "HarfBuzzSharp.dll", "libSkiaSharp.so", "libHarfBuzzSharp.so"}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def hexsha(value):
    return isinstance(value, str) and len(value) == 64 and all(ch in "0123456789abcdef" for ch in value)


def checked_json(path):
    return json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=unique_pairs)


def unique_pairs(pairs):
    answer = {}
    for key, value in pairs:
        require(key not in answer, "duplicate JSON key")
        answer[key] = value
    return answer


def provenance(doc):
    require(isinstance(doc, dict) and set(doc) == set(AUTHORED_PINS) | {"sdk_tree_sha256", "offline_feed_manifest_sha256"},
            "missing or extra closure provenance")
    require(all(doc[k] == v for k, v in AUTHORED_PINS.items())
            and all(hexsha(doc[k]) for k in ("sdk_tree_sha256", "offline_feed_manifest_sha256")),
            "donor or verified build-input provenance differs from required exact pins")


def canonical(name):
    require(len(name) <= 256 and "\\" not in name and "!" not in name
            and all(ord(c) >= 32 and ord(c) != 127 for c in name)
            and name.strip() == name, "invalid package member name")
    parts = name.split("/")
    require(all(part not in ("", ".", "..") and ":" not in part for part in parts), "noncanonical package member")
    return name


def read_local(file):
    fd = os.open(file, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, "rb") as stream:
        before = os.fstat(stream.fileno())
        require(stat.S_ISREG(before.st_mode) and before.st_nlink == 1 and before.st_size <= MAX_BYTES,
                "nonregular, linked or oversized candidate member")
        data = stream.read(before.st_size + 1)
        after = os.fstat(stream.fileno())
        require(len(data) == before.st_size and (before.st_size, before.st_ino, before.st_mtime_ns, before.st_ctime_ns)
                == (after.st_size, after.st_ino, after.st_mtime_ns, after.st_ctime_ns), "candidate changed during scan")
        return data


# The three immutable official NuGet donor members have neutral /_/ source mappings.
# Their archive and member hashes were independently compared to the exact NuGet.org
# version bytes; these are data-only exceptions for one structural record sequence,
# never an exception to any private-marker scan. No MicroCom exception.
OFFICIAL_NEUTRAL_CODEVIEW = {
    "HarfBuzzSharp.dll": (
        "55e72ac23263f8e12484f3435e02ec22fac9eff6e6d169bb0a8c246be6b99d29",
        b"/_/binding/HarfBuzzSharp/obj/Release/net8.0/HarfBuzzSharp.pdb"),
    "SkiaSharp.dll": (
        "24a0ec07162bb5a69f673d12c1326dd79994cc9ce8176b523f237668284987c3",
        b"/_/binding/SkiaSharp/obj/Release/net8.0/SkiaSharp.pdb"),
    "Tmds.DBus.Protocol.dll": (
        "31ebefac6d09694780328414e9d677159590a601991beb36b0aa8f26e9bc121b",
        b"/_/src/Tmds.DBus.Protocol/obj/Release/net9.0/Tmds.DBus.Protocol.pdb"),
}


def approved_neutral_path(relative, data):
    basename = PurePosixPath(relative).name
    pin = OFFICIAL_NEUTRAL_CODEVIEW.get(basename)
    if pin and relative in (basename, "lib/net10.0/" + basename) and sha(data) == pin[0]:
        return pin[1]
    return None


def read_pe(data, require_managed, neutral_codeview=None):
    def u16(off):
        return struct.unpack_from("<H", data, off)[0]

    def u32(off):
        return struct.unpack_from("<I", data, off)[0]

    pe = u32(0x3c)
    require(data[pe:pe + 4] == b"PE\0\0", "invalid PE signature")
    sections, optional_size = u16(pe + 6), u16(pe + 20)
    optional = pe + 24
    magic = u16(optional)
    directory = {0x10b: 96, 0x20b: 112}.get(magic)
    require(directory is not None and 0 < sections <= 96 and optional + optional_size + sections * 40 <= len(data),
            "invalid PE headers")
    count = u32(optional + directory - 4)
    require(count <= 16 and directory + count * 8 <= optional_size, "invalid PE data directories")

    def rva(index):
        off = optional + directory + index * 8
        return (u32(off), u32(off + 4)) if count > index else (0, 0)

    managed_ptr, managed_size = rva(14)
    if require_managed:
        require(managed_ptr != 0 and managed_size >= 72, "unexpected nonmanaged DLL in HUD managed closure")
    debug_ptr, debug_size = rva(6)
    if not debug_ptr and not debug_size:
        return
    require(debug_ptr and debug_size and debug_size % 28 == 0 and debug_size <= 28 * 64, "invalid PE debug directory")
    offsets = []
    for i in range(sections):
        off = optional + optional_size + 40 * i
        virtual, length, raw = u32(off + 12), u32(off + 16), u32(off + 20)
        if virtual <= debug_ptr and debug_ptr + debug_size <= virtual + length:
            offsets.append(raw + debug_ptr - virtual)
    require(len(offsets) == 1 and offsets[0] + debug_size <= len(data), "PE debug directory not uniquely file-backed")
    seen = []
    for off in range(offsets[0], offsets[0] + debug_size, 28):
        kind, size, physical = u32(off + 12), u32(off + 16), u32(off + 24)
        require(size == 0 or physical > 0 and physical + size <= len(data), "invalid PE debug payload")
        seen.append(kind)
        payload = data[physical:physical + size]
        if kind == 2:
            require(neutral_codeview is not None and payload[:4] == b"RSDS"
                    and payload[24:] == neutral_codeview + b"\0", "PE CodeView/PDB record present")
        elif kind == 19:
            require(neutral_codeview is not None and len(payload) == 39 and payload.startswith(b"SHA256\0"),
                    "unapproved PE checksum record")
        else:
            require(kind != 17, "PE embedded portable PDB present")
            require(kind == 16 and size == 0, "unapproved PE debug record")
    if neutral_codeview is not None:
        require(seen == [2, 19, 16], "official donor PE record shape changed")


def read_elf(data):
    bits, endian = data[4:6]
    require(bits in (1, 2) and endian in (1, 2), "invalid ELF encoding")
    order = "<" if endian == 1 else ">"
    if bits == 2:
        offset = struct.unpack_from(order + "Q", data, 40)[0]
        size, count, names = struct.unpack_from(order + "HHH", data, 58)
        extent, width = 24, "QQ"
    else:
        offset = struct.unpack_from(order + "I", data, 32)[0]
        size, count, names = struct.unpack_from(order + "HHH", data, 46)
        extent, width = 16, "II"
    if offset == count == names == 0:
        return
    require(0 < count <= 4096 and names < count and size >= extent + struct.calcsize(width)
            and offset > 0 and offset + count * size <= len(data), "invalid ELF sections")
    start, length = struct.unpack_from(order + width, data, offset + names * size + extent)
    require(start + length <= len(data), "invalid ELF string table")
    table = data[start:start + length]
    for i in range(count):
        name_off = struct.unpack_from(order + "I", data, offset + i * size)[0]
        end = table.find(b"\0", name_off)
        require(end >= name_off, "invalid ELF section name")
        name = table[name_off:end]
        require(not name.startswith((b".debug_", b".zdebug_", b".gnu_debug")), "native debug section/path link present")


class Scanner:
    def __init__(self, deny):
        self.deny = [needle.encode(encoding).lower() for needle in deny for encoding in ("utf-8", "utf-16-le", "utf-16-be")]
        self.rows = {}
        self.total = 0

    def scan(self, name, data, depth=0):
        require(len(self.rows) < MAX_MEMBERS and name not in self.rows and len(data) <= MAX_BYTES, "duplicate or oversized closure")
        self.total += len(data)
        require(self.total <= MAX_CLOSURE and depth <= 2, "closure budget exceeded")
        relative_name = name.rsplit("!", 1)[-1]
        extension = PurePosixPath(relative_name).suffix.lower()
        lower = data.lower()
        try:
            require(not any(needle in lower for needle in self.deny), "private build/home/cache path")
            require(extension not in (".pdb", ".mdb", ".dbg", ".dwarf"), "standalone debug artifact is forbidden")
            if data.startswith(b"MZ"):
                read_pe(data, extension == ".dll", approved_neutral_path(relative_name, data))
            elif data.startswith(b"\x7fELF"):
                read_elf(data)
            else:
                require(extension not in (".dll", ".so"), "malformed managed/native member")
            if extension in (".zip", ".nupkg"):
                with zipfile.ZipFile(io.BytesIO(data)) as archive:
                    for item in archive.infolist():
                        if item.is_dir():
                            canonical(item.filename.rstrip("/"))
                            continue
                        child = canonical(item.filename)
                        mode = item.external_attr >> 16
                        require(not stat.S_ISLNK(mode) and not (item.flag_bits & 1) and item.file_size <= MAX_BYTES
                                and self.total + item.file_size <= MAX_CLOSURE, "unsupported archive member")
                        with archive.open(item) as stream:
                            body = stream.read(item.file_size + 1)
                        require(len(body) == item.file_size, "archive member length changed")
                        self.scan(name + "!" + child, body, depth + 1)
        except (ValueError, OSError, zipfile.BadZipFile, struct.error) as error:
            # Do not repeat any private offending prefix or host path.
            raise ValueError(f"{name}: {error}") from error
        self.rows[name] = {"sha256": sha(data), "bytes": len(data)}

    def manifest(self, pins):
        require(REQUIRED <= {PurePosixPath(name.rsplit("!", 1)[-1]).name for name in self.rows},
                "required managed/native HUD closure is incomplete")
        return {"schema": 1, "provenance": pins, "members": dict(sorted(self.rows.items()))}


def scan_path(path, scanner):
    require(not path.is_symlink(), "candidate root cannot be a link")
    if path.is_file():
        scanner.scan(canonical(path.name), read_local(path))
        return
    require(path.is_dir(), "candidate is not a directory or package")
    for root, dirs, files in os.walk(path, followlinks=False):
        root = Path(root)
        require(not any((root / leaf).is_symlink() for leaf in dirs), "candidate contains linked directory")
        for leaf in sorted(files):
            file = root / leaf
            scanner.scan(canonical(file.relative_to(path).as_posix()), read_local(file))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("candidate", type=Path)
    parser.add_argument("--provenance", type=Path, required=True)
    parser.add_argument("--deny-prefixes", type=Path, required=True,
                        help="private JSON array of actual source/build/cache roots; never included in output")
    parser.add_argument("--expected", type=Path, help="compare the complete reviewed manifest, not just file names")
    args = parser.parse_args()
    try:
        pins = checked_json(args.provenance)
        provenance(pins)
        extra = checked_json(args.deny_prefixes)
        require(isinstance(extra, list) and len(extra) >= 3
                and all(isinstance(p, str) and (p.startswith("/") or p[1:3] == ":\\") and len(p) >= 6 for p in extra),
                "actual source, SDK and cache/build paths must be provided for privacy scan")
        candidate = Scanner((*BASE_DENY, *extra))
        scan_path(args.candidate, candidate)
        result = candidate.manifest(pins)
        if args.expected is not None:
            require(result == checked_json(args.expected), "exact member or provenance manifest mismatch")
        print(json.dumps(result, indent=2, sort_keys=True))
    except (OSError, ValueError, KeyError, TypeError, IndexError, zipfile.BadZipFile, struct.error) as error:
        if isinstance(error, OSError):
            error = "candidate or review file could not be read safely"
        print(f"HUD privacy scan refused: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
