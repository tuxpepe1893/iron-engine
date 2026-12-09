using System;
using Borealis;
using Sandbox;

namespace Iron.Borealis;

/// <summary>
/// Environment of a frame. Core support: the clear colour (colour and clear colour backgrounds, transparent target) and a
/// flat ambient light (ambient colour, or the background colour). Sky, fog, reflections and ambient from the sky are for
/// the environment track (<see cref="Apply"/>). Tone mapping is applied by the engine's composite pass, not here.
/// </summary>
internal sealed class EnvironmentState
{
	/// <summary>
	/// Godot ambient energy 1 on a white diffuse surface gives radiance 1; the Borealis ambient colour that gives the
	/// same (measured by the harness, see tests "ambient calibration").
	/// </summary>
	public const float AmbientScale = 1f;

	readonly SceneRenderer owner;

	public EnvironmentState( SceneRenderer owner ) => this.owner = owner;

	/// <summary>Clear colour of the view (sRGB, alpha 0 for a transparent target).</summary>
	public Color Clear { get; private set; }

	/// <summary>Whether the target keeps what it holds (not supported: it is cleared).</summary>
	public bool KeepColor { get; private set; }

	/// <summary>Applies <paramref name="frame"/>'s environment to the world lighting and the view's clear colour.</summary>
	public void Apply( FrameData frame, SceneLighting lighting )
	{
		var env = frame.Env;
		var clear = frame.Clear;
		Color ambient = Color.Black;
		KeepColor = false;
		if ( env is not null )
		{
			switch ( env.Bg )
			{
				case FrameEnums.BgClearColor:
				case FrameEnums.BgColor:
					clear = Energy( env.Color, env.BgEnergy );
					break;
				case FrameEnums.BgSky:
					// The sky itself is the environment track's; its stand-in is the colour.
					clear = Energy( env.Color, env.BgEnergy );
					break;
				case FrameEnums.BgKeep:
				case FrameEnums.BgCanvas:
					KeepColor = true;
					break;
			}

			switch ( env.AmbientSource )
			{
				case FrameEnums.AmbientColor:
					ambient = Linear( env.AmbientColor, env.AmbientEnergy * AmbientScale );
					break;
				case FrameEnums.AmbientBg:
					if ( env.Bg == FrameEnums.BgColor || env.Bg == FrameEnums.BgClearColor ) ambient = Linear( env.Color, env.BgEnergy * AmbientScale );
					break;
			}
		}

		lighting.AmbientColor = ambient;
		Clear = frame.Transparent ? new Color( clear[0], clear[1], clear[2], 0 ) : new Color( clear[0], clear[1], clear[2], clear[3] );
	}

	/// <summary>An sRGB colour times an energy (linear), as sRGB: Godot multiplies the background in linear space.</summary>
	static float[] Energy( float[] srgb, float energy )
	{
		if ( energy == 1 ) return srgb;
		return new[]
		{
			Space.LinearToSrgb( Space.SrgbToLinear( srgb[0] ) * energy ),
			Space.LinearToSrgb( Space.SrgbToLinear( srgb[1] ) * energy ),
			Space.LinearToSrgb( Space.SrgbToLinear( srgb[2] ) * energy ),
			srgb.Length > 3 ? srgb[3] : 1,
		};
	}

	static Color Linear( float[] srgb, float energy ) => new( Space.SrgbToLinear( srgb[0] ) * energy, Space.SrgbToLinear( srgb[1] ) * energy, Space.SrgbToLinear( srgb[2] ) * energy );
}
