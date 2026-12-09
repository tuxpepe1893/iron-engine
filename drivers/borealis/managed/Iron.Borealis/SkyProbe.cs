using System;
using System.Collections.Generic;
using NVec3 = System.Numerics.Vector3;
using Borealis;
using Sandbox;

namespace Iron.Borealis;

/// <summary>
/// The cube map geometry of <see cref="SkyProbe"/>: the texel directions of every level, and the sparse convolutions that
/// take a level to the next blurrier one. Built once, shared by every probe.
/// </summary>
/// <remarks>
/// Level 0 is the sky itself (<see cref="SkyProbe.BaseSize"/> texels a face). Level 1 is its 2 x 2 average. Levels 2 and 3 are
/// Phong lobes (exponents 81 and 16 over the level before, which is 76 and 13 over the sky: the roughness 0.4 and 0.6 of a
/// GGX lobe), and the last level is the cosine lobe: the irradiance divided by pi, which is what a diffuse surface under
/// the sky receives (the shaders read it as the ambient light, and for the roughest reflections).
/// </remarks>
internal sealed class SkyProbeGeometry
{
	/// <summary>Convolution of a level: for every texel of it, the texels of the level before and their weights (summing to 1).</summary>
	public sealed class Lobe
	{
		public int[] Start;
		public int[] Source;
		public float[] Weight;
	}

	/// <summary>Phong exponents of the levels 2 to 4, each over the level before.</summary>
	static readonly float[] Exponents = { 81f, 16f, 1f };

	static readonly object gate = new();
	static SkyProbeGeometry cached;

	/// <summary>Texel count of a level (six faces).</summary>
	public static int Texels( int level ) => 6 * Size( level ) * Size( level );

	/// <summary>Texels a face side has at a level.</summary>
	public static int Size( int level ) => SkyProbe.BaseSize >> level;

	public static readonly int TotalTexels = Total();

	static int Total()
	{
		var n = 0;
		for ( int i = 0; i < SkyProbe.Levels; i++ ) n += Texels( i );
		return n;
	}

	/// <summary>The unit direction of every texel of every level, in the cube's own space (<see cref="Direction"/>).</summary>
	public NVec3[][] Directions;

	/// <summary>Solid angle of every texel of every level.</summary>
	public float[][] Angles;

	/// <summary>Convolutions of the levels 2 to <c>Levels - 1</c> (index 0 is level 2).</summary>
	public Lobe[] Lobes;

	public static SkyProbeGeometry Get()
	{
		lock ( gate ) return cached ??= Build();
	}

	/// <summary>The direction of the texel (<paramref name="x"/>, <paramref name="y"/>) of a face for a cube of <paramref name="size"/> texels a side, the usual cube map convention.</summary>
	public static NVec3 Direction( int face, int x, int y, int size, out float solidAngle )
	{
		var sc = 2 * (x + 0.5f) / size - 1;
		var tc = 2 * (y + 0.5f) / size - 1;
		var d = face switch
		{
			0 => new NVec3( 1, -tc, -sc ),
			1 => new NVec3( -1, -tc, sc ),
			2 => new NVec3( sc, 1, tc ),
			3 => new NVec3( sc, -1, -tc ),
			4 => new NVec3( sc, -tc, 1 ),
			_ => new NVec3( -sc, -tc, -1 ),
		};
		var len2 = 1 + sc * sc + tc * tc;
		var a = 2f / size;
		solidAngle = a * a / (len2 * MathF.Sqrt( len2 ));
		return d / MathF.Sqrt( len2 );
	}

	static SkyProbeGeometry Build()
	{
		var g = new SkyProbeGeometry { Directions = new NVec3[SkyProbe.Levels][], Angles = new float[SkyProbe.Levels][], Lobes = new Lobe[SkyProbe.Levels - 2] };
		for ( int level = 0; level < SkyProbe.Levels; level++ )
		{
			var size = Size( level );
			var dirs = new NVec3[Texels( level )];
			var angles = new float[dirs.Length];
			for ( int face = 0; face < 6; face++ )
			for ( int y = 0; y < size; y++ )
			for ( int x = 0; x < size; x++ )
			{
				var i = (face * size + y) * size + x;
				dirs[i] = Direction( face, x, y, size, out angles[i] );
			}

			g.Directions[level] = dirs;
			g.Angles[level] = angles;
		}

		for ( int level = 2; level < SkyProbe.Levels; level++ ) g.Lobes[level - 2] = BuildLobe( g.Directions[level], g.Directions[level - 1], g.Angles[level - 1], Exponents[level - 2] );
		return g;
	}

