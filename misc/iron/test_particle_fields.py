#!/usr/bin/env python3
"""Render GPUParticles3D collider and attractor probes with the editor under Xvfb.

Each probe is a stationary particle. Its process shader displays the field response
as green, no field as blue, or an incorrect response as red. Use --out DIR to
retain snapshots. Requires the same .NET 11 and Mesa setup as test_particle_emission.py.
"""

import argparse
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

from engine_defaults import default_engine
from run_borealis_render_test import HEIGHT, WIDTH, read_png, run_engine
from test_particle_emission import write_project

MAIN = '''using Godot;

public partial class Main : Node3D
{
    private const string Probe = """
        shader_type particles;
        uniform bool attractor;

        void start() {
            TRANSFORM = EMISSION_TRANSFORM;
            VELOCITY = vec3(0.0);
        }

        void process() {
            bool idle = !COLLIDED && length(ATTRACTOR_FORCE) < 0.001;
            bool correct;
            if (attractor) {
                correct = !COLLIDED && ATTRACTOR_FORCE.x < -0.05 && length(ATTRACTOR_FORCE.yz) < 0.01;
            } else {
                // Both colliders have a surface at +1 relative to their centers.
                // The particle is at +0.75 with a collision radius of 0.1.
                correct = COLLIDED && COLLISION_NORMAL.x > 0.99 && length(COLLISION_NORMAL.yz) < 0.01
                    && abs(COLLISION_DEPTH - 0.35) < 0.02 && length(ATTRACTOR_FORCE) < 0.001;
            }
            COLOR = idle ? vec4(0.0, 0.0, 1.0, 1.0)
                : (correct ? vec4(0.0, 1.0, 0.0, 1.0) : vec4(1.0, 0.0, 0.0, 1.0));
        }
        """;

    private readonly Node3D[] _fields = {
        new GpuParticlesCollisionSphere3D { Radius = 1 },
        new GpuParticlesCollisionBox3D { Size = Vector3.One * 2 },
        new GpuParticlesAttractorSphere3D { Radius = 1, Strength = 4, Attenuation = 1, Directionality = 0 },
        new GpuParticlesAttractorBox3D { Size = Vector3.One * 2, Strength = 4, Attenuation = 1, Directionality = 0 }
    };
    private int _tick;

    private static void Mask(Node3D field, uint mask)
    {
        if (field is GpuParticlesCollision3D collider) collider.CullMask = mask;
        else ((GpuParticlesAttractor3D)field).CullMask = mask;
    }

    public override void _Ready()
    {
        var shader = new Shader { Code = Probe };
        var box = new BoxMesh
        {
            Size = Vector3.One * 0.6f,
            Material = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                VertexColorUseAsAlbedo = true
            }
        };
        for (int i = 0; i < _fields.Length; i++)
        {
            var field = _fields[i];
            uint layer = 1u << i;
            var position = new Vector3(-4.5f + i * 3, 0, 0);
            field.Position = position - Vector3.Right * 0.75f;
            Mask(field, layer);
            AddChild(field);
            var material = new ShaderMaterial { Shader = shader };
            material.SetShaderParameter("attractor", field is GpuParticlesAttractor3D);
            AddChild(new GpuParticles3D
            {
                Position = position,
                Layers = layer,
                Amount = 1,
                Lifetime = 4,
                FixedFps = 30,
                LocalCoords = i % 2 == 0,
                CollisionBaseSize = 0.1f,
                VisibilityAabb = new Aabb(-2, -2, -2, 4, 4, 4),
                DrawPass1 = box,
                ProcessMaterial = material
            });
        }
    }

    public override void _Process(double delta)
    {
        ++_tick;
        if (_tick > 26) return;
        for (int i = 0; i < _fields.Length; i++)
        {
            var field = _fields[i];
            switch (_tick)
            {
                case 7:
                    Mask(field, 16);
                    break;
                case 12:
                    Mask(field, 1u << i);
                    field.Visible = false;
                    break;
                case 17:
                    field.Position += Vector3.Up * 1.75f;
                    field.Visible = true;
                    break;
                case 21:
                    field.Position -= Vector3.Up * 1.75f;
                    break;
                case 26:
                    field.QueueFree();
                    break;
            }
        }
        if (_tick == 26) GD.Print("IRON_PARTICLE_FIELDS_COMPLETE");
    }
}
'''

