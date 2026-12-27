#!/usr/bin/env python3
"""Inspect an s&box scene, create a linked or bundled Iron project, or export a Linux game."""

import argparse
import json
import math
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import zipfile
import xml.etree.ElementTree as ET


MAIN = r'''using Godot;
using Iron.Gameplay;
using Iron.Gameplay.Benchmarks;
using System;
using System.Linq;
using System.Text.Json;

public partial class Preview : Node3D
{
    // Keep reports bounded even for scenes issuing thousands of queries per step.
    static object InspectQueries(Rid space, int frame)
    {
        if (!Box3D.SpaceReplaySeek(space, frame) || !Box3D.SpaceTryGetRecordingInfo(space, out var info))
            throw new InvalidOperationException("Cannot inspect replay frame");
        static float[] XYZ(Vector3 v) => [v.X, v.Y, v.Z];
        var queries = new System.Collections.Generic.List<object>();
        for (int i = 0; i < Math.Min(info.Queries, 64); i++)
        {
            if (!Box3D.SpaceTryGetReplayQuery(space, i, out var query))
                throw new InvalidOperationException($"Cannot read replay query {i}");
            var hits = new System.Collections.Generic.List<object>();
            for (int j = 0; j < Math.Min(query.HitCount, 16); j++)
            {
                if (!Box3D.SpaceTryGetReplayQueryHit(space, i, j, out var hit))
                    throw new InvalidOperationException($"Cannot read replay hit {j} of query {i}");
                hits.Add(new {
                    shape = hit.ShapeId.ToString("x16"),
                    geometry = query.HasHitGeometry ? new {
                        point = XYZ(hit.Point), normal = XYZ(hit.Normal), fraction = hit.Fraction
                    } : null
                });
            }
            queries.Add(new {
                type = query.Type.ToString(), name = query.Name, id = query.Id.ToString("x16"),
                category = query.CategoryBits.ToString("x16"), mask = query.MaskBits.ToString("x16"),
                origin = XYZ(query.Origin), translation = XYZ(query.Translation),
                bounds = new { min = XYZ(query.Bounds.Position), max = XYZ(query.Bounds.End) },
                hitCount = query.HitCount, hits
            });
        }
        return new { frame = info.Frame, queryCount = info.Queries, queries };
    }

    public override async void _Ready()
    {
        bool check = OS.GetCmdlineUserArgs().Contains("--check");
        try
        {
            using var config = JsonDocument.Parse(FileAccess.GetFileAsString("res://source.json"));
            var source = config.RootElement;
            if (source.TryGetProperty("bundled", out var bundled) && bundled.GetBoolean()
                && !ProjectSettings.LoadResourcePack("res://source.zip", false))
                throw new InvalidOperationException("Cannot mount source.zip");
            var scene = SboxScene.LoadProject(source.GetProperty("project").GetString(),
                startupScene: source.GetProperty("scene").GetString(),
                assetMounts: source.TryGetProperty("mounts", out var mounts) ? mounts.Deserialize<string[]>() : null);

            int boundComponents = 0;
            if (source.TryGetProperty("benchmarks", out var benchmarks) && benchmarks.GetBoolean())
                boundComponents = scene.BindComponents(Iron.Gameplay.Benchmarks.BenchmarkComponents.CreateRegistry());

            // Bind any ported custom components here, before attaching the scene.
            // scene.BindComponents(new SboxComponentRegistry().Register<MyComponent>("Game.MyComponent"));
            var nodes = scene.Root.FindChildren("*", "", true, false);
            static string DiagnosticKey(string warning)
            {
                int split = warning.LastIndexOf(" on ", StringComparison.Ordinal);
                return split > 0 && warning.StartsWith("Unsupported component ", StringComparison.Ordinal)
                    ? warning[..split] : warning;
            }
            var report = new
            {
                ok = true,
                project = source.GetProperty("project").GetString(),
                scene = source.GetProperty("scene").GetString(),
                nodes = nodes.Count,
                boundComponents,
                objectsWithId = scene.Objects.Count,
                nodeTypes = nodes.GroupBy(n => n.GetType().Name).ToDictionary(g => g.Key, g => g.Count()),
                unhandled = scene.UnhandledComponents.GroupBy(c => c.Data.TryGetProperty("__type", out var type) ? type.GetString() ?? "" : "")
                    .ToDictionary(g => g.Key, g => g.Count()),
                warningCount = scene.Warnings.Count,
                warnings = scene.Warnings.GroupBy(DiagnosticKey)
                    .Select(g => new { message = g.Key, count = g.Count(), example = g.First() }).ToArray()
            };
            var args = OS.GetCmdlineUserArgs();
            int replay = Array.IndexOf(args, "--replay-frames");
            if (!check && replay >= 0)
            {
                AddChild(scene.Root);
                int count = int.Parse(args[replay + 1], System.Globalization.CultureInfo.InvariantCulture);
                if (count is < 1 or > 3600) throw new ArgumentOutOfRangeException(nameof(count));
                int inspectIndex = Array.IndexOf(args, "--inspect-frame");
                int frame = inspectIndex < 0 ? 0 : int.Parse(args[inspectIndex + 1], System.Globalization.CultureInfo.InvariantCulture);
                int probe = Array.IndexOf(args, "--probe-ray");
                if (inspectIndex >= 0 && (frame < 1 || frame > count)) throw new ArgumentOutOfRangeException(nameof(frame));
                if (probe >= 0 && frame == 0) throw new ArgumentException("A probe needs --inspect-frame");
                Vector3 ReadPoint(int offset) => new(ReadAxis(offset), ReadAxis(offset + 1), ReadAxis(offset + 2));
                float ReadAxis(int offset) => float.Parse(args[probe + offset], System.Globalization.CultureInfo.InvariantCulture);
                // Start at a known physics boundary, after the initial tree setup.
                await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
                Rid space = GetWorld3D().Space;
                if (!Box3D.SpaceStartRecording(space))
                    throw new InvalidOperationException("Cannot record this Box3D space");
                try
                {
                    for (int i = 1; i <= count; i++)
                    {
                        if (i == frame && probe >= 0)
                        {
                            var from = ReadPoint(1);
                            var to = ReadPoint(4);
                            if (!(from.LengthSquared() < 1e10f && to.LengthSquared() < 1e10f &&
                                  (to - from).LengthSquared() is > 0 and < 1e10f))
                                throw new ArgumentException("Invalid or out-of-range Box3D probe");
                            Box3D.SpaceIntersectRayAll(space, from, to);
                        }
                        await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
                    }
                    if (!Box3D.SpaceStopRecording(space) || !Box3D.SpaceReplaySeek(space, count) ||
                        !Box3D.SpaceTryGetRecordingInfo(space, out var result) || result.Frame != count ||
                        result.Frames != count || !result.AtEnd)
                        throw new InvalidOperationException("Box3D did not replay the full capture");
                    if (frame > 0)
                        GD.Print("IRON_REPLAY_QUERIES ", JsonSerializer.Serialize(InspectQueries(space, frame)));
                    GD.Print("IRON_REPLAY_RESULT ", JsonSerializer.Serialize(result));
                }
                finally { Box3D.SpaceClearRecording(space); }
                GetTree().Quit();
                return;
            }
            int sample = Array.IndexOf(args, "--sample");
            int fixedSample = Array.IndexOf(args, "--sample-frames");
            if (!check && (sample >= 0 || fixedSample >= 0))
            {
                int seed = Array.IndexOf(args, "--seed");
                if (seed >= 0) GD.Seed(ulong.Parse(args[seed + 1], System.Globalization.CultureInfo.InvariantCulture));
                var grids = nodes.OfType<GridScene>().Where(g => g.Enabled).ToArray();
                if (grids.Length != 1)
                {
                    scene.Root.Free();
                    throw new InvalidOperationException("Sampling requires exactly one enabled GridScene");
                }
                grids[0].StandalonePreview = false;
                AddChild(scene.Root);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                var culture = System.Globalization.CultureInfo.InvariantCulture;
                var result = fixedSample >= 0
                    ? await BenchmarkRunner.MeasureFramesAsync(grids[0], int.Parse(args[fixedSample + 1], culture))
                    : await BenchmarkRunner.MeasureAsync(grids[0], float.Parse(args[sample + 1], culture));
                GD.Print("IRON_BENCHMARK_RESULT ", JsonSerializer.Serialize(result));
                GetTree().Quit();
                return;
            }
            if (check) scene.Root.Free();
            else AddChild(scene.Root);
            GD.Print("IRON_SBOX_REPORT ", JsonSerializer.Serialize(report));
            if (check) GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.Print("IRON_SBOX_REPORT ", JsonSerializer.Serialize(new { ok = false, error = error.Message }));
            if (!check) GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
'''

