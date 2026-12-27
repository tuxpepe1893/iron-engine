#!/usr/bin/env python3
"""Measure indirect color transfer from a raised emissive panel onto a neutral receiver."""

import sys

from run_borealis_render_test import HEIGHT, WIDTH, read_png
from test_particle_fields import run_probes

MAIN = r"""using Godot;

public partial class Main : Node3D
{
    private Environment _env;
    private Camera3D _camera;
    private int _tick;
    private StandardMaterial3D _source;

    private void Panel(float width, float z, StandardMaterial3D material)
    {
        AddChild(new MeshInstance3D
        {
            Position = Vector3.Back * z,
            Mesh = new QuadMesh { Size = new Vector2(width, 8) },
            MaterialOverride = material
        });
    }

    public override void _Ready()
    {
        _camera = GetNode<Camera3D>("Camera");
        _camera.Near = 0.1f;
        _camera.Far = 40;
        _env = GetNode<WorldEnvironment>("WorldEnvironment").Environment;
        _env.SsilEnabled = false;
        _env.SsilRadius = 1.5f;
        _env.SsilIntensity = 4;
        // These parallel surfaces have identical normals.
        _env.SsilNormalRejection = 0;
        _env.GlowEnabled = false;
        RenderingServer.EnvironmentSetSsilQuality(RenderingServer.EnvironmentSsilQuality.High, false, 0.5f, 2, 20, 30);
        Panel(15, 0, new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(0.45f, 0.45f, 0.45f)
        });
        _source = new StandardMaterial3D
        {
            AlbedoColor = Colors.Black,
            EmissionEnabled = true,
            Emission = Colors.Red,
            EmissionEnergyMultiplier = 5
        };
        Panel(4, 0.3f, _source);
    }

    public override void _Process(double delta)
    {
        switch (++_tick)
        {
            case 6: _env.SsilEnabled = true; break;
            case 10: _env.SsilIntensity = 0; break;
            case 14:
                _env.SsilIntensity = 4;
                _env.SsilRadius = 0.15f;
                break;
            case 18:
                _env.SsilRadius = 1.5f;
                _source.Emission = Colors.Blue;
                break;
            case 22:
                RenderingServer.EnvironmentSetSsilQuality(RenderingServer.EnvironmentSsilQuality.Medium, true, 0.5f, 2, 20, 30);
                break;
            case 26:
                _camera.Projection = Camera3D.ProjectionType.Perspective;
                _camera.Fov = Mathf.RadToDeg(2 * Mathf.Atan(4.5f / 8));
                break;
            case 30:
                RenderingServer.EnvironmentSetSsilQuality(RenderingServer.EnvironmentSsilQuality.High, false, 0.5f, 2, 2, 4);
                break;
            case 34:
                RenderingServer.EnvironmentSetSsilQuality(RenderingServer.EnvironmentSsilQuality.High, false, 0.5f, 2, 20, 30);
                break;
            case 38:
                _env.SsilEnabled = false;
                GD.Print("IRON_SSIL_COMPLETE");
                break;
        }
    }
}
"""

# Each frame checks the emitter channel (0 red, 2 blue) and whether it should tint the receiver.
STAGES = (
    (4, "disabled", (0, False)),
    (8, "full", (0, True)),
    (12, "zero-intensity", (0, False)),
    (16, "short-radius", (0, False)),
    (20, "blue-source", (2, True)),
    (24, "half", (2, True)),
    (28, "perspective-half", (2, True)),
    (32, "distance-fade", (2, False)),
    (36, "perspective-full", (2, True)),
    (40, "off-again", (2, False)),
)


def check_frame(path, stage, expected):
    width, height, rows = read_png(path)
    if (width, height) != (WIDTH, HEIGHT):
        return [f"{stage}: unexpected frame size {width}x{height}"]

    # The panel covers 80 pixels on either side of centre (83 in perspective).
    # Keep the near strip outside that silhouette and the far strip beyond the
    # 60-pixel light radius. Average over many rows to tolerate sample noise.
    def strip(offset):
        x = width // 2 + offset
        pixels = [pixel for row in rows[height // 2 - 36 : height // 2 + 36] for pixel in row[x - 4 : x + 4]]
        return tuple(round(sum(pixel[c] for pixel in pixels) / len(pixels), 1) for c in range(3))

    channel, lit = expected
    front = strip(0)
    failures = []
    if front[channel] < 200 or max(front[1], front[2 - channel]) > 50:
        failures.append(f"{stage}: unexpected emitter color {front}")
    for side in (-1, 1):
        edge = strip(side * 90)
        rear = strip(side * 190)
        print(f"{stage} side {side}: source {front}, rear {rear}, edge {edge}")
        if min(rear) < 45 or max(rear) > 205 or max(rear) - min(rear) > 6:
            failures.append(f"{stage}: expected a dim neutral receiver on side {side}")
        if lit:
            gain = edge[channel] - rear[channel]
            tint = edge[channel] - max(edge[1], edge[2 - channel])
            if gain < 8 or tint < 8:
                failures.append(f"{stage}: missing reflected color on side {side}, gain {gain:.1f}, tint {tint:.1f}")
        elif any(abs(a - b) > 5 for a, b in zip(edge, rear)):
            failures.append(f"{stage}: unexpected indirect illumination on side {side}")
    return failures


if __name__ == "__main__":
    sys.exit(run_probes(__doc__, MAIN, STAGES, check_frame, "IRON_SSIL_COMPLETE"))
