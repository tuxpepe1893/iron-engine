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

The layout is fixed (1600x900, default editor layout), the viewport is the area right of the scene dock. Needs Xvfb,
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

SCREEN = (1600, 900)
VIEWPORT = (300, 135, 1300, 840)  # x0, y0, x1, y1 of the 3D viewport's drawing area at the default layout
BOX_ROW = (73, 266)  # the "Box" row of the scene tree
TREE_ROW_HIGHLIGHT = (45, 258)  # a pixel inside the selected row


def start_xvfb():
    """Starts Xvfb on a free display; returns (process, display name)."""
    read_end, write_end = os.pipe()
    process = subprocess.Popen(
        ["Xvfb", "-displayfd", str(write_end), "-screen", "0", f"{SCREEN[0]}x{SCREEN[1]}x24", "-nolisten", "tcp"],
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


def scene_visible(rows):
    return count(rows, VIEWPORT, is_red, 4) > 100 and count(rows, VIEWPORT, is_blue, 4) > 100 and count(rows, VIEWPORT, is_green, 4) > 100


def check(rows):
    failures = []

    def expect(condition, message):
        print(("ok   " if condition else "FAIL ") + message)
        if not condition:
            failures.append(message)

    x0, y0, x1, y1 = VIEWPORT
    expect(scene_visible(rows), "the viewport shows the red box, the green sphere and the blue box")
    sky = rows[y0 + 30][x0 + 600]
    expect(sky[2] > 100 and sky[0] > 90 and max(sky) < 200, f"the viewport has sky above the horizon {sky!r}")
    # The median of a row segment: a single sample can land on a 1 px grid line of the editor (dark gray, 77).
    segment = sorted(rows[y1 - 20][x0 + 380:x0 + 421], key=sum)
    floor = segment[len(segment) // 2]
    expect(max(floor) - min(floor) < 30 and 100 < sum(floor) / 3 < 210, f"the floor is lit gray {floor!r}")
    shadow = count(rows, (x0 + 150, y0 + 200, x1 - 50, y1 - 200), lambda r, g, b: max(r, g, b) - min(r, g, b) < 40 and 40 < sum((r, g, b)) / 3 < 100, 2)
    expect(shadow > 300, f"the sun's shadows darken the floor ({shadow} sampled pixels)")
    # Grid lines: dark thin lines on the floor, so a row of floor pixels has many dark/light changes.
    row = rows[y1 - 60][x0:x1]
    changes = sum(1 for a, b in zip(row, row[1:]) if abs(sum(a) - sum(b)) > 40)
    expect(changes >= 4, f"the editor grid crosses the floor ({changes} edges on one scan line)")
    expect(count(rows, VIEWPORT, is_yellow, 1) > 150, "the selected box has the yellow selection outline")
    arrows = (
        count(rows, VIEWPORT, lambda r, g, b: r > 200 and 40 < g < 130 and b < 130 and r > g + 100, 1),
        count(rows, VIEWPORT, lambda r, g, b: g > 180 and r < 190 and b < 80 and g > r, 1),
        count(rows, VIEWPORT, lambda r, g, b: b > 200 and r < 120 and g < 160 and b > g + 60, 1),
    )
    expect(all(a > 40 for a in arrows), f"the transform gizmo draws its red, green and blue arrows ({arrows})")
    # The viewport's right edge depends on the docks' widths (Inspector, Mounts), so find it on a floor row: the first dark dock pixel.
    edge = x1
    for x in range(x0 + 100, x1):
        if all(sum(rows[y1 - 140][x + i]) / 3 < 60 for i in range(3)):
            edge = x
            break
    gizmo = count(rows, (edge - 90, y0, edge, y0 + 100), lambda r, g, b: max(r, g, b) - min(r, g, b) > 120, 1)
    expect(gizmo > 100, f"the orientation gizmo is drawn in the corner ({gizmo} saturated pixels)")
    return failures


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=default_engine(), help="Iron Engine editor binary")
    parser.add_argument("--out", type=Path, help="copy the final screenshot to this PNG file")
    parser.add_argument("--timeout", type=int, default=420, help="seconds to wait for the scene to appear (default 420)")
    parser.add_argument("--rendering-driver", default="opengl3")
    args = parser.parse_args()
    if not args.engine.exists():
        print(f"engine binary not found: {args.engine}", file=sys.stderr)
        return 2
    for tool in ("Xvfb", "import"):
        if not shutil.which(tool):
            print(f"{tool} is required", file=sys.stderr)
            return 2
    os.environ.setdefault("VK_ICD_FILENAMES", "/usr/share/vulkan/icd.d/lvp_icd.json")
    xvfb, display = start_xvfb()
    editor = None
    try:
        with tempfile.TemporaryDirectory(prefix="iron_borealis_editor_") as tmp:
            tmp = Path(tmp)
            project = tmp / "project"
            project.mkdir()
            (project / "project.iron").write_text(PROJECT.replace("640", "1600").replace("360", "900"))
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
            with log_path.open("w") as log:
                editor = subprocess.Popen(
                    [str(args.engine), "--editor", "--audio-driver", "Dummy", "--rendering-driver", args.rendering_driver,
                     "--resolution", f"{SCREEN[0]}x{SCREEN[1]}", "--position", "0,0", "--path", str(project)],
                    env=env, stdout=log, stderr=subprocess.STDOUT,
                )
                shot = tmp / "shot.png"
                started = time.monotonic()
                deadline = time.monotonic() + args.timeout
                rows, selected = None, False
                while time.monotonic() < deadline and editor.poll() is None:
                    time.sleep(6)
                    rows = screenshot(display, shot)
                    print(f"  t+{time.monotonic() - started:.0f}s scene visible: {scene_visible(rows)}, yellow pixels: {count(rows, VIEWPORT, is_yellow, 1)}", flush=True)
                    if not scene_visible(rows):
                        continue
                    if not selected:
                        click(display, *BOX_ROW)
                        selected = True
                        continue
                    if count(rows, VIEWPORT, is_yellow, 1) > 150:
                        time.sleep(3)  # let the frame settle
                        rows = screenshot(display, shot)
                        break
                if editor.poll() is not None:
                    print(f"the editor exited early with {editor.returncode}")
                    print(log_path.read_text())
                    return 1
                if args.out and rows is not None:
                    shutil.copyfile(shot, args.out)
            failures = check(rows) if rows is not None else ["no screenshot"]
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