SCENE = '''[gd_scene format=3]

[ext_resource type="Script" path="res://Preview.cs" id="1"]

[node name="Preview" type="Node3D"]
script = ExtResource("1")
'''


def find_engine():
    if os.environ.get("IRON_ENGINE"):
        return Path(os.environ["IRON_ENGINE"])
    directory = Path(__file__).resolve().parent
    package = directory / ("iron-engine.exe" if os.name == "nt" else "iron-engine")
    if package.is_file():
        return package
    builds = (directory.parent.parent.parent / "bin").glob("iron.*.editor*.mono*")
    return max((p for p in builds if p.is_file() and os.access(p, os.X_OK)), key=lambda p: p.stat().st_mtime, default=package)


def invoke(command, cwd, env, timeout):
    result = subprocess.run(command, cwd=cwd, env=env, timeout=timeout, stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT, text=True, errors="replace")
    if result.returncode:
        raise RuntimeError(result.stdout.strip()[-6000:] or f"Command exited with {result.returncode}")
    return result.stdout


# Keep raw source assets outside the editor importer. Mount them under a private
# resource prefix so the same paths work in the editor and in exported games.
ASSET_TYPES = frozenset("""
    .scene .scene_d .prefab .prefab_d .vmdl .vmat .vtex .vanmgrph .surface .sprite
    .tmat .sound .obj .fbx .glb .gltf .bin .wav .ogg .png .jpg .jpeg .tga .exr .webp .bmp
""".split())


