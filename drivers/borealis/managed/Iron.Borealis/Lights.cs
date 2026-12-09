using System;
using System.Collections.Generic;
using Borealis;
using Borealis.Features;
using Borealis.Shadows;
using Sandbox;

namespace Iron.Borealis;

/// <summary>A directional light for the sky (the environment track's atmosphere sun): direction, colour and size.</summary>
internal readonly struct LightSun
{
	/// <summary>Direction the light travels, Borealis space (unit).</summary>
	public readonly Vector3 Direction;

	/// <summary>Linear colour times energy.</summary>
	public readonly Color Color;

	/// <summary>Godot's energy and angular size (degrees).</summary>
	public readonly float Energy, Size;

	public LightSun( Vector3 direction, Color color, float energy, float size )
	{
		Direction = direction;
		Color = color;
		Energy = energy;
		Size = size;
	}
}

/// <summary>
/// Lights of a frame (drivers/three/js/lights.js ported to Borealis): the directional lights (the first that casts
/// shadows is <see cref="SceneLighting"/>'s sun with its cascades, the others are <c>ExtraSuns</c> with one orthographic
/// map each), omni and spot lights as <see cref="LightObject"/>s, the shadow settings, and the shadow caster lists.
/// </summary>
/// <remarks>
/// Units. Godot energy 1 on a white diffuse surface facing the light gives radiance 1; the Borealis colour that gives
/// the same is colour times energy for suns (<see cref="SunScale"/>) and for positional lights at one metre from the
/// light (<see cref="LocalScale"/>, measured by the harness, "positional lights"). The shaders of the vendored tree are
/// patched (<c>thirdparty/borealis/patches/0007</c>) to Godot's model: the diffuse term is Lambert, the distance falloff is
/// <c>(1 - (d / range)^4)^2 / d^attenuation</c> (d in metres, any attenuation exponent) and the spot cone is
/// <c>1 - rim^e</c>, rim = (1 - cos) / (1 - cos outer), e the spot attenuation. The packed light carries them in the fields
/// Borealis uses for its own falloff (see <see cref="Setup"/>).
/// </remarks>
internal sealed class LightState
{
	/// <summary>
	/// A Godot energy 1 directional light on a white diffuse surface facing it gives radiance 1; the Borealis sun colour
	/// that gives the same: 1, measured by the harness (FrameSuite, "sun and ambient calibration": a white floor under a sun at 45 degrees reads sin 45).
	/// </summary>
	public const float SunScale = 1f;

	/// <summary>
	/// The Borealis colour of a positional light of Godot energy 1: radiance 1 on a white diffuse surface facing it one metre
	/// away (harness, "positional lights": within 1 percent of Godot's formula from 0 to 3 m, every attenuation exponent).
	/// </summary>
	public const float LocalScale = 1f;

	/// <summary>Borealis shadow bias per unit of Godot shadow bias above its default (<see cref="DefaultGodotBias"/>).</summary>
	const float BiasScale = 0.0005f;

	/// <summary>Godot's default <c>shadowBias</c>, which has no Borealis bias added.</summary>
	const float DefaultGodotBias = 0.1f;

	/// <summary>Most directional lights besides the sun that Borealis lights with (<see cref="SceneLighting.MaxExtraSuns"/>).</summary>
	const int MaxSuns = SceneLighting.MaxExtraSuns + 1;

	/// <summary>Borealis' own default for the extra suns' shadow reach, inches.</summary>
	const float DefaultExtraSunDistance = 3000;

	/// <summary>A positional light of the frame: its Borealis light, and a second unshadowed one for a shadow opacity below one.</summary>
	sealed class Local
	{
		public LightObject Main;
		public LightObject Plain;
		public int Type;
	}

	readonly SceneRenderer owner;

	/// <summary>Instance ids per light id (<c>shadowCasters</c>, kept until the light is freed).</summary>
	readonly Dictionary<int, HashSet<int>> casterLists = new();
	readonly HashSet<int> casterUnion = new();
	readonly Dictionary<int, Local> locals = new();
	readonly List<int> gone = new();
	readonly List<LightData> directional = new();
	bool unionDirty;

	public LightState( SceneRenderer owner ) => this.owner = owner;

	/// <summary>Union of the caster lists.</summary>
	public HashSet<int> Casters => casterUnion;

	/// <summary>
	/// The light whose point of view billboard shadows take (the first shadow casting directional light, else the first shadow casting
	/// light): Godot draws a shadow map with the light as the camera, so a billboard's vertex shader turns it to the light.
	/// </summary>
	public LightData ShadowLight { get; private set; }

