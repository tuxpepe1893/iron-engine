#!/usr/bin/env python3
"""Check GPUParticles2D canvas SDF collisions in a real movie frame under Xvfb."""

import argparse
import shutil
import sys
import tempfile
from pathlib import Path

from engine_defaults import default_engine
from run_borealis_render_test import HEIGHT, PROJECT, WIDTH, read_png, run_engine

# Four particle centers are six pixels above an occluder with a 12 px collision
# radius. Only the left occluder contributes to the SDF. The fifth particle is
# well clear of the active polygon. Red marks an incorrect collision response.
SCENE = """[gd_scene load_steps=6 format=3]

[sub_resource type="Gradient" id="white"]
colors = PackedColorArray(1, 1, 1, 1, 1, 1, 1, 1)

[sub_resource type="GradientTexture2D" id="sprite"]
gradient = SubResource("white")
width = 24
height = 24

[sub_resource type="Shader" id="probe"]
code = "shader_type particles;
void start() {
    TRANSFORM = EMISSION_TRANSFORM;
    VELOCITY = vec3(0.0);
}
void process() {
    bool valid = COLLISION_NORMAL.y < -0.8 && COLLISION_DEPTH > 1.0 && COLLISION_DEPTH < 12.0;
    COLOR = !COLLIDED ? vec4(0.0, 0.0, 1.0, 1.0)
        : (valid ? vec4(0.0, 1.0, 0.0, 1.0) : vec4(1.0, 0.0, 0.0, 1.0));
}
"

[sub_resource type="ShaderMaterial" id="material"]
shader = SubResource("probe")

[sub_resource type="OccluderPolygon2D" id="rectangle"]
polygon = PackedVector2Array(-100, 0, 100, 0, 100, 80, -100, 80)

[node name="Main" type="Node2D"]

[node name="Solid" type="LightOccluder2D" parent="."]
position = Vector2(160, 180)
occluder = SubResource("rectangle")
sdf_collision = true

[node name="Disabled" type="LightOccluder2D" parent="."]
position = Vector2(480, 180)
occluder = SubResource("rectangle")
sdf_collision = false
"""

PROBES = (
    ("Local", 120, 174, True, True),
    ("World", 200, 174, False, True),
    ("DisabledLocal", 440, 174, True, False),
    ("DisabledWorld", 520, 174, False, False),
    ("Above", 160, 100, True, False),
)


def scene():
    nodes = [SCENE]
    for name, x, y, local, _ in PROBES:
        nodes.append(f"""
[node name="{name}" type="GPUParticles2D" parent="."]
position = Vector2({x}, {y})
amount = 1
lifetime = 4.0
fixed_fps = 30
local_coords = {str(local).lower()}
collision_base_size = 1.0
process_material = SubResource("material")
texture = SubResource("sprite")
""")
    return "".join(nodes)


def check(path):
    width, height, rows = read_png(path)
    if (width, height) != (WIDTH, HEIGHT):
        return [f"unexpected image dimensions {width}x{height}"]
    failures = []
    for name, x, y, _, contact in PROBES:
        channel = 1 if contact else 2
        expected = "green" if contact else "blue"
        matches = sum(
            pixel[channel] > 150 and max(pixel[0], pixel[3 - channel]) < 80
            for row in rows[y - 8 : y + 8]
            for pixel in row[x - 8 : x + 8]
        )
        print(f"{name}: {matches}/256 {expected} pixels at ({x}, {y}), center {rows[y][x]}")
        if matches < 240:
            failures.append(f"{name} expected {expected} at ({x}, {y})")
    return failures


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--rendering-driver", default="opengl3")
    parser.add_argument("--out", type=Path, help="keep the checked frame at this PNG path")
    args = parser.parse_args()
    if not args.engine.is_file():
        parser.error(f"editor not found: {args.engine}")
    with tempfile.TemporaryDirectory(prefix="iron_particle_sdf_") as temp:
        project = Path(temp) / "project"
        project.mkdir()
        (project / "project.iron").write_text(PROJECT.replace("BorealisRenderTest", "CanvasParticleSDF"))
        (project / "main.tscn").write_text(scene())
        code, output = run_engine(args.engine.resolve(), project, Path(temp) / "frame.png", args.rendering_driver)
        frames = sorted(Path(temp).glob("frame*.png"))
        if code or not frames or "ERROR:" in output:
            print(output)
            print(f"FAIL editor exit {code}, wrote {len(frames)} frames", file=sys.stderr)
            return 1
        if args.out:
            shutil.copyfile(frames[-1], args.out)
        failures = check(frames[-1])
        if failures:
            print(output)
            for failure in failures:
                print(f"FAIL {failure}", file=sys.stderr)
            return 1
    print("Canvas GPUParticles2D SDF collision test passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