def bundle_assets(project, output, mounts=()):
    assets = project.parent / "Assets"
    if assets.is_symlink():
        raise ValueError("Cannot bundle an Assets symlink")
    with zipfile.ZipFile(output / "source.zip", "x", compression=zipfile.ZIP_DEFLATED, strict_timestamps=False) as archive:
        archive.write(project, "SboxData/game.sbproj")

        def add_directory(directory, prefix):
            for path in sorted(directory.iterdir()):
                if path.name.startswith("."):
                    continue
                if path.is_symlink() or getattr(path, "is_junction", lambda: False)():
                    raise ValueError(f"Cannot bundle a linked asset or folder: {path}")
                if path.is_dir():
                    add_directory(path, prefix + path.name + "/")
                elif path.suffix.lower() in ASSET_TYPES and path.is_file():
                    name = prefix + path.name
                    # The native ZIP resource loader uses a 256-byte filename buffer.
                    if len(name.encode("utf-8")) >= 256 or "\\" in name or ":" in name:
                        raise ValueError(f"Unsupported asset path in resource pack: {path}")
                    archive.write(path, name)

        add_directory(assets, "SboxData/Assets/")
        for index, mount in enumerate(mounts):
            add_directory(mount, f"SboxData/Mount{index}/")
    return "res://SboxData/game.sbproj"


def bundle_sdk(output):
    # The project template normally points at the editor installation by absolute path.
    config = output / "NuGet.Config"
    tree = ET.parse(config)
    source = tree.find("./packageSources/add[@key='IronEngine']")
    if source is None:
        raise ValueError("Missing IronEngine package source")
    local = output / ".iron-sdk"
    local.mkdir()
    for package in Path(source.attrib["value"]).glob("*.nupkg"):
        shutil.copyfile(package, local / package.name)
    source.set("value", "./.iron-sdk")
    settings = ET.SubElement(tree.getroot(), "config")
    ET.SubElement(settings, "add", key="globalPackagesFolder", value=".iron/packages")
    tree.write(config, encoding="utf-8", xml_declaration=True)
    with (output / ".gitignore").open("a", encoding="utf-8") as ignore:
        ignore.write("\n!NuGet.Config\n")


