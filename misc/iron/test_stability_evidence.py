#!/usr/bin/env python3
import json
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import run_stability


class StabilityEvidenceTests(unittest.TestCase):
    def run_fixture(self, output, *, source_changes=False, timeout=False, sdk_changes=False, build_failure=False):
        with tempfile.TemporaryDirectory() as directory:
            work = Path(directory)
            engine = work / "engine"
            engine.write_bytes(b"fixture engine")
            sdk = work / "GodotSharp/Tools/nupkgs"
            sdk.mkdir(parents=True)
            package = sdk / "GodotSharp.nupkg"
            package.write_bytes(b"sdk")
            (work / "misc/iron/stability").mkdir(parents=True)
            (work / "misc/iron/stability/IronStability.csproj").write_text("<Project/>")
            payload = work / "misc/iron/stability/.iron/mono/temp/bin/Debug"
            payload.mkdir(parents=True)
            (payload / "IronStability.dll").write_bytes(b"fixture assembly")
            report = work / "result.json"
            argv = [
                "run_stability.py",
                "--engine",
                str(engine),
                "--report",
                str(report),
                "--skip-build",
                "--case",
                "native-body-events",
            ]
            if build_failure:
                argv.remove("--skip-build")
            response = subprocess.CompletedProcess([], 1 if build_failure else 0, output)
            error = subprocess.TimeoutExpired("engine", 45, output=output.encode()) if timeout else None

            def run(*args, **kwargs):
                if sdk_changes:
                    package.write_bytes(b"replaced during run")
                if error:
                    raise error
                return response

            with (
                patch.object(run_stability, "ROOT", work),
                patch("sys.argv", argv),
                patch("physics_api.dump", return_value={"header": {"precision": "single"}}),
                patch("physics_parity.source_digest", side_effect=["before", "after" if source_changes else "before"]),
                patch("run_stability.subprocess.run", side_effect=run),
                patch("builtins.print"),
            ):
                failed = run_stability.main()
            result = json.loads(report.read_text())
            for case in result["tests"].values():
                self.assertEqual(case["log_sha256"], run_stability.file_digest(Path(case["log"])))
            return failed, result

    def test_pass_marker_with_engine_warning_is_failure(self):
        failed, result = self.run_fixture("IRON_STABILITY_PASS: native-body-events\nWARNING: leaked body\n")
        self.assertTrue(failed)
        self.assertFalse(result["passed"])
        self.assertEqual(result["tests"]["native-body-events"]["status"], "fail")

    def test_source_edit_during_tests_invalidates_evidence(self):
        failed, result = self.run_fixture("IRON_STABILITY_PASS: native-body-events\n", source_changes=True)
        self.assertTrue(failed)
        self.assertFalse(result["unchanged_during_run"])
        self.assertFalse(result["passed"])

    def test_partial_suite_cannot_claim_complete_suite_or_csharp_build(self):
        failed, result = self.run_fixture("IRON_STABILITY_PASS: native-body-events\n")
        self.assertFalse(failed)
        self.assertTrue(result["passed"])
        self.assertFalse(result["complete_suite"])
        self.assertFalse(result["csharp_built"])

    def test_timeout_after_pass_marker_still_fails(self):
        failed, result = self.run_fixture("IRON_STABILITY_PASS: native-body-events\n", timeout=True)
        self.assertTrue(failed)
        self.assertFalse(result["passed"])
        self.assertIsNone(result["tests"]["native-body-events"]["exit_code"])

    def test_sdk_edit_during_run_invalidates_evidence(self):
        failed, result = self.run_fixture("IRON_STABILITY_PASS: native-body-events\n", sdk_changes=True)
        self.assertTrue(failed)
        self.assertFalse(result["unchanged_during_run"])

    def test_failed_build_leaves_failure_report_and_build_log(self):
        failed, result = self.run_fixture("Build FAILED.\n", build_failure=True)
        self.assertTrue(failed)
        self.assertFalse(result["csharp_built"])
        self.assertEqual(result["tests"], {})
        self.assertEqual(result["build"]["exit_code"], 1)
        self.assertTrue(result["build"]["log_sha256"])

    def test_duplicate_wrong_and_error_markers_fail(self):
        for output in (
            "IRON_STABILITY_PASS: native-body-events\n" * 2,
            "IRON_STABILITY_PASS: another-case\n",
            "IRON_STABILITY_PASS: native-body-events\nAddressSanitizer: heap-use-after-free\n",
        ):
            with self.subTest(output=output):
                failed, result = self.run_fixture(output)
                self.assertTrue(failed)
                self.assertFalse(result["passed"])


if __name__ == "__main__":
    unittest.main()
