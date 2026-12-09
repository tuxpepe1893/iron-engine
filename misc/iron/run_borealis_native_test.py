#!/usr/bin/env python3
"""Tests the native side of the Borealis 3D renderer (the frame pump and the compositor) without .NET or Vulkan.

Runs a throwaway project under Xvfb (or an existing display) with `--write-movie` and the fake backend of
drivers/borealis/borealis_test_backend.h, selected with IRON_BOREALIS_TEST_BACKEND, which returns a known image
(a gradient up to 2.0 in linear values, or a constant color). The captured frame is the composited result, so the checks
read real pixels: the tone mappers (linear, reinhard, filmic, ACES, AgX), exposure, white, adjustments, sRGB encoding and
the vertical orientation (also of an image stored bottom-up) are compared with values computed here from the formulas
of Godot's tone mappers. It also checks that the pump sent the scene (a mesh instance, a light, the camera matrices) and
that without any backend 3D draws nothing and exactly one warning is printed.

The real renderer is checked by misc/iron/run_borealis_render_test.py. Needs a debug/editor build (the test hook is
compiled into DEBUG_ENABLED builds) and Mesa llvmpipe or another GL driver.
"""

import argparse
import math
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
config/name="BorealisNativeTest"
run/main_scene="res://main.tscn"

[display]
window/size/viewport_width=640
window/size/viewport_height=360

[rendering]
renderer/rendering_method="gl_compatibility"
"""

SCENE = """[gd_scene load_steps=4 format=3]

{environment}

[sub_resource type="BoxMesh" id="box"]

[node name="Main" type="Node3D"]
{world_environment}
[node name="Sun" type="DirectionalLight3D" parent="."]
transform = Transform3D(1, 0, 0, 0, 0.7, 0.7, 0, -0.7, 0.7, 0, 5, 0)

[node name="Camera3D" type="Camera3D" parent="."]
transform = Transform3D(1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 5)
current = true

[node name="Box" type="MeshInstance3D" parent="."]
mesh = SubResource("box")
"""

WORLD_ENVIRONMENT = """
[node name="WorldEnvironment" type="WorldEnvironment" parent="."]
environment = SubResource("env")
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


# The tone mappers of Godot (servers/rendering/renderer_rd/shaders/effects/tonemap.glsl), written again here from the
# formulas so the shader of drivers/borealis/scene/borealis_composite.glsl is checked against an independent version.


def tm_reinhard(c, white):
    ws = white * white
    return [(ws * v + v * v) / (ws + ws * v) for v in c]


def tm_filmic(c, white):
    bias = 2.0
    a, b, cc, d, e, f = 0.22 * bias * bias, 0.30 * bias, 0.10, 0.20, 0.01, 0.30

    def curve(v):
        return ((v * (a * v + cc * b) + d * e) / (v * (a * v + b) + d * f)) - e / f

    return [curve(v) / curve(white) for v in c]


def mat_mul_row(c, m):
    """c * m for a GLSL mat3 built from three column vectors given as the rows of `m` (so result_i = dot(c, m[i]))."""
    return [sum(c[k] * m[i][k] for k in range(3)) for i in range(3)]


def tm_aces(c, white):
    bias = 1.8
    a, b, cc, d, e = 0.0245786, 0.000090537, 0.983729, 0.432951, 0.238081
    rgb_to_rrt = [
        [0.59719 * bias, 0.35458 * bias, 0.04823 * bias],
        [0.07600 * bias, 0.90834 * bias, 0.01566 * bias],
        [0.02840 * bias, 0.13383 * bias, 0.83777 * bias],
    ]
    odt_to_rgb = [[1.60475, -0.53108, -0.07367], [-0.10208, 1.10813, -0.00605], [-0.00327, -0.07276, 1.07602]]
    v = mat_mul_row(c, rgb_to_rrt)
    v = [(x * (x + a) - b) / (x * (cc * x + d) + e) for x in v]
    v = mat_mul_row(v, odt_to_rgb)
    w = white * bias
    wt = (w * (w + a) - b) / (w * (cc * w + d) + e)
    return [x / wt for x in v]


def mat_vec(m, v):
    return [sum(m[i][k] * v[k] for k in range(3)) for i in range(3)]