	static Lobe BuildLobe( NVec3[] to, NVec3[] from, float[] angles, float exponent )
	{
		// Weights below 0.2 percent of the lobe's peak are dropped.
		var minimum = exponent <= 1 ? 0f : MathF.Exp( MathF.Log( 0.002f ) / exponent );
		var start = new int[to.Length + 1];
		var source = new List<int>( to.Length * 64 );
		var weight = new List<float>( to.Length * 64 );
		for ( int i = 0; i < to.Length; i++ )
		{
			start[i] = source.Count;
			var sum = 0f;
			var first = weight.Count;
			for ( int j = 0; j < from.Length; j++ )
			{
				var dot = NVec3.Dot( to[i], from[j] );
				if ( dot <= minimum ) continue;
				var w = (exponent == 1 ? dot : MathF.Exp( exponent * MathF.Log( dot ) )) * angles[j];
				source.Add( j );
				weight.Add( w );
				sum += w;
			}

			for ( int k = first; k < weight.Count; k++ ) weight[k] /= sum;
		}

		start[to.Length] = source.Count;
		return new Lobe { Start = start, Source = source.ToArray(), Weight = weight.ToArray() };
	}
}

/// <summary>
/// The sky as a reflection probe: a cube map of the sky's radiance with the blurrier levels prefiltered the way the
/// roughness picks them (mip = sqrt(roughness) * levels), the last one being the irradiance, which lights diffuse surfaces
/// from every direction: Godot's sky ambient and sky reflections (three.js had them from a PMREM of the sky). One
/// <see cref="EnvMapObject"/> with bounds far wider than any scene holds it; the cube is rebuilt only when the sky, its suns or
/// the energies change, and the sky's rotation turns the probe, not the cube.
/// </summary>
/// <remarks>
/// The cube is made on the CPU in <see cref="BaseSize"/> texels a face (about 10 ms for the physical sky) and uploaded
/// as RGBA16F (the backend patch 0008 uploads the pixels of a sampled cube). Borealis' lighting reads the probe in
/// <c>lighting.slangh</c> (<c>CalculateIndirectLighting</c>): specular at the level sqrt(roughness) times the BRDF's reflection
/// factor, diffuse at the last level, blended with the flat ambient colour by the alpha of <see cref="SceneLighting.AmbientColor"/>.
/// The sun's disc is left out of the cube (it is smaller than a texel; the sun itself lights the scene as a light), its corona is in.
/// </remarks>
internal sealed class SkyProbe : IDisposable
{
	/// <summary>Texels a face side has at level 0.</summary>
	public const int BaseSize = 64;

	/// <summary>Number of levels (64, 32, 16, 8 and 4 texels a face).</summary>
	public const int Levels = 5;

	/// <summary>Half the side of the probe's box, in inches: far wider than a scene, so the box projection is a no-op.</summary>
	const float Reach = 1e7f;

	readonly SceneRenderer owner;
	EnvMapObject probe;
	GpuTexture cube;
	bool added;
	string key = "";

	/// <summary>The levels of the sky as baked (ambient energy 1) and the ambient energy the uploaded cube has.</summary>
	NVec3[][] baseLevels;
	float uploadedScale = float.NaN;

	public SkyProbe( SceneRenderer owner ) => this.owner = owner;

	/// <summary>Whether the probe lights the scene this frame.</summary>
	public bool Active { get; private set; }

	/// <summary>Cubes made since the renderer started (for tests).</summary>
	public int Bakes { get; private set; }

	/// <summary>The last cube's levels, linear RGB (for tests).</summary>
	internal NVec3[][] LastLevels { get; private set; }

	/// <summary>
	/// Makes the probe of a sky, or updates it. <paramref name="sample"/> is the sky's radiance in a direction of the sky's space
	/// (Borealis axes, the cube's own space). <paramref name="keyOf"/> names everything the cube depends on besides these arguments.
	/// </summary>
	/// <param name="reflections">False leaves the reflections black (the cube only lights diffuse surfaces).</param>
	/// <param name="ambientScale">The ambient energy, applied to the irradiance level only.</param>
	/// <param name="tint">The background energy: multiplies everything the probe gives.</param>
	/// <param name="rotation">The sky's rotation.</param>
	public bool Update( string keyOf, Func<NVec3, NVec3> sample, bool reflections, float ambientScale, float tint, Rotation rotation )
	{
		var wanted = $"{keyOf}|{reflections}";
		try
		{
			// A new sky bakes; a new ambient energy only scales the irradiance level of the baked levels and uploads them again.
			var rebake = wanted != key || baseLevels is null;
			if ( rebake || cube is null || ambientScale != uploadedScale )
			{
				if ( rebake )
				{
					baseLevels = Bake( sample, reflections, 1f );
					Bakes++;
				}

				var levels = WithAmbientEnergy( baseLevels, ambientScale );
				var texture = Upload( levels );
				uploadedScale = ambientScale;
				var old = cube;
				cube = texture;
				key = wanted;
				LastLevels = levels;
				if ( probe is not null ) probe.Cubemap = texture;
				old?.Dispose();
			}

			if ( probe is null )
			{
				probe = new EnvMapObject( cube, new BBox( new Vector3( -Reach, -Reach, -Reach ), new Vector3( Reach, Reach, Reach ) ), new Transform( Vector3.Zero, rotation ) )
				{
					Feathering = 0,
					Priority = 10000,
				};
			}

			probe.Tint = new Color( tint, tint, tint );
			probe.Visible = true;
			if ( probe.Transform.Rotation != rotation ) probe.Transform = new Transform( Vector3.Zero, rotation );
			if ( !added )
			{
				owner.World.Add( probe );
				added = true;
			}

			return Active = true;
		}
		catch ( Exception e )
		{
			owner.Warn( "sky-probe", $"the sky's reflection probe could not be made: {e.Message}" );
			Disable();
			key = "";
			baseLevels = null;
			return false;
		}
	}

