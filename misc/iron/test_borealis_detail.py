#!/usr/bin/env python3
"""Render StandardMaterial3D detail layers through the native material bridge."""

import argparse
import tempfile
from pathlib import Path

from engine_defaults import default_engine
from run_borealis_render_test import PROJECT, read_png, run_engine

SCENE = """[gd_scene format=3]

[sub_resource type="Gradient" id="red"]
colors = PackedColorArray(1, 0, 0, 1, 1, 0, 0, 1)

[sub_resource type="GradientTexture2D" id="layer"]
gradient = SubResource("red")
width = 8
height = 8

[sub_resource type="QuadMesh" id="quad"]
size = Vector2(1.8, 1.8)
"""

NODES = """
[node name="Scene" type="Node3D"]

[node name="Camera" type="Camera3D" parent="."]
position = Vector3(0, 0, 5)
projection = 1
size = 4.5
"""


def scene():
    resources, nodes = SCENE, NODES
    for mode in range(4):
        resources += f"""
[sub_resource type="StandardMaterial3D" id="mode{mode}"]
shading_mode = 0
albedo_color = Color(1, 1, 1, 1)
detail_enabled = true
detail_blend_mode = {mode}
detail_albedo = SubResource("layer")
"""
        nodes += f"""
[node name="Mode{mode}" type="MeshInstance3D" parent="."]
position = Vector3({mode * 2 - 3}, 0, 0)
mesh = SubResource("quad")
material_override = SubResource("mode{mode}")
"""
    return resources + nodes


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="iron_detail_") as directory:
        project = Path(directory)
        (project / "project.iron").write_text(PROJECT)
        (project / "main.tscn").write_text(scene())
        code, output = run_engine(args.engine.resolve(), project, project / "frame.png")
        frames = sorted(project.glob("frame*.png"))
        if code or not frames or "ERROR:" in output:
            raise RuntimeError(output)
        width, height, pixels = read_png(frames[-1])
        # Red over white yields red, white, cyan and red in the four blend modes.
        for i, expected in enumerate(((1, 0, 0), (1, 1, 1), (0, 1, 1), (1, 0, 0))):
            sample = pixels[height // 2][width * (2 * i + 1) // 8][:3]
            print(f"Detail mode {i}: {sample}")
            if any(abs(value - 255 * target) > 30 for value, target in zip(sample, expected)):
                raise RuntimeError(f"Unexpected material colour in mode {i}\n{output}")
    print("Borealis material detail test passed")


if __name__ == "__main__":
    main()
