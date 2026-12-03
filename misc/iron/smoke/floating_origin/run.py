#!/usr/bin/env python3
"""Headless floating origin check: bodies keep simulating across origin shifts and WorldScape3D regions follow."""

import argparse
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from xml.sax.saxutils import escape

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from engine_defaults import default_engine  # noqa: E402

parser = argparse.ArgumentParser()
parser.add_argument("--engine", default=default_engine())
args = parser.parse_args()
engine = Path(args.engine).resolve()
packages = engine.parent / "GodotSharp/Tools/nupkgs"
with tempfile.TemporaryDirectory(prefix="iron-floating-origin-") as temp:
    root = Path(temp).resolve()
    for name in ("Runtime.cs", "Runtime.tscn", "FloatingOriginSmoke.csproj", "project.iron"):
        shutil.copy2(Path(__file__).parent / name, root / name)
    (root / "NuGet.Config").write_text(
        '<configuration><packageSources><clear/><add key="Iron" value="'
        + escape(str(packages), {'"': "&quot;"})
        + '"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>'
    )
    env = dict(os.environ, NUGET_PACKAGES=str(root / "packages"))
    subprocess.run(
        ["dotnet", "build", str(root / "FloatingOriginSmoke.csproj"), "--nologo", "-v:q"], env=env, check=True
    )
    command = [str(engine), "--headless", "--path", str(root), "--fixed-fps", "60", "--quit-after", "2400"]
    result = subprocess.run(command, capture_output=True, text=True, timeout=180)
    print(result.stdout, end="")
    print(result.stderr, end="")
    if (
        result.returncode
        or "IRON_FLOATING_ORIGIN_PASS" not in result.stdout
        or "ERROR:" in result.stdout + result.stderr
    ):
        raise SystemExit(1)
