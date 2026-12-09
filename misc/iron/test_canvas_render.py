#!/usr/bin/env python3
"""Checks the pixels of the GLES3 2D canvas path on the `opengl3` and `vulkan` (Mesa Zink) rendering drivers.

The `vulkan` and `metal` drivers are GL ES 3 contexts, so everything the canvas renderer draws must come out the
same through them. This script writes a throwaway project whose scene has known content at known positions,
renders one frame per driver under Xvfb (`--write-movie`, like run_borealis_render_test.py) and asserts colors at
chosen pixels:

  * a ColorRect with `modulate`, a Sprite2D with a generated 4 quadrant PNG (nearest filter), a Polygon2D,
    a Line2D, a CanvasItem ShaderMaterial (UV gradient) and a TileMapLayer with a generated 2 tile atlas, all
    drawn through a Camera2D with zoom 2 (screen position = 2 x world position),
  * a PointLight2D under a CanvasModulate in its own CanvasLayer (lit center, dark unlit corner),
  * a Label with a black backdrop in another CanvasLayer (the area contains text pixels),
  * the vulkan frame equals the opengl3 frame within a small tolerance.

It then proves that the checks can fail: it changes a colour, a position and the label text in a scratch copy of the
project, renders that on opengl3 and requires exactly the matching checks to fail.

    misc/iron/test_canvas_render.py --engine bin/iron.linuxbsd.editor.x86_64.mono

The vulkan-equals-opengl3 tolerances are meant for GPU drivers. On this kind of machine (Mesa llvmpipe for opengl3,
lavapipe + Zink for vulkan) both software rasterisers produce byte-identical frames, so the tolerance is not exercised
here; it has not been run on hardware.

Needs xvfb-run (or a display). The vulkan part is skipped when the lavapipe ICD manifest is missing, like the
child environment check of test_rendering_drivers.py; with the ICD present, a vulkan run that does not use Zink fails.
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

sys.path.insert(0, str(Path(__file__).resolve().parent))
import run_borealis_render_test as render3d  # noqa: E402
from engine_defaults import default_engine  # noqa: E402

SOFTWARE = {"LIBGL_ALWAYS_SOFTWARE": "1"}
ZINK_TEXT = "Vulkan (Zink)"
FALLBACK_TEXT = "Switching to OpenGL 3"
ICD_MANIFEST = Path("/usr/share/vulkan/icd.d/lvp_icd.json")

WIDTH, HEIGHT = 640, 360
CLEAR = (26, 26, 38)  # rendering/environment/defaults/default_clear_color below, as 8 bit.
RED, GREEN, BLUE, WHITE = (230, 30, 30), (30, 200, 30), (30, 30, 230), (240, 240, 240)
CYAN, ORANGE = (0, 200, 220), (240, 130, 0)

PROJECT = """config_version=5

[application]
config/name="CanvasRenderTest"
run/main_scene="res://main.tscn"

[display]
window/size/viewport_width=640
window/size/viewport_height=360

[rendering]
renderer/rendering_method="gl_compatibility"
environment/defaults/default_clear_color=Color(0.1, 0.1, 0.15, 1)
"""


def tile_map_data(cells):
    """TileMapLayer.tile_map_data (format 0): little endian uint16 x, y, source, atlas x, atlas y, alternative."""
    data = struct.pack("<H", 0)
    for x, y, atlas_x, atlas_y in cells:
        data += struct.pack("<6H", x, y, 0, atlas_x, atlas_y, 0)
    return "PackedByteArray({})".format(", ".join(str(b) for b in data))


# Screen position = 2 x world position (Camera2D at the center of the 320x180 world, zoom 2).
SCENE = """[gd_scene load_steps=14 format=3]

[ext_resource type="Texture2D" path="res://sprite.png" id="sprite"]
[ext_resource type="Texture2D" path="res://tiles.png" id="tiles"]

[sub_resource type="Shader" id="uv_shader"]
code = "shader_type canvas_item;
void fragment() {
	COLOR = vec4(UV.x, 0.5, 1.0 - UV.x, 1.0);
}
"

[sub_resource type="ShaderMaterial" id="uv_material"]
shader = SubResource("uv_shader")

