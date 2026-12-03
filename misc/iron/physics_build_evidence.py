"""Matching editor, SDK, templates, and installation evidence for physics QA."""

import hashlib
import json
import re
import sys
from pathlib import Path


def file_digest(path):
    checksum = hashlib.sha256()
    with Path(path).open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            checksum.update(block)
    return checksum.hexdigest()


def tree_digest(root):
    root = Path(root)
    files = sorted(path for path in root.rglob("*") if path.is_file())
    if not files:
        raise ValueError(f"Missing/empty artifact directory: {root}")
    checksum = hashlib.sha256()
    for path in files:
        checksum.update(path.relative_to(root).as_posix().encode() + b"\0")
        checksum.update(bytes.fromhex(file_digest(path)))
    return checksum.hexdigest()


class Evidence:
    def __init__(self, directory):
        self.directory = Path(directory)
        self.files = {}

    def read(self, reference):
        if not isinstance(reference, dict) or not isinstance(reference.get("path"), str):
            raise ValueError("Expected an artifact path and SHA-256, not a status flag")
        expected = reference.get("sha256")
        if not isinstance(expected, str) or not re.fullmatch(r"[0-9a-f]{64}", expected):
            raise ValueError("Artifact has no valid SHA-256")
        path = Path(reference["path"])
        if not path.is_absolute():
            path = self.directory / path
        path = path.resolve(strict=True)
        if path == (self.directory / "exit-gate.json").resolve():
            raise ValueError("An exit-gate summary cannot be used as its own evidence")
        data = path.read_bytes()
        actual = hashlib.sha256(data).hexdigest()
        if actual != expected:
            raise ValueError(f"Artifact changed: {path}")
        if path in self.files and self.files[path] != actual:
            raise ValueError(f"Artifact changed during verification: {path}")
        self.files[path] = actual
        return data

    def document(self, reference):
        result = json.loads(self.read(reference))
        if not isinstance(result, dict):
            raise ValueError("Evidence report must be a JSON object")
        return result

    def unchanged(self):
        return all(path.is_file() and file_digest(path) == sha for path, sha in self.files.items())


def products(root):
    return {
        "editor": root / "bin/iron.macos.editor.dev.arm64.mono",
        "template_debug": root / "bin/iron.macos.template_debug.arm64.mono",
        "template_release": root / "bin/iron.macos.template_release.arm64.mono",
    }


def build_commands(root, installed_engine, api_hash, jobs, report_directory):
    binaries = products(root)
    common = [
        "platform=macos",
        "arch=arm64",
        "precision=single",
        "module_mono_enabled=yes",
        "debug_symbols=no",
        "accesskit=no",
        "angle=no",
        f"-j{jobs}",
    ]
    return {
        "editor": ["scons", *common, "target=editor", "dev_build=yes", "optimize=speed_trace", "tests=yes"],
        "mono_glue": [str(binaries["editor"]), "--headless", "--generate-mono-glue", str(root / "modules/mono/glue")],
        "mono_assemblies": [
            sys.executable,
            str(root / "modules/mono/build_scripts/build_assemblies.py"),
            "--godot-output-dir",
            str(root / "bin"),
            "--no-documentation",
        ],
        "template_debug": ["scons", *common, "target=template_debug", "dev_build=no", f"mono_api_hash={api_hash}"],
        "template_release": ["scons", *common, "target=template_release", "dev_build=no", f"mono_api_hash={api_hash}"],
        "installed_api": [sys.executable, str(root / "misc/iron/physics_api.py"), "--engine", str(installed_engine)],
        "installed_smoke": [
            sys.executable,
            str(root / "misc/iron/run_stability.py"),
            "--engine",
            str(installed_engine),
            "--case",
            "native-body-events",
            "--report",
            str(report_directory / "installed-smoke.json"),
        ],
    }


def generated_api_hash(root):
    source = root / "modules/mono/glue/GodotSharp/GodotSharp/Generated/NativeCalls.cs"
    match = re.search(r"internal static ulong godot_api_hash = ([0-9]+);", source.read_text())
    if not match or not 0 < int(match[1]) <= 0xFFFFFFFF:
        raise ValueError("Generated C# API hash is missing or invalid")
    return int(match[1])


