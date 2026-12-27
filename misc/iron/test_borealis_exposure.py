#!/usr/bin/env python3
"""Check Borealis camera overrides, exposure metering, sensitivity bounds and adaptation over time."""

import sys

from run_borealis_render_test import HEIGHT, WIDTH, read_png
from test_particle_fields import run_probes

MAIN = r"""using Godot;

public partial class Main : Node3D
{
    private readonly CameraAttributesPractical _world = new() { ExposureMultiplier = 0.25f };
    private readonly CameraAttributesPractical _camera = new()
    {
        ExposureMultiplier = 0.5f,
        ExposureSensitivity = 100,
        AutoExposureMinSensitivity = 0,
        AutoExposureMaxSensitivity = 1600,
        AutoExposureScale = 0.125f,
        AutoExposureSpeed = 64
    };
    private Camera3D _view;
    private StandardMaterial3D _right;
    private int _tick;

    private StandardMaterial3D Emitter(float x, float energy)
    {
        var material = new StandardMaterial3D
        {
            AlbedoColor = Colors.Black,
            EmissionEnabled = true,
            Emission = Colors.White,
            EmissionEnergyMultiplier = energy
        };
        AddChild(new MeshInstance3D
        {
            Position = Vector3.Right * x,
            Mesh = new QuadMesh { Size = new Vector2(8, 10) },
            MaterialOverride = material
        });
        return material;
    }

    public override void _Ready()
    {
        GetNode<WorldEnvironment>("WorldEnvironment").CameraAttributes = _world;
        _view = GetNode<Camera3D>("Camera");
        // Each half covers exactly half of the 16 x 9 orthographic view.
        Emitter(-4, 0.0625f);
        _right = Emitter(4, 1);
    }

    public override void _Process(double delta)
    {
        switch (++_tick)
        {
            case 6: _view.Attributes = _camera; break;
            case 10: _world.ExposureMultiplier = 0.0625f; break;
            case 14: _view.Attributes = null; break;
            case 18:
                _camera.ExposureMultiplier = 1;
                _camera.AutoExposureEnabled = true;
                _view.Attributes = _camera;
                break;
            case 22: _camera.AutoExposureScale = 0.0625f; break;
            // Practical attributes convert ISO bounds to luminance by multiplying
            // by 0.125 / ExposureSensitivity. At ISO 100 divide each bound by 800.
            case 26: _camera.AutoExposureMinSensitivity = 400; break;
            case 31:
                _camera.AutoExposureMinSensitivity = 0;
                _camera.AutoExposureMaxSensitivity = 100;
                break;
            case 36: _camera.AutoExposureEnabled = false; break;
            case 40:
                _camera.AutoExposureMaxSensitivity = 1600;
                _camera.AutoExposureScale = 0.125f;
                _camera.AutoExposureSpeed = 0.05f;
                _camera.AutoExposureEnabled = true;
                break;
            case 44: _right.EmissionEnergyMultiplier = 0.0625f; break;
            case 50: _camera.AutoExposureSpeed = 64; break;
            case 56:
                var other = new Camera3D
                {
                    Position = _view.Position, Projection = _view.Projection, Size = _view.Size,
                    Attributes = new CameraAttributesPractical { ExposureMultiplier = 0.25f }
                };
                AddChild(other);
                other.MakeCurrent();
                break;
            case 60:
                _view.MakeCurrent();
                GD.Print("IRON_EXPOSURE_COMPLETE");
                break;
        }
    }
}
"""

# Expected linear RGB per half. The geometric mean of 1/16 and 1 is 1/4,
# so an automatic scale of 1/8 gives a multiplier of 1/2. Once the whole
# view is 1/16 the new target is 2. The slow sample should still be close
# to the old gain after only a few movie frames at 30 Hz.
STAGES = (
    (4, "world", (1 / 64, 1 / 4)),
    (8, "camera", (1 / 32, 1 / 2)),
    (12, "world-overridden", (1 / 32, 1 / 2)),
    (16, "world-restored", (1 / 256, 1 / 16)),
    (20, "geometric-mean", (1 / 32, 1 / 2)),
    (24, "scale", (1 / 64, 1 / 4)),
    (29, "minimum", (1 / 128, 1 / 8)),
    (34, "maximum", (1 / 32, 1 / 2)),
    (38, "disabled", (1 / 16, 1)),
    (42, "reenabled", (1 / 32, 1 / 2)),
    (48, "slow-adaptation", (1 / 32, 1 / 32)),
    (54, "fast-adaptation", (1 / 8, 1 / 8)),
    (58, "camera-switch", (1 / 64, 1 / 64)),
    (62, "camera-return", (1 / 8, 1 / 8)),
)


def srgb(linear):
    encoded = 12.92 * linear if linear <= 0.0031308 else 1.055 * linear ** (1 / 2.4) - 0.055
    return round(255 * encoded)


def check_frame(path, stage, expected):
    width, height, rows = read_png(path)
    if (width, height) != (WIDTH, HEIGHT):
        return [f"{stage}: unexpected frame size {width}x{height}"]
    failures = []
    samples = []
    for side, x, linear in zip(("left", "right"), (width // 4, 3 * width // 4), expected):
        y = height // 2
        pixels = [pixel for row in rows[y - 6 : y + 6] for pixel in row[x - 6 : x + 6]]
        color = tuple(round(sum(channel) / len(pixels)) for channel in zip(*pixels))
        samples.append(color)
        target = srgb(linear)
        if any(abs(value - target) > 12 for value in color):
            failures.append(f"{stage} {side}: expected gray {target} +/- 12, got {color}")
    print(f"{stage}: left {samples[0]}, right {samples[1]}")
    return failures


if __name__ == "__main__":
    sys.exit(run_probes(__doc__, MAIN, STAGES, check_frame, "IRON_EXPOSURE_COMPLETE"))
