import hashlib
import struct
import tempfile
import unittest
from pathlib import Path

from export_smoke_macos import verify_duplicate_payloads


class ExportContentTests(unittest.TestCase):
    def make_pack(self, directory, shared):
        path = directory / "game.pck"
        payload = bytes(range(256)) * 512
        file_base = 112
        data = payload if shared else payload * 2
        directory_offset = file_base + len(data)
        with path.open("wb") as pack:
            pack.write(struct.pack("<6I2Q", 0x43504447, 4, 4, 8, 0, 2, file_base, directory_offset))
            pack.write(bytes(file_base - pack.tell()))
            pack.write(data)
            pack.write(struct.pack("<I", 2))
            for index, name in enumerate(("duplicate-a.bin", "duplicate-b.bin")):
                encoded = name.encode()
                encoded += bytes(-len(encoded) % 4)
                pack.write(struct.pack("<I", len(encoded)))
                pack.write(encoded)
                pack.write(
                    struct.pack(
                        "<QQ16sI", 0 if shared else index * len(payload), len(payload), hashlib.md5(payload).digest(), 0
                    )
                )
        return path

    def test_pack_aliases_require_exact_payload_and_requested_sharing(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            for shared in (False, True):
                pack = self.make_pack(root, shared)
                self.assertEqual(verify_duplicate_payloads(root, shared)["shared_payload"], shared)
                with self.assertRaises(RuntimeError):
                    verify_duplicate_payloads(root, not shared)
                with pack.open("r+b") as stream:
                    stream.seek(112 + 1000)
                    stream.write(b"x")
                with self.assertRaises(RuntimeError):
                    verify_duplicate_payloads(root, shared)


if __name__ == "__main__":
    unittest.main()