def build_errors(report, identity, evidence, root, installed_engine):
    errors = []
    if (report.get("schema"), report.get("evidence_kind"), report.get("target"), report.get("precision")) != (
        1,
        "physics-build",
        "macos-arm64",
        "single",
    ):
        errors.append("Build has the wrong schema, kind, target, or precision")
    if (
        report.get("source_digest") != identity["source_digest"]
        or report.get("ending_source_digest") != identity["source_digest"]
    ):
        errors.append("Build inputs differ from current engine source")
    if report.get("status") != "pass":
        errors.append("Build/installation did not finish successfully")
    jobs = report.get("jobs")
    api_hash = report.get("core_api_hash")
    if type(jobs) is not int or jobs < 1 or type(api_hash) is not int or not 0 < api_hash <= 0xFFFFFFFF:
        return errors + ["Build job count or generated API hash is invalid"]
    directory = Path(report["report_directory"])
    if not directory.is_absolute() or not directory.resolve().is_relative_to((root / "bin").resolve()):
        return errors + ["Build report directory must be inside worktree bin"]
    expected_commands = build_commands(root, installed_engine, api_hash, jobs, directory)
    steps = report.get("steps")
    if not isinstance(steps, list) or [step.get("name") for step in steps] != list(expected_commands):
        return errors + ["Build lacks the complete ordered editor/SDK/template/install sequence"]
    for step in steps:
        name = step["name"]
        if step.get("command") != expected_commands[name]:
            errors.append(f"Build command does not match required recipe: {name}")
        if type(step.get("exit_code")) is not int or step["exit_code"] != 0:
            errors.append(f"Build command failed or did not finish: {name}")
        log = evidence.read(step.get("log")).decode()
        markers = {
            "editor": "scons: done building targets.",
            "template_debug": "scons: done building targets.",
            "template_release": "scons: done building targets.",
            "mono_glue": "The Godot API sources were successfully generated",
            "mono_assemblies": "Godot.SourceGenerators.Tests ->",
            "installed_api": "; 0 mismatches",
            "installed_smoke": "IRON_STABILITY_PASS: native-body-events",
        }
        if markers[name] not in log:
            errors.append(f"Build log lacks completion: {name}")
        if name == "mono_assemblies" and any(
            marker not in log
            for marker in (
                "GodotSharp ->",
                "GodotSharpEditor ->",
                "GodotTools ->",
                "/p:Configuration=Debug",
                "/p:Configuration=Release",
            )
        ):
            errors.append("Managed build log lacks Debug/Release API, editor tools, or SDK outputs")
    artifacts = report.get("artifacts", {})
    if set(artifacts) != set(products(root)):
        return errors + ["Both template artifacts and the editor are required"]
    for name, path in products(root).items():
        reference = artifacts[name]
        if Path(reference["path"]).resolve() != path.resolve():
            errors.append(f"Artifact is not the expected worktree build product: {name}")
        evidence.read(reference)
    if artifacts["editor"]["sha256"] != identity["engine_binary_sha256"]:
        errors.append("Installed editor differs from the built editor")
    if artifacts["template_debug"]["sha256"] == artifacts["template_release"]["sha256"]:
        errors.append("Debug and release templates cannot be the same artifact")
    sdk = root / "bin/GodotSharp"
    if report.get("sdk_sha256") != identity["sdk_sha256"] or tree_digest(sdk) != identity["sdk_sha256"]:
        errors.append("Installed SDK differs from the SDK built with this editor")
    # Pin every SDK file for the aggregate verifier's final change-detection pass.
    for path in sdk.rglob("*"):
        if path.is_file():
            evidence.read({"path": str(path), "sha256": file_digest(path)})
    if report.get("installed_engine") != str(installed_engine):
        errors.append("Build was not qualified at the installed application path")
    smoke = evidence.document(report.get("installed_smoke"))
    if (smoke.get("schema"), smoke.get("evidence_kind"), smoke.get("target"), smoke.get("precision")) != (
        1,
        "stability",
        "macos-arm64",
        "single",
    ):
        errors.append("Installed smoke has the wrong schema, kind, target, or precision")
    if (
        smoke.get("passed") is not True
        or smoke.get("engine") != str(installed_engine)
        or smoke.get("execution_location") != "installed_app"
        or set(smoke.get("tests", {})) != {"native-body-events"}
        or smoke.get("complete_suite") is not False
    ):
        errors.append("Installed smoke does not prove the requested installed single-case run")
    if (
        smoke.get("source_digest") != identity["source_digest"]
        or smoke.get("engine_sha256") != identity["engine_binary_sha256"]
        or smoke.get("unchanged_during_run") is not True
        or smoke.get("csharp_built") is not True
    ):
        errors.append("Installed smoke does not match stable source, binary, and rebuilt C#")
    case = smoke.get("tests", {}).get("native-body-events", {})
    if case.get("status") != "pass" or type(case.get("exit_code")) is not int or case["exit_code"] != 0:
        return errors + ["Installed smoke failed or did not complete"]
    log = evidence.read({"path": case.get("log"), "sha256": case.get("log_sha256")}).decode()
    if "IRON_STABILITY_PASS: native-body-events" not in log or any(
        marker in log for marker in ("ERROR:", "WARNING:", "leaked", "not have been freed")
    ):
        errors.append("Installed smoke log failed validation")
    return errors
