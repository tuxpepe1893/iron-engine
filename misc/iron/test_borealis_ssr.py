#!/usr/bin/env python3
"""Check screen-space reflections against the projected mirror image of an emissive panel."""

import math
import sys

from run_borealis_render_test import HEIGHT, WIDTH, read_png
from test_particle_fields import run_probes

MAIN = r"""using Godot;

public partial class Main : Node3D
{
    private Environment _env;
    private StandardMaterial3D _source;
    private int _tick;

    public override void _Ready()
    {
        var camera = GetNode<Camera3D>("Camera");
        camera.Projection = Camera3D.ProjectionType.Perspective;
        camera.Fov = 60;
        camera.Near = 0.1f;
        camera.Far = 40;
        camera.Position = new Vector3(0, 3, 8);
        camera.LookAt(Vector3.Zero, Vector3.Up);

        _env = GetNode<WorldEnvironment>("WorldEnvironment").Environment;
        _env.GlowEnabled = false;
        _env.SsrEnabled = false;
        _env.SsrMaxSteps = 256;
        _env.SsrDepthTolerance = 0.5f;
        _env.SsrFadeIn = _env.SsrFadeOut = 0.1f;
        RenderingServer.EnvironmentSetSsrHalfSize(false);

        AddChild(new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(24, 24) },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                AlbedoColor = new Color(0.10f, 0.10f, 0.10f)
            }
        });
        _source = new StandardMaterial3D
        {
            AlbedoColor = Colors.Black,
            EmissionEnabled = true,
            Emission = Colors.Red,
            EmissionEnergyMultiplier = 5
        };
        AddChild(new MeshInstance3D
        {
            Position = new Vector3(1.5f, 2, 0),
            Mesh = new QuadMesh { Size = new Vector2(2.4f, 2.4f) },
            MaterialOverride = _source
        });
    }

    public override void _Process(double delta)
    {
        switch (++_tick)
        {
            case 6: _env.SsrEnabled = true; break;
            case 10: RenderingServer.EnvironmentSetSsrHalfSize(true); break;
            case 14: _source.Emission = Colors.Blue; break;
            case 18: _env.SsrMaxSteps = 4; break;
            case 22:
                _env.SsrMaxSteps = 256;
                RenderingServer.EnvironmentSetSsrHalfSize(false);
                break;
            case 26:
                _env.SsrEnabled = false;
                GD.Print("IRON_SSR_COMPLETE");
                break;
        }
    }
}
"""

# Source channel (red or blue) and whether the floor should reflect it.
STAGES = (
    (4, "disabled", (0, False)),
    (8, "red-full", (0, True)),
    (12, "red-half", (0, True)),
    (16, "blue-half", (2, True)),
    (20, "short-ray", (2, False)),
    (24, "blue-full", (2, True)),
    (28, "off-again", (2, False)),
)


def project(x, y):
    # Camera at (0, 3, 8), aimed at the origin. All points are on z = 0.
    # Camera up is (0, 8, -3) / distance and forward is (0, -3, -8) / distance.
    distance = math.hypot(3, 8)
    focal = HEIGHT / (2 * math.tan(math.radians(30)))
    depth = distance - y * 3 / distance
    return round(WIDTH / 2 + focal * x / depth), round(HEIGHT / 2 - focal * y * 8 / distance / depth)


def check_frame(path, stage, expected):
    width, height, rows = read_png(path)
    if (width, height) != (WIDTH, HEIGHT):
        return [f"{stage}: unexpected frame size {width}x{height}"]

    def sample(x, y):
        pixels = [p for row in rows[y - 10 : y + 10] for p in row[x - 10 : x + 10]]
        return tuple(round(sum(p[c] for p in pixels) / len(pixels), 1) for c in range(3))

    # Reflect the source across the y = 0 floor. The control patch is at
    # the same grazing angle on the opposite side of the image.
    source = sample(*project(1.5, 2))
    mirror = sample(*project(1.5, -2))
    floor = sample(*project(-1.5, -2))
    print(f"{stage}: source {source}, reflection {mirror}, floor {floor}")
    channel, reflected = expected
    failures = []
    if source[channel] < 205 or max(source[1], source[2 - channel]) > 55:
        failures.append(f"{stage}: incorrect source color")
    if not 5 <= min(floor) <= max(floor) <= 100 or max(floor) - min(floor) > 8:
        failures.append(f"{stage}: expected neutral dark floor away from the reflection")
    if reflected:
        if mirror[channel] - floor[channel] < 25 or mirror[channel] - max(mirror[1], mirror[2 - channel]) < 25:
            failures.append(f"{stage}: missing or incorrectly colored reflection at {project(1.5, -2)}")
    elif any(abs(a - b) > 7 for a, b in zip(mirror, floor)):
        failures.append(f"{stage}: unexpected reflected light")
    return failures


if __name__ == "__main__":
    sys.exit(run_probes(__doc__, MAIN, STAGES, check_frame, "IRON_SSR_COMPLETE"))
