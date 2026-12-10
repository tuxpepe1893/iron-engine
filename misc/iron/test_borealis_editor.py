#!/usr/bin/env python3
"""Opens the editor on a project with a 3D scene and checks that the 3D viewport is drawn by Borealis.

Starts a private Xvfb, writes a throwaway project (the scene of run_borealis_render_test.py: sky, floor, red box, green
metal sphere, blue box, sun with shadow), launches `<engine> --editor` with isolated user folders, waits until Borealis
has compiled its shaders and the viewport shows the scene, selects the red box by clicking it in the scene tree (X
test extension), takes a screenshot of the whole screen and asserts on its pixels:

  * the viewport shows the sky, the red box, the green sphere, the blue box and the cast shadows,
  * the editor grid is drawn on the floor (thin dark lines),
  * the selected box has the editor's yellow selection outline and the transform gizmo (red, green and blue arrows),
  * the editor's engine output contains no error, and Borealis has registered.

The editor window is 1600x900 by default (--screen), with the default editor layout. The test does not assume where the
3D viewport is: it finds the viewport's rectangle in the screenshot (find_viewport) and derives every sampled region from
it, so a different dock layout does not break it. The pixel-count thresholds were tuned on a 1000x705 viewport; they are
scaled down (never up) when the viewport has less area. The red box is selected by clicking it in the viewport. Needs Xvfb,
ImageMagick `import`, libX11 and libXtst, a Vulkan ICD for Borealis (lavapipe), `dotnet` in PATH (or DOTNET_ROOT) and an
engine with bin/GodotSharp/Borealis laid out by build_assemblies.py. The first start compiles the Borealis shaders on
llvmpipe/lavapipe, which takes about a minute.
"""

import argparse
import ctypes
import hashlib
import os
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

from engine_defaults import default_engine
from run_borealis_render_test import PROJECT, SCENE, read_png

DEFAULT_SCREEN = "1600x900"
# The viewport the thresholds below were tuned on: the drawing area of the 3D viewport in a 1600x900 editor with the default layout.
REFERENCE_VIEWPORT = (1000, 705)


def luma(pixel):
    return (pixel[0] * 299 + pixel[1] * 587 + pixel[2] * 114) // 1000


def longest_run(flags, max_gap):
    """(first, last) index of the longest stretch of True in `flags`, bridging gaps of up to max_gap False values; None if there is none."""
    best, start, last = None, None, None
    for i, flag in enumerate(flags):
        if not flag:
            continue
        if start is None or i - last > max_gap + 1:
            start = i
        last = i
        if best is None or last - start > best[1] - best[0]:
            best = (start, last)
    return best


def find_viewport(rows, step=4):
    """Finds the drawing area of the 3D viewport in a screenshot of the editor: (x0, y0, x1, y1), or None.

    The editor chrome is dark and flat; the viewport shows a lit sky and floor, so it is the widest band of columns and
    the tallest band of rows where most pixels are bright. Grid lines and dark spots are bridged.
    """
    height, width = len(rows), len(rows[0])
    bright = lambda pixel: luma(pixel) > 65  # the chrome is at most about 60, the darkest viewport pixels (the horizon band) about 77
    columns = [sum(1 for y in range(0, height, step) if bright(rows[y][x])) * step / height for x in range(0, width, step)]
    span = longest_run([c > 0.3 for c in columns], 3)
    if span is None:
        return None
    x0, x1 = span[0] * step, span[1] * step
    rows_bright = [sum(1 for x in range(x0, x1, step) if bright(rows[y][x])) * step / max(1, x1 - x0) for y in range(0, height, step)]
    span_y = longest_run([r > 0.5 for r in rows_bright], 12)
    if span_y is None:
        return None
    y0, y1 = span_y[0] * step, span_y[1] * step
    # Refine to pixels at the four edges: step by 1 while the edge line is still mostly bright.
    while x0 > 0 and sum(bright(rows[y][x0 - 1]) for y in range(y0, y1, step)) * step / (y1 - y0) > 0.5:
        x0 -= 1
    while x1 < width - 1 and sum(bright(rows[y][x1 + 1]) for y in range(y0, y1, step)) * step / (y1 - y0) > 0.5:
        x1 += 1
    if x1 - x0 < 200 or y1 - y0 < 150:
        return None
    return (x0, y0, x1, y1)