	/// <summary>A shadow casting light has no caster list: every visible instance casts.</summary>
	public bool CastAll { get; private set; }

	/// <summary>Number of lights that cast shadows this frame (maps drawn, with a shadow opacity below one counted once).</summary>
	public int ShadowLights { get; private set; }

	/// <summary>
	/// The directional lights that light the sky this frame (not the "light only" ones), for the environment track's
	/// procedural sky. Energy above zero only.
	/// </summary>
	public List<LightSun> Suns { get; } = new();

	/// <summary>Whether the viewport debug draw mode shows surfaces unshaded: no light, albedo only.</summary>
	public bool Unshaded { get; private set; }

	/// <summary>Positional lights in the world.</summary>
	public int LocalCount => locals.Count;

	/// <summary>Stores the caster lists of a frame.</summary>
	public void SetCasters( Dictionary<int, int[]> lists )
	{
		foreach ( var (light, ids) in lists )
		{
			casterLists[light] = new HashSet<int>( ids );
			unionDirty = true;
		}
	}

	/// <summary>Forgets a light.</summary>
	public void Free( int id )
	{
		if ( casterLists.Remove( id ) ) unionDirty = true;
		Drop( id );
	}

	/// <summary>Releases the lights.</summary>
	public void Dispose()
	{
		gone.Clear();
		gone.AddRange( locals.Keys );
		foreach ( var id in gone ) Drop( id );
	}

	/// <summary>Sets the world's lighting from the frame's lights.</summary>
	public void Apply( FrameData frame, SceneLighting lighting )
	{
		if ( unionDirty )
		{
			casterUnion.Clear();
			foreach ( var list in casterLists.Values ) casterUnion.UnionWith( list );
			unionDirty = false;
		}

		CastAll = false;
		ShadowLights = 0;
		Suns.Clear();
		Unshaded = frame.Debug == FrameEnums.DebugUnshaded;
		lighting.ExtraSuns.Clear();

		var settings = owner.Settings;
		var host = RenderHost.Current;
		ApplyShadowSettings( frame, host?.Shadows, settings );

		directional.Clear();
		ShadowLight = null;
		foreach ( var light in frame.Lights )
		{
			if ( light.Shadow && !casterLists.ContainsKey( light.Id ) ) CastAll = true;
			if ( light.Shadow && light.Energy > 0 && (ShadowLight is null || light.Type == FrameEnums.LightDirectional && ShadowLight.Type != FrameEnums.LightDirectional) ) ShadowLight = light;
			if ( light.Type == FrameEnums.LightDirectional && light.Energy > 0 )
			{
				if ( light.SkyMode != FrameEnums.SkyLightOnly ) AddSkySun( light );
				if ( light.SkyMode != FrameEnums.SkySkyOnly ) directional.Add( light );
			}
		}

		ApplySuns( lighting, settings );
		ApplyLocals( frame );
	}

	/// <summary>
	/// After the environment's ambient is set: in the unshaded debug draw mode there is no light, and the surfaces show
	/// their albedo (white ambient).
	/// </summary>
	public void ApplyDebug( FrameData frame, SceneLighting lighting )
	{
		if ( !Unshaded ) return;
		lighting.AmbientColor = new Color( 1, 1, 1, 1 );
	}

	// ---------------------------------------------------------------------------------------------------------------

	void AddSkySun( LightData light )
	{
		var x = light.Xform;
		var direction = Space.Direction( -x[8], -x[9], -x[10] ).Normal;
		Suns.Add( new LightSun( direction, Radiance( light, 1f ), light.Energy, light.Size ) );
	}