	/// <summary>The probe lights nothing (the sky does not light the scene any more).</summary>
	public void Disable()
	{
		Active = false;
		if ( probe is { Visible: true } ) probe.Visible = false;
	}

	/// <summary>The levels of a cube for a sky: linear radiance, per level the texels of the six faces.</summary>
	internal static NVec3[][] Bake( Func<NVec3, NVec3> sample, bool reflections, float ambientScale )
	{
		var g = SkyProbeGeometry.Get();
		var levels = new NVec3[Levels][];
		var dirs0 = g.Directions[0];
		levels[0] = new NVec3[dirs0.Length];
		// The shaders' cube space is the world's turned half a turn about the vertical axis (found by the harness).
		for ( int i = 0; i < dirs0.Length; i++ ) levels[0][i] = sample( new NVec3( -dirs0[i].X, -dirs0[i].Y, dirs0[i].Z ) );

		// Level 1: 2 x 2 average.
		var size1 = SkyProbeGeometry.Size( 1 );
		var size0 = SkyProbeGeometry.Size( 0 );
		levels[1] = new NVec3[SkyProbeGeometry.Texels( 1 )];
		for ( int face = 0; face < 6; face++ )
		for ( int y = 0; y < size1; y++ )
		for ( int x = 0; x < size1; x++ )
		{
			var b = (face * size0 + 2 * y) * size0 + 2 * x;
			levels[1][(face * size1 + y) * size1 + x] = (levels[0][b] + levels[0][b + 1] + levels[0][b + size0] + levels[0][b + size0 + 1]) * 0.25f;
		}

		for ( int level = 2; level < Levels; level++ )
		{
			var lobe = g.Lobes[level - 2];
			var from = levels[level - 1];
			var to = new NVec3[SkyProbeGeometry.Texels( level )];
			for ( int i = 0; i < to.Length; i++ )
			{
				var sum = NVec3.Zero;
				for ( int k = lobe.Start[i]; k < lobe.Start[i + 1]; k++ ) sum += from[lobe.Source[k]] * lobe.Weight[k];
				to[i] = sum;
			}

			levels[level] = to;
		}

		// The ambient energy only applies to the irradiance; without reflections the glossy levels are black.
		for ( int i = 0; i < levels[Levels - 1].Length; i++ ) levels[Levels - 1][i] *= ambientScale;
		if ( !reflections )
		{
			for ( int level = 0; level < Levels - 1; level++ ) Array.Clear( levels[level] );
		}

		return levels;
	}

	/// <summary>The levels with the ambient energy applied to the irradiance level (the last); the other levels are shared.</summary>
	static NVec3[][] WithAmbientEnergy( NVec3[][] levels, float ambientScale )
	{
		if ( ambientScale == 1f ) return levels;
		var copy = (NVec3[][])levels.Clone();
		var last = new NVec3[levels[^1].Length];
		for ( int i = 0; i < last.Length; i++ ) last[i] = levels[^1][i] * ambientScale;
		copy[^1] = last;
		return copy;
	}

	GpuTexture Upload( NVec3[][] levels )
	{
		var bytes = new byte[SkyProbeGeometry.TotalTexels * 8];
		var at = 0;
		foreach ( var level in levels )
		{
			foreach ( var c in level )
			{
				Put( bytes, at, c.X );
				Put( bytes, at + 2, c.Y );
				Put( bytes, at + 4, c.Z );
				Put( bytes, at + 6, 1f );
				at += 8;
			}
		}

		return owner.Device.Backend.CreateTexture( new TextureDesc
		{
			Width = BaseSize, Height = BaseSize, Depth = 1, Format = TextureFormat.RGBA16161616F, Samples = 1, Mips = Levels, Cube = true, Data = bytes,
		}, "godot sky probe" );
	}

