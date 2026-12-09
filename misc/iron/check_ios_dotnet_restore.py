#!/usr/bin/env python3
"""Dry-run check for the iOS NativeAOT package setup on .NET 11.

Packs Godot.NET.Sdk from this checkout, creates a throwaway project that uses it
with `-r ios-arm64 -p:PublishAot=true` and runs `dotnet restore`. Then it asserts
that the NativeAOT compiler pack (Microsoft.DotNet.ILCompiler, 11.x) and the iOS
NativeAOT runtime pack (Microsoft.NETCore.App.Runtime.NativeAOT.<rid>, 11.x) were
resolved and exist on disk.

This only proves that the packages are available and that iOS.props selects
NativeAOT. It runs on Linux, macOS and Windows and needs the .NET 11 SDK and
network access to NuGet. It does not compile or link anything: the native
compile and link step needs Xcode on macOS (unverified here).

Usage: python3 misc/iron/check_ios_dotnet_restore.py [--rid ios-arm64 ...] [--keep]
"""

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SDK_DIR = REPO / "modules/mono/editor/Godot.NET.Sdk/Godot.NET.Sdk"
IOS_PROPS = REPO / "modules/mono/editor/Godot.NET.Sdk/Godot.NET.Sdk/Sdk/iOS.props"
IOS_TARGETS = REPO / "modules/mono/editor/Godot.NET.Sdk/Godot.NET.Sdk/Sdk/iOS.targets"
DETECT_PY = REPO / "platform/ios/detect.py"

NUGET_CONFIG = """<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local-check" value="{feed}" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
"""

# The project uses the real SDK package. The GodotSharp packages are not needed to prove iOS
# package availability, so the implicit references are switched off.
PROJECT = """<Project Sdk="Godot.NET.Sdk/{sdk_version}">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <OutputType>Library</OutputType>
    <RuntimeIdentifier>{rid}</RuntimeIdentifier>
    <NativeLib>Shared</NativeLib>
    <DisableImplicitGodotSharpReferences>true</DisableImplicitGodotSharpReferences>
    <DisableImplicitGodotGeneratorReferences>true</DisableImplicitGodotGeneratorReferences>
    <EnableGodotDotNetPreview>false</EnableGodotDotNetPreview>
  </PropertyGroup>
</Project>
"""


def find_dotnet():
    candidates = []
    root = os.environ.get("DOTNET_ROOT")
    if root:
        candidates.append(Path(root) / "dotnet")
    which = shutil.which("dotnet")
    if which:
        candidates.append(Path(which))
    candidates.append(Path.home() / ".dotnet" / "dotnet")
    for c in candidates:
        if c.is_file():
            return str(c)
    return None