def tm_agx(c):
    srgb_to_rec2020 = [[0.6274, 0.3293, 0.0433], [0.0691, 0.9195, 0.0113], [0.0164, 0.0880, 0.8956]]
    rec2020_to_srgb = [[1.6605, -0.5876, -0.0728], [-0.1246, 1.1329, -0.0083], [-0.0182, -0.1006, 1.1187]]
    inset = [
        [0.856627153315983, 0.0951212405381588, 0.0482516061458583],
        [0.137318972929847, 0.761241990602591, 0.101439036467562],
        [0.11189821299995, 0.0767994186031903, 0.811302368396859],
    ]
    outset = [
        [1.1271005818144368, -0.11060664309660323, -0.016493938717834573],
        [-0.1413297634984383, 1.157823702216272, -0.016493938717834257],
        [-0.14132976349843826, -0.11060664309660294, 1.2519364065950405],
    ]
    min_ev, max_ev = -12.47393, 4.026069
    v = mat_vec(srgb_to_rec2020, c)
    v = mat_vec(inset, v)
    v = [math.log2(max(x, 1e-10)) for x in v]
    v = [min(max((x - min_ev) / (max_ev - min_ev), 0.0), 1.0) for x in v]

    def poly(x):
        x2 = x * x
        x4 = x2 * x2
        return 15.5 * x4 * x2 - 40.14 * x4 * x + 31.96 * x4 - 6.868 * x2 * x + 0.4298 * x2 + 0.1191 * x - 0.00232

    v = [poly(x) for x in v]
    v = mat_vec(outset, v)
    v = [max(0.0, x) ** 2.2 for x in v]
    v = mat_vec(rec2020_to_srgb, v)
    return [min(max(x, 0.0), 1.0) for x in v]


def srgb_encode(v):
    v = min(max(v, 0.0), 1.0)
    return 12.92 * v if v <= 0.0031308 else 1.055 * v ** (1 / 2.4) - 0.055


def brightness_to_linear(b):
    """RendererEnvironmentStorage::environment_set_adjustment scales the brightness with the sRGB transfer function."""
    return b / 12.92 if b < 0.04045 else ((b + 0.055) / 1.055) ** 2.4


def adjust(c, brightness, contrast, saturation):
    c = [v * brightness_to_linear(brightness) for v in c]
    c = [0.5 + (v - 0.5) * contrast for v in c]
    gray = sum(c) * 0.33333
    c = [gray + (v - gray) * saturation for v in c]
    return [min(max(v, 0.0), 1.0) for v in c]


def to_display(linear, mapper, exposure=1.0, white=1.0, adjustments=None):
    """What the compositor must output for a linear scene value: tone map, encode sRGB, adjust. 0..255 per channel."""
    c = [max(v, 0.0) * exposure for v in linear]
    # RendererEnvironmentStorage::environment_get_white (output max value 1): filmic, ACES and Reinhard use at least 1.
    white = max(white, 1.0)
    mappers = [lambda v, w: v, tm_reinhard, tm_filmic, tm_aces, lambda v, w: tm_agx(v)]
    c = mappers[mapper](c, white)
    c = [min(max(v, 0.0), 1.0) for v in c]
    if adjustments:
        c = adjust(c, *adjustments)
    c = [srgb_encode(v) for v in c]
    return [v * 255.0 for v in c]


def gradient(x, y):
    """The linear value of the test backend's gradient at pixel (x, y), y = 0 is the top row."""
    return [2.0 * x / (WIDTH - 1), y / (HEIGHT - 1), 0.25]


class Case:
    def __init__(self, name, backend, mapper=0, exposure=1.0, white=1.0, adjustments=None, environment=True, constant=None):
        self.name = name
        self.backend = backend
        self.mapper = mapper
        self.exposure = exposure
        self.white = white
        self.adjustments = adjustments
        self.environment = environment
        self.constant = constant

    def scene(self):
        if not self.environment:
            return SCENE.format(environment="", world_environment="")
        env = '[sub_resource type="Environment" id="env"]\n'
        env += f"tonemap_mode = {self.mapper}\ntonemap_exposure = {self.exposure}\ntonemap_white = {self.white}\n"
        if self.adjustments:
            b, c, s = self.adjustments
            env += f"adjustment_enabled = true\nadjustment_brightness = {b}\nadjustment_contrast = {c}\nadjustment_saturation = {s}\n"
        return SCENE.format(environment=env, world_environment=WORLD_ENVIRONMENT)

    def expected(self, x, y):
        linear = self.constant if self.constant else gradient(x, y)
        return to_display(linear, self.mapper, self.exposure, self.white, self.adjustments)


CASES = [
    Case("linear", "gradient"),
    Case("no environment", "gradient", environment=False),
    Case("linear exposure 0.5", "gradient", exposure=0.5),
    Case("reinhard", "gradient", mapper=1),
    Case("reinhard white 2", "gradient", mapper=1, white=2.0),
    Case("filmic", "gradient", mapper=2),
    Case("filmic exposure 0.8 white 1.5", "gradient", mapper=2, exposure=0.8, white=1.5),
    Case("aces", "gradient", mapper=3),
    Case("agx", "gradient", mapper=4),
    Case("adjustments", "gradient", adjustments=(1.2, 1.1, 0.5)),
    Case("bottom-up image", "gradient_bottom_up"),
    Case("constant", "constant:0.2,0.5,1.0", mapper=3, constant=[0.2, 0.5, 1.0]),
]

# Pixels checked: corners, edges and the middle.
XS = [0, 1, 160, 320, 479, 638, 639]
YS = [0, 1, 90, 180, 270, 358, 359]
TOLERANCE = 3


