using System;
using System.Collections.Generic;
using System.Linq;
using Iron.Borealis;

/// <summary>
/// Light scenes of <see cref="FrameSuite"/>: positional lights (energy, attenuation, range), spots, shadows of every light
/// kind, directional lights and their shadow limits, the unshaded debug mode and light lifetime. Every check reads pixels
/// of the linear image and compares them with what Godot's light model gives (the Godot
/// attenuation formulas), or with a lit/shadow relation.
/// </summary>
sealed partial class FrameSuite
{
	static readonly float[] LightCamera = FrameBuilders.LookAt( (0, 7, 0.01f), (0, 0, 0) );
	static readonly float[] LightProj = FrameBuilders.Perspective( 40, (float)W / H, 0.1f, 100 );

	static float Luma( (float r, float g, float b, float a) c ) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;

	/// <summary>A white floor (top at y = 0), the camera above it, black background, no ambient.</summary>
	static FrameData LightScene( bool box = false )
	{
		var f = FrameBuilders.Frame( W, H, LightCamera, LightProj, clear: new[] { 0f, 0, 0, 1 } );
		f.Materials.Add( FrameBuilders.Material( 1, 1, 1, 1 ) );
		f.Meshes.Add( FrameBuilders.Box( 10, 30, 0.1f, 30 ) );
		f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, -0.05f, 0 ), 1 ) );
		f.Visible = new[] { 1 };
		if ( box )
		{
			f.Materials.Add( FrameBuilders.Material( 2, 0.8f, 0.1f, 0.1f ) );
			f.Meshes.Add( FrameBuilders.Box( 11, 1, 1, 1 ) );
			f.Instances.Add( FrameBuilders.Instance( 2, 11, FrameBuilders.Xform( 0, 1.5f, 0 ), 2 ) );
			f.Visible = new[] { 1, 2 };
		}

		f.Env = new EnvironmentData { Bg = FrameEnums.BgColor, Color = new[] { 0f, 0, 0, 1 } };
		return f;
	}

	static LightData Omni( int id, float x, float y, float z, float energy = 1, float range = 20, float attenuation = 1, bool shadow = false, float[] color = null )
		=> new() { Id = id, Type = FrameEnums.LightOmni, Xform = FrameBuilders.Xform( x, y, z ), Color = color ?? new[] { 1f, 1f, 1f, 1f }, Energy = energy, Range = range, Attenuation = attenuation, Shadow = shadow };

	/// <summary>A spot at a point shining straight down.</summary>
	static LightData SpotDown( int id, float x, float y, float z, float angle, float energy = 1, float range = 20, float attenuation = 1, float spotAttenuation = 1, bool shadow = false )
		=> new()
		{
			Id = id, Type = FrameEnums.LightSpot, Xform = new[] { 1f, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, x, y, z, 1 },
			Color = new[] { 1f, 1f, 1f, 1f }, Energy = energy, Range = range, Attenuation = attenuation, SpotAngle = angle, SpotAttenuation = spotAttenuation, Shadow = shadow,
		};

	/// <summary>Radiance of a white diffuse floor point lit by a Godot omni light (and the cone of a spot, 1 for omni).</summary>
	static float OmniRadiance( float dx, float dy, float dz, float energy, float range, float attenuation )
	{
		var d = MathF.Sqrt( dx * dx + dy * dy + dz * dz );
		var nd = MathF.Pow( d / range, 4 );
		var window = MathF.Pow( MathF.Max( 1 - nd, 0 ), 2 );
		return energy * window * MathF.Pow( d, -attenuation ) * MathF.Max( dy / d, 0 );
	}

	(float r, float g, float b, float a) FloorAt( RenderResult r, float x, float z, int radius = 1 )
	{
		var (px, py, _) = FrameBuilders.ToPixel( LightCamera, LightProj, W, H, x, 0, z );
		return Mean( r, (int)px, (int)py, radius );
	}

	// ---------------------------------------------------------------------------------------------------------------

	void NegativeLights()
	{
		foreach ( var (name, light) in new[] {
			("omni", Omni( 2, 0, 1, 0, -0.5f )),
			("spot", SpotDown( 2, 0, 1, 0, 40, -0.5f )),
			("sun", FrameBuilders.Sun( 2, 90, -0.5f )),
			("extra sun", FrameBuilders.Sun( 2, 90, -0.5f )),
		} )
		{
			var f = LightScene();
			light.Color = new[] { 1f, 0, 0, 1 };
			if ( name == "sun" ) f.Lights.Add( light );
			f.Lights.Add( FrameBuilders.Sun( 1, 90 ) );
			if ( name != "sun" ) f.Lights.Add( light );
			var sample = FloorAt( Settle( f ), 0, 0 );
			Check( $"negative {name} subtracts red only", Near( sample, 0.5f, 1, 1, 0.05f ), Fmt( sample ) );
			light.Energy = 0;
			sample = FloorAt( Settle( f ), 0, 0 );
			Check( $"disabling negative {name} restores light", Near( sample, 1, 1, 1, 0.05f ), Fmt( sample ) );
			FreeAll( f );
		}
	}

	/// <summary>Omni lights: the radiance below a light against Godot's formula, energy, colour, attenuation and the range.</summary>
	void PositionalLights()
	{
		// Godot's falloff (1 - (d / range)^4)^2 / d^attenuation at several distances and exponents, including the window near
		// the range: the light is 1 m up, the points are 0 to 2.9 m to the side (up to 3.07 m from the light).
		foreach ( var (attenuation, range) in new[] { (1f, 20f), (2f, 20f), (0.5f, 20f), (2.5f, 5f), (4f, 8f), (1f, 3.2f), (2f, 3.2f) } )
		{
			var f = LightScene();
			f.Lights.Add( Omni( 1, 0, 1, 0, 1, range, attenuation ) );
			var r = Settle( f, $"omni_att{attenuation}_r{range}.png" );
			foreach ( var (x, z) in new[] { (0f, 0f), (0.5f, 0f), (1f, 0f), (1.5f, 0f), (2f, 0f), (2.5f, 0f), (2.9f, 0f), (0f, -2.5f) } )
			{
				var expected = OmniRadiance( x, 1, z, 1, range, attenuation );
				var got = Luma( FloorAt( r, x, z ) );
				Check( $"omni energy 1 attenuation {attenuation} range {range}: floor at ({x}, {z}) is {expected:F3}", MathF.Abs( got - expected ) <= 0.01f + 0.04f * expected, $"{got:F3}" );
			}
			FreeAll( f );
		}

		// Energy scales, the colour tints (sRGB colour, linear light).
		var e = LightScene();
		e.Lights.Add( Omni( 1, 0, 1, 0, 0.5f, 20, 1, color: new[] { 1f, 0.5f, 0f, 1f } ) );
		var re = Settle( e );
		var c = FloorAt( re, 1, 0 );
		var want = OmniRadiance( 1, 1, 0, 0.5f, 20, 1 );
		Check( "omni colour (1, 0.5, 0) energy 0.5: red is half of full, green is the sRGB 0.5 in linear, blue is black", MathF.Abs( c.r - want ) <= 0.01f + 0.04f * want && MathF.Abs( c.g / c.r - L( 0.5f ) ) < 0.06f && c.b < 0.01f, $"{Fmt( c )} red expected {want:F3}" );
		FreeAll( e );

		// Range: nothing past it.
		var g = LightScene();
		g.Lights.Add( Omni( 1, 0, 1, 0, 4, 2.5f, 1 ) );
		var rg = Settle( g, "omni_range.png" );
		var inside = Luma( FloorAt( rg, 1, 0 ) );
		var outside = Luma( FloorAt( rg, 3, 0 ) );
		Check( "omni range 2.5: lit at 1 m from the axis (2.2 from the light), black at 3 m (3.2 from the light)", inside > 0.2f && outside < 0.01f, $"inside {inside:F3}, outside {outside:F3}" );
		FreeAll( g );

		// Two equal lights and a matching negative light leave one contribution.
		var h = LightScene();
		h.Lights.Add( Omni( 1, -2, 1, 0, 1 ) );
		h.Lights.Add( Omni( 2, 2, 1, 0, 1 ) );
		h.Lights.Add( Omni( 3, 0, 1, 2, -1 ) );
		var rh = Settle( h );
		var mid = Luma( FloorAt( rh, 0, 0 ) );
		var single = OmniRadiance( 2, 1, 0, 1, 20, 1 );
		Check( "one negative omni cancels one positive omni", MathF.Abs( mid - single ) <= 0.01f + 0.04f * single, $"{mid:F3} expected about {single:F3}" );
		FreeAll( h );
	}

	/// <summary>Spot lights: the cone (angle), the soft edge (spot attenuation), the direction, and the energy under the axis.</summary>
	void SpotLights()
	{
		var f = LightScene();
		// 2 m above the floor, a 20 degree half angle: the cone covers radius 0.73 m on the floor.
		f.Lights.Add( SpotDown( 1, 0, 2, 0, 20 ) );
		var r = Settle( f, "spot.png" );
		var axis = Luma( FloorAt( r, 0, 0 ) );
		var inner = Luma( FloorAt( r, 0.3f, 0 ) );
		var rim = Luma( FloorAt( r, 0.65f, 0 ) );
		var outside = Luma( FloorAt( r, 1.2f, 0 ) );
		var expected = OmniRadiance( 0, 2, 0, 1, 20, 1 );
		Check( $"spot energy 1 at 2 m: radiance under the axis is {expected:F3}", MathF.Abs( axis - expected ) <= 0.01f + 0.04f * expected, $"{axis:F3}" );
		Check( "spot cone: lit inside, dimmer toward the rim, black outside the 20 degree half angle", inner > 0.3f * axis && rim < inner && outside < 0.005f, $"axis {axis:F3}, 0.3 m {inner:F3}, 0.65 m {rim:F3}, 1.2 m {outside:F3}" );
		var left = Luma( FloorAt( r, -0.3f, 0 ) );
		var back = Luma( FloorAt( r, 0, -0.3f ) );
		Check( "spot is symmetric around its axis", MathF.Abs( left - inner ) < 0.03f * axis + 0.01f && MathF.Abs( back - inner ) < 0.03f * axis + 0.01f, $"+x {inner:F3} -x {left:F3} -z {back:F3}" );
		FreeAll( f );

		// A wider angle lights more of the floor.
		var w = LightScene();
		w.Lights.Add( SpotDown( 1, 0, 2, 0, 45 ) );
		var rw = Settle( w );
		var wideOutside = Luma( FloorAt( rw, 1.2f, 0 ) );
		Check( "spot angle 45 degrees reaches 1.2 m (the cone covers 2 m)", wideOutside > 0.05f, $"{wideOutside:F3}" );
		FreeAll( w );

		// The cone profile against Godot's (1 - rim, rim = (1 - cos) / (1 - cos outer)) times the falloff and N.L, at several
		// off axis points of a 30 degree spot 2 m up.
		var p = LightScene();
		p.Lights.Add( SpotDown( 2, 0, 2, 0, 30 ) );
		var rp = Settle( p, "spot_profile.png" );
		foreach ( var x in new[] { 0.3f, 0.6f, 0.9f, 1.05f } )
		{
			var d = MathF.Sqrt( x * x + 4 );
			var cos = 2 / d;
			var cosOuter = MathF.Cos( 30 * MathF.PI / 180 );
			var cone = 1 - (1 - cos) / (1 - cosOuter);
			var want = MathF.Max( cone, 0 ) / d * cos;
			var got = Luma( FloorAt( rp, x, 0 ) );
			Check( $"spot cone profile at {x} m off the axis is {want:F3}", MathF.Abs( got - want ) <= 0.01f + 0.04f * want, $"{got:F3}" );
		}
		FreeAll( p );

		// The spot attenuation exponent: Godot's cone factor 1 - rim^e at several angles off the axis.
		foreach ( var e in new[] { 0.5f, 2f, 4f } )
		{
			var q = LightScene();
			q.Lights.Add( SpotDown( 3, 0, 2, 0, 30, spotAttenuation: e ) );
			var rq = Settle( q, $"spot_exp{e}.png" );
			foreach ( var x in new[] { 0f, 0.3f, 0.6f, 0.9f, 1.05f } )
			{
				var d = MathF.Sqrt( x * x + 4 );
				var cos = 2 / d;
				var cosOuter = MathF.Cos( 30 * MathF.PI / 180 );
				var rimFactor = MathF.Max( (1 - cos) / (1 - cosOuter), 1e-4f );
				var want = MathF.Max( 1 - MathF.Pow( rimFactor, e ), 0 ) / d * cos;
				var got = Luma( FloorAt( rq, x, 0 ) );
				Check( $"spot attenuation exponent {e}: floor {x} m off the axis is {want:F3}", MathF.Abs( got - want ) <= 0.01f + 0.04f * want, $"{got:F3}" );
			}
			FreeAll( q );
		}
	}

	/// <summary>Shadows of omni and spot lights: present with the flag, absent without, opacity.</summary>
	void LocalShadows()
	{
		foreach ( var spot in new[] { false, true } )
		{
			float Probe( bool shadow, float opacity = 1 )
			{
				var f = LightScene( box: true );
				var light = spot ? SpotDown( 1, 0, 3, 0, 45, 3, shadow: shadow ) : Omni( 1, 0, 3, 0, 3, shadow: shadow );
				light.ShadowOpacity = opacity;
				f.Lights.Add( light );
				var r = Settle( f, $"{(spot ? "spot" : "omni")}_shadow{(shadow ? "" : "_off")}{(opacity < 1 ? "_half" : "")}.png" );
				// The shadow of the 1 m box (at y 1.5) on the floor directly below it, seen from above by an offset camera? The box
				// hides it from the top camera, so probe beside the box where the shadow is still wide: 0.85 m off axis.
				var v = Luma( FloorAt( r, 0.75f, 0 ) );
				FreeAll( f );
				return v;
			}

			var kind = spot ? "spot" : "omni";
			var lit = Probe( false );
			var dark = Probe( true );
			Check( $"{kind} light: the box's shadow covers the floor at 0.75 m with shadows on, not with them off", lit > 0.2f && dark < 0.5f * lit, $"off {lit:F3}, on {dark:F3}" );
			var half = Probe( true, 0.5f );
			Check( $"{kind} light: shadow opacity 0.5 is half way between shadowed and lit", half > dark + 0.25f * (lit - dark) && half < dark + 0.75f * (lit - dark), $"on {dark:F3}, opacity 0.5 {half:F3}, off {lit:F3}" );
		}

		// A caster list that excludes the box lifts the shadow (per object CastShadows through the union of the lists).
		var g = LightScene( box: true );
		g.Lights.Add( Omni( 1, 0, 3, 0, 3, shadow: true ) );
		g.ShadowCasters[1] = Array.Empty<int>();
		var rg = Settle( g );
		var free = Luma( FloorAt( rg, 0.75f, 0 ) );
		Check( "an empty caster list of an omni light leaves the floor lit", free > 0.2f, $"{free:F3}" );
		FreeAll( g );
	}

	/// <summary>Directional lights: extra suns, the shadow limit, shadow opacity, the sky mode.</summary>
	void DirectionalLights()
	{
		// Two suns from opposite sides at 45 degrees add on a floor.
		var f = LightScene();
		var a = FrameBuilders.Sun( 1, 45 );
		var b = FrameBuilders.Sun( 2, 45 );
		b.Xform = FrameBuilders.Xform( 0, 10, 0, 180 );
		var rot = new[] { 1f, 0, 0, 0, 0, MathF.Cos( 45 * MathF.PI / 180 ), -MathF.Sin( 45 * MathF.PI / 180 ), 0, 0, MathF.Sin( 45 * MathF.PI / 180 ), MathF.Cos( 45 * MathF.PI / 180 ), 0, 0, 10, 0, 1 };
		// Second sun: the first turned half a turn about Y (x and z axes negated): it shines the other way along Z.
		b.Xform = new[] { -rot[0], rot[1], -rot[2], 0, -rot[4], rot[5], -rot[6], 0, -rot[8], rot[9], -rot[10], 0, 0, 10, 0, 1 };
		f.Lights.Add( a );
		f.Lights.Add( b );
		var r = Settle( f, "two_suns.png" );
		var both = Luma( FloorAt( r, 0, 0 ) );
		var s45 = MathF.Sin( 45 * MathF.PI / 180 );
		Check( "two suns of energy 1 at 45 degrees add: radiance 2 sin 45", MathF.Abs( both - 2 * s45 ) < 0.1f, $"{both:F3} expected {2 * s45:F3}" );
		FreeAll( f );

		// A sky-only sun lights nothing; a light-only sun lights the floor.
		foreach (var (mode, lights) in new[] { (FrameEnums.SkySkyOnly, false), (FrameEnums.SkyLightOnly, true), (FrameEnums.SkyLightAndSky, true) })
		{
			var g = LightScene();
			var s = FrameBuilders.Sun( 1, 45 );
			s.SkyMode = mode;
			g.Lights.Add( s );
			var rg = Settle( g );
			var v = Luma( FloorAt( rg, 0, 0 ) );
			Check( $"sun sky mode {mode}: the floor is {(lights ? "lit" : "dark")}", lights ? MathF.Abs( v - s45 ) < 0.08f : v < 0.01f, $"{v:F3}" );
			FreeAll( g );
		}

		// Shadows: two shadowed suns with a limit of 1: the first (the sun) casts, the second is lit through the box.
		// Camera and box as in the Shadows test: the box at (0, 2, 0), the first sun shadow lands at z -2, the second at z +2.
		var cam = FrameBuilders.LookAt( (0, 14, 0.01f), (0, 0, 0) );
		FrameData Scene( int maxShadowed )
		{
			var s = FrameBuilders.Frame( W, H, cam, LightProj, clear: new[] { 0f, 0, 0, 1 } );
			s.Materials.Add( FrameBuilders.Material( 1, 1, 1, 1 ) );
			s.Materials.Add( FrameBuilders.Material( 2, 0.8f, 0.1f, 0.1f ) );
			s.Meshes.Add( FrameBuilders.Box( 10, 30, 0.1f, 30 ) );
			s.Meshes.Add( FrameBuilders.Box( 11, 1.5f, 1.5f, 1.5f ) );
			s.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, -0.05f, 0 ), 1 ) );
			s.Instances.Add( FrameBuilders.Instance( 2, 11, FrameBuilders.Xform( 0, 2, 0 ), 2 ) );
			s.Visible = new[] { 1, 2 };
			var one = FrameBuilders.Sun( 1, 45, 1, shadow: true );
			var two = FrameBuilders.Sun( 2, 45, 1, shadow: true );
			two.Xform = new[] { -rot[0], rot[1], -rot[2], 0, -rot[4], rot[5], -rot[6], 0, -rot[8], rot[9], -rot[10], 0, 0, 10, 0, 1 };
			s.Lights.Add( one );
			s.Lights.Add( two );
			s.Env = new EnvironmentData { Bg = FrameEnums.BgColor, Color = new[] { 0f, 0, 0, 1 } };
			return s;
		}

		float Shade( RenderResult img, float z )
		{
			var (px, py, _) = FrameBuilders.ToPixel( cam, LightProj, W, H, 0, 0, z );
			return Luma( Mean( img, (int)px, (int)py, 2 ) );
		}

		// The first sun shines along -Y and -Z: its shadow is at z = -2; the second shines along +Z: its shadow is at z = +2.
		foreach ( var limit in new[] { 2, 1 } )
		{
			var renderer2 = new SceneRenderer( device, new RendererSettings { MaxShadowedDirectionalLights = limit } );
			var scene = Scene( limit );
			var result = SettleWith( renderer2, scene, $"suns_limit{limit}.png" );
			var zNeg = Shade( result, -2 );
			var zPos = Shade( result, 2 );
			var litAway = Shade( result, 4.5f );
			if ( limit == 2 )
				Check( "two shadowed suns: both shadows are on the floor, each cut by the other sun's light (dark where the first is shadowed, still lit by the second)", zNeg < 0.75f * litAway && zPos < 0.75f * litAway && litAway > 0.9f, $"z -2 {zNeg:F3}, z +2 {zPos:F3}, open floor {litAway:F3}" );
			else
				Check( "max shadowed directional lights 1: the second sun lights through the box (its patch at z +2 is as lit as the open floor, less the first sun's missing light)", zNeg < 0.75f * litAway && zPos > 0.85f * litAway && litAway > 0.9f, $"z -2 {zNeg:F3}, z +2 {zPos:F3}, open floor {litAway:F3}" );
			renderer2.Dispose();
		}

		// Shadow opacity 0.5 of the sun: the shadow keeps half of the light.
		float SunShadow( float opacity )
		{
			var s = Scene( 2 );
			s.Lights.RemoveAt( 1 );
			s.Lights[0].ShadowOpacity = opacity;
			var img = Settle( s );
			var v = Shade( img, -2 );
			var open = Shade( img, 4.5f );
			FreeAll( s );
			return v / open;
		}

		var full = SunShadow( 1 );
		var halfShadow = SunShadow( 0.5f );
		Check( "sun shadow opacity 0.5 keeps about half of the light in the shadow (1 keeps none)", full < 0.2f && MathF.Abs( halfShadow - 0.5f ) < 0.15f, $"opacity 1: {full:F3}, opacity 0.5: {halfShadow:F3} of the open floor" );
	}

	/// <summary>The unshaded debug draw mode skips the lights; lights leave the world when absent from the frame or freed.</summary>
	void UnshadedAndLifetime()
	{
		var f = LightScene();
		f.Lights.Add( Omni( 1, 0, 1, 0, 1 ) );
		f.Lights.Add( FrameBuilders.Sun( 2, 45, 1 ) );
		var shaded = Settle( f );
		var litNear = Luma( FloorAt( shaded, 0, 0 ) );
		var litFar = Luma( FloorAt( shaded, 2, 2 ) );
		f.Debug = FrameEnums.DebugUnshaded;
		var u = Settle( f, "unshaded.png" );
		var near = Luma( FloorAt( u, 0, 0 ) );
		var far = Luma( FloorAt( u, 2, 2 ) );
		Check( "unshaded debug mode: the white floor shows its albedo (1) evenly, under a light that would light it unevenly", MathF.Abs( near - 1 ) < 0.1f && MathF.Abs( far - 1 ) < 0.1f && litNear > litFar + 0.3f, $"unshaded under the light {near:F3}, away {far:F3}; shaded under the light {litNear:F3}, away {litFar:F3}" );
		FreeAll( f );

		var g = LightScene();
		g.Lights.Add( Omni( 7, 0, 1, 0, 1 ) );
		var before = Luma( FloorAt( Settle( g ), 0, 0 ) );
		Check( "one omni light is in the world", renderer.Counts.InWorld >= 1 && before > 0.5f, $"{before:F3}, {renderer.Counts}" );
		var gone = FrameBuilders.WithoutUpserts( g );
		gone.Lights = new List<LightData>();
		var after = Luma( FloorAt( Settle( gone ), 0, 0 ) );
		Check( "a light missing from the frame lights nothing", after < 0.01f, $"{after:F3}" );
		var back = FrameBuilders.WithoutUpserts( g );
		var again = Luma( FloorAt( Settle( back ), 0, 0 ) );
		Check( "the light is back when in the frame again", MathF.Abs( again - before ) < 0.05f, $"{again:F3}" );
		var freed = FrameBuilders.WithoutUpserts( g );
		freed.Freed.Lights = new[] { 7 };
		freed.Lights = new List<LightData>();
		var after2 = Luma( FloorAt( Settle( freed ), 0, 0 ) );
		Check( "a freed light lights nothing", after2 < 0.01f, $"{after2:F3}" );
		FreeAll( g );
	}

	RenderResult SettleWith( SceneRenderer other, FrameData frame, string png = null )
	{
		var result = other.Render( frame );
		var bare = FrameBuilders.WithoutUpserts( frame );
		var clock = System.Diagnostics.Stopwatch.StartNew();
		for ( int n = 1; n < 3 || result.ShadersPending; n++ )
		{
			if ( clock.Elapsed > timeout ) throw new TimeoutException( "shaders did not settle" );
			System.Threading.Thread.Sleep( 30 );
			result = other.Render( bare );
		}

		if ( png is not null ) WritePng( result, System.IO.Path.Combine( outDir, png ) );
		return result;
	}

	/// <summary>Shadow parameters of the sun: its reach (shadow max distance) and the bias.</summary>
	void ShadowParameters()
	{
		var cam = FrameBuilders.LookAt( (0, 14, 0.01f), (0, 0, 0) );
		FrameData Scene( float maxDistance, float bias )
		{
			var s = FrameBuilders.Frame( W, H, cam, LightProj, clear: new[] { 0f, 0, 0, 1 } );
			s.Materials.Add( FrameBuilders.Material( 1, 1, 1, 1 ) );
			s.Materials.Add( FrameBuilders.Material( 2, 0.8f, 0.1f, 0.1f ) );
			s.Meshes.Add( FrameBuilders.Box( 10, 30, 0.1f, 30 ) );
			s.Meshes.Add( FrameBuilders.Box( 11, 1.5f, 1.5f, 1.5f ) );
			s.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, -0.05f, 0 ), 1 ) );
			s.Instances.Add( FrameBuilders.Instance( 2, 11, FrameBuilders.Xform( 0, 2, 0 ), 2 ) );
			s.Visible = new[] { 1, 2 };
			var sun = FrameBuilders.Sun( 1, 45, 1, shadow: true );
			sun.ShadowMaxDistance = maxDistance;
			sun.ShadowBias = bias;
			s.Lights.Add( sun );
			s.Env = new EnvironmentData { Bg = FrameEnums.BgColor, Color = new[] { 0f, 0, 0, 1 } };
			return s;
		}

		float Ratio( float maxDistance, float bias )
		{
			var f = Scene( maxDistance, bias );
			var img = Settle( f );
			float At( float z ) { var (px, py, _) = FrameBuilders.ToPixel( cam, LightProj, W, H, 0, 0, z ); return Luma( Mean( img, (int)px, (int)py, 2 ) ); }
			var r = At( -2 ) / At( 4.5f );
			FreeAll( f );
			return r;
		}

		// The camera is 14 m above the floor: a shadow reach of 40 m includes it, 8 m does not.
		var near = Ratio( 8, 0.1f );
		var far = Ratio( 40, 0.1f );
		Check( "sun shadow max distance: the floor 14 m away is shadowed with a reach of 40 m and not with 8 m", far < 0.2f && near > 0.8f, $"reach 8: {near:F3} of the lit floor, reach 40: {far:F3}" );

		// The bias: the default and a small one keep the shadow; a very large one (it moves the shadow off its caster) loses it.
		var scan = new[] { 0.1f, 0.5f, 2f, 10f, 100f }.Select( b => (b, r: Ratio( 40, b )) ).ToArray();
		Console.WriteLine( "  bias scan (shadow / lit): " + string.Join( ", ", scan.Select( x => $"{x.b}: {x.r:F3}" ) ) );
		Check( "sun shadow bias: Godot's default and 0.5 keep the shadow", scan[0].r < 0.2f && scan[1].r < 0.2f, $"{scan[0].r:F3}, {scan[1].r:F3}" );
		Check( "sun shadow bias is applied: a bias of 10 (a depth compare offset of 0.005) pushes the shadow off the floor", scan[3].r > 0.8f, $"{scan[3].r:F3}" );
	}
}
