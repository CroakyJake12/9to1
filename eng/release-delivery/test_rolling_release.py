#!/usr/bin/env python3
"""Trust/provenance tests for rolling_release.py: fail-closed verification and
generator-side validation mirroring RollingReleaseManifestCodec rules."""

import unittest
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).parent))
import rolling_release as rr


def make_keypair():
    from cryptography.hazmat.primitives.asymmetric import rsa
    from cryptography.hazmat.primitives import serialization

    key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
    private_pem = key.private_bytes(
        serialization.Encoding.PEM,
        serialization.PrivateFormat.PKCS8,
        serialization.NoEncryption(),
    )
    public_pem = key.public_key().public_bytes(
        serialization.Encoding.PEM,
        serialization.PublicFormat.SubjectPublicKeyInfo,
    )
    return private_pem, public_pem


class RollingReleaseTrustTests(unittest.TestCase):
    def test_valid_signature_verifies_and_tamper_fails(self) -> None:
        private_pem, public_pem = make_keypair()
        payload = b"schemaVersion=1\nversion=1.2.0"
        signature = rr.sign_payload(payload, private_pem)
        self.assertTrue(rr.verify_payload(payload, signature, public_pem))
        self.assertFalse(rr.verify_payload(payload + b"x", signature, public_pem))

    def test_malformed_base64_signature_fails_closed_without_raising(self) -> None:
        _, public_pem = make_keypair()
        self.assertFalse(rr.verify_payload(b"payload", "!!!not-base64!!!", public_pem))
        self.assertFalse(rr.verify_payload(b"payload", "", public_pem))

    def test_malformed_public_key_fails_closed_without_raising(self) -> None:
        private_pem, _ = make_keypair()
        signature = rr.sign_payload(b"payload", private_pem)
        self.assertFalse(rr.verify_payload(b"payload", signature, b"not a pem"))
        # A private-key PEM is not a pinned public key.
        self.assertFalse(rr.verify_payload(b"payload", signature, private_pem))

    def test_provenance_validation_mirrors_codec(self) -> None:
        rr.validate_provenance("1.2.0", "d611e00a2ab77633f76c9c1aa2b4f21fb26191e9")
        rr.validate_provenance("1.2", "release-2026.12")
        for version, revision in [
            ("", "abc1234"),
            ("v1.2.0", "abc1234"),
            ("1.2.0 ../../etc", "abc1234"),
            ("1.2.0", ""),
            ("1.2.0", "../escape"),
            ("1.2.0", "has space"),
        ]:
            with self.assertRaises(SystemExit, msg=f"{version!r}/{revision!r}"):
                rr.validate_provenance(version, revision)


if __name__ == "__main__":
    unittest.main()
