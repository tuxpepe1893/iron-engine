#!/usr/bin/env python3
"""Check long-line syntax rendering and horizontal scrolling in a real window."""

import argparse
import os
import shutil
import subprocess
import tempfile
from pathlib import Path
from xml.sax.saxutils import escape

from engine_defaults import default_engine

ROOT = Path(__file__).resolve().parents[2]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--timeout", type=int, default=30)
    args = parser.parse_args()
    engine = args.engine.resolve()
    with tempfile.TemporaryDirectory(prefix="iron-text-highlight-") as directory:
        project = Path(directory)
        shutil.copy2(ROOT / "misc/iron/tests/TextHighlightSmoke.cs", project)
        (project / "Test.csproj").write_text(
            '<Project Sdk="Godot.NET.Sdk/4.8.0-iron.0.2.0"><PropertyGroup><TargetFramework>net11.0</TargetFramework><EnableDynamicLoading>true</EnableDynamicLoading></PropertyGroup></Project>'
        )
        feed = escape(str(engine.parent / "GodotSharp/Tools/nupkgs"), {'"': "&quot;"})
        (project / "NuGet.Config").write_text(
            f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>'
        )
        (project / "project.iron").write_text(
            'config_version=5\n[application]\nconfig/name="Text highlight regression"\nrun/main_scene="res://Test.tscn"\n[dotnet]\nproject/assembly_name="Test"\n[rendering]\nrenderer/rendering_method="gl_compatibility"\n'
        )
        (project / "Test.tscn").write_text(
            '[gd_scene load_steps=2 format=3]\n[ext_resource type="Script" path="res://TextHighlightSmoke.cs" id="1"]\n[node name="Test" type="Node"]\nscript=ExtResource("1")\n'
        )
        env = {**os.environ, "NUGET_PACKAGES": str(project / "packages")}
        subprocess.run(["dotnet", "build", str(project / "Test.csproj"), "-v:q"], env=env, check=True)
        try:
            result = subprocess.run(
                [str(engine), "--path", str(project), "--background", "--audio-driver", "Dummy"],
                env=env,
                text=True,
                stdout=subprocess.PIPE,
                stderr=subprocess.STDOUT,
                timeout=args.timeout,
            )
        except subprocess.TimeoutExpired as error:
            print((error.stdout or b"").decode(errors="replace"), flush=True)
            raise
        print(result.stdout)
        if result.returncode or "IRON_TEXT_HIGHLIGHT_PASS" not in result.stdout or "ERROR:" in result.stdout:
            raise RuntimeError("Text highlighting rendering failed")


if __name__ == "__main__":
    main()
