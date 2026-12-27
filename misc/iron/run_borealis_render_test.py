#!/usr/bin/env python3
"""Renders a known 3D scene with the Borealis renderer and checks the pixels.

Writes a throwaway project (procedural sky, gray floor, a red box, a green metal sphere, a blue box and a
shadow casting sun), runs it headless under Xvfb with `--rendering-driver <driver> --write-movie` (default
driver opengl3), decodes the last captured frame and asserts that the image is not uniform and that the sky, the floor, the three objects
and the cast shadow have the expected colors. It catches regressions of the whole Borealis path (RasterizerSceneBorealis,
the mono hook, Iron.Borealis, the compositor) that no doctest covers. The thresholds were set from a reference render of
this scene made before Borealis replaced the earlier renderer, and widened where Borealis legitimately differs (see check()).

Needs xvfb-run (Mesa llvmpipe) and a Vulkan ICD for Borealis (lavapipe: VK_ICD_FILENAMES is defaulted below), and an
engine with bin/GodotSharp/Borealis laid out by build_assemblies.py. The engine output must show that Borealis was
registered and no Borealis errors. The engine free harness is drivers/borealis/tests/Iron.Borealis.Harness.

Other drivers: `--rendering-driver vulkan --env LIBGL_ALWAYS_SOFTWARE=1 --expect-output "Vulkan (Zink)"` renders
through Mesa Zink on lavapipe. LIBGL_ALWAYS_SOFTWARE=1 is required under Xvfb: without it Mesa silently selects its swrast
driver (every time, not a race), the engine falls back to OpenGL 3 with "Mesa did not select Zink (EGL driver swrast)" and
this test fails with a hint. `--env KEY=VALUE` (repeatable) adds environment variables for the engine and
`--expect-output SUBSTRING` (repeatable) requires the engine output to contain the text.
"""

import argparse
import os
import shutil
import struct
import subprocess
import sys
import tempfile
import zlib
from pathlib import Path

from engine_defaults import default_engine

ROOT = Path(__file__).resolve().parents[2]
DEFAULT_ENGINE = ROOT / "bin" / "iron.linuxbsd.editor.x86_64.llvm.mono"
WIDTH, HEIGHT = 640, 360

PROJECT = """config_version=5

[application]
config/name="BorealisRenderTest"
run/main_scene="res://main.tscn"

[display]
window/size/viewport_width=640
window/size/viewport_height=360

[rendering]
renderer/rendering_method="gl_compatibility"
"""

SCENE = """[gd_scene load_steps=14 format=3]

[sub_resource type="ProceduralSkyMaterial" id="sky_mat"]

[sub_resource type="Sky" id="sky"]
sky_material = SubResource("sky_mat")

[sub_resource type="Environment" id="env"]
background_mode = 2
sky = SubResource("sky")
ambient_light_source = 3

[sub_resource type="BoxMesh" id="box"]

[sub_resource type="SphereMesh" id="sphere"]

[sub_resource type="PlaneMesh" id="plane"]
size = Vector2(20, 20)

[sub_resource type="StandardMaterial3D" id="red"]
albedo_color = Color(0.9, 0.15, 0.1, 1)

[sub_resource type="StandardMaterial3D" id="green"]
albedo_color = Color(0.2, 0.8, 0.2, 1)
metallic = 0.5
roughness = 0.3

[sub_resource type="StandardMaterial3D" id="blue"]
albedo_color = Color(0.2, 0.3, 0.9, 1)

[sub_resource type="StandardMaterial3D" id="gray"]
albedo_color = Color(0.7, 0.7, 0.7, 1)

[node name="Main" type="Node3D"]

[node name="WorldEnvironment" type="WorldEnvironment" parent="."]
environment = SubResource("env")

[node name="Sun" type="DirectionalLight3D" parent="."]
transform = Transform3D(0.866, -0.25, 0.433, 0, 0.866, 0.5, -0.5, -0.433, 0.75, 0, 5, 0)
shadow_enabled = true

[node name="Camera3D" type="Camera3D" parent="."]
transform = Transform3D(1, 0, 0, 0, 0.9, 0.436, 0, -0.436, 0.9, 0, 4, 7)
current = true

[node name="Floor" type="MeshInstance3D" parent="."]
mesh = SubResource("plane")
surface_material_override/0 = SubResource("gray")

[node name="Box" type="MeshInstance3D" parent="."]
transform = Transform3D(1, 0, 0, 0, 1, 0, 0, 0, 1, -2, 0.5, 0)
mesh = SubResource("box")
surface_material_override/0 = SubResource("red")

[node name="Sphere" type="MeshInstance3D" parent="."]
transform = Transform3D(1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0.5, 0)
mesh = SubResource("sphere")
surface_material_override/0 = SubResource("green")

[node name="Box2" type="MeshInstance3D" parent="."]
transform = Transform3D(1, 0, 0, 0, 1, 0, 0, 0, 1, 2, 0.5, -1)
mesh = SubResource("box")
surface_material_override/0 = SubResource("blue")
"""


