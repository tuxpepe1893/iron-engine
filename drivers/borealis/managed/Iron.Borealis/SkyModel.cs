using System;
using System.Collections.Generic;
using NVec3 = System.Numerics.Vector3;
using NVec4 = System.Numerics.Vector4;

namespace Iron.Borealis;

/// <summary>The kinds of sky material the renderer recognises (the shaders of scene/resources/3d/sky_material.cpp).</summary>
public enum SkyKind
{
	/// <summary>Not a sky the renderer can draw: it draws as the background colour.</summary>
	None,

	/// <summary>ProceduralSkyMaterial.</summary>
	Procedural,

	/// <summary>PhysicalSkyMaterial.</summary>
	Physical,

	/// <summary>PanoramaSkyMaterial: an equirectangular texture.</summary>
	Panorama,
}

/// <summary>A directional light seen by the sky (<c>LIGHTn_*</c> of a sky shader): a sun disc.</summary>
public readonly record struct SkySun( NVec3 Direction, NVec3 Color, float Energy, float Size );

/// <summary>
/// A sky material's parameters (<see cref="MaterialData.Params"/> of a <see cref="SkyData"/>), with the defaults of
/// ProceduralSkyMaterial, PhysicalSkyMaterial and PanoramaSkyMaterial. Colours are linear.
/// </summary>
public sealed class SkyDescription
{
	public SkyKind Kind;
	public float Exposure = 1;

	// ProceduralSkyMaterial
	public NVec3 Top = Linear( 0.385f, 0.454f, 0.55f ), Horizon = Linear( 0.646f, 0.656f, 0.67f );
	public NVec3 GroundBottom = Linear( 0.2f, 0.169f, 0.133f ), GroundHorizon = Linear( 0.646f, 0.656f, 0.67f );
	public float InvSkyCurve = 4, InvGroundCurve = 30, SunAngleMax = 0.877f, InvSunCurve = 22.78f;
	public int CoverTexture;
	public bool CoverSrgb = true;
	public NVec4 CoverModulate = NVec4.One;

	// PhysicalSkyMaterial
	public float Rayleigh = 2, Mie = 0.005f, MieEccentricity = 0.8f, Turbidity = 10, SunDiskScale = 1;
	public NVec3 RayleighColor = Linear( 0.3f, 0.405f, 0.6f ), MieColor = Linear( 0.69f, 0.729f, 0.812f ), GroundColor = Linear( 0.1f, 0.07f, 0.034f );

	// PanoramaSkyMaterial
	public int PanoramaTexture;
	public bool PanoramaSrgb = true;

	static NVec3 Linear( float r, float g, float b ) => new( Space.SrgbToLinear( r ), Space.SrgbToLinear( g ), Space.SrgbToLinear( b ) );

	/// <summary>Reads a sky material: the kind is recognised by its parameters or its code, as the three.js renderer did.</summary>
	public static SkyDescription From( MaterialData m )
	{
		var d = new SkyDescription();
		if ( m is null ) return d;
		var p = m.Params;
		var code = m.Code ?? "";
		if ( p.ContainsKey( "sky_top_color" ) || code.Contains( "sky_top_color", StringComparison.Ordinal ) ) d.Kind = SkyKind.Procedural;
		else if ( p.ContainsKey( "rayleigh" ) || code.Contains( "rayleigh", StringComparison.Ordinal ) ) d.Kind = SkyKind.Physical;
		else if ( m.Textures.ContainsKey( "source_panorama" ) || code.Contains( "source_panorama", StringComparison.Ordinal ) ) d.Kind = SkyKind.Panorama;

		d.Exposure = Float( p, "exposure", 1 );
		d.Top = Color( p, "sky_top_color", d.Top );
		d.Horizon = Color( p, "sky_horizon_color", d.Horizon );
		d.GroundBottom = Color( p, "ground_bottom_color", d.GroundBottom );
		d.GroundHorizon = Color( p, "ground_horizon_color", d.GroundHorizon );
		d.InvSkyCurve = Float( p, "inv_sky_curve", d.InvSkyCurve );
		d.InvGroundCurve = Float( p, "inv_ground_curve", d.InvGroundCurve );
		d.SunAngleMax = Float( p, "sun_angle_max", d.SunAngleMax );
		d.InvSunCurve = Float( p, "inv_sun_curve", d.InvSunCurve );
		if ( m.Textures.TryGetValue( "sky_cover", out var cover ) && cover.Id > 0 )
		{
			d.CoverTexture = cover.Id;
			d.CoverSrgb = cover.Srgb;
		}

		if ( p.TryGetValue( "sky_cover_modulate", out var mod ) && mod is float[] { Length: >= 3 } c )
		{
			d.CoverModulate = new NVec4( Space.SrgbToLinear( c[0] ), Space.SrgbToLinear( c[1] ), Space.SrgbToLinear( c[2] ), c.Length > 3 ? c[3] : 1 );
		}

		d.Rayleigh = Float( p, "rayleigh", d.Rayleigh );
		d.Mie = Float( p, "mie", d.Mie );
		d.MieEccentricity = Float( p, "mie_eccentricity", d.MieEccentricity );
		d.Turbidity = Float( p, "turbidity", d.Turbidity );
		d.SunDiskScale = Float( p, "sun_disk_scale", d.SunDiskScale );
		d.RayleighColor = Color( p, "rayleigh_color", d.RayleighColor );
		d.MieColor = Color( p, "mie_color", d.MieColor );
		d.GroundColor = Color( p, "ground_color", d.GroundColor );

		if ( m.Textures.TryGetValue( "source_panorama", out var pano ) && pano.Id > 0 )
		{
			d.PanoramaTexture = pano.Id;
			// PanoramaSkyMaterial's source_panorama is `source_color, hint_default_black`: the engine reports every hint of the
			// uniform (and the flag), so an 8-bit panorama is sRGB when it says so. HDR (rgba16f) ones never are, see SkyState.Bind.
			d.PanoramaSrgb = m.TextureIsSrgb( "source_panorama" );
		}

		return d;
	}

