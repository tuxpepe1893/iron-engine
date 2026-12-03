#!/usr/bin/env python3
"""Export and run the C# smoke as a standalone ARM64 macOS game."""

import argparse
import hashlib
import json
import os
import plistlib
import shutil
import struct
import subprocess
import tempfile
import xml.etree.ElementTree as ET
import xml.sax.saxutils
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def verify_export_symbols(app, project_name, runtime):
    from benchmark_macos import digest

    report = json.loads(app.with_name(app.name + ".iron-export.json").read_text())
    symbols = report["external_symbols"]
    directory = Path(symbols["directory"]).resolve()
    if directory.is_relative_to(app.resolve()) or not symbols["files"]:
        raise RuntimeError("Optimized exports must retain debug symbols outside the game")
    for item in symbols["files"]:
        path = (directory / item["path"]).resolve()
        if not path.is_relative_to(directory) or digest(path) != item["sha256"]:
            raise RuntimeError("External debug symbols changed after export")
    for path in app.rglob("*"):
        if path.suffix.lower() in (".pdb", ".dbg", ".debug", ".dsym"):
            raise RuntimeError("Optimized game bundle still contains debug symbols")
    if runtime == "managed" and not any(Path(item["path"]).name == project_name + ".pdb" for item in symbols["files"]):
        raise RuntimeError("Managed export is missing its external game PDB")
    if runtime == "nativeaot":
        native = list(app.rglob(project_name + ".dylib"))
        dwarf = [
            path
            for path in directory.rglob("*")
            if path.name.lower() == (project_name + ".dylib.dsym").lower() and path.is_dir()
        ]
        if len(native) != 1 or len(dwarf) != 1:
            raise RuntimeError("NativeAOT export is missing its library or external dSYM")
        # NativeAOT uses a lowercase .dsym suffix. Some dwarfdump versions
        # recognize only .dSYM bundles, so inspect the Mach-O debug file itself.
        debug_file = dwarf[0] / "Contents/Resources/DWARF" / (project_name + ".dylib")
        uuids = [
            subprocess.check_output(["xcrun", "dwarfdump", "--uuid", str(path)], text=True).split()[1]
            for path in (native[0], debug_file)
        ]
        if uuids[0] != uuids[1]:
            raise RuntimeError("NativeAOT debug symbols do not match the exported library")
    return {"status": "passed", **symbols}


def verify_duplicate_payloads(app, expected_shared):
    packs = list(app.rglob("*.pck"))
    if len(packs) != 1:
        raise RuntimeError("Expected one standalone reference-game pack")
    aliases = {}
    with packs[0].open("rb") as pack:
        header = struct.unpack("<6I2Q", pack.read(40))
        magic, version, _, _, _, flags, file_base, directory = header
        if magic != 0x43504447 or version != 4 or flags != 2:
            raise RuntimeError("Reference pack must use the current unencrypted, nonsparse format")
        pack.seek(directory)
        (count,) = struct.unpack("<I", pack.read(4))
        for _ in range(count):
            (length,) = struct.unpack("<I", pack.read(4))
            if length > 16384:
                raise RuntimeError("Invalid pack entry path length")
            path = pack.read(length).rstrip(b"\0").decode()
            offset, size, md5, file_flags = struct.unpack("<QQ16sI", pack.read(36))
            if path in ("duplicate-a.bin", "duplicate-b.bin"):
                if size != 131072 or file_flags != 0:
                    raise RuntimeError("Duplicate fixture metadata changed")
                aliases[path] = {"offset": file_base + offset, "bytes": size, "md5": md5.hex()}
        if len(aliases) != 2:
            raise RuntimeError("Duplicate fixture files are missing from the pack")
        for entry in aliases.values():
            pack.seek(entry["offset"])
            if pack.read(entry["bytes"]) != bytes(range(256)) * 512:
                raise RuntimeError("Duplicate fixture contents changed in the pack")
    shared = aliases["duplicate-a.bin"]["offset"] == aliases["duplicate-b.bin"]["offset"]
    if shared != expected_shared:
        raise RuntimeError("Resource payload sharing did not match the export option")
    return {"status": "passed", "shared_payload": shared, "entries": aliases}


