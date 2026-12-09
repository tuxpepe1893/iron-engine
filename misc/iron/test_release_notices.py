#!/usr/bin/env python3
"""Regression checks for upstream credits embedded in binaries and packages."""

import json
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
import release_notices  # noqa: E402

sys.path.insert(0, str(ROOT / "modules/mono/build_scripts"))
import managed_licenses  # noqa: E402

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

    def test_shared_notice_list_has_root_thirdparty_inventory_and_managed_licenses(self):
        with tempfile.TemporaryDirectory() as temporary:
            managed = Path(temporary) / "managed"
            (managed / "Foo-1.0").mkdir(parents=True)
            (managed / "Foo-1.0/LICENSE.txt").write_text("foo")
            destinations = {d for _, d in release_notices.notice_files(ROOT, managed)}
            for expected in (
                "LICENSE.txt",
                "THIRD_PARTY_NOTICES.md",
                "licenses/LICENSE.godot-redot.txt",
                "licenses/iron/box2d/LICENSE",
                "licenses/libjpeg-turbo/README.ijg",
                "licenses/dependencies.json",
                "licenses/thirdparty-README.md",
                "licenses/dotnet/Foo-1.0/LICENSE.txt",
            ):
                self.assertIn(expected, destinations)
            with self.assertRaises(FileNotFoundError):
                release_notices.notice_files(ROOT, managed / "missing", require_managed=True)
            out = Path(temporary) / "out"
            release_notices.copy_release_notices(out, ROOT, managed)
            self.assertEqual(b"foo", (out / "licenses/dotnet/Foo-1.0/LICENSE.txt").read_bytes())
            self.assertEqual((ROOT / "COPYRIGHT.txt").read_bytes(), (out / "COPYRIGHT.txt").read_bytes())

    def test_every_packaging_step_copies_the_notices(self):
        for path in (
            "platform/macos/platform_macos_builders.py",
            "platform_methods.py",  # iOS template
            "platform/web/emscripten_helpers.py",
            "misc/iron/package_macos.py",
        ):
            with self.subTest(path=path):
                self.assertRegex((ROOT / path).read_text(encoding="utf-8"), r"release_notices|copy_release_notices")
        gradle = (ROOT / "platform/android/java/lib/build.gradle").read_text(encoding="utf-8")
        for pattern in ("'**/LICENSE*'", "'**/NOTICE*'", "'**/COPYING*'", "dependencies.json", "thirdparty/README.md"):
            self.assertIn(pattern, gradle)
        iss = (ROOT / "misc/dist/windows/iron.iss").read_text(encoding="utf-8")
        self.assertIn("GodotSharp\\Tools\\licenses", iss)

    def _fake_package(self, cache, package_id, version, files, nuspec_license="<license type=\"expression\">MIT</license>"):
        directory = cache / package_id.lower() / version
        (directory / "lib/net11.0").mkdir(parents=True)
        (directory / "lib/net11.0" / f"{package_id}.dll").write_bytes(b"")
        (directory / f"{package_id.lower()}.nuspec").write_text(
            f'<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"><metadata><id>{package_id}</id>'
            f"<version>{version}</version><authors>A</authors>{nuspec_license}"
            f"<copyright>Copyright A</copyright></metadata></package>"
        )
        for name in files:
            (directory / name).write_text(name)
        return directory

    def _fake_assets(self, cache, packages):
        assets = {
            "packageFolders": {str(cache): {}},
            "targets": {"net11.0": {f"{i}/{v}": {"type": "package", "runtime": {f"lib/net11.0/{i}.dll": {}}} for i, v in packages}},
            "libraries": {f"{i}/{v}": {"path": f"{i.lower()}/{v}"} for i, v in packages},
        }
        path = cache / "project.assets.json"
        path.write_text(json.dumps(assets))
        return path

    def test_managed_license_staging_fails_loudly_for_unaccounted_packages_and_assemblies(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            cache = root / "cache"
            sharp = root / "GodotSharp"
            (sharp / "Tools").mkdir(parents=True)
            self._fake_package(cache, "Withtext", "1.0", ["LICENSE.md", "NOTICE"])
            self._fake_package(cache, "Notext", "1.0", [])
            assets = self._fake_assets(cache, [("Withtext", "1.0")])
            (sharp / "Tools/Withtext.dll").write_bytes(b"")
            index = managed_licenses.stage_managed_licenses([assets], str(sharp))
            self.assertEqual(["Withtext"], [e["package"] for e in index])
            self.assertEqual("LICENSE.md", index[0]["files"][0])
            self.assertTrue((sharp / "Tools/licenses/Withtext-1.0/NOTICE").is_file())
            # A package without a licence text that is not in the allow-list.
            assets = self._fake_assets(cache, [("Withtext", "1.0"), ("Notext", "1.0")])
            (sharp / "Tools/Notext.dll").write_bytes(b"")
            with self.assertRaisesRegex(managed_licenses.LicenseError, "Notext 1.0 carries no licence text"):
                managed_licenses.stage_managed_licenses([assets], str(sharp))
            # A DLL no package accounts for.
            assets = self._fake_assets(cache, [("Withtext", "1.0")])
            (sharp / "Tools/Notext.dll").unlink()
            (sharp / "Tools/Stray.Library.dll").write_bytes(b"")
            with self.assertRaisesRegex(managed_licenses.LicenseError, "Stray.Library.dll"):
                managed_licenses.stage_managed_licenses([assets], str(sharp))

    def test_expression_only_packages_get_the_canonical_text(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            cache = root / "cache"
            sharp = root / "GodotSharp"
            (sharp / "Tools").mkdir(parents=True)
            self._fake_package(cache, "NuGet.Frameworks", "1.0", [], '<license type="expression">Apache-2.0</license>')
            assets = self._fake_assets(cache, [("NuGet.Frameworks", "1.0")])
            (sharp / "Tools/NuGet.Frameworks.dll").write_bytes(b"")
            managed_licenses.stage_managed_licenses([assets], str(sharp))
            text = (sharp / "Tools/licenses/NuGet.Frameworks-1.0/LICENSE.txt").read_text()
            self.assertIn("Copyright A", text)
            self.assertIn("Apache License", text)

    def test_built_assemblies_have_licenses_and_copyright_stanzas(self):
        index_path = ROOT / "bin/GodotSharp/Tools/licenses/index.json"
        if not index_path.is_file():
            self.skipTest("bin/GodotSharp/Tools/licenses is missing: build the C# assemblies")
        copyright_text = (ROOT / "COPYRIGHT.txt").read_text(encoding="utf-8")
        for entry in json.loads(index_path.read_text()):
            with self.subTest(package=entry["package"]):
                self.assertTrue(entry["files"])
                for assembly in entry["assemblies"]:
                    self.assertRegex(copyright_text, re.compile(rf"^( |Files: )bin/GodotSharp/[^\n]*{re.escape(assembly)}$", re.M))
                for name in entry["files"]:
                    self.assertTrue((index_path.parent / f"{entry['package']}-{entry['version']}" / name).is_file())
        # Every packaged managed assembly is accounted for (raises LicenseError otherwise).
        managed_licenses.stage_managed_licenses(
            managed_licenses.default_assets_files(str(ROOT / "modules/mono")),
            str(ROOT / "bin/GodotSharp"),
            tempfile.mkdtemp(),
        )


if __name__ == "__main__":
    unittest.main()