def read_png(path):
    """Decodes an 8 bit, non interlaced RGB or RGBA PNG into (width, height, rows of RGB tuples)."""
    data = path.read_bytes()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError("not a PNG file")
    pos, idat, header = 8, b"", None
    while pos < len(data):
        length, kind = struct.unpack(">I4s", data[pos : pos + 8])
        chunk = data[pos + 8 : pos + 8 + length]
        pos += 12 + length
        if kind == b"IHDR":
            header = struct.unpack(">IIBBBBB", chunk)
        elif kind == b"IDAT":
            idat += chunk
    width, height, depth, color_type, _, _, interlace = header
    if depth != 8 or color_type not in (2, 6) or interlace:
        raise ValueError(f"unsupported PNG format {header!r}")
    bpp = 3 if color_type == 2 else 4
    raw = zlib.decompress(idat)
    stride = width * bpp
    rows, prev = [], bytearray(stride)
    for y in range(height):
        start = y * (stride + 1)
        filter_type = raw[start]
        line = bytearray(raw[start + 1 : start + 1 + stride])
        for i in range(stride):
            left = line[i - bpp] if i >= bpp else 0
            up = prev[i]
            upleft = prev[i - bpp] if i >= bpp else 0
            if filter_type == 1:
                line[i] = (line[i] + left) & 255
            elif filter_type == 2:
                line[i] = (line[i] + up) & 255
            elif filter_type == 3:
                line[i] = (line[i] + ((left + up) >> 1)) & 255
            elif filter_type == 4:
                p = left + up - upleft
                pa, pb, pc = abs(p - left), abs(p - up), abs(p - upleft)
                pred = left if pa <= pb and pa <= pc else (up if pb <= pc else upleft)
                line[i] = (line[i] + pred) & 255
        rows.append([tuple(line[x * bpp : x * bpp + 3]) for x in range(width)])
        prev = line
    return width, height, rows


def write_project(project, extra_rendering_settings=""):
    """Writes the test project into the (existing) directory `project`."""
    (project / "project.iron").write_text(PROJECT + extra_rendering_settings)
    (project / "main.tscn").write_text(SCENE)


def run_engine(engine, project, out_png, rendering_driver="opengl3", env=None, extra_args=(), frame_count=30):
    """Runs the project and returns (exit code, combined output). `env` maps names to values and is merged
    over os.environ; a value of None removes the variable. `rendering_driver` None omits the command line option."""
    command = [str(engine)]
    if rendering_driver:
        command += ["--rendering-driver", rendering_driver]
    command += [
        "--audio-driver",
        "Dummy",
        "--path",
        str(project),
        "--write-movie",
        str(out_png),
        "--quit-after",
        str(frame_count),
        "--fixed-fps",
        "30",
    ] + list(extra_args)
    if not os.environ.get("DISPLAY") and shutil.which("xvfb-run"):
        command = ["xvfb-run", "-a", "-s", "-screen 0 1280x720x24"] + command
    full_env = dict(os.environ)
    for key, value in (env or {}).items():
        if value is None:
            full_env.pop(key, None)
        else:
            full_env[key] = value
    result = subprocess.run(
        command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=300, env=full_env
    )
    return result.returncode, result.stdout


