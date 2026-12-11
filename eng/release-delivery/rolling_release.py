#!/usr/bin/env python3
"""Reproducible architecture-specific rolling-release generator for 9to1.

Builds a deterministic zip for one (channel, platform), injects the
9to1-update-package.json descriptor, computes the pinned SHA-256/size, signs
the canonical manifest payload with RSA PKCS#1 v1.5 + SHA-256 (byte-identical
to Haven.Infrastructure RollingReleaseManifestCodec), and writes
rolling-manifest-{channel}-{platform}.json ready to upload as release assets
to a PRIVATE rolling release. Never publish these assets to a public repo:
see docs/development/rolling-updates.md.

Usage:
  rolling_release.py package --app-dir DIR --out-dir DIR \
      --version 1.2.0 --build 20261211.1 --revision <git-sha> \
      --channel rolling-preview --platform linux-arm64 \
      --key signing-private.pem [--published-at ISO8601] [--notes TEXT]

  rolling_release.py verify --manifest MANIFEST.json --zip ZIP \
      --public-key signing-public.pem [--platform linux-arm64]

`--build` is the release-generator build label (date.counter); the numeric
build written to the manifest is its last component, matching
RollingUpdateProbe's informational-version parsing.
"""
from __future__ import annotations

import argparse
import base64
import datetime as _dt
import hashlib
import json
import os
import stat
import sys
import zipfile

DESCRIPTOR_NAME = "9to1-update-package.json"
SUPPORTED_PLATFORMS = ("linux-arm64", "linux-x64", "win-arm64", "win-x64")
CHANNELS = ("stable", "preview", "development", "rolling-preview")
MAIN_EXECUTABLES = {
    "linux-arm64": "Haven",
    "linux-x64": "Haven",
    "win-arm64": "Haven.exe",
    "win-x64": "Haven.exe",
}
FIXED_ZIP_TIME = (1980, 1, 1, 0, 0, 0)


def format_dotnet_o(moment: _dt.datetime) -> str:
    """Format like .NET DateTimeOffset "O": 7 fractional digits + offset."""
    moment = moment.astimezone(_dt.timezone.utc)
    base = moment.strftime("%Y-%m-%dT%H:%M:%S")
    frac7 = f"{moment.microsecond:06d}0"
    return f"{base}.{frac7}+00:00"


def canonical_payload(manifest: dict) -> bytes:
    asset = manifest["asset"]
    lines = [
        f"schemaVersion={manifest['schemaVersion']}",
        f"version={manifest['version']}",
        f"build={manifest['build']}",
        f"revision={manifest['revision']}",
        f"channel={manifest['channel']}",
        f"platform={manifest['platform']}",
        f"publishedAt={manifest['publishedAt']}",
        f"assetName={asset['name']}",
        f"assetSha256={asset['sha256']}",
        f"assetSizeBytes={asset['sizeBytes']}",
    ]
    return "\n".join(lines).encode("utf-8")


def sign_payload(payload: bytes, private_key_pem: bytes) -> str:
    from cryptography.hazmat.primitives import hashes, serialization
    from cryptography.hazmat.primitives.asymmetric import padding

    key = serialization.load_pem_private_key(private_key_pem, password=None)
    signature = key.sign(payload, padding.PKCS1v15(), hashes.SHA256())
    return base64.b64encode(signature).decode("ascii")


def verify_payload(payload: bytes, signature_b64: str, public_key_pem: bytes) -> bool:
    from cryptography.hazmat.primitives import hashes, serialization
    from cryptography.hazmat.primitives.asymmetric import padding
    from cryptography.exceptions import InvalidSignature

    try:
        key = serialization.load_pem_public_key(public_key_pem)
        signature = base64.b64decode(signature_b64, validate=True)
    except Exception:
        return False
    try:
        key.verify(signature, payload, padding.PKCS1v15(), hashes.SHA256())
        return True
    except InvalidSignature:
        return False


# Mirrors RollingReleaseManifestCodec intrinsic rules so the generator refuses
# to sign a manifest the product codec would reject (provenance parity).
import re

