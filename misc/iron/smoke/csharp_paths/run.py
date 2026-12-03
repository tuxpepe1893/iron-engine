#!/usr/bin/env python3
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
with tempfile.TemporaryDirectory(prefix="iron-script-path-") as temp:
    root = Path(temp).resolve()
    physical = root / "physical"
    physical.mkdir()
    alias = root / "alias"
    alias.symlink_to(physical, target_is_directory=True)
    for name in ("Runtime.cs", "Runtime.tscn", "PathSmoke.csproj", "project.iron"):
        shutil.copy2(Path(__file__).parent / name, physical / name)
    (physical / "NuGet.Config").write_text(
        '<configuration><packageSources><clear/><add key="Iron" value="'
        + escape(str(packages), {'"': "&quot;"})
        + '"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>'
    )
    env = dict(os.environ, NUGET_PACKAGES=str(root / "packages"))
    # Force the independently aliased source-tree and project-directory spellings.
    subprocess.run(
        [
            "dotnet",
            "build",
            str(alias / "PathSmoke.csproj"),
            "--nologo",
            "-v:q",
            "-p:GodotProjectDir=" + str(alias) + os.sep,
            "-p:EmitCompilerGeneratedFiles=true",
            "-p:CompilerGeneratedFilesOutputPath=" + str(root / "generated"),
        ],
        env=env,
        check=True,
    )
    for generated in (root / "generated").rglob("*ScriptPath.generated.cs"):
        print(generated.read_text(), flush=True)
    result = subprocess.run(
        [str(engine), "--headless", "--path", str(alias), "--quit-after", "20"], capture_output=True, text=True
    )
    print(result.stdout, end="")
    print(result.stderr, end="")
    if (
        result.returncode
        or "IRON_CSHARP_SYMLINK_PASS res://Runtime.cs" not in result.stdout
        or "ERROR:" in result.stderr
    ):
        raise SystemExit(1)
