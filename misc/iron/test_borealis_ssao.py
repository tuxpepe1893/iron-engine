#!/usr/bin/env python3
"""Check screen-space occlusion on a flat white surface beneath a raised white panel."""

import sys

from run_borealis_render_test import HEIGHT, WIDTH, read_png
from test_particle_fields import run_probes

MAIN = r"""using Godot;

public partial class Main : Node3D
{
    private Environment _env;
    private Camera3D _camera;
    private int _tick;

    private void Panel(float width, float z)
    {
        AddChild(new MeshInstance3D
        {
            Position = Vector3.Back * z,
            Mesh = new QuadMesh { Size = new Vector2(width, 8) },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                AlbedoColor = Colors.White
            }
        });
    }

    public override void _Ready()
    {
        _camera = GetNode<Camera3D>("Camera");
        _camera.Near = 0.1f;
        _camera.Far = 40;
        _env = GetNode<WorldEnvironment>("WorldEnvironment").Environment;
        _env.SsaoEnabled = false;
        _env.SsaoRadius = 1.5f;
        _env.SsaoIntensity = 4;
        _env.SsaoPower = 2;
        _env.SsaoHorizon = 0.02f;
        RenderingServer.EnvironmentSetSsaoQuality(RenderingServer.EnvironmentSsaoQuality.High, false, 0.5f, 2, 20, 30);
        Panel(15, 0);
        Panel(4, 0.3f);
    }

    public override void _Process(double delta)
    {
        switch (++_tick)
        {
            case 6: _env.SsaoEnabled = true; break;
            case 10: _env.SsaoIntensity = 0; break;
            case 14:
                _env.SsaoIntensity = 4;
                _env.SsaoRadius = 0.15f;
                break;
            case 18:
                _env.SsaoRadius = 1.5f;
                _env.SsaoHorizon = 1;
                break;
            case 22:
                _env.SsaoHorizon = 0.02f;
                RenderingServer.EnvironmentSetSsaoQuality(RenderingServer.EnvironmentSsaoQuality.Medium, true, 0.5f, 2, 20, 30);
                break;
            case 26:
                _camera.Projection = Camera3D.ProjectionType.Perspective;
                _camera.Fov = Mathf.RadToDeg(2 * Mathf.Atan(4.5f / 8));
                break;
            case 30:
                RenderingServer.EnvironmentSetSsaoQuality(RenderingServer.EnvironmentSsaoQuality.High, false, 0.5f, 2, 2, 4);
                break;
            case 34:
                RenderingServer.EnvironmentSetSsaoQuality(RenderingServer.EnvironmentSsaoQuality.High, false, 0.5f, 2, 20, 30);
                break;
            case 38:
                _env.SsaoEnabled = false;
                GD.Print("IRON_SSAO_COMPLETE");
                break;
        }
    }
}
"""

STAGES = (
    (4, "disabled", False),
    (8, "full", True),
    (12, "zero-intensity", False),
    (16, "short-radius", False),
    (20, "high-horizon", False),
    (24, "half", True),
    (28, "perspective-half", True),
    (32, "distance-fade", False),
    (36, "perspective-full", True),
    (40, "off-again", False),
)


def check_frame(path, stage, expected):
    width, height, rows = read_png(path)
    if (width, height) != (WIDTH, HEIGHT):
        return [f"{stage}: unexpected frame size {width}x{height}"]

    # At 40 pixels per metre the raised panel extends 80 pixels either side
    # of centre, or 83 in perspective. Average a strip beyond each edge.
    def strip(offset):
        x = width // 2 + offset
        return sum(row[col][1] for row in rows[height // 2 - 36 : height // 2 + 36] for col in range(x - 4, x + 4)) / 576

    front = strip(0)
    failures = []
    for side in (-1, 1):
        edge = strip(side * 90)
        rear = strip(side * 190)
        print(f"{stage} side {side}: front {front:.1f}, rear {rear:.1f}, edge {edge:.1f}")
        if min(front, rear) < 235 or abs(front - rear) > 6:
            failures.append(f"{stage}: flat surfaces darkened on side {side}")
        if expected and rear - edge < 10:
            failures.append(f"{stage}: no visible occlusion on side {side}")
        if not expected and abs(rear - edge) > 5:
            failures.append(f"{stage}: unexpected occlusion on side {side}")
    return failures


if __name__ == "__main__":
    sys.exit(run_probes(__doc__, MAIN, STAGES, check_frame, "IRON_SSAO_COMPLETE"))
