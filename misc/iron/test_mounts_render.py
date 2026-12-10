#!/usr/bin/env python3
"""Draws mount thumbnails with a real renderer, under a virtual display (xvfb-run), which the headless Mounts tests cannot.

Stages misc/iron/mounts_render_tests, runs it with --rendering-driver opengl3 and checks that
- a model is drawn (also while the shaders are faked as still compiling, and no picture is made when they never finish), and a thumbnail with no content version (a node tree has no data to hash) is not kept on disk,
- textures that cannot be decoded fail without an ERROR line,
- a scene or prefab whose root is not a Node3D, and model data with no surface, leave no node behind,
- disabling a mount while its models are being drawn leaves no node, mesh or buffer behind (the run is repeated with
  different delays so the disable falls in different places),
and that the engine's output has no ERROR and no leak report. Skipped (exit 0, MNT_RENDER_TEST_SKIP) without xvfb-run.

Prints MNT_RENDER_TEST_PASS on success.
"""

import argparse
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from xml.sax.saxutils import escape

import mounts_fixtures
from engine_defaults import default_engine

HERE = Path(__file__).resolve().parent
FILES = ("project.iron", "RenderProbe.csproj", "Main.tscn", "RenderProbe.cs")
EXPECTED = (
    "can-render", "no-picture-plain.prefab", "no-picture-node.scene", "no-picture-empty.model", "bad-textures-finish", "bad-textures-no-source",
    "model-drawn", "slow-shaders-redrawn", "stuck-shaders-no-picture", "unversioned-not-on-disk", "reenabled", "works-after-reenable",
)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=default_engine(), help="Iron editor binary")
    parser.add_argument("--timeout", type=float, default=300.0)
    parser.add_argument("--delays", type=int, nargs="*", default=[0, 30, 150, 400], help="ms between requesting the models and disabling the mount")
    args = parser.parse_args()
    if shutil.which("xvfb-run") is None:
        print("MNT_RENDER_TEST_SKIP: xvfb-run is not installed")
        return
    engine = Path(args.engine).resolve()
    run_dir = Path(tempfile.mkdtemp(prefix="iron-mounts-render-"))
    failures = []
    try:
        project = run_dir / "project"
        project.mkdir()
        for name in FILES:
            shutil.copy2(HERE / "mounts_render_tests" / name, project / name)
        feed = escape(str(engine.parent / "GodotSharp/Tools/nupkgs"), {'"': "&quot;"})
        (project / "NuGet.Config").write_text(
            f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
        )
        base = dict(os.environ, NUGET_PACKAGES=str(run_dir / "packages"), XDG_DATA_HOME=str(run_dir / "xdg"), XDG_CACHE_HOME=str(run_dir / "cache"))
        subprocess.run(["dotnet", "build", str(project / "RenderProbe.csproj"), "--nologo", "-v:q"], env=base, check=True, timeout=args.timeout)
        subprocess.run([str(engine), "--headless", "--audio-driver", "Dummy", "--editor", "--import", "--path", str(project)], env=base, check=True,
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=args.timeout)
        for delay in args.delays:
            mount_dir = run_dir / f"mount{delay}"
            mount_dir.mkdir()
            env = dict(base, IRON_RND_DIR=str(mount_dir), IRON_RND_CACHE=str(run_dir / f"thumbs{delay}"), IRON_RND_DELAY=str(delay))
            result = subprocess.run(
                ["xvfb-run", "-a", str(engine), "--rendering-driver", "opengl3", "--audio-driver", "Dummy", "--verbose", "--path", str(project)],
                env=env, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=args.timeout,
            )
            lines = result.stdout.splitlines()
            ok = {line.split()[1] for line in lines if line.startswith("RND_OK ")}
            failures += [f"delay {delay}: {line}" for line in lines if line.startswith("RND_FAIL")]
            failures += [f"delay {delay}: missing {name}" for name in EXPECTED if name not in ok]
            failures += [f"delay {delay}: {line}" for line in mounts_fixtures.problems(lines, ignore=("has model data that cannot be drawn",))]
            if "RND_DONE" not in lines:
                failures.append(f"delay {delay}: the probe did not finish")
            if result.returncode:
                failures.append(f"delay {delay}: exit code {result.returncode}")
            for line in lines:
                if line.startswith("RND_") or "ERROR" in line or mounts_fixtures.LEAK_PATTERN.search(line):
                    print(f"[{delay}] {line}")
    finally:
        shutil.rmtree(run_dir, ignore_errors=True)
    for message in failures:
        print("FAIL", message)
    if failures:
        raise SystemExit("MNT_RENDER_TEST_FAIL")
    print("MNT_RENDER_TEST_PASS")


if __name__ == "__main__":
    sys.exit(main())
