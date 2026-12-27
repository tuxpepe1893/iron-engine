#!/usr/bin/env python3
"""Exercise tags, components, input and damage against an editor's bundled GodotSharp packages and native Nodes."""
import argparse
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[4] / "misc" / "iron"))
from engine_defaults import default_engine  # noqa: E402

parser = argparse.ArgumentParser()
parser.add_argument("--engine", default=default_engine(), type=Path)
args = parser.parse_args()
engine = args.engine.resolve()
with tempfile.TemporaryDirectory(prefix="iron-gameplay-") as directory:
    project = Path(directory) / "Game"
    env = dict(os.environ, NUGET_PACKAGES=str(Path(directory) / "packages"))
    subprocess.run(
        [
            engine, "--headless", "--cli", "project", "create", project,
            "--csharp", "--name", "Game", "--no-main-scene", "--no-git",
        ],
        cwd=directory,
        check=True,
        env=env,
        timeout=60,
    )
    csproj = project / "Game.csproj"
    csproj.write_text(csproj.read_text().replace("</Project>", "<PropertyGroup><IronGameplay>true</IronGameplay></PropertyGroup></Project>"))
    cases = ("tags", "components", "cloning", "hierarchy", "parenting", "destruction", "effects", "triggers", "pressing", "usables", "movement", "crouching", "bodytrace", "aim", "ladder", "swimming", "stairs", "platforms", "camera", "seating", "footsteps", "inventory", "replication", "persistence", "weapons", "secondary", "import", "prefab", "colliderimport", "modelimport", "visualimport", "surfaces", "actiongraph", "spriteimport", "postprocess", "terrainimport", "particles", "registry", "agentbench", "gridbench", "gridprefab", "clonebench", "planecollider", "mounts", "motionbench", "meshimport", "skins", "materialimport", "props", "soundpoint", "characterimport", "navimport", "contacts", "contacts2d", "rigimport", "geometryimport", "jointsimport", "jointadvanced", "textureimport", "queries", "lifecycle", "input", "damage", "blasts", "events", "trace2d", "modes", "delays")
    for case in cases:
        script = case.title() + "Test.cs"
        shutil.copyfile(Path(__file__).with_name(script), project / script)
        (project / f"{case}.tscn").write_text(
            f'[gd_scene format=3]\n[ext_resource type="Script" path="res://{script}" id="1"]\n'
            '[node name="Runtime" type="Node"]\nscript = ExtResource("1")\n'
        )
    subprocess.run(
        ["dotnet", "build", "Game.csproj", "--nologo", "-v:q"],
        cwd=project, env=env, check=True, timeout=300,
    )
    command = [engine, "--headless", "--audio-driver", "Dummy", "--path", project, "--fixed-fps", "60", "--quit-after", "120"]
    for case in cases:
        run = subprocess.run(
            [*command, f"res://{case}.tscn"], cwd=project, env=dict(env, IRON_CSHARP_HOT_RELOAD="0"), text=True,
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=90,
        )
        print(run.stdout, end="")
        if run.returncode or f"IRON_GAMEPLAY_{case.upper()}_PASS" not in run.stdout or "ERROR:" in run.stdout:
            raise SystemExit(f"{case} failed (engine exit {run.returncode})")
