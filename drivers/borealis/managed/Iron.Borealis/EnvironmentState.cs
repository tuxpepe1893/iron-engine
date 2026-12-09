using System;
using System.Collections.Generic;
using NVec3 = System.Numerics.Vector3;
using NVec4 = System.Numerics.Vector4;
using Borealis;
using Sandbox;

namespace Iron.Borealis;

/// <summary>
/// Environment of a frame, the semantics of <c>drivers/three/js/environment.js</c>:
/// <list type="bullet">
/// <item>Background: the clear colour (colour and clear colour modes, times the energy in linear space), a transparent clear for a
/// transparent target and for the canvas and keep modes (the composite pass draws the 3D image over what the target holds), and the
/// sky (<see cref="SkyState"/>: ProceduralSkyMaterial, PhysicalSkyMaterial, PanoramaSkyMaterial) with the sky's rotation and the
/// energy. A sky the renderer cannot draw (a custom sky shader) shows the background colour.</item>
/// <item>Ambient light: from the ambient colour times its energy, from the background colour, or, for the sky source, the sky's
/// irradiance from the directional sky probe (<see cref="SkyProbe"/>: a CPU-baked prefiltered cube whose diffuse level lights diffuse
/// surfaces and whose other levels are the reflections), times the ambient energy and mixed with the flat ambient colour by the sky
/// contribution. The flat mean radiance of the sky is the fallback when no probe can be made.</item>
/// <item>Fog: exponential (<c>1 - exp(-density * distance)</c>, as Godot) or depth (a linear ramp from begin to end) as the view's
/// <see cref="FogSettings"/>, distances scaled to inches; it does not touch the sky.</item>
/// <item>Tone mapping is the composite pass's: Borealis renders linear HDR (<c>ToneMapScalar</c> 1, no auto exposure); the mapper,
/// exposure and white are kept in <see cref="ToneMapper"/>, <see cref="Exposure"/> and <see cref="White"/> for the host.</item>
/// </list>
/// </summary>
internal sealed class EnvironmentState : IDisposable
{
	/// <summary>
	/// Godot ambient energy 1 on a white diffuse surface gives radiance 1; the Borealis ambient colour that gives the same
	/// (measured by the harness, see tests "ambient calibration").
	/// </summary>
	public const float AmbientScale = 1f;

	readonly SceneRenderer owner;
	readonly List<SkySun> suns = new();

	readonly SkyProbe probe;

	/// <summary>The sky's reflection probe: reflections and the directional sky ambient (see <see cref="SkyProbe"/>).</summary>
	internal SkyProbe Probe => probe;

	public EnvironmentState( SceneRenderer owner )
	{
		this.owner = owner;
		probe = new SkyProbe( owner );
		Skies = new SkyState( owner );
	}

	/// <summary>The skies made from the frames' sky materials.</summary>
	public SkyState Skies { get; }

	/// <summary>Clear colour of the view (sRGB, alpha 0 for a transparent target).</summary>
	public Color Clear { get; private set; }

	/// <summary>
	/// The frame's background keeps what the target holds (the canvas and keep modes). A render into a fresh image cannot keep it:
	/// the image is cleared to alpha 0 and the composite pass draws it over the target.
	/// </summary>
	public bool KeepColor { get; private set; }

	/// <summary>The frame's analytic fog for the view, or null for none.</summary>
	public FogSettings? Fog { get; private set; }

	/// <summary>Whether a sky is drawn this frame.</summary>
	public bool SkyDrawn { get; private set; }

	/// <summary>The flat ambient light given to the world, linear.</summary>
	public NVec3 Ambient { get; private set; }

	/// <summary>Tone mapping of the frame's environment (applied by the composite pass): mapper, exposure, white.</summary>
	public int ToneMapper { get; private set; }

	/// <inheritdoc cref="ToneMapper"/>
	public float Exposure { get; private set; } = 1;

	/// <inheritdoc cref="ToneMapper"/>
	public float White { get; private set; } = 1;

