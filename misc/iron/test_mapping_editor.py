#!/usr/bin/env python3
"""Drives the mapping editor's move modes in a headless editor.

Stages the project in misc/iron/mapping_editor_tests, builds and imports it, and opens EditorProbe.tscn in
`--headless --editor`. The [Tool] node EditorProbe turns the Mapping tools on, selects mesh elements and drives the
plugin the way a mapper does: it presses the panel's buttons and sends mouse and key events to the 3D viewport. It checks
the pivot (Previous, Next, Center, Clear, World Origin, Space-click, dragging it with the gizmo, undo and redo, Set
Origin To Pivot), rotating about the pivot, the resize and shear modes (drag, cancel, undo), and vertex snapping while
dragging with the gizmo and while resizing. It also checks the texture lock options (moving, scaling, saved), select similar,
bad faces and backface selection, face copy and Paste Special, the mirror tool, and the Quick Bevel and edge cut loop
shortcuts, the export of meshes to glTF and OBJ and their import back, the map analysis (report, hidden faces, nodraw painting) and decal
placement on a clicked face. A second editor runs on a private Xvfb with Borealis (OverlayProbe): it asks for screenshots and
this script reads their pixels, to check the Selection Overlay fill (the colour of a selected face with it on and off) and the
red outline of bad faces. It prints MAP_EDITOR_OK and MAP_OVERLAY_OK lines; this script requires all of them, and fails on any error or leak report in the
engine's output.

Prints MAP_EDITOR_TEST_PASS on success.
"""

import argparse
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path
from xml.sax.saxutils import escape

from engine_defaults import default_engine
from run_borealis_render_test import read_png
from test_borealis_editor import start_xvfb

HERE = Path(__file__).resolve().parent
PROJECT_FILES = ("project.iron", "MappingEditorTest.csproj", "EditorProbe.cs", "EditorProbe.tscn", "OverlayProbe.cs", "OverlayProbe.tscn")
LEAK_PATTERN = re.compile(r"(\d+ RIDs? of type .* leaked|ObjectDB instances leaked|resources still in use|^WARNING: .* leaked)")
EXPECTED = (
    "plugin", "pivot-fields-start", "pivot-next", "pivot-next-again", "pivot-previous", "pivot-undo", "pivot-redo", "pivot-center",
    "pivot-world-origin", "pivot-clear", "pivot-pick-vertex", "pivot-pick-undo", "pivot-gizmo-drag", "pivot-gizmo-undo",
    "pivot-follows-translation", "pivot-follows-undo", "rotate-about-pivot", "set-origin-to-pivot", "set-origin-keeps-geometry",
    "set-origin-undo", "object-pivot-resets-on-node-move", "resize-drag", "resize-keeps-opposite-face", "resize-undo", "resize-cancel", "resize-right-cancel", "resize-vertex-snap", "shear-drag",
    "shear-keeps-center", "shear-undo", "translate-vertex-snap", "position-field",
    "texture-lock-component", "texture-unlock-component", "nudge-lock-component", "nudge-unlock-component", "rotate-lock-texture", "rotate-unlock-texture", "texture-lock-move-ignores-others", "texture-unlock-scale", "texture-lock-scale",
    "texture-lock-saved", "texture-lock-saved-on", "select-bad-faces", "select-similar-faces", "select-similar-normal", "select-similar-material", "select-similar-objects",
    "shortcut-select-similar", "backface-selection-off", "backface-selection-on", "backface-selection-saved", "selection-overlay-saved",
    "copy-faces", "paste-faces", "paste-undo", "paste-redo", "paste-shortcut", "paste-special-copies", "paste-special-placement",
    "paste-special-selected", "paste-special-undo", "paste-special-group", "paste-special-rotation", "paste-special-group-undo",
    "mirror-preview-adds-nothing", "mirror-copy-position", "mirror-copy-faces-outward", "mirror-copy-no-negative-scale",
    "mirror-copy-selected", "mirror-leaves-original", "mirror-undo", "mirror-redo", "mirror-cancel", "mirror-faces", "mirror-group-copy", "mirror-group-owners", "mirror-group-owners-redo",
    "quick-bevel", "quick-bevel-undo", "edge-cut-loop-toggle", "shortcut-flip-vertical",
    "export-glb", "export-obj", "import-glb", "import-glb-size", "import-glb-owned", "import-glb-undo", "import-obj", "import-obj-size", "import-obj-owned", "import-obj-undo",
    "analysis-report", "hidden-faces-report", "hidden-faces-report-changes-nothing", "hidden-faces-nodraw", "hidden-faces-nodraw-floor-untouched", "hidden-faces-nodraw-undo", "hidden-faces-ignore-hide-in-game",
    "decal-placed", "decal-on-face", "decal-size", "decal-owned", "decal-undo", "decal-off-adds-nothing",
)


