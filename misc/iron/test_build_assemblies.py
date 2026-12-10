#!/usr/bin/env python3
"""build_assemblies.py checks for the Slang libraries before it starts the long .NET builds."""

import contextlib
import io
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "modules/mono/build_scripts"))
import build_assemblies  # noqa: E402


class SlangCheckTests(unittest.TestCase):
    def test_missing_slang_stops_before_any_build(self):
        with tempfile.TemporaryDirectory() as temporary:
            module_dir = Path(temporary) / "modules" / "mono"  # a repository with no thirdparty/slang
            module_dir.mkdir(parents=True)
            stderr = io.StringIO()
            with (
                mock.patch.object(build_assemblies, "generate_sdk_package_versions") as versions,
                mock.patch.object(build_assemblies, "build_godot_api") as api,
                mock.patch.object(build_assemblies, "run_msbuild") as msbuild,
                contextlib.redirect_stderr(stderr),
            ):
                code = build_assemblies.build_all("msbuild", str(module_dir), str(Path(temporary) / "bin"), "", False, "", "single", False, False)
            self.assertEqual(code, 1)
            self.assertIn("python3 misc/scripts/install_slang.py", stderr.getvalue())
            for step in (versions, api, msbuild):
                step.assert_not_called()


if __name__ == "__main__":
    unittest.main()
