using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Iron.Borealis;
using NVec = System.Numerics.Vector3;

/// <summary>
/// The environment of a frame through <see cref="SceneRenderer"/> (Godot semantics, drivers/three/js/environment.js): background
/// modes, the procedural, physical and panorama skies (pixels against the CPU model and against fixed expectations), the sky's
/// rotation, sun discs, the flat ambient light from a colour or a sky, fog (exponential and depth), the linear HDR output the
/// composite pass tone maps, the overdraw approximation (no environment) and the churn of skies. Run with <c>--environment</c>.
/// </summary>
sealed class EnvironmentSuite
{
	const int W = 320, H = 240;
	readonly SceneRenderer renderer;
	readonly BorealisDevice device;
	readonly string outDir;
	readonly TimeSpan timeout;
	readonly List<string> failures = new();
	int checks;

	public EnvironmentSuite( BorealisDevice device, SceneRenderer renderer, string outDir, TimeSpan timeout )
	{
		this.device = device;
		this.renderer = renderer;
		this.outDir = outDir;
		this.timeout = timeout;
	}

	void Check( string what, bool ok, string measured )
	{
		checks++;
		Console.WriteLine( $"  [{(ok ? "ok" : "FAIL")}] {what}: {measured}" );
		if ( !ok ) failures.Add( what );
	}

	public int Run()
	{
		var tests = new (string Name, Action Body)[]
		{
			("background modes", Backgrounds),
			("procedural sky", ProceduralSky),
			("sun discs", SunDiscs),
			("physical sky", PhysicalSky),
			("panorama sky and sky rotation", PanoramaSky),
			("ambient light", Ambient),
			("sky probe: directional ambient and reflections", SkyProbeScenes),
			("fog", Fog),
			("tone mapping passthrough and overdraw", ToneAndOverdraw),
			("sky churn", Churn),
		};
		foreach ( var (name, body) in tests )
		{
			Console.WriteLine( $"== {name}" );
			var clock = Stopwatch.StartNew();
			try { body(); }
			catch ( Exception e ) { Check( $"{name} did not throw", false, e.ToString() ); }
			Console.WriteLine( $"   ({clock.Elapsed.TotalSeconds:F1} s)" );
		}

		Console.WriteLine( failures.Count == 0 ? $"ENVIRONMENT SUITE PASS ({checks} checks)" : $"ENVIRONMENT SUITE FAIL: {failures.Count} of {checks} checks failed: {string.Join( "; ", failures )}" );
		return failures.Count == 0 ? 0 : 1;
	}

	// ---------------------------------------------------------------------------------------------------------------

	RenderResult Settle( FrameData frame, string png = null )
	{
		var result = renderer.Render( frame );
		var bare = FrameBuilders.Bare( frame );
		var clock = Stopwatch.StartNew();
		for ( int n = 1; n < 3 || result.ShadersPending; n++ )
		{
			if ( clock.Elapsed > timeout ) throw new TimeoutException( "shaders did not settle" );
			System.Threading.Thread.Sleep( 30 );
			result = renderer.Render( bare );
		}

		if ( png is not null ) WritePng( result, Path.Combine( outDir, png ) );
		return result;
	}

	static (float r, float g, float b, float a) Px( RenderResult r, int x, int y )
	{
		var half = MemoryMarshal.Cast<byte, Half>( r.Pixels.Span );
		var p = y * r.Width * 4 + x * 4;
		return ((float)half[p], (float)half[p + 1], (float)half[p + 2], (float)half[p + 3]);
	}

	static (float r, float g, float b, float a) Mean( RenderResult r, int cx, int cy, int radius = 1 )
	{
		double sr = 0, sg = 0, sb = 0, sa = 0; int n = 0;
		for ( int y = Math.Max( cy - radius, 0 ); y <= Math.Min( cy + radius, r.Height - 1 ); y++ )
			for ( int x = Math.Max( cx - radius, 0 ); x <= Math.Min( cx + radius, r.Width - 1 ); x++ )
			{
				var p = Px( r, x, y );
				sr += p.r; sg += p.g; sb += p.b; sa += p.a; n++;
			}
		return ((float)(sr / n), (float)(sg / n), (float)(sb / n), (float)(sa / n));
	}

	static string Fmt( (float r, float g, float b, float a) c ) => $"({c.r:F3}, {c.g:F3}, {c.b:F3}, a {c.a:F2})";
	static string Fmt( NVec c ) => $"({c.X:F3}, {c.Y:F3}, {c.Z:F3})";
	static float L( float srgb ) => Space.SrgbToLinear( srgb );

	/// <summary>The colour is the expected radiance within a relative and an absolute tolerance.</summary>
	static bool Close( (float r, float g, float b, float a) c, NVec e, float rel = 0.05f, float abs = 0.01f )
		=> MathF.Abs( c.r - e.X ) <= abs + rel * MathF.Abs( e.X ) && MathF.Abs( c.g - e.Y ) <= abs + rel * MathF.Abs( e.Y ) && MathF.Abs( c.b - e.Z ) <= abs + rel * MathF.Abs( e.Z );

	static bool Close( (float r, float g, float b, float a) c, float r, float g, float b, float tol ) => Close( c, new NVec( r, g, b ), 0, tol );

	void WritePng( RenderResult r, string path )
	{
		Directory.CreateDirectory( Path.GetDirectoryName( path ) );
		var rgba = new byte[r.Width * r.Height * 4];
		for ( int y = 0; y < r.Height; y++ )
			for ( int x = 0; x < r.Width; x++ )
			{
				var p = Px( r, x, y );
				var o = (y * r.Width + x) * 4;
				rgba[o] = (byte)MathF.Round( Space.LinearToSrgb( Math.Clamp( p.r, 0, 1 ) ) * 255 );
				rgba[o + 1] = (byte)MathF.Round( Space.LinearToSrgb( Math.Clamp( p.g, 0, 1 ) ) * 255 );
				rgba[o + 2] = (byte)MathF.Round( Space.LinearToSrgb( Math.Clamp( p.b, 0, 1 ) ) * 255 );
				rgba[o + 3] = 255;
			}
		File.WriteAllBytes( path, FrameSuite.Png( rgba, r.Width, r.Height ) );
	}

	// ---------------------------------------------------------------------------------------------------------------

	/// <summary>A camera at the origin looking along (yaw degrees to the right of -Z, elevation degrees up), with a narrow field of view.</summary>
	static (float[] camera, float[] proj, NVec dir) Look( float yaw, float elevation, float fov = 10 )
	{
		var y = yaw * MathF.PI / 180; var e = elevation * MathF.PI / 180;
		var dir = new NVec( MathF.Sin( y ) * MathF.Cos( e ), MathF.Sin( e ), -MathF.Cos( y ) * MathF.Cos( e ) );
		return (FrameBuilders.LookAt( (0, 0, 0), (dir.X, dir.Y, dir.Z) ), FrameBuilders.Perspective( fov, (float)W / H, 0.1f, 100 ), dir);
	}

	static FrameData SkyFrame( float yaw, float elevation, EnvironmentData env, SkyData sky, float fov = 10, params LightData[] lights )
	{
		var (camera, proj, _) = Look( yaw, elevation, fov );
		var f = FrameBuilders.Frame( W, H, camera, proj, clear: new[] { 0f, 0, 0, 1 } );
		f.Env = env;
		if ( sky is not null ) f.Skies.Add( sky );
		f.Lights.AddRange( lights );
		// A speck of geometry behind the camera: an empty world draws no sky.
		f.Materials.Add( FrameBuilders.Material( 90, 1, 1, 1, unshaded: true ) );
		f.Meshes.Add( FrameBuilders.Box( 90, 0.1f, 0.1f, 0.1f ) );
		f.Instances.Add( FrameBuilders.Instance( 90, 90, FrameBuilders.Xform( 0, -50, 0 ), 90 ) );
		f.Visible = new[] { 90 };
		return f;
	}

	static MaterialData ProceduralMaterial( Action<Dictionary<string, object>> set = null )
	{
		var m = new MaterialData { Id = 1, Valid = true, Code = "shader_type sky; uniform vec4 sky_top_color : source_color;" };
		set?.Invoke( m.Params );
		return m;
	}

	static MaterialData PhysicalMaterial( Action<Dictionary<string, object>> set = null )
	{
		var m = new MaterialData { Id = 2, Valid = true, Code = "shader_type sky; uniform float rayleigh;" };
		set?.Invoke( m.Params );
		return m;
	}

	static EnvironmentData SkyEnv( int sky, float energy = 1, float[] basis = null ) => new() { Bg = FrameEnums.BgSky, Sky = sky, BgEnergy = energy, Color = new[] { 0.9f, 0.1f, 0.9f, 1f }, SkyBasis = basis ?? new float[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 } };