	static void Put( byte[] bytes, int at, float value )
	{
		var bits = BitConverter.HalfToUInt16Bits( (Half)Math.Clamp( value, 0f, 60000f ) );
		bytes[at] = (byte)bits;
		bytes[at + 1] = (byte)(bits >> 8);
	}

	public void Dispose()
	{
		if ( added ) owner.World.Remove( probe );
		added = false;
		probe = null;
		cube?.Dispose();
		cube = null;
		Active = false;
	}
}

/// <summary>
/// The BRDF lookup table of Borealis' specular reflections (<c>BRDFLookup</c>, <c>brdf.slangh</c>): the split sum scale and bias of
/// the GGX BRDF with Schlick's Fresnel and Smith's geometry term, indexed by (N.V, roughness), square roots of them (the shader
/// squares what it reads). Integrated on the CPU at start (32 x 32, 256 samples each).
/// </summary>
internal static class BrdfLookup
{
	public const int Size = 32;

	/// <summary>Scale and bias at a N.V and a perceptual roughness.</summary>
	public static (float Scale, float Bias) Integrate( float nDotV, float roughness, int samples = 256 )
	{
		var alpha = roughness * roughness;
		var v = new System.Numerics.Vector3( MathF.Sqrt( 1 - nDotV * nDotV ), 0, nDotV );
		float a = 0, b = 0;
		for ( int i = 0; i < samples; i++ )
		{
			// Hammersley point, GGX importance sampled half vector.
			var u1 = (i + 0.5f) / samples;
			var bits = (uint)i;
			bits = (bits << 16) | (bits >> 16);
			bits = ((bits & 0x55555555u) << 1) | ((bits & 0xAAAAAAAAu) >> 1);
			bits = ((bits & 0x33333333u) << 2) | ((bits & 0xCCCCCCCCu) >> 2);
			bits = ((bits & 0x0F0F0F0Fu) << 4) | ((bits & 0xF0F0F0F0u) >> 4);
			bits = ((bits & 0x00FF00FFu) << 8) | ((bits & 0xFF00FF00u) >> 8);
			var u2 = bits * 2.3283064365386963e-10f;
			var phi = 2 * MathF.PI * u1;
			var cosTheta = MathF.Sqrt( (1 - u2) / (1 + (alpha * alpha - 1) * u2) );
			var sinTheta = MathF.Sqrt( MathF.Max( 0, 1 - cosTheta * cosTheta ) );
			var h = new System.Numerics.Vector3( sinTheta * MathF.Cos( phi ), sinTheta * MathF.Sin( phi ), cosTheta );
			var l = 2 * System.Numerics.Vector3.Dot( v, h ) * h - v;
			var nDotL = MathF.Max( l.Z, 0 );
			var nDotH = MathF.Max( h.Z, 0 );
			var vDotH = MathF.Max( System.Numerics.Vector3.Dot( v, h ), 0 );
			if ( nDotL <= 0 ) continue;
			var k = alpha / 2;
			var g = nDotL / (nDotL * (1 - k) + k) * (nDotV / (nDotV * (1 - k) + k));
			var visible = g * vDotH / MathF.Max( nDotH * nDotV, 1e-5f );
			var fc = MathF.Pow( 1 - vDotH, 5 );
			a += (1 - fc) * visible;
			b += fc * visible;
		}

		return (a / samples, b / samples);
	}

	/// <summary>The table as an RGBA16F texture.</summary>
	public static byte[] Pixels()
	{
		var bytes = new byte[Size * Size * 8];
		for ( int y = 0; y < Size; y++ )
		for ( int x = 0; x < Size; x++ )
		{
			var (scale, bias) = Integrate( Math.Clamp( (x + 0.5f) / Size, 0.01f, 1f ), Math.Clamp( (y + 0.5f) / Size, 0.02f, 1f ) );
			var at = (y * Size + x) * 8;
			Write( bytes, at, MathF.Sqrt( Math.Clamp( scale, 0f, 1f ) ) );
			Write( bytes, at + 2, MathF.Sqrt( Math.Clamp( bias, 0f, 1f ) ) );
			Write( bytes, at + 4, 0f );
			Write( bytes, at + 6, 1f );
		}

		return bytes;
	}

	static void Write( byte[] bytes, int at, float value )
	{
		var bits = BitConverter.HalfToUInt16Bits( (Half)value );
		bytes[at] = (byte)bits;
		bytes[at + 1] = (byte)(bits >> 8);
	}
}
