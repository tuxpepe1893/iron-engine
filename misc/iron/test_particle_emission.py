#!/usr/bin/env python3
"""Exercise C# GpuParticles3D.EmitParticle through a real Borealis movie capture.

Requires the editor's local GodotSharp packages, .NET 11, Mesa and an X display
or xvfb-run. Pass --out DIR to retain the three frames checked by this test.
"""

import argparse
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from xml.sax.saxutils import quoteattr

from engine_defaults import default_engine
from run_borealis_render_test import PROJECT, run_engine
from test_borealis_particles import measure

SCENE = """[gd_scene load_steps=3 format=3]

[ext_resource type="Script" path="res://Main.cs" id="1"]

[sub_resource type="Environment" id="dark"]
background_mode = 1
background_color = Color(0, 0, 0, 1)

[node name="Main" type="Node3D"]
script = ExtResource("1")

[node name="WorldEnvironment" type="WorldEnvironment" parent="."]
environment = SubResource("dark")

[node name="Camera" type="Camera3D" parent="."]
position = Vector3(0, 0, 8)
projection = 1
size = 9.0
current = true
"""

MAIN = '''using Godot;
using Flags = Godot.GpuParticles3D.EmitFlags;

public partial class Main : Node3D
{
    private const uint All = (uint)(Flags.Position | Flags.RotationScale | Flags.Velocity | Flags.Color | Flags.Custom);
    private const string ParticleCode = """
        shader_type particles;
        void start() {
            if (RESTART_POSITION) { TRANSFORM[3].xyz = vec3(0.0); }
            if (RESTART_ROT_SCALE) {
                TRANSFORM[0].xyz = vec3(1.0, 0.0, 0.0);
                TRANSFORM[1].xyz = vec3(0.0, 1.0, 0.0);
                TRANSFORM[2].xyz = vec3(0.0, 0.0, 1.0);
            }
            if (RESTART_VELOCITY) { VELOCITY = vec3(0.0); }
            if (RESTART_COLOR) { COLOR = vec4(0.0, 0.0, 1.0, 1.0); }
            if (RESTART_CUSTOM) { CUSTOM.x = 1.0; }
            TRANSFORM[0].xyz *= CUSTOM.x;
        }
        void process() {}
        """;

    private GpuParticles3D _particles;
    private int _tick;

    public override void _Ready()
    {
        _particles = new GpuParticles3D
        {
            Emitting = false,
            Amount = 2,
            Lifetime = 4,
            LocalCoords = true,
            FixedFps = 30,
            VisibilityAabb = new Aabb(-8, -8, -8, 16, 16, 16),
            ProcessMaterial = new ShaderMaterial { Shader = new Shader { Code = ParticleCode } },
            DrawPass1 = new BoxMesh
            {
                Size = new Vector3(0.4f, 0.3f, 0.2f),
                Material = new StandardMaterial3D
                {
                    VertexColorUseAsAlbedo = true,
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
                }
            }
        };
        AddChild(_particles);
    }

    private void CheckBounds(Vector3 expected, Vector3 absent)
    {
        var bounds = _particles.CaptureAabb();
        GD.Print($"Emission bounds at tick {_tick}: {bounds}");
        if (!bounds.IsFinite() || !bounds.HasPoint(expected) ||
            !bounds.HasPoint(new Vector3(2, -1, 0)) || bounds.HasPoint(absent))
            GD.PushError($"Unexpected bounds at tick {_tick}: {bounds}");
    }

    public override void _Process(double delta)
    {
        switch (++_tick)
        {
            case 3:
                // Rotate 90 degrees, stretch local X by 1.5 and let CUSTOM.x double it again.
                var basis = new Basis(Vector3.Back, Mathf.Pi / 2).ScaledLocal(new Vector3(1.5f, 1, 1));
                _particles.EmitParticle(new Transform3D(basis, new Vector3(-3, 1, 0)),
                    Vector3.Right * 2, Colors.Red, new Color(2, 0, 0), All);
                _particles.EmitParticle(new Transform3D(Basis.Identity, new Vector3(2, -1, 0)),
                    Vector3.Zero, new Color(0, 1, 0), new Color(2, 0, 0), All);
                // The pending queue is full. This blue particle must never replace either entry.
                _particles.EmitParticle(new Transform3D(Basis.Identity, new Vector3(0, 3, 0)),
                    Vector3.Zero, Colors.Blue, Colors.White, All);
                break;
            case 10:
                CheckBounds(new Vector3(-2.6f, 1, 0), new Vector3(0, 3, 0));
                break;
            case 17:
                // A subsequent tick reuses the oldest slot. Only the position is supplied.
                // All other channels must use the shader's restart defaults.
                _particles.EmitParticle(new Transform3D(Basis.Identity.Scaled(Vector3.One * 4), new Vector3(3, 2, 0)),
                    Vector3.Left * 5, Colors.Red, new Color(3, 0, 0), (uint)Flags.Position);
                break;
            case 24:
                CheckBounds(new Vector3(3, 2, 0), new Vector3(-2, 1, 0));
                GD.Print("IRON_PARTICLE_EMISSION_COMPLETE");
                break;
        }
    }
}
'''