def generate(engine, project, output, scene, env, bundle, benchmarks, mounts):
    invoke([engine, "--headless", "--cli", "project", "create", output, "--name", "IronPreview",
            "--csharp", "--no-main-scene", "--no-git"], output.parent, env, 120)
    csproj = output / "IronPreview.csproj"
    source = csproj.read_text(encoding="utf-8")
    if "</PropertyGroup>" not in source:
        raise ValueError("Unexpected C# project template")
    csproj.write_text(source.replace("</PropertyGroup>", "  <IronGameplay>true</IronGameplay>\n  </PropertyGroup>", 1),
                      encoding="utf-8")
    config = output / "project.iron"
    source = config.read_text(encoding="utf-8")
    if "[application]" not in source:
        raise ValueError("Unexpected Iron project template")
    config.write_text(source.replace("[application]", '[application]\nrun/main_scene="res://Preview.tscn"', 1),
                      encoding="utf-8")
    (output / "Preview.cs").write_text(MAIN, encoding="utf-8")
    (output / "Preview.tscn").write_text(SCENE, encoding="utf-8")
    if bundle:
        bundle_sdk(output)
    data = {"project": bundle_assets(project, output, mounts) if bundle else project.as_posix(), "scene": scene,
            "mounts": [f"res://SboxData/Mount{i}" if bundle else path.as_posix() for i, path in enumerate(mounts)],
            "bundled": bundle, "benchmarks": benchmarks}
    (output / "source.json").write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
    invoke(["dotnet", "build", csproj, "--nologo", "-v:q"], output, env, 600)


def export_linux(engine, output, directory, env):
    template = "iron.linuxbsd.template_release.x86_64.mono"
    binary = engine.parent / "templates" / template
    if not binary.is_file():
        binary = engine.parent / template
    if not binary.is_file():
        raise ValueError(f"Missing Linux release template {template}")
    directory.mkdir(parents=True)
    preset = output / "export_presets.cfg"
    preset.write_text(f'''[preset.0]

name="Linux"
platform="Linux"
runnable=true
export_filter="all_resources"
include_filter="source.json,source.zip"
exclude_filter=""

[preset.0.options]

custom_template/release={json.dumps(binary.as_posix(), ensure_ascii=False)}
binary_format/architecture="x86_64"
dotnet/embed_build_outputs=false
''', encoding="utf-8")
    editor = [engine, "--headless", "--path", output]
    invoke([*editor, "--editor", "--import", "--quit"], output, env, 600)
    game = directory / "game.x86_64"
    log = invoke([*editor, "--export-release", "Linux", game], output, env, 1200)
    if not game.is_file() or "ERROR:" in log:
        raise RuntimeError("Linux export failed. " + log[-3000:])
    return game


def check(command, cwd, env):
    log = invoke([*command, "--headless", "--audio-driver", "Dummy", "--quit-after", "120", "--", "--check"],
                 cwd, env, 180)
    reports = [line.removeprefix("IRON_SBOX_REPORT ") for line in log.splitlines() if line.startswith("IRON_SBOX_REPORT ")]
    if len(reports) != 1 or any(line.startswith("ERROR:") for line in log.splitlines()):
        raise RuntimeError("Iron could not check the scene. " + log[-3000:])
    return json.loads(reports[0])