OVERLAY_CHECKS = 5


def problems(lines):
    found = []
    for line in lines:
        if line.startswith("MAP_EDITOR_OK"):
            continue
        bad = line.startswith(("ERROR:", "SCRIPT ERROR:", "USER ERROR:", "Unhandled exception")) or "While attempting to print an error" in line or LEAK_PATTERN.search(line)
        if bad:
            found.append(line)
    return found


# The fill the plugin draws over selected faces (COLOR_FACE_FILL in mapping_editor_plugin.cpp), 0..255 and its alpha.
FACE_FILL = (255, 140, 26)
FACE_FILL_ALPHA = 0.22


def is_outline_red(pixel):
    return pixel[0] > 200 and pixel[1] < 90 and pixel[2] < 90


def around(rows, point, radius):
    x, y = point
    return [rows[y + dy][x + dx] for dy in range(-radius, radius + 1) for dx in range(-radius, radius + 1)]


def check_overlay_pixels(shots, points):
    """The pixel checks of OverlayProbe's screenshots: returns (names that passed, failures)."""
    passed, failures = [], []

    def expect(name, condition, detail):
        (passed if condition else failures).append(name if condition else f"{name}: {detail}")

    on, off = shots["overlay-on"], shots["overlay-off"]
    x, y = points["inside"]
    a, b = on[y][x][:3], off[y][x][:3]
    expected = [round(c * (1 - FACE_FILL_ALPHA) + f * FACE_FILL_ALPHA) for c, f in zip(b, FACE_FILL)]
    expect("overlay-fill-blends", all(abs(p - q) <= 10 for p, q in zip(a, expected)), f"with {a} without {b} expected {expected} at {(x, y)}")
    expect("overlay-fill-changes-pixel", sum(abs(p - q) for p, q in zip(a, b)) > 12, f"with {a} without {b}")
    x, y = points["away"]
    expect("overlay-only-on-selected-face", tuple(on[y][x][:3]) == tuple(off[y][x][:3]), f"{on[y][x]} {off[y][x]} at {(x, y)}")
    bad = shots["bad-face"]
    red = sum(1 for pixel in around(bad, points["bad-edge"], 3) if is_outline_red(pixel))
    expect("bad-face-outline-red", red >= 3, f"{red} red pixels around {points['bad-edge']}")
    expect("healthy-box-has-no-red", not any(is_outline_red(pixel) for pixel in around(bad, points["healthy-edge"], 3)), f"{points['healthy-edge']}")
    return passed, failures


def run_overlay(engine, project, env, timeout):
    """Opens the editor on a private Xvfb with Borealis and lets OverlayProbe ask for screenshots of the overlays the plugin
    draws (the Selection Overlay fill and the red outline of bad faces); the pixels are checked here. Returns the failures."""
    if not shutil.which("Xvfb") or not shutil.which("import"):
        return ["the overlay pixel test needs Xvfb and ImageMagick import"]
    os.environ.setdefault("VK_ICD_FILENAMES", "/usr/share/vulkan/icd.d/lvp_icd.json")
    xvfb, display = start_xvfb((1600, 900))
    shots_dir = project.parent / "overlay-shots"
    shots_dir.mkdir()
    log_path = project.parent / "overlay.log"
    editor = None
    shots, points, lines = {}, {}, []
    try:
        with log_path.open("w") as log:
            editor = subprocess.Popen(
                [str(engine), "--editor", "--audio-driver", "Dummy", "--rendering-driver", "opengl3", "--resolution", "1600x900", "--position", "0,0",
                 "--path", str(project), "res://OverlayProbe.tscn"],
                env=dict(env, DISPLAY=display, MAP_OVERLAY_DIR=str(shots_dir)), stdout=log, stderr=subprocess.STDOUT, text=True,
            )
            deadline = time.monotonic() + timeout
            seen = 0
            while editor.poll() is None and time.monotonic() < deadline:
                time.sleep(0.5)
                new = log_path.read_text().splitlines()[seen:]
                seen += len(new)
                for line in new:
                    lines.append(line)
                    words = line.split()
                    if line.startswith("MAP_OVERLAY_POINT"):
                        points[words[1]] = (int(words[2]), int(words[3]))
                    elif line.startswith("MAP_OVERLAY_SHOT"):
                        taken = shots_dir / (words[1] + ".tmp.png")
                        subprocess.run(["import", "-window", "root", "PNG24:" + str(taken)], env=dict(os.environ, DISPLAY=display), check=True, timeout=60)
                        shots[words[1]] = read_png(taken)[2]
                        taken.rename(shots_dir / (words[1] + ".png"))
            if editor.poll() is None:
                lines.append("MAP_OVERLAY_FAIL the overlay probe timed out")
        lines += log_path.read_text().splitlines()[seen:]
    finally:
        if editor is not None and editor.poll() is None:
            editor.terminate()
            try:
                editor.wait(20)
            except subprocess.TimeoutExpired:
                editor.kill()
        xvfb.terminate()
        os.close(xvfb.display_pipe)
    found = [line for line in lines if line.startswith(("MAP_OVERLAY_FAIL", "ERROR:", "SCRIPT ERROR:", "USER ERROR:", "Unhandled exception"))]
    found = [line for line in found if "ObjectDB Snapshots" not in line]
    if "MAP_OVERLAY_DONE" not in lines:
        found.append("the overlay probe did not finish")
    if len(shots) == 3 and len(points) == 4:
        passed, failed = check_overlay_pixels(shots, points)
        for name in passed:
            print(f"MAP_OVERLAY_OK {name}")
        found += [f"overlay {message}" for message in failed]
    else:
        found.append(f"the overlay probe sent {len(shots)} screenshots and {len(points)} points")
    for line in found:
        print(line)
    return found


