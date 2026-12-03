#!/usr/bin/env python3
"""Build matching physics editor/SDK/templates, install, and qualify the payload."""

import argparse
import ctypes
import fcntl
import json
import os
import platform
import shutil
import subprocess
import tempfile
import time
import uuid
from pathlib import Path

from physics_build_evidence import build_commands, file_digest, generated_api_hash, products, tree_digest
from physics_parity import ROOT, source_digest

INSTALLED_ENGINE = Path("/Applications/Iron Engine.app/Contents/MacOS/iron-engine")


def artifact(path):
    return {"path": str(path.resolve()), "sha256": file_digest(path)}


def running_installed_processes(engine):
    # argv can contain the installed path as quoted script text. Ask the kernel
    # which executable each process is actually running instead.
    output = subprocess.check_output(["/bin/ps", "-axo", "pid="], text=True)
    target = Path(engine).resolve()
    matches = []
    if platform.system() == "Darwin":
        proc_pidpath = ctypes.CDLL("/usr/lib/libproc.dylib").proc_pidpath
        proc_pidpath.argtypes = [ctypes.c_int, ctypes.c_void_p, ctypes.c_uint32]
        proc_pidpath.restype = ctypes.c_int
    for value in output.split():
        pid = int(value)
        if pid == os.getpid():
            continue
        if platform.system() == "Darwin":
            buffer = ctypes.create_string_buffer(4096)
            if proc_pidpath(pid, buffer, len(buffer)) <= 0:
                continue  # Process exited or is not inspectable by this user.
            executable = Path(os.fsdecode(buffer.value))
        else:
            executable = Path(f"/proc/{pid}/exe")
        try:
            if executable.resolve(strict=True) == target:
                matches.append(f"{pid} {target}")
        except (FileNotFoundError, PermissionError, ProcessLookupError):
            continue
    return matches


def sign_bundle(bundle):
    subprocess.run(
        ["codesign", "--force", "--deep", "--sign", "-", "--identifier", "org.ironengine.editor", str(bundle)],
        check=True,
    )
    subprocess.run(["codesign", "--verify", "--deep", "--strict", str(bundle)], check=True)


