#!/usr/bin/env python3
"""Exercise projected decals, layers, fading and cleanup in an exported frame sequence."""

import sys

from run_borealis_render_test import read_png
from test_particle_fields import run_probes

MAIN = r"""using Godot;

public partial class Main : Node3D
{
    private Decal _paint;
    private int _tick;

    private static ImageTexture Solid(Color color)
    {
        var image = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
        image.Fill(color);
        return ImageTexture.CreateFromImage(image);
    }

    public override void _Ready()
    {
        AddChild(new DirectionalLight3D { LightEnergy = 0.36f });
        for (int i = 0; i < 2; ++i)
        {
            AddChild(new MeshInstance3D
            {
                Name = i == 0 ? "Left" : "Right",
                Position = Vector3.Right * (i == 0 ? -2 : 2),
                Layers = 1u << i,
                Mesh = new QuadMesh { Size = new Vector2(4, 5) },
                MaterialOverride = new StandardMaterial3D { AlbedoColor = Colors.White, Roughness = 1 }
            });
        }
        _paint = new Decal
        {
            Size = new Vector3(6, 1, 3), RotationDegrees = new Vector3(90, 0, 0),
            CullMask = 1, TextureAlbedo = Solid(Colors.Red), UpperFade = 0, LowerFade = 0
        };
        AddChild(_paint);
        GD.Print("IRON_DECALS_READY");
    }

    public override void _Process(double delta)
    {
        switch (++_tick)
        {
            case 6: _paint.CullMask = 2; break;
            case 10:
                _paint.CullMask = 3;
                _paint.TextureAlbedo = Solid(Colors.Blue);
                break;
            case 14:
                _paint.Size = new Vector3(2, 1, 3);
                _paint.Position = Vector3.Left * 2;
                break;
            case 18:
                _paint.DistanceFadeEnabled = true;
                _paint.DistanceFadeBegin = 1;
                _paint.DistanceFadeLength = 1;
                break;
            case 22:
                _paint.DistanceFadeEnabled = false;
                _paint.Position = Vector3.Right * 2;
                _paint.TextureAlbedo = Solid(Colors.Lime);
                break;
            case 26:
                _paint.Position += Vector3.Back * 0.4f;
                _paint.LowerFade = 4;
                break;
            case 30:
                _paint.LowerFade = 0;
                _paint.Position = Vector3.Zero;
                _paint.Size = new Vector3(6, 1, 3);
                var split = Image.CreateEmpty(32, 8, false, Image.Format.Rgba8);
                split.Fill(Colors.Red);
                split.FillRect(new Rect2I(16, 0, 16, 8), Colors.Blue);
                _paint.TextureAlbedo = ImageTexture.CreateFromImage(split);
                break;
            case 34:
                _paint.TextureAlbedo = null;
                _paint.TextureEmission = Solid(Colors.White);
                _paint.EmissionEnergy = 6;
                _paint.Modulate = new Color(1, 0, 0, 0);
                break;
            case 38: _paint.TextureEmission = Solid(new Color(1, 1, 1, 0)); break;
            case 42:
                _paint.TextureEmission = null;
                _paint.TextureAlbedo = Solid(Colors.White);
                _paint.Modulate = Colors.Blue;
                _paint.CullMask = 2;
                GetNode<MeshInstance3D>("Left").Layers = 2;
                break;
            case 46: _paint.AlbedoMix = 0; break;
            case 50:
                _paint.AlbedoMix = 1;
                _paint.Position = Vector3.Forward * 0.4f;
                _paint.UpperFade = 4;
                break;
            case 54: _paint.QueueFree(); break;
        }
    }
}
"""

STAGES = (
    (4, "initial", ("red", "white")),
    (8, "switch-mask", ("white", "red")),
    (12, "texture", ("blue", "blue")),
    (16, "resize", ("blue", "white")),
    (20, "distance", ("white", "white")),
    (24, "move", ("white", "green")),
    (28, "depth", ("white", "white")),
    (32, "orientation", ("red", "blue")),
    (36, "emission", ("glow", "glow")),
    (40, "transparent", ("white", "white")),
    (44, "receiver", ("blue", "blue")),
    (48, "mix", ("white", "white")),
    (52, "upper", ("white", "white")),
    (56, "free", ("white", "white")),
)


def check_frame(path, stage, expected):
    width, height, rows = read_png(path)
    failures = []
    for offset, color in zip((-80, 80, 146), (*expected, "white")):
        x, y = width // 2 + offset, height // 2
        sample = rows[y][x]
        if color == "glow":
            valid = sample[0] > max(sample[1:]) + 35 and min(sample) > 90
        elif color == "white":
            valid = min(sample) > 100 and max(sample) - min(sample) < 24
        else:
            index = ("red", "green", "blue").index(color)
            valid = sample[index] > 100 and all(v < 70 for i, v in enumerate(sample) if i != index)
        if not valid:
            failures.append(f"{stage}: expected {color} at {x},{y}, got {sample}")
    return failures


if __name__ == "__main__":
    sys.exit(run_probes(__doc__, MAIN, STAGES, check_frame, "IRON_DECALS_READY"))
