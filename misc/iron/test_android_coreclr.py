#!/usr/bin/env python3
"""Desktop proxy test for the CoreCLR start path that Android uses.

On Android the game cannot use hostfxr: the export only ships libcoreclr.so, libclrjit.so and the
libSystem.*.so libraries, there is no libhostfxr/libhostpolicy. GDMono then loads libcoreclr directly and
calls coreclr_initialize with explicit runtime properties (TRUSTED_PLATFORM_ASSEMBLIES,
APP_CONTEXT_BASE_DIRECTORY, NATIVE_DLL_SEARCH_DIRECTORIES, PLATFORM_RESOURCE_ROOTS).

The same code path runs on desktop whenever libhostfxr is not next to the assemblies. This test builds a small
C# project, publishes it self-contained for linux-x64, deletes libhostfxr.so and libhostpolicy.so from the
publish directory and runs it with the given template binary. It asserts that the game starts through
coreclr_initialize and that its _Ready, signal and _Process output appears.

Negative note: the previous call form, coreclr_initialize(nullptr, nullptr, 0, nullptr, nullptr, ...), only
worked on MonoVM (which ignores properties). Against a real CoreCLR it asserts in exports.cpp
(`length != 0`, the exe path) and kills the process.

Requirements: the .NET 11 SDK on PATH (or --dotnet), network access to NuGet (the self-contained publish
downloads Microsoft.NETCore.App.Runtime.linux-x64), and a local NuGet feed with Godot.NET.Sdk and GodotSharp.
Create the feed with:

    python3 modules/mono/build_scripts/build_assemblies.py --godot-output-dir bin \\
        --godot-platform linuxbsd --push-nupkgs-local <nupkgs dir> --no-documentation

Usage:
    python3 misc/iron/test_android_coreclr.py --template-binary bin/iron.linuxbsd.template_debug.x86_64.llvm.mono \\
        --nupkgs <nupkgs dir>
"""

import argparse
import base64
import hashlib
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

PROJECT_NAME = "AndroidCoreClrProbe"

PROJECT_FILE = f"""_custom_features="dotnet"
config_version=5

[application]

config/name="{PROJECT_NAME}"
run/main_scene="res://Main.tscn"

[dotnet]

project/assembly_name="{PROJECT_NAME}"
"""

CSPROJ = """<Project Sdk="Godot.NET.Sdk/{version}">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <EnableDynamicLoading>true</EnableDynamicLoading>
  </PropertyGroup>
</Project>
"""

NUGET_CONFIG = """<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="{feed}" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
"""

SCENE = """[gd_scene load_steps=2 format=3]

[ext_resource type="Script" path="res://Main.cs" id="1"]

[node name="Main" type="Node3D"]
script = ExtResource("1")
"""

SCRIPT = """using System;
using Godot;

public partial class Main : Node3D
{
    [Signal] public delegate void HitEventHandler(int amount);

    private int _frames;

    public override void _Ready()
    {
        GD.Print($"READY dotnet={System.Environment.Version} fw={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
        Hit += amount => GD.Print($"SIGNAL hit {amount}");
        EmitSignal(SignalName.Hit, 5);
    }

    public override void _Process(double delta)
    {
        _frames++;
        if (_frames == 3)
        {
            GD.Print("PROCESS 3 frames");
            GetTree().Quit();
        }
    }
}
"""


def write_pck(path: Path, files: dict[str, bytes]):
    """Writes a format v3 pack: header, file data, directory. `files` maps "res://" paths to bytes."""
    import struct

    header_size = 4 + 4 * 4 + 4 + 8 + 8 + 16 * 4
    data = bytearray()
    entries = []
    for res_path, content in files.items():
        entries.append((res_path, header_size + len(data), len(content)))
        data += content
    directory = bytearray(struct.pack("<I", len(entries)))
    for res_path, offset, size in entries:
        raw = res_path.encode("utf-8")
        directory += (
            struct.pack("<I", len(raw)) + raw + struct.pack("<QQ", offset, size) + bytes(16) + struct.pack("<I", 0)
        )
    flags = 2  # PACK_REL_FILEBASE
    header = struct.pack("<IIIIII", 0x43504447, 3, 4, 0, 0, flags)
    header += struct.pack("<QQ", 0, header_size + len(data)) + bytes(16 * 4)
    path.write_bytes(bytes(header) + bytes(data) + bytes(directory))


