"""Engine smoke test for Edit and Continue deltas: run `IRON_CSHARP_HOT_RELOAD=1 iron --headless` on a tiny game and
check that the engine-hosted .NET runtime accepts deltas (DOTNET_MODIFIABLE_ASSEMBLIES is set by the engine before the
runtime starts) and that DeltaApplier patches a collectible generation inside it. Silent: --headless only.

    python3 modules/mono/tests/Iron.HotReload.Delta.Tests/smoke/run_smoke.py --engine bin/iron.macos.editor.dev.arm64.mono
"""

import argparse
import os
import shutil
import subprocess
import sys
import uuid
import zipfile
from pathlib import Path
from xml.sax.saxutils import escape

sys.path.insert(0, str(Path(__file__).resolve().parents[5] / "misc/iron"))
from engine_defaults import default_engine  # noqa: E402

ROOT = Path(__file__).resolve().parents[5]
TESTS = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--timeout", type=int, default=120)
    parser.add_argument("--no-fixture", action="store_true", help="only report IsSupported, do not apply deltas")
    args = parser.parse_args()
    engine = args.engine.resolve()
    project = ROOT / "bin" / "delta-smoke" / uuid.uuid4().hex
    project.mkdir(parents=True)
    managed = engine.parent / "GodotSharp/Api/Debug"
    package = next((engine.parent / "GodotSharp/Tools/nupkgs").glob("Godot.SourceGenerators.*.nupkg"))
    generator = project / "Godot.SourceGenerators.dll"
    with zipfile.ZipFile(package) as archive:
        entry = next(name for name in archive.namelist() if name.endswith("/Godot.SourceGenerators.dll"))
        generator.write_bytes(archive.read(entry))
    shutil.copy(Path(__file__).with_name("DeltaSmoke.cs"), project / "DeltaSmoke.cs")
    (project / "project.iron").write_text(
        'config_version=5\n_custom_features="dotnet"\n[application]\nconfig/name="IronDeltaSmoke"\nconfig/features=PackedStringArray("C#", "GL Compatibility")\nrun/main_scene="res://DeltaSmoke.tscn"\n[dotnet]\nproject/assembly_name="IronDeltaSmoke"\n[rendering]\nrenderer/rendering_method="gl_compatibility"\n'
    )
    (project / "DeltaSmoke.tscn").write_text(
        '[gd_scene load_steps=2 format=3]\n[ext_resource type="Script" path="res://DeltaSmoke.cs" id="1"]\n[node name="DeltaSmoke" type="Node"]\nscript = ExtResource("1")\n'
    )
    (project / "IronDeltaSmoke.csproj").write_text(f'''<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><TargetFramework>net11.0</TargetFramework><Nullable>enable</Nullable><DefineConstants Condition="'$(Configuration)' == 'ExportDebug'">$(DefineConstants);DEBUG</DefineConstants><EnableDynamicLoading>true</EnableDynamicLoading><EnableDefaultCompileItems>false</EnableDefaultCompileItems><DisableImplicitGodotGeneratorReferences>true</DisableImplicitGodotGeneratorReferences><DisableImplicitGodotSharpReferences>true</DisableImplicitGodotSharpReferences><RollForward>LatestMajor</RollForward><GodotProjectDir>$(MSBuildProjectDirectory)/</GodotProjectDir><BaseIntermediateOutputPath>.iron/mono/temp/obj/</BaseIntermediateOutputPath><OutputPath>.iron/mono/temp/bin/Debug/</OutputPath><AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath></PropertyGroup>
<ItemGroup><Compile Include="DeltaSmoke.cs" /><CompilerVisibleProperty Include="GodotProjectDir" />
<Reference Include="GodotSharp"><HintPath>{escape(str(managed / "GodotSharp.dll"))}</HintPath></Reference>
<Reference Include="Iron.HotReload"><HintPath>{escape(str(managed / "Iron.HotReload.dll"))}</HintPath></Reference>
<Analyzer Include="{escape(str(generator))}" /></ItemGroup></Project>''')
    env = dict(
        os.environ,
        IRON_CSHARP_HOT_RELOAD="1",
        IRON_CSHARP_PROJECT=str(project / "IronDeltaSmoke.csproj"),
        DOTNET_CLI_USE_MSBUILD_SERVER="0",
    )
    env.pop("DOTNET_MODIFIABLE_ASSEMBLIES", None)  # the engine must set it itself
    if not args.no_fixture:
        fixture = project / "fixture"
        subprocess.run(
            ["dotnet", "run", "--project", str(TESTS), "--", "--emit-fixture", str(fixture)],
            cwd=ROOT,
            env=env,
            check=True,
        )
        env["IRON_DELTA_FIXTURE"] = str(fixture)
    build = subprocess.run(
        ["dotnet", "build", str(project / "IronDeltaSmoke.csproj"), "--nologo"],
        cwd=ROOT,
        env=env,
        capture_output=True,
        text=True,
    )
    (project / "build.log").write_text(build.stdout + build.stderr)
    if build.returncode:
        sys.exit(build.stdout + build.stderr)
    run = subprocess.run(
        [str(engine), "--headless", "--audio-driver", "Dummy", "--path", str(project)],
        cwd=ROOT,
        env=env,
        capture_output=True,
        text=True,
        timeout=args.timeout,
    )
    (project / "runtime.log").write_text(run.stdout + run.stderr)
    for line in (run.stdout + run.stderr).splitlines():
        if "IRON_DELTA_SMOKE" in line:
            print(line)
    if run.returncode != 0 or "IRON_DELTA_SMOKE_PASS" not in run.stdout:
        sys.exit(f"delta smoke failed (exit {run.returncode}); evidence: {project}")
    print(f"DELTA_SMOKE_EVIDENCE={project}")


if __name__ == "__main__":
    main()
