#!/usr/bin/env python3
"""Assets hot reload in a game the editor runs: what the editor saves or reimports is reloaded in place in the game.

Starts a headless editor on a small C# project and has it run the project, so the game is a debug session of that editor. The game keeps a texture,
a material and a scene (and an instance of that scene) loaded and prints what they hold. Then:

  reimport  the texture file changes and the editor reimports it: the game's texture has the new size, and is the same object.
  save      the editor saves the material: the game's material has the new color, and is the same object.
  scan      the scene file changes on disk and the editor finds it: the game's PackedScene instantiates the new scene, while the instance
            it made earlier is untouched (instanced scenes are not re-instanced).

Prints HRA_TEST_PASS.
"""

import argparse
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import time
import zlib
from pathlib import Path
from xml.sax.saxutils import escape

from engine_defaults import default_engine
from test_hot_reload_shared import Run, kill_children

HERE = Path(__file__).resolve().parent
GAME = HERE / "hot_reload_assets_tests"
ROOT = HERE.parents[1]
STATE = re.compile(
    r"HRA_STATE tex=(\d+)x(\d+) texid=(\d+) mat=(\w+) matid=(\d+) scene=(\S+) instance=(\S+) instanceid=(\d+)"
)
FILES = ("project.iron", "Main.tscn", "EditorProbe.tscn", "AssetProbe.cs", "EditorProbe.cs", "thing.tscn", "mat.tres")


def png(size, rgb):
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))

    rows = b"".join(b"\x00" + bytes(rgb) * size for _ in range(size))
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b"")


def stage(engine, work):
    project = work / "game"
    project.mkdir()
    for name in FILES:
        shutil.copy2(GAME / name, project / name)
    (project / "tex.png").write_bytes(png(4, (255, 0, 0)))
    feed = escape(str(engine.parent / "GodotSharp/Tools/nupkgs"), {'"': "&quot;"})
    (project / "NuGet.Config").write_text(
        f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
    )
    (project / "IronHotAssets.csproj").write_text(
        '<Project Sdk="Godot.NET.Sdk/4.8.0-iron.0.2.0"><PropertyGroup><TargetFramework>net11.0</TargetFramework><EnableDynamicLoading>true</EnableDynamicLoading>'
        "<Nullable>enable</Nullable></PropertyGroup></Project>\n"
    )
    return project


def latest(run):
    result = None
    for line in run.snapshot():
        match = STATE.search(line)
        if match:
            result = {
                "tex": (int(match.group(1)), int(match.group(2))), "texid": match.group(3), "mat": match.group(4), "matid": match.group(5),
                "scene": match.group(6), "instance": match.group(7), "instanceid": match.group(8),
            }
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--keep", action="store_true")
    args = parser.parse_args()
    engine = args.engine.resolve()
    work = Path(tempfile.mkdtemp(prefix="iron-hra-"))
    try:
        return run(engine, work)
    finally:
        if args.keep:
            print(f"staged project kept at {work}")
        else:
            shutil.rmtree(work, ignore_errors=True)


def run(engine, work):
    project = stage(engine, work)
    env = dict(
        os.environ,
        IRON_CSHARP_HOT_RELOAD="1",
        IRON_CSHARP_HOT_RELOAD_COMPILER="service",
        IRON_CSHARP_PROJECT=str(project / "IronHotAssets.csproj"),
        XDG_DATA_HOME=str(work / "xdg"),
        NUGET_PACKAGES=str(work / "packages"),
    )
    build = subprocess.run(["dotnet", "build", str(project / "IronHotAssets.csproj"), "--nologo", "-v:q"], cwd=ROOT, env=env, capture_output=True, text=True)
    if build.returncode:
        print(build.stdout + build.stderr)
        raise SystemExit("HRA_TEST_FAIL: building the project failed")
    base = [str(engine), "--headless", "--audio-driver", "Dummy"]
    subprocess.run(base + ["--editor", "--import", "--path", str(project)], cwd=ROOT, env=env, capture_output=True, text=True, timeout=300)
    editor = Run(base + ["--editor", "--quit-after", "100000", "--path", str(project), "res://EditorProbe.tscn"], env, work / "editor.log")
    failures = []
    try:
        editor.wait(lambda: latest(editor) is not None, "the game's first state", 300)
        start = latest(editor)
        if start["tex"] != (4, 4) or start["mat"] != "0000ffff" or start["scene"] != "SceneV1":
            failures.append(f"unexpected start state {start}")

        def step(name, change, expect):
            before = latest(editor)
            change()
            (project / f"trigger-{name}").write_text("")
            try:
                editor.wait(lambda: expect(latest(editor)), f"the game to show the {name}", 60)
            except SystemExit as exit_:
                failures.append(str(exit_))
                return before
            now = latest(editor)
            if (now["texid"], now["matid"], now["instanceid"]) != (before["texid"], before["matid"], before["instanceid"]):
                failures.append(f"{name}: an object was replaced instead of reloaded in place: {before} -> {now}")
            print(f"HRA_STEP {name}: {now}")
            return now

        step("reimport", lambda: (project / "tex.png").write_bytes(png(8, (0, 255, 0))), lambda s: s["tex"] == (8, 8))
        step("save", lambda: None, lambda s: s["mat"] == "ff0000ff")
        time.sleep(1.2)  # the scan compares modification times
        now = step("scan", lambda: (project / "thing.tscn").write_text((project / "thing.tscn").read_text().replace("SceneV1", "SceneV2")), lambda s: s["scene"] == "SceneV2")
        if now["instance"] != "SceneV1":
            failures.append(f"scan: the instance made before the change was re-instanced as {now['instance']}")
    finally:
        editor.stop()
        kill_children({int(m.group(1)) for line in editor.snapshot() if (m := re.search(r"HRA_PID (\d+)", line))})
    if failures:
        for failure in failures:
            print("HRA_TEST_FAIL: " + failure)
        return 1
    print("HRA_TEST_PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
