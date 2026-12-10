#!/usr/bin/env python3
"""Engine-level test of Iron.Mounting (modules/mono/glue/GodotSharp/Iron.Mounting and GodotSharp/Iron/Mounting).

Builds the project in misc/iron/mounts_tests against the engine's GodotSharp packages, imports it, and runs the editor
binary headless twice on a fresh user directory:

write  a mount found in the game assembly and enabled by the mounts/enabled project setting is pointed at a fixture folder
       (images, audio, models and text: PNG, WebP, JPEG, TGA and BMP, DDS in BC1, BC3, BC5, BC7 and uncompressed formats,
       WAV, Ogg Vorbis and MP3, GLB, glTF and OBJ with its MTL, and a scene, a prefab, raw geometry, nodes and a material the
       mount builds in code; mounts_fixtures.py writes them, mounts_tests/fixtures has the audio); mount://tmount/... is
       loaded through ResourceLoader and checked (mesh surfaces and materials, texture sizes, formats and pixels, stream
       lengths, scene nodes, prefab metadata); the missing and unknown paths fail; both project settings are registered;
       user://mounts.json holds the path and the enabled flag; disabling unloads the mount:// (what the mount made leaves
       ResourceLoader's cache, refreshing does the same); and a second copy of the game assembly loaded in a collectible
       context replaces the mount. test_mounts_hot_reload.py does the last one through the real Iron.HotReload path.
read   a new process finds the mount enabled and installed from user://mounts.json alone and loads the same resources.

Prints MNT_TEST_PASS when every check passed. --runs repeats the whole thing.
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
PROJECT_FILES = ("project.iron", "MountsTest.csproj", "Main.tscn", "MountsTest.cs", "TestMount.cs")
LOADS = ("texture", "audio", "text", "exists", "resource-type", "missing-fails", "unknown-mount-fails")
MODELS = (
    "model-type", "glb-scene", "glb-surfaces", "glb-materials", "glb-texture", "gltf-embedded", "obj-surfaces", "obj-materials",
    "obj-texture", "model-data", "model-data-normals", "model-node", "material-data",
)
RICH = (
    "skinned-model", "skinned-weights", "skinned-collision", "skinned-lod", "skinned-animation", "skinned-animation-plays", "pbr-maps", "pbr-tangents",
    "effect-no-collision", "animation-types", "skeleton-scene", "animation-clip", "animation-graph", "game-resource", "game-resource-bytes",
    "find-tags-flags", "find-hides-developer",
)
SCENES = ("scene-built", "scene-in-tree", "scene-title", "prefab-built", "prefab-metadata")
TEXTURES = (
    "dds-bc1", "dds-bc1-pixel", "dds-bc3", "dds-bc3-pixel", "dds-bc5", "dds-bc5-pixel", "dds-bc7", "dds-rgba8", "dds-bgra-legacy",
    "dds-bgr-legacy", "dds-alpha8", "tga", "bmp", "webp", "jpg",
)
AUDIO = ("ogg", "mp3", "audio-type")
CONTENT = (*MODELS, *RICH, *SCENES, *TEXTURES, *AUDIO)
# Thumbnails (a shipped one, generated and cached ones, the headless fallback for a model) and the notices a mount ships.
THUMBNAILS = (
    "notices", "thumb-headless-cannot-render", "thumb-shipped-model", "thumb-shipped-wins", "thumb-shipped-api", "thumb-texture-generated",
    "thumb-dds", "thumb-memory-hit", "thumb-peek", "thumb-disk-cache-written", "thumb-disk-hit", "thumb-new-version",
    "thumb-placeholder-updated-in-place", "thumb-info-extension", "thumb-provider", "thumb-model-fallback", "thumb-sound-none",
    "thumb-generate-files", "thumb-generate-one",
)
MENU = ("menu-row", "menu-disable", "menu-enable", "menu-wrong-path", "menu-right-path", "menu-follows-code", "menu-reparent", "menu-error")
EXPECTED = {
    "write": (
        "setting-enabled",
        "setting-default-registered",
        "setting-listed",
        "discovered",
        "not-installed-yet",
        "installed-after-path",
        *LOADS,
        *CONTENT,
        "state-ready",
        "json-written",
        "json-contents",
        "cache-holds-path",
        "load-returns-same-resource",
        "concurrent-loads-share-one-resource",
        "inflight-load-not-cached-after-disable",
        "fallback-texture",
        "fallback-model",
        "fallback-material",
        "fallback-sound",
        "fallback-unknown-mount",
        "fallback-setting-off",
        "fallback-replaced-on-enable",
        "disabled-unloads",
        "cache-evicted-on-disable",
        "old-reference-valid",
        "scene-unloaded-callback",
        "re-enabled",
        "exists-agrees-while-indexing",
        "reload-new-instance",
        "refresh-evicts",
        "assembly-file",
        "copy-is-other-assembly",
        "reload-replaced",
        "reload-still-enabled",
        "reload-evicts-old",
        *("reload-" + name for name in (*LOADS, *CONTENT)),
        "reload-shut-down-old",
        *THUMBNAILS,
        *MENU,
        "thumb-texture-source-write",
    ),
    "read": ("discovered", "installed-from-json", "menu-persisted", *LOADS, *CONTENT, *THUMBNAILS, "thumb-disk-cache-across-processes"),
}


def run_once(engine, run_dir, timeout):
    failures = []
    project = run_dir / "project"
    project.mkdir()
    for name in PROJECT_FILES:
        shutil.copy2(HERE / "mounts_tests" / name, project / name)
    mounts_fixtures.stage_mount_files(project)
    feed = escape(str(engine.parent / "GodotSharp/Tools/nupkgs"), {'"': "&quot;"})
    (project / "NuGet.Config").write_text(
        f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
    )
    data = run_dir / "xdg"  # the user:// folder lives under XDG_DATA_HOME, so each run starts without a mounts.json
    env = dict(os.environ, NUGET_PACKAGES=str(run_dir / "packages"), XDG_DATA_HOME=str(data))
    fixture = run_dir / "fixture"
    # Models, DDS, TGA and BMP are written here; the PNG, WebP, JPEG, WAV and text files by the test itself, in the engine.
    mounts_fixtures.write_all(fixture)
    (fixture / "audio").mkdir(exist_ok=True)
    for name in ("tone.ogg", "tone.mp3"):
        shutil.copy2(HERE / "mounts_tests" / "fixtures" / name, fixture / "audio" / name)
    build = subprocess.run(
        ["dotnet", "build", str(project / "MountsTest.csproj"), "--nologo", "-v:q"],
        env=env,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        timeout=timeout,
    )
    if build.returncode:
        print(build.stdout)
        raise SystemExit("MNT_TEST_FAIL: building the test project failed")
    imported = subprocess.run(
        [str(engine), "--headless", "--audio-driver", "Dummy", "--editor", "--import", "--path", str(project)],
        env=env,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        timeout=timeout,
    )
    if imported.returncode:
        print(imported.stdout)
        raise SystemExit("MNT_TEST_FAIL: importing the test project failed")
    shutil.rmtree(data, ignore_errors=True)

    checks = 0
    for phase in ("write", "read"):
        try:
            result = subprocess.run(
                [str(engine), "--headless", "--audio-driver", "Dummy", "--path", str(project), "--", f"--phase={phase}", f"--dir={fixture}"],
                env=env,
                text=True,
                stdout=subprocess.PIPE,
                stderr=subprocess.STDOUT,
                timeout=timeout,
            )
        except subprocess.TimeoutExpired as e:
            partial = e.stdout.decode(errors="replace") if isinstance(e.stdout, bytes) else (e.stdout or "")
            print(partial)
            raise SystemExit(f"MNT_TEST_FAIL: the {phase} phase timed out after {timeout}s")
        lines = result.stdout.splitlines()
        ok = {line.split()[2] for line in lines if line.startswith(f"MNT_OK {phase} ")}
        for check in EXPECTED[phase]:
            if check not in ok:
                failures.append(f"{phase}: missing {check}")
        checks += len(EXPECTED[phase])
        failures += [line for line in lines if line.startswith("MNT_FAIL")]
        # The paths the test asks for on purpose (missing-fails, unknown-mount-fails, fallback-setting-off) make the engine log an error.
        expected_errors = ("mount://tmount/nope.png", "mount://nomount/x.png", "mount://tmount/slow/slow.bin", "mount://tmount/tex/pic.bmp")
        failures += [f"{phase}: {line}" for line in mounts_fixtures.problems(lines, ignore=expected_errors)]
        if phase == "write":
            # One warning per mount that names it, however many resources were replaced.
            for ident, why in (("tmount", "is disabled"), ("notinstalled", "is not installed")):
                warned = [line for line in lines if f"Mount '{ident}'" in line and why in line and "replaced by placeholders" in line]
                if len(warned) != 1:
                    failures.append(f"{phase}: {len(warned)} placeholder warnings for mount '{ident}', expected 1")
        if f"MNT_DONE {phase}" not in lines:
            failures.append(f"{phase}: did not finish")
        if result.returncode:
            failures.append(f"{phase}: exit code {result.returncode}")
        print(f"===== {phase} =====")
        for line in lines:
            if line.startswith("MNT_") or "ERROR" in line or "Mount" in line:
                print(line)
    return checks, failures


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument(
        "--engine",
        type=Path,
        default=default_engine(),
        help="Iron editor binary (default: $IRON_ENGINE, else the newest bin/ build, else the installed app)",
    )
    parser.add_argument("--runs", type=int, default=1, help="how many times to repeat the test")
    parser.add_argument("--timeout", type=float, default=300.0, help="timeout in seconds for each step")
    parser.add_argument("--keep", action="store_true", help="keep the staged project")
    args = parser.parse_args()
    engine = Path(args.engine).resolve()

    failed = False
    for run in range(1, args.runs + 1):
        run_dir = Path(tempfile.mkdtemp(prefix="iron-mounts-"))
        try:
            checks, failures = run_once(engine, run_dir, args.timeout)
        finally:
            if args.keep:
                print(f"staged project kept at {run_dir}")
            else:
                shutil.rmtree(run_dir, ignore_errors=True)
        print(f"run {run}/{args.runs}: {checks - sum(1 for f in failures if ': missing ' in f)}/{checks} checks passed")
        for message in failures:
            print("FAIL", message)
        failed = failed or bool(failures)
    if failed:
        raise SystemExit("MNT_TEST_FAIL")
    print("MNT_TEST_PASS")


if __name__ == "__main__":
    sys.exit(main())