def preview(args, output):
    env = dict(os.environ, NUGET_PACKAGES=str(output / ".iron" / "packages"), IRON_CSHARP_HOT_RELOAD="0")
    generate(args.engine, args.project, output, args.scene, env, args.bundle, args.benchmarks, args.mount)
    command = [args.engine, "--path", output]
    report = check(command, output, env)
    report["output"] = str(output) if args.output else None
    failed = args.strict and (report["warnings"] or report["unhandled"])
    if args.export_linux and not failed:
        game = export_linux(args.engine, output, args.export_linux, env)
        exported = check([game], game.parent, env)
        if exported != {key: value for key, value in report.items() if key != "output"}:
            raise RuntimeError(f"Exported scene differs from project: {exported}")
        report["executable"] = str(game)
    if args.replay_frames and not failed:
        launch = [game] if args.export_linux else command
        options = ["--replay-frames", str(args.replay_frames)]
        if args.inspect_frame:
            options.extend(["--inspect-frame", str(args.inspect_frame)])
        if args.probe_ray:
            options.extend(["--probe-ray", *map(str, args.probe_ray)])
        log = invoke([*launch, "--headless", "--audio-driver", "Dummy", "--fixed-fps", "60", "--", *options],
                     game.parent if args.export_linux else output, env, 300 + args.replay_frames)
        results = [line.removeprefix("IRON_REPLAY_RESULT ") for line in log.splitlines()
                   if line.startswith("IRON_REPLAY_RESULT ")]
        if len(results) != 1 or any(line.startswith("ERROR:") for line in log.splitlines()):
            raise RuntimeError("Replay did not finish cleanly. " + log[-3000:])
        report["replay"] = json.loads(results[0])
        if args.inspect_frame:
            frames = [line.removeprefix("IRON_REPLAY_QUERIES ") for line in log.splitlines()
                      if line.startswith("IRON_REPLAY_QUERIES ")]
            if len(frames) != 1:
                raise RuntimeError("Missing replay inspection report")
            report["inspection"] = json.loads(frames[0])
        if report["replay"]["Diverged"]:
            print(json.dumps(report, ensure_ascii=False), flush=True)
            return 3
    if (args.sample or args.sample_frames) and not failed:
        flags = [] if args.render_sample else ["--headless", "--audio-driver", "Dummy"]
        sample_command = [game] if args.export_linux else command
        if args.sample_frames:
            flags += ["--fixed-fps", "60"]
            measurement = ["--sample-frames", str(args.sample_frames)]
        else:
            measurement = ["--sample", str(args.sample)]
        if args.seed is not None:
            measurement += ["--seed", str(args.seed)]
        log = invoke([*sample_command, *flags, "--", *measurement],
                     game.parent if args.export_linux else output, env, 300 + (args.sample or args.sample_frames))
        samples = [line.removeprefix("IRON_BENCHMARK_RESULT ") for line in log.splitlines()
                   if line.startswith("IRON_BENCHMARK_RESULT ")]
        if len(samples) != 1 or any(line.startswith("ERROR:") for line in log.splitlines()):
            raise RuntimeError("Benchmark did not finish cleanly. " + log[-3000:])
        report["sample"] = json.loads(samples[0])
        report["sample"]["Seed"] = args.seed
        report["sample"]["FixedFps"] = 60 if args.sample_frames else None
    print(json.dumps(report, ensure_ascii=False), flush=True)
    if failed:
        return 2
    if args.run:
        return subprocess.run(command, cwd=output, env=env, stdout=sys.stderr).returncode
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", type=Path, help="Local .sbproj file with its adjacent Assets folder")
    parser.add_argument("--scene", help="Override Metadata.StartupScene with an Assets-relative .scene path")
    parser.add_argument("--engine", type=Path, default=find_engine(), help="Iron editor binary")
    parser.add_argument("--output", type=Path, help="Create a persistent project in a new directory outside the source project and mounts")
    parser.add_argument("--benchmarks", action="store_true",
                        help="Bind the built-in ports of public benchmark scripts, including grid spawning and camera motion")
    sampling = parser.add_mutually_exclusive_group()
    sampling.add_argument("--sample-frames", type=int, metavar="COUNT", help="Measure fixed 60 Hz simulation frames (default seed 1)")
    parser.add_argument("--replay-frames", type=int, metavar="COUNT",
                        help="Capture and replay Box3D headlessly at 60 Hz. Exit 3 on a native state mismatch.")
    parser.add_argument("--inspect-frame", type=int, metavar="FRAME",
                        help="Include up to 64 native queries and 16 hits each for one replay frame (1-based)")
    parser.add_argument("--probe-ray", nargs=6, type=float, metavar=("X1", "Y1", "Z1", "X2", "Y2", "Z2"),
                        help="Cast an extra world-space ray on the inspected frame (Iron coordinates in metres)")
    parser.add_argument("--seed", type=int, help="Seed the benchmark movement and grid randomization")
    sampling.add_argument("--sample", type=float, metavar="SECONDS", help="Measure one GridScene locally (implies --benchmarks)")
    parser.add_argument("--render-sample", action="store_true", help="Use a game window for benchmark timing")
    parser.add_argument("--mount", type=Path, action="append", default=[], metavar="ASSETS",
                        help="Look in this asset folder after project Assets. Repeat in priority order. Bundles include all supported files.")
    parser.add_argument("--bundle", action="store_true", help="Pack supported Assets files and local SDK packages into --output")
    parser.add_argument("--export-linux", type=Path, help="Bundle, export and verify a Linux x86-64 game in a new directory")
    parser.add_argument("--run", action="store_true", help="Open the game window after checking the import")
    parser.add_argument("--strict", action="store_true", help="Exit 2 if any import warnings or unhandled components remain")
    args = parser.parse_args()
    try:
        if args.replay_frames is not None and not 1 <= args.replay_frames <= 3600:
            raise ValueError("Use --replay-frames with a count from 1 through 3600")
        if args.inspect_frame is not None and not 1 <= args.inspect_frame <= (args.replay_frames or 0):
            raise ValueError("Use --inspect-frame between 1 and --replay-frames")
        if args.probe_ray:
            start, end = args.probe_ray[:3], args.probe_ray[3:]
            if not (args.inspect_frame and math.hypot(*start) < 100000 and math.hypot(*end) < 100000
                    and 0 < math.dist(start, end) < 100000):
                raise ValueError("Use --probe-ray with --inspect-frame. Endpoints and nonzero ray length must be within 100 km.")
        if args.seed is not None and not 0 <= args.seed < 2**64:
            raise ValueError("Use an unsigned 64-bit seed")
        if args.sample_frames is not None:
            if not 1 <= args.sample_frames <= 36000:
                raise ValueError("Use --sample-frames with a count from 1 through 36000")
            args.benchmarks = True
            if args.seed is None:
                args.seed = 1
        elif args.sample is not None:
            if not 0.01 <= args.sample <= 600:
                raise ValueError("Use --sample with a duration from 0.01 through 600 seconds")
            args.benchmarks = True
        elif args.render_sample or args.seed is not None:
            raise ValueError("--render-sample and --seed require --sample or --sample-frames")
        args.project = args.project.resolve(strict=True)
        args.engine = args.engine.resolve(strict=True)
        if args.project.suffix.lower() != ".sbproj" or not args.project.is_file():
            raise ValueError("Select a local .sbproj file")
        if not (args.project.parent / "Assets").is_dir():
            raise ValueError("Missing Assets directory beside the .sbproj file")
        for index, mount in enumerate(args.mount):
            if not mount.is_dir() or mount.is_symlink() or getattr(mount, "is_junction", lambda: False)():
                raise ValueError(f"Expected an asset directory without a link: {mount}")
            args.mount[index] = mount.resolve(strict=True)
        sources = (args.project.parent, *args.mount)
        if not shutil.which("dotnet"):
            raise ValueError("Install the .NET 11 SDK and add dotnet to PATH")
        if args.export_linux:
            if not sys.platform.startswith("linux"):
                raise ValueError("Linux export verification requires a Linux host")
            directory = args.export_linux.resolve()
            if any(directory.is_relative_to(path) for path in sources) or args.export_linux.is_symlink() or directory.exists():
                raise ValueError("Use a new export directory outside the source project and mounts")
            if args.output and (directory.is_relative_to(args.output.resolve()) or args.output.resolve().is_relative_to(directory)):
                raise ValueError("Keep project output and Linux export directories separate")
            args.export_linux = directory
            args.bundle = True
        if args.bundle and not args.output and not args.export_linux:
            raise ValueError("--bundle requires --output")
        if args.output:
            output = args.output.resolve()
            if any(output.is_relative_to(path) for path in sources) or args.output.is_symlink() or output.exists():
                raise ValueError("Use a new output directory outside the source project and mounts")
            output.parent.mkdir(parents=True, exist_ok=True)
            return preview(args, output)
        with tempfile.TemporaryDirectory(prefix="iron-sbox-") as temp:
            return preview(args, Path(temp) / "IronPreview")
    except (ValueError, RuntimeError, OSError, subprocess.TimeoutExpired) as error:
        print(json.dumps({"ok": False, "error": str(error)}))
        return 1


if __name__ == "__main__":
    sys.exit(main())