[sub_resource type="TileSetAtlasSource" id="atlas"]
texture = ExtResource("tiles")
texture_region_size = Vector2i(16, 16)
0:0/0 = 0
1:0/0 = 0

[sub_resource type="TileSet" id="tileset"]
tile_size = Vector2i(16, 16)
sources/0 = SubResource("atlas")

[sub_resource type="Gradient" id="light_gradient"]
offsets = PackedFloat32Array(0, 1)
colors = PackedColorArray(1, 1, 1, 1, 0, 0, 0, 1)

[sub_resource type="GradientTexture2D" id="light_texture"]
gradient = SubResource("light_gradient")
width = 128
height = 128
fill = 1
fill_from = Vector2(0.5, 0.5)
fill_to = Vector2(1, 0.5)

[node name="Main" type="Node"]

[node name="Camera2D" type="Camera2D" parent="."]
position = Vector2(160, 90)
zoom = Vector2(2, 2)

[node name="World" type="Node2D" parent="."]

[node name="Modulated" type="ColorRect" parent="World"]
modulate = Color(1, 0.5, 0.25, 1)
offset_left = 10.0
offset_top = 10.0
offset_right = 60.0
offset_bottom = 50.0
color = Color(0.8, 0.8, 0.8, 1)

[node name="Sprite" type="Sprite2D" parent="World"]
texture_filter = 1
position = Vector2(80, 10)
scale = Vector2(4, 4)
texture = ExtResource("sprite")
centered = false

[node name="Polygon" type="Polygon2D" parent="World"]
color = Color(0.9, 0.9, 0.1, 1)
polygon = PackedVector2Array(120, 10, 150, 10, 120, 50)

[node name="Line" type="Line2D" parent="World"]
points = PackedVector2Array(10, 70, 150, 70)
width = 6.0
default_color = Color(1, 0, 1, 1)

[node name="Shader" type="ColorRect" parent="World"]
material = SubResource("uv_material")
offset_left = 170.0
offset_top = 10.0
offset_right = 210.0
offset_bottom = 50.0

[node name="Tiles" type="TileMapLayer" parent="World"]
position = Vector2(10, 110)
tile_map_data = @TILES@
tile_set = SubResource("tileset")

[node name="LightLayer" type="CanvasLayer" parent="."]
layer = 2

[node name="CanvasModulate" type="CanvasModulate" parent="LightLayer"]
color = Color(0.25, 0.25, 0.25, 1)

[node name="LitRect" type="ColorRect" parent="LightLayer"]
offset_left = 440.0
offset_top = 20.0
offset_right = 620.0
offset_bottom = 120.0
color = Color(0.8, 0.8, 0.8, 1)

[node name="PointLight2D" type="PointLight2D" parent="LightLayer"]
position = Vector2(530, 70)
range_layer_min = 2
range_layer_max = 2
texture = SubResource("light_texture")
texture_scale = 1.5

[node name="LabelLayer" type="CanvasLayer" parent="."]
layer = 3

[node name="LabelBackdrop" type="ColorRect" parent="LabelLayer"]
offset_left = 400.0
offset_top = 200.0
offset_right = 620.0
offset_bottom = 260.0
color = Color(0, 0, 0, 1)