	/// <summary>The sun, then the extra suns: shadow casting ones first, by the order of the frame.</summary>
	void ApplySuns( SceneLighting lighting, RendererSettings settings )
	{
		lighting.SunColor = Color.Black;
		lighting.SunShadows = false;
		if ( Unshaded || directional.Count == 0 ) return;

		var maxShadowed = Math.Clamp( settings.MaxShadowedDirectionalLights, 1, 4 );
		var shadowed = 0;
		var extras = 0;
		float extraDistance = 0;

		// The first light that casts shadows is the sun (it has cascades), else the first.
		var sun = directional.Find( l => l.Shadow ) ?? directional[0];
		if ( directional.Count > MaxSuns ) owner.Warn( "suns", $"more than {MaxSuns} directional lights: the rest are not lit" );
		SetSun( lighting, sun, ref shadowed );

		// Casters first, so the shadow budget goes to them.
		for ( var pass = 0; pass < 2; pass++ )
		{
			foreach ( var light in directional )
			{
				if ( ReferenceEquals( light, sun ) || light.Shadow != (pass == 0) ) continue;
				if ( extras >= SceneLighting.MaxExtraSuns ) break;
				var wantShadow = light.Shadow && shadowed < maxShadowed;
				var opacity = Math.Clamp( light.ShadowOpacity, 0f, 1f );
				if ( wantShadow )
				{
					shadowed++;
					ShadowLights++;
					extraDistance = Math.Max( extraDistance, light.ShadowMaxDistance > 0 ? Space.Length( light.ShadowMaxDistance ) : DefaultExtraSunDistance );
				}

				if ( wantShadow && opacity < 1 )
				{
					// The shadowed share, and the rest unshadowed: the same light with a shadow of that opacity.
					if ( extras + 2 > SceneLighting.MaxExtraSuns ) { opacity = 1; }
					else
					{
						lighting.ExtraSuns.Add( ExtraSunOf( light, opacity, true ) );
						lighting.ExtraSuns.Add( ExtraSunOf( light, 1 - opacity, false ) );
						extras += 2;
						continue;
					}
				}

				lighting.ExtraSuns.Add( ExtraSunOf( light, 1, wantShadow ) );
				extras++;
			}
		}

		ShadowMapper.ExtraSunShadowDistance = extraDistance > 0 ? extraDistance : DefaultExtraSunDistance;
	}

	void SetSun( SceneLighting lighting, LightData sun, ref int shadowed )
	{
		// Light shines along -Z of its transform.
		lighting.SunDirection = Space.Direction( -sun.Xform[8], -sun.Xform[9], -sun.Xform[10] ).Normal;
		var opacity = Math.Clamp( sun.ShadowOpacity, 0f, 1f );
		var shadows = sun.Shadow;
		lighting.SunShadows = shadows;
		lighting.SunShadowHardness = Hardness( sun.ShadowBlur );
		lighting.SunShadowBias = Bias( sun.ShadowBias );
		lighting.SunShadowCascades = 3;
		if ( shadows )
		{
			shadowed++;
			ShadowLights++;
			// A shadow of opacity below one: the shadowed light at that share, and an unshadowed extra sun for the rest.
			if ( opacity < 1 )
			{
				lighting.SunColor = Radiance( sun, SunScale * opacity );
				if ( opacity < 1 ) lighting.ExtraSuns.Add( ExtraSunOf( sun, 1 - opacity, false ) );
				return;
			}
		}

		lighting.SunColor = Radiance( sun, SunScale );
	}

	ExtraSun ExtraSunOf( LightData light, float share, bool shadows )
	{
		var colour = Radiance( light, SunScale * share );
		return new ExtraSun
		{
			Direction = Space.Direction( -light.Xform[8], -light.Xform[9], -light.Xform[10] ).Normal,
			Color = colour,
			Shadows = shadows,
			ShadowHardness = Hardness( light.ShadowBlur ),
			ShadowBias = Bias( light.ShadowBias ),
		};
	}

	/// <summary>Linear colour times energy (and a scale).</summary>
	static Color Radiance( LightData light, float scale )
	{
		var k = light.Energy * scale;
		return new Color( Space.SrgbToLinear( light.Color[0] ) * k, Space.SrgbToLinear( light.Color[1] ) * k, Space.SrgbToLinear( light.Color[2] ) * k );
	}

	/// <summary>
	/// Godot's blur (0 sharp, 1 default, more is softer) as Borealis' hardness (1 is the sharpest, 0 the softest): the
	/// default blur is the middle.
	/// </summary>
	static float Hardness( float blur ) => Math.Clamp( 1f - 0.5f * blur, 0f, 1f );

	/// <summary>Godot's bias (default 0.1, more moves the shadow off the surface) as the added depth compare bias.</summary>
	static float Bias( float godot ) => Math.Max( 0f, godot - DefaultGodotBias ) * BiasScale;

	/// <summary>The project's shadow settings and the frame's shadow map size into Borealis' shadow budget.</summary>
	void ApplyShadowSettings( FrameData frame, ShadowSettings shadows, RendererSettings settings )
	{
		if ( shadows is null ) return;
		// 0 hard, 1 PCF, 2 soft: Borealis' filter levels 1 low, 2 medium, 3 high.
		shadows.Filter = settings.ShadowFilter switch { <= 0 => 1, 1 => 2, _ => 3 };
		shadows.MaxCascadeResolution = Math.Clamp( frame.DirectionalShadowSize > 0 ? frame.DirectionalShadowSize : 2048, 512, 4096 );
		shadows.MaxCascades = 3;

		// How far from the camera the sun casts shadows: its max distance, up to the camera's far plane.
		var far = frame.Camera.Far > 0 ? frame.Camera.Far : 100f;
		var sun = directional.Count > 0 ? directional[0] : null;
		foreach ( var light in frame.Lights )
		{
			if ( light.Type != FrameEnums.LightDirectional || light.Energy <= 0 || !light.Shadow ) continue;
			sun = light;
			break;
		}

		var reach = sun is { ShadowMaxDistance: > 0 } ? Math.Min( sun.ShadowMaxDistance, far ) : far;
		shadows.CascadeDistance = Math.Max( Space.Length( reach ), 10f );
	}

