#!/usr/bin/env python3
"""Build, validate and package a C# Iron Engine editor for Apple Silicon."""

import argparse
import os
import shutil
import subprocess
import sys
import xml.sax.saxutils
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


# The C# packages are rebuilt with the same version every time, so the shared ~/.nuget/packages cache would
# keep serving a previous build's copies. Restore everything this script builds from a private cache instead.
os.environ["NUGET_PACKAGES"] = str(ROOT / "bin/nuget-packages")


def run(*args, **kwargs):
    subprocess.run([str(a) for a in args], cwd=ROOT, check=True, **kwargs)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=ROOT / "bin/Iron Engine.app")
    parser.add_argument("--jobs", type=int, default=6)
    args = parser.parse_args()
    if args.output.exists():
        parser.error("Output already exists; choose a new output directory")
    run(
        "scons",
        "platform=macos",
        "arch=arm64",
        "target=editor",
        "dev_build=yes",
        "optimize=speed_trace",
        "debug_symbols=no",
        "accesskit=no",
        "angle=no",
        f"-j{args.jobs}",
    )
    engine = ROOT / "bin/iron.macos.editor.dev.arm64.mono"
    glue = subprocess.run(
        [str(engine), "--headless", "--generate-mono-glue", str(ROOT / "modules/mono/glue")],
        cwd=ROOT,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        timeout=120,
    )
    print(glue.stdout)
    if (
        glue.returncode
        or "ERROR:" in glue.stdout
        or "The Godot API sources were successfully generated" not in glue.stdout
    ):
        raise RuntimeError("C# API generation failed")
    run(
        sys.executable,
        "modules/mono/build_scripts/build_assemblies.py",
        "--godot-output-dir",
        "bin",
        "--no-documentation",
    )
    smoke = ROOT / "misc/iron/smoke"
    feed = xml.sax.saxutils.escape(str(ROOT / "bin/GodotSharp/Tools/nupkgs"), {'"': "&quot;"})
    (smoke / "NuGet.Config").write_text(
        f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/>'
        '<add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
    )
    shutil.rmtree(ROOT / "bin/nuget-packages", ignore_errors=True)
    for stale in (".iron", ".godot", "obj", "bin"):
        shutil.rmtree(smoke / stale, ignore_errors=True)
    run("dotnet", "build", smoke / "IronSmoke.csproj")
    result = subprocess.run(
        [str(engine), "--headless", "--path", str(smoke), "--fixed-fps", "60", "--quit-after", "240"],
        cwd=ROOT,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        timeout=60,
    )
    print(result.stdout)
    if (
        result.returncode
        or "IRON_SMOKE_PASS:" not in result.stdout
        or "ERROR:" in result.stdout
        or "leaked" in result.stdout
    ):
        raise RuntimeError("Iron integration smoke failed")
    run(sys.executable, "misc/iron/run_stability.py", "--engine", engine)
    run(
        sys.executable,
        "misc/iron/package_macos.py",
        "--engine",
        engine,
        "--output",
        args.output.resolve(),
    )


if __name__ == "__main__":
    main()
