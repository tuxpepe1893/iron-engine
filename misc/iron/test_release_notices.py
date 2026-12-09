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

    def test_every_copyright_entry_reaches_the_about_dialog(self):
        # make_license_header only keeps paragraphs that carry a Comment (the project name).
        paragraphs = (ROOT / "COPYRIGHT.txt").read_text(encoding="utf-8").split("\n\n")
        missing = [
            p.splitlines()[0]
            for p in paragraphs
            if re.search(r"^Files:", p, re.M) and not re.search(r"^Comment:", p, re.M)
        ]
        self.assertEqual([], missing)

    def test_nuget_packages_ship_the_license_file(self):
        for csproj in sorted((ROOT / "modules/mono").rglob("*.csproj")):
            text = csproj.read_text(encoding="utf-8")
            if "<GeneratePackageOnBuild>true" in text or "<PackageLicense" in text:
                with self.subTest(project=csproj.name):
                    self.assertIn("<PackageLicenseFile>LICENSE.txt</PackageLicenseFile>", text)

    def test_windows_installer_ships_nested_notices(self):
        iss = (ROOT / "misc/dist/windows/iron.iss").read_text(encoding="utf-8")
        for prefix in ("LICENSE", "LICENCE", "COPYING", "COPYRIGHT", "NOTICE", "AUTHORS", "PATENTS"):
            self.assertRegex(iss, rf"thirdparty\\{prefix}\*[^\n]*recursesubdirs")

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