	// ---------------------------------------------------------------------------------------------------------------

	void ApplyLocals( FrameData frame )
	{
		var world = owner.World;
		var frameNo = ++stamp;
		foreach ( var light in frame.Lights )
		{
			if ( light.Type != FrameEnums.LightOmni && light.Type != FrameEnums.LightSpot ) continue;
			if ( Unshaded || light.Energy <= 0 ) continue;

			var type = light.Type == FrameEnums.LightSpot ? LightObject.LightKind.Spot : LightObject.LightKind.Point;
			if ( !locals.TryGetValue( light.Id, out var local ) || local.Type != light.Type )
			{
				if ( local is not null ) Drop( light.Id );
				local = new Local { Type = light.Type, Main = new LightObject( type, new Transform( Vector3.Zero ) ) };
				locals[light.Id] = local;
				world.Add( local.Main );
			}

			seenAt[light.Id] = frameNo;
			var opacity = Math.Clamp( light.ShadowOpacity, 0f, 1f );
			var split = light.Shadow && opacity < 1;
			Setup( local.Main, light, light.Shadow, split ? opacity : 1 );
			if ( light.Shadow ) ShadowLights++;
			if ( split )
			{
				if ( local.Plain is null )
				{
					local.Plain = new LightObject( type, new Transform( Vector3.Zero ) );
					world.Add( local.Plain );
				}

				Setup( local.Plain, light, false, 1 - opacity );
			}
			else if ( local.Plain is not null )
			{
				world.Remove( local.Plain );
				local.Plain = null;
			}
		}

		gone.Clear();
		foreach ( var id in locals.Keys ) if ( seenAt[id] != frameNo ) gone.Add( id );
		foreach ( var id in gone ) Drop( id );
	}

	long stamp;
	readonly Dictionary<int, long> seenAt = new();

	void Drop( int id )
	{
		if ( !locals.Remove( id, out var local ) ) return;
		seenAt.Remove( id );
		owner.World.Remove( local.Main );
		if ( local.Plain is not null ) owner.World.Remove( local.Plain );
	}

	/// <summary>Sets a Borealis light from a Godot one; <paramref name="share"/> scales its energy.</summary>
	void Setup( LightObject o, LightData light, bool shadows, float share )
	{
		var (position, rotation) = Space.Camera( light.Xform );
		var transform = new Transform( position, rotation );
		if ( o.Transform.Position != position || o.Transform.Rotation != rotation ) o.Transform = transform;

		var radius = Math.Max( Space.Length( light.Range ), 1f );

		var radiance = Radiance( light, LocalScale * share );
		o.Color = radiance;
		o.Radius = radius;
		o.CastShadows = shadows;
		o.ShadowHardness = Hardness( light.ShadowBlur );
		o.ShadowBias = Bias( light.ShadowBias );

		float spotExponent = 1f;
		if ( o.Kind == LightObject.LightKind.Spot )
		{
			var outer = Math.Clamp( light.SpotAngle, 0.5f, 89f );
			// The cone angle is Borealis'; the profile inside it is set below (patch 0007 of the vendored shaders): Godot's
			// 1 - rim^e, with e the spot attenuation. The inner cone only has to be non-zero to mark a spot light.
			o.ConeOuter = outer;
			o.ConeInner = 0f;
			spotExponent = Math.Max( light.SpotAttenuation, 0.001f );
		}

		// The packing of Borealis' own, with the falloff and cone profile replaced by Godot's (patch 0007): the distance
		// falloff (1 - (d / range)^4)^2 / d^attenuation (d in metres) takes the exponent, 1 / range and minus 1 / (a metre).
		var packed = LightBinnerFeature.Pack( o );
		packed.LinearFalloff = light.Attenuation;
		packed.QuadraticFalloff = 1f / radius;
		packed.FalloffBias = -1f / Space.Inches;
		if ( o.Kind == LightObject.LightKind.Spot ) packed.SpotLightInnerOuterConeCosines.z = -spotExponent;
		o.NativePacked = packed;
	}
}