_VERSION_RE = re.compile(r"^\d+\.\d+(\.\d+){0,2}(-[0-9A-Za-z.\-]+)?$")
_REVISION_RE = re.compile(r"^[0-9A-Za-z][0-9A-Za-z.\-]{0,127}$")


def validate_provenance(version: str, revision: str) -> None:
    if not _VERSION_RE.match(version or ""):
        raise SystemExit(f"--version '{version}' is not a supported semver-ish version")
    if not _REVISION_RE.match(revision or ""):
        raise SystemExit(f"--revision '{revision}' is not a supported revision identifier")


def parse_build_label(label: str) -> int:
    tail = label.rsplit(".", 1)[-1]
    if not tail.isdigit() or int(tail) < 1:
        raise SystemExit(f"--build '{label}' must end in a positive integer (build number)")
    return int(tail)


def collect_app_files(app_dir: str) -> list[tuple[str, str]]:
    """Return sorted (relative_posix_path, absolute_path); refuse symlinks/special files."""
    files: list[tuple[str, str]] = []
    for root, dirs, names in os.walk(app_dir, followlinks=False):
        dirs.sort()
        for name in sorted(names):
            absolute = os.path.join(root, name)
            if os.path.islink(absolute):
                raise SystemExit(f"refusing symlink in app dir: {absolute}")
            mode = os.lstat(absolute).st_mode
            if not stat.S_ISREG(mode):
                raise SystemExit(f"refusing non-regular file in app dir: {absolute}")
            relative = os.path.relpath(absolute, app_dir).replace(os.sep, "/")
            if relative == DESCRIPTOR_NAME:
                raise SystemExit(f"app dir must not contain a pre-made {DESCRIPTOR_NAME}; the generator owns it")
            files.append((relative, absolute))
    files.sort(key=lambda item: item[0])
    return files


