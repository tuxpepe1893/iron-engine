#!/usr/bin/env python3
import subprocess
import tempfile
import unittest
from pathlib import Path

import physics_parity as parity


class SourceEvidenceTests(unittest.TestCase):
    def test_core_math_fixtures_and_untracked_changes_invalidate_evidence(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            subprocess.run(["git", "init", "--quiet", str(root)], check=True)
            (root / "core/math").mkdir(parents=True)
            math = root / "core/math/vector3.h"
            math.write_text("float collision_tolerance = 0.01f;\n")
            (root / ".gitignore").write_text("bin/\n")
            subprocess.run(["git", "add", "."], cwd=root, check=True)
            first = parity.source_digest(root)
            math.write_text("float collision_tolerance = 1.0f;\n")
            second = parity.source_digest(root)
            self.assertNotEqual(first, second)
            (root / "fixture.tscn").write_text('[node name="body"]\n')
            third = parity.source_digest(root)
            self.assertNotEqual(second, third)
            (root / "bin").mkdir()
            (root / "bin/test-output.log").write_text("pass\n")
            self.assertEqual(third, parity.source_digest(root))
            math.unlink()
            self.assertNotEqual(third, parity.source_digest(root))


if __name__ == "__main__":
    unittest.main()