def write_project(project, feed):
    packages = list(feed.glob("Godot.NET.Sdk.*.nupkg"))
    if len(packages) != 1:
        raise ValueError(f"expected one Godot.NET.Sdk package in {feed}, found {len(packages)}")
    version = packages[0].stem.removeprefix("Godot.NET.Sdk.")
    settings = PROJECT.replace("BorealisRenderTest", "Emission")
    (project / "project.iron").write_text(settings + '\n[dotnet]\nproject/assembly_name="Emission"\n')
    (project / "main.tscn").write_text(SCENE)
    (project / "Main.cs").write_text(MAIN)
    (project / "NuGet.Config").write_text(
        f'<configuration><packageSources><clear/><add key="iron" value={quoteattr(str(feed))}/></packageSources></configuration>'
    )
    (project / "Emission.csproj").write_text(
        f'<Project Sdk="Godot.NET.Sdk/{version}"><PropertyGroup><TargetFramework>net11.0</TargetFramework>'
        '<EnableDynamicLoading>true</EnableDynamicLoading></PropertyGroup></Project>'
    )


def check(images):
    failures = []
    # The orthographic view spans 9 units vertically at 360p, or 40 px/unit.
    for index, image in images.items():
        expected = {"green": (400, 220, 32, 12)}
        if index < 16:
            expected["red"] = (200 + (index - 2) * 80 / 30, 140, 12, 48)
        else:
            expected["blue"] = (440, 100, 16, 12)
        if image.keys() != expected.keys():
            failures.append(f"frame {index}: expected only {sorted(expected)}, got {sorted(image)}")
        for color, (x, y, w, h) in expected.items():
            if color not in image:
                continue
            cx, cy, width, height, count = image[color]
            if abs(cx - x) > (8 if color == "red" else 3) or abs(cy - y) > 3:
                failures.append(f"frame {index}: {color} expected at ({x:.1f}, {y})")
            if abs(width - w) > 3 or abs(height - h) > 3 or count < 0.7 * w * h:
                failures.append(f"frame {index}: {color} expected a solid {w}x{h} rectangle")
    if "red" in images[7] and "red" in images[13]:
        dx = images[13]["red"][0] - images[7]["red"][0]
        if abs(dx - 16) > 4:
            failures.append(f"red particle moved {dx:.1f}px, expected 16px in six frames")
    return failures


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--rendering-driver", default="opengl3")
    parser.add_argument("--out", type=Path)
    args = parser.parse_args()
    engine = args.engine.resolve()
    if not engine.is_file() or not shutil.which("dotnet"):
        parser.error("the Iron editor and .NET 11 SDK are required")

    with tempfile.TemporaryDirectory(prefix="iron_particle_emission_") as temp:
        project = Path(temp) / "project"
        frames = Path(temp) / "frames"
        project.mkdir()
        frames.mkdir()
        write_project(project, engine.parent / "GodotSharp" / "Tools" / "nupkgs")
        env = {"NUGET_PACKAGES": str(Path(temp) / "packages"), "IRON_CSHARP_HOT_RELOAD": "0"}
        subprocess.run(
            ["dotnet", "build", "Emission.csproj", "--nologo", "-v:q", "--disable-build-servers"],
            cwd=project, env={**os.environ, **env}, check=True, timeout=300,
        )
        code, output = run_engine(engine, project, frames / "frame.png", args.rendering_driver, env)
        paths = sorted(frames.glob("frame*.png"))
        failures = []
        if code or len(paths) < 26:
            failures.append(f"editor exit {code}, captured {len(paths)} frames")
        else:
            images = {}
            for index in (7, 13, 25):
                if args.out:
                    args.out.mkdir(parents=True, exist_ok=True)
                    shutil.copyfile(paths[index], args.out / f"frame{index}.png")
                images[index] = measure(paths[index])
            failures.extend(check(images))
        if "IRON_PARTICLE_EMISSION_COMPLETE" not in output or "ERROR:" in output or "Borealis: no 3D renderer" in output:
            failures.append("C# emission/bounds checks failed or renderer reported an error")
        if failures:
            print(output)
            for failure in failures:
                print(f"FAIL {failure}", file=sys.stderr)
            return 1
    print("Borealis C# manual particle emission passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
