#!/usr/bin/env python3
"""Check UV1 albedo and UV2 emission on three triplanar projections as the material and mesh transforms change."""

import sys

from run_borealis_render_test import HEIGHT, WIDTH, read_png
from test_particle_fields import run_probes

MAIN = r"""using Godot;

public partial class Main : Node3D
{
    private StandardMaterial3D _material;
    private ImageTexture _pattern;
    private MeshInstance3D[] _panels;
    private int _tick;

    private MeshInstance3D Panel(float x, Mesh mesh, Vector3 angles)
    {
        var panel = new MeshInstance3D
        {
            Position = Vector3.Right * x, RotationDegrees = angles,
            Mesh = mesh, MaterialOverride = _material
        };
        AddChild(panel);
        return panel;
    }

    public override void _Ready()
    {
        var image = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
        image.Fill(Colors.Red);
        image.FillRect(new Rect2I(32, 0, 32, 32), Colors.Lime);
        image.FillRect(new Rect2I(0, 32, 32, 32), Colors.Blue);
        image.FillRect(new Rect2I(32, 32, 32, 32), Colors.Yellow);
        _pattern = ImageTexture.CreateFromImage(image);
        _material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.Nearest, TextureRepeat = true,
            AlbedoTexture = _pattern, Uv1Triplanar = true, Uv1Scale = Vector3.One * 0.5f
        };

        // All faces point toward the camera after rotation. Local normals are Z, Y and X.
        var size = Vector2.One * 4;
        _panels = new[]
        {
            Panel(-5, new QuadMesh { Size = size }, Vector3.Zero),
            Panel(0, new PlaneMesh { Size = size }, Vector3.Right * 90),
            Panel(5, new PlaneMesh { Size = size, Orientation = PlaneMesh.OrientationEnum.X }, Vector3.Up * -90)
        };
    }

    public override void _Process(double delta)
    {
        switch (++_tick)
        {
            case 6:
                _material.Uv1Scale = new Vector3(0.25f, 0.5f, 0.25f);
                _material.Uv1Offset = new Vector3(0.5f, 0.5f, 0.25f);
                break;
            case 10:
                foreach (var panel in _panels) panel.Position += Vector3.Up;
                break;
            case 14: _material.Uv1WorldTriplanar = true; break;
            case 18:
                _material.AlbedoTexture = null;
                _material.AlbedoColor = Colors.Black;
                _material.ShadingMode = BaseMaterial3D.ShadingModeEnum.PerPixel;
                _material.EmissionEnabled = true;
                _material.EmissionOnUV2 = true;
                _material.EmissionOperator = BaseMaterial3D.EmissionOperatorEnum.Multiply;
                _material.Emission = Colors.White;
                _material.EmissionTexture = _pattern;
                _material.UV2Triplanar = true;
                _material.UV2Scale = new Vector3(0.5f, 0.25f, 0.25f);
                _material.UV2Offset = new Vector3(0, 0.25f, 0);
                break;
            case 22: _material.UV2WorldTriplanar = true; break;
            case 26:
                _material.UV2WorldTriplanar = false;
                _material.UV2Offset = new Vector3(0.5f, 0, 0.25f);
                GD.Print("IRON_TRIPLANAR_COMPLETE");
                break;
        }
    }
}
"""

# Scale, offset, vertical translation and projection space at each capture.
STAGES = (
    (4, "local", ((0.5, 0.5, 0.5), (0, 0, 0), 0, False)),
    (8, "scaled-offset", ((0.25, 0.5, 0.25), (0.5, 0.5, 0.25), 0, False)),
    (12, "local-moved", ((0.25, 0.5, 0.25), (0.5, 0.5, 0.25), 1, False)),
    (16, "world", ((0.25, 0.5, 0.25), (0.5, 0.5, 0.25), 1, True)),
    (20, "uv2-local", ((0.5, 0.25, 0.25), (0, 0.25, 0), 1, False)),
    (24, "uv2-world", ((0.5, 0.25, 0.25), (0, 0.25, 0), 1, True)),
    (28, "uv2-offset", ((0.5, 0.25, 0.25), (0.5, 0, 0.25), 1, False)),
)
COLORS = ((255, 0, 0), (0, 255, 0), (0, 0, 255), (255, 255, 0))


def projected_uv(axis, x, y, scale, offset):
    # Inverse panel rotation followed by BaseMaterial3D's signed projections.
    if axis == "Z":
        return x * scale[0] + offset[0], -(y * scale[1] + offset[1])
    if axis == "Y":
        return x * scale[0] + offset[0], -y * scale[2] + offset[2]
    return -(-x * scale[2] + offset[2]), -(y * scale[1] + offset[1])


def check_frame(path, stage, expected):
    width, height, rows = read_png(path)
    if (width, height) != (WIDTH, HEIGHT):
        return [f"{stage}: unexpected frame size {width}x{height}"]

    scale, offset, shift, world = expected
    failures = []
    for axis, center in zip("ZYX", (-5, 0, 5)):
        for dx in (-1.5, -0.5, 0.5, 1.5):
            for dy in (-1.5, -0.5, 0.5, 1.5):
                x, y = center + dx, shift + dy
                coords = ("Z", x, y) if world else (axis, dx, dy)
                u, v = projected_uv(*coords, scale, offset)
                color = COLORS[int(u % 1 >= 0.5) + 2 * int(v % 1 >= 0.5)]
                px, py = round(width / 2 + 40 * x), round(height / 2 - 40 * y)
                samples = [p for row in rows[py - 3 : py + 3] for p in row[px - 3 : px + 3]]
                mean = tuple(round(sum(p[c] for p in samples) / len(samples)) for c in range(3))
                if any(abs(a - b) > 60 for a, b in zip(mean, color)):
                    failures.append(f"{stage} {axis} at ({px}, {py}): expected {color}, got {mean}")
    if not failures:
        print(f"{stage}: all 48 projection samples passed")
    return failures


if __name__ == "__main__":
    sys.exit(run_probes(__doc__, MAIN, STAGES, check_frame, "IRON_TRIPLANAR_COMPLETE"))
