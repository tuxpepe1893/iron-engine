import argparse
import json
import os
import queue
import re
import subprocess
import sys
import threading
import time
import uuid
import zipfile
from pathlib import Path
from xml.sax.saxutils import escape

sys.path.insert(0, str(Path(__file__).resolve().parents[4] / "misc/iron"))
from engine_defaults import default_engine  # noqa: E402

ROOT = Path(__file__).resolve().parents[4]

# How long the game runs undisturbed after its compiler is ready before the first save: the compiler's first build must not reload it.
IDLE_SECONDS = 8

# The engine prints one line per reload:
#   C# hot reload Applied: <generation> [swap] (save-to-applied 1234 ms; watch 52 ms, compile 1100 ms, ...)
REPORT = re.compile(
    r"C# hot reload (?P<status>\w+): (?P<generation>\S*) \[(?P<kind>\w+)\] \(save-to-applied (?P<ms>\d+) ms; (?P<stages>[^)]*)\)"
)


def main():
    parser = argparse.ArgumentParser(
        description="Live C# hot reload check against a running engine, with per-save latency."
    )
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--editor", action="store_true")
    parser.add_argument(
        "--failure-first",
        action="store_true",
        help="start with a compile error (same as a leading 'error' in --sequence)",
    )
    parser.add_argument(
        "--cycles",
        type=int,
        default=1,
        help="saves of the default sequence: each edits the method body and adds a field",
    )
    parser.add_argument(
        "--sequence",
        help="comma-separated saves, one per cycle: body (edit one method body), lambda (edit it and add a lambda to it: always a swap, because a delta that adds members can crash the runtime), field (add a field and edit a body), error (a compile error that must be rejected and then fixed by the next save)",
    )
    parser.add_argument(
        "--compiler", choices=["auto", "service", "dotnet"], help="IRON_CSHARP_HOT_RELOAD_COMPILER for the run"
    )
    parser.add_argument(
        "--require-delta", action="store_true", help="fail unless every body save is applied as a delta"
    )
    parser.add_argument("--delta-target-ms", type=int, default=500, help="warn when a delta save takes longer")
    parser.add_argument(
        "--delta-budget-ms", type=int, default=1000, help="fail when a delta save takes longer (hard budget under load)"
    )
    parser.add_argument(
        "--swap-budget-ms", type=int, default=0, help="fail when a swap save takes longer (0 = no budget)"
    )
    parser.add_argument(
        "--defaults",
        action="store_true",
        help="leave IRON_CSHARP_HOT_RELOAD unset so the dotnet/hot_reload/enabled default turns hot reload on, set dotnet/hot_reload/log_level=verbose "
        "in the project and require the migration summary of a swap in the game's output",
    )
    parser.add_argument(
        "--disabled",
        action="store_true",
        help="run with IRON_CSHARP_HOT_RELOAD=0 and require that the game starts without hot reload (the variable beats the project setting)",
    )
    parser.add_argument(
        "--inherited",
        action="store_true",
        help="start the game with the hot reload variables an editor exports (listed in IRON_CSHARP_SETTINGS_ENV) while the project "
        "setting dotnet/hot_reload/enabled is off: the game must follow its own setting and start without hot reload",
    )
    parser.add_argument(
        "--no-source",
        action="store_true",
        help="leave IRON_CSHARP_HOT_RELOAD unset and delete the .csproj after the build: the game must load the assembly "
        "the plain way, warn that hot reload is off and still run",
    )
    parser.add_argument(
        "--module-initializer",
        action="store_true",
        help="leave IRON_CSHARP_HOT_RELOAD unset and give the game assembly a [ModuleInitializer]: hot reload cannot stage it, so the game must load "
        "the plain way (the initializer runs), warn once naming the assembly and the fix, and still run",
    )
    parser.add_argument(
        "--library",
        action="store_true",
        help="a two-project solution: the game references a class library (ProjectReference) and every save edits the library, "
        "which the in-process compiler must compile, watch and reload together with the game",
    )
    parser.add_argument("--json", type=Path, help="write the per-cycle latency records here")
    args = parser.parse_args()

    sequence = [
        token.strip() for token in (args.sequence or ",".join(["field"] * args.cycles)).split(",") if token.strip()
    ]
    if args.failure_first and (not sequence or sequence[0] != "error"):
        sequence.insert(0, "error")
    for token in sequence:
        if token not in ("body", "lambda", "field", "error"):
            parser.error(f"unknown save '{token}' in --sequence")
    versions = sum(1 for token in sequence if token != "error")
    if versions == 0 or sequence[-1] == "error":
        parser.error("the sequence must end with a body or field save (it fixes the last compile error)")

    engine = args.engine.resolve()
    project = ROOT / "bin" / "hotreload-tests" / uuid.uuid4().hex
    project.mkdir(parents=True)
    managed = engine.parent / "GodotSharp/Api/Debug"
    # Validate the generator shipped with this engine, including on a fresh
    # checkout where no Debug generator has been built locally.
    package = next((engine.parent / "GodotSharp/Tools/nupkgs").glob("Godot.SourceGenerators.*.nupkg"))
    generator = project / "Godot.SourceGenerators.dll"
    with zipfile.ZipFile(package) as archive:
        entry = next(name for name in archive.namelist() if name.endswith("/Godot.SourceGenerators.dll"))
        generator.write_bytes(archive.read(entry))
    source = Path(__file__).with_name("Live.cs").read_text()
    library = project.with_name(project.name + "-lib")
    lib_source = "public static class LiveLib\n{\n    public static int Version() => 1;\n}\n"
    if args.library:
        library.mkdir()
        (library / "LiveLib.cs").write_text(lib_source)
        (library / "LiveLib.csproj").write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup></Project>'
        )
        source = source.replace("private int Version() => 1;", "private int Version() => LiveLib.Version();")
    if args.module_initializer:
        source += (
            "\nstatic class LiveInitializer\n{\n    [System.Runtime.CompilerServices.ModuleInitializer]\n"
            '    public static void Init() => System.Console.WriteLine("IRON_HOT_RELOAD_LIVE_INITIALIZER");\n}\n'
        )
    reference = f'<ProjectReference Include="{escape(str(library / "LiveLib.csproj"))}" />' if args.library else ""
    if args.editor:
        source = source.replace("public partial class Live", "[Tool]\npublic partial class Live")
    (project / "Live.cs").write_text(source)
    log_level = 'hot_reload/log_level="verbose"\n' if args.defaults else 'hot_reload/enabled=false\n' if args.inherited else ""
    (project / "project.iron").write_text(
        f'config_version=5\n_custom_features="dotnet"\n[application]\nconfig/name="IronHotReloadLive"\nconfig/features=PackedStringArray("C#", "GL Compatibility")\nrun/main_scene="res://Live.tscn"\n[dotnet]\nproject/assembly_name="IronHotReloadLive"\n{log_level}[rendering]\nrenderer/rendering_method="gl_compatibility"\n'
    )
    (project / "Live.tscn").write_text(
        '[gd_scene load_steps=2 format=3]\n[ext_resource type="Script" path="res://Live.cs" id="1"]\n[node name="Live" type="Node3D"]\nscript = ExtResource("1")\n'
    )
    (project / "IronHotReloadLive.csproj").write_text(f'''<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><TargetFramework>net11.0</TargetFramework><Nullable>enable</Nullable><DefineConstants Condition="'$(Configuration)' == 'ExportDebug'">$(DefineConstants);DEBUG</DefineConstants><EnableDynamicLoading>true</EnableDynamicLoading><EnableDefaultCompileItems>false</EnableDefaultCompileItems><DisableImplicitGodotGeneratorReferences>true</DisableImplicitGodotGeneratorReferences><DisableImplicitGodotSharpReferences>true</DisableImplicitGodotSharpReferences><RollForward>LatestMajor</RollForward><GodotProjectDir>$(MSBuildProjectDirectory)/</GodotProjectDir><BaseIntermediateOutputPath>.iron/mono/temp/obj/</BaseIntermediateOutputPath><OutputPath>.iron/mono/temp/bin/Debug/</OutputPath><AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath></PropertyGroup>
<ItemGroup><Compile Include="Live.cs" /><CompilerVisibleProperty Include="GodotProjectDir" />
<Reference Include="GodotSharp"><HintPath>{escape(str(managed / "GodotSharp.dll"))}</HintPath></Reference>
<Reference Include="Iron.HotReload"><HintPath>{escape(str(managed / "Iron.HotReload.dll"))}</HintPath></Reference>
<Analyzer Include="{escape(str(generator))}" />{reference}</ItemGroup></Project>''')
    build = subprocess.run(
        ["dotnet", "build", str(project / "IronHotReloadLive.csproj"), "--nologo"],
        cwd=ROOT,
        capture_output=True,
        text=True,
    )
    (project / "build.log").write_text(build.stdout + build.stderr)
    if build.returncode:
        raise RuntimeError(build.stdout + build.stderr)
    env = dict(
        os.environ,
        IRON_HOT_RELOAD_TEST_CYCLES=str(versions),
        IRON_CSHARP_HOT_RELOAD="1",
        IRON_CSHARP_PROJECT=str(project / "IronHotReloadLive.csproj"),
    )
    if args.defaults or args.no_source or args.module_initializer:
        del env["IRON_CSHARP_HOT_RELOAD"]
    if args.no_source:
        del env["IRON_CSHARP_PROJECT"]
        (project / "IronHotReloadLive.csproj").unlink()
    if args.disabled:
        env["IRON_CSHARP_HOT_RELOAD"] = "0"
    if args.inherited:
        env["IRON_CSHARP_SETTINGS_ENV"] = "IRON_CSHARP_HOT_RELOAD"
    if args.compiler:
        env["IRON_CSHARP_HOT_RELOAD_COMPILER"] = args.compiler
    command = [str(engine), "--headless", "--path", str(project)]
    if args.editor:
        command += ["--editor", str(project / "Live.tscn")]
    process = subprocess.Popen(command, cwd=ROOT, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    lines = queue.Queue()

    def read():
        for line in process.stdout:
            lines.put((time.time(), line))
        lines.put((time.time(), None))

    reader = threading.Thread(target=read, daemon=True)
    reader.start()

    state = {"added": False, "version": 1}

    def render(token, version):
        text = source
        if token == "error":
            return text + "\n#error intentional reload compiler failure\n"
        if token == "field":
            state["added"] = True
        if token == "lambda":
            text = text.replace("private int Version() => 1;", f"private int Version() {{ System.Func<int, int> twice = x => x * 2; return twice({version}) / 2; }}")
        else:
            text = text.replace("private int Version() => 1;", f"private int Version() => {version};")
        if state["added"]:
            text = text.replace(
                "private int AddedValue() => 0;", "private int _added = 99;\n    private int AddedValue() => _added;"
            )
            text = text.replace("private int ExpectedAdded() => 0;", "private int ExpectedAdded() => 99;")
        return text

    records = []
    current = None
    passed = False
    failure = None
    deadline = time.monotonic() + 120 * len(sequence)

    def render_library(token, version):
        if token == "error":
            return lib_source + "\n#error intentional reload compiler failure\n"
        if token == "field":
            state["added"] = True
        text = lib_source.replace("Version() => 1;", f"Version() => {version};")
        if state["added"]:
            text = text.replace("public static int Version()", "public static int Added = 99;\n    public static int Version()")
        return text

    def save(index):
        token = sequence[index]
        version = state["version"] + (0 if token == "error" else 1)
        if args.library:
            (library / "LiveLib.cs").write_text(render_library(token, version))
        else:
            (project / "Live.cs").write_text(render(token, version))
        saved = time.time()
        if token != "error":
            state["version"] = version
        return {
            "index": index,
            "token": token,
            "version": version,
            "saved": saved,
            "applied": None,
            "effect": None,
            "kind": None,
            "engine_ms": None,
            "stages": None,
            "status": None,
        }

    started = False
    awaiting_ready = None
    compiler_seen = False
    ready_at = None
    try:
        with (project / "runtime.log").open("w") as log:
            while time.monotonic() < deadline:
                if ready_at is not None and current is None and time.monotonic() - ready_at > IDLE_SECONDS:
                    # The game was left alone with its compiler ready: nothing was reloaded. Now the first edit.
                    ready_at = None
                    current = save(0)
                try:
                    stamp, line = lines.get(timeout=1)
                except queue.Empty:
                    if awaiting_ready is not None and ready_at is None and time.monotonic() - awaiting_ready > 120:
                        failure = "the in-process compiler never became ready"
                        break
                    continue
                if line is None:
                    break
                print(line, end="", flush=True)
                log.write(line)
                log.flush()
                if (args.disabled or args.inherited) and "IRON_HOT_RELOAD_LIVE_READY" in line:
                    if "C# hot reload ready" in (project / "runtime.log").read_text():
                        raise RuntimeError(f"Hot reload started although it is turned off; evidence: {project}")
                    print("LIVE_DISABLED hot reload stayed off", flush=True)
                    return
                if args.module_initializer and "IRON_HOT_RELOAD_LIVE_READY" in line:
                    text = (project / "runtime.log").read_text()
                    warning = [l for l in text.splitlines() if "module initializer" in l]
                    if (
                        "C# hot reload ready" in text
                        or "IRON_HOT_RELOAD_LIVE_INITIALIZER" not in text
                        or len(warning) != 1
                        or not all(part in warning[0] for part in ("IronHotReloadLive", "Remove the initializer", "dotnet/hot_reload/enabled"))
                    ):
                        raise RuntimeError(f"An assembly with a module initializer must load without hot reload, run the initializer and warn once with the fix; evidence: {project}")
                    print("LIVE_MODULE_INITIALIZER game ran without hot reload", flush=True)
                    return
                if args.no_source and "IRON_HOT_RELOAD_LIVE_READY" in line:
                    text = (project / "runtime.log").read_text()
                    if "C# hot reload ready" in text or "C# hot reload is off: the source project" not in text:
                        raise RuntimeError(f"A project without a .csproj must run with a warning and no hot reload; evidence: {project}")
                    print("LIVE_NO_SOURCE game ran without hot reload", flush=True)
                    return
                if "IRON_HOT_RELOAD_LIVE_READY" in line and not started:
                    started = True
                    if args.compiler == "dotnet":
                        # Allow the source watcher to finish evaluating the project before the first save.
                        time.sleep(2)
                        current = save(0)
                    else:
                        awaiting_ready = ready_at = time.monotonic()
                        if not compiler_seen:
                            ready_at = None
                    continue
                if "in-process compiler ready" in line or "using dotnet build" in line:
                    compiler_seen = True
                    if awaiting_ready is not None and ready_at is None and current is None:
                        ready_at = time.monotonic()
                    continue
                match = REPORT.search(line)
                if match and current is None:
                    failure = f"a game nobody edited was reloaded: {line.strip()}"
                    break
                if match and current is not None and current["applied"] is None:
                    status = match.group("status")
                    current.update(
                        status=status,
                        applied=stamp,
                        kind=match.group("kind"),
                        engine_ms=int(match.group("ms")),
                        stages=match.group("stages"),
                    )
                    if current["token"] == "error":
                        if status != "Rejected":
                            failure = f"the compile error was {status}, not Rejected"
                            break
                        records.append(current)
                        report_cycle(current)
                        time.sleep(0.3)
                        current = save(current["index"] + 1)
                    elif status != "Applied":
                        failure = f"save {current['index'] + 1} ({current['token']}) was {status}: {line.strip()}"
                        break
                    continue
                if "IRON_HOT_RELOAD_LIVE_STEP:" in line or "IRON_HOT_RELOAD_LIVE_PASS" in line:
                    if current is not None and current["token"] != "error" and current["effect"] is None:
                        current["effect"] = stamp
                        records.append(current)
                        report_cycle(current)
                    if "IRON_HOT_RELOAD_LIVE_PASS" in line:
                        passed = True
                        continue
                    time.sleep(0.3)
                    current = save(current["index"] + 1)
                    continue
                if "C# hot reload Rejected" in line or "IRON_HOT_RELOAD_LIVE_FAIL" in line:
                    failure = line.strip()
                    break
        if failure or not passed or len(records) != len(sequence):
            raise RuntimeError(f"Live reload failed{': ' + failure if failure else ''}; evidence: {project}")
        process.wait(timeout=15)
        if process.returncode != 0:
            raise RuntimeError(f"Live reload process exited with {process.returncode}")
        if args.library and "2 project(s)" not in (project / "runtime.log").read_text():
            raise RuntimeError(f"The in-process compiler did not compile the library project; evidence: {project}")
        check_budgets(args, records, project)
        if args.defaults and any(r["kind"] == "swap" for r in records):
            if not re.search(r"C# hot reload: Migrated \d+ instances", (project / "runtime.log").read_text()):
                raise RuntimeError(f"No migration summary in the output of a swap with log_level=verbose; evidence: {project}")
        if args.json:
            args.json.write_text(json.dumps(records, indent=2))
        (project / "latency.json").write_text(json.dumps(records, indent=2))
        print(f"LIVE_EVIDENCE={project}")
    finally:
        if process.poll() is None:
            process.terminate()
            process.wait(timeout=10)


def ms(later, earlier):
    return None if later is None or earlier is None else round((later - earlier) * 1000)


def report_cycle(record):
    record["saved_to_applied_ms"] = ms(record["applied"], record["saved"])
    record["saved_to_effect_ms"] = ms(record["effect"], record["saved"])
    print(
        f"LIVE_LATENCY cycle={record['index'] + 1} save={record['token']} status={record['status']} kind={record['kind']} "
        f"save_to_applied_ms={record['saved_to_applied_ms']} save_to_effect_ms={record['saved_to_effect_ms']} "
        f"engine_save_to_applied_ms={record['engine_ms']} stages=[{record['stages']}]",
        flush=True,
    )


def check_budgets(args, records, project):
    problems = []
    # The game starts from the build `dotnet build` made; the in-process compiler's image becomes the baseline at the first change it applies,
    # as a complete assembly, and deltas follow.
    first = next((r for r in records if r["status"] == "Applied"), None)
    if args.compiler != "dotnet" and first is not None and first["kind"] != "swap":
        problems.append(f"cycle {first['index'] + 1} ({first['token']}): the first change was applied as {first['kind']}, not as a swap that adopts the compiler's build")
    for record in records:
        latency = record["saved_to_applied_ms"]
        label = f"cycle {record['index'] + 1} ({record['token']}, {record['kind']})"
        if record is first and args.compiler != "dotnet":
            pass
        elif record["token"] == "body" and args.require_delta and record["kind"] != "delta":
            problems.append(f"{label}: a method-body save was applied as {record['kind']}, not as a delta")
        if record["kind"] == "delta":
            if latency > args.delta_budget_ms:
                problems.append(f"{label}: {latency} ms exceeds the {args.delta_budget_ms} ms delta budget")
            elif latency > args.delta_target_ms:
                print(f"WARNING {label}: {latency} ms is over the {args.delta_target_ms} ms delta target", flush=True)
        elif record["token"] in ("field", "lambda") and record["kind"] != "swap":
            problems.append(f"{label}: a save that adds a field or a lambda must be a swap")
        elif record["kind"] == "swap" and args.swap_budget_ms and latency > args.swap_budget_ms:
            problems.append(f"{label}: {latency} ms exceeds the {args.swap_budget_ms} ms swap budget")
    if problems:
        raise RuntimeError("Latency budget failed:\n  " + "\n  ".join(problems) + f"\nevidence: {project}")
    kinds = {}
    for record in records:
        if record["status"] == "Applied":
            kinds.setdefault(record["kind"], []).append(record["saved_to_applied_ms"])
    for kind, values in kinds.items():
        values.sort()
        print(
            f"LIVE_SUMMARY kind={kind} n={len(values)} median_ms={values[len(values) // 2]} max_ms={values[-1]}",
            flush=True,
        )


if __name__ == "__main__":
    main()
