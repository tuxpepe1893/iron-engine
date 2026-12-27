#!/usr/bin/env python3
"""Measure the albedo edge on a tilted height-mapped quad across changes to its depth and projection."""

import sys

from run_borealis_render_test import read_png
from test_particle_fields import run_probes

MAIN = r"""using Godot;

public partial class Main : Node3D
{
    private StandardMaterial3D _material;
    private ImageTexture _height;
    private Image _pixels;
    private MeshInstance3D _panel;
    private int _tick;

    public override void _Ready()
    {
        var stripes = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
        stripes.Fill(Colors.Red);
        stripes.FillRect(new Rect2I(32, 0, 32, 64), Colors.Lime);
        _pixels = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
        _pixels.Fill(Colors.Black);
        _height = ImageTexture.CreateFromImage(_pixels);
        _material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.Nearest,
            AlbedoTexture = ImageTexture.CreateFromImage(stripes),
            HeightmapTexture = _height, HeightmapScale = 16,
            HeightmapMinLayers = 4, HeightmapMaxLayers = 8
        };
        _panel = new MeshInstance3D
        {
            RotationDegrees = Vector3.Up * -45,
            Mesh = new QuadMesh { Size = Vector2.One * 8 },
            MaterialOverride = _material
        };
        AddChild(_panel);
    }

    public override void _Process(double delta)
    {
        switch (++_tick)
        {
            case 6: _material.HeightmapEnabled = true; break;
            case 10: _material.HeightmapFlipTangent = true; break;
            case 14: _material.HeightmapDeepParallax = true; break;
            case 18: _material.HeightmapFlipTexture = true; break;
            case 22:
                _pixels.Fill(Colors.White);
                _height.Update(_pixels);
                break;
            case 26:
                _pixels.Fill(new Color(0.5f, 0, 0));
                _height.Update(_pixels);
                break;
            case 30: _material.HeightmapScale = -16; break;
            case 34: _panel.RotationDegrees = Vector3.Zero; break;
            case 38:
                _panel.RotationDegrees = Vector3.Up * -45;
                _material.HeightmapEnabled = false;
                GD.Print("IRON_HEIGHT_COMPLETE");
                break;
        }
    }
}
"""

# At 45 degrees, 40 px/m * 8 m * cos(angle) * sin(angle) * 0.16 gives a 25.6 px shift.
STAGES = (
    (4, "disabled", 0), (8, "simple", 26), (12, "flipped", -26),
    (16, "deep", -26), (20, "inverted", 0), (24, "updated", -26),
    (28, "half", -13), (32, "negative", 13), (36, "front", 0), (40, "removed", 0),
)


def check_frame(path, stage, expected):
    width, height, rows = read_png(path)
    edges = []
    for row in rows[height // 2 - 6 : height // 2 + 6]:
        edge = [x for x in range(-48, 49) if row[width // 2 + x][1] > 180]
        if not edge or row[width // 2 - 48][0] < 180:
            return [f"{stage}: red and green regions missing"]
        edges.append(min(edge))
    print(f"{stage}: expected {expected} px, measured {min(edges)} to {max(edges)} px")
    return [] if all(abs(x - expected) <= 4 for x in edges) else [f"{stage}: wrong displacement"]


if __name__ == "__main__":
    sys.exit(run_probes(__doc__, MAIN, STAGES, check_frame, "IRON_HEIGHT_COMPLETE"))
