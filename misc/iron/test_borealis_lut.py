#!/usr/bin/env python3
"""Check linear RGB curves, 3D color grading and live LUT changes."""

import sys

from run_borealis_render_test import read_png
from test_particle_fields import run_probes

MAIN = r"""using Godot;

public partial class Main : Node3D
{
    private Environment _env;
    private GradientTexture1D _curves;
    private ImageTexture3D _volume;
    private int _tick;

    public override void _Ready()
    {
        _env = GetNode<WorldEnvironment>("WorldEnvironment").Environment;
        _env.AdjustmentEnabled = false;
        AddChild(new MeshInstance3D
        {
            Mesh = new QuadMesh { Size = new Vector2(6, 6) },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                AlbedoColor = new Color(0.25f, 0.5f, 0.75f)
            }
        });
        _curves = new GradientTexture1D { Width = 2, Gradient = new Gradient() };
        _env.AdjustmentColorCorrection = _curves;
        var slices = new Godot.Collections.Array<Image>();
        for (int z = 0; z < 2; z++)
        {
            var slice = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
            for (int y = 0; y < 2; y++)
                for (int x = 0; x < 2; x++)
                    slice.SetPixel(x, y, new Color(z, x, y));
            slices.Add(slice);
        }
        _volume = new ImageTexture3D();
        if (_volume.Create(Image.Format.Rgba8, 2, 2, 2, false, slices) != Error.Ok)
            GD.PushError("Cannot initialize the color grading volume");
    }

    public override void _Process(double delta)
    {
        switch (++_tick)
        {
            case 6: _env.AdjustmentEnabled = true; break;
            case 10: _curves.Gradient.Colors = new[] { Colors.Red, Colors.Magenta }; break;
            case 14: _env.AdjustmentColorCorrection = _volume; break;
            case 18: _env.AdjustmentEnabled = false; break;
            case 22:
                _env.AdjustmentEnabled = true;
                _env.AdjustmentSaturation = 0;
                break;
            case 26:
                _env.AdjustmentSaturation = 1;
                _env.AdjustmentColorCorrection = _curves;
                break;
            case 30:
                _env.AdjustmentColorCorrection = null;
                GD.Print("IRON_LUT_COMPLETE");
                break;
        }
    }
}
"""

STAGES = (
    (4, "disabled", (64, 128, 191)),
    (8, "identity", (64, 128, 191)),
    (12, "curve-edit", (255, 0, 191)),
    (16, "rotate-rgb", (191, 64, 128)),
    (20, "disabled-volume", (64, 128, 191)),
    (24, "desaturated", (140, 140, 140)),
    (28, "restore-curves", (255, 0, 191)),
    (32, "removed", (64, 128, 191)),
)


def check_frame(path, stage, expected):
    width, height, rows = read_png(path)
    pixel = rows[height // 2][width // 2][:3]
    print(f"{stage} {pixel} expected {expected}")
    return [f"{stage} incorrect LUT output"] if any(abs(a - b) > 6 for a, b in zip(pixel, expected)) else []


if __name__ == "__main__":
    sys.exit(run_probes(__doc__, MAIN, STAGES, check_frame, "IRON_LUT_COMPLETE"))
