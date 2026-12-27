#!/usr/bin/env python3
"""Check real GPUParticles3D pixels using the Borealis editor, Xvfb and Mesa.

Run with no DISPLAY to use xvfb-run. Use --out DIR to keep the two checked
frames. Requires the same Vulkan ICD and managed files as run_borealis_render_test.py.
"""

import argparse
import shutil
import sys
import tempfile
from pathlib import Path

from engine_defaults import default_engine
from run_borealis_render_test import HEIGHT, PROJECT, WIDTH, read_png, run_engine

# Orthographic view, 40 pixels per world unit. Each emitter spawns one long-lived
# particle before its parent moves up by two units. The red and green draw passes
# make a cross with the green bar in front. Only local particles follow the rig.
SCENE = """[gd_scene load_steps=11 format=3]

[sub_resource type="Environment" id="dark"]
background_mode = 1
background_color = Color(0, 0, 0, 1)

[sub_resource type="StandardMaterial3D" id="red"]
shading_mode = 0
albedo_color = Color(1, 0, 0, 1)

[sub_resource type="StandardMaterial3D" id="green"]
shading_mode = 0
albedo_color = Color(0, 1, 0, 1)

[sub_resource type="StandardMaterial3D" id="blue"]
shading_mode = 0
albedo_color = Color(0, 0, 1, 1)

[sub_resource type="BoxMesh" id="horizontal"]
material = SubResource("red")
size = Vector3(1.2, 0.3, 0.2)

[sub_resource type="BoxMesh" id="vertical"]
material = SubResource("green")
size = Vector3(0.3, 1.2, 0.4)

[sub_resource type="BoxMesh" id="square"]
material = SubResource("blue")
size = Vector3(0.7, 0.7, 0.7)

[sub_resource type="ParticleProcessMaterial" id="drift"]
direction = Vector3(1, 0, 0)
spread = 0.0
initial_velocity_min = 2.0
initial_velocity_max = 2.0
gravity = Vector3(0, 0, 0)

[sub_resource type="Animation" id="move"]
length = 1.0
tracks/0/type = "position_3d"
tracks/0/path = NodePath("Rig")
tracks/0/interp = 1
tracks/0/loop_wrap = false
tracks/0/keys = PackedFloat32Array(0, 1, 0, 0, 0, 0.4, 1, 0, 0, 0, 0.6, 1, 0, 2, 0, 1, 1, 0, 2, 0)

[sub_resource type="AnimationLibrary" id="motion"]
_data = {&"move": SubResource("move")}

[node name="Main" type="Node3D"]

[node name="WorldEnvironment" type="WorldEnvironment" parent="."]
environment = SubResource("dark")

[node name="Camera" type="Camera3D" parent="."]
position = Vector3(0, 0, 8)
projection = 1
size = 9.0
current = true

[node name="Rig" type="Node3D" parent="."]

[node name="Local" type="GPUParticles3D" parent="Rig"]
position = Vector3(-3, 1, 0)
amount = 1
lifetime = 4.0
explosiveness = 1.0
fixed_fps = 30
use_fixed_seed = true
seed = 42
visibility_aabb = AABB(-8, -8, -8, 16, 16, 16)
local_coords = true
process_material = SubResource("drift")
draw_passes = 2
draw_pass_1 = SubResource("horizontal")
draw_pass_2 = SubResource("vertical")

[node name="Global" type="GPUParticles3D" parent="Rig"]
position = Vector3(-3, -2, 0)
amount = 1
lifetime = 4.0
explosiveness = 1.0
fixed_fps = 30
use_fixed_seed = true
seed = 43
visibility_aabb = AABB(-8, -8, -8, 16, 16, 16)
local_coords = false
process_material = SubResource("drift")
draw_pass_1 = SubResource("square")

[node name="AnimationPlayer" type="AnimationPlayer" parent="."]
libraries/rig = SubResource("motion")
autoplay = "rig/move"
"""