	/// <summary>Forgets a sky.</summary>
	public void FreeSky( int id ) => Skies.Free( id );

	/// <summary>Applies <paramref name="frame"/>'s environment to the world lighting and the view's clear colour and fog.</summary>
	public void Apply( FrameData frame, SceneLighting lighting )
	{
		var env = frame.Env;
		var clear = frame.Clear;
		var ambient = NVec3.Zero;
		KeepColor = false;
		SkyDrawn = false;
		Fog = null;
		ToneMapper = 0;
		Exposure = 1;
		White = 1;
		lighting.SkyMaterial = null;
		lighting.SkyTint = Color.White;
		lighting.SkyRotation = Rotation.Identity;
		var transparentBackground = frame.Transparent;
		var flatAlpha = 1f;

		if ( env is null ) probe.Disable();
		if ( env is not null )
		{
			ToneMapper = env.ToneMapper;
			Exposure = env.Exposure;
			White = env.White;

			var energy = env.BgEnergy;
			var bg = env.Bg;
			var reflectsSky = env.ReflectionSource == FrameEnums.ReflectionSky || (env.ReflectionSource == FrameEnums.ReflectionBg && bg == FrameEnums.BgSky);
			var wantsSky = bg == FrameEnums.BgSky || env.AmbientSource == FrameEnums.AmbientSky || env.AmbientSource == FrameEnums.AmbientBg || reflectsSky;
			var sky = wantsSky ? Skies.Get( env.Sky ) : null;
			if ( sky is not null ) CollectSuns( frame );

			switch ( bg )
			{
				case FrameEnums.BgClearColor:
				case FrameEnums.BgColor:
					clear = Energy( env.Color, energy );
					break;
				case FrameEnums.BgSky:
					if ( sky is null ) clear = Energy( env.Color, energy );
					break;
				case FrameEnums.BgKeep:
				case FrameEnums.BgCanvas:
					KeepColor = true;
					transparentBackground = true;
					break;
			}

			if ( bg == FrameEnums.BgSky && !frame.Transparent && sky is not null )
			{
				var d = sky.Description;
				Skies.SetSuns( sky, suns );
				var tint = energy * d.Exposure;
				lighting.SkyMaterial = sky.Material;
				lighting.SkyTint = new Color( tint, tint, tint );
				lighting.SkyRotation = SkyRotation( env.SkyBasis, d.Kind == SkyKind.Panorama );
				SkyDrawn = true;
			}

			// Ambient light: mix(color * energy, sky irradiance * energy, sky contribution); reflections from the sky's radiance.
			var usesSky = (env.AmbientSource == FrameEnums.AmbientSky || (env.AmbientSource == FrameEnums.AmbientBg && bg == FrameEnums.BgSky)) && sky is not null;
			var probed = false;
			if ( sky is not null && (usesSky || reflectsSky) )
			{
				// The sky's probe lights the scene: diffuse surfaces from its irradiance level (times the ambient energy; the
				// ambient colour fills what the sky contribution leaves, through the flat ambient's alpha), reflections from the other levels.
				var mix = usesSky ? Math.Clamp( env.AmbientSkyContribution, 0f, 1f ) : 0f;
				var rotation = SkyRotation( env.SkyBasis, sky.Description.Kind == SkyKind.Panorama ).Inverse;
				probed = UpdateProbe( sky, reflectsSky, usesSky ? env.AmbientEnergy : 1f, energy, rotation );
				if ( probed && usesSky )
				{
					flatAlpha = 1 - mix;
					ambient = LinearColor( env.AmbientColor ) * env.AmbientEnergy;
				}
				else if ( probed ) ambient = FlatAmbient( env, bg, energy );
			}

			if ( !probed )
			{
				if ( usesSky )
				{
					var mix = Math.Clamp( env.AmbientSkyContribution, 0f, 1f );
					ambient = SkyRadiance( sky ) * (energy * mix * env.AmbientEnergy);
					if ( mix < 1 ) ambient += LinearColor( env.AmbientColor ) * (env.AmbientEnergy * (1 - mix));
				}
				else ambient = FlatAmbient( env, bg, energy );
			}

			if ( env.FogEnabled ) Fog = MakeFog( env );
		}

		Ambient = ambient * AmbientScale;
		// With the probe the shader's diffuse ambient is (1 - alpha) * probe + alpha * (1 + alpha * (rgb - 1)): solve for the rgb
		// that makes the flat part the colour wanted (the shader starts the flat ambient from white, not black).
		var flat = flatAlpha < 1 && flatAlpha > 1e-3f ? NVec3.One + (Ambient - NVec3.One) / flatAlpha : Ambient;
		lighting.AmbientColor = new Color( flat.X, flat.Y, flat.Z, flatAlpha );
		Clear = transparentBackground ? new Color( clear[0], clear[1], clear[2], 0 ) : new Color( clear[0], clear[1], clear[2], clear[3] );
	}