def run_game(engine: Path, cwd: Path, env: dict[str, str]):
    try:
        result = run(
            [str(engine), "--headless", "--verbose"],
            cwd=cwd,
            env=env,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            timeout=60,
        )
    except subprocess.TimeoutExpired as timeout:
        partial = timeout.stdout or b""
        print(partial.decode(errors="replace") if isinstance(partial, bytes) else partial)
        raise RuntimeError("the game did not exit within 60 seconds")
    return result.stdout, result.returncode


def game_checks(out: str, returncode: int) -> dict[str, bool]:
    return {
        "coreclr found": "Found coreclr:" in out,
        ".NET: CoreCLR initialized": ".NET: CoreCLR initialized" in out,
        ".NET: GodotPlugins initialized": ".NET: GodotPlugins initialized" in out,
        "_Ready output": re.search(r"READY dotnet=11\.\S+ fw=\.NET 11\.", out) is not None,
        "signal output": "SIGNAL hit 5" in out,
        "_Process output": "PROCESS 3 frames" in out,
        "clean exit": returncode == 0,
    }


def report(label: str, checks: dict[str, bool]):
    failed = [name for name, ok in checks.items() if not ok]
    for name, ok in checks.items():
        print(("PASS  " if ok else "FAIL  ") + f"[{label}] {name}")
    if failed:
        raise RuntimeError(f"[{label}] failed checks: " + ", ".join(failed))


def run(cmd, **kwargs):
    print("+", " ".join(str(c) for c in cmd), flush=True)
    return subprocess.run(cmd, text=True, **kwargs)


def find_dotnet(explicit):
    if explicit:
        return str(explicit)
    found = shutil.which("dotnet")
    if found:
        return found
    root = Path(os.environ.get("DOTNET_ROOT", "/root/.dotnet")) / "dotnet"
    if root.exists():
        return str(root)
    raise SystemExit("dotnet not found, pass --dotnet")


