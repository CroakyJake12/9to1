"""CPU regressions for descriptor-bound GGUF container inspection."""
import os
from pathlib import Path
import struct
import tempfile
import unittest
from unittest.mock import patch

import model_formats
from model_formats import gguf_shard, open_gguf_snapshot


def tiny_gguf():
    def string(value):
        data = value.encode()
        return struct.pack("<Q", len(data)) + data

    header = (b"GGUF" + struct.pack("<IQQ", 3, 1, 1)
              + string("general.architecture") + struct.pack("<I", 8) + string("llama")
              + string("weight") + struct.pack("<IQIQ", 1, 1, 0, 0))
    return header + b"\0" * (-len(header) % 32) + b"\0" * 4, len(header)


class GgufSnapshotTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.path = Path(temp.name) / "model.gguf"
        data, self.header_end = tiny_gguf()
        self.path.write_bytes(data)

    def test_valid_symlink_and_single_descriptor(self):
        link = self.path.with_name("link.gguf")
        link.symlink_to(self.path)
        with patch("model_formats.os.open", wraps=os.open) as opened:
            meta, names, count = gguf_shard(link)
        self.assertEqual(("llama", {"weight"}, 1), (meta["general.architecture"], names, count))
        self.assertEqual(1, opened.call_count)

    def test_replacement_fifo_is_rejected_without_blocking(self):
        real_open = os.open

        def replace(target, flags, *args, **kwargs):
            self.assertTrue(flags & os.O_NONBLOCK)
            self.assertTrue(flags & os.O_NOFOLLOW)
            self.path.unlink()
            os.mkfifo(self.path)
            return real_open(target, flags, *args, **kwargs)

        with patch("model_formats.os.open", side_effect=replace):
            with self.assertRaisesRegex(ValueError, "changed before"):
                gguf_shard(self.path)

    def test_replacement_link_is_not_followed(self):
        other = self.path.with_name("other.gguf")
        other.write_bytes(self.path.read_bytes())
        real_open = os.open

        def replace(target, flags, *args, **kwargs):
            self.assertTrue(flags & os.O_NOFOLLOW)
            self.path.unlink()
            self.path.symlink_to(other)
            return real_open(target, flags, *args, **kwargs)

        with patch("model_formats.os.open", side_effect=replace):
            with self.assertRaises(OSError):
                gguf_shard(self.path)

    def test_in_place_growth_after_parse_is_rejected(self):
        parser = model_formats.gguf_header

        def grow(stream, size):
            result = parser(stream, size)
            with self.path.open("ab") as out:
                out.write(b"growth")
            return result

        with patch("model_formats.gguf_header", side_effect=grow):
            with self.assertRaisesRegex(ValueError, "changed during"):
                gguf_shard(self.path)

    def test_path_replacement_after_parse_is_rejected(self):
        with self.assertRaisesRegex(ValueError, "changed during"):
            with open_gguf_snapshot(self.path) as (stream, identity):
                model_formats.gguf_header(stream, identity["bytes"])
                replacement = self.path.with_name("replacement.gguf")
                replacement.write_bytes(self.path.read_bytes())
                replacement.replace(self.path)

    def test_parser_never_reads_weight_bytes(self):
        parser = model_formats.gguf_header
        limit = self.header_end

        class HeaderOnly:
            def __init__(self, stream):
                self.stream = stream

            def read(self, count=-1):
                if count < 0 or self.stream.tell() + count > limit:
                    raise AssertionError("attempted to read weight bytes")
                return self.stream.read(count)

            def __getattr__(self, name):
                return getattr(self.stream, name)

        with patch("model_formats.gguf_header", side_effect=lambda stream, size: parser(HeaderOnly(stream), size)):
            self.assertEqual(1, gguf_shard(self.path)[2])


if __name__ == "__main__":
    unittest.main()