def check(frame_path):
    width, height, rows = read_png(frame_path)
    failures = []

    def expect(condition, message):
        print(("ok   " if condition else "FAIL ") + message)
        if not condition:
            failures.append(message)

    def px(x, y):
        return rows[y][x]

    expect((width, height) == (WIDTH, HEIGHT), f"frame is {WIDTH}x{HEIGHT} (got {width}x{height})")
    if (width, height) != (WIDTH, HEIGHT):
        return failures
    colors = {px(x, y) for y in range(0, height, 4) for x in range(0, width, 4)}
    expect(len(colors) > 100, f"image is not uniform ({len(colors)} distinct colors sampled)")

    sky = px(320, 20)
    expect(sky[2] > sky[0] + 8 and sky[0] > 90, f"sky is a bright bluish gradient {sky!r}")
    ground = px(60, 150)
    expect(max(ground) < 90 and ground[0] >= ground[2], f"sky below the horizon is dark and warm {ground!r}")
    floor = px(320, 300)
    expect(max(floor) - min(floor) < 30 and 110 < sum(floor) / 3 < 200, f"floor is lit gray {floor!r}")
    red, blue, green = px(258, 185), px(375, 172), px(320, 182)
    expect(red[0] > 150 and red[1] < 100 and red[2] < 100, f"red box {red!r}")
    expect(blue[2] > 150 and blue[0] < 100 and blue[1] < 120, f"blue box {blue!r}")
    expect(green[1] > 150 and green[0] < 140 and green[2] < 140, f"green sphere {green!r}")

    floor_sum = sum(floor)
    shadow = 0
    for y in range(150, 230):
        for x in range(200, 440):
            p = px(x, y)
            if max(p) - min(p) < 30 and sum(p) < 0.9 * floor_sum:
                shadow += 1
    expect(shadow > 200, f"shadows darken the floor next to the objects ({shadow} shadow pixels)")
    return failures


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument(
        "--engine",
        type=Path,
        default=default_engine(DEFAULT_ENGINE),
        help="Iron Engine editor binary (default: $IRON_ENGINE, else the newest bin/ build)",
    )
    parser.add_argument("--out", type=Path, help="copy the checked frame to this PNG file")
    parser.add_argument(
        "--rendering-driver", default="opengl3", help="rendering driver passed to the engine (default: opengl3)"
    )
    parser.add_argument(
        "--env",
        action="append",
        default=[],
        metavar="KEY=VALUE",
        help="environment variable for the engine (repeatable)",
    )
    parser.add_argument(
        "--expect-output",
        action="append",
        default=[],
        metavar="SUBSTRING",
        help="the engine output must contain this text (repeatable)",
    )
    parser.add_argument(
        "--reject-output",
        action="append",
        default=[],
        metavar="SUBSTRING",
        help="the engine output must not contain this text (repeatable), e.g. 'run-time shader compile' for a build that precompiled its shaders",
    )
    args = parser.parse_args()
    env = {}
    for item in args.env:
        if "=" not in item:
            parser.error(f"--env expects KEY=VALUE, got {item!r}")
        key, value = item.split("=", 1)
        env[key] = value
    if not args.engine.exists():
        print(f"engine binary not found: {args.engine}", file=sys.stderr)
        return 2
    with tempfile.TemporaryDirectory(prefix="iron_borealis_render_") as tmp:
        project = Path(tmp) / "project"
        project.mkdir()
        write_project(project)
        frames = Path(tmp) / "frames"
        frames.mkdir()
        code, output = run_engine(args.engine, project, frames / "frame.png", args.rendering_driver, env)
        pngs = sorted(frames.glob("frame*.png"))
        if code != 0 or not pngs:
            print(output)
            print(f"engine exited with {code} and wrote {len(pngs)} frames", file=sys.stderr)
            return 1
        if args.out:
            shutil.copyfile(pngs[-1], args.out)
        failures = check(pngs[-1])
        for text in args.expect_output:
            found = text in output
            print(("ok   " if found else "FAIL ") + f"engine output contains {text!r}")
            if not found:
                failures.append(f"engine output is missing {text!r}")
        for text in args.reject_output:
            absent = text not in output
            print(("ok   " if absent else "FAIL ") + f"engine output does not contain {text!r}")
            if not absent:
                failures.append(f"engine output contains {text!r}")
        errors = [line for line in output.splitlines() if line.startswith("ERROR:") or "Borealis: no 3D renderer" in line]
        expect_no_errors = not errors
        print(("ok   " if expect_no_errors else "FAIL ") + "engine output has no errors and Borealis was registered")
        if errors:
            failures.append("engine output has errors: " + "; ".join(errors[:3]))
        if failures:
            print(output)
            if "Mesa did not select Zink" in output:
                print(
                    "hint: the vulkan driver fell back to OpenGL because Mesa picked its swrast driver instead of Zink. "
                    "Under Xvfb (xvfb-run) Mesa selects Zink only with LIBGL_ALWAYS_SOFTWARE=1: pass "
                    "--env LIBGL_ALWAYS_SOFTWARE=1 (the engine never sets it).",
                    file=sys.stderr,
                )
    if failures:
        print(f"{len(failures)} check(s) failed", file=sys.stderr)
        return 1
    print("Borealis render test passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