def sdk_version(nupkgs: Path) -> str:
    for p in nupkgs.glob("Godot.NET.Sdk.*.nupkg"):
        m = re.fullmatch(r"Godot\.NET\.Sdk\.(.+)\.nupkg", p.name)
        if m:
            return m.group(1)
    raise SystemExit(f"No Godot.NET.Sdk package in {nupkgs}")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument(
        "--template-binary", required=True, type=Path, help="linuxbsd template_debug binary with the mono module"
    )
    parser.add_argument("--nupkgs", required=True, type=Path, help="local NuGet feed with Godot.NET.Sdk and GodotSharp")
    parser.add_argument("--dotnet", type=Path, help="dotnet executable (default: PATH or DOTNET_ROOT)")
    parser.add_argument(
        "--nuget-packages",
        type=Path,
        help="NuGet package cache to use (default: a fresh one, which downloads the runtime pack)",
    )
    parser.add_argument("--keep", action="store_true", help="keep the temporary work directory")
    args = parser.parse_args()

    template = args.template_binary.resolve()
    nupkgs = args.nupkgs.resolve()
    dotnet = find_dotnet(args.dotnet)
    version = sdk_version(nupkgs)

    work = Path(tempfile.mkdtemp(prefix="iron-coreclr-proxy-"))
    try:
        project = work / "project"
        project.mkdir()
        (project / "project.iron").write_text(PROJECT_FILE)
        (project / f"{PROJECT_NAME}.csproj").write_text(CSPROJ.format(version=version))
        (project / "NuGet.Config").write_text(NUGET_CONFIG.format(feed=nupkgs))
        (project / "Main.tscn").write_text(SCENE)
        (project / "Main.cs").write_text(SCRIPT)

        env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")
        env["DOTNET_ROOT"] = str(Path(dotnet).resolve().parent)
        # A private package cache: a stale Godot.NET.Sdk/GodotSharp of the same version in the shared
        # ~/.nuget cache (e.g. from an older build of the feed) would silently be used instead of the feed.
        env["NUGET_PACKAGES"] = (
            args.nuget_packages.resolve().as_posix() if args.nuget_packages else str(work / "nuget-packages")
        )

        publish = work / "publish"
        result = run(
            [
                dotnet,
                "publish",
                f"{PROJECT_NAME}.csproj",
                "-c",
                "ExportDebug",
                "-r",
                "linux-x64",
                "--self-contained",
                "-p:GodotTargetPlatform=linuxbsd",
                "-o",
                str(publish),
            ],
            cwd=project,
            env=env,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
        )
        if result.returncode != 0:
            print(result.stdout)
            raise RuntimeError("dotnet publish failed")

        for required in ("libcoreclr.so", "libclrjit.so", f"{PROJECT_NAME}.dll", f"{PROJECT_NAME}.runtimeconfig.json"):
            if not (publish / required).exists():
                raise RuntimeError(f"publish output is missing {required}")
        # CoreCLR only, no host libraries: the engine has to start the runtime itself.
        for host_lib in ("libhostfxr.so", "libhostpolicy.so"):
            (publish / host_lib).unlink(missing_ok=True)

        app = work / "app"
        app.mkdir()
        engine = app / "iron-template"
        shutil.copy2(template, engine)
        data_dir = app / f"data_{PROJECT_NAME}_linuxbsd_x86_64"
        shutil.copytree(publish, data_dir)

        # Export templates run a project from a pack next to the executable.
        write_pck(
            app / "iron-template.pck",
            {
                "res://project.iron": (project / "project.iron").read_bytes(),
                "res://Main.tscn": (project / "Main.tscn").read_bytes(),
                "res://Main.cs": (project / "Main.cs").read_bytes(),
            },
        )

        # Phase 1: assemblies in a data directory next to the executable.
        out, returncode = run_game(engine, app, env)
        report(
            "data directory",
            game_checks(out, returncode)
            | {
                "libhostfxr was not used": "Found hostfxr" not in out and ".NET: hostfxr initialized" not in out,
                "no extraction": "Extracted the published assemblies" not in out,
            },
        )

        # Phase 2: assemblies packed in the pck (as the Android export does), extracted on start.
        # The Android export stores them at res://.iron/mono/publish/<arch>/ next to a manifest of SHA512
        # hashes and the engine extracts them when the manifest differs from the extracted one.
        packed = {
            "res://project.iron": (project / "project.iron").read_bytes(),
            "res://Main.tscn": (project / "Main.tscn").read_bytes(),
            "res://Main.cs": (project / "Main.cs").read_bytes(),
        }
        manifest = []
        for file in sorted(publish.rglob("*")):
            if file.is_file():
                rel = file.relative_to(publish).as_posix()
                content = file.read_bytes()
                packed[f"res://.iron/mono/publish/x86_64/{rel}"] = content
                manifest.append(f"{rel}\t{base64.b64encode(hashlib.sha512(content).digest()).decode()}\n")
        packed["res://.iron/mono/publish/x86_64/.dotnet-publish-manifest"] = "".join(manifest).encode()

        app2 = work / "app2"
        app2.mkdir()
        engine2 = app2 / "iron-template"
        shutil.copy2(template, engine2)
        write_pck(app2 / "iron-template.pck", packed)
        cache = work / "cache"
        env2 = dict(env, XDG_CACHE_HOME=str(cache))

        out, returncode = run_game(engine2, app2, env2)
        report(
            "pck, first start",
            game_checks(out, returncode)
            | {
                "extracted from the pck": "Extracted the published assemblies" in out,
                "no half-extracted directory left": not list(cache.rglob("*.tmp")),
            },
        )

        out, returncode = run_game(engine2, app2, env2)
        report(
            "pck, second start",
            game_checks(out, returncode)
            | {
                "reused the extracted assemblies": "Extracted the published assemblies" not in out,
            },
        )

        # A different manifest (a new export) wipes the old data and extracts again.
        packed["res://.iron/mono/publish/x86_64/.dotnet-publish-manifest"] += b"changed\t0\n"
        write_pck(app2 / "iron-template.pck", packed)
        out, returncode = run_game(engine2, app2, env2)
        report(
            "pck, changed manifest",
            game_checks(out, returncode)
            | {
                "extracted again": "Extracted the published assemblies" in out,
            },
        )

        print("ANDROID_CORECLR_PROXY_PASS: coreclr_initialize path started the game without hostfxr")
    finally:
        if args.keep:
            print("work directory kept:", work)
        else:
            shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        print(f"ANDROID_CORECLR_PROXY_FAIL: {error}", file=sys.stderr)
        sys.exit(1)