def build_reproducible_zip(files, descriptor: dict, out_zip: str, main_executable: str) -> None:
    with zipfile.ZipFile(out_zip, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        archive.comment = b""

        def add_bytes(name: str, data: bytes, executable: bool) -> None:
            info = zipfile.ZipInfo(name, date_time=FIXED_ZIP_TIME)
            info.create_system = 3  # Unix
            info.compress_type = zipfile.ZIP_DEFLATED
            mode = 0o100755 if executable else 0o100644
            info.external_attr = mode << 16
            info.extra = b""
            archive.writestr(info, data)

        descriptor_bytes = (json.dumps(descriptor, indent=2, sort_keys=True) + "\n").encode("utf-8")
        add_bytes(DESCRIPTOR_NAME, descriptor_bytes, executable=False)
        for relative, absolute in files:
            with open(absolute, "rb") as handle:
                data = handle.read()
            executable = relative == main_executable or bool(os.lstat(absolute).st_mode & 0o111)
            add_bytes(relative, data, executable=executable)


def sha256_hex(path: str) -> str:
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def cmd_package(args: argparse.Namespace) -> int:
    if args.platform not in SUPPORTED_PLATFORMS:
        raise SystemExit(f"--platform must be one of {SUPPORTED_PLATFORMS}")
    if args.channel not in CHANNELS:
        raise SystemExit(f"--channel must be one of {CHANNELS}")
    validate_provenance(args.version, args.revision)
    build = parse_build_label(args.build)
    app_dir = os.path.abspath(args.app_dir)
    if not os.path.isdir(app_dir):
        raise SystemExit(f"--app-dir '{app_dir}' is not a directory")
    main_executable = args.main_executable or MAIN_EXECUTABLES[args.platform]
    files = collect_app_files(app_dir)
    if main_executable not in {relative for relative, _ in files}:
        raise SystemExit(f"app dir does not contain the main executable '{main_executable}'")

    os.makedirs(args.out_dir, exist_ok=True)
    asset_name = f"9to1-{args.version}-{args.platform}.zip"
    zip_path = os.path.join(args.out_dir, asset_name)
    descriptor = {
        "platform": args.platform,
        "version": args.version,
        "build": build,
        "revision": args.revision,
        "channel": args.channel,
        "mainExecutable": main_executable,
    }
    build_reproducible_zip(files, descriptor, zip_path, main_executable)

    published = args.published_at or format_dotnet_o(_dt.datetime.now(_dt.timezone.utc))
    manifest: dict = {
        "schemaVersion": 1,
        "version": args.version,
        "build": build,
        "revision": args.revision,
        "channel": args.channel,
        "platform": args.platform,
        "publishedAt": published,
        "releaseNotes": args.notes or "",
        "asset": {
            "name": asset_name,
            "sha256": sha256_hex(zip_path),
            "sizeBytes": os.path.getsize(zip_path),
        },
        "signature": "",
        "keyId": args.key_id,
    }
    manifest["signature"] = sign_payload(
        canonical_payload(manifest), open(args.key, "rb").read()
    )

    manifest_name = f"rolling-manifest-{args.channel}-{args.platform}.json"
    manifest_path = os.path.join(args.out_dir, manifest_name)
    with open(manifest_path, "w", encoding="utf-8") as handle:
        json.dump(manifest, handle, indent=2)
        handle.write("\n")
    print(f"zip: {zip_path} ({manifest['asset']['sizeBytes']} bytes, sha256 {manifest['asset']['sha256']})")
    print(f"manifest: {manifest_path}")
    print(f"asset-name: {asset_name}")
    print(f"manifest-name: {manifest_name}")
    print(f"tag: rolling-{args.channel}")
    return 0


def cmd_verify(args: argparse.Namespace) -> int:
    manifest = json.load(open(args.manifest, encoding="utf-8"))
    payload = canonical_payload(manifest)
    public_key = open(args.public_key, "rb").read()
    if not verify_payload(payload, manifest["signature"], public_key):
        print("VERIFY FAILED: signature does not match the pinned public key", file=sys.stderr)
        return 2
    if args.platform and manifest["platform"] != args.platform:
        print(f"VERIFY FAILED: platform '{manifest['platform']}' != expected '{args.platform}'", file=sys.stderr)
        return 2
    if sha256_hex(args.zip) != manifest["asset"]["sha256"]:
        print("VERIFY FAILED: zip SHA-256 does not match the signed manifest", file=sys.stderr)
        return 2
    if os.path.getsize(args.zip) != manifest["asset"]["sizeBytes"]:
        print("VERIFY FAILED: zip size does not match the signed manifest", file=sys.stderr)
        return 2
    print("VERIFY OK: signature, platform, SHA-256 and size all match the signed manifest")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)

    package = sub.add_parser("package", help="build a reproducible rolling zip + signed manifest")
    package.add_argument("--app-dir", required=True)
    package.add_argument("--out-dir", required=True)
    package.add_argument("--version", required=True)
    package.add_argument("--build", required=True, help="build label, e.g. 20261211.3 (last component is the build number)")
    package.add_argument("--revision", required=True)
    package.add_argument("--channel", required=True, choices=CHANNELS)
    package.add_argument("--platform", required=True, choices=SUPPORTED_PLATFORMS)
    package.add_argument("--key", required=True, help="RSA private key PEM used only at release time; never shipped")
    package.add_argument("--key-id", default=None)
    package.add_argument("--main-executable", default=None)
    package.add_argument("--published-at", default=None, help=".NET round-trip format; defaults to now (UTC)")
    package.add_argument("--notes", default="")
    package.set_defaults(func=cmd_package)

    verify = sub.add_parser("verify", help="verify a signed manifest against a zip and pinned public key")
    verify.add_argument("--manifest", required=True)
    verify.add_argument("--zip", required=True)
    verify.add_argument("--public-key", required=True)
    verify.add_argument("--platform", default=None)
    verify.set_defaults(func=cmd_verify)

    args = parser.parse_args()
    return args.func(args)


if __name__ == "__main__":
    raise SystemExit(main())
