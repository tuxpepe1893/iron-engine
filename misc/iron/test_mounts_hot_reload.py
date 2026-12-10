#!/usr/bin/env python3
"""Hot reload of a game assembly that declares a mount, through the real Iron.HotReload path.

Starts the engine on a small game (misc/iron/mounts_hot_reload_tests) with IRON_CSHARP_HOT_RELOAD=1, so the game assembly is
loaded by Iron.HotReload's Generation and ReloadCoordinator, and edits the game's source while it runs:

  field  adds a field and changes a method body: a swap, the whole game assembly is replaced by a new one in a new load context.
         The mount of the old assembly is replaced by the new one (a new instance, from the new assembly), the player's settings
         (install path, enabled; user://mounts.json) are kept, the mount:// resources load again with the new code's content
         and the ones of the old mount left ResourceLoader's cache, and the old load context becomes collectable (the mount
         host and the resource cache keep nothing of it alive).
  body   changes only a method body: a delta, applied to the loaded assembly. The mount is the same instance running the new
         code; refreshing it makes the resources the new code builds.

The game runs undisturbed for a few seconds after the in-process compiler is ready: an unedited game is never reloaded. The first save
adopts the compiler's build, so it is a swap whatever it changes (with --compiler dotnet there is no such step).

The game prints MNT_HR_* lines; this script checks them against what each save should have done. Prints MNT_HR_TEST_PASS.
"""

import argparse
import os
import queue
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import zipfile
from pathlib import Path
from xml.sax.saxutils import escape

from engine_defaults import default_engine

HERE = Path(__file__).resolve().parent
GAME = HERE / "mounts_hot_reload_tests"
ROOT = HERE.parents[1]
REPORT = re.compile(r"C# hot reload (?P<status>\w+): (?P<generation>\S*) \[(?P<kind>\w+)\]")
FIELD = re.compile(r'(\w+)=(".*?"|\S+)')


def parse_step(line):
    return {key: value.strip('"') for key, value in FIELD.findall(line)}


def render(sources, token, gen, added):
    mount = sources["HotMount.cs"].replace("private static int Gen() => 1;", f"private static int Gen() => {gen};")
    main = sources["HotMain.cs"]
    if added:
        # A field the running assembly does not have: the save cannot be a delta.
        fields = "".join(f"    private int _added{n} = {n};\n" for n in range(1, added + 1))
        main = main.replace("    private bool _failed;\n", "    private bool _failed;\n" + fields)
    return {"HotMount.cs": mount, "HotMain.cs": main}


# Seconds the game runs untouched once its compiler is ready; no reload may happen in them.
IDLE_SECONDS = 8


def check_step(token, gen, step, failures, expect_swap):
    expected = {
        "title": f"Hot Mount v{gen}",
        "replaced": str(expect_swap),
        "newAssembly": str(expect_swap),
        "installed": "True",
        "enabled": "True",
        "settingsPath": "True",
        "fileHasPath": "True",
        "text": f"hello v{gen}",
        "scene": f"HotScene{gen}",
        "evictedOld": "True",
        "sameTextInstance": "False",
    }
    for key, value in expected.items():
        if step.get(key) != value:
            failures.append(f"{token} save to v{gen}: {key} is {step.get(key)!r}, expected {value!r}")
    if step.get("state") not in ("Ready", "Pending", "Loading"):
        failures.append(f"{token} save to v{gen}: the mount is {step.get('state')}")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--sequence", default="field,body,field", help="comma separated saves: field (swap) or body (delta)")
    parser.add_argument("--compiler", choices=["auto", "service", "dotnet"], help="IRON_CSHARP_HOT_RELOAD_COMPILER for the run")
    parser.add_argument("--keep", action="store_true", help="keep the staged game")
    args = parser.parse_args()

    sequence = [token.strip() for token in args.sequence.split(",") if token.strip()]
    if not sequence or any(token not in ("field", "body") for token in sequence):
        parser.error("--sequence is a list of field and body")

    engine = args.engine.resolve()
    work = Path(tempfile.mkdtemp(prefix="iron-mounts-hr-"))
    try:
        return run(args, engine, work, sequence)
    finally:
        if args.keep:
            print(f"staged game kept at {work}")
        else:
            shutil.rmtree(work, ignore_errors=True)