PROBES = ("sphere collision/local", "box collision/world", "sphere attraction/local", "box attraction/world")
STAGES = (
    (4, "initial", "green"),
    (9, "masked", "blue"),
    (14, "hidden", "blue"),
    (19, "moved", "blue"),
    (23, "restored", "green"),
    (28, "removed", "blue"),
)


def check_frame(path, stage, expected):
    width, height, rows = read_png(path)
    if (width, height) != (WIDTH, HEIGHT):
        return [f"{stage}: unexpected frame size {width}x{height}"]
    failures = []
    for i, name in enumerate(PROBES):
        # 40 px/world unit in the shared orthographic scene. Use a 16x16 patch
        # inside the 24x24 mesh, avoiding the partially covered edge pixels.
        x, y = width // 2 + (i * 120 - 180), height // 2
        counts = dict(red=0, green=0, blue=0)
        for row in rows[y - 8 : y + 8]:
            for r, g, b in row[x - 8 : x + 8]:
                if g > 80 and g > max(r, b) + 50:
                    counts["green"] += 1
                elif b > 80 and b > max(r, g) + 50:
                    counts["blue"] += 1
                elif r > 80 and r > max(g, b) + 50:
                    counts["red"] += 1
        if counts[expected] < 240:
            failures.append(f"{stage} {name}: expected {expected} at ({x}, {y}), got {counts}")
    if not failures:
        print(f"{stage}: four {expected} probes")
    return failures


def run_probes(description, script, stages, check, marker):
    parser = argparse.ArgumentParser(description=description)
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--rendering-driver", default="opengl3")
    parser.add_argument("--out", type=Path)
    args = parser.parse_args()
    engine = args.engine.resolve()
    if not engine.is_file() or not shutil.which("dotnet"):
        parser.error("the Iron editor and .NET 11 SDK are required")

    with tempfile.TemporaryDirectory(prefix="iron_particle_fields_") as temp:
        project = Path(temp) / "project"
        frames = Path(temp) / "frames"
        project.mkdir()
        frames.mkdir()
        write_project(project, engine.parent / "GodotSharp" / "Tools" / "nupkgs")
        (project / "Main.cs").write_text(script)
        env = {"NUGET_PACKAGES": str(Path(temp) / "packages"), "IRON_CSHARP_HOT_RELOAD": "0"}
        subprocess.run(
            ["dotnet", "build", "Emission.csproj", "--nologo", "-v:q", "--disable-build-servers"],
            cwd=project, env={**os.environ, **env}, check=True, timeout=300,
        )
        code, output = run_engine(engine, project, frames / "frame.png", args.rendering_driver, env, frame_count=max(30, stages[-1][0] + 2))
        paths = sorted(frames.glob("frame*.png"))
        failures = []
        if code or len(paths) <= stages[-1][0]:
            failures.append(f"editor exit {code}, captured {len(paths)} frames")
        else:
            for index, stage, expected in stages:
                if args.out:
                    args.out.mkdir(parents=True, exist_ok=True)
                    shutil.copyfile(paths[index], args.out / f"{index:02d}-{stage}.png")
                failures.extend(check(paths[index], stage, expected))
        if marker not in output or "ERROR:" in output or "Borealis: no 3D renderer" in output:
            failures.append("C# probe script failed or renderer reported an error")
        if failures:
            print(output)
            for failure in failures:
                print(f"FAIL {failure}", file=sys.stderr)
            return 1
    print(f"{marker} render test passed")
    return 0


if __name__ == "__main__":
    sys.exit(run_probes(__doc__, MAIN, STAGES, check_frame, "IRON_PARTICLE_FIELDS_COMPLETE"))
