#!/usr/bin/env python3
"""Build matching production C# editor/templates and verify exports inside this worktree."""

import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import time
from pathlib import Path

from benchmark_macos import digest

ROOT = Path(__file__).resolve().parents[2]


def capture(*command):
    return subprocess.check_output(command, cwd=ROOT, text=True).strip()


def run(*command):
    print("Running:", *map(str, command), flush=True)
    temp = ROOT / "bin/compile-temp"
    temp.mkdir(parents=True, exist_ok=True)
    subprocess.run(list(map(str, command)), cwd=ROOT, check=True, env={**os.environ, "TMPDIR": str(temp) + "/"})


def verify_symbols(binary, symbols):
    binary_uuid = capture("xcrun", "dwarfdump", "--uuid", str(binary)).split()[1]
    symbol_uuid = capture("xcrun", "dwarfdump", "--uuid", str(symbols)).split()[1]
    if binary_uuid != symbol_uuid:
        raise RuntimeError("Native debug symbols do not match the executable")
    debug_info = capture("xcrun", "dwarfdump", "--name=main", str(symbols))
    if "DW_TAG_subprogram" not in debug_info or "godot_main_macos.mm" not in debug_info:
        raise RuntimeError("Native debug symbols lack the engine entry point; check LTO object retention")
    return binary_uuid


def source_fingerprint():
    paths = subprocess.check_output(
        ["git", "ls-files", "-z", "--cached", "--others", "--exclude-standard"], cwd=ROOT
    ).split(b"\0")
    hasher = hashlib.sha256()
    for name in sorted(set(filter(None, paths))):
        path = ROOT / os.fsdecode(name)
        hasher.update(name + b"\0")
        if path.is_symlink():
            hasher.update(os.fsencode(os.readlink(path)))
        elif path.is_file():
            hasher.update(bytes.fromhex(digest(path)))
        else:
            hasher.update(b"missing")
    return hasher.hexdigest()


def build_flags(target, optimize, lto, jobs):
    return [
        "platform=macos",
        "arch=arm64",
        f"target={target}",
        "production=yes",
        "dev_build=no",
        "debug_symbols=yes",
        "separate_debug_symbols=yes",
        "module_mono_enabled=yes",
        "accesskit=no",
        "angle=no",
        f"optimize={optimize}",
        f"lto={lto}",
        f"-j{jobs}",
    ]


