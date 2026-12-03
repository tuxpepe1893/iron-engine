#!/usr/bin/env python3
"""Build and run the C# Redot feature and animated-import regression project."""

import argparse
import os
import shutil
import subprocess
import tempfile
import xml.sax.saxutils
from pathlib import Path

from engine_defaults import default_engine

ROOT = Path(__file__).resolve().parents[2]
PROJECT = ROOT / "misc/iron/redot"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine(ROOT / "bin/iron.macos.editor.dev.arm64.mono"))
    args = parser.parse_args()
    engine = args.engine.resolve()
    fixtures = PROJECT / "fixtures"
    fixtures.mkdir(exist_ok=True)
    types = {"image_frames": "ImageFrames", "sprite_frames": "SpriteFrames", "animated_texture": "AnimatedTexture"}
    for importer, resource_type in types.items():
        for extension in ("gif", "apng", "webp"):
            name = f"{importer}.{extension}"
            shutil.copyfile(ROOT / f"tests/data/image_frames/icon.{extension}", fixtures / name)
            shutil.copyfile(ROOT / f"tests/data/image_frames/icon.{extension}", fixtures / f"raw_{extension}.bin")
            (fixtures / (name + ".import")).write_text(
                f'[remap]\nimporter="{importer}"\ntype="{resource_type}"\n'
                f'[deps]\nsource_file="res://fixtures/{name}"\n[params]\n'
            )
    feed = xml.sax.saxutils.escape(str(engine.parent / "GodotSharp/Tools/nupkgs"), {'"': "&quot;"})
    (PROJECT / "NuGet.Config").write_text(
        f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/>'
        '<add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
    )
    with tempfile.TemporaryDirectory(prefix="iron-redot-nuget-") as packages:
        env = {**os.environ, "NUGET_PACKAGES": packages}
        subprocess.run(["dotnet", "build", str(PROJECT / "IronRedot.csproj")], env=env, check=True)
        for command in (
            [str(engine), "--headless", "--editor", "--path", str(PROJECT), "--import"],
            [str(engine), "--headless", "--path", str(PROJECT)],
        ):
            result = subprocess.run(command, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=120)
            print(result.stdout, flush=True)
            assert result.returncode == 0, command
            assert not any(
                marker in result.stdout for marker in ("ERROR:", "WARNING:", "leaked", "not have been freed")
            ), command
        assert "IRON_REDOT_PASS:" in result.stdout, "Missing completion marker"


if __name__ == "__main__":
    main()
