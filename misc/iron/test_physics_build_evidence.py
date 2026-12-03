import copy
import json
import subprocess
import sys
import tempfile
import time
import unittest
from pathlib import Path
from unittest.mock import patch

import build_physics_macos as builder
import physics_build_evidence as build
from physics_build_evidence import Evidence


class BuildProvenanceTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.directory = self.root / "bin/physics-goal/build"
        self.directory.mkdir(parents=True)
        self.installed = self.root / "Applications/Iron Engine.app/Contents/MacOS/iron-engine"
        self.sdk = self.root / "bin/GodotSharp"
        self.write(self.sdk / "Tools/nupkgs/Godot.NET.Sdk.nupkg", b"SDK package")
        self.write(self.sdk / "Api/Debug/GodotSharp.dll", b"managed assembly")
        artifacts = {name: self.write(path, name.encode()) for name, path in build.products(self.root).items()}
        self.write(self.installed, b"editor")
        self.identity = {
            "source_digest": "current-source",
            "sdk_sha256": build.tree_digest(self.sdk),
            "engine_binary_sha256": artifacts["editor"]["sha256"],
        }
        self.report = {
            "schema": 1,
            "evidence_kind": "physics-build",
            "target": "macos-arm64",
            "precision": "single",
            "status": "pass",
            "source_digest": "current-source",
            "ending_source_digest": "current-source",
            "jobs": 6,
            "core_api_hash": 42,
            "report_directory": str(self.directory),
            "artifacts": artifacts,
            "sdk_sha256": self.identity["sdk_sha256"],
            "installed_engine": str(self.installed),
            "steps": [],
        }
        markers = {
            "editor": "scons: done building targets.",
            "template_debug": "scons: done building targets.",
            "template_release": "scons: done building targets.",
            "mono_glue": "The Godot API sources were successfully generated",
            "mono_assemblies": "GodotSharp -> core\nGodotSharpEditor -> editor\nGodotTools -> tools\nGodot.SourceGenerators.Tests -> tests\n/p:Configuration=Debug\n/p:Configuration=Release",
            "installed_api": "Engine API: 100 classes; 0 mismatches",
            "installed_smoke": "IRON_STABILITY_PASS: native-body-events",
        }
        commands = build.build_commands(self.root, self.installed, 42, 6, self.directory)
        for name, command in commands.items():
            self.report["steps"].append({
                "name": name,
                "command": command,
                "exit_code": 0,
                "log": self.write(self.directory / (name + ".log"), markers[name].encode()),
            })
        log = self.write(self.directory / "smoke-case.log", b"IRON_STABILITY_PASS: native-body-events")
        smoke = {
            "schema": 1,
            "evidence_kind": "stability",
            "target": "macos-arm64",
            "precision": "single",
            "passed": True,
            "engine": str(self.installed),
            "complete_suite": False,
            "execution_location": "installed_app",
            "source_digest": "current-source",
            "engine_sha256": self.identity["engine_binary_sha256"],
            "unchanged_during_run": True,
            "csharp_built": True,
            "tests": {
                "native-body-events": {
                    "status": "pass",
                    "exit_code": 0,
                    "log": log["path"],
                    "log_sha256": log["sha256"],
                }
            },
        }
        self.report["installed_smoke"] = self.write(self.directory / "installed-smoke.json", json.dumps(smoke).encode())

    def write(self, path, content):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(content)
        return {"path": str(path), "sha256": build.file_digest(path)}

    def errors(self, report=None, identity=None):
        return build.build_errors(
            report or self.report, identity or self.identity, Evidence(self.directory), self.root, self.installed
        )

    def test_matching_build_sequence_and_artifacts_pass(self):
        self.assertEqual(self.errors(), [])

    def test_changed_source_or_installed_payload_fails(self):
        for key in ("source_digest", "sdk_sha256", "engine_binary_sha256"):
            with self.subTest(key=key):
                identity = {**self.identity, key: "stale"}
                self.assertTrue(self.errors(identity=identity))
        self.report["ending_source_digest"] = "edited-during-build"
        self.assertTrue(self.errors())

    def test_missing_template_or_mono_build_cannot_pass(self):
        for name in ("template_debug", "template_release", "mono_assemblies", "installed_api", "installed_smoke"):
            with self.subTest(name=name):
                report = copy.deepcopy(self.report)
                report["steps"] = [s for s in report["steps"] if s["name"] != name]
                self.assertTrue(self.errors(report))
        del self.report["artifacts"]["template_debug"]
        self.assertTrue(self.errors())

    def test_generic_success_line_cannot_replace_managed_build_outputs(self):
        step = self.report["steps"][2]
        step["log"] = self.write(Path(step["log"]["path"]), b"Build succeeded.\n")
        self.assertTrue(self.errors())

    def test_failing_process_or_wrong_template_api_hash_fails(self):
        self.report["steps"][0]["exit_code"] = 1
        self.assertTrue(self.errors())
        self.report["steps"][0]["exit_code"] = 0
        self.report["steps"][3]["command"][-1] = "mono_api_hash=123"
        self.assertTrue(self.errors())

    def test_replacing_or_removing_artifacts_is_detected(self):
        template = Path(self.report["artifacts"]["template_debug"]["path"])
        template.write_bytes(b"old template")
        with self.assertRaises(ValueError):
            self.errors()
        template.unlink()
        with self.assertRaises(OSError):
            self.errors()

    def test_sdk_change_is_not_hidden_by_report_hash(self):
        (self.sdk / "Api/Debug/GodotSharp.dll").write_bytes(b"stale generated binding")
        self.assertTrue(self.errors())

    def test_signed_summary_without_underlying_log_cannot_pass(self):
        Path(self.report["steps"][0]["log"]["path"]).unlink()
        with self.assertRaises(OSError):
            self.errors()

    def test_wrong_or_missing_smoke_identity_selection_or_result_fails(self):
        path = Path(self.report["installed_smoke"]["path"])
        original = json.loads(path.read_text())
        for key, value in (
            ("schema", 2),
            ("evidence_kind", "invented"),
            ("target", "linux-arm64"),
            ("precision", "double"),
            ("passed", False),
            ("engine", "/tmp/old-engine"),
            ("execution_location", "worktree"),
            ("complete_suite", True),
            ("tests", {**original["tests"], "borrowed-case": {"status": "pass"}}),
        ):
            with self.subTest(field=key):
                self.report["installed_smoke"] = self.write(path, json.dumps({**original, key: value}).encode())
                self.assertTrue(self.errors())
                absent = {k: v for k, v in original.items() if k != key}
                self.report["installed_smoke"] = self.write(path, json.dumps(absent).encode())
                self.assertTrue(self.errors())


