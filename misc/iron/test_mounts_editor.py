#!/usr/bin/env python3
"""Runs the Mounts editor dock in a headless editor.

Stages the project in misc/iron/mounts_tests plus the [Tool] node EditorProbe, builds and imports it, and opens
EditorProbe.tscn in `--headless --editor`. The probe finds the "Mounts" dock, points the test mount at the fixture
folder, browses it, selects and drags a resource, instantiates it into the edited scene, filters, and flips the
Project and Enabled toggles. It prints MNT_EDITOR_OK lines; this script requires all of them.

Prints MNT_EDITOR_TEST_PASS on success.
"""

import argparse
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from xml.sax.saxutils import escape

import mounts_fixtures
from engine_defaults import default_engine

HERE = Path(__file__).resolve().parent
PROJECT_FILES = ("project.iron", "MountsTest.csproj", "Main.tscn", "MountsTest.cs", "TestMount.cs", "EditorProbe.cs", "EditorProbe.tscn")
EXPECTED = (
    "dock-exists", "dock-lists-mount", "dock-project-enabled", "fixture-dir", "mount-installed", "select-mount",
    "dock-browses-resources", "select-resource", "drag-data", "edited-scene", "instantiate", "select-texture",
    "uninstalled-not-saved", "texture-not-instantiated", "filter", "project-disabled", "project-enabled", "player-disabled",
    "disabled-empty-browser", "player-enabled",
)


def run_once(engine, run_dir, timeout):
    project = run_dir / "project"
    project.mkdir()
    for name in PROJECT_FILES:
        shutil.copy2(HERE / "mounts_tests" / name, project / name)
    feed = escape(str(engine.parent / "GodotSharp/Tools/nupkgs"), {'"': "&quot;"})
    (project / "NuGet.Config").write_text(
        f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
    )
    env = dict(os.environ, NUGET_PACKAGES=str(run_dir / "packages"), XDG_DATA_HOME=str(run_dir / "xdg"))
    fixture = run_dir / "fixture"
    mounts_fixtures.write_all(fixture)
    (fixture / "audio").mkdir(exist_ok=True)
    for name in ("tone.ogg", "tone.mp3"):
        shutil.copy2(HERE / "mounts_tests" / "fixtures" / name, fixture / "audio" / name)
    env["IRON_MNT_FIXTURE"] = str(fixture)

    def run(cmd, what):
        result = subprocess.run(cmd, env=env, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=timeout)
        if result.returncode and what != "probe":
            print(result.stdout)
            raise SystemExit(f"MNT_EDITOR_TEST_FAIL: {what} failed")
        return result

    run(["dotnet", "build", str(project / "MountsTest.csproj"), "--nologo", "-v:q"], "building the test project")
    run([str(engine), "--headless", "--audio-driver", "Dummy", "--editor", "--import", "--path", str(project)], "importing the test project")
    result = run(
        [str(engine), "--headless", "--audio-driver", "Dummy", "--editor", "--quit-after", "1800", "--path", str(project), "res://EditorProbe.tscn"],
        "probe",
    )
    lines = result.stdout.splitlines()
    failures = [line for line in lines if line.startswith("MNT_EDITOR_FAIL")]
    ok = {line.split()[1] for line in lines if line.startswith("MNT_EDITOR_OK ")}
    failures += [f"missing {name}" for name in EXPECTED if name not in ok]
    failures += [line for line in lines if line.startswith(("SCRIPT ERROR:", "Unhandled exception")) or "ERROR:" in line and "Mount" in line]
    if "MNT_EDITOR_DONE" not in lines:
        failures.append("the probe did not finish")
    if result.returncode:
        failures.append(f"exit code {result.returncode}")
    for line in lines:
        if line.startswith("MNT_EDITOR") or "ERROR" in line:
            print(line)
    return len(EXPECTED), failures


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=default_engine(), help="Iron editor binary")
    parser.add_argument("--timeout", type=float, default=300.0, help="timeout in seconds for each step")
    parser.add_argument("--keep", action="store_true", help="keep the staged project")
    args = parser.parse_args()
    run_dir = Path(tempfile.mkdtemp(prefix="iron-mounts-editor-"))
    try:
        checks, failures = run_once(Path(args.engine).resolve(), run_dir, args.timeout)
    finally:
        if args.keep:
            print(f"staged project kept at {run_dir}")
        else:
            shutil.rmtree(run_dir, ignore_errors=True)
    print(f"{checks - sum(1 for f in failures if f.startswith('missing '))}/{checks} checks passed")
    for message in failures:
        print("FAIL", message)
    if failures:
        raise SystemExit("MNT_EDITOR_TEST_FAIL")
    print("MNT_EDITOR_TEST_PASS")


if __name__ == "__main__":
    sys.exit(main())
