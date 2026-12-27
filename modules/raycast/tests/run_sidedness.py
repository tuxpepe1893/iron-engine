#!/usr/bin/env python3
import argparse
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from xml.sax.saxutils import escape

sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "misc/iron"))
from engine_defaults import default_engine  # noqa: E402

parser = argparse.ArgumentParser()
parser.add_argument("--engine", default=default_engine())
args = parser.parse_args()
engine = Path(args.engine).resolve()
with tempfile.TemporaryDirectory(prefix="iron-occluder-sidedness-") as temporary:
    root = Path(temporary)
    shutil.copy2(Path(__file__).with_name("OccluderSidedness.cs"), root / "OccluderSidedness.cs")
    (root / "OccluderSidedness.csproj").write_text(
        '<Project Sdk="Godot.NET.Sdk/4.8.0-iron.0.2.0"><PropertyGroup><TargetFramework>net11.0</TargetFramework><EnableDynamicLoading>true</EnableDynamicLoading></PropertyGroup></Project>'
    )
    nupkgs = engine.parent / "GodotSharp/Tools/nupkgs"
    if not any(nupkgs.glob("Godot.NET.Sdk.*.nupkg")):
        sys.exit(
            f"Godot.NET.Sdk package not found in {nupkgs}: build the C# assemblies (the csharp build) or pass --engine of a build that has them"
        )
    packages = escape(str(nupkgs), {'"': "&quot;"})
    (root / "NuGet.Config").write_text(
        '<configuration><packageSources><clear/><add key="Iron" value="'
        + packages
        + '"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>'
    )
    (root / "test.tscn").write_text(
        '[gd_scene load_steps=2 format=3]\n[ext_resource type="Script" path="res://OccluderSidedness.cs" id="1"]\n[node name="Test" type="Node3D"]\nscript = ExtResource("1")\n'
    )
    (root / "project.iron").write_text("""config_version=5
[application]
config/name="Iron Occluder Sidedness"
run/main_scene="res://test.tscn"
config/features=PackedStringArray("4.8", "C#")
[dotnet]
project/assembly_name="OccluderSidedness"
[display]
window/size/viewport_width=128
window/size/viewport_height=128
[rendering]
renderer/rendering_method="gl_compatibility"
environment/defaults/default_clear_color=Color(0,0,0,1)
""")
    subprocess.run(
        ["dotnet", "build", str(root / "OccluderSidedness.csproj"), "--nologo", "-v:q"],
        env=dict(os.environ, NUGET_PACKAGES=str(root / "packages")),
        check=True,
    )
    result = subprocess.run(
        [str(engine), "--background", "--single-window", "--path", str(root), "--audio-driver", "Dummy"],
        capture_output=True,
        text=True,
        timeout=90,
    )
    print(result.stdout, end="")
    print(result.stderr, end="")
    if result.returncode or "OCCLUDER_SIDEDNESS_RESULT failures=0" not in result.stdout or "ERROR:" in result.stderr:
        raise SystemExit(1)