def run_engine(engine, project, out_png, backend, extra_env=None, rendering_driver="opengl3"):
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
        "20",
        "--fixed-fps",
        "30",
    ]
    if not os.environ.get("DISPLAY") and shutil.which("xvfb-run"):
        command = ["xvfb-run", "-a", "-s", "-screen 0 1280x720x24"] + command
    env = dict(os.environ)
    env.pop("IRON_BOREALIS_TEST_BACKEND", None)
    if backend:
        env["IRON_BOREALIS_TEST_BACKEND"] = backend
    else:
        # modules/mono registers the real renderer whenever .NET starts, so "no backend" needs a process without .NET.
        for name in [k for k in env if k.startswith("DOTNET_ROOT")]:
            del env[name]
        env["PATH"] = os.pathsep.join(d for d in env.get("PATH", "").split(os.pathsep) if not os.path.exists(os.path.join(d, "dotnet")))
    env.update(extra_env or {})
    result = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=300, env=env)
    return result.returncode, result.stdout


def run_case(engine, case, workdir, rendering_driver):
    project = workdir / case.name.replace(" ", "_")
    project.mkdir()
    (project / "project.iron").write_text(PROJECT)
    (project / "main.tscn").write_text(case.scene())
    frames = project / "frames"
    frames.mkdir()
    code, output = run_engine(engine, project, frames / "frame.png", case.backend, rendering_driver=rendering_driver)
    pngs = sorted(frames.glob("frame*.png"))
    return code, output, pngs


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=default_engine(DEFAULT_ENGINE), help="Iron Engine editor binary")
    parser.add_argument("--rendering-driver", default="opengl3", help="rendering driver (default: opengl3)")
    parser.add_argument("--case", action="append", help="only run the cases with this name (repeatable)")
    args = parser.parse_args()
    if not args.engine.exists():
        print(f"engine binary not found: {args.engine}", file=sys.stderr)
        return 2

    failures = []

    def expect(condition, message):
        print(("ok   " if condition else "FAIL ") + message)
        if not condition:
            failures.append(message)

    with tempfile.TemporaryDirectory(prefix="iron_borealis_native_") as tmp:
        workdir = Path(tmp)
        for case in CASES:
            if args.case and case.name not in args.case:
                continue
            print(f"--- {case.name}")
            code, output, pngs = run_case(args.engine, case, workdir, args.rendering_driver)
            expect(code == 0 and pngs, f"{case.name}: engine ran and wrote frames (exit {code}, {len(pngs)} frames)")
            if code != 0 or not pngs:
                print(output)
                continue
            width, height, rows = read_png(pngs[-1])
            expect((width, height) == (WIDTH, HEIGHT), f"{case.name}: frame is {WIDTH}x{HEIGHT} (got {width}x{height})")
            if (width, height) != (WIDTH, HEIGHT):
                continue
            worst, worst_at = 0.0, None
            for y in YS:
                for x in XS:
                    got = rows[y][x]
                    want = case.expected(x, y)
                    error = max(abs(got[i] - want[i]) for i in range(3))
                    if error > worst:
                        worst, worst_at = error, (x, y, got, [round(v, 1) for v in want])
            expect(worst <= TOLERANCE, f"{case.name}: pixels match the tone mapped gradient (worst error {worst:.1f}, {worst_at})")
            expect("BOREALIS_TEST initialize" in output, f"{case.name}: backend initialized")
            frame_lines = [l for l in output.splitlines() if l.startswith("BOREALIS_TEST frame")]
            expect(len(frame_lines) > 0, f"{case.name}: backend received frames")
            if frame_lines and case.name == "linear":
                line = frame_lines[-1]
                expect("size=640x360" in line, f"frame size: {line}")
                expect(sum("instances=1 " in l and "meshes=1 " in l for l in frame_lines) == 1, "the box instance and its mesh were sent once (the box has no material resource)")
                expect("visible=1 " in line, "the box is in the visible list of every frame")
                expect("lights=1" in line, "the sun was sent")
                expect("camera_world=16" in line and "camera_proj=16" in line, "camera matrices are 16 floats")
                expect("flipY=true" in line, "the engine renders upside down for the window")
                expect("textures=0 " in line, "textures array present")
            expect("BOREALIS_TEST shutdown" in output, f"{case.name}: backend shut down")

        # Without any backend: 3D draws nothing (a black or clear color frame) and one warning is printed.
        print("--- no backend")
        case = Case("no backend", None)
        code, output, pngs = run_case(args.engine, case, workdir, args.rendering_driver)
        expect(code == 0 and pngs, f"no backend: engine ran (exit {code})")
        expect(output.count("no 3D renderer backend is registered") == 1, "no backend: exactly one message")
        if pngs:
            _, _, rows = read_png(pngs[-1])
            colors = {rows[y][x] for y in range(0, HEIGHT, 8) for x in range(0, WIDTH, 8)}
            expect(len(colors) == 1, f"no backend: nothing is drawn ({len(colors)} distinct colors)")
        if failures:
            print(output)

    if failures:
        print(f"{len(failures)} check(s) failed", file=sys.stderr)
        return 1
    print("Borealis native test passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