class InstallationTests(unittest.TestCase):
    def setUp(self):
        signing = patch.object(builder, "sign_bundle")
        self.signing = signing.start()
        self.addCleanup(signing.stop)
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.engine = self.root / "Applications/Iron Engine.app/Contents/MacOS/iron-engine"
        self.engine.parent.mkdir(parents=True)
        self.engine.write_bytes(b"old engine")
        self.sdk = self.engine.parent / "GodotSharp"
        self.sdk.mkdir()
        (self.sdk / "binding.dll").write_bytes(b"old binding")
        self.resource = self.engine.parents[1] / "Resources/user-runtime.data"
        self.resource.parent.mkdir()
        self.resource.write_bytes(b"preserve runtime")
        (self.resource.parent / "mounts").mkdir()
        (self.resource.parent / "mounts/stale-converter").write_bytes(b"stale converter")
        self.new_engine = self.root / "new-engine"
        self.new_engine.write_bytes(b"new engine")
        self.new_sdk = self.root / "new-sdk"
        self.new_sdk.mkdir()
        (self.new_sdk / "binding.dll").write_bytes(b"new binding")

    def test_install_preserves_resources_and_retains_previous_payload(self):
        with patch.object(builder, "running_installed_processes", return_value=[]):
            backup = builder.install_payload(self.new_engine, self.new_sdk, self.engine, lambda: None)
        self.assertEqual(self.engine.read_bytes(), b"new engine")
        self.assertEqual((self.sdk / "binding.dll").read_bytes(), b"new binding")
        self.assertFalse((self.resource.parent / "mounts").exists())
        self.assertEqual(
            (backup / self.engine.parents[2].name / "Contents/MacOS/iron-engine").read_bytes(), b"old engine"
        )
        self.assertEqual(self.resource.read_bytes(), b"preserve runtime")

    def test_failed_installed_smoke_restores_both_payloads(self):
        def fail():
            raise RuntimeError("installed smoke failed")

        with patch.object(builder, "running_installed_processes", return_value=[]), self.assertRaises(RuntimeError):
            builder.install_payload(self.new_engine, self.new_sdk, self.engine, fail)
        self.assertEqual(self.engine.read_bytes(), b"old engine")
        self.assertEqual((self.sdk / "binding.dll").read_bytes(), b"old binding")
        self.assertEqual(self.resource.read_bytes(), b"preserve runtime")

    def test_signing_failure_preserves_original_bundle(self):
        self.signing.side_effect = RuntimeError("signing failed")
        with patch.object(builder, "running_installed_processes", return_value=[]), self.assertRaises(RuntimeError):
            builder.install_payload(self.new_engine, self.new_sdk, self.engine, lambda: None)
        self.assertEqual(self.engine.read_bytes(), b"old engine")
        self.assertEqual((self.sdk / "binding.dll").read_bytes(), b"old binding")
        self.assertEqual(self.resource.read_bytes(), b"preserve runtime")

    def test_active_installed_process_prevents_replacement(self):
        with (
            patch.object(builder, "running_installed_processes", return_value=["live project"]),
            self.assertRaises(RuntimeError),
        ):
            builder.install_payload(self.new_engine, self.new_sdk, self.engine, lambda: None)
        self.assertEqual(self.engine.read_bytes(), b"old engine")

    @unittest.skipUnless(sys.platform in ("darwin", "linux"), "Requires kernel executable paths")
    def test_process_detection_ignores_quoted_arguments_and_detects_real_executable(self):
        target = Path("/bin/sleep").resolve()
        quoted = subprocess.Popen(
            ["/bin/sh", "-c", "printf 'ready\\n'; read marker", str(target)],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
        )
        self.assertEqual(quoted.stdout.readline().strip(), b"ready")
        actual = subprocess.Popen([str(target), "30"])
        try:
            deadline = time.monotonic() + 2
            while True:
                matches = builder.running_installed_processes(target)
                pids = {int(match.split(maxsplit=1)[0]) for match in matches}
                if actual.pid in pids or time.monotonic() >= deadline:
                    break
                time.sleep(0.01)
            self.assertIn(actual.pid, pids)
            self.assertNotIn(quoted.pid, pids)
            actual.terminate()
            actual.wait(timeout=5)
            self.assertFalse(
                any(match.startswith(f"{actual.pid} ") for match in builder.running_installed_processes(target))
            )
        finally:
            for process in (quoted, actual):
                if process.poll() is None:
                    process.terminate()
                process.wait(timeout=5)
            quoted.stdin.close()
            quoted.stdout.close()


if __name__ == "__main__":
    unittest.main()