	static float Float( Dictionary<string, object> p, string name, float fallback ) => p.TryGetValue( name, out var v ) ? v switch
	{
		float f => f,
		int i => i,
		double d => (float)d,
		_ => fallback,
	} : fallback;

	static NVec3 Color( Dictionary<string, object> p, string name, NVec3 fallback )
		=> p.TryGetValue( name, out var v ) && v is float[] { Length: >= 3 } c ? new NVec3( Space.SrgbToLinear( c[0] ), Space.SrgbToLinear( c[1] ), Space.SrgbToLinear( c[2] ) ) : fallback;
}

/// <summary>
/// The sky shaders on the CPU (the same formulas as <c>drivers/borealis/shaders/iron_sky_godot.shader</c>): the ambient light
/// from a sky is its average radiance, and the harness compares the GPU's pixels with these values. Directions are Godot's
/// sky space (Y up, -Z forward).
/// </summary>
public static class SkyModel
{
	/// <summary>Up to this many suns are drawn (<c>LIGHT0</c> to <c>LIGHT3</c> of a sky shader).</summary>
	public const int MaxSuns = 4;

	/// <summary>Radiance of a procedural or physical sky in <paramref name="eye"/>, before the scene energy (exposure included).</summary>
	public static NVec3 Evaluate( SkyDescription sky, IReadOnlyList<SkySun> suns, NVec3 eye )
	{
		var color = sky.Kind switch
		{
			SkyKind.Procedural => Procedural( sky, suns, eye ),
			SkyKind.Physical => Physical( sky, suns, eye ),
			_ => NVec3.Zero,
		};
		return color * sky.Exposure;
	}

	static NVec3 Procedural( SkyDescription s, IReadOnlyList<SkySun> suns, NVec3 eye )
	{
		var vAngle = Math.Clamp( eye.Y, -1f, 1f );
		var sky = NVec3.Lerp( s.Top, s.Horizon, Math.Clamp( MathF.Pow( MathF.Max( 1 - vAngle, 0 ), s.InvSkyCurve ), 0, 1 ) );
		for ( int i = 0; i < Math.Min( MaxSuns, suns.Count ); i++ )
		{
			var sun = suns[i];
			var sunAngle = NVec3.Dot( NVec3.Normalize( sun.Direction ), eye );
			var sunSize = MathF.Cos( sun.Size );
			var radiance = sun.Color * sun.Energy;
			if ( sunAngle > sunSize ) sky = radiance;
			else if ( sunAngle > s.SunAngleMax )
			{
				var c2 = (sunSize - sunAngle) / (sunSize - s.SunAngleMax);
				sky = NVec3.Lerp( sky, radiance, Math.Clamp( MathF.Pow( MathF.Max( 1 - c2, 0 ), s.InvSunCurve ), 0, 1 ) );
			}
		}

		var ground = NVec3.Lerp( s.GroundBottom, s.GroundHorizon, Math.Clamp( MathF.Pow( MathF.Max( 1 + vAngle, 0 ), s.InvGroundCurve ), 0, 1 ) );
		return eye.Y >= 0 ? sky : ground;
	}

