#!/usr/bin/env python3
"""Check HDR glow extraction, halo width and runtime Environment changes using captured pixels."""

import sys

from run_borealis_render_test import HEIGHT, WIDTH, read_png
from test_particle_fields import run_probes

MAIN = r"""using Godot;

public partial class Main : Node3D
{
    private Environment _env;
    private int _tick;

    private void Emitter(float x, float energy)
    {
        AddChild(new MeshInstance3D
        {
            Position = Vector3.Right * x,
            Mesh = new QuadMesh { Size = new Vector2(1.2f, 1.2f) },
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = Colors.Black,
                EmissionEnabled = true,
                Emission = Colors.White,
                EmissionEnergyMultiplier = energy
            }
        });
    }

    private void Level(int index)
    {
        for (int i = 0; i < 7; ++i)
            _env.SetGlowLevel(i, i == index ? 1 : 0);
    }

    public override void _Ready()
    {
        _env = GetNode<WorldEnvironment>("WorldEnvironment").Environment;
        _env.GlowEnabled = false;
        _env.GlowNormalized = false;
        _env.GlowIntensity = 1;
        _env.GlowStrength = 1;
        _env.GlowBloom = 0;
        _env.GlowHdrThreshold = 1.5f;
        _env.GlowHdrScale = 0.5f;
        _env.GlowHdrLuminanceCap = 12;
        _env.GlowBlendMode = Environment.GlowBlendModeEnum.Additive;
        Level(3);
        Emitter(0, 5);
        Emitter(-4, 0.25f);
    }

    public override void _Process(double delta)
    {
        switch (++_tick)
        {
            case 6: _env.GlowEnabled = true; break;
            case 10: _env.GlowStrength = 0.05f; break;
            case 14:
                _env.GlowStrength = 1;
                Level(0);
                break;
            case 18:
                Level(3);
                _env.GlowHdrThreshold = 16;
                break;
            case 22: _env.GlowBloom = 1; break;
            case 26:
                _env.GlowBloom = 0;
                _env.GlowHdrThreshold = 1.5f;
                _env.GlowBlendMode = Environment.GlowBlendModeEnum.Replace;
                break;
            case 30: _env.GlowBlendMode = Environment.GlowBlendModeEnum.Additive; break;
            case 34:
                var image = Image.CreateEmpty(32, 8, false, Image.Format.Rgba8);
                image.Fill(Colors.White);
                image.FillRect(new Rect2I(16, 0, 16, 8), Colors.Black);
                _env.GlowMap = ImageTexture.CreateFromImage(image);
                _env.GlowMapStrength = 1;
                break;
            case 38: _env.GlowMapStrength = 0; break;
            case 42:
                _env.GlowMap = null;
                RenderingServer.EnvironmentGlowSetUseBicubicUpscale(true);
                break;
            case 46:
                RenderingServer.EnvironmentGlowSetUseBicubicUpscale(false);
                _env.GlowBlendMode = Environment.GlowBlendModeEnum.Mix;
                _env.GlowMix = 0;
                break;
            case 50: _env.GlowMix = 1; break;
            case 54: _env.GlowBlendMode = Environment.GlowBlendModeEnum.Screen; break;
            case 58:
                _env.GlowNormalized = true;
                Level(-1);
                break;
            case 62:
                _env.GlowEnabled = false;
                GD.Print("IRON_GLOW_COMPLETE");
                break;
        }
    }
}
"""

# Capture two frames after each update, allowing for queued rendering work.
STAGES = (
    (4, "off", "clean"),
    (8, "additive", "halo"),
    (12, "weak", "reduced"),
    (16, "fine-level", "reduced"),
    (20, "high-threshold", "clean"),
    (24, "bloom", "floor"),
    (28, "replace", "isolated"),
    (32, "restored", "halo"),
    (36, "half-mask", "masked"),
    (40, "mask-strength-zero", "halo"),
    (44, "bicubic", "halo"),
    (48, "mix-zero", "clean"),
    (52, "mix-one", "isolated"),
    (56, "screen", "halo"),
    (60, "normalized-zero", "clean"),
    (64, "disabled", "clean"),
)


def check_frame(path, stage, expected):
    width, height, rows = read_png(path)
    if (width, height) != (WIDTH, HEIGHT):
        return [f"{stage}: unexpected frame size {width}x{height}"]

    # The shared orthographic camera gives 40 px per unit. Both squares have
    # 24 px half-width. Average patches outside their silhouettes and away
    # from the other source so antialiasing cannot masquerade as a halo.
    def sample(offset):
        x, y = width // 2 + offset, height // 2
        values = [sum(pixel) / 3 for row in rows[y - 6 : y + 6] for pixel in row[x - 3 : x + 3]]
        return sum(values) / len(values)

    bright, halo, dim, spill, black = (sample(x) for x in (0, 34, -160, -194, 240))
    report = f"{stage}: source={bright:.1f} halo={halo:.1f} dim={dim:.1f} dim-halo={spill:.1f} background={black:.1f}"
    print(report)
    failures = []
    if bright < 100 or black > 12:
        failures.append(f"{report}, missing HDR source or nonblack background")
    if expected == "isolated":
        if dim > 12 or halo < 18:
            failures.append(f"{report}, replace must retain the glow and remove the subthreshold emitter")
    elif dim < 35:
        failures.append(f"{report}, additive or disabled output lost the dim emitter")
    if expected == "masked" and (halo > 12 or sample(-34) < 18):
        failures.append(f"{report}, expected glow only on the left")
    if expected == "clean" and halo > 12:
        failures.append(f"{report}, unexpected glow")
    if expected == "halo" and halo < 18:
        failures.append(f"{report}, missing broad glow")
    if expected == "floor":
        if halo < 18 or spill < 8:
            failures.append(f"{report}, bloom should include light below the HDR threshold")
    elif spill > 12:
        failures.append(f"{report}, subthreshold source leaked into the glow")
    if stage == "additive":
        check_frame.reference = halo
    if expected == "reduced" and hasattr(check_frame, "reference") and halo > check_frame.reference * 0.75:
        failures.append(f"{report}, expected less halo than additive ({check_frame.reference:.1f})")
    return failures


if __name__ == "__main__":
    sys.exit(run_probes(__doc__, MAIN, STAGES, check_frame, "IRON_GLOW_COMPLETE"))