def measure(path):
    """Find strongly saturated pixels without depending on exact tone mapping."""
    width, height, rows = read_png(path)
    if (width, height) != (WIDTH, HEIGHT):
        raise ValueError(f"unexpected image dimensions {width}x{height}")
    points = {"red": [], "green": [], "blue": []}
    for y, row in enumerate(rows):
        for x, (r, g, b) in enumerate(row):
            if r > 80 and r > max(g, b) + 50:
                points["red"].append((x, y))
            elif g > 80 and g > max(r, b) + 50:
                points["green"].append((x, y))
            elif b > 80 and b > max(r, g) + 50:
                points["blue"].append((x, y))

    results = {}
    for color, pixels in points.items():
        if not pixels:
            print(f"{path.name} {color}: no pixels")
            continue
        xs, ys = zip(*pixels)
        x, y = sum(xs) / len(xs), sum(ys) / len(ys)
        w, h = max(xs) - min(xs) + 1, max(ys) - min(ys) + 1
        print(f"{path.name} {color}: {len(pixels)} pixels, center ({x:.1f}, {y:.1f}), size {w}x{h}")
        results[color] = (x, y, w, h, len(pixels))
    return results


def check(early, late):
    failures = []
    # Frames 7 and 25 (zero based), 30 fps. Allow the first emission to lag
    # by a few simulation ticks while still requiring the correct displacement.
    for color, (width, height) in {"red": (48, 12), "green": (12, 48), "blue": (28, 28)}.items():
        for label, image, expected_x, expected_y in (
            ("early", early, 220, 260 if color == "blue" else 140),
            ("late", late, 268, 260 if color == "blue" else 60),
        ):
            if color not in image:
                failures.append(f"{label} frame missing {color} draw pass")
                continue
            x, y, w, h, count = image[color]
            if abs(x - expected_x) > 12 or abs(y - expected_y) > 4:
                failures.append(f"{label} {color} expected near ({expected_x}, {expected_y})")
            if abs(w - width) > 5 or abs(h - height) > 5 or count < width * height * 0.5:
                failures.append(f"{label} {color} expected a filled {width}x{height} mesh")
        if color in early and color in late:
            dx = late[color][0] - early[color][0]
            dy = late[color][1] - early[color][1]
            if abs(dx - 48) > 6:
                failures.append(f"{color} particle drifted {dx:.1f}px instead of 48px")
            if abs(dy - (0 if color == "blue" else -80)) > 4:
                failures.append(f"{color} particle moved {dy:.1f}px vertically in the wrong coordinate space")
    return failures


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--rendering-driver", default="opengl3")
    parser.add_argument("--out", type=Path, help="directory to keep early.png and late.png")
    args = parser.parse_args()
    if not args.engine.is_file():
        parser.error(f"engine binary not found: {args.engine}")

    with tempfile.TemporaryDirectory(prefix="iron_borealis_particles_") as temp:
        project = Path(temp) / "project"
        frames = Path(temp) / "frames"
        project.mkdir()
        frames.mkdir()
        (project / "project.iron").write_text(PROJECT.replace("BorealisRenderTest", "BorealisParticlesTest"))
        (project / "main.tscn").write_text(SCENE)
        code, output = run_engine(args.engine.resolve(), project, frames / "frame.png", args.rendering_driver)
        pngs = sorted(frames.glob("frame*.png"))
        failures = []
        if code or len(pngs) < 26:
            failures.append(f"engine exit {code}, wrote {len(pngs)} frames")
        else:
            if args.out:
                args.out.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(pngs[7], args.out / "early.png")
                shutil.copyfile(pngs[25], args.out / "late.png")
            failures.extend(check(measure(pngs[7]), measure(pngs[25])))
        if "ERROR:" in output or "Borealis: no 3D renderer" in output:
            failures.append("engine errors or missing Borealis renderer")
        if failures:
            print(output)
            for failure in failures:
                print(f"FAIL {failure}", file=sys.stderr)
            return 1
    print("Borealis GPUParticles3D render test passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