	static NVec3 Physical( SkyDescription s, IReadOnlyList<SkySun> suns, NVec3 eye )
	{
		if ( suns.Count == 0 ) return NVec3.Zero;
		var sun = suns[0];
		var up = NVec3.UnitY;
		var sunDir = NVec3.Normalize( sun.Direction );
		var zenithAngle = Math.Clamp( NVec3.Dot( up, sunDir ), -1f, 1f );
		var sunEnergy = MathF.Max( 0, 0.757f * zenithAngle ) * sun.Energy;
		var sunFade = 1 - Math.Clamp( 1 - MathF.Exp( sunDir.Y ), 0f, 1f );
		var rayleighCoefficient = s.Rayleigh - (1 * (1 - sunFade));
		var rayleighBeta = rayleighCoefficient * s.RayleighColor * 0.0001f;
		var mieBeta = s.Turbidity * s.Mie * s.MieColor * 0.000434f;
		var zenith = MathF.Max( 0, NVec3.Dot( up, eye ) );
		var opticalMass = 1 / (zenith + 0.15f * MathF.Pow( 3.885f + 54.5f * zenith, -1.253f ));
		var extinction = Exp( -(rayleighBeta * 8.4e3f * opticalMass + mieBeta * 1.25e3f * opticalMass) );
		var cosTheta = NVec3.Dot( eye, sunDir );
		var rayleighPhase = (3 / (16 * MathF.PI)) * (1 + MathF.Pow( cosTheta * 0.5f + 0.5f, 2 ));
		var betaR = rayleighBeta * rayleighPhase;
		var betaM = mieBeta * HenyeyGreenstein( cosTheta, s.MieEccentricity );
		var scatter = sunEnergy * ((betaR + betaM) / (rayleighBeta + mieBeta));
		var lin = Pow( scatter * (NVec3.One - extinction), 1.5f );
		lin *= NVec3.Lerp( NVec3.One, Pow( scatter * extinction, 0.5f ), Math.Clamp( MathF.Pow( MathF.Max( 1 - zenithAngle, 0 ), 5 ), 0f, 1f ) );
		lin *= NVec3.Lerp( s.GroundColor, NVec3.One, SmoothStep( -0.1f, 0.1f, NVec3.Dot( up, eye ) ) );
		var c1 = MathF.Cos( sun.Size * s.SunDiskScale );
		var c2 = MathF.Cos( sun.Size * s.SunDiskScale * 0.5f );
		var sunDisk = SmoothStep( c1, c2, cosTheta );
		var l0 = (sunEnergy * extinction) * sunDisk * sun.Color;
		return Pow( lin + l0, 1 / (1.2f + 1.2f * sunFade) );
	}

	static float HenyeyGreenstein( float cosTheta, float g )
	{
		const float k = 0.0795774715459f;
		return k * (1 - g * g) / MathF.Pow( MathF.Max( 1 + g * g - 2 * g * cosTheta, 1e-6f ), 1.5f );
	}

	static float SmoothStep( float a, float b, float x )
	{
		var t = Math.Clamp( (x - a) / (b - a), 0f, 1f );
		return t * t * (3 - 2 * t);
	}

	static NVec3 Exp( NVec3 v ) => new( MathF.Exp( v.X ), MathF.Exp( v.Y ), MathF.Exp( v.Z ) );

	static NVec3 Pow( NVec3 v, float e ) => new( MathF.Pow( MathF.Max( v.X, 0 ), e ), MathF.Pow( MathF.Max( v.Y, 0 ), e ), MathF.Pow( MathF.Max( v.Z, 0 ), e ) );

	/// <summary>
	/// The mean radiance of the sky, weighted towards the upper hemisphere, which is what the flat ambient light of a sky is: <paramref name="samples"/>
	/// directions of a Fibonacci spiral.
	/// </summary>
	/// <summary>The share of the sphere average in <see cref="Average"/>; the rest is the cosine weighted upper hemisphere.</summary>
	const float UniformWeight = 0.25f;

	public static NVec3 Average( SkyDescription sky, IReadOnlyList<SkySun> suns, int samples = 2048 )
	{
		var sum = NVec3.Zero;
		var total = 0f;
		var golden = MathF.PI * (3 - MathF.Sqrt( 5 ));
		for ( int i = 0; i < samples; i++ )
		{
			var y = 1 - 2 * (i + 0.5f) / samples;
			var r = MathF.Sqrt( MathF.Max( 0, 1 - y * y ) );
			var phi = golden * i;
			// Up-facing surfaces (floors, the tops of things) see the upper hemisphere, cosine weighted, in Godot's directional
			// sky ambient; a flat ambient cannot tell the directions apart, so the sky above counts more than the sky below.
			var w = UniformWeight + MathF.Max( 0, y );
			sum += Evaluate( sky, suns, new NVec3( MathF.Cos( phi ) * r, y, MathF.Sin( phi ) * r ) ) * w;
			total += w;
		}

		return sum / total;
	}
}
