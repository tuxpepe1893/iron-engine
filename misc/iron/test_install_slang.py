#!/usr/bin/env python3
"""Exercise the Slang runtime installer with a small local release archive."""

import io
import sys
import tarfile
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "misc/scripts"))
import install_slang  # noqa: E402


class SlangInstallerTests(unittest.TestCase):
    def test_install_without_symlink_privileges(self):
        with tempfile.TemporaryDirectory() as temp:
            archive = Path(temp) / "slang.tar.gz"
            compiler = "libslang-compiler.so.0." + install_slang.SLANG_VERSION
            with tarfile.open(archive, "w:gz") as package:
                for alias in ("libslang-compiler.so", "libslang.so"):
                    link = tarfile.TarInfo("lib/" + alias)
                    link.type = tarfile.SYMTYPE
                    link.linkname = compiler
                    package.addfile(link)
                library = tarfile.TarInfo("lib/" + compiler)
                library.size = 4
                package.addfile(library, io.BytesIO(b"test"))

            digest = install_slang.sha256_of(archive)
            with (
                mock.patch.object(install_slang, "INSTALL_ROOT", temp),
                mock.patch.dict(install_slang.ARCHIVES, {"linux-x86_64": (archive.name, digest)}),
                mock.patch.object(install_slang.os, "symlink", side_effect=PermissionError),
            ):
                destination = Path(install_slang.install("linux-x86_64", str(archive)))
                for name in ("libslang-compiler.so", "libslang.so", compiler):
                    self.assertEqual((destination / name).read_bytes(), b"test")
                archive.write_bytes(b"invalid")
                with self.assertRaisesRegex(SystemExit, "SHA-256 mismatch"):
                    install_slang.install("linux-x86_64", str(archive))
                self.assertEqual((destination / "libslang.so").read_bytes(), b"test")


if __name__ == "__main__":
    unittest.main()