	/// <summary>A directional light whose sun is in <paramref name="toward"/> (the direction from the origin to the sun).</summary>
	static LightData Sun( int id, NVec toward, float energy = 1, float[] color = null, float size = 1, int skyMode = FrameEnums.SkyLightAndSky )
	{
		var z = NVec.Normalize( toward );
		var x = NVec.Normalize( NVec.Cross( MathF.Abs( z.Y ) > 0.99f ? NVec.UnitX : NVec.UnitY, z ) );
		var y = NVec.Cross( z, x );
		return new LightData { Id = id, Type = FrameEnums.LightDirectional, Xform = new[] { x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 10, 0, 1 }, Color = color ?? new[] { 1f, 1f, 1f, 1f }, Energy = energy, Size = size, SkyMode = skyMode };
	}

	static IReadOnlyList<SkySun> Suns( params (NVec toward, float energy, float[] color, float size)[] suns )
		=> suns.Select( s => new SkySun( NVec.Normalize( s.toward ), new NVec( L( s.color[0] ), L( s.color[1] ), L( s.color[2] ) ), s.energy, s.size * MathF.PI / 180 ) ).ToArray();

	void Cleanup( params int[] skies ) => renderer.Free( new FreedData { Skies = skies } );

	// ---------------------------------------------------------------------------------------------------------------

