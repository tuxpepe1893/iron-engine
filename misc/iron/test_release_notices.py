#!/usr/bin/env python3
"""Regression checks for upstream credits embedded in binaries and packages."""

import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))

import package_macos  # noqa: E402

from core import core_builders  # noqa: E402


class ReleaseNoticesTests(unittest.TestCase):
    def test_generated_license_header_preserves_upstream_credits_and_license_bodies(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            license_header = directory / "license.gen.h"
            core_builders.make_license_header([license_header], [ROOT / "LICENSE.txt", ROOT / "COPYRIGHT.txt"], {})
            licenses = license_header.read_text()
            for credit in ("Iron Engine", "Godot", "Redot", "Box2D", "Box3D", "Terrain3D"):
                self.assertIn(credit, licenses)
            for license_name in ("Apache-2.0", "Expat", "MPL-2.0", "OFL-1.1", "CC-BY-4.0"):
                self.assertIn(f'"{license_name}"', licenses)
            self.assertIn("Mozilla Public License Version 2.0", licenses)
            self.assertGreater(int(re.search(r"COPYRIGHT_INFO_COUNT = (\d+)", licenses)[1]), 90)
            self.assertGreater(int(re.search(r"LICENSE_COUNT = (\d+)", licenses)[1]), 15)
            # Compile the generated data, catching escaping errors in full legal texts.
            compiler = shutil.which("c++")
            if compiler:
                source = directory / "notices.cpp"
                source.write_text('#include "license.gen.h"\n')
                subprocess.run([compiler, "-std=c++17", "-fsyntax-only", str(source)], check=True)

    def test_package_retains_nested_component_notices_byte_for_byte(self):
        with tempfile.TemporaryDirectory() as temporary:
            resources = Path(temporary)
            package_macos.copy_release_notices(resources)
            for name in (
                "LICENSE.txt",
                "COPYRIGHT.txt",
                "AUTHORS.md",
                "REDOT_AUTHORS.md",
                "THIRD_PARTY_NOTICES.md",
            ):
                self.assertEqual((ROOT / name).read_bytes(), (resources / name).read_bytes())
            for relative in (
                "LICENSE.godot-redot.txt",
                "iron/box2d/LICENSE",
                "iron/box3d/LICENSE",
                "iron/godot-cpp/LICENSE.md",
                "fonts/LICENSE.DavidMono.txt",
                "fonts/LICENSE.Inter.txt",
                "freetype/LICENSE.TXT",
                "libjpeg-turbo/README.ijg",
                "pcre2/LICENCE.md",
                "linuxbsd_headers/COPYING.LGPL-2.1",
                "linuxbsd_headers/dbus/dbus.h",
            ):
                with self.subTest(component=relative):
                    self.assertEqual(
                        (ROOT / "thirdparty" / relative).read_bytes(),
                        (resources / "licenses" / relative).read_bytes(),
                    )


if __name__ == "__main__":
    unittest.main()