[node name="Label" type="Label" parent="LabelLayer"]
offset_left = 410.0
offset_top = 210.0
offset_right = 610.0
offset_bottom = 250.0
theme_override_colors/font_color = Color(1, 1, 1, 1)
theme_override_font_sizes/font_size = 28
text = "Iron 2D 123"
"""

LABEL_RECT = (400, 200, 620, 260)


def png_bytes(width, height, pixels):
    """Encodes rows of RGB tuples as an 8 bit RGB PNG."""
    raw = b"".join(b"\x00" + b"".join(bytes(p) for p in row) for row in pixels)

    def chunk(kind, data):
        body = kind + data
        return struct.pack(">I", len(data)) + body + struct.pack(">I", zlib.crc32(body) & 0xFFFFFFFF)

    return (
        b"\x89PNG\r\n\x1a\n"
        + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
        + chunk(b"IDAT", zlib.compress(raw))
        + chunk(b"IEND", b"")
    )


def write_project(project):
    (project / "project.iron").write_text(PROJECT)
    quadrants = [[RED, GREEN], [BLUE, WHITE]]
    (project / "sprite.png").write_bytes(
        png_bytes(4, 4, [[quadrants[y // 2][x // 2] for x in range(4)] for y in range(4)])
    )
    (project / "tiles.png").write_bytes(
        png_bytes(32, 16, [[CYAN if x < 16 else ORANGE for x in range(32)] for _ in range(16)])
    )
    cells = [(0, 0, 0, 0), (1, 0, 1, 0), (0, 1, 1, 0)]
    (project / "main.tscn").write_text(SCENE.replace("@TILES@", tile_map_data(cells)))


def run(engine, command, env, timeout=300):
    full_env = dict(os.environ)
    for key, value in env.items():
        if value is None:
            full_env.pop(key, None)
        else:
            full_env[key] = value
    if not os.environ.get("DISPLAY") and shutil.which("xvfb-run"):
        command = ["xvfb-run", "-a", "-s", "-screen 0 1280x720x24"] + command
    result = subprocess.run(
        command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=timeout, env=full_env
    )
    return result.returncode, result.stdout


def import_project(engine, project):
    """Imports sprite.png and tiles.png (a project without .iron/imported cannot load them)."""
    return run(
        engine, [str(engine), "--headless", "--audio-driver", "Dummy", "--import", "--path", str(project), "--quit"], {}
    )


def render(engine, project, frames, driver):
    frames.mkdir(parents=True, exist_ok=True)
    code, output = render3d.run_engine(engine, project, frames / "frame.png", driver, SOFTWARE)
    pngs = sorted(frames.glob("frame*.png"))
    return code, output, (pngs[-1] if pngs else None)


class Checks:
    """Records named checks; `failed` holds the names of the failures."""

    def __init__(self, label, fail_word="FAIL"):
        self.label = label
        self.fail_word = fail_word
        self.failed = []
        self.total = 0

    def expect(self, name, ok, detail=""):
        self.total += 1
        print(
            ("ok   " if ok else self.fail_word + " ")
            + "[{}] {}{}".format(self.label, name, "" if ok else " - " + detail)
        )
        if not ok:
            self.failed.append(name)
        return ok

    def color(self, name, pixel, expected, tolerance=10):
        diff = max(abs(a - b) for a, b in zip(pixel[:3], expected))
        return self.expect(name, diff <= tolerance, f"pixel {tuple(pixel[:3])!r}, expected {expected!r} +-{tolerance}")


def check_image(label, rows, fail_word="FAIL"):
    """Asserts the content of the known scene; returns the Checks."""
    c = Checks(label, fail_word)
    px = lambda x, y: rows[y][x]  # noqa: E731
    c.expect(
        f"frame is {WIDTH}x{HEIGHT}",
        len(rows) == HEIGHT and len(rows[0]) == WIDTH,
        f"got {len(rows[0])}x{len(rows)}",
    )
    colors = {px(x, y) for y in range(0, HEIGHT, 4) for x in range(0, WIDTH, 4)}
    c.expect("image is not uniform", len(colors) > 8, f"{len(colors)} colors sampled")
    c.color("clear color between the items", px(5, 5), CLEAR, 4)

    # ColorRect (world 10..60 x 10..50 -> screen 20..120 x 20..100) with modulate (1, 0.5, 0.25) over 0.8 gray.
    c.color("ColorRect with modulate (center)", px(70, 60), (204, 102, 51))
    c.color("ColorRect just inside its top left corner", px(24, 24), (204, 102, 51))
    c.color("Camera2D zoom: just outside the ColorRect", px(16, 60), CLEAR, 4)
    c.color("Camera2D zoom: just below the ColorRect", px(70, 104), CLEAR, 4)

    # Sprite2D (4x4 texture, scale 4, world 80,10 -> screen 160..192 x 20..52, quadrants of 16 pixels).
    c.color("Sprite2D top left quadrant", px(168, 28), RED)
    c.color("Sprite2D top right quadrant", px(184, 28), GREEN)
    c.color("Sprite2D bottom left quadrant", px(168, 44), BLUE)
    c.color("Sprite2D bottom right quadrant", px(184, 44), WHITE)
    c.color("Sprite2D is not drawn left of its position", px(155, 36), CLEAR, 4)

    # Polygon2D triangle (120,10) (150,10) (120,50) -> screen (240,20) (300,20) (240,100).
    c.color("Polygon2D inside the triangle", px(255, 35), (230, 230, 26))
    c.color("Polygon2D outside the triangle (beyond the hypotenuse)", px(290, 90), CLEAR, 4)

    # Line2D from world (10,70) to (150,70), width 6 -> screen y 134..146, x 20..300.
    c.color("Line2D on the line", px(160, 140), (255, 0, 255))
    c.color("Line2D above the line", px(160, 126), CLEAR, 4)
    c.color("Line2D below the line", px(160, 154), CLEAR, 4)

    # Shader: COLOR = (UV.x, 0.5, 1 - UV.x) on the ColorRect at screen 340..420 x 20..100.
    left, right = px(348, 60), px(412, 60)
    c.color("ShaderMaterial near the left edge (UV.x 0.1)", left, (26, 128, 230), 12)
    c.color("ShaderMaterial near the right edge (UV.x 0.9)", right, (230, 128, 26), 12)

    # TileMapLayer at world (10,110): cell (0,0) cyan, (1,0) orange, (0,1) orange; 16 world = 32 screen pixels.
    c.color("TileMapLayer cell (0,0) from the atlas", px(36, 236), CYAN)
    c.color("TileMapLayer cell (1,0) from the atlas", px(68, 236), ORANGE)
    c.color("TileMapLayer cell (0,1) from the atlas", px(36, 268), ORANGE)
    c.color("TileMapLayer empty cell (1,1)", px(68, 268), CLEAR, 4)

    # PointLight2D radius 96 pixels at (530,70) over a 0.8 gray rect under a 0.25 CanvasModulate (unlit: 0.8 * 0.25).
    lit = px(530, 70)
    c.expect("PointLight2D lights the center of the rect", min(lit[:3]) > 200, f"pixel {tuple(lit[:3])!r}")
    c.color("CanvasModulate darkens the unlit corner", px(445, 25), (51, 51, 51), 14)
    mid = px(578, 70)
    c.expect(
        "PointLight2D falls off between the center and the corner",
        70 < sum(mid[:3]) / 3 < sum(lit[:3]) / 3 - 20,
        f"pixel {tuple(mid[:3])!r}",
    )

    # Label (white 28 pixel text on a black backdrop at screen 400..620 x 200..260).
    x0, y0, x1, y1 = LABEL_RECT
    c.color("Label backdrop", px(x0 + 2, y0 + 2), (0, 0, 0), 2)
    area = (x1 - x0) * (y1 - y0)
    text = sum(1 for y in range(y0, y1) for x in range(x0, x1) if sum(px(x, y)[:3]) > 384)
    c.expect(
        f"Label area contains text pixels ({text} bright pixels)",
        60 <= text <= area // 3,
        f"{text} bright pixels of {area}",
    )
    return c


def compare_images(label, a, b, max_mean=1.0, max_share=0.005, big=24):
    """The two frames must agree: mean absolute channel difference and share of pixels differing by more than `big`."""
    c = Checks(label)
    total = differing = 0
    summed = 0
    for row_a, row_b in zip(a, b):
        for pa, pb in zip(row_a, row_b):
            d = max(abs(pa[i] - pb[i]) for i in range(3))
            summed += sum(abs(pa[i] - pb[i]) for i in range(3))
            differing += d > big
            total += 1
    mean = summed / (total * 3)
    share = differing / total
    c.expect(f"mean channel difference {mean:.3f} <= {max_mean:.2f}", mean <= max_mean)
    c.expect(f"pixels differing by more than {big}: {share * 100:.4f}% <= {max_share * 100:.2f}%", share <= max_share)
    return c


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument(
        "--engine",
        type=Path,
        default=default_engine(render3d.DEFAULT_ENGINE),
        help="Iron Engine editor binary (default: $IRON_ENGINE, else the newest bin/ build)",
    )
    parser.add_argument("--keep", type=Path, help="copy the opengl3 and vulkan frames to this directory")
    args = parser.parse_args()
    engine = args.engine
    if not engine.exists():
        print(f"engine binary not found: {engine}", file=sys.stderr)
        return 2
    if not os.environ.get("DISPLAY") and not shutil.which("xvfb-run"):
        print("SKIP canvas render test: no DISPLAY and no xvfb-run")
        return 0

    all_checks = []
    with tempfile.TemporaryDirectory(prefix="iron_canvas_render_") as tmp:
        tmp = Path(tmp)
        project = tmp / "project"
        project.mkdir()
        write_project(project)
        code, output = import_project(engine, project)
        if code != 0 or not (project / ".iron" / "imported").is_dir():
            print(output[-3000:])
            print(f"FAIL project import (exit {code})")
            return 1

        images = {}
        drivers = ["opengl3"]
        if ICD_MANIFEST.exists():
            drivers.append("vulkan")
        else:
            print(f"SKIP vulkan: {ICD_MANIFEST} is missing (no Mesa lavapipe ICD, Zink cannot start)")
        for driver in drivers:
            code, output, frame = render(engine, project, tmp / ("frames_" + driver), driver)
            c = Checks(driver)
            all_checks.append(c)
            c.expect("renders (exit 0 and a frame)", code == 0 and frame is not None, f"exit {code}\n{output[-3000:]}")
            if driver == "vulkan":
                c.expect(
                    "log names the Zink backend", ZINK_TEXT in output and FALLBACK_TEXT not in output, output[-3000:]
                )
            else:
                c.expect("opengl3 does not use Zink", ZINK_TEXT not in output)
            if frame is None:
                continue
            width, height, rows = render3d.read_png(frame)
            if (width, height) != (WIDTH, HEIGHT):
                c.expect(f"frame is {WIDTH}x{HEIGHT}", False, f"got {width}x{height}")
                continue
            images[driver] = rows
            if args.keep:
                args.keep.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(frame, args.keep / (f"canvas_{driver}.png"))
            all_checks.append(check_image(driver, rows))

        if "vulkan" in images and "opengl3" in images:
            all_checks.append(compare_images("vulkan vs opengl3", images["vulkan"], images["opengl3"]))

        # The checks must be able to fail: change a colour, a position and the label text in a scratch copy.
        scratch = tmp / "scratch"
        shutil.copytree(project, scratch)
        scene = (scratch / "main.tscn").read_text()
        for old, new in (
            ("modulate = Color(1, 0.5, 0.25, 1)", "modulate = Color(1, 0.25, 0.5, 1)"),
            ("position = Vector2(80, 10)", "position = Vector2(100, 10)"),
            ('text = "Iron 2D 123"', 'text = ""'),
        ):
            if scene.count(old) != 1:
                print(f"FAIL mutation setup: {old!r} occurs {scene.count(old)} times in the scene")
                return 1
            scene = scene.replace(old, new)
        (scratch / "main.tscn").write_text(scene)
        code, output, frame = render(engine, scratch, tmp / "frames_scratch", "opengl3")
        c = Checks("mutated scratch copy")
        all_checks.append(c)
        if c.expect("renders (exit 0 and a frame)", code == 0 and frame is not None, output[-2000:]):
            # The mutated image's own failures are the point: run the checks but do not count them.
            failed = set(check_image("mutated", render3d.read_png(frame)[2], "DETECTED").failed)
            mutated = (
                "ColorRect with modulate (center)",
                "ColorRect just inside its top left corner",
                "Sprite2D top left quadrant",
                "Sprite2D top right quadrant",
                "Sprite2D bottom left quadrant",
                "Sprite2D bottom right quadrant",
            )
            label_check = {n for n in failed if n.startswith("Label area contains text pixels")}
            c.expect(
                "the changed colour fails its check",
                "ColorRect with modulate (center)" in failed,
                f"failed: {sorted(failed)}",
            )
            c.expect(
                "the moved sprite fails its check", "Sprite2D top left quadrant" in failed, f"failed: {sorted(failed)}"
            )
            c.expect("the removed label text fails its check", bool(label_check), f"failed: {sorted(failed)}")
            c.expect(
                "no check of an untouched element fails",
                failed - label_check <= set(mutated),
                f"failed: {sorted(failed)}",
            )

    total = sum(c.total for c in all_checks)
    failed = [(c.label, name) for c in all_checks for name in c.failed]
    print(f"{total - len(failed)} of {total} checks passed")
    for label, name in failed:
        print(f"FAILED [{label}] {name}")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
