#!/usr/bin/env python3
"""Package the C# Iron Engine editor as a macOS app."""

import argparse
import plistlib
import runpy
import shutil
import subprocess
import tempfile
from pathlib import Path

import release_notices

ROOT = Path(__file__).resolve().parents[2]
VERSION = runpy.run_path(str(ROOT / "version.py"))


def copy_release_notices(resources, managed_licenses=None):
    """Ship the engine inventory and component-local license/NOTICE files (see release_notices.py)."""
    release_notices.copy_release_notices(resources, ROOT, managed_licenses, require_managed=managed_licenses is not None)


def _populate(engine, output):
    assemblies = engine.parent / "GodotSharp"
    if not (assemblies / "Tools/GodotTools.dll").is_file():
        raise ValueError("Build the C# editor assemblies before packaging")
    if output.exists():
        raise ValueError(f"Output already exists: {output}")
    contents = output / "Contents"
    macos, resources = contents / "MacOS", contents / "Resources"
    macos.mkdir(parents=True)
    resources.mkdir()
    shutil.copy2(engine, macos / "iron-engine")
    shutil.copytree(assemblies, macos / "GodotSharp", ignore=shutil.ignore_patterns("licenses"))
    shutil.copy2(ROOT / "misc/iron/branding/IronEngine.icns", resources / "IronEngine.icns")
    # The compiled catalog contains native light/dark Liquid Glass renditions.
    # Keep the ICNS fallback for macOS versions predating Icon Composer or runners lacking the macOS 26 SDK.
    icon_plist = contents / "icon-build.plist"
    actool_result = subprocess.run(
        [
            "xcrun",
            "actool",
            str(ROOT / "misc/iron/branding/IronEngine.icon"),
            "--compile",
            str(resources),
            "--output-format",
            "human-readable-text",
            "--lightweight-asset-runtime-mode",
            "enabled",
            "--app-icon",
            "IronEngine",
            "--include-all-app-icons",
            "--enable-on-demand-resources",
            "NO",
            "--development-region",
            "en",
            "--target-device",
            "mac",
            "--minimum-deployment-target",
            "26",
            "--platform",
            "macosx",
            "--output-partial-info-plist",
            str(icon_plist),
        ],
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        timeout=120,
    )
    has_assets_car = actool_result.returncode == 0 and (resources / "Assets.car").is_file()
    if not has_assets_car:
        print(
            "Warning: actool did not produce Assets.car (requires Xcode with macOS 26 SDK); "
            "falling back to IronEngine.icns.",
        )
        (resources / "Assets.car").unlink(missing_ok=True)
    icon_plist.unlink(missing_ok=True)
    copy_release_notices(resources, assemblies / "Tools/licenses")
    launchers = {
        "Iron Engine": """#!/bin/sh
set -eu
bin="$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)"
exec "$bin/iron-engine" "$@"
""",
    }
    for name, text in launchers.items():
        path = macos / name
        path.write_text(text)
        path.chmod(0o755)
    # Iron CLI: ship the `iron` launcher next to the engine (Contents/MacOS/iron runs iron-engine --cli).
    iron_cli = macos / "iron"
    shutil.copy2(ROOT / "misc/iron/cli/iron", iron_cli)
    iron_cli.chmod(0o755)
    shutil.copy2(ROOT / "misc/iron/cli/iron_sbox.py", macos / "iron_sbox.py")
    shutil.copytree(ROOT / "misc/iron/examples/peg_drop", macos / "examples/peg_drop", dirs_exist_ok=True)
    plist = dict(
        # LaunchServices must launch the native editor directly. A shell entry
        # point breaks the new-instance handoff from the project manager.
        CFBundleExecutable="iron-engine",
        CFBundleName="Iron Engine",
        CFBundleDisplayName="Iron Engine",
        CFBundleIdentifier="org.ironengine.editor",
        CFBundleIconFile="IronEngine.icns",
        **({"CFBundleIconName": "IronEngine"} if has_assets_car else {}),
        CFBundlePackageType="APPL",
        CFBundleShortVersionString=VERSION["iron_version"],
        CFBundleVersion=VERSION["iron_version"],
        CFBundleGetInfoString=f"Iron Engine {VERSION['iron_display_version']}",
        NSHumanReadableCopyright="© 2026-present David Tatikashvili & Iron Engine contributors, © 2024-present Redot Engine contributors, © 2014-present Godot Engine contributors, © 2007-2014 Juan Linietsky, Ariel Manzur",
        IronVersionCodename=VERSION["iron_codename"],
        LSMinimumSystemVersion="13.0",
        NSHighResolutionCapable=True,
        LSApplicationCategoryType="public.app-category.developer-tools",
        NSMicrophoneUsageDescription="Capture audio for your project.",
        NSCameraUsageDescription="Capture video for your project.",
        NSDesktopFolderUsageDescription="Allow Iron Engine and your selected host AI CLI to access files you reference on your Desktop.",
        NSDocumentsFolderUsageDescription="Allow Iron Engine and your selected host AI CLI to access files you reference in Documents and iCloud Drive.",
        NSDownloadsFolderUsageDescription="Allow Iron Engine and your selected host AI CLI to access files you reference in Downloads.",
        NSNetworkVolumesUsageDescription="Allow Iron Engine and your selected host AI CLI to access files you reference on network volumes.",
        NSRemovableVolumesUsageDescription="Allow Iron Engine and your selected host AI CLI to access files you reference on removable volumes.",
    )
    with (contents / "Info.plist").open("wb") as stream:
        plistlib.dump(plist, stream)
    subprocess.run(
        ["codesign", "--force", "--deep", "--sign", "-", str(output)],
        check=True,
        timeout=120,
    )
    subprocess.run(
        ["codesign", "--verify", "--deep", "--strict", str(output)],
        check=True,
        timeout=120,
    )


def package(engine, output):
    if output.exists():
        raise ValueError(f"Output already exists: {output}")
    output.parent.mkdir(parents=True, exist_ok=True)
    # Publish only a complete, verified bundle. A copy failure or failed CLI smoke
    # leaves no half-built app at the requested destination.
    with tempfile.TemporaryDirectory(prefix=".iron-package-", dir=output.parent) as temporary:
        staging = Path(temporary) / output.name
        _populate(engine, staging)
        staging.rename(output)
    print(output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    package(args.engine.resolve(), args.output.resolve())