def run(cmd, cwd, env, check=True):
    print("+ " + " ".join(cmd), flush=True)
    r = subprocess.run(cmd, cwd=cwd, env=env, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    if r.stdout.strip():
        print(r.stdout.rstrip())
    if check and r.returncode != 0:
        raise SystemExit(f"FAIL: command exited with {r.returncode}")
    return r


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--rid", action="append", help="runtime identifier to restore (default: ios-arm64)")
    ap.add_argument("--keep", action="store_true", help="keep the temporary directory")
    ap.add_argument("--dotnet", help="path to the dotnet executable")
    args = ap.parse_args()
    rids = args.rid or ["ios-arm64"]

    dotnet = args.dotnet or find_dotnet()
    if not dotnet:
        raise SystemExit("FAIL: dotnet not found. Install the .NET 11 SDK and set DOTNET_ROOT or PATH.")
    env = dict(os.environ)
    env["DOTNET_ROOT"] = str(Path(dotnet).resolve().parent)
    env["PATH"] = env["DOTNET_ROOT"] + os.pathsep + env.get("PATH", "")
    env["DOTNET_NOLOGO"] = "1"
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    env["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1"
    env["MSBUILDDISABLENODEREUSE"] = "1"

    ver = subprocess.run([dotnet, "--version"], env=env, text=True, stdout=subprocess.PIPE).stdout.strip()
    print(f"dotnet {ver} at {dotnet}")
    if not ver.startswith("11."):
        raise SystemExit(f"FAIL: the .NET 11 SDK is required, found {ver}")

    # Static facts: min version agreement between the SDK and the engine.
    detect = DETECT_PY.read_text()
    engine_min = set(re.findall(r"-m(?:iphoneos|ios-simulator)-version-min=([0-9.]+)", detect))
    targets = IOS_TARGETS.read_text()
    props = IOS_PROPS.read_text()
    m = re.search(r"<GodotIosMinVersion[^>]*>([0-9.]+)</GodotIosMinVersion>", targets)
    assert m, "iOS.targets does not define GodotIosMinVersion"
    assert engine_min == {m.group(1)}, f"iOS min version mismatch: engine {engine_min}, SDK {m.group(1)}"
    assert not re.search(r"version-min=[0-9]", targets), "iOS.targets hardcodes a minimum version"
    assert "<PublishAot>true</PublishAot>" in props, "iOS.props does not enable PublishAot"
    print(f"ok: iOS minimum version {m.group(1)} matches platform/ios/detect.py")

    # Unique version, so a stale cached copy of the SDK package is never used.
    sdk_version = f"0.0.0-check{int(time.time())}"

    tmp = Path(tempfile.mkdtemp(prefix="iron-ios-restore-"))
    packages_root = None
    try:
        feed = tmp / "feed"
        feed.mkdir()
        # SdkPackageVersions.props is generated by build_assemblies.py, so write a minimal one. The
        # rest of the SDK package (Sdk.props, Sdk.targets, iOS.props, iOS.targets) is the real one.
        # The copy keeps the repository layout around the project (modules/mono/Directory.Build.*, which pack the
        # licence files the project's PackageLicenseFile names, and the root notices those import).
        sdk_copy = tmp / "repo" / SDK_DIR.relative_to(REPO)
        shutil.copytree(SDK_DIR, sdk_copy, ignore=shutil.ignore_patterns("bin", "obj"))
        for name in ("Directory.Build.props", "Directory.Build.targets"):
            shutil.copy2(REPO / "modules/mono" / name, tmp / "repo/modules/mono" / name)
        for name in ("LICENSE.txt", "COPYRIGHT.txt", "THIRD_PARTY_NOTICES.md", "AUTHORS.md", "REDOT_AUTHORS.md"):
            shutil.copy2(REPO / name, tmp / "repo" / name)
        versions = tmp / "SdkPackageVersions.props"
        versions.write_text(
            "<Project><PropertyGroup>"
            f"<PackageVersion_GodotSharp>{sdk_version}</PackageVersion_GodotSharp>"
            f"<PackageVersion_Godot_NET_Sdk>{sdk_version}</PackageVersion_Godot_NET_Sdk>"
            f"<PackageVersion_Godot_SourceGenerators>{sdk_version}</PackageVersion_Godot_SourceGenerators>"
            "<GodotMinimumTargetFramework>net11.0</GodotMinimumTargetFramework>"
            "<GodotMinimumTargetFrameworkVersion>11.0</GodotMinimumTargetFrameworkVersion>"
            "</PropertyGroup></Project>"
        )
        run(
            [
                dotnet,
                "pack",
                str(sdk_copy / "Godot.NET.Sdk.csproj"),
                "-c",
                "Release",
                "-o",
                # The trailing separator matters: Directory.Build.targets concatenates it with the file name.
                str(feed) + os.sep,
                "-p:GodotSdkPackageVersionsFilePath=" + str(versions),
                "-p:PackageVersion_Godot_NET_Sdk=" + sdk_version,
                "--nologo",
            ],
            cwd=str(tmp),
            env=env,
        )
        assert (feed / ("Godot.NET.Sdk." + sdk_version + ".nupkg")).is_file(), "Godot.NET.Sdk package was not produced"

        for rid in rids:
            proj_dir = tmp / ("proj-" + rid)
            proj_dir.mkdir()
            (proj_dir / "NuGet.Config").write_text(NUGET_CONFIG.format(feed=feed))
            (proj_dir / "Demo.csproj").write_text(PROJECT.format(sdk_version=sdk_version, rid=rid))
            (proj_dir / "Demo.cs").write_text(
                "public static class Demo { public static int Add(int a, int b) => a + b; }\n"
            )
            # GodotTargetPlatform has to be a global property: Sdk.props reads it before the project body.
            # The export plugin passes it the same way.
            plat = "-p:GodotTargetPlatform=ios"
            r = run(
                [
                    dotnet,
                    "msbuild",
                    "Demo.csproj",
                    "-getProperty:PublishAot",
                    "-getProperty:PublishAotUsingRuntimePack",
                    "-p:RuntimeIdentifier=" + rid,
                    plat,
                    "-nologo",
                ],
                cwd=str(proj_dir),
                env=env,
            )
            got = json.loads(r.stdout)["Properties"]
            assert got["PublishAot"] == "true", "iOS.props did not enable PublishAot"
            assert got["PublishAotUsingRuntimePack"] == "true", "iOS.props did not enable PublishAotUsingRuntimePack"
            # `dotnet publish` restores with _IsPublishing=true, which is what makes the SDK pick the
            # NativeAOT runtime pack (Microsoft.NET.Sdk.DefaultItems.props). A plain restore would not.
            run(
                [
                    dotnet,
                    "restore",
                    "Demo.csproj",
                    "-r",
                    rid,
                    plat,
                    "-p:PublishAot=true",
                    "-p:_IsPublishing=true",
                    "--nologo",
                ],
                cwd=str(proj_dir),
                env=env,
            )

            assets_files = list(proj_dir.rglob("project.assets.json"))
            assert assets_files, "no project.assets.json after restore"
            assets = json.loads(assets_files[0].read_text())
            folders = [Path(p) for p in assets.get("packageFolders", {})]
            packages_root = folders[0] if folders else packages_root
            downloads = {}
            for d in assets.get("project", {}).get("frameworks", {}).values():
                for dep in d.get("downloadDependencies", []):
                    downloads[dep["name"].lower()] = dep["version"]
            for lib in assets.get("libraries", {}):
                n, _, v = lib.partition("/")
                downloads.setdefault(n.lower(), v)

            want = ["microsoft.dotnet.ilcompiler", "microsoft.netcore.app.runtime.nativeaot." + rid]
            for name in want:
                found = [k for k in downloads if k == name]
                assert found, f"{name} not restored for {rid} (restored: {sorted(downloads)})"
                version = downloads[name].lstrip("[").split(",")[0].strip("]) ")
                assert version.startswith("11."), f"{name} resolved to {version}, expected 11.x"
                on_disk = [f / name / version for f in folders if (f / name / version).is_dir()]
                assert on_disk, f"{name} {version} is not in the NuGet package folders {folders}"
                print(f"ok: {name} {version} restored for {rid} ({on_disk[0]})")
        print("IRON_IOS_DOTNET_RESTORE_PASS")
    except AssertionError as e:
        print(f"FAIL: {e}")
        return 1
    finally:
        if packages_root:
            shutil.rmtree(packages_root / "godot.net.sdk" / sdk_version.lower(), ignore_errors=True)
        if args.keep:
            print("kept " + str(tmp))
        else:
            shutil.rmtree(tmp, ignore_errors=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
