#!/usr/bin/env python3
"""Check signed direct lighting through the native Light3D to Borealis bridge."""

import argparse
import tempfile
from pathlib import Path

from engine_defaults import default_engine
from run_borealis_render_test import PROJECT, read_png, run_engine

SCENE = """[gd_scene format=3]

[sub_resource type="QuadMesh" id="quad"]
size = Vector2(8, 4)

[sub_resource type="Environment" id="dark"]
background_mode = 1
ambient_light_source = 1
reflected_light_source = 1

[node name="Scene" type="Node3D"]

[node name="World" type="WorldEnvironment" parent="."]
environment = SubResource("dark")

[node name="Camera" type="Camera3D" parent="."]
position = Vector3(0, 0, 5)
projection = 1
size = 4

[node name="Panel" type="MeshInstance3D" parent="."]
mesh = SubResource("quad")

[node name="White" type="DirectionalLight3D" parent="."]
light_energy = 0.75

[node name="SubtractRed" type="DirectionalLight3D" parent="."]
light_negative = true
light_color = Color(1, 0, 0, 1)
light_energy = 0.5

[node name="SubtractGreen" type="OmniLight3D" parent="."]
position = Vector3(0, 0, 1)
light_negative = true
light_color = Color(0, 1, 0, 1)
light_energy = 0.5
omni_range = 2
"""


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="iron_signed_light_") as directory:
        project = Path(directory)
        (project / "project.iron").write_text(PROJECT)
        (project / "main.tscn").write_text(SCENE)
        code, output = run_engine(args.engine.resolve(), project, project / "light.png")
        frames = sorted(project.glob("light*.png"))
        if code or not frames or "ERROR:" in output:
            raise RuntimeError(output)
        width, height, pixels = read_png(frames[-1])
        outer = pixels[height // 2][width // 8]
        center = pixels[height // 2][width // 2]
        print(f"Outside the omni light {outer}, center {center}")
        if not (outer[0] + 35 < outer[2] and abs(outer[1] - outer[2]) <= 5
                and center[1] + 30 < outer[1] and abs(center[2] - outer[2]) <= 5
                and abs(center[0] - outer[0]) <= 5):
            raise RuntimeError(f"Unexpected subtractive lighting\n{output}")
    print("Borealis negative light test passed")


if __name__ == "__main__":
    main()
