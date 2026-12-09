#!/usr/bin/env python3
"""Stage only the reviewed Linux Games CUI HUD closure. Does not touch any project."""
import argparse
from contextlib import contextmanager
import hashlib
import io
import json
import os
from pathlib import Path
import re
import secrets
import stat
import sys
import zipfile

PIN = Path(__file__).with_name("games-cui-hud-stage-pin.json")
MANIFEST = "9to1-game-hud-runtime.sha256"
NATIVE = {
    "runtimes/linux-x64/native/libSkiaSharp.so",
    "runtimes/linux-x64/native/libHarfBuzzSharp.so",
}
REQUIRED = NATIVE | {
    "CakeOS.Cui.Runtime.dll", "CakeOS.Cui.Core.dll", "CakeOS.Cui.Language.dll",
    "CakeOS.Cui.Themes.dll", "Avalonia.Base.dll", "Avalonia.Controls.dll",
    "Avalonia.Skia.dll", "Avalonia.Headless.dll", "SkiaSharp.dll", "HarfBuzzSharp.dll",
}
DLL = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,77}\.dll\Z")
SHA = re.compile(r"[0-9a-f]{64}\Z")
READ = os.O_RDONLY | os.O_CLOEXEC | os.O_NONBLOCK | os.O_NOFOLLOW
DIR = os.O_RDONLY | os.O_CLOEXEC | os.O_DIRECTORY | os.O_NOFOLLOW
MAX_MEMBER = 128 * 1024 * 1024
MAX_CLOSURE = 256 * 1024 * 1024


def sha(data):
    return hashlib.sha256(data).hexdigest()


def reject(unless, message):
    if not unless:
        raise ValueError(message)


@contextmanager
def directory(path):
    """Walk an absolute path through non-symlink handles, not resolve()/reopen."""
    path = Path(path)
    reject(path.is_absolute() and ".." not in path.parts, "Expected an absolute non-escaping directory.")
    current = os.open("/", DIR)
    try:
        for part in path.parts[1:]:
            child = os.open(part, DIR, dir_fd=current)
            os.close(current)
            current = child
        yield current
    finally:
        os.close(current)


def checked_fd(fd, limit):
    try:
        s = os.fstat(fd)
        reject(stat.S_ISREG(s.st_mode) and 0 < s.st_size <= limit, "Expected a bounded regular input file.")
        with os.fdopen(os.dup(fd), "rb") as stream:
            data = stream.read(s.st_size)
            reject(len(data) == s.st_size and not stream.read(1), "An input changed during staging.")
            return data
    finally:
        os.close(fd)


def read_file(path, limit):
    path = Path(path)
    with directory(path.parent) as root:
        return checked_fd(os.open(path.name, READ, dir_fd=root), limit)


def read_member(root, relative, limit):
    parts = relative.split("/")
    handle = os.dup(root)
    try:
        for component in parts[:-1]:
            child = os.open(component, DIR, dir_fd=handle)
            os.close(handle)
            handle = child
        return checked_fd(os.open(parts[-1], READ, dir_fd=handle), limit)
    finally:
        os.close(handle)


def closure_entries(data, pin):
    reject(sha(data) == pin["input_closure_sha256"], "Input closure manifest is missing or does not match the reviewed pin.")
    rows = {}
    for row in data.decode("utf-8", errors="strict").splitlines():
        digest, sep, path = row.partition(" ")
        reject(sep and SHA.fullmatch(digest) and (path in NATIVE or DLL.fullmatch(path)) and path not in rows,
               "Unexpected closure member, digest or duplicate.")
        rows[path] = digest
    reject(len(rows) == pin["input_member_count"] and REQUIRED <= rows.keys(), "Incomplete Linux x64 input closure.")
    for name, digest in pin["godot_sdk_owned_members"].items():
        reject(rows.get(name) == digest, "Godot SDK assembly does not match its separate engine ownership.")
    return rows


def add_zip(z, name, data):
    item = zipfile.ZipInfo(name, (1980, 1, 1, 0, 0, 0))
    item.compress_type = zipfile.ZIP_DEFLATED
    item.external_attr = 0o100644 << 16
    z.writestr(item, data)


def nupkg(pin, payload, notices):
    nuspec = f"""<?xml version="1.0" encoding="utf-8"?>
<package><metadata><id>{pin['package_id']}</id><version>{pin['package_version']}</version>
<authors>9to1</authors><description>Internal pinned Linux x64 Games CUI HUD runtime. Does not install companion source or edit a project.</description>
<requireLicenseAcceptance>false</requireLicenseAcceptance></metadata></package>
""".encode()
    rels = f"""<?xml version="1.0" encoding="utf-8"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Type="http://schemas.microsoft.com/packaging/2010/07/manifest" Target="/{pin['package_id']}.nuspec" Id="manifest"/></Relationships>
""".encode()
    content_types = b"""<?xml version="1.0" encoding="utf-8"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
<Default Extension="nuspec" ContentType="application/octet-stream"/><Default Extension="dll" ContentType="application/octet-stream"/>
<Default Extension="so" ContentType="application/octet-stream"/><Default Extension="txt" ContentType="text/plain"/>
<Default Extension="md" ContentType="text/plain"/><Override PartName="/notices/9to1-LICENSE" ContentType="text/plain"/>
</Types>
"""
    target = io.BytesIO()
    with zipfile.ZipFile(target, "w", compresslevel=6) as z:
        add_zip(z, pin["package_id"] + ".nuspec", nuspec)
        add_zip(z, "_rels/.rels", rels)
        add_zip(z, "[Content_Types].xml", content_types)
        for path, data in sorted(payload.items()):
            add_zip(z, path if path in NATIVE else "lib/net10.0/" + path, data)
        for name, data in sorted(notices.items()):
            add_zip(z, "notices/" + (name + ".txt" if name.endswith(".nuspec") else name), data)
    return target.getvalue()