def run(args, engine, work, sequence):
    project = work / "game"
    project.mkdir()
    content = work / "mount-files"
    content.mkdir()
    (content / "placeholder.txt").write_text("the mount needs an install directory that exists")
    managed = engine.parent / "GodotSharp/Api/Debug"
    package = next((engine.parent / "GodotSharp/Tools/nupkgs").glob("Godot.SourceGenerators.*.nupkg"))
    generator = project / "Godot.SourceGenerators.dll"
    with zipfile.ZipFile(package) as archive:
        entry = next(name for name in archive.namelist() if name.endswith("/Godot.SourceGenerators.dll"))
        generator.write_bytes(archive.read(entry))
    sources = {name: (GAME / name).read_text() for name in ("HotMount.cs", "HotMain.cs")}
    for name, text in sources.items():
        (project / name).write_text(text)
    for name in ("project.iron", "Main.tscn"):
        shutil.copy2(GAME / name, project / name)
    (project / "IronMountsHotReload.csproj").write_text(f'''<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><TargetFramework>net11.0</TargetFramework><Nullable>enable</Nullable><DefineConstants Condition="'$(Configuration)' == 'ExportDebug'">$(DefineConstants);DEBUG</DefineConstants><EnableDynamicLoading>true</EnableDynamicLoading><EnableDefaultCompileItems>false</EnableDefaultCompileItems><DisableImplicitGodotGeneratorReferences>true</DisableImplicitGodotGeneratorReferences><DisableImplicitGodotSharpReferences>true</DisableImplicitGodotSharpReferences><RollForward>LatestMajor</RollForward><GodotProjectDir>$(MSBuildProjectDirectory)/</GodotProjectDir><BaseIntermediateOutputPath>.iron/mono/temp/obj/</BaseIntermediateOutputPath><OutputPath>.iron/mono/temp/bin/Debug/</OutputPath><AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath></PropertyGroup>
<ItemGroup><Compile Include="HotMount.cs" /><Compile Include="HotMain.cs" /><CompilerVisibleProperty Include="GodotProjectDir" />
<Reference Include="GodotSharp"><HintPath>{escape(str(managed / "GodotSharp.dll"))}</HintPath></Reference>
<Reference Include="Iron.HotReload"><HintPath>{escape(str(managed / "Iron.HotReload.dll"))}</HintPath></Reference>
<Reference Include="Iron.Mounting"><HintPath>{escape(str(managed / "Iron.Mounting.dll"))}</HintPath></Reference>
<Analyzer Include="{escape(str(generator))}" /></ItemGroup></Project>''')
    env = dict(
        os.environ,
        IRON_MNT_HR_DIR=str(content),
        IRON_MNT_HR_CYCLES=str(len(sequence)),
        IRON_CSHARP_HOT_RELOAD="1",
        IRON_CSHARP_PROJECT=str(project / "IronMountsHotReload.csproj"),
        XDG_DATA_HOME=str(work / "xdg"),  # user://mounts.json starts empty
        NUGET_PACKAGES=str(work / "packages"),
    )
    if args.compiler:
        env["IRON_CSHARP_HOT_RELOAD_COMPILER"] = args.compiler
    build = subprocess.run(["dotnet", "build", str(project / "IronMountsHotReload.csproj"), "--nologo"], cwd=ROOT, env=env, capture_output=True, text=True)
    (work / "build.log").write_text(build.stdout + build.stderr)
    if build.returncode:
        print(build.stdout + build.stderr)
        raise SystemExit("MNT_HR_TEST_FAIL: building the game failed")

    process = subprocess.Popen(
        [str(engine), "--headless", "--audio-driver", "Dummy", "--path", str(project)],
        cwd=ROOT, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
    )
    lines = queue.Queue()

    def read():
        for line in process.stdout:
            lines.put((time.time(), line))
        lines.put((time.time(), None))

    threading.Thread(target=read, daemon=True).start()

    failures = []
    gen = 1
    added = 0
    saved = 0  # how many saves were made
    reports = []  # (status, kind) of each reload the engine printed
    steps_seen = 0
    unloaded = 0
    # The first change adopts the in-process compiler's build as a complete assembly; later body saves are deltas.
    swaps = [token == "field" or (index == 0 and args.compiler != "dotnet") for index, token in enumerate(sequence)]
    expected_unloads = sum(swaps)
    awaiting_ready = None
    compiler_seen = False
    ready_at = None
    started = False
    passed = False
    deadline = time.monotonic() + 150 * len(sequence) + 60
    log = (work / "runtime.log").open("w")
    pending_step = None  # after a save: the token we wait for the game to report

    def save(token):
        nonlocal gen, added, saved
        gen += 1
        if token == "field":
            added += 1
        for name, text in render(sources, token, gen, added).items():
            (project / name).write_text(text)
        saved += 1

    try:
        while time.monotonic() < deadline:
            if ready_at is not None and pending_step is None and time.monotonic() - ready_at > IDLE_SECONDS:
                ready_at = None
                pending_step = sequence[0]
                save(pending_step)
            try:
                _, line = lines.get(timeout=1)
            except queue.Empty:
                if awaiting_ready is not None and ready_at is None and pending_step is None and time.monotonic() - awaiting_ready > 120:
                    failures.append("the in-process compiler never became ready")
                    break
                continue
            if line is None:
                break
            print(line, end="", flush=True)
            log.write(line)
            log.flush()

            if "MNT_HR_READY" in line and not started:
                started = True
                ready = parse_step(line)
                if ready.get("text") != "hello v1" or ready.get("installed") != "True":
                    failures.append(f"the game did not start with its mount working: {line.strip()}")
                    break
                awaiting_ready = time.monotonic()
                ready_at = awaiting_ready if compiler_seen else None
                continue
            if "in-process compiler ready" in line or "using dotnet build" in line:
                compiler_seen = True
                if awaiting_ready is not None and ready_at is None and pending_step is None:
                    ready_at = time.monotonic()
                continue

            match = REPORT.search(line)
            if match:
                if saved == 0:
                    failures.append(f"a game nobody edited was reloaded: {line.strip()}")
                    break
                reports.append((match.group("status"), match.group("kind")))
                if match.group("status") != "Applied":
                    failures.append(f"a reload was {match.group('status')}: {line.strip()}")
                    break
                continue

            if line.startswith("MNT_HR_STEP"):
                steps_seen += 1
                step = parse_step(line)
                check_step(sequence[steps_seen - 1], gen, step, failures, swaps[steps_seen - 1])
                if failures:
                    break
                if steps_seen < len(sequence):
                    # The old load context of a swap must be collected before the next save, so a leak shows as a failure here.
                    if swaps[steps_seen - 1]:
                        pending_step = None
                        continue
                    time.sleep(0.3)
                    pending_step = sequence[steps_seen]
                    save(pending_step)
                continue
            if line.startswith("MNT_HR_UNLOADED"):
                unloaded += 1
                if steps_seen < len(sequence):
                    time.sleep(0.3)
                    pending_step = sequence[steps_seen]
                    save(pending_step)
                continue
            if line.startswith("MNT_HR_FAIL") or "Unhandled exception" in line or line.startswith(("ERROR:", "SCRIPT ERROR:")):
                failures.append(line.strip())
                break
            if line.startswith("MNT_HR_PASS"):
                passed = True
                break

        if not passed and not failures:
            failures.append("the game did not finish (timed out)")
        if passed:
            process.wait(timeout=30)
            if process.returncode:
                failures.append(f"the game exited with {process.returncode}")
            if steps_seen != len(sequence):
                failures.append(f"{steps_seen} reloads were seen, expected {len(sequence)}")
            if unloaded != expected_unloads:
                failures.append(f"{unloaded} old load contexts were unloaded, expected {expected_unloads}")
            kinds = [kind for _, kind in reports]
            expected_kinds = ["swap" if swap else "delta" for swap in swaps]
            if kinds != expected_kinds:
                failures.append(f"the engine applied the saves as {kinds}, expected {expected_kinds}")
    finally:
        if process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                process.kill()
        log.close()

    print(f"saves: {sequence}; reloads applied as {[kind for _, kind in reports]}; old load contexts unloaded: {unloaded}")
    for failure in failures:
        print("FAIL", failure)
    if failures:
        print(f"evidence: {work / 'runtime.log'}")
        print("MNT_HR_TEST_FAIL")
        return 1
    print("MNT_HR_TEST_PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