	/// <summary>The flat ambient of a frame whose ambient does not come from the sky: colour, background colour, or none.</summary>
	static NVec3 FlatAmbient( EnvironmentData env, int bg, float energy )
	{
		if ( env.AmbientSource == FrameEnums.AmbientColor ) return LinearColor( env.AmbientColor ) * env.AmbientEnergy;
		if ( env.AmbientSource == FrameEnums.AmbientBg && (bg == FrameEnums.BgColor || bg == FrameEnums.BgClearColor) ) return LinearColor( env.Color ) * energy;
		return NVec3.Zero;
	}

	/// <summary>Bakes (when something changed) and places the sky's probe.</summary>
	bool UpdateProbe( SkyState.Entry sky, bool reflections, float ambientScale, float tint, Rotation rotation )
	{
		var d = sky.Description;
		Func<NVec3, NVec3> sample;
		string key;
		if ( d.Kind == SkyKind.Panorama )
		{
			var texture = owner.Textures.Get( d.PanoramaTexture );
			if ( texture is null || !texture.EnsureThumb() ) return false;
			var decode = d.PanoramaSrgb && texture.Format != "rgba16f";
			var exposure = d.Exposure;
			sample = dir => TextureTable_Sample( texture, dir, decode ) * exposure;
			key = $"pano {sky.Id}:{sky.Data.Version}:{texture.Id}:{texture.Version}";
		}
		else
		{
			// Without the discs (smaller than a texel): their corona stays.
			var probeSuns = new List<SkySun>( suns.Count );
			foreach ( var s in suns ) probeSuns.Add( s with { Size = 0.002f } );
			sample = dir => SkyModel.Evaluate( d, probeSuns, new NVec3( -dir.Y, dir.Z, -dir.X ) );
			var k = new System.Text.StringBuilder( $"sky {sky.Id}:{sky.Data.Version}:{sky.Description.CoverTexture}" );
			foreach ( var s in suns ) k.Append( $"|{MathF.Round( s.Direction.X * 3000 )},{MathF.Round( s.Direction.Y * 3000 )},{MathF.Round( s.Direction.Z * 3000 )},{s.Color.X:G4},{s.Color.Y:G4},{s.Color.Z:G4},{s.Energy:G4}" );
			key = k.ToString();
		}

		return probe.Update( key, sample, reflections, ambientScale, tint, rotation );
	}

	static NVec3 TextureTable_Sample( TextureTable.Entry t, NVec3 dir, bool decode ) => PanoramaAverage.Sample( t.Thumb, t.ThumbWidth, t.ThumbHeight, dir, decode );

	/// <summary>The directional lights that appear in the sky (the sky mode is not "light only"), in the order of the frame.</summary>
	void CollectSuns( FrameData frame )
	{
		suns.Clear();
		foreach ( var light in frame.Lights )
		{
			if ( light.Type != FrameEnums.LightDirectional || light.Energy < 0 || light.SkyMode == FrameEnums.SkyLightOnly ) continue;
			// A light shines along its -Z; the sun is where it comes from.
			var toSun = new NVec3( light.Xform[8], light.Xform[9], light.Xform[10] );
			if ( toSun.LengthSquared() < 1e-12f ) continue;
			suns.Add( new SkySun( NVec3.Normalize( toSun ), LinearColor( light.Color ), light.Energy, light.Size * MathF.PI / 180f ) );
		}
	}