	void Backgrounds()
	{
		var camera = FrameBuilders.LookAt( (0, 0, 0), (0, 0, -1) );
		var proj = FrameBuilders.Perspective( 40, (float)W / H, 0.1f, 100 );
		FrameData Frame( EnvironmentData env, bool transparent = false, float[] clear = null )
		{
			var f = FrameBuilders.Frame( W, H, camera, proj, clear: clear ?? new[] { 0.6f, 0.5f, 0.4f, 1f } );
			f.Env = env;
			f.Transparent = transparent;
			// A small unshaded box so that alpha of covered pixels can be compared with the background's.
			f.Materials.Add( FrameBuilders.Material( 1, 1, 1, 1, unshaded: true ) );
			f.Meshes.Add( FrameBuilders.Box( 10, 1, 1, 1 ) );
			f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, 0, -3 ), 1 ) );
			f.Visible = new[] { 1 };
			return f;
		}

		var r = Settle( Frame( new EnvironmentData { Bg = FrameEnums.BgColor, Color = new[] { 0.2f, 0.3f, 0.4f, 1f } } ) );
		var corner = Mean( r, 4, 4 );
		Check( "colour background shows the colour", Close( corner, L( 0.2f ), L( 0.3f ), L( 0.4f ), 0.01f ) && corner.a > 0.99f, Fmt( corner ) );
		var box = Mean( r, W / 2, H / 2 );
		Check( "geometry is opaque over it", box.a > 0.99f && Close( box, 1, 1, 1, 0.02f ), Fmt( box ) );

		r = Settle( Frame( new EnvironmentData { Bg = FrameEnums.BgColor, Color = new[] { 0.2f, 0.3f, 0.4f, 1f }, BgEnergy = 0.5f } ) );
		corner = Mean( r, 4, 4 );
		Check( "background energy 0.5 halves the linear colour", Close( corner, L( 0.2f ) * 0.5f, L( 0.3f ) * 0.5f, L( 0.4f ) * 0.5f, 0.01f ), Fmt( corner ) );

		r = Settle( Frame( new EnvironmentData { Bg = FrameEnums.BgColor, Color = new[] { 0.2f, 0.3f, 0.4f, 1f }, BgEnergy = 12f } ) );
		corner = Mean( r, 4, 4 );
		Check( "background energy 12 is HDR, not clamped", Close( corner, L( 0.2f ) * 12, L( 0.3f ) * 12, L( 0.4f ) * 12, 0.06f ) && corner.b > 1, Fmt( corner ) );

		r = Settle( Frame( new EnvironmentData { Bg = FrameEnums.BgClearColor, Color = new[] { 0.7f, 0.2f, 0.1f, 1f } } ) );
		corner = Mean( r, 4, 4 );
		Check( "clear colour mode shows the environment's colour", Close( corner, L( 0.7f ), L( 0.2f ), L( 0.1f ), 0.01f ), Fmt( corner ) );

		r = Settle( Frame( null ) );
		corner = Mean( r, 4, 4 );
		Check( "no environment: the frame's clear colour", Close( corner, L( 0.6f ), L( 0.5f ), L( 0.4f ), 0.01f ), Fmt( corner ) );

		r = Settle( Frame( new EnvironmentData { Bg = FrameEnums.BgColor, Color = new[] { 0.2f, 0.3f, 0.4f, 1f } }, transparent: true ) );
		corner = Mean( r, 4, 4 );
		box = Mean( r, W / 2, H / 2 );
		Check( "transparent target: the background has alpha 0", corner.a < 0.01f, Fmt( corner ) );
		Check( "transparent target: geometry keeps alpha 1", box.a > 0.99f && Close( box, 1, 1, 1, 0.02f ), Fmt( box ) );

		foreach ( var (name, bg) in new[] { ("canvas", FrameEnums.BgCanvas), ("keep", FrameEnums.BgKeep) } )
		{
			r = Settle( Frame( new EnvironmentData { Bg = bg, Color = new[] { 0.2f, 0.3f, 0.4f, 1f } } ) );
			corner = Mean( r, 4, 4 );
			box = Mean( r, W / 2, H / 2 );
			Check( $"{name} background: alpha 0 around the geometry, alpha 1 on it", corner.a < 0.01f && box.a > 0.99f, $"{Fmt( corner )} / {Fmt( box )}" );
		}

		// A sky material that is no sky the renderer knows (a custom sky shader) shows the background colour.
		var unknown = new SkyData { Id = 77, Version = 1, Material = new MaterialData { Id = 77, Valid = true, Code = "shader_type sky; void sky() { COLOR = vec3(1.0, 0.0, 0.0); }" } };
		var f2 = Frame( new EnvironmentData { Bg = FrameEnums.BgSky, Sky = 77, Color = new[] { 0.2f, 0.3f, 0.4f, 1f } } );
		f2.Skies.Add( unknown );
		r = Settle( f2 );
		corner = Mean( r, 4, 4 );
		Check( "a sky shader that is not recognised draws as the background colour", Close( corner, L( 0.2f ), L( 0.3f ), L( 0.4f ), 0.01f ), Fmt( corner ) );
		Cleanup( 77 );
		renderer.Free( new FreedData { Instances = new[] { 1 }, Meshes = new[] { 10 }, Materials = new[] { 1 } } );
	}

	// ---------------------------------------------------------------------------------------------------------------

	void ProceduralSky()
	{
		var material = ProceduralMaterial();
		var desc = SkyDescription.From( material );
		var none = Suns();
		Check( "recognised as a procedural sky", desc.Kind == SkyKind.Procedural, desc.Kind.ToString() );

		// Fixed expectations from the material's defaults, independent of the model: straight up is the top colour, the
		// horizon the horizon colour, straight down the ground bottom colour.
		var sky = new SkyData { Id = 5, Version = 1, Material = material };
		NVec Top() => new( L( 0.385f ), L( 0.454f ), L( 0.55f ) );
		var up = Settle( SkyFrame( 0, 80, SkyEnv( 5 ), sky ) );
		var upPx = Mean( up, W / 2, H / 2 );
		var expectedUp = SkyModel.Evaluate( desc, none, NVec.Normalize( new NVec( 0, MathF.Sin( 80 * MathF.PI / 180 ), -MathF.Cos( 80 * MathF.PI / 180 ) ) ) );
		Check( "looking 80 degrees up matches the model", Close( upPx, expectedUp ), $"{Fmt( upPx )} expected {Fmt( expectedUp )}" );
		Check( "looking up the sky is about the top colour", Close( upPx, Top(), 0.25f, 0.02f ), $"{Fmt( upPx )} top {Fmt( Top() )}" );

		var down = Mean( Settle( SkyFrame( 0, -80, SkyEnv( 5 ), sky ) ), W / 2, H / 2 );
		var ground = new NVec( L( 0.2f ), L( 0.169f ), L( 0.133f ) );
		Check( "looking 80 degrees down: the ground, about the ground bottom colour", Close( down, ground, 0.25f, 0.02f ) && down.b < upPx.b, $"{Fmt( down )} bottom {Fmt( ground )}" );

		foreach ( var elevation in new[] { 60f, 30f, 10f, 3f, -3f, -10f, -45f } )
		{
			var (_, _, dir) = Look( 0, elevation );
			var r = Settle( SkyFrame( 0, elevation, SkyEnv( 5 ), sky ) );
			var px = Mean( r, W / 2, H / 2 );
			var e = SkyModel.Evaluate( desc, none, dir );
			Check( $"elevation {elevation} degrees matches the model", Close( px, e ), $"{Fmt( px )} expected {Fmt( e )}" );
		}

		// A gradient: the image looking at the horizon darkens upwards (the top colour is darker than the horizon colour) and the
		// ground below the horizon is darker again, in a column through the middle.
		var wide = Settle( SkyFrame( 0, 0, SkyEnv( 5 ), sky, fov: 90 ), "env-sky-procedural.png" );
		float Lum( (float r, float g, float b, float a) c ) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;
		var rows = new[] { 5, 30, 60, 90, 115 };
		var lum = rows.Select( y => Lum( Mean( wide, W / 2, y ) ) ).ToArray();
		var rising = true;
		for ( int i = 1; i < lum.Length; i++ ) rising &= lum[i] > lum[i - 1];
		Check( "above the horizon the sky brightens from the zenith to the horizon", rising, string.Join( " < ", lum.Select( v => v.ToString( "F3" ) ) ) );
		var below = Lum( Mean( wide, W / 2, H - 6 ) );
		Check( "below the horizon the ground is darker than the horizon", below < lum[^1] * 0.5f, $"ground {below:F3}, horizon {lum[^1]:F3}" );

		// Energy and exposure scale the radiance.
		var r2 = Settle( SkyFrame( 0, 30, SkyEnv( 5, energy: 2.5f ), sky ) );
		var (_, _, d30) = Look( 0, 30 );
		var e30 = SkyModel.Evaluate( desc, none, d30 ) * 2.5f;
		var p30 = Mean( r2, W / 2, H / 2 );
		Check( "background energy 2.5 scales the sky", Close( p30, e30 ), $"{Fmt( p30 )} expected {Fmt( e30 )}" );

		var exposed = new SkyData { Id = 5, Version = 2, Material = ProceduralMaterial( p => p["exposure"] = 3f ) };
		r2 = Settle( SkyFrame( 0, 30, SkyEnv( 5 ), exposed ) );
		p30 = Mean( r2, W / 2, H / 2 );
		var e30x = SkyModel.Evaluate( desc, none, d30 ) * 3f;
		Check( "the material's exposure 3 scales the sky", Close( p30, e30x ), $"{Fmt( p30 )} expected {Fmt( e30x )}" );

		// Custom colours and curves, a new version of the same sky id.
		var custom = ProceduralMaterial( p =>
		{
			p["sky_top_color"] = new[] { 1f, 0f, 0f, 1f };
			p["sky_horizon_color"] = new[] { 0f, 1f, 0f, 1f };
			p["ground_bottom_color"] = new[] { 0f, 0f, 1f, 1f };
			p["ground_horizon_color"] = new[] { 1f, 1f, 0f, 1f };
			p["inv_sky_curve"] = 1.5f;
			p["inv_ground_curve"] = 2f;
		} );
		var customDesc = SkyDescription.From( custom );
		var customSky = new SkyData { Id = 5, Version = 3, Material = custom };
		foreach ( var elevation in new[] { 70f, 25f, -20f, -70f } )
		{
			var (_, _, dir) = Look( 0, elevation );
			var px = Mean( Settle( SkyFrame( 0, elevation, SkyEnv( 5 ), customSky ) ), W / 2, H / 2 );
			var e = SkyModel.Evaluate( customDesc, none, dir );
			Check( $"custom colours and curves, elevation {elevation}", Close( px, e ), $"{Fmt( px )} expected {Fmt( e )}" );
		}

		var topRed = Mean( Settle( SkyFrame( 0, 88, SkyEnv( 5 ), customSky ) ), W / 2, H / 2 );
		Check( "custom sky: straight up is the (red) top colour, so the new version replaced the old", topRed.r > 0.85f && topRed.g < 0.1f && topRed.b < 0.1f, Fmt( topRed ) );

		// A sky cover texture is added on top (pre multiplied by its alpha).
		var cover = new TextureData { Id = 600, Version = 1, Type = "2d", Width = 4, Height = 4, Format = "rgba8", Srgb = true, Mipmaps = 1, Data = Enumerable.Repeat( new byte[] { 255, 255, 255, 255 }, 16 ).SelectMany( b => b ).ToArray() };
		var coverMaterial = ProceduralMaterial( p => p["sky_cover_modulate"] = new[] { 0f, 1f, 0f, 0.5f } );
		coverMaterial.Textures["sky_cover"] = new TextureRef { Id = 600, Srgb = true };
		var coverDesc = SkyDescription.From( coverMaterial );
		var coverSky = new SkyData { Id = 5, Version = 4, Material = coverMaterial };
		var fc = SkyFrame( 0, 40, SkyEnv( 5 ), coverSky );
		fc.Textures.Add( cover );
		var pc = Mean( Settle( fc ), W / 2, H / 2 );
		var (_, _, d40) = Look( 0, 40 );
		var ec = SkyModel.Evaluate( desc, none, d40 ) + new NVec( 0, 0.5f, 0 );
		Check( "sky cover adds its modulated colour times alpha", Close( pc, ec ), $"{Fmt( pc )} expected {Fmt( ec )} (without the cover {Fmt( SkyModel.Evaluate( desc, none, d40 ) )})" );
		renderer.Free( new FreedData { Textures = new[] { 600 } } );

		// A transparent target draws no sky.
		var tf = SkyFrame( 0, 30, SkyEnv( 5 ), sky );
		tf.Transparent = true;
		var tp = Mean( Settle( tf ), W / 2, H / 2 );
		Check( "transparent target: no sky, alpha 0", tp.a < 0.01f, Fmt( tp ) );
		Cleanup( 5 );
	}

	// ---------------------------------------------------------------------------------------------------------------

	void SunDiscs()
	{
		var desc = SkyDescription.From( ProceduralMaterial() );
		var sky = new SkyData { Id = 6, Version = 1, Material = ProceduralMaterial() };
		var toward = new NVec( 0.4f, 0.5f, -0.7f );
		var (sy, se) = ToYawElevation( toward );
		var energy = 3f;
		var color = new[] { 1f, 0.8f, 0.5f, 1f };
		var light = Sun( 1, toward, energy, color, size: 4 );
		var suns = Suns( (toward, energy, color, 4) );

		var f = SkyFrame( sy, se, SkyEnv( 6 ), sky, fov: 10, light );
		var r = Settle( f, "env-sky-sun.png" );
		var px = Mean( r, W / 2, H / 2 );
		var expected = new NVec( L( color[0] ), L( color[1] ), L( color[2] ) ) * energy;
		Check( "looking at the sun: its colour times its energy", Close( px, expected, 0.03f, 0.02f ), $"{Fmt( px )} expected {Fmt( expected )}" );

		var away = Mean( Settle( SkyFrame( sy + 40, se, SkyEnv( 6 ), sky, fov: 10, light ) ), W / 2, H / 2 );
		var (_, _, awayDir) = Look( sy + 40, se );
		var awayExpected = SkyModel.Evaluate( desc, suns, awayDir );
		Check( "40 degrees away from the sun the sky matches the model (halo included)", Close( away, awayExpected ), $"{Fmt( away )} expected {Fmt( awayExpected )}" );

		// The halo between the disc (4 degrees) and sun_angle_max (cos 0.877 = 28.7 degrees).
		foreach ( var offset in new[] { 6f, 12f, 20f } )
		{
			var halo = Mean( Settle( SkyFrame( sy + offset, se, SkyEnv( 6 ), sky, fov: 6, light ) ), W / 2, H / 2 );
			var (_, _, haloDir) = Look( sy + offset, se );
			var haloExpected = SkyModel.Evaluate( desc, suns, haloDir );
			Check( $"halo, yaw {offset} degrees from the sun's", Close( halo, haloExpected, 0.08f, 0.02f ), $"{Fmt( halo )} expected {Fmt( haloExpected )}" );
		}

		var lightOnly = Mean( Settle( SkyFrame( sy, se, SkyEnv( 6 ), sky, fov: 10, Sun( 1, toward, energy, color, 4, FrameEnums.SkyLightOnly ) ) ), W / 2, H / 2 );
		var plain = SkyModel.Evaluate( desc, Suns(), Look( sy, se ).dir );
		Check( "a light of sky mode 'light only' is not in the sky", Close( lightOnly, plain ), $"{Fmt( lightOnly )} expected {Fmt( plain )}" );

		var skyOnly = Mean( Settle( SkyFrame( sy, se, SkyEnv( 6 ), sky, fov: 10, Sun( 1, toward, energy, color, 4, FrameEnums.SkySkyOnly ) ) ), W / 2, H / 2 );
		Check( "a light of sky mode 'sky only' is in the sky", Close( skyOnly, expected, 0.03f, 0.02f ), $"{Fmt( skyOnly )} expected {Fmt( expected )}" );

		// Two suns: both discs draw.
		var toward2 = new NVec( -0.6f, 0.4f, -0.5f );
		var (sy2, se2) = ToYawElevation( toward2 );
		var color2 = new[] { 0.2f, 0.4f, 1f, 1f };
		var two = SkyFrame( sy2, se2, SkyEnv( 6 ), sky, fov: 10, light, Sun( 2, toward2, 2, color2, 4 ) );
		var p2 = Mean( Settle( two ), W / 2, H / 2 );
		var e2 = new NVec( L( color2[0] ), L( color2[1] ), L( color2[2] ) ) * 2;
		Check( "a second sun draws its own disc", Close( p2, e2, 0.03f, 0.02f ), $"{Fmt( p2 )} expected {Fmt( e2 )}" );
		Cleanup( 6 );
	}

	static (float yaw, float elevation) ToYawElevation( NVec d )
	{
		d = NVec.Normalize( d );
		return (MathF.Atan2( d.X, -d.Z ) * 180 / MathF.PI, MathF.Asin( d.Y ) * 180 / MathF.PI);
	}

	// ---------------------------------------------------------------------------------------------------------------

	void PhysicalSky()
	{
		var material = PhysicalMaterial();
		var desc = SkyDescription.From( material );
		var sky = new SkyData { Id = 7, Version = 1, Material = material };
		Check( "recognised as a physical sky", desc.Kind == SkyKind.Physical, desc.Kind.ToString() );

		var toward = new NVec( 0.5f, 0.45f, -0.6f );
		var (sy, se) = ToYawElevation( toward );
		var sunColor = new[] { 1f, 0.95f, 0.85f, 1f };
		var light = Sun( 1, toward, 1.5f, sunColor, size: 0.5f );
		var suns = Suns( (toward, 1.5f, sunColor, 0.5f) );

		foreach ( var (yaw, elevation) in new[] { (sy, se), (sy + 25, 35f), (sy + 120, 60f), (sy + 180, 5f), (sy - 60, 15f), (sy, 85f) } )
		{
			var (_, _, dir) = Look( yaw, elevation );
			var r = Settle( SkyFrame( yaw, elevation, SkyEnv( 7 ), sky, 10, light ) );
			var px = Mean( r, W / 2, H / 2 );
			var e = SkyModel.Evaluate( desc, suns, dir );
			Check( $"physical sky, yaw {yaw:F0} elevation {elevation:F0}", Close( px, e, 0.06f, 0.01f ), $"{Fmt( px )} expected {Fmt( e )}" );
		}

		var wide = Settle( SkyFrame( sy, 20, SkyEnv( 7 ), sky, 90, light ), "env-sky-physical.png" );
		var blue = Mean( wide, 8, 20, 3 );
		Check( "the physical sky is bluer than red away from the sun", blue.b > blue.r, Fmt( blue ) );

		// Customised: more mie and a higher turbidity change the result; a new version is picked up.
		var custom = PhysicalMaterial( p => { p["rayleigh"] = 4f; p["mie"] = 0.05f; p["turbidity"] = 30f; p["exposure"] = 2f; p["rayleigh_color"] = new[] { 0.6f, 0.4f, 0.3f, 1f }; } );
		var customDesc = SkyDescription.From( custom );
		var (_, _, dir2) = Look( sy + 25, 35 );
		var px2 = Mean( Settle( SkyFrame( sy + 25, 35, SkyEnv( 7 ), new SkyData { Id = 7, Version = 2, Material = custom }, 10, light ) ), W / 2, H / 2 );
		var e2 = SkyModel.Evaluate( customDesc, suns, dir2 );
		var e1 = SkyModel.Evaluate( desc, suns, dir2 );
		Check( "customised physical sky matches the model", Close( px2, e2, 0.06f, 0.01f ), $"{Fmt( px2 )} expected {Fmt( e2 )}" );
		Check( "customised physical sky differs from the default", MathF.Abs( e2.X - e1.X ) + MathF.Abs( e2.Y - e1.Y ) > 0.05f, $"default {Fmt( e1 )}" );

		// No sun: the physical sky has no night sky here and is black.
		var night = Mean( Settle( SkyFrame( 0, 30, SkyEnv( 7 ), new SkyData { Id = 7, Version = 3, Material = material } ) ), W / 2, H / 2 );
		Check( "no sun: black", Close( night, 0, 0, 0, 0.005f ), Fmt( night ) );
		Cleanup( 7 );
	}

	// ---------------------------------------------------------------------------------------------------------------

	void PanoramaSky()
	{
		var palette = new (byte r, byte g, byte b)[] { (255, 0, 0), (0, 255, 0), (0, 0, 255), (255, 255, 0), (0, 255, 255), (255, 0, 255), (128, 128, 128), (255, 128, 0) };
		const int pw = 64, ph = 32;
		var bytes = new byte[pw * ph * 4];
		for ( int y = 0; y < ph; y++ )
			for ( int x = 0; x < pw; x++ )
			{
				var c = palette[x / 8];
				var o = (y * pw + x) * 4;
				bytes[o] = c.r; bytes[o + 1] = c.g; bytes[o + 2] = c.b; bytes[o + 3] = 255;
			}

		var texture = new TextureData { Id = 700, Version = 1, Type = "2d", Width = pw, Height = ph, Format = "rgba8", Srgb = true, Mipmaps = 1, Data = bytes };
		var material = new MaterialData { Id = 3, Valid = true, Code = "shader_type sky; uniform sampler2D source_panorama : source_color;" };
		material.Textures["source_panorama"] = new TextureRef { Id = 700, Srgb = true };
		var sky = new SkyData { Id = 8, Version = 1, Material = material };
		Check( "recognised as a panorama sky", SkyDescription.From( material ).Kind == SkyKind.Panorama, SkyDescription.From( material ).Kind.ToString() );

		NVec Band( int k ) => new( L( palette[k].r / 255f ), L( palette[k].g / 255f ), L( palette[k].b / 255f ) );
		var failuresBefore = failures.Count;
		var seen = new List<string>();
		for ( int k = 0; k < 8; k++ )
		{
			// Looking (k + 0.5) * 45 degrees to the right of straight ahead: u = (k + 0.5) / 8, band k (u grows to the right, the seam is ahead).
			var f = SkyFrame( (k + 0.5f) * 45, 0, SkyEnv( 8 ), sky );
			if ( k == 0 ) f.Textures.Add( texture );
			var px = Mean( Settle( f, k == 0 ? "env-sky-panorama.png" : null ), W / 2, H / 2 );
			var ok = Close( px, Band( k ), 0, 0.02f );
			seen.Add( $"{k}:{(ok ? "ok" : Fmt( px ))}" );
		}

		Check( "panorama bands by yaw: u grows to the right, seam straight ahead, sRGB decoded", failures.Count == failuresBefore && seen.All( s => s.EndsWith( "ok" ) ), string.Join( " ", seen ) );

		// The uniform of PanoramaSkyMaterial's shader has two hints, `source_color, hint_default_black`. The engine sends every hint
		// of a texture uniform (and the flag), so the panorama is sRGB when the hints say so even if the flag does not: with the
		// hints alone it decodes as sRGB, with neither it is read as linear data (128 reads 0.5, not 0.216).
		var hinted = new TextureData { Id = 702, Version = 1, Type = "2d", Width = pw, Height = ph, Format = "rgba8", Srgb = false, Mipmaps = 1, Data = bytes };
		var hintedMaterial = new MaterialData { Id = 15, Valid = true, Code = "shader_type sky; uniform sampler2D source_panorama : source_color, hint_default_black;" };
		hintedMaterial.Textures["source_panorama"] = new TextureRef { Id = 702, Srgb = false };
		hintedMaterial.Hints["source_panorama"] = "source_color,hint_default_black";
		var hintedFrame = SkyFrame( 6.5f * 45, 0, SkyEnv( 19 ), new SkyData { Id = 19, Version = 1, Material = hintedMaterial } );
		hintedFrame.Textures.Add( hinted );
		var grey = Mean( Settle( hintedFrame ), W / 2, H / 2 );
		Check( "a panorama whose uniform has source_color and hint_default_black is decoded as sRGB (128 reads linear 0.216)", Close( grey, Band( 6 ), 0, 0.02f ), $"{Fmt( grey )} expected {Fmt( Band( 6 ) )}" );

		var linear = new TextureData { Id = 703, Version = 1, Type = "2d", Width = pw, Height = ph, Format = "rgba8", Srgb = false, Mipmaps = 1, Data = bytes };
		var linearMaterial = new MaterialData { Id = 17, Valid = true, Code = "shader_type sky; uniform sampler2D source_panorama : hint_default_black;" };
		linearMaterial.Textures["source_panorama"] = new TextureRef { Id = 703, Srgb = false };
		linearMaterial.Hints["source_panorama"] = "hint_default_black";
		var linearFrame = SkyFrame( 6.5f * 45, 0, SkyEnv( 31 ), new SkyData { Id = 31, Version = 1, Material = linearMaterial } );
		linearFrame.Textures.Add( linear );
		var raw = Mean( Settle( linearFrame ), W / 2, H / 2 );
		var rawBand = new NVec( palette[6].r / 255f, palette[6].g / 255f, palette[6].b / 255f );
		Check( "a panorama without source_color is read as linear data (128 reads 0.5)", Close( raw, rawBand, 0, 0.02f ), $"{Fmt( raw )} expected {Fmt( rawBand )}" );

		// Elevation: the bands are vertical, so looking up or down does not change the colour of the band in the middle.
		var tilted = Mean( Settle( SkyFrame( 22.5f, 40, SkyEnv( 8 ), sky ) ), W / 2, H / 2 );
		Check( "elevated view of band 0 is still band 0", Close( tilted, Band( 0 ), 0, 0.03f ), Fmt( tilted ) );

		// The sky's rotation: a basis that takes the world's forward to the sky's left. eye_sky = B * direction, with B the 3x3 of
		// the environment (column-major), here a rotation of 90 degrees about +Y. Looking 22.5 degrees right: the sky direction is
		// (-cos 22.5, 0, -sin 22.5), u = atan2(x, -z) / 2 pi = atan2(-0.924, 0.383) / 2 pi = -0.1875 = 0.8125: band 6.
		var rotated = new float[] { 0, 0, -1, 0, 1, 0, 1, 0, 0 };
		var rp = Mean( Settle( SkyFrame( 22.5f, 0, SkyEnv( 8, basis: rotated ), sky ) ), W / 2, H / 2 );
		Check( "sky rotation (90 degrees about Y) turns the panorama: band 6 where band 0 was", Close( rp, Band( 6 ), 0, 0.02f ), $"{Fmt( rp )} expected {Fmt( Band( 6 ) )}" );
		var rp2 = Mean( Settle( SkyFrame( 22.5f + 90, 0, SkyEnv( 8, basis: rotated ), sky ) ), W / 2, H / 2 );
		Check( "sky rotation: turning right by 90 degrees moves two bands on (6 -> 0 across the seam)", Close( rp2, Band( 0 ), 0, 0.02f ), $"{Fmt( rp2 )} expected {Fmt( Band( 0 ) )}" );

		// Energy scales it; an HDR (rgba16f) panorama keeps values above 1 and is not sRGB decoded.
		var hdr = new byte[pw * ph * 8];
		for ( int i = 0; i < pw * ph; i++ )
		{
			BitConverter.TryWriteBytes( hdr.AsSpan( i * 8 ), (Half)4f );
			BitConverter.TryWriteBytes( hdr.AsSpan( i * 8 + 2 ), (Half)2f );
			BitConverter.TryWriteBytes( hdr.AsSpan( i * 8 + 4 ), (Half)0.5f );
			BitConverter.TryWriteBytes( hdr.AsSpan( i * 8 + 6 ), (Half)1f );
		}

		var hdrMaterial = new MaterialData { Id = 4, Valid = true, Code = "shader_type sky; uniform sampler2D source_panorama : source_color;", Params = { ["exposure"] = 1.5f } };
		hdrMaterial.Textures["source_panorama"] = new TextureRef { Id = 701, Srgb = true };
		var hf = SkyFrame( 30, 10, SkyEnv( 9, energy: 2 ), new SkyData { Id = 9, Version = 1, Material = hdrMaterial } );
		hf.Textures.Add( new TextureData { Id = 701, Version = 1, Type = "2d", Width = pw, Height = ph, Format = "rgba16f", Srgb = false, Mipmaps = 1, Data = hdr } );
		var hp = Mean( Settle( hf ), W / 2, H / 2 );
		Check( "HDR panorama times exposure 1.5 times energy 2", Close( hp, 12, 6, 1.5f, 0.03f ), Fmt( hp ) );

		// Replacing the texture under its id (a new version) shows the new image.
		var green = new byte[pw * ph * 4];
		for ( int i = 0; i < pw * ph; i++ ) { green[i * 4 + 1] = 255; green[i * 4 + 3] = 255; }
		var f3 = SkyFrame( 22.5f, 0, SkyEnv( 8 ), sky );
		f3.Textures.Add( new TextureData { Id = 700, Version = 2, Type = "2d", Width = pw, Height = ph, Format = "rgba8", Srgb = true, Mipmaps = 1, Data = green } );
		var gp = Mean( Settle( f3 ), W / 2, H / 2 );
		Check( "a new version of the panorama texture replaces the image", Close( gp, 0, 1, 0, 0.02f ), Fmt( gp ) );
		renderer.Free( new FreedData { Skies = new[] { 8, 9 }, Textures = new[] { 700, 701 } } );
	}

	// ---------------------------------------------------------------------------------------------------------------

	/// <summary>A lit white floor seen from above: its radiance is the flat ambient light.</summary>
	FrameData FloorFrame( EnvironmentData env, SkyData sky = null, bool transparent = false )
	{
		var camera = FrameBuilders.LookAt( (0, 6, 0.01f), (0, 0, 0) );
		var proj = FrameBuilders.Perspective( 30, (float)W / H, 0.1f, 100 );
		var f = FrameBuilders.Frame( W, H, camera, proj, clear: new[] { 0f, 0, 0, 1 } );
		f.Materials.Add( FrameBuilders.Material( 1, 1, 1, 1 ) );
		f.Meshes.Add( FrameBuilders.Box( 10, 30, 0.1f, 30 ) );
		f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, -0.05f, 0 ), 1 ) );
		f.Visible = new[] { 1 };
		f.Env = env;
		f.Transparent = transparent;
		if ( sky is not null ) f.Skies.Add( sky );
		return f;
	}

	void FreeFloor() => renderer.Free( new FreedData { Instances = new[] { 1 }, Meshes = new[] { 10 }, Materials = new[] { 1 } } );

	void Ambient()
	{
		var material = ProceduralMaterial();
		var desc = SkyDescription.From( material );
		var sky = new SkyData { Id = 10, Version = 1, Material = material };
		// A white floor faces up: it receives the cosine weighted irradiance of the upper hemisphere (Godot's directional sky ambient).
		var average = UpIrradiance( desc, Suns() );
		var brightness = (average.X + average.Y + average.Z) / 3;
		Check( "the default sky has a mean radiance worth testing", brightness > 0.1f && brightness < 0.8f, Fmt( average ) );

		EnvironmentData Env( int source, float energy = 1, float contribution = 1, float[] color = null, float bgEnergy = 1, int bg = FrameEnums.BgSky ) => new()
		{
			Bg = bg, Sky = 10, BgEnergy = bgEnergy, Color = new[] { 0.5f, 0.25f, 0.1f, 1f }, AmbientSource = source, AmbientColor = color ?? new[] { 1f, 1f, 1f, 1f }, AmbientEnergy = energy, AmbientSkyContribution = contribution,
		};

		var r = Settle( FloorFrame( Env( FrameEnums.AmbientSky ), sky ), "env-ambient-sky.png" );
		var px = Mean( r, W / 2, H / 2, 3 );
		Check( "ambient from the sky: a white floor reads the cosine weighted radiance of the upper hemisphere", Close( px, average, 0.1f, 0.02f ), $"{Fmt( px )} expected {Fmt( average )}" );

		r = Settle( FloorFrame( Env( FrameEnums.AmbientSky, bgEnergy: 2 ), sky ) );
		px = Mean( r, W / 2, H / 2, 3 );
		Check( "ambient from the sky scales with the background energy", Close( px, average * 2, 0.1f, 0.03f ), $"{Fmt( px )} expected {Fmt( average * 2 )}" );

		r = Settle( FloorFrame( Env( FrameEnums.AmbientBg ), sky ) );
		px = Mean( r, W / 2, H / 2, 3 );
		Check( "ambient from the background with a sky background is the sky's", Close( px, average, 0.1f, 0.02f ), $"{Fmt( px )} expected {Fmt( average )}" );

		var mixed = average * (0.4f * 0.5f) + new NVec( 0.6f * 0.5f * L( 1 ), 0.6f * 0.5f * L( 1 ), 0.6f * 0.5f * L( 1 ) );
		r = Settle( FloorFrame( Env( FrameEnums.AmbientSky, energy: 0.5f, contribution: 0.4f ), sky ) );
		px = Mean( r, W / 2, H / 2, 3 );
		Check( "sky contribution 0.4: 0.4 of the sky plus 0.6 of the colour, times the ambient energy", Close( px, mixed, 0.1f, 0.02f ), $"{Fmt( px )} expected {Fmt( mixed )}" );

		r = Settle( FloorFrame( Env( FrameEnums.AmbientSky ), sky, transparent: true ) );
		px = Mean( r, W / 2, H / 2, 3 );
		Check( "transparent target: the sky still lights, though it is not drawn", Close( px, average, 0.1f, 0.02f ) && px.a > 0.99f, Fmt( px ) );

		r = Settle( FloorFrame( Env( FrameEnums.AmbientColor, energy: 0.5f, color: new[] { 0.8f, 0.4f, 0.2f, 1f } ), sky ) );
		px = Mean( r, W / 2, H / 2, 3 );
		var colourAmbient = new NVec( L( 0.8f ), L( 0.4f ), L( 0.2f ) ) * 0.5f;
		Check( "ambient colour times its energy (linear)", Close( px, colourAmbient, 0.1f, 0.02f ), $"{Fmt( px )} expected {Fmt( colourAmbient )}" );

		r = Settle( FloorFrame( Env( FrameEnums.AmbientBg, bg: FrameEnums.BgColor, bgEnergy: 0.5f ), sky ) );
		px = Mean( r, W / 2, H / 2, 3 );
		var bgAmbient = new NVec( L( 0.5f ), L( 0.25f ), L( 0.1f ) ) * 0.5f;
		Check( "ambient from a colour background: the colour times the background energy", Close( px, bgAmbient, 0.1f, 0.02f ), $"{Fmt( px )} expected {Fmt( bgAmbient )}" );

		r = Settle( FloorFrame( Env( FrameEnums.AmbientDisabled ), sky ) );
		px = Mean( r, W / 2, H / 2, 3 );
		Check( "ambient disabled: black", Close( px, 0, 0, 0, 0.02f ), Fmt( px ) );

		// A panorama sky: the ambient is the mean of the image over the sphere (solid angle weighted).
		const int pw = 64, ph = 32;
		var data = new byte[pw * ph * 4];
		for ( int y = 0; y < ph; y++ )
			for ( int x = 0; x < pw; x++ )
			{
				var o = (y * pw + x) * 4;
				data[o] = (byte)(y < ph / 2 ? 255 : 0); data[o + 1] = (byte)(y < ph / 2 ? 255 : 0); data[o + 2] = (byte)(y < ph / 2 ? 255 : 0); data[o + 3] = 255;
			}

		var pano = new MaterialData { Id = 11, Valid = true, Code = "shader_type sky; uniform sampler2D source_panorama : source_color;" };
		pano.Textures["source_panorama"] = new TextureRef { Id = 800, Srgb = true };
		var pf = FloorFrame( Env( FrameEnums.AmbientSky ), new SkyData { Id = 10, Version = 2, Material = pano } );
		pf.Textures.Add( new TextureData { Id = 800, Version = 1, Type = "2d", Width = pw, Height = ph, Format = "rgba8", Srgb = true, Mipmaps = 1, Data = data } );
		r = Settle( pf );
		px = Mean( r, W / 2, H / 2, 3 );
		// The upper half of the sphere is white and the lower black: an up facing floor sees white.
		Check( "a panorama sky's ambient: the floor sees the white upper half of the image", Close( px, 1f, 1f, 1f, 0.1f ), Fmt( px ) );
		FreeFloor();
		renderer.Free( new FreedData { Skies = new[] { 10 }, Textures = new[] { 800 } } );
	}


	/// <summary>Cosine weighted mean radiance of the upper hemisphere (what an up facing diffuse surface receives from a sky, over pi).</summary>
	static NVec UpIrradiance( SkyDescription desc, IReadOnlyList<SkySun> suns, int samples = 4096 )
	{
		var sum = NVec.Zero;
		var total = 0f;
		var golden = MathF.PI * (3 - MathF.Sqrt( 5 ));
		for ( int i = 0; i < samples; i++ )
		{
			var y = 1 - (i + 0.5f) / samples;
			var r = MathF.Sqrt( MathF.Max( 0, 1 - y * y ) );
			var phi = golden * i;
			sum += SkyModel.Evaluate( desc, suns, new NVec( MathF.Cos( phi ) * r, y, MathF.Sin( phi ) * r ) ) * y;
			total += y;
		}

		return sum / total;
	}

	/// <summary>A frame of a white sphere (radius 1, centre 1 m up) and, optionally, a metal one (radius 1, 3 m to the side), seen from above.</summary>
	FrameData SphereFrame( EnvironmentData env, SkyData sky, MaterialData sphereMaterial )
	{
		var f = FloorFrame( env, sky );
		f.Instances.Clear();
		f.Materials.Clear();
		f.Materials.Add( sphereMaterial );
		f.Meshes.Add( MaterialBuilders.Sphere( 11, 1 ) );
		f.Instances.Add( FrameBuilders.Instance( 20 + sphereMaterial.Id, 11, FrameBuilders.Xform( 0, 1, 0 ), sphereMaterial.Id ) );
		f.Visible = new[] { 20 + sphereMaterial.Id };
		return f;
	}

	(float r, float g, float b, float a) SphereAt( RenderResult r, float nx, float ny, float nz )
	{
		var camera = FrameBuilders.LookAt( (0, 6, 0.01f), (0, 0, 0) );
		var proj = FrameBuilders.Perspective( 30, (float)W / H, 0.1f, 100 );
		var (px, py, _) = FrameBuilders.ToPixel( camera, proj, W, H, nx, 1 + ny, nz );
		return Mean( r, (int)px, (int)py, 2 );
	}

	/// <summary>An image of two halves: columns in [from, to) of 64 white, the rest black; a panorama sky material.</summary>
	static (MaterialData, TextureData) HalfPanorama( int id, int from, int to )
	{
		const int pw = 64, ph = 32;
		var data = new byte[pw * ph * 4];
		for ( int y = 0; y < ph; y++ )
			for ( int x = 0; x < pw; x++ )
			{
				var o = (y * pw + x) * 4;
				var v = (byte)(x >= from && x < to ? 255 : 0);
				data[o] = v; data[o + 1] = v; data[o + 2] = v; data[o + 3] = 255;
			}

		var m = new MaterialData { Id = id, Valid = true, Code = "shader_type sky; uniform sampler2D source_panorama : source_color;" };
		m.Textures["source_panorama"] = new TextureRef { Id = 800 + id, Srgb = true };
		return (m, new TextureData { Id = 800 + id, Version = 1, Type = "2d", Width = pw, Height = ph, Format = "rgba8", Srgb = true, Mipmaps = 1, Data = data });
	}

	/// <summary>The sky probe: the ambient light depends on the surface's direction, the reflections show the sky, the sources are honoured.</summary>
	void SkyProbeScenes()
	{
		var white = MaterialBuilders.Base( 2, 1, 1, 1 );
		white.Params["roughness"] = 1f;
		EnvironmentData Env( int source = FrameEnums.AmbientSky, int reflection = FrameEnums.ReflectionBg, float[] basis = null, float energy = 1, float bgEnergy = 1, float contribution = 1 ) => new()
		{
			Bg = FrameEnums.BgSky, Sky = 10, BgEnergy = bgEnergy, Color = new[] { 0.5f, 0.25f, 0.1f, 1f }, AmbientSource = source, AmbientColor = new[] { 1f, 1f, 1f, 1f },
			AmbientEnergy = energy, AmbientSkyContribution = contribution, ReflectionSource = reflection, SkyBasis = basis ?? new float[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 },
		};

		// Left half of the panorama white: Godot's left (-X, the camera looks down -Z) is bright, its right dark.
		var (leftMaterial, leftTexture) = HalfPanorama( 10, 0, 32 );
		int version = 0;
		FrameData Pano( EnvironmentData env, (MaterialData, TextureData) p, MaterialData sphere )
		{
			var f = SphereFrame( env, new SkyData { Id = 10, Version = 100 + ++version, Material = p.Item1 }, sphere );
			f.Textures.Add( p.Item2 );
			return f;
		}

		var r = Settle( Pano( Env(), (leftMaterial, leftTexture), white ), "env-probe-left.png" );
		var left = SphereAt( r, -0.7f, 0.7f, 0 );
		var right = SphereAt( r, 0.7f, 0.7f, 0 );
		Check( "sky ambient is directional: a surface leaning to the white left half is bright, to the black right half dark", left.r > 0.7f && right.r < 0.3f, $"left {Fmt( left )}, right {Fmt( right )}" );

		// Front half white (the centre of the image is straight ahead, -Z).
		var (frontMaterial, frontTexture) = HalfPanorama( 11, 16, 48 );
		r = Settle( Pano( Env(), (frontMaterial, frontTexture), white ), "env-probe-front.png" );
		var front = SphereAt( r, 0, 0.7f, -0.7f );
		var back = SphereAt( r, 0, 0.7f, 0.7f );
		Check( "sky ambient is directional: ahead (-Z) is bright, behind dark", front.r > 0.7f && back.r < 0.3f, $"ahead {Fmt( front )}, behind {Fmt( back )}" );

		// The sky's rotation turns the ambient: a quarter turn about the vertical axis moves the white half from -X to +Z or -Z.
		var turned = Settle( Pano( Env( basis: new float[] { 0, 0, -1, 0, 1, 0, 1, 0, 0 } ), (leftMaterial, leftTexture), white ), "env-probe-turned.png" );
		var tl = SphereAt( turned, -0.7f, 0.7f, 0 ); var tr = SphereAt( turned, 0.7f, 0.7f, 0 ); var tf = SphereAt( turned, 0, 0.7f, -0.7f ); var tb = SphereAt( turned, 0, 0.7f, 0.7f );
		Console.WriteLine( $"   turned sky: -X {Fmt( tl )}, +X {Fmt( tr )}, -Z {Fmt( tf )}, +Z {Fmt( tb )}" );
		Check( "a quarter turn of the sky moves the bright side off the X axis", MathF.Abs( tl.r - tr.r ) < 0.1f && MathF.Abs( tf.r - tb.r ) > 0.4f, $"-X {Fmt( tl )}, +X {Fmt( tr )}, -Z {Fmt( tf )}, +Z {Fmt( tb )}" );

		// The drawn sky and the probe turn the same way: the turned sky is black straight ahead (-Z) and white behind (yaw 180), and so is the ambient.
		var turnedBasis = new float[] { 0, 0, -1, 0, 1, 0, 1, 0, 0 };
		var sf = SkyFrame( 0, 0, SkyEnv( 10, basis: turnedBasis ), new SkyData { Id = 10, Version = 100 + version, Material = leftMaterial } );
		sf.Textures.Add( leftTexture );
		var ahead = Mean( Settle( sf ), W / 2, H / 2 );
		var sb = SkyFrame( 180, 0, SkyEnv( 10, basis: turnedBasis ), new SkyData { Id = 10, Version = 100 + version, Material = leftMaterial } );
		sb.Textures.Add( leftTexture );
		var behind = Mean( Settle( sb ), W / 2, H / 2 );
		Check( "the drawn sky and the probe's ambient turn together", ahead.r < 0.3f && behind.r > 0.7f && tf.r < 0.3f && tb.r > 0.7f, $"sky ahead {Fmt( ahead )}, behind {Fmt( behind )}; ambient ahead {tf.r:F2}, behind {tb.r:F2}" );

		// Procedural sky: an up facing point reads the zenith, a down facing one the ground.
		var material = ProceduralMaterial();
		var desc = SkyDescription.From( material );
		var skyData = new SkyData { Id = 10, Version = 5, Material = material };
		var none = Suns();
		var up = SphereFrame( Env(), skyData, white );
		r = Settle( up, "env-probe-proc.png" );
		var top = SphereAt( r, 0, 1, 0 );
		var topWant = UpIrradiance( desc, none );
		Check( "procedural sky: the top of a white sphere reads the upper hemisphere's irradiance", Close( top, topWant, 0.08f, 0.01f ), $"{Fmt( top )} expected {Fmt( topWant )}" );

		// Reflections: a mirror like metal sphere shows the zenith at its top and the horizon at its side.
		var metal = MaterialBuilders.Base( 3, 1, 1, 1 );
		metal.Params["metallic"] = 1f;
		metal.Params["roughness"] = 0.05f;
		r = Settle( SphereFrame( Env( FrameEnums.AmbientDisabled ), skyData, metal ), "env-probe-metal.png" );
		var mTop = SphereAt( r, 0, 1, 0 );

		var zenith = SkyModel.Evaluate( desc, none, NVec.UnitY );
		Check( "metal sphere: its top reflects the zenith of the sky", Close( mTop, zenith, 0.2f, 0.02f ), $"{Fmt( mTop )} expected {Fmt( zenith )}" );
		// A point whose normal leans a little less than 45 degrees reflects the sky above the horizon (the view ray is not vertical).
		var sideN = NVec.Normalize( new NVec( 0.6f, 0.8f, 0 ) );
		var mSide = SphereAt( r, sideN.X, sideN.Y, sideN.Z );
		var view = NVec.Normalize( new NVec( sideN.X, 1 + sideN.Y - 6, sideN.Z - 0.01f ) );
		var bounce = view - 2 * NVec.Dot( view, sideN ) * sideN;
		var sideWant = SkyModel.Evaluate( desc, none, bounce );
		Check( "metal sphere: its side reflects the sky near the horizon ", Close( mSide, sideWant, 0.3f, 0.03f ), $"{Fmt( mSide )} expected about {Fmt( sideWant )} (reflected ray {bounce.X:F2}, {bounce.Y:F2}, {bounce.Z:F2})" );

		// ReflectionSource disabled: the metal reflects nothing, ambient from the sky stays for diffuse surfaces.
		r = Settle( SphereFrame( Env( FrameEnums.AmbientSky, FrameEnums.ReflectionDisabled ), skyData, metal ), "env-probe-metal-off.png" );
		var off = SphereAt( r, 0, 1, 0 );
		Check( "reflection source disabled: the metal sphere reflects nothing", off.r < 0.03f && off.g < 0.03f && off.b < 0.03f, Fmt( off ) );
		r = Settle( SphereFrame( Env( FrameEnums.AmbientSky, FrameEnums.ReflectionDisabled ), skyData, white ), "env-probe-white-off.png" );
		var stillLit = SphereAt( r, 0, 1, 0 );
		Check( "reflection source disabled: the sky still lights a diffuse sphere", Close( stillLit, topWant, 0.08f, 0.01f ), $"{Fmt( stillLit )} expected {Fmt( topWant )}" );

		// Ambient colour source with reflections from the sky: flat colour light plus the metal's reflection.
		r = Settle( SphereFrame( Env( FrameEnums.AmbientColor, FrameEnums.ReflectionSky, energy: 0.5f ), skyData, white ), "env-probe-colour.png" );
		var flat = SphereAt( r, 0, 1, 0 );
		Check( "ambient colour source: the diffuse sphere reads the colour times its energy (the sky's reflection adds a little)", flat.r > 0.45f && flat.r < 0.6f, Fmt( flat ) );

		// Ambient energy scales the sky ambient; the background energy scales it too.
		r = Settle( SphereFrame( Env( energy: 0.5f ), skyData, white ) );
		var half = SphereAt( r, 0, 1, 0 );
		Check( "sky ambient times the ambient energy 0.5", Close( half, topWant * 0.5f, 0.08f, 0.01f ), $"{Fmt( half )} expected {Fmt( topWant * 0.5f )}" );
		r = Settle( SphereFrame( Env( bgEnergy: 2 ), skyData, white ) );
		var two = SphereAt( r, 0, 1, 0 );
		Check( "sky ambient times the background energy 2", Close( two, topWant * 2, 0.08f, 0.02f ), $"{Fmt( two )} expected {Fmt( topWant * 2 )}" );
		r = Settle( SphereFrame( Env( contribution: 0.25f, energy: 1 ), skyData, white ) );
		var mixed = SphereAt( r, 0, 1, 0 );
		var mixWant = topWant * 0.25f + new NVec( 0.75f, 0.75f, 0.75f );
		Check( "sky contribution 0.25: a quarter of the sky plus three quarters of the white ambient colour", Close( mixed, mixWant, 0.08f, 0.02f ), $"{Fmt( mixed )} expected {Fmt( mixWant )}" );

		renderer.Free( new FreedData { Skies = new[] { 10 }, Textures = new[] { 810, 811 }, Instances = new[] { 22, 23 }, Meshes = new[] { 11 }, Materials = new[] { 2, 3 } } );
	}

	// ---------------------------------------------------------------------------------------------------------------

	void Fog()
	{
		// An unshaded white floor seen from 2 m above, looking toward -Z. Where the floor is hit at ground distance d the
		// camera's distance to the point is sqrt(d^2 + 4).
		var camera = FrameBuilders.LookAt( (0, 2, 0), (0, 0, -10) );
		var proj = FrameBuilders.Perspective( 60, (float)W / H, 0.1f, 200 );
		FrameData Scene( EnvironmentData env )
		{
			var f = FrameBuilders.Frame( W, H, camera, proj, clear: new[] { 0f, 0, 0, 1 } );
			f.Materials.Add( FrameBuilders.Material( 1, 1, 1, 1, unshaded: true ) );
			f.Meshes.Add( FrameBuilders.Box( 10, 400, 0.1f, 400 ) );
			f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, -0.05f, 0 ), 1 ) );
			f.Visible = new[] { 1 };
			f.Env = env;
			return f;
		}

		EnvironmentData Env( bool enabled, int mode, float density = 0.05f, float begin = 5, float end = 25, float energy = 1, float[] color = null ) => new()
		{
			Bg = FrameEnums.BgColor, Color = new[] { 0f, 0, 0, 1 }, AmbientSource = FrameEnums.AmbientDisabled,
			FogEnabled = enabled, FogMode = mode, FogDensity = density, FogBegin = begin, FogEnd = end, FogEnergy = energy, FogColor = color ?? new[] { 1f, 0.5f, 0f, 1f },
		};

		(float x, float y) At( float ground ) { var (px, py, _) = FrameBuilders.ToPixel( camera, proj, W, H, 0, 0, -ground ); return (px, py); }
		float Distance( float ground ) => MathF.Sqrt( ground * ground + 4 );
		NVec Blend( float opacity, NVec fog ) => (1 - opacity) * NVec.One + opacity * fog;
		var fogColor = new NVec( L( 1f ), L( 0.5f ), L( 0f ) );

		var off = Settle( Scene( Env( false, FrameEnums.FogExponential ) ) );
		var (nx, ny) = At( 4 );
		var plain = Mean( off, (int)nx, (int)ny, 1 );
		Check( "fog disabled: the unshaded floor is its albedo everywhere", Close( plain, 1, 1, 1, 0.02f ) && Close( Mean( off, (int)At( 30 ).x, (int)At( 30 ).y, 1 ), 1, 1, 1, 0.02f ), Fmt( plain ) );

		// Exponential: opacity = 1 - exp(-density * distance), distances in metres.
		var expEnv = Env( true, FrameEnums.FogExponential, density: 0.05f );
		var exp = Settle( Scene( expEnv ), "env-fog-exponential.png" );
		foreach ( var ground in new[] { 4f, 12f, 30f, 60f } )
		{
			var (x, y) = At( ground );
			var opacity = 1 - MathF.Exp( -0.05f * Distance( ground ) );
			var expected = Blend( opacity, fogColor );
			var px = Mean( exp, (int)x, (int)y, 1 );
			Check( $"exponential fog (density 0.05) at ground distance {ground} m (opacity {opacity:F2})", Close( px, expected, 0.03f, 0.03f ), $"{Fmt( px )} expected {Fmt( expected )} at ({x:F0}, {y:F0})" );
		}

		var (fx, fy) = At( 4 ); var (gx, gy) = At( 60 );
		var nearFog = Mean( exp, (int)fx, (int)fy, 1 ); var farFog = Mean( exp, (int)gx, (int)gy, 1 );
		Check( "fog increases with distance", farFog.g < nearFog.g - 0.1f && farFog.b < nearFog.b - 0.1f, $"near {Fmt( nearFog )} far {Fmt( farFog )}" );

		// Denser fog and a different energy.
		var dense = Settle( Scene( Env( true, FrameEnums.FogExponential, density: 0.2f, energy: 0.5f ) ) );
		{
			var (x, y) = At( 12 );
			var opacity = 1 - MathF.Exp( -0.2f * Distance( 12 ) );
			var expected = Blend( opacity, fogColor * 0.5f );
			var px = Mean( dense, (int)x, (int)y, 1 );
			Check( "exponential fog density 0.2, fog energy 0.5", Close( px, expected, 0.03f, 0.03f ), $"{Fmt( px )} expected {Fmt( expected )}" );
		}

		// Depth fog: a linear ramp from begin (5 m) to end (25 m) along the view axis (the camera looks down a little: the depth of a
		// floor point is its offset projected on the view direction (0, -2, -10) / sqrt(104)).
		float ViewDepth( float ground ) => (4 + 10 * ground) / MathF.Sqrt( 104 );
		var depth = Settle( Scene( Env( true, FrameEnums.FogDepth, begin: 5, end: 25 ) ), "env-fog-depth.png" );
		foreach ( var ground in new[] { 4f, 8f, 14f, 21f, 40f } )
		{
			var (x, y) = At( ground );
			var opacity = Math.Clamp( (ViewDepth( ground ) - 5) / 20, 0f, 1f );
			var expected = Blend( opacity, fogColor );
			var px = Mean( depth, (int)x, (int)y, 1 );
			Check( $"depth fog 5 to 25 m at ground distance {ground} m (opacity {opacity:F2})", Close( px, expected, 0.03f, 0.04f ), $"{Fmt( px )} expected {Fmt( expected )}" );
		}

		// The sky is not fogged (as three.js did not): the same sky pixel with and without fog.
		var skyMaterial = ProceduralMaterial();
		var sky = new SkyData { Id = 20, Version = 1, Material = skyMaterial };
		EnvironmentData SkyFog( bool fog ) => new() { Bg = FrameEnums.BgSky, Sky = 20, AmbientSource = FrameEnums.AmbientDisabled, FogEnabled = fog, FogMode = FrameEnums.FogExponential, FogDensity = 0.5f, FogColor = new[] { 1f, 0f, 0f, 1f } };
		var sf = Scene( SkyFog( false ) );
		sf.Skies.Add( sky );
		var clearSky = Mean( Settle( sf ), W / 2, 6 );
		var sf2 = Scene( SkyFog( true ) );
		var foggedSky = Mean( Settle( sf2 ), W / 2, 6 );
		Check( "fog does not touch the sky", Close( foggedSky, new NVec( clearSky.r, clearSky.g, clearSky.b ), 0.02f, 0.01f ), $"{Fmt( clearSky )} / {Fmt( foggedSky )}" );
		Cleanup( 20 );
		FreeFloor();
	}

	// ---------------------------------------------------------------------------------------------------------------

	void ToneAndOverdraw()
	{
		// Tone mapping is the composite pass's: whatever the mapper, the renderer's image is linear HDR, and the mapper, exposure
		// and white come out of the result for the composite.
		var camera = FrameBuilders.LookAt( (0, 0, 0), (0, 0, -1) );
		var proj = FrameBuilders.Perspective( 40, (float)W / H, 0.1f, 100 );
		RenderResult Run( int mapper, float exposure, float white )
		{
			var f = FrameBuilders.Frame( W, H, camera, proj );
			f.Env = new EnvironmentData { Bg = FrameEnums.BgColor, Color = new[] { 0.5f, 0.5f, 0.5f, 1f }, BgEnergy = 6, ToneMapper = mapper, Exposure = exposure, White = white };
			return Settle( f );
		}

		var linear = Run( 0, 1, 1 );
		var aces = Run( 3, 2.5f, 4 );
		var a = Mean( linear, 4, 4 ); var b = Mean( aces, 4, 4 );
		var expected = L( 0.5f ) * 6;
		Check( "the image is linear HDR (a background of energy 6 reads above 1)", Close( a, expected, expected, expected, 0.05f ) && a.r > 1, Fmt( a ) );
		Check( "the image does not depend on the tone mapper, exposure or white", Close( b, a.r, a.g, a.b, 0.001f ), $"linear {Fmt( a )} aces {Fmt( b )}" );
		Check( "the tone mapper, exposure and white are forwarded for the composite", aces.ToneMapper == 3 && MathF.Abs( aces.Exposure - 2.5f ) < 1e-6 && MathF.Abs( aces.White - 4 ) < 1e-6 && linear.ToneMapper == 0 && linear.Exposure == 1, $"{aces.ToneMapper} {aces.Exposure} {aces.White}" );

		// Overdraw approximation: the engine drops the environment from the frame: the frame's clear colour, no ambient, no sky.
		var floor = FloorFrame( null );
		floor.Clear = new[] { 0.3f, 0.6f, 0.9f, 1f };
		var r = Settle( floor );
		var corner = Mean( r, 2, 2 );
		var floorPx = Mean( r, W / 2, H / 2, 3 );
		Check( "no environment: the frame's clear colour and an unlit floor (the overdraw approximation)", corner.a > 0.99f && Close( floorPx, 0, 0, 0, 0.02f ), $"floor {Fmt( floorPx )}" );
		FreeFloor();
	}

	// ---------------------------------------------------------------------------------------------------------------

	void Churn()
	{
		var procedural = ProceduralMaterial();
		var physical = PhysicalMaterial();
		FrameData Cycle( int k )
		{
			var material = (k % 2 == 0 ? procedural : physical);
			var f = SkyFrame( 0, 30, SkyEnv( 30 ), new SkyData { Id = 30, Version = k + 1, Material = material }, 20, Sun( 1, new NVec( 0.2f, 0.6f, -0.5f ), 1 ) );
			f.Width = 64; f.Height = 48;
			f.Camera.Proj = FrameBuilders.Perspective( 40, 4f / 3, 0.1f, 100 );
			return f;
		}

		Settle( Cycle( 0 ) );
		Settle( Cycle( 1 ) );
		for ( int k = 2; k < 12; k++ ) renderer.Render( Cycle( k ) );
		renderer.Free( new FreedData { Skies = new[] { 30 } } );
		GC.Collect(); GC.WaitForPendingFinalizers();
		var (buffers0, textures0, used0) = device.ResourceStats;
		var counts0 = renderer.Counts;
		for ( int k = 12; k < 112; k++ )
		{
			renderer.Render( Cycle( k ) );
			if ( k % 25 == 0 ) renderer.Free( new FreedData { Skies = new[] { 30 } } );
		}

		renderer.Free( new FreedData { Skies = new[] { 30 } } );
		GC.Collect(); GC.WaitForPendingFinalizers();
		var (buffers1, textures1, used1) = device.ResourceStats;
		var counts1 = renderer.Counts;
		Check( "100 sky version changes and frees: the tables are as before", counts1 == counts0, $"{counts0} -> {counts1}" );
		Check( "100 sky version changes and frees: GPU buffers and textures stable", Math.Abs( buffers1 - buffers0 ) <= 4 && Math.Abs( textures1 - textures0 ) <= 4, $"{buffers0}/{textures0} -> {buffers1}/{textures1} live buffers/textures" );
		Check( "100 sky version changes and frees: GPU memory in use does not grow", used1 - used0 <= (4L << 20), $"{used0 >> 10} KiB -> {used1 >> 10} KiB" );
	}
}
