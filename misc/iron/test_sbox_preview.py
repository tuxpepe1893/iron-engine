#!/usr/bin/env python3
"""Build a linked s&box scene, check diagnostics, then run the generated project headless."""

import argparse
import json
import os
import subprocess
import zipfile
import sys
import tempfile
from pathlib import Path

from engine_defaults import default_engine


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--tool", type=Path, default=Path(__file__).parent / "cli" / "iron_sbox.py")
    parser.add_argument("--export-linux", action="store_true", help="Also publish and run the bundled Linux game")
    args = parser.parse_args()
    engine = args.engine.resolve()
    with tempfile.TemporaryDirectory(prefix="iron preview ") as tmp:
        root = Path(tmp)
        game = root / "Original Game"
        assets = game / "Assets"
        assets.mkdir(parents=True)
        source = game / "original.sbproj"
        source.write_text('{"Metadata":{"StartupScene":"other.scene"}}', encoding="utf-8")
        (game / "Original.cs").write_text("#error Do not compile original project scripts", encoding="utf-8")
        shared = root / "Shared Assets"
        shared.mkdir()
        (shared / "Look.prefab").write_text('{"RootObject":{"Name":"View","Components":[{"__type":"Sandbox.CameraComponent"}]}}',
                                             encoding="utf-8")
        (shared / "Code.cs").write_text("#error Mounted scripts must be excluded", encoding="utf-8")
        scene = assets / "main.scene"
        scene.write_text(json.dumps({"GameObjects": [{"Name": "Lamp", "Components": [
            {"__type": "Sandbox.PointLight", "Radius": 100}, {"__type": "Game.MyScript"}]}]}), encoding="utf-8")
        before = {p: p.read_bytes() for p in game.rglob("*") if p.is_file()}
        output = root / "Linked Game"
        command = [sys.executable, args.tool.resolve(), source, "--engine", engine, "--scene", "main.scene", "--mount", shared, "--strict"]
        for destination in (game / "Preview", shared / "Preview", game, output):
            result = subprocess.run([*command, "--output", destination], capture_output=True, text=True, timeout=960)
            report = json.loads(result.stdout)
            if destination != output:
                assert result.returncode == 1 and not report["ok"] and not (game / "Preview").exists(), report
                continue
            assert result.returncode == 2 and report["ok"], report
            assert report["unhandled"] == {"Game.MyScript": 1} and report["warnings"], report
            assert report["nodeTypes"]["OmniLight3D"] == 1 and report["output"] == str(output.resolve()), report
        assert not (output / "Original.cs").exists()
        # A linked project must pick up subsequent asset edits without regenerating its C# project.
        scene.write_text('{"GameObjects":[{"__Prefab":"look.prefab"}]}',
                         encoding="utf-8")
        before[scene] = scene.read_bytes()
        run = subprocess.run([engine, "--headless", "--path", output, "--quit-after", "5"],
                             text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=120, check=True)
        assert "ERROR:" not in run.stdout, run.stdout
        line = next(s for s in run.stdout.splitlines() if s.startswith("IRON_SBOX_REPORT "))
        fresh = json.loads(line.removeprefix("IRON_SBOX_REPORT "))
        assert fresh["nodeTypes"]["Camera3D"] == 1 and not fresh["unhandled"], fresh
        assert before == {p: p.read_bytes() for p in game.rglob("*") if p.is_file()}
        # A bundle must still run without the original game or its original output path.
        bundled = root / "Portable Game"
        release = root / "Linux Game"
        (assets / "Script.cs").write_text("#error Asset scripts must be excluded", encoding="utf-8")
        (assets / "unused.dll").write_bytes(b"ignore")
        if os.name != "nt":
            alias = assets / "alias.scene"
            alias.symlink_to(scene)
            bad = subprocess.run([*command, "--bundle", "--output", root / "Linked Asset"], capture_output=True,
                                 text=True, timeout=180)
            assert bad.returncode == 1 and "linked asset" in json.loads(bad.stdout)["error"], bad
            alias.unlink()
        scene.write_text('{"GameObjects":[{"__Prefab":"look.prefab"},{"Name":"Body","Components":[{"__type":"Sandbox.Rigidbody"},{"__type":"Sandbox.BoxCollider"}]},{"Name":"Grid","Components":['
                         '{"__type":"GridScene","TestName":"sample","Size":2},'
                         '{"__type":"ProceduralMove","MoveVector":"100,0,0","Speed":1}]}]}', encoding="utf-8")
        extra = ["--export-linux", release] if args.export_linux else []
        result = subprocess.run([*command, "--replay-frames", "30", "--inspect-frame", "7",
                                 "--probe-ray", "0", "10", "0", "0", "-10", "0",
                                 "--sample-frames", "15", "--seed", "42", "--bundle", "--output", bundled, *extra], text=True,
                                capture_output=True, timeout=3300)
        assert result.returncode == 0, result
        report = json.loads(result.stdout)
        assert report["project"] == "res://SboxData/game.sbproj" and report["nodeTypes"]["Camera3D"] == 1, report
        assert report["boundComponents"] == 2 and not report["unhandled"], report
        replay = report["replay"]
        assert replay["Frame"] == replay["Frames"] == 30 and replay["AtEnd"] and not replay["Diverged"], replay
        assert replay["Bytes"] > 0 and replay["Bodies"] >= 1, replay
        inspection = report["inspection"]
        assert inspection["frame"] == 7 and inspection["queryCount"] == 1, inspection
        ray = inspection["queries"][0]
        assert ray["type"] == "CastRay" and ray["hitCount"] == 1 and ray["origin"] == [0, 10, 0], ray
        assert ray["translation"] == [0, -20, 0] and ray["mask"] == "ffffffffffffffff", ray
        assert ray["hits"][0]["geometry"]["normal"] == [0, 1, 0], ray
        sample = report["sample"]
        assert sample["Name"] == "sample" and sample["Elapsed"] > 0 and sample["Headless"], sample
        assert sample["Frames"] == 15 and sample["Seed"] == 42 and sample["FixedFps"] == 60, sample
        assert 0 < sample["MedianMs"] <= sample["P95Ms"] <= sample["P99Ms"], sample
        with zipfile.ZipFile(bundled / "source.zip") as pack:
            assert set(pack.namelist()) == {"SboxData/game.sbproj", "SboxData/Assets/main.scene", "SboxData/Mount0/Look.prefab"}
        shared.rename(root / "Offline Assets")
        game.rename(root / "Offline")
        moved = bundled.rename(root / "Moved")
        assert str(engine.parent) not in (moved / "NuGet.Config").read_text(encoding="utf-8")
        assert list((moved / ".iron-sdk").glob("Godot.NET.Sdk.*.nupkg"))
        # Resolve packages in a clean directory using only the local feed.
        subprocess.run(["dotnet", "restore", "--source", moved / ".iron-sdk", "--packages", root / "Fresh",
                        "--force", "IronPreview.csproj"], cwd=moved, capture_output=True, text=True, check=True, timeout=180)
        commands = [[engine, "--path", moved]]
        if args.export_linux:
            commands.append([Path(report["executable"])])
        for launch in commands:
            run = subprocess.run([*launch, "--headless", "--quit-after", "5"], cwd=root,
                                 text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=180, check=True)
            assert "ERROR:" not in run.stdout, run.stdout
            line = next(s for s in run.stdout.splitlines() if s.startswith("IRON_SBOX_REPORT "))
            moved_report = json.loads(line.removeprefix("IRON_SBOX_REPORT "))
            assert moved_report["nodeTypes"] == report["nodeTypes"] and moved_report["boundComponents"] == 2, run.stdout
    print("IRON_SBOX_PREVIEW_PASS")


if __name__ == "__main__":
    main()
