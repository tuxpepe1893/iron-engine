#!/usr/bin/env python3
# C# GC handle regression: native code references a resource whose C# wrapper was collected but not finalized yet.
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
source = Path(__file__).parent
with tempfile.TemporaryDirectory(prefix="iron-gc-handles-") as temp:
    root = Path(temp).resolve()
    project = root / "project"
    project.mkdir()
    for path in source.iterdir():
        if path.is_file() and path.name != "run.py":
            shutil.copy2(path, project / path.name)
    (project / "NuGet.Config").write_text(
        '<configuration><packageSources><clear/><add key="Iron" value="'
        + escape(str(packages), {'"': "&quot;"})
        + '"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>'
    )
    env = dict(os.environ, NUGET_PACKAGES=str(root / "packages"))
    subprocess.run(["dotnet", "build", str(project / "GCHandleSmoke.csproj"), "--nologo", "-v:q"], env=env, check=True)
    subprocess.run(
        [str(engine), "--headless", "--audio-driver", "Dummy", "--path", str(project), "--import"],
        capture_output=True,
        text=True,
        timeout=120,
    )
    try:
        result = subprocess.run(
            [str(engine), "--headless", "--audio-driver", "Dummy", "--path", str(project)],
            capture_output=True,
            text=True,
            timeout=120,
        )
    except subprocess.TimeoutExpired as timeout:
        # A FATAL error leaves the engine in its crash handler.
        print((timeout.stdout or b"").decode(errors="replace"), end="")
        print((timeout.stderr or b"").decode(errors="replace"), end="")
        print("IRON_GC_HANDLES_FAIL: the engine did not exit")
        raise SystemExit(1)
    print(result.stdout, end="")
    print(result.stderr, end="")
    output = result.stdout + result.stderr
    # The scripted resource's replacement must be reported, since its state is lost.
    if (
        result.returncode
        or "IRON_GC_HANDLES_PASS" not in result.stdout
        or "ERROR:" in output
        or "was recreated with default values" not in output
    ):
        raise SystemExit(1)