def run_once(engine, run_dir, timeout):
    project = run_dir / "project"
    project.mkdir()
    for name in PROJECT_FILES:
        shutil.copy2(HERE / "mapping_editor_tests" / name, project / name)
    feed = escape(str(engine.parent / "GodotSharp/Tools/nupkgs"), {'"': "&quot;"})
    (project / "NuGet.Config").write_text(
        f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
    )
    # The editor's user data and cache folders are the run's own, so every run is a first open.
    env = dict(os.environ, NUGET_PACKAGES=str(run_dir / "packages"), XDG_DATA_HOME=str(run_dir / "xdg"), XDG_CACHE_HOME=str(run_dir / "cache"))

    def run(cmd, what):
        result = subprocess.run(cmd, env=env, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=timeout)
        if result.returncode and what != "probe":
            print(result.stdout)
            raise SystemExit(f"MAP_EDITOR_TEST_FAIL: {what} failed")
        return result

    run(["dotnet", "build", str(project / "MappingEditorTest.csproj"), "--nologo", "-v:q"], "building the test project")
    imported = run([str(engine), "--headless", "--audio-driver", "Dummy", "--editor", "--import", "--path", str(project)], "importing the test project")
    # Each editor remembers the scenes it had open: the overlay run gets its own copy of the imported project.
    overlay_project = run_dir / "overlay-project"
    shutil.copytree(project, overlay_project)
    result = run(
        [str(engine), "--headless", "--audio-driver", "Dummy", "--editor", "--quit-after", "60000", "--path", str(project), "res://EditorProbe.tscn"],
        "probe",
    )
    overlay_failures = run_overlay(engine, overlay_project, env, timeout)
    lines = result.stdout.splitlines()
    failures = overlay_failures + [line for line in lines if line.startswith("MAP_EDITOR_FAIL")]
    ok = {line.split()[1] for line in lines if line.startswith("MAP_EDITOR_OK ")}
    failures += [f"missing {name}" for name in EXPECTED if name not in ok]
    failures += [f"import: {line}" for line in problems(imported.stdout.splitlines())]
    failures += problems(lines)
    if "MAP_EDITOR_DONE" not in lines:
        failures.append("the probe did not finish")
    if result.returncode:
        failures.append(f"exit code {result.returncode}")
    for line in lines:
        if line.startswith("MAP_EDITOR") or "ERROR" in line or LEAK_PATTERN.search(line):
            print(line)
    return len(EXPECTED) + OVERLAY_CHECKS, failures


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=default_engine(), help="Iron editor binary")
    parser.add_argument("--timeout", type=float, default=300.0, help="timeout in seconds for each step")
    parser.add_argument("--keep", action="store_true", help="keep the staged project")
    args = parser.parse_args()
    run_dir = Path(tempfile.mkdtemp(prefix="iron-mapping-editor-"))
    try:
        checks, failures = run_once(Path(args.engine).resolve(), run_dir, args.timeout)
    finally:
        if args.keep:
            print(f"staged project kept at {run_dir}")
        else:
            shutil.rmtree(run_dir, ignore_errors=True)
    print(f"{checks - sum(1 for f in failures if f.startswith('missing '))}/{checks} checks passed")
    for message in failures:
        print("FAIL", message)
    if failures:
        raise SystemExit("MAP_EDITOR_TEST_FAIL")
    print("MAP_EDITOR_TEST_PASS")


if __name__ == "__main__":
    sys.exit(main())