def checked(command, marker=None, timeout=180, env=None):
    result = subprocess.run(
        [str(arg) for arg in command],
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        timeout=timeout,
        cwd=ROOT,
        env=env,
    )
    print(result.stdout, flush=True)
    if (
        result.returncode
        or "ERROR:" in result.stdout
        or "leaked" in result.stdout
        or "not have been freed" in result.stdout
        or "WARNING:" in result.stdout
        or (marker and marker not in result.stdout)
    ):
        raise RuntimeError(f"Export acceptance failed: {command[0]}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=ROOT / "bin/iron.macos.editor.arm64.mono")
    parser.add_argument("--template", type=Path)
    parser.add_argument("--output", type=Path, default=ROOT / "bin/IronSmoke.app")
    parser.add_argument("--project", choices=["smoke", "stability", "redot", "benchmark"], default="smoke")
    parser.add_argument("--configuration", choices=["debug", "release"], default="debug")
    parser.add_argument("--signer", choices=["builtin", "xcode"], default="xcode")
    parser.add_argument("--renderer", choices=["gl_compatibility"], default="gl_compatibility")
    parser.add_argument("--runtime", choices=["project", "managed", "nativeaot"], default="project")
    parser.add_argument("--gc-mode", choices=["project", "workstation", "server"], default="project")
    parser.add_argument("--ready-to-run", choices=["project", "disabled", "enabled"], default="project")
    parser.add_argument("--build-receipt", type=Path)
    parser.add_argument("--deduplicate-resources", action="store_true")
    parser.add_argument("--archive", action="store_true")
    parser.add_argument("--optimization", action="store_true")
    parser.add_argument("--memory-target", type=int, default=1_000_000_000)
    parser.add_argument("--storage-target", type=int, default=1_000_000_000)
    args = parser.parse_args()
    if min(args.memory_target, args.storage_target) < 0:
        parser.error("Advisory targets must be nonnegative; zero disables them")
    if args.ready_to_run != "project" and args.runtime != "managed":
        parser.error("ReadyToRun overrides require --runtime managed")
    template_path = (
        args.template
        or ROOT
        / f"bin/iron.macos.template_{args.configuration}{'.dev' if args.configuration == 'debug' else ''}.arm64.mono"
    )
    engine, template, output = args.engine.resolve(), template_path.resolve(), args.output.resolve()
    if output.exists():
        parser.error("Output already exists; choose a new output directory")
    if not template.is_file():
        parser.error(f"Build the ARM64 template_{args.configuration} binary first: {template}")
    from benchmark_macos import digest, inventory

    build_receipt = json.loads(args.build_receipt.read_text()) if args.build_receipt else None
    if build_receipt:
        artifacts = build_receipt["artifacts"]
        if artifacts.get(template.name) != digest(template) or artifacts.get("editor/" + engine.name) != digest(engine):
            parser.error("Editor/template do not match the supplied build receipt")
        actual_editor = {
            "editor/" + path.relative_to(engine.parent).as_posix(): digest(path)
            for path in engine.parent.rglob("*")
            if path.is_file()
        }
        expected_editor = {name: sha for name, sha in artifacts.items() if name.startswith("editor/")}
        if actual_editor != expected_editor:
            parser.error("Editor bindings, tools, or local SDK packages do not match the supplied build receipt")
    sdk_version = subprocess.check_output(["dotnet", "--version"], cwd=ROOT, text=True).strip()
    if build_receipt and sdk_version != build_receipt["recipe"]["sdk_version"]:
        parser.error("The .NET SDK differs from the editor/template build recipe")
    (ROOT / "bin").mkdir(exist_ok=True)
    source = ROOT / "misc/iron" / args.project
    fixture_hash = hashlib.sha256()
    # Include the fixture staging recipe (including generated test payloads).
    fixture_hash.update(bytes.fromhex(digest(Path(__file__))))
    for path in sorted(source.rglob("*")):
        if path.is_file() and not any(part.startswith(".") for part in path.relative_to(source).parts):
            fixture_hash.update(path.relative_to(source).as_posix().encode() + b"\0" + path.read_bytes())
    with tempfile.TemporaryDirectory(prefix="iron-export-", dir=ROOT / "bin") as scratch:
        work = Path(scratch)
        temp = work / "temp"
        temp.mkdir()
        environment = {
            **os.environ,
            "NUGET_PACKAGES": str(work / "packages"),
            "NUGET_HTTP_CACHE_PATH": str(work / "nuget-http-cache"),
            "NUGET_SCRATCH": str(work / "nuget-scratch"),
            "TMPDIR": str(temp) + "/",
        }
        # Portable editor state keeps imports, settings and MSBuild diagnostics
        # local to this export, including when another worktree is exporting.
        editor_dir = work / "editor"
        editor_dir.mkdir()
        staged_editor = editor_dir / engine.name
        shutil.copy2(engine, staged_editor)
        (editor_dir / "GodotSharp").symlink_to(engine.parent / "GodotSharp", target_is_directory=True)
        (editor_dir / "_sc_").touch()
        archive = work / "macos.zip"
        base = ROOT / "misc/dist/macos_template.app"
        with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as bundle:
            for path in base.rglob("*"):
                if path.is_file():
                    bundle.write(path, "macos_template.app/" + path.relative_to(base).as_posix())
            bundle.write(template, f"macos_template.app/Contents/MacOS/godot_macos_{args.configuration}.arm64")
        project = work / "project"
        project.mkdir()
        (project / "global.json").write_text(json.dumps({"sdk": {"version": sdk_version, "rollForward": "disable"}}))
        project_name = {
            "smoke": "IronSmoke",
            "stability": "IronStability",
            "redot": "IronRedot",
            "benchmark": "IronBenchmark",
        }[args.project]
        for path in source.iterdir():
            if path.suffix in (".cs", ".tscn", ".tres", ".uid", ".csproj", ".sln") or path.name == "project.iron":
                shutil.copy2(path, project / path.name)
        if args.project == "benchmark":
            payload = bytes(range(256)) * 512
            for name in ("duplicate-a.bin", "duplicate-b.bin"):
                (project / name).write_bytes(payload)
        if args.project == "redot":
            shutil.copytree(source / "fixtures", project / "fixtures")
        if not (project / f"{project_name}.sln").exists():
            # Reuse the established solution configuration instead of SDK-version-specific defaults.
            (project / f"{project_name}.sln").write_text(
                (ROOT / "misc/iron/smoke/IronSmoke.sln").read_text().replace("IronSmoke", project_name)
            )
        if args.runtime != "project":
            csproj = project / f"{project_name}.csproj"
            tree = ET.parse(csproj)
            group = ET.SubElement(tree.getroot(), "PropertyGroup")
            for name, value in {
                "PublishAot": str(args.runtime == "nativeaot").lower(),
                "PublishTrimmed": str(args.runtime == "nativeaot").lower(),
                "EnableDynamicLoading": str(args.runtime == "managed").lower(),
                **({"NativeLib": "Shared", "TrimmerSingleWarn": "false"} if args.runtime == "nativeaot" else {}),
            }.items():
                ET.SubElement(group, name).text = value
            tree.write(csproj, encoding="unicode")
        feed = xml.sax.saxutils.escape(str(engine.parent / "GodotSharp/Tools/nupkgs"), {'"': "&quot;"})
        (project / "NuGet.Config").write_text(
            f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/>'
            '<add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources>'
            '<packageSourceMapping><clear/><packageSource key="Iron"><package pattern="Godot*"/></packageSource>'
            '<packageSource key="NuGet"><package pattern="*"/></packageSource></packageSourceMapping></configuration>\n'
        )
        config = project / "project.iron"
        config.write_text(
            config
            .read_text()
            .replace('renderer/rendering_method="gl_compatibility"', f'renderer/rendering_method="{args.renderer}"')
            .replace("[rendering]", "[rendering]\ntextures/vram_compression/import_etc2_astc=true")
        )
        (project / "export_presets.cfg").write_text(f'''[preset.0]
name="macOS"
platform="macOS"
runnable=true
export_filter="all_resources"
include_filter="*.bin"
exclude_filter=""

[preset.0.options]
binary_format/architecture="arm64"
binary_format/deduplicate_resources={str(args.deduplicate_resources).lower()}
custom_template/{args.configuration}="{archive.as_posix()}"
application/bundle_identifier="org.ironengine.exportsmoke"
application/export_angle=2
codesign/codesign={1 if args.signer == "builtin" else 3}
codesign/identity="-"
codesign/entitlements/allow_jit_code_execution=true
codesign/entitlements/allow_unsigned_executable_memory=true
codesign/entitlements/disable_library_validation=true
dotnet/runtime_mode={dict(project=0, managed=1, nativeaot=2)[args.runtime]}
dotnet/gc_mode={dict(project=0, workstation=1, server=2)[args.gc_mode]}
dotnet/ready_to_run={dict(project=0, disabled=1, enabled=2)[args.ready_to_run]}
dotnet/optimization/enabled={str(args.optimization).lower()}
dotnet/optimization/memory_target_bytes={args.memory_target}
dotnet/optimization/storage_target_bytes={args.storage_target}
''')
        checked(["dotnet", "build", project / f"{project_name}.csproj"], env=environment)
        try:
            checked([staged_editor, "--headless", "--editor", "--path", project, "--import"], env=environment)
            checked(
                [staged_editor, "--headless", "--path", project, f"--export-{args.configuration}", "macOS", output],
                timeout=900,
                env=environment,
            )
        finally:
            logs = editor_dir / "editor_data/mono/build_logs"
            if logs.exists():
                shutil.copytree(logs, output.with_name(output.name + ".build-logs"))
    with (output / "Contents/Info.plist").open("rb") as stream:
        executable = plistlib.load(stream)["CFBundleExecutable"]
    binary = output / "Contents/MacOS" / executable
    checked(["codesign", "--verify", "--deep", "--strict", output])
    if args.project == "benchmark":
        # A functional check only. Performance measurements must run with rendering enabled.
        checked(
            [
                binary,
                "--headless",
                "--verbose",
                "--",
                "--seconds",
                "5",
                "--scenario",
                "populated",
                "--verify-residency",
                *(["--expect-gc-mode", args.gc_mode] if args.gc_mode != "project" else []),
            ],
            '"event":"complete"',
        )
        pack_validation = verify_duplicate_payloads(
            output, args.deduplicate_resources and args.configuration == "release"
        )
    elif args.project == "stability":
        from run_stability import CASES

        for case in CASES:
            checked([binary, "--headless", "--fixed-fps", "60", "--", case], f"IRON_STABILITY_PASS: {case}", timeout=45)
    elif args.project == "redot":
        checked([binary, "--headless", "--fixed-fps", "60"], "IRON_REDOT_PASS:")
    else:
        checked([binary, "--headless", "--fixed-fps", "60", "--quit-after", "240"], "IRON_SMOKE_PASS:")
    provenance = {
        "engine_revision": build_receipt["recipe"]["engine_revision"] if build_receipt else None,
        "engine_source_sha256": build_receipt["recipe"]["source_sha256"] if build_receipt else None,
        "build_provenance_status": "verified" if build_receipt else "unverified",
        "core_api_hash": build_receipt.get("core_api_hash") if build_receipt else None,
        "gc_mode": args.gc_mode,
        "ready_to_run": args.ready_to_run,
        "editor_sha256": digest(engine),
        "template_sha256": digest(template),
        "sdk_version": sdk_version,
        "fixture_sha256": fixture_hash.hexdigest(),
        "renderer": args.renderer,
        "fixture": args.project,
        "runtime": args.runtime,
        "configuration": args.configuration,
        "deduplicate_resources": args.deduplicate_resources,
        "optimization_enabled": args.optimization,
        "binary_sha256": digest(binary),
        "files": inventory(output),
        "pack_validation": pack_validation if args.project == "benchmark" else None,
        "symbol_validation": verify_export_symbols(output, project_name, args.runtime)
        if args.optimization and args.configuration == "release"
        else None,
        "download": {"status": "unverified", "actual_bytes": None},
    }
    if args.archive:
        archive_output = output.with_suffix(".zip")
        if archive_output.exists():
            raise RuntimeError("Download archive already exists; choose a new output path")
        checked(["ditto", "-c", "-k", "--sequesterRsrc", "--keepParent", output, archive_output])
        provenance["download"] = {
            "status": "measured",
            "path": str(archive_output),
            "actual_bytes": archive_output.stat().st_size,
            "sha256": digest(archive_output),
        }
    output.with_suffix(".provenance.json").write_text(json.dumps(provenance, indent=2) + "\n")
    print(f"IRON_EXPORT_PASS: {output}")


if __name__ == "__main__":
    main()