def stage(pin, closure, companion, engine, guard, notices, output):
    reject(sys.platform == "linux" and os.uname().machine == "x86_64", "This stage only supports Linux x64.")
    reject((pin["runtime_identifier"], pin["target_framework"], pin["godot_sdk"]) == ("linux-x64", "net10.0", "4.7.2"),
           "Unsupported stage target.")
    digests = [pin[k] for k in ("input_closure_sha256", "companion_sha256", "godot_executable_sha256", "build_guard_sha256")]
    digests += list(pin["godot_sdk_owned_members"].values()) + list(pin["notice_sha256"].values())
    reject(all(isinstance(v, str) and SHA.fullmatch(v) for v in digests), "Malformed reviewed stage SHA-256 pin.")
    reject(set(notices) == set(pin["notice_sha256"]), "All pinned notice inputs are required.")
    output = Path(output)
    reject(output.name.endswith(".zip") and output.name not in (".zip",), "Expected a fresh stage .zip output.")
    # Check output preexistence both now and atomically at publication. Never replace any file.
    with directory(output.parent) as out_dir:
        try:
            os.stat(output.name, dir_fd=out_dir, follow_symlinks=False)
        except FileNotFoundError:
            pass
        else:
            raise FileExistsError("Refusing to overwrite an existing stage artifact.")
        guard_data = read_file(guard, 65536)
        reject(sha(guard_data) == pin["build_guard_sha256"], "Build guard receipt is unreviewed or mismatched.")
        receipt = json.loads(guard_data)
        reject(receipt["result"] == "OK" and receipt["exit_code"] == 0
               and receipt["floor_mib"] >= 16384 and receipt["min_mem_available_mib"] >= receipt["floor_mib"],
               "Input build did not pass the required guard.")
        source = read_file(companion, 128 * 1024)
        reject(sha(source) == pin["companion_sha256"], "Canonical companion does not match the reviewed source.")
        reject(sha(read_file(engine, 256 * 1024 * 1024)) == pin["godot_executable_sha256"], "Godot executable does not match the reviewed engine.")
        notice_bytes = {}
        for name, digest in pin["notice_sha256"].items():
            data = read_file(notices[name], 1024 * 1024)
            reject(sha(data) == digest, "Missing or mismatched pinned notice: " + name)
            notice_bytes[name] = data
        with directory(closure) as root:
            input_manifest = read_member(root, MANIFEST, 128 * 1024)
            rows = closure_entries(input_manifest, pin)
            payload = {}
            total = 0
            for path, hash_value in sorted(rows.items()):
                raw = read_member(root, path, MAX_MEMBER)
                total += len(raw)
                reject(total <= MAX_CLOSURE and sha(raw) == hash_value, "Mismatched or over-budget input closure member: " + path)
                if path not in pin["godot_sdk_owned_members"]:
                    payload[path] = raw
        runtime_manifest = "".join(f"{sha(raw)} {path}\n" for path, raw in sorted(payload.items())).encode()
        package = nupkg(pin, payload, notice_bytes)
        provenance = {
            "schema": 1, "qualification": "internal-stage-only", "scope": pin["scope"],
            "input_pin": pin, "package_sha256": sha(package), "runtime_manifest_sha256": sha(runtime_manifest),
            "packaged_members": len(payload), "build_guard": {k: receipt[k] for k in ("result", "exit_code", "seconds", "floor_mib", "min_mem_available_mib")},
            "godot_sdk_owned_members_in_package": [],
        }
        tmp_name = ".games-cui-hud-stage-" + secrets.token_hex(8)
        fd = os.open(tmp_name, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_CLOEXEC, 0o600, dir_fd=out_dir)
        try:
            with os.fdopen(fd, "wb") as f:
                with zipfile.ZipFile(f, "w") as outer:
                    add_zip(outer, "source/GameCuiHud.cs", source)
                    add_zip(outer, "runtime/" + MANIFEST, runtime_manifest)
                    add_zip(outer, "feed/" + pin["package_id"] + "." + pin["package_version"] + ".nupkg", package)
                    add_zip(outer, "STAGE-PROVENANCE.json", (json.dumps(provenance, indent=2, sort_keys=True) + "\n").encode())
                f.flush()
                os.fsync(f.fileno())
            os.link(tmp_name, output.name, src_dir_fd=out_dir, dst_dir_fd=out_dir, follow_symlinks=False)
            os.fsync(out_dir)
        finally:
            os.unlink(tmp_name, dir_fd=out_dir)
        return provenance


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for field in ("closure", "companion", "engine", "guard", "output"):
        p.add_argument("--" + field, required=True, type=Path)
    p.add_argument("--notice", metavar="PIN_NAME=ABSOLUTE_PATH", action="append", required=True)
    a = p.parse_args()
    try:
        pin = json.loads(PIN.read_text(encoding="utf-8"))
        notices = {}
        for value in a.notice:
            key, sep, path = value.partition("=")
            reject(sep and key not in notices, "A notice input is missing or duplicated.")
            notices[key] = Path(path)
        result = stage(pin, a.closure, a.companion, a.engine, a.guard, notices, a.output)
        print(json.dumps(result, indent=2, sort_keys=True))
    except (OSError, ValueError, KeyError, TypeError) as error:
        print(f"Games CUI HUD stage refused: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
