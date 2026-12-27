#!/usr/bin/env python3
"""Measure near and far depth-of-field blur from the contrast of three striped targets."""

import sys

from run_borealis_render_test import HEIGHT, WIDTH, read_png
from test_particle_fields import run_probes

MAIN = r"""using Godot;

public partial class Main : Node3D
{
    private readonly CameraAttributesPractical _lens = new()
    {
        DofBlurNearDistance = 6, DofBlurFarDistance = 10,
        DofBlurNearTransition = 1, DofBlurFarTransition = 1,
        DofBlurAmount = 0.5f
    };
    private readonly MeshInstance3D[] _targets = new MeshInstance3D[3];
    private Camera3D _camera;
    private int _tick;

    public override void _Ready()
    {
        _camera = GetNode<Camera3D>("Camera");
        _camera.Near = 0.1f;
        _camera.Far = 40;
        _camera.Attributes = _lens;
        var image = Image.CreateEmpty(160, 8, false, Image.Format.Rgba8);
        image.Fill(Colors.Black);
        for (int x = 0; x < 160; x += 20)
            image.FillRect(new Rect2I(x, 0, 10, 8), Colors.White);
        var material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.Nearest,
            AlbedoTexture = ImageTexture.CreateFromImage(image)
        };
        // The shared camera is at Z = 8. Left, middle and right are 4, 8 and 12 metres away.
        for (int i = 0; i < 3; i++)
        {
            var target = new MeshInstance3D
            {
                Position = new Vector3((i - 1) * 5, 0, (1 - i) * 4),
                Mesh = new QuadMesh { Size = new Vector2(4, 6) },
                MaterialOverride = material
            };
            _targets[i] = target;
            AddChild(target);
        }
    }

    private void Perspective()
    {
        // Keep all three footprints fixed on screen while changing depth reconstruction.
        _camera.Projection = Camera3D.ProjectionType.Perspective;
        _camera.Fov = Mathf.RadToDeg(2 * Mathf.Atan(4.5f / 8));
        foreach (var target in _targets)
        {
            var p = target.Position;
            float ratio = (_camera.Position.Z - p.Z) / 8;
            target.Position = new Vector3(p.X * ratio, 0, p.Z);
            target.Scale = Vector3.One * ratio;
        }
    }

    public override void _Process(double delta)
    {
        switch (++_tick)
        {
            case 6: _lens.DofBlurNearEnabled = true; break;
            case 10: _lens.DofBlurFarEnabled = true; break;
            case 14: _lens.DofBlurNearEnabled = false; break;
            case 18:
                _lens.DofBlurNearEnabled = true;
                _lens.DofBlurNearTransition = 8;
                _lens.DofBlurFarTransition = 8;
                break;
            case 22:
                _lens.DofBlurNearTransition = 1;
                _lens.DofBlurFarTransition = 1;
                _lens.DofBlurFarDistance = 14;
                _lens.DofBlurNearDistance = 10;
                break;
            case 26:
                _lens.DofBlurNearDistance = 2;
                _lens.DofBlurFarDistance = 6;
                break;
            case 30: _lens.DofBlurAmount = 0; break;
            case 34:
                _lens.DofBlurAmount = 0.5f;
                _lens.DofBlurFarDistance = 10;
                _lens.DofBlurNearDistance = 6;
                Perspective();
                break;
            case 38:
                _lens.DofBlurNearEnabled = false;
                _lens.DofBlurFarEnabled = false;
                GD.Print("IRON_FOCUS_COMPLETE");
                break;
        }
    }
}
"""

STAGES = (
    (4, "disabled", ("sharp", "sharp", "sharp")),
    (8, "near", ("blur", "sharp", "sharp")),
    (12, "both", ("blur", "sharp", "blur")),
    (16, "far", ("sharp", "sharp", "blur")),
    (20, "transitions", ("partial", "sharp", "partial")),
    (24, "focus-back", ("blur", "blur", "sharp")),
    (28, "focus-front", ("sharp", "blur", "blur")),
    (32, "zero-amount", ("sharp", "sharp", "sharp")),
    (36, "perspective", ("blur", "sharp", "blur")),
    (40, "off-again", ("sharp", "sharp", "sharp")),
)


def check_frame(path, stage, expected):
    width, height, rows = read_png(path)
    if (width, height) != (WIDTH, HEIGHT):
        return [f"{stage}: unexpected frame size {width}x{height}"]

    # Average the absolute difference between adjacent opposite stripes. Each
    # stripe is ten pixels wide. Sample well inside the quad so neither its
    # silhouette nor a neighboring depth band contributes to the measurement.
    limits = {"sharp": (200, 255), "partial": (85, 198), "blur": (0, 80)}
    failures = []
    contrasts = []
    for i, state in enumerate(expected):
        x, y = width // 2 + (i - 1) * 200, height // 2
        total = contrast = 0
        for row in rows[y - 12 : y + 12]:
            for col in range(x - 40, x + 40):
                total += row[col][1]
                contrast += abs(row[col][1] - row[col + 10][1])
        mean = total / (24 * 80)
        contrast /= 24 * 80
        contrasts.append(round(contrast, 1))
        low, high = limits[state]
        if not 70 <= mean <= 225 or not low <= contrast <= high:
            failures.append(
                f"{stage} at {4 + i * 4} m: expected {state} stripes, got contrast {contrast:.1f}, mean {mean:.1f}"
            )
    print(f"{stage}: stripe contrasts {contrasts}")
    return failures


if __name__ == "__main__":
    sys.exit(run_probes(__doc__, MAIN, STAGES, check_frame, "IRON_FOCUS_COMPLETE"))