def install_payload(editor, sdk, engine, qualify):
    if running_installed_processes(engine):
        raise RuntimeError("Installed engine is running; preserve active projects before replacing its payload")
    if not engine.is_file() or not (engine.parent / "GodotSharp").is_dir():
        raise RuntimeError("An existing complete Iron Engine installation is required")
    bundle = engine.parents[2]
    backup = bundle.parent / ".iron-physics-backups" / uuid.uuid4().hex
    backup.mkdir(parents=True)
    previous_bundle = backup / bundle.name
    # Stage and sign the complete bundle. Signing must never mutate the original
    # installation, including its nested code and resource signature, on failure.
    with tempfile.TemporaryDirectory(prefix=".iron-physics-stage-", dir=bundle.parent) as temporary:
        staged_bundle = Path(temporary) / bundle.name
        shutil.copytree(bundle, staged_bundle, symlinks=True)
        # Older installs shipped a self-contained mount converter; it no longer exists.
        shutil.rmtree(staged_bundle / "Contents/Resources/mounts", ignore_errors=True)
        staged_engine = staged_bundle / engine.relative_to(bundle)
        staged_sdk = staged_engine.parent / "GodotSharp"
        shutil.copy2(editor, staged_engine)
        shutil.rmtree(staged_sdk)
        shutil.copytree(sdk, staged_sdk, symlinks=True)
        if file_digest(staged_engine) != file_digest(editor) or tree_digest(staged_sdk) != tree_digest(sdk):
            raise RuntimeError("Staged engine or SDK failed integrity verification")
        sign_bundle(staged_bundle)
        if running_installed_processes(engine):
            raise RuntimeError("Installed engine became active during staging; installation was not changed")
        try:
            bundle.rename(previous_bundle)
            staged_bundle.rename(bundle)
            qualify()
        except BaseException:
            if previous_bundle.exists():
                if bundle.exists():
                    bundle.rename(backup / ("failed-" + bundle.name))
                previous_bundle.rename(bundle)
            raise
    return backup


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--jobs", type=int, default=6)
    parser.add_argument("--report-dir", type=Path, default=ROOT / "bin/physics-goal/build")
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()
    if platform.system() != "Darwin" or platform.machine() != "arm64":
        parser.error("Physics acceptance requires Apple Silicon macOS")
    if args.jobs < 1:
        parser.error("--jobs must be positive")
    directory = args.report_dir.resolve()
    if directory == (ROOT / "bin").resolve() or not directory.is_relative_to((ROOT / "bin").resolve()):
        parser.error("--report-dir must be inside worktree bin")
    if args.dry_run:
        print(
            json.dumps(
                {
                    "commands": build_commands(
                        ROOT, INSTALLED_ENGINE, "GENERATED_AFTER_EDITOR_BUILD", args.jobs, directory
                    ),
                    "installation": str(INSTALLED_ENGINE),
                    "report_directory": str(directory),
                },
                indent=2,
            )
        )
        return 0
    directory.mkdir(parents=True, exist_ok=True)
    lock_path = ROOT / "bin/.physics-goal-build.lock"
    lock_path.parent.mkdir(parents=True, exist_ok=True)
    with lock_path.open("a") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise RuntimeError("Another physics build is already running")
        report_path = directory / "build.json"
        if report_path.exists():
            # Keep previous receipts and their absolute log references intact.
            directory = directory.with_name(directory.name + "-" + uuid.uuid4().hex)
            directory.mkdir()
            report_path = directory / "build.json"
        report = {
            "schema": 1,
            "evidence_kind": "physics-build",
            "target": "macos-arm64",
            "precision": "single",
            "status": "fail",
            "source_digest": source_digest(),
            "jobs": args.jobs,
            "engine_revision": subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip(),
            "installed_engine": str(INSTALLED_ENGINE),
            "report_directory": str(directory),
            "steps": [],
        }

        def save():
            temp = report_path.with_suffix(".json.tmp")
            temp.write_text(json.dumps(report, indent=2) + "\n")
            os.replace(temp, report_path)

        def run(name, command):
            log_path = directory / (name + ".log")
            step = {"name": name, "command": command, "exit_code": None}
            report["steps"].append(step)
            save()
            print(f"Physics build: {name}; log: {log_path}", flush=True)
            started = time.monotonic()
            try:
                with log_path.open("w") as log:
                    result = subprocess.run(command, cwd=ROOT, stdout=log, stderr=subprocess.STDOUT, timeout=14400)
                step["exit_code"] = result.returncode
                if result.returncode:
                    raise RuntimeError(f"{name} failed with exit code {result.returncode}; see {log_path}")
            finally:
                step["elapsed_seconds"] = time.monotonic() - started
                if log_path.exists():
                    step["log"] = artifact(log_path)
                save()

        try:
            commands = build_commands(ROOT, INSTALLED_ENGINE, 0, args.jobs, directory)
            for name in ("editor", "mono_glue", "mono_assemblies"):
                run(name, commands[name])
            report["core_api_hash"] = generated_api_hash(ROOT)
            commands = build_commands(ROOT, INSTALLED_ENGINE, report["core_api_hash"], args.jobs, directory)
            for name in ("template_debug", "template_release"):
                run(name, commands[name])
            if source_digest() != report["source_digest"]:
                raise RuntimeError("Source changed during compilation; installation was not changed")
            binaries = products(ROOT)
            report["artifacts"] = {name: artifact(path) for name, path in binaries.items()}
            report["sdk_sha256"] = tree_digest(ROOT / "bin/GodotSharp")

            def qualify():
                report["unsigned_editor_sha256"] = report["artifacts"]["editor"]["sha256"]
                shutil.copy2(INSTALLED_ENGINE, binaries["editor"])
                report["artifacts"]["editor"] = artifact(binaries["editor"])
                save()
                for name in ("installed_api", "installed_smoke"):
                    run(name, commands[name])
                report["ending_source_digest"] = source_digest()
                if report["ending_source_digest"] != report["source_digest"]:
                    raise RuntimeError("Source changed during installed qualification")
                if (
                    file_digest(INSTALLED_ENGINE) != report["artifacts"]["editor"]["sha256"]
                    or tree_digest(INSTALLED_ENGINE.parent / "GodotSharp") != report["sdk_sha256"]
                ):
                    raise RuntimeError("Installed engine/SDK changed during qualification")
                report["installed_smoke"] = artifact(directory / "installed-smoke.json")

            report["previous_installation"] = str(
                install_payload(binaries["editor"], ROOT / "bin/GodotSharp", INSTALLED_ENGINE, qualify)
            )
            report["status"] = "pass"
        except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as error:
            report["error"] = str(error)
            print(error, flush=True)
        finally:
            save()
    return 0 if report["status"] == "pass" else 1


if __name__ == "__main__":
    raise SystemExit(main())