def generated_api_hash():
    source = ROOT / "modules/mono/glue/GodotSharp/GodotSharp/Generated/NativeCalls.cs"
    match = re.search(r"internal static ulong godot_api_hash = ([0-9]+);", source.read_text())
    if not match or not 0 < int(match[1]) <= 0xFFFFFFFF:
        raise RuntimeError("Generated C# core API has no usable compatibility hash")
    return int(match[1])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--optimize", choices=("speed", "size", "size_extra"), default="speed")
    parser.add_argument("--lto", choices=("none", "thin", "full"), default="thin")
    parser.add_argument("--jobs", type=int, default=6)
    parser.add_argument("--with-native-tests", action="store_true", help="Include native tests in the worktree editor")
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()
    if sys.platform != "darwin" or os.uname().machine != "arm64":
        parser.error("This build path requires Apple Silicon macOS")
    if args.jobs < 1:
        parser.error("Jobs must be positive")
    source_sha = source_fingerprint()
    recipe = {
        "schema_version": 1,
        "engine_revision": capture("git", "rev-parse", "HEAD"),
        "source_sha256": source_sha,
        "sdk_version": capture("dotnet", "--version"),
        "compiler": capture("xcrun", "clang", "--version"),
        "macos_sdk": capture("xcrun", "--show-sdk-version"),
        "scons": capture("scons", "--version"),
        "editor_flags": build_flags("editor", "speed", args.lto, args.jobs),
        "template_flags": build_flags("template_release", args.optimize, args.lto, args.jobs),
    }
    if args.with_native_tests:
        recipe["editor_flags"].append("tests=yes")
    key = hashlib.sha256(json.dumps(recipe, sort_keys=True).encode()).hexdigest()
    cache = ROOT / "bin/release-cache" / key
    if args.dry_run:
        print(json.dumps({"recipe": recipe, "cache": str(cache), "editor_directory": str(cache / "editor")}, indent=2))
        return
    cache.mkdir(parents=True, exist_ok=True)
    receipt_path = cache / "build.json"
    editor = ROOT / "bin/iron.macos.editor.arm64.mono"
    template = ROOT / "bin/iron.macos.template_release.arm64.mono"
    cached_template = cache / template.name
    cached_editor_dir = cache / "editor"
    symbols_dir = cache / "symbols"
    receipt = json.loads(receipt_path.read_text()) if receipt_path.exists() else None
    valid_cache = (
        receipt and receipt.get("recipe") == recipe and cached_editor_dir.exists() and cached_template.is_file()
    )
    if valid_cache:
        present = {path.relative_to(cache).as_posix() for path in cached_editor_dir.rglob("*") if path.is_file()}
        present.add(cached_template.name)
        present.update(path.relative_to(cache).as_posix() for path in symbols_dir.rglob("*") if path.is_file())
        valid_cache = present == set(receipt["artifacts"])
    if valid_cache:
        valid_cache = all(
            (cache / name).is_file() and digest(cache / name) == sha for name, sha in receipt["artifacts"].items()
        )
    if not valid_cache:
        if cached_editor_dir.exists():
            preserved = cache.with_name(cache.name + "-invalid-" + str(time.time_ns()))
            cache.rename(preserved)
            cache.mkdir()
            print(f"Preserved incomplete or modified build cache for diagnosis: {preserved}", flush=True)
        run("scons", *recipe["editor_flags"])
        run(editor, "--headless", "--generate-mono-glue", ROOT / "modules/mono/glue")
        run(sys.executable, ROOT / "modules/mono/build_scripts/build_assemblies.py", "--godot-output-dir", ROOT / "bin")
        api_hash = generated_api_hash()
        template_flags = [*recipe["template_flags"], f"mono_api_hash={api_hash}"]
        run("scons", *template_flags)
        shutil.copy2(template, cached_template)
        cached_editor_dir.mkdir()
        shutil.copy2(editor, cached_editor_dir / editor.name)
        shutil.copytree(ROOT / "bin/GodotSharp", cached_editor_dir / "GodotSharp")
        symbols_dir.mkdir(exist_ok=True)
        symbol_uuids = {}
        for binary in (editor, template):
            symbols = Path(str(binary) + ".dSYM")
            if not symbols.is_dir():
                raise RuntimeError(f"Missing separate native debug symbols: {symbols}")
            symbol_uuids[binary.name] = verify_symbols(binary, symbols)
            shutil.copytree(symbols, symbols_dir / symbols.name)
        # A build made while source files changed must never enter the reusable cache.
        if source_fingerprint() != source_sha:
            raise RuntimeError("Source changed during compilation; rebuild from a stable source state")
        artifacts = {
            path.relative_to(cache).as_posix(): digest(path) for path in cached_editor_dir.rglob("*") if path.is_file()
        }
        artifacts[cached_template.name] = digest(cached_template)
        artifacts.update({
            path.relative_to(cache).as_posix(): digest(path) for path in symbols_dir.rglob("*") if path.is_file()
        })
        receipt = {
            "recipe": recipe,
            "artifacts": artifacts,
            "symbol_uuids": symbol_uuids,
            "core_api_hash": api_hash,
            "resolved_template_flags": template_flags,
        }
        receipt_path.write_text(json.dumps(receipt, indent=2) + "\n")

    stamp = str(time.time_ns())
    cached_editor = cached_editor_dir / editor.name
    export = cache / f"IronBenchmark-{stamp}.app"
    run(
        sys.executable,
        ROOT / "misc/iron/export_smoke_macos.py",
        "--engine",
        cached_editor,
        "--template",
        cached_template,
        "--project",
        "benchmark",
        "--configuration",
        "release",
        "--runtime",
        "managed",
        "--output",
        export,
        "--build-receipt",
        receipt_path,
        "--archive",
    )
    receipt["worktree_check"] = {"engine_sha256": digest(cached_editor), "export": str(export)}
    receipt_path.write_text(json.dumps(receipt, indent=2) + "\n")
    print(f"IRON_PRODUCTION_EXPORT_PASS: {export}")


if __name__ == "__main__":
    main()
