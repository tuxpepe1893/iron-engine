#!/usr/bin/env python3
"""Verify start, collision, constant and end sub-emission in an orthographic capture."""

import sys

from run_borealis_render_test import read_png
from test_particle_fields import run_probes

MAIN = r"""using Godot;
using Mode = Godot.ParticleProcessMaterial.SubEmitterModeEnum;

public partial class Main : Node3D
{
    private readonly Mode[] _modes = { Mode.AtStart, Mode.AtCollision, Mode.Constant, Mode.AtEnd };

    public override void _Ready()
    {
        var box = new BoxMesh
        {
            Size = Vector3.One * 0.6f,
            Material = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                VertexColorUseAsAlbedo = true
            }
        };
        var shader = new Shader { Code = @"
            shader_type particles;
            void start() {
                bool valid = !RESTART_POSITION && !RESTART_ROT_SCALE && !RESTART_VELOCITY;
                COLOR = valid ? vec4(0.0, 1.0, 0.0, 1.0) : vec4(1.0, 0.0, 0.0, 1.0);
                TRANSFORM[3].y += float(INDEX);
                VELOCITY = vec3(0.0);
            }
            void process() {}
        " };
        for (int i = 0; i < _modes.Length; ++i)
        {
            var origin = new Vector3(-4.5f + 3 * i, 0, 0);
            var child = new GpuParticles3D
            {
                Name = $"Child{i}", Position = origin + Vector3.Up * 2,
                Amount = 2, Lifetime = 4, LocalCoords = (i & 1) == 0,
                VisibilityAabb = new Aabb(-4, -4, -4, 8, 8, 8), FixedFps = 30,
                ProcessMaterial = new ShaderMaterial { Shader = shader }, DrawPass1 = box
            };
            AddChild(child);
            var material = new ParticleProcessMaterial
            {
                Gravity = Vector3.Zero, SubEmitterMode = _modes[i], SubEmitterKeepVelocity = true,
                SubEmitterAmountAtStart = 2, SubEmitterAmountAtEnd = 2, SubEmitterAmountAtCollision = 2,
                SubEmitterFrequency = 10,
            };
            if (_modes[i] == Mode.AtCollision)
            {
                material.CollisionMode = ParticleProcessMaterial.CollisionModeEnum.HideOnContact;
                AddChild(new GpuParticlesCollisionSphere3D { Radius = 1, Position = origin - Vector3.Right * 0.75f });
            }
            var source = new GpuParticles3D
            {
                Position = origin, Amount = 1, Lifetime = 0.5, OneShot = true,
                FixedFps = 30, LocalCoords = (i & 2) == 0,
                VisibilityAabb = new Aabb(-2, -2, -2, 4, 4, 4),
                ProcessMaterial = material, DrawPass1 = new BoxMesh { Size = Vector3.One * 0.01f }
            };
            AddChild(source);
            source.SubEmitter = source.GetPathTo(child);
            source.Restart();
        }
        // A local source rotated 90 degrees maps its local X to world Y.
        var receiver = new GpuParticles3D
        {
            Name = "Payload", LocalCoords = false, Amount = 1, Lifetime = 4, FixedFps = 30,
            VisibilityAabb = new Aabb(-4, -4, -4, 8, 8, 8), DrawPass1 = box,
            ProcessMaterial = new ShaderMaterial { Shader = new Shader { Code = @"
                shader_type particles;
                void start() {
                    bool valid = !RESTART_POSITION && !RESTART_ROT_SCALE && !RESTART_VELOCITY
                        && !RESTART_COLOR && !RESTART_CUSTOM
                        && distance(VELOCITY, vec3(0.0, 2.0, 0.0)) < 0.001
                        && distance(TRANSFORM[0].xyz, vec3(0.0, 1.0, 0.0)) < 0.001
                        && COLOR == vec4(0.25, 0.5, 0.75, 1.0) && CUSTOM == vec4(2.0, 3.0, 4.0, 5.0);
                    COLOR = valid ? vec4(0.0, 1.0, 0.0, 1.0) : vec4(1.0, 0.0, 0.0, 1.0);
                    VELOCITY = vec3(0.0);
                }
                void process() {}
            " } }
        };
        AddChild(receiver);
        var sender = new GpuParticles3D
        {
            Position = Vector3.Down * 3, RotationDegrees = new Vector3(0, 0, 90),
            Amount = 1, Lifetime = 4, FixedFps = 30, LocalCoords = true,
            DrawPass1 = new BoxMesh { Size = Vector3.One * 0.01f },
            ProcessMaterial = new ShaderMaterial { Shader = new Shader { Code = @"
                shader_type particles;
                void start() {
                    mat4 pose = mat4(1.0);
                    pose[3].x = 1.0;
                    uint fields = FLAG_EMIT_POSITION | FLAG_EMIT_ROT_SCALE | FLAG_EMIT_VELOCITY
                                | FLAG_EMIT_COLOR | FLAG_EMIT_CUSTOM;
                    emit_subparticle(pose, vec3(2.0, 0.0, 0.0), vec4(0.25, 0.5, 0.75, 1.0),
                                     vec4(2.0, 3.0, 4.0, 5.0), fields);
                }
                void process() {}
            " } }
        };
        AddChild(sender);
        sender.SubEmitter = sender.GetPathTo(receiver);
        sender.Restart();
        GD.Print("IRON_SUB_EMITTERS_READY");
    }
}
"""

STAGES = ((9, "early", (True, True, True, False)), (25, "late", (True,) * 4))


def check_frame(path, stage, expected):
    width, height, rows = read_png(path)
    failures = []
    for i, mode in enumerate(("start", "collision", "constant", "end")):
        for slot in range(2):
            x, y = width // 2 + i * 120 - 180, height // 2 - slot * 40
            patch = [pixel for row in rows[y - 6 : y + 6] for pixel in row[x - 6 : x + 6]]
            count = sum(g > 90 and g > max(r, b) + 50 for r, g, b in patch)
            if (expected[i] and count < 130) or (not expected[i] and any(max(p) > 70 for p in patch)):
                failures.append(f"{stage} {mode} slot {slot} at ({x},{y}) got {count} green pixels, center {rows[y][x]}")
    payload = rows[height // 2 + 80][width // 2]
    if payload[1] < 90 or payload[1] < max(payload[0], payload[2]) + 50:
        failures.append(f"{stage} custom payload expected green, got {payload}")
    return failures


if __name__ == "__main__":
    sys.exit(run_probes(__doc__, MAIN, STAGES, check_frame, "IRON_SUB_EMITTERS_READY"))