def write_editor_settings(config_home, settings):
    """Writes NAME=VALUE pairs (VALUE in the .tres syntax: true, false, a number, "text") into the editor settings of an isolated config folder."""
    folder = config_home / "iron"
    folder.mkdir(parents=True)
    lines = ["[gd_resource type=\"EditorSettings\" format=3]", "", "[resource]"] + [pair.replace("=", " = ", 1) for pair in settings]
    (folder / "editor_settings-4.tres").write_text("\n".join(lines) + "\n")


def start_xvfb(screen):
    """Starts Xvfb on a free display; returns (process, display name)."""
    read_end, write_end = os.pipe()
    process = subprocess.Popen(
        ["Xvfb", "-displayfd", str(write_end), "-screen", "0", f"{screen[0]}x{screen[1]}x24", "-nolisten", "tcp"],
        pass_fds=(write_end,),
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
    )
    os.close(write_end)
    display = os.read(read_end, 32).decode().strip()
    # read_end stays open: Xvfb writes to the pipe again and would die of SIGPIPE.
    process.display_pipe = read_end
    if not display:
        process.kill()
        raise RuntimeError("Xvfb did not start")
    return process, ":" + display


def red_box_center(rows, viewport):
    """The centroid of the red pixels of the viewport (the red box), or None."""
    x0, y0, x1, y1 = viewport
    points = [(x, y) for y in range(y0, y1, 2) for x in range(x0, x1, 2) if is_red(*rows[y][x])]
    if len(points) < 100:
        return None
    return (sum(p[0] for p in points) // len(points), sum(p[1] for p in points) // len(points))


def click(display, x, y):
    x11 = ctypes.CDLL("libX11.so.6")
    xtest = ctypes.CDLL("libXtst.so.6")
    x11.XOpenDisplay.restype = ctypes.c_void_p
    handle = ctypes.c_void_p(x11.XOpenDisplay(display.encode()))
    xtest.XTestFakeMotionEvent(handle, -1, x, y, 0)
    x11.XFlush(handle)
    time.sleep(0.3)
    for pressed in (1, 0):
        xtest.XTestFakeButtonEvent(handle, 1, pressed, 0)
        x11.XFlush(handle)
        time.sleep(0.1)
    time.sleep(0.3)
    x11.XCloseDisplay(handle)


def move_pointer(display, x, y):
    x11 = ctypes.CDLL("libX11.so.6")
    xtest = ctypes.CDLL("libXtst.so.6")
    x11.XOpenDisplay.restype = ctypes.c_void_p
    handle = ctypes.c_void_p(x11.XOpenDisplay(display.encode()))
    xtest.XTestFakeMotionEvent(handle, -1, x, y, 0)
    x11.XFlush(handle)
    x11.XCloseDisplay(handle)


def screenshot(display, path):
    subprocess.run(
        ["import", "-window", "root", "PNG24:" + str(path)],
        env=dict(os.environ, DISPLAY=display),
        check=True,
        timeout=60,
    )
    _, _, rows = read_png(path)
    return rows


def count(rows, region, predicate, step=1):
    x0, y0, x1, y1 = region
    return sum(1 for y in range(y0, y1, step) for x in range(x0, x1, step) if predicate(*rows[y][x]))


def is_red(r, g, b):
    return r > 150 and g < 90 and b < 90


def is_blue(r, g, b):
    return b > 150 and r < 90 and g < 110


def is_green(r, g, b):
    return g > 140 and r < 110 and b < 110


def is_yellow(r, g, b):
    return r > 200 and g > 180 and b < 90


def scale_for(viewport):
    """The factor of the pixel-count thresholds: the viewport's area over the reference's, at most 1."""
    x0, y0, x1, y1 = viewport
    return min(1.0, (x1 - x0) * (y1 - y0) / (REFERENCE_VIEWPORT[0] * REFERENCE_VIEWPORT[1]))


def scene_visible(rows, viewport):
    if viewport is None:
        return False
    need = 100 * scale_for(viewport)
    return all(count(rows, viewport, predicate, 4) > need for predicate in (is_red, is_blue, is_green))


def check(rows, viewport):
    failures = []

    def expect(condition, message):
        print(("ok   " if condition else "FAIL ") + message)
        if not condition:
            failures.append(message)

    x0, y0, x1, y1 = viewport
    w, h = x1 - x0, y1 - y0
    scale = scale_for(viewport)
    print(f"     viewport {viewport} ({w}x{h}), threshold scale {scale:.2f}")
    expect(scene_visible(rows, viewport), "the viewport shows the red box, the green sphere and the blue box")
    sky = rows[y0 + round(h * 0.04)][x0 + round(w * 0.6)]
    expect(sky[2] > 100 and sky[0] > 90 and max(sky) < 200, f"the viewport has sky above the horizon {sky!r}")
    # The median of a row segment: a single sample can land on a 1 px grid line of the editor (dark gray, 77).
    fy, fx = y1 - round(h * 0.03), x0 + round(w * 0.4)
    segment = sorted(rows[fy][fx - 20:fx + 21], key=sum)
    floor = segment[len(segment) // 2]
    expect(max(floor) - min(floor) < 30 and 100 < sum(floor) / 3 < 210, f"the floor is lit gray {floor!r}")
    # The sampled floor region keeps the proportions it had on the reference viewport (150..w-50 by 200..h-200).
    shadow_region = (x0 + round(w * 0.15), y0 + round(h * 0.28), x1 - round(w * 0.05), y1 - round(h * 0.28))
    shadow = count(rows, shadow_region, lambda r, g, b: max(r, g, b) - min(r, g, b) < 40 and 40 < sum((r, g, b)) / 3 < 100, 2)
    expect(shadow > 300 * scale, f"the sun's shadows darken the floor ({shadow} sampled pixels)")
    # Grid lines: dark thin lines on the floor, so a row of floor pixels has many dark/light changes.
    row = rows[y1 - round(h * 0.085)][x0:x1]
    changes = sum(1 for a, b in zip(row, row[1:]) if abs(sum(a) - sum(b)) > 40)
    expect(changes >= 4, f"the editor grid crosses the floor ({changes} edges on one scan line)")
    expect(count(rows, viewport, is_yellow, 1) > 150 * scale, "the selected box has the yellow selection outline")
    arrows = (
        count(rows, viewport, lambda r, g, b: r > 200 and 40 < g < 130 and b < 130 and r > g + 100, 1),
        count(rows, viewport, lambda r, g, b: g > 180 and r < 190 and b < 80 and g > r, 1),
        count(rows, viewport, lambda r, g, b: b > 200 and r < 120 and g < 160 and b > g + 60, 1),
    )
    expect(all(a > 40 * scale for a in arrows), f"the transform gizmo draws its red, green and blue arrows ({arrows})")
    # The orientation gizmo sits at a fixed pixel offset from the viewport's top right corner.
    gizmo = count(rows, (x1 - 90, y0, x1, y0 + 100), lambda r, g, b: max(r, g, b) - min(r, g, b) > 120, 1)
    expect(gizmo > 100, f"the orientation gizmo is drawn in the corner ({gizmo} saturated pixels)")
    return failures


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=default_engine(), help="Iron Engine editor binary")
    parser.add_argument("--out", type=Path, help="copy the final screenshot to this PNG file")
    parser.add_argument("--timeout", type=int, default=420, help="seconds to wait for the scene to appear (default 420)")
    parser.add_argument("--rendering-driver", default="opengl3")
    parser.add_argument("--screen", default=DEFAULT_SCREEN, help="size of the screen and the editor window, WxH (default %(default)s)")
    parser.add_argument("--editor-setting", action="append", default=[], metavar="NAME=VALUE",
                        help="an editor setting to write into the isolated editor settings before the start (repeatable; to check that the test fails when a feature is off, e.g. editors/3d/navigation/show_viewport_rotation_gizmo=false)")
    args = parser.parse_args()
    screen = tuple(int(v) for v in args.screen.split("x"))
    if not args.engine.exists():
        print(f"engine binary not found: {args.engine}", file=sys.stderr)
        return 2
    for tool in ("Xvfb", "import"):
        if not shutil.which(tool):
            print(f"{tool} is required", file=sys.stderr)
            return 2
    os.environ.setdefault("VK_ICD_FILENAMES", "/usr/share/vulkan/icd.d/lvp_icd.json")
    xvfb, display = start_xvfb(screen)
    editor = None
    try:
        with tempfile.TemporaryDirectory(prefix="iron_borealis_editor_") as tmp:
            tmp = Path(tmp)
            project = tmp / "project"
            project.mkdir()
            (project / "project.iron").write_text(PROJECT.replace("640", str(screen[0])).replace("360", str(screen[1])))
            (project / "main.tscn").write_text(SCENE)
            log_path = tmp / "editor.log"
            env = dict(
                os.environ,
                DISPLAY=display,
                HOME=str(tmp / "home"),
                XDG_CONFIG_HOME=str(tmp / "config"),
                XDG_DATA_HOME=str(tmp / "data"),
                XDG_CACHE_HOME=str(tmp / "cache"),
            )
            if args.editor_setting:
                write_editor_settings(tmp / "config", args.editor_setting)
            with log_path.open("w") as log:
                editor = subprocess.Popen(
                    [str(args.engine), "--editor", "--audio-driver", "Dummy", "--rendering-driver", args.rendering_driver,
                     "--resolution", f"{screen[0]}x{screen[1]}", "--position", "0,0", "--path", str(project)],
                    env=env, stdout=log, stderr=subprocess.STDOUT,
                )
                shot = tmp / "shot.png"
                started = time.monotonic()
                deadline = time.monotonic() + args.timeout
                rows, viewport = None, None
                clicked = False
                while time.monotonic() < deadline and editor.poll() is None:
                    time.sleep(6)
                    rows = screenshot(display, shot)
                    viewport = find_viewport(rows)
                    outline = count(rows, viewport, is_yellow, 1) if viewport else 0
                    print(f"  t+{time.monotonic() - started:.0f}s viewport: {viewport}, scene visible: {scene_visible(rows, viewport)}, yellow pixels: {outline}", flush=True)
                    if not scene_visible(rows, viewport):
                        continue
                    if not clicked:
                        # Select the red box by clicking it in the viewport once. The editor can be stalled for seconds (run-time
                        # shader compiles, GPU waits on a loaded machine): the click must still select the box, and the outline
                        # shows with the next frame the editor draws.
                        click(display, *red_box_center(rows, viewport))
                        clicked = True
                        # Keep the pointer out of the viewport and off the controls: it hovers nothing in the screen's corner.
                        move_pointer(display, 1, 1)
                        continue
                    if outline <= 150 * scale_for(viewport):
                        continue
                    time.sleep(3)  # let the frame settle
                    rows = screenshot(display, shot)
                    viewport = find_viewport(rows) or viewport
                    if count(rows, viewport, is_yellow, 1) > 150 * scale_for(viewport):
                        break
                if editor.poll() is not None:
                    print(f"the editor exited early with {editor.returncode}")
                    print(log_path.read_text())
                    return 1
                if args.out and rows is not None:
                    shutil.copyfile(shot, args.out)
            failures = check(rows, viewport) if rows is not None and viewport else ["no screenshot or no 3D viewport found in it"]
            output = log_path.read_text()
            errors = [line for line in output.splitlines() if line.startswith("ERROR:") or "Borealis: no 3D renderer" in line]
            print(("ok   " if not errors else "FAIL ") + "the engine output has no errors and Borealis was registered")
            if errors:
                failures.append("engine output has errors: " + "; ".join(errors[:3]))
            if failures:
                print(output)
                print(f"{len(failures)} check(s) failed", file=sys.stderr)
                return 1
    finally:
        if editor is not None and editor.poll() is None:
            editor.terminate()
            try:
                editor.wait(20)
            except subprocess.TimeoutExpired:
                editor.kill()
        xvfb.terminate()
        os.close(xvfb.display_pipe)
    print("Borealis editor test passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
