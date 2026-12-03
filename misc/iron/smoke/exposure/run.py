#!/usr/bin/env python3
"""Exposure smoke: every engine class has a C# type and every Iron subsystem is reachable from C#.

Runs the project twice: headless (dummy renderer) and, when xvfb-run is available, in a window with the opengl3 driver, where the
three.js renderer must report non-zero 3D statistics. Prints IRON_EXPOSURE_PASS.
"""

import argparse
import os
import shutil
import subprocess
import tempfile
from pathlib import Path
from xml.sax.saxutils import escape

parser = argparse.ArgumentParser()
parser.add_argument(
    "--engine", default=os.environ.get("IRON_ENGINE", "/Applications/Iron Engine.app/Contents/MacOS/iron-engine")
)
parser.add_argument("--no-render", action="store_true", help="skip the windowed run")
parser.add_argument("--only", choices=("headless", "render"), help="run one of the two modes")
args = parser.parse_args()
engine = Path(args.engine).resolve()
packages = engine.parent / "GodotSharp/Tools/nupkgs"
with tempfile.TemporaryDirectory(prefix="iron-exposure-") as temp:
    root = Path(temp).resolve()
    for name in ("Runtime.cs", "Runtime.tscn", "ExposureSmoke.csproj", "project.iron"):
        shutil.copy2(Path(__file__).parent / name, root / name)
    (root / "NuGet.Config").write_text(
        '<configuration><packageSources><clear/><add key="Iron" value="'
        + escape(str(packages), {'"': "&quot;"})
        + '"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>'
    )
    env = dict(os.environ, NUGET_PACKAGES=str(root / "packages"))
    subprocess.run(["dotnet", "build", str(root / "ExposureSmoke.csproj"), "--nologo", "-v:q"], env=env, check=True)

    runs: list[tuple[str, list[str], list[str]]] = [("headless", ["--headless", "--audio-driver", "Dummy"], [])]
    if not args.no_render:
        xvfb = shutil.which("xvfb-run")
        if xvfb:
            runs.append((
                "render",
                ["--rendering-driver", "opengl3", "--audio-driver", "Dummy"],
                [xvfb, "-a", "-s", "-screen 0 1280x720x24"],
            ))
        elif os.environ.get("DISPLAY") or os.name == "nt" or os.uname().sysname == "Darwin":
            runs.append(("render", ["--rendering-driver", "opengl3", "--audio-driver", "Dummy"], []))
        else:
            print("no xvfb-run and no display: the windowed run is skipped")
    for mode, flags, prefix in runs:
        if args.only and mode != args.only:
            continue
        command = prefix + [str(engine), *flags, "--path", str(root), "--quit-after", "3000", "--", mode]
        result = subprocess.run(command, capture_output=True, text=True, timeout=300, env=env)
        print(f"== {mode} run (exit {result.returncode})")
        print(result.stdout, end="")
        print(result.stderr, end="")
        if result.returncode or "IRON_EXPOSURE_PASS" not in result.stdout or "ERROR:" in result.stdout + result.stderr:
            raise SystemExit(f"exposure smoke failed in the {mode} run")
print("IRON_EXPOSURE_PASS")
