#!/usr/bin/env python3
"""Checks that `--write-movie` with an unusable output path fails cleanly (issue #232).

Runs the engine on a tiny project (one Node2D and a 3D mesh with a material) with `--write-movie` pointing into a directory
that does not exist (absolute and relative PNG paths, absolute MJPEG .avi path), and asserts:

  * the exit code is non-zero and not a crash (not 134 SIGABRT from the crash handler, not 139 SIGSEGV, not a
    negative signal number),
  * the output has an ERROR line that names the requested path,
  * the output has no crash handler text ("handle_crash", "Segmentation fault", "Program crashed"),
  * the output has no `Parameter "material" is null` errors (issue #266: the failed start used to tear the scene down after
    it had been instantiated, before any frame),
  * and, as controls, an absolute path and a relative path (resolved against the working directory, not the project or
    res://) to an existing directory record a PNG and exit 0.

    misc/iron/test_write_movie_errors.py --engine bin/iron.linuxbsd.editor.x86_64.mono

Needs xvfb-run (or a display); skipped without one.
"""

import argparse
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from engine_defaults import default_engine  # noqa: E402

CRASH_TEXT = ("handle_crash", "Segmentation fault", "Program crashed", "Aborted")
CRASH_CODES = (134, 139, -6, -11)


def run_engine(engine, project, movie_path, display_wrap, cwd):
    command = [
        str(engine),
        "--rendering-driver",
        "opengl3",
        "--audio-driver",
        "Dummy",
        "--path",
        str(project),
        "--write-movie",
        movie_path,
        "--quit-after",
        "3",
    ]
    if display_wrap:
        command = ["xvfb-run", "-a", "-s", "-screen 0 640x360x24"] + command
    result = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=120, cwd=cwd)
    return result.returncode, result.stdout


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", default=default_engine(), help="engine binary")
    args = parser.parse_args()
    engine = Path(args.engine).resolve()
    if not engine.exists():
        print(f"FAIL: engine binary not found: {engine}")
        return 1
    display_wrap = not os.environ.get("DISPLAY")
    if display_wrap and not shutil.which("xvfb-run"):
        print("SKIP write-movie error test: no DISPLAY and no xvfb-run")
        return 0

    failures = []
    with tempfile.TemporaryDirectory(prefix="iron_write_movie_") as tmp:
        tmp = Path(tmp)
        project = tmp / "project"
        project.mkdir()
        (project / "project.iron").write_text(
            'config_version=5\n\n[application]\n\nconfig/name="write_movie_errors"\nrun/main_scene="res://main.tscn"\n'
        )
        (project / "main.tscn").write_text(
            '[gd_scene load_steps=3 format=3]\n\n[sub_resource type="StandardMaterial3D" id="1"]\n\n'
            '[sub_resource type="BoxMesh" id="2"]\nmaterial = SubResource("1")\n\n'
            '[node name="Main" type="Node2D"]\n\n[node name="Cube" type="MeshInstance3D" parent="."]\nmesh = SubResource("2")\n'
        )

        missing_abs = str(tmp / "nonexist" / "frame.png")
        cases = [
            ("absolute missing directory", missing_abs, str(tmp / "nonexist")),
            ("relative missing directory", "nonexist_rel/frame.png", "nonexist_rel/frame.png"),
            ("absolute missing directory (MJPEG .avi)", str(tmp / "nonexist" / "movie.avi"), str(tmp / "nonexist")),
        ]
        for name, movie_path, expected in cases:
            code, out = run_engine(engine, project, movie_path, display_wrap, tmp)
            problems = []
            if 'Parameter "material" is null' in out:
                problems.append("material errors after the failed start")
            if code == 0:
                problems.append("exit code is 0")
            if code in CRASH_CODES:
                problems.append(f"exit code {code} is a crash")
            for text in CRASH_TEXT:
                if text in out:
                    problems.append(f"output contains crash text {text!r}")
            error_lines = [line for line in out.splitlines() if "ERROR" in line]
            if not any(expected in line or movie_path in line for line in error_lines):
                problems.append(f"no ERROR line names the path {movie_path!r}")
            print(("PASS" if not problems else "FAIL") + f" {name}: exit {code}" + "".join(f"; {p}" for p in problems))
            if problems:
                failures.append(name)
                print(out[-1500:])
            if (tmp / "nonexist").exists() or (tmp / "nonexist_rel").exists():
                print(f"FAIL {name}: the missing directory was created")
                failures.append(name + " created directory")

        out_dir = tmp / "frames"
        out_dir.mkdir()
        rel_dir = tmp / "frames_rel"
        rel_dir.mkdir()
        for name, movie_path, directory in (
            ("valid directory", str(out_dir / "frame.png"), out_dir),
            ("valid relative directory (relative to the working directory)", "frames_rel/frame.png", rel_dir),
        ):
            code, out = run_engine(engine, project, movie_path, display_wrap, tmp)
            pngs = sorted(directory.glob("frame*.png"))
            ok = code == 0 and len(pngs) >= 1 and 'Parameter "material" is null' not in out
            print(("PASS" if ok else "FAIL") + f" {name}: exit {code}, {len(pngs)} png files")
            if not ok:
                failures.append(name)
                print(out[-1500:])

    if failures:
        print("FAILED: " + ", ".join(failures))
        return 1
    print("OK")
    return 0


if __name__ == "__main__":
    sys.exit(main())
