#!/usr/bin/env python3
"""Check AreaLight3D direction, energy, range and live texture sampling on a white receiver."""

import sys

from run_borealis_render_test import HEIGHT, WIDTH, read_png
from test_particle_fields import run_probes

MAIN = r"""using Godot;

public partial class Main : Node3D
{
    private AreaLight3D _light;
    private ImageTexture _texture;
    private int _tick;

    private static Image Split(Color left, Color right)
    {
        var image = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
        image.Fill(left);
        image.FillRect(new Rect2I(32, 0, 32, 64), right);
        return image;
    }

    public override void _Ready()
    {
        GetNode<Camera3D>("Camera").Size = 4;
        GetNode<WorldEnvironment>("WorldEnvironment").Environment.GlowEnabled = false;
        AddChild(new MeshInstance3D
        {
            Mesh = new QuadMesh { Size = new Vector2(8, 4) },
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = Colors.White,
                Roughness = 1,
                MetallicSpecular = 0
            }
        });
        // The quad faces +Z. The unrotated light emits along -Z toward the quad.
        _light = new AreaLight3D
        {
            Position = new Vector3(0, 0, 1.4f),
            AreaSize = new Vector2(3, 1.5f),
            AreaRange = 5,
            AreaAttenuation = 1,
            AreaNormalizeEnergy = true,
            ShadowEnabled = false,
            LightEnergy = 0.25f,
            Visible = false
        };
        AddChild(_light);
    }

    public override void _Process(double delta)
    {
        switch (++_tick)
        {
            case 6: _light.Visible = true; break;
            case 10: _light.AreaNormalizeEnergy = false; break;
            case 14: _light.LightColor = Colors.Green; break;
            case 18:
                _light.LightColor = Colors.White;
                _texture = ImageTexture.CreateFromImage(Split(Colors.Red, Colors.Blue));
                _light.AreaTexture = _texture;
                break;
            case 22: _texture.Update(Split(Colors.Blue, Colors.Red)); break;
            case 26: _light.AreaTexture = null; break;
            case 30: _light.Rotation = new Vector3(0, Mathf.Pi, 0); break;
            case 34:
                _light.Rotation = Vector3.Zero;
                _light.AreaRange = 0.5f;
                break;
            case 38:
                _light.AreaRange = 5;
                _light.AreaAttenuation = 6;
                break;
            case 42:
                _light.AreaAttenuation = 1;
                _light.LightNegative = true;
                break;
            case 46:
                _light.LightNegative = false;
                _light.AreaSize = Vector2.One;
                GD.Print("IRON_AREA_COMPLETE");
                break;
        }
    }
}
"""

STAGES = (
    (4, "hidden", "dark"),
    (8, "normalized", "white"),
    (12, "scaled", "white"),
    (16, "green", "green"),
    (20, "texture", (0, 2)),
    (24, "texture-updated", (2, 0)),
    (28, "texture-cleared", "white"),
    (32, "back-facing", "dark"),
    (36, "out-of-range", "dark"),
    (40, "steep-falloff", "attenuated"),
    (44, "negative", "dark"),
    (48, "unit-area", "white"),
)


def checker():
    centers = {}

    def check_frame(path, stage, expected):
        width, height, rows = read_png(path)
        if (width, height) != (WIDTH, HEIGHT):
            return [f"{stage}: unexpected frame size {width}x{height}"]

        def sample(x):
            # Orthographic camera with four vertical world units in view.
            u, v = round(width / 2 + x * height / 4), height // 2
            pixels = [pixel for row in rows[v - 8 : v + 8] for pixel in row[u - 8 : u + 8]]
            return tuple(round(sum(p[c] for p in pixels) / len(pixels), 1) for c in range(3))

        left, center, right = sample(-1.1), sample(0), sample(1.1)
        centers[stage] = center[0]
        print(f"{stage}: left {left}, center {center}, right {right}")
        failures = []
        if expected == "dark":
            if max(center + left + right) > 12:
                failures.append(f"{stage}: unexpected light on the receiver")
        elif expected == "white":
            if min(center) < 35 or max(center) - min(center) > 8:
                failures.append(f"{stage}: expected neutral light")
        elif expected == "green":
            if center[1] < 60 or center[1] < max(center[0], center[2]) + 40:
                failures.append(f"{stage}: missing green tint")
        elif isinstance(expected, tuple):
            for side, rgb, channel in zip(("left", "right"), (left, right), expected):
                if rgb[channel] < 45 or rgb[channel] < max(rgb[1], rgb[2 - channel]) + 14:
                    failures.append(f"{stage}: wrong texture color on {side}")
        if "scaled" in centers:
            scaled = centers["scaled"]
            if stage == "scaled" and scaled < centers.get("normalized", scaled) + 20:
                failures.append("Disabling normalization did not increase output for a 4.5 square metre light")
            if stage == "texture-cleared" and abs(center[0] - scaled) > 8:
                failures.append("Clearing the texture did not restore untextured lighting")
            if stage in ("steep-falloff", "unit-area") and center[0] > scaled - 15:
                failures.append(f"{stage}: expected lower brightness than the large, unnormalized emitter")
        return failures

    return check_frame


if __name__ == "__main__":
    sys.exit(run_probes(__doc__, MAIN, STAGES, checker(), "IRON_AREA_COMPLETE"))