	/// <summary>The suns of the last frame that had a sky (for tests and the CPU model).</summary>
	internal IReadOnlyList<SkySun> Suns => suns;

	/// <summary>Mean radiance of a sky over the sphere, before the background energy.</summary>
	NVec3 SkyRadiance( SkyState.Entry sky )
	{
		var d = sky.Description;
		if ( d.Kind != SkyKind.Panorama ) return SkyModel.Average( d, suns );
		var texture = owner.Textures.Get( d.PanoramaTexture );
		if ( texture is null ) return NVec3.Zero;
		return (d.PanoramaSrgb && texture.Format != "rgba16f" ? texture.AverageDecoded : texture.AverageRaw) * d.Exposure;
	}

	/// <summary>
	/// Godot's sky rotation (the 3x3 basis of the environment, column-major, that takes a world direction to the sky's) as the
	/// rotation Borealis' sky takes: <c>P B^-1 P^-1</c> in its axes. The panorama of Godot has its seam straight ahead (the centre
	/// of the image behind the default camera), while <c>iron_sky_panorama.shader</c> puts the centre ahead: half a turn.
	/// </summary>
	internal static Rotation SkyRotation( float[] basis, bool panorama )
	{
		var b = basis is { Length: >= 9 } ? basis : new float[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 };
		// The transpose (the inverse of a rotation) as the basis of a 4x4: column j is row j of b.
		var m = new float[]
		{
			b[0], b[3], b[6], 0,
			b[1], b[4], b[7], 0,
			b[2], b[5], b[8], 0,
			0, 0, 0, 1,
		};
		var rotation = Space.Transform( m ).Rotation;
		return panorama ? rotation * Rotation.FromYaw( 180 ) : rotation;
	}

	static FogSettings MakeFog( EnvironmentData env )
	{
		var fog = new FogSettings
		{
			Enabled = true,
			DistanceEnabled = true,
			Weight = 1,
			DistanceMetric = FogDistanceMetric.Radial,
			Color = new Color( Space.SrgbToLinear( env.FogColor[0] ) * env.FogEnergy, Space.SrgbToLinear( env.FogColor[1] ) * env.FogEnergy, Space.SrgbToLinear( env.FogColor[2] ) * env.FogEnergy ),
			ColorScale = 1,
			MaximumOpacity = 1,
			SkyAffect = 0,
			SunLightingEnabled = false,
			SkyContribution = 0,
			DirectionalColorEnabled = false,
			HeightEnabled = false,
			FalloffExponent = 1,
		};
		if ( env.FogMode == FrameEnums.FogDepth )
		{
			fog.Mode = FogMode.Distance;
			// Depth fog ramps along the view axis, as the three.js reference (and Godot's linear fog) does.
			fog.DistanceMetric = FogDistanceMetric.ViewDepth;
			fog.StartDistance = Space.Length( env.FogBegin );
			fog.EndDistance = Space.Length( MathF.Max( env.FogEnd, env.FogBegin + 0.001f ) );
		}
		else
		{
			fog.Mode = FogMode.Exponential;
			fog.StartDistance = 0;
			// opacity = 1 - exp(-distance / attenuation distance): the attenuation distance is 1 / density.
			fog.AttenuationDistance = Space.Length( 1f / MathF.Max( env.FogDensity, 1e-6f ) );
		}

		return fog;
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

	static NVec3 LinearColor( float[] srgb ) => new( Space.SrgbToLinear( srgb[0] ), Space.SrgbToLinear( srgb[1] ), Space.SrgbToLinear( srgb[2] ) );

	public void Dispose()
	{
		probe.Dispose();
		Skies.Dispose();
	}
}
