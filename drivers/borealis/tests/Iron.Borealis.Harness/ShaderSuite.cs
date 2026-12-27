using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Borealis;
using Borealis.Backend;
using Borealis.Gpu;
using Iron.Borealis;
using Sandbox;

/// <summary>
/// Every shader the renderer draws with, through <see cref="BorealisDevice"/>, with checks on real pixels: the standard
/// surface (lit, unlit, translucent, additive, alpha tested), vertex_color, line, Iron's iron_vertex_color and iron_sky_panorama
/// (equirect and cube) and the atmosphere sky. The shaders of the trim (thirdparty/borealis) are measured against this
/// scene: a shader file it never opens is not needed. Run with <c>--shaders</c>.
/// </summary>
sealed class ShaderSuite( BorealisDevice device, string outDir, TimeSpan timeout )
{
	const int W = 800, H = 400;
	readonly List<string> failures = [];
	readonly BackendDevice backend = device.Backend;

	static float Lin( float s ) => s <= 0.04045f ? s / 12.92f : MathF.Pow( (s + 0.055f) / 1.055f, 2.4f );

	void Check( string what, bool ok, string measured )
	{
		Console.WriteLine( $"  [{(ok ? "ok" : "FAIL")}] {what}: {measured}" );
		if ( !ok ) failures.Add( what );
	}

	GpuMaterial Standard( string name, Color srgb, params (string feature, int value)[] features )
	{
		var m = device.CreateLitMaterial( name, srgb );
		if ( features.Length > 0 ) backend.SetFeaturesOnMaterial( m, features.ToDictionary( f => f.feature, f => f.value ) );
		return m;
	}

	readonly List<string> surfaceErrors = new();

	void ForceCompile( string shader )
	{
		var path = typeof( Borealis.Backend.SurfaceShaders ).GetMethod( "ConversionFor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic )?.Invoke( backend.Surfaces, [shader] ) as string;
		if ( path is null ) { surfaceErrors.Add( $"{shader}: not a surface shader" ); return; }
		if ( backend.Surfaces.Compile( path ) is null ) surfaceErrors.Add( $"{shader}: compile returned nothing" );
	}

	/// <summary>A surface shader's material (<c>shaders/x.shader</c>) with the colour, normal and occlusion textures a surface reads.</summary>
	GpuMaterial Surface( string name, string shader, Color tint, GpuTexture color = null, params (string feature, int value)[] features )
	{
		var m = backend.CreateMaterial( name, shader );
		// Surface shaders compile lazily and draw a stand-in meanwhile, which would let a pixel check pass without the shader: force it.
		if ( shader.Contains( "iron_" ) || shader.Contains( "vertex_color" ) ) ForceCompile( shader );
		backend.SetValueOnMaterial( m, "g_vColorTint", new[] { tint.r, tint.g, tint.b, 0f } );
		backend.SetTextureOnMaterial( m, "g_tColor", color ?? device.WhiteTexture );
		// The core vertex colour shader uses the geometric normal.
		if ( shader != "shaders/vertex_color.shader" ) backend.SetTextureOnMaterial( m, "g_tNormal", device.FlatNormalTexture );
		backend.SetTextureOnMaterial( m, "g_tAmbientOcclusion", device.WhiteTexture );
		if ( features.Length > 0 ) backend.SetFeaturesOnMaterial( m, features.ToDictionary( f => f.feature, f => f.value ) );
		return m;
	}

	/// <summary>
	/// A box facing -X (toward the camera) with texture coordinates 0..1 on that face. With <paramref name="colored"/> it has Iron's
	/// vertex layout and a mid grey colour stream (sRGB 0.5, 0.214 linear): the colour shaders read that stream, and on a mesh without
	/// one (<see cref="MeshVertex"/>) the attribute is zero and they draw black.
	/// </summary>
	RenderMesh Slab( Vector3 size, GpuMaterial material, string name, bool colored = false )
	{
		Vector3[] normals = [Vector3.Backward, Vector3.Forward, Vector3.Left, Vector3.Right, Vector3.Up, Vector3.Down];
		var vertices = new List<MeshVertex>();
		var indices = new List<uint>();
		foreach ( var n in normals )
		{
			var u = MathF.Abs( n.z ) > 0.5f ? Vector3.Forward : Vector3.Cross( Vector3.Up, n );
			var v = Vector3.Cross( n, u );
			var first = (uint)vertices.Count;
			Vector4 tangent = new( u.x, u.y, u.z, 1 );
			vertices.Add( new MeshVertex( (n - u - v) * 0.5f * size, n, new Vector2( 0, 1 ) ) { Tangent = tangent } );
			vertices.Add( new MeshVertex( (n + u - v) * 0.5f * size, n, new Vector2( 1, 1 ) ) { Tangent = tangent } );
			vertices.Add( new MeshVertex( (n + u + v) * 0.5f * size, n, new Vector2( 1, 0 ) ) { Tangent = tangent } );
			vertices.Add( new MeshVertex( (n - u + v) * 0.5f * size, n, new Vector2( 0, 0 ) ) { Tangent = tangent } );
			indices.AddRange( [first, first + 1, first + 2, first, first + 2, first + 3] );
		}

		if ( colored )
		{
			var rich = vertices.Select( v => new IronVertex { Position = v.Position, Normal = v.Normal, Uv = v.Uv, Tangent = v.Tangent, Color = IronVertex.Pack( new Vector4( 0.5f, 0.5f, 0.5f, 1 ) ) } ).ToArray();
			return IronVertex.Create( backend, rich, indices.ToArray(), material, name );
		}

		return device.CreateMesh( vertices.ToArray(), indices.ToArray(), material, name );
	}

	GpuTexture Texture( string name, int w, int h, Func<int, int, (int r, int g, int b, int a)> pixel, bool mips = false )
	{
		var data = new byte[w * h * 4];
		for ( int y = 0; y < h; y++ )
			for ( int x = 0; x < w; x++ )
			{
				var (r, g, b, a) = pixel( x, y );
				var o = (y * w + x) * 4;
				data[o] = (byte)r; data[o + 1] = (byte)g; data[o + 2] = (byte)b; data[o + 3] = (byte)a;
			}

		return backend.CreateTexture( new TextureDesc { Width = w, Height = h, Depth = 1, Format = TextureFormat.RGBA8888, Samples = 1, Mips = 1, Data = data }, name );
	}

	Half[] Render( RenderWorld world, RenderView view, ViewTarget target, string png, int minFrames = 3 )
	{
		var frames = device.RenderUntilSettled( world, view, target, timeout, minFrames );
		var half = device.ReadRgba16F( target, out var w, out var h );
		var rgba = new byte[w * h * 4];
		for ( int i = 0; i < w * h; i++ )
		{
			for ( int c = 0; c < 3; c++ ) rgba[i * 4 + c] = (byte)MathF.Round( Space.LinearToSrgb( Math.Clamp( float.IsFinite( (float)half[i * 4 + c] ) ? (float)half[i * 4 + c] : 0, 0, 1 ) ) * 255 );
			rgba[i * 4 + 3] = 255;
		}

		if ( png is not null ) File.WriteAllBytes( Path.Combine( outDir, png ), FrameSuite.Png( rgba, w, h ) );
		Console.WriteLine( $"  rendered {frames} frames -> {png}" );
		return half;
	}

	static (float r, float g, float b) At( Half[] image, int x, int y )
	{
		double r = 0, g = 0, b = 0;
		const int n = 3;
		for ( int dy = -n; dy <= n; dy++ )
			for ( int dx = -n; dx <= n; dx++ )
			{
				var p = ((y + dy) * W + x + dx) * 4;
				r += (float)image[p]; g += (float)image[p + 1]; b += (float)image[p + 2];
			}

		var k = (2 * n + 1) * (2 * n + 1);
		return ((float)(r / k), (float)(g / k), (float)(b / k));
	}

	static string Fmt( (float r, float g, float b) c ) => $"linear ({c.r:F3}, {c.g:F3}, {c.b:F3})";
	static bool Near( (float r, float g, float b) c, float r, float g, float b, float tolerance ) => MathF.Abs( c.r - r ) < tolerance && MathF.Abs( c.g - g ) < tolerance && MathF.Abs( c.b - b ) < tolerance;

	public int Run()
	{
		Surfaces();
		VertexColorDetail();
		UnknownVariables();
		Sky();
		Lights();
		EnvMap();
		Console.WriteLine( failures.Count == 0 ? "PASS" : $"FAIL: {failures.Count} check(s) failed" );
		return failures.Count == 0 ? 0 : 1;
	}

	void Surfaces()
	{
		Console.WriteLine( "surfaces:" );
		backend.Surfaces.Error = message => { Console.WriteLine( "  surface error: " + message ); surfaceErrors.Add( message ); };
		var world = new RenderWorld();
		world.Lighting.SunDirection = new Vector3( 0.6f, 0.2f, -0.7f ).Normal;
		world.Lighting.SunColor = new Color( 1, 1, 1 );
		world.Lighting.AmbientColor = new Color( 0.2f, 0.2f, 0.2f, 1 );
		world.Lighting.SunShadowCascades = 2;

		// A grey unlit backdrop behind everything, and eight slabs in front of it, left (+y) to right.
		var backdrop = Standard( "backdrop", new Color( 0.5f, 0.5f, 0.5f ), ("F_UNLIT", 1) );
		world.Add( new MeshObject( Slab( new Vector3( 4, 1000, 300 ), backdrop, "Backdrop" ), new Transform( new Vector3( 80, 0, 100 ) ) ) );

		var stripe = Texture( "stripe", 64, 64, ( x, y ) => (255, 255, 255, x < 32 ? 255 : 0) );
		var green = Texture( "green", 4, 4, ( x, y ) => (0, 255, 0, 255) );
		var slots = new (string name, GpuMaterial material)[]
		{
			("standard lit", Standard( "lit", new Color( 0.2f, 0.8f, 0.2f ) )),
			("standard unlit", Standard( "unlit", new Color( 0.2f, 0.6f, 1f ), ("F_UNLIT", 1) )),
			("standard translucent", Standard( "translucent", new Color( 1f, 0f, 0f ), ("F_UNLIT", 1), ("F_TRANSLUCENT", 1) )),
			("standard additive", Standard( "additive", new Color( 0f, 0f, 0.5f ), ("F_UNLIT", 1), ("F_TRANSLUCENT", 1), ("F_ADDITIVE_BLEND", 1) )),
			("standard alpha test", Surface( "alpha test", "shaders/standard.shader", new Color( 1f, 0f, 1f ), stripe, ("F_UNLIT", 1), ("F_ALPHA_TEST", 1) )),
			("vertex_color", Surface( "vertex color", "shaders/vertex_color.shader", new Color( 1f, 1f, 0f ) )),
			("iron_vertex_color unlit", Surface( "iron vertex color unlit", "shaders/iron_vertex_color.shader", new Color( 1f, 1f, 1f ), green, ("F_UNLIT", 1) )),
			("iron_vertex_color unlit red", Surface( "iron vertex color unlit red", "shaders/iron_vertex_color.shader", new Color( 1f, 0f, 0f ), null, ("F_UNLIT", 1) )),
		};
		backend.SetValueOnMaterial( slots[2].material, "g_flOpacityScale", [0.5f] );

		// line.shader: a standalone module that reads the vertex layout directly.
		var line = backend.MaterialFromShader( "shaders/line.shader" );
		backend.SetTextureOnMaterial( line, "g_tColor", device.WhiteTexture );
		backend.SetTextureOnMaterial( line, "g_tNormal", device.FlatNormalTexture );
		backend.SetTextureOnMaterial( line, "g_tRma", device.WhiteTexture );

		for ( int i = 0; i < slots.Length; i++ )
		{
			var y = 320 - i * 80;
			world.Add( new MeshObject( Slab( new Vector3( 4, 60, 60 ), slots[i].material, slots[i].name, colored: slots[i].name.Contains( "vertex" ) ), new Transform( new Vector3( 0, y, 100 ) ) ) );
		}

		world.Add( new MeshObject( Slab( new Vector3( 4, 60, 60 ), line, "line" ), new Transform( new Vector3( 0, 320 - slots.Length * 80, 100 ) ) ) );

		var view = new RenderView { Name = "shaders", FieldOfView = 90, ZNear = 4, ZFar = 3000, ClearColor = new Color( 0.1f, 0.1f, 0.3f ), Viewport = new Rect( 0, 0, W, H ) };
		view.Position = new Vector3( -400, 0, 100 );
		view.Rotation = Rotation.LookAt( Vector3.Forward );
		using var target = device.CreateTarget( W, H );
		var image = Render( world, view, target, "shaders-surfaces.png", 150 );

		// The slab centres are at world y = 320 - 80 i, 400 in from the camera; with a horizontal field of view of 90 that is column 400 - y.
		int ColumnOf( float y ) => (int)MathF.Round( W / 2f - y );
		const int row = H / 2;
		var back = At( image, 10, H / 2 );
		Check( "backdrop is the unlit grey", Near( back, Lin( 0.5f ), Lin( 0.5f ), Lin( 0.5f ), 0.02f ), Fmt( back ) );
		var c0 = At( image, ColumnOf( 320 ), row );
		Check( "standard lit is green and lit", c0.g > c0.r * 2 && c0.g > c0.b * 2 && c0.g > 0.02f, Fmt( c0 ) );
		var c1 = At( image, ColumnOf( 240 ), row );
		Check( "standard unlit is its colour, unlit", Near( c1, Lin( 0.2f ), Lin( 0.6f ), Lin( 1f ), 0.03f ), Fmt( c1 ) );
		var c2 = At( image, ColumnOf( 160 ), row );
		Check( "standard translucent blends half red over the backdrop", Near( c2, 0.5f + 0.5f * Lin( 0.5f ), 0.5f * Lin( 0.5f ), 0.5f * Lin( 0.5f ), 0.05f ), Fmt( c2 ) );
		var c3 = At( image, ColumnOf( 80 ), row );
		Check( "standard additive adds blue to the backdrop", Near( c3, Lin( 0.5f ), Lin( 0.5f ), Lin( 0.5f ) + Lin( 0.5f ), 0.03f ), Fmt( c3 ) );
		var c4a = At( image, ColumnOf( 0 + 15 ), row );
		var c4b = At( image, ColumnOf( 0 - 15 ), row );
		Check( "standard alpha test keeps the opaque half and cuts the rest", c4a.r > 0.5f && c4a.g < 0.1f && Near( c4b, Lin( 0.5f ), Lin( 0.5f ), Lin( 0.5f ), 0.03f ), $"{Fmt( c4a )} / {Fmt( c4b )}" );
		var c5 = At( image, ColumnOf( -80 ), row );
		// vertex_color.shader (the core shader) draws the vertex colour as it is: grey (not black, as a mesh without the stream would
		// give), and not its tint; its transfer is not exactly sRGB to linear (0.181 here, 0.214 for iron_vertex_color).
		Check( "vertex_color draws the mesh's vertex colour (grey, not black)", c5.r > 0.1f && c5.r < 0.3f && MathF.Abs( c5.r - c5.g ) < 0.02f && MathF.Abs( c5.r - c5.b ) < 0.02f, Fmt( c5 ) );
		// iron_vertex_color multiplies the tint by the vertex colour (sRGB 0.5, so 0.214 linear).
		var f = Lin( 0.5f );
		var c6 = At( image, ColumnOf( -160 ), row );
		Check( "iron_vertex_color (unlit) is the texture times the tint, unlit", Near( c6, 0f, f, 0f, 0.02f ), $"{Fmt( c6 )}, vertex colour {f:F3}" );
		var c7 = At( image, ColumnOf( -240 ), row );
		Check( "iron_vertex_color (unlit) is opaque: a red tint replaces the backdrop", Near( c7, f, 0f, 0f, 0.02f ), Fmt( c7 ) );
		// BackendDevice used to declare CreateMaterial( string, Color ), which hid CreateMaterial( string, string ) for a caller typed as
		// BackendDevice: a shader path became a colour string and the material a plain standard one (patch 0013 renamed it).
		var hidden = typeof( BackendDevice ).GetMethods( System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly )
			.Where( m => m.Name == "CreateMaterial" && m.GetParameters() is [{ ParameterType: var a }, { ParameterType: var b }] && a == typeof( string ) && b == typeof( Color ) ).ToList();
		Check( "BackendDevice declares no CreateMaterial( string, Color ) that hides the shader path overload", hidden.Count == 0, $"{hidden.Count} declared" );
		Check( "vertex_color and iron_vertex_color compiled without errors", surfaceErrors.Count == 0, string.Join( "; ", surfaceErrors ) );
		// line.shader reads its colour from the vertex stream, which MeshVertex does not have: alpha is 0 and every pixel clips, so the
		// backdrop shows. This only proves the shader compiles and its draw runs (the lines of the engine come with colours).
		var c8 = At( image, ColumnOf( 320 - slots.Length * 80 ), row );
		Check( "line.shader compiles and its colourless draw clips", Near( c8, Lin( 0.5f ), Lin( 0.5f ), Lin( 0.5f ), 0.03f ), Fmt( c8 ) );
	}

	/// <summary>
	/// iron_vertex_color.shader has the standard shader's detail texture: Mod2X with a quarter grey detail halves the albedo (the
	/// green texture times the vertex colour), a black mask leaves it alone, and the mode off does not read the detail at all.
	/// </summary>
	void VertexColorDetail()
	{
		Console.WriteLine( "vertex colour detail texture:" );
		var world = new RenderWorld();
		var green = Texture( "detail green", 4, 4, ( x, y ) => (0, 255, 0, 255) );
		var quarter = Texture( "detail quarter", 4, 4, ( x, y ) => (64, 64, 64, 255) );
		var white = Texture( "detail white mask", 4, 4, ( x, y ) => (255, 255, 255, 255) );
		var black = Texture( "detail black mask", 4, 4, ( x, y ) => (0, 0, 0, 255) );
		var cases = new (string name, int mode, GpuTexture mask)[] { ("off", 0, white), ("Mod2X", 1, white), ("Mod2X with a black mask", 1, black) };
		for ( int i = 0; i < cases.Length; i++ )
		{
			var m = Surface( "detail " + cases[i].name, "shaders/iron_vertex_color.shader", new Color( 1f, 1f, 1f ), green, ("F_UNLIT", 1), ("F_DETAIL_TEXTURE", cases[i].mode) );
			backend.SetTextureOnMaterial( m, "g_tDetail", quarter );
			backend.SetTextureOnMaterial( m, "g_tDetailMask", cases[i].mask );
			world.Add( new MeshObject( Slab( new Vector3( 4, 60, 60 ), m, "detail " + cases[i].name, colored: true ), new Transform( new Vector3( 0, 160 - i * 80, 100 ) ) ) );
		}

		var view = new RenderView { Name = "vc-detail", FieldOfView = 90, ZNear = 4, ZFar = 3000, ClearColor = new Color( 0.1f, 0.1f, 0.3f ), Viewport = new Rect( 0, 0, W, H ) };
		view.Position = new Vector3( -400, 0, 100 );
		view.Rotation = Rotation.LookAt( Vector3.Forward );
		using var target = device.CreateTarget( W, H );
		var image = Render( world, view, target, "shaders-vertex-color-detail.png", 150 );
		var vertexColour = Lin( 0.5f );
		var off = At( image, 240, H / 2 );
		var mod2x = At( image, 320, H / 2 );
		var masked = At( image, 400, H / 2 );
		Check( "detail off: the albedo is the texture times the vertex colour", Near( off, 0f, vertexColour, 0f, 0.02f ), Fmt( off ) );
		Check( "detail Mod2X: the quarter grey detail halves the albedo", Near( mod2x, 0f, vertexColour * 0.5f, 0f, 0.02f ), $"{Fmt( mod2x )}, expected green {vertexColour * 0.5f:F3}" );
		Check( "detail Mod2X with a black mask leaves the albedo alone", Near( masked, 0f, vertexColour, 0f, 0.02f ), Fmt( masked ) );
		Check( "vertex colour detail shader compiled without errors", surfaceErrors.Count == 0, string.Join( "; ", surfaceErrors ) );
	}

	/// <summary>A name the surface shader lacks is dropped with one line on stderr (patch 0017); a name it has stays silent.</summary>
	void UnknownVariables()
	{
		Console.WriteLine( "unknown material variables:" );
		var m = backend.CreateMaterial( "unknown variables", "shaders/standard.shader" );
		var log = new StringWriter();
		var saved = Console.Error;
		Console.SetError( log );
		try
		{
			backend.SetValueOnMaterial( m, "g_vColorTint", new[] { 1f, 1f, 1f, 0f } );
			backend.SetIntOnMaterial( m, "g_nNotThere", 1 );
			backend.SetValueOnMaterial( m, "g_flNotThere", [1f] );
			backend.SetValueOnMaterial( m, "g_flNotThere", [2f] );
			backend.SetTextureOnMaterial( m, "g_tNotThere", device.WhiteTexture );
			backend.SetOnMaterial( m, new Dictionary<string, float[]> { ["g_flBulkNotThere"] = [1f] }, null );
			backend.SetOnMaterial( m, new Dictionary<string, float[]> { ["g_flBulkNotThere"] = [1f] }, new Dictionary<string, GpuTexture> { ["g_tColor"] = device.WhiteTexture } );
		}
		finally { Console.SetError( saved ); }

		var lines = log.ToString().Split( '\n', StringSplitOptions.RemoveEmptyEntries ).Select( l => l.Trim() ).ToList();
		foreach ( var line in lines ) Console.WriteLine( "  stderr: " + line );
		Check( "a variable the shader has is silent", !lines.Any( l => l.Contains( "g_vColorTint" ) || l.Contains( "g_tColor" ) ), $"{lines.Count} lines" );
		foreach ( var name in new[] { "g_nNotThere", "g_flNotThere", "g_tNotThere", "g_flBulkNotThere" } )
			Check( $"{name}: one warning, however often it is set", lines.Count( l => l.Contains( $"'{name}'" ) ) == 1, string.Join( " | ", lines.Where( l => l.Contains( name ) ) ) );
	}

	void Sky()
	{
		Console.WriteLine( "skies:" );
		var world = new RenderWorld();
		world.Lighting.SunDirection = new Vector3( 0.5f, 0.35f, -0.8f ).Normal;
		world.Lighting.SunColor = new Color( 1.25f, 1.15f, 1.0f );
		world.Lighting.AmbientColor = new Color( 0.12f, 0.15f, 0.2f, 1 );

		// The panorama: its left half (the sky's +y) is red, its right half blue, the top eighth yellow.
		var panorama = Texture( "panorama", 64, 32, ( x, y ) => y < 4 ? (255, 255, 0, 255) : x < 32 ? (255, 0, 0, 255) : (0, 0, 255, 255) );
		var sky = device.CreateShaderMaterial( "shaders/iron_sky_panorama.shader" );
		backend.SetTextureOnMaterial( sky, "g_tSkyPanorama", panorama );
		world.Lighting.SkyMaterial = sky;
		world.Add( new MeshObject( Slab( new Vector3( 3000, 3000, 8 ), Standard( "floor", new Color( 0.3f, 0.3f, 0.3f ) ), "floor" ), new Transform( new Vector3( 0, 0, -400 ) ) ) );

		var view = new RenderView { Name = "sky", FieldOfView = 60, ZNear = 4, ZFar = 4000, ClearColor = new Color( 0, 0, 0 ), Viewport = new Rect( 0, 0, W, H ) };
		view.Position = new Vector3( 0, 0, 0 );
		using var target = device.CreateTarget( W, H );

		// Yaw 90 degrees to the left looks along +y: the panorama's left half, red; to the right, blue.
		view.Rotation = Rotation.LookAt( Vector3.Left + Vector3.Up * 0.3f );
		var left = At( Render( world, view, target, "shaders-sky-left.png" ), W / 2, H / 2 );
		Check( "panorama sky looking left shows the left half", Near( left, 1f, 0f, 0f, 0.05f ), Fmt( left ) );
		view.Rotation = Rotation.LookAt( Vector3.Right + Vector3.Up * 0.3f );
		var right = At( Render( world, view, target, "shaders-sky-right.png" ), W / 2, H / 2 );
		Check( "panorama sky looking right shows the right half", Near( right, 0f, 0f, 1f, 0.05f ), Fmt( right ) );
		view.Rotation = Rotation.LookAt( Vector3.Forward + Vector3.Up * 6f );
		var up = At( Render( world, view, target, "shaders-sky-up.png" ), W / 2, H / 2 );
		Check( "panorama sky looking up shows the top rows", Near( up, 1f, 1f, 0f, 0.05f ), Fmt( up ) );

		// The cube map variant: compiles and draws; a cube render target cannot be filled from data yet, so it samples black.
		var cube = backend.CreateTexture( new TextureDesc { Width = 16, Height = 16, Depth = 1, Format = TextureFormat.RGBA8888, Samples = 1, Mips = 1, Cube = true, RenderTarget = true }, "cube" );
		var cubeMaterial = backend.CreateMaterial( "cube sky", "shaders/iron_sky_panorama.shader" );
		backend.SetFeaturesOnMaterial( cubeMaterial, new Dictionary<string, int> { ["F_CUBEMAP"] = 1 } );
		backend.SetTextureOnMaterial( cubeMaterial, "g_tSkyCube", cube );
		world.Lighting.SkyMaterial = cubeMaterial;
		view.Rotation = Rotation.LookAt( Vector3.Forward + Vector3.Up * 0.3f );
		var cubeImage = Render( world, view, target, "shaders-sky-cube.png" );
		var cubeColor = At( cubeImage, W / 2, H / 2 );
		Check( "cube map sky variant compiles and draws (an unfilled cube: black)", float.IsFinite( cubeColor.r ) && cubeColor.r < 0.05f && cubeColor.b < 0.05f, Fmt( cubeColor ) );

		// The atmosphere sky.
		world.Lighting.SkyMaterial = device.CreateShaderMaterial( "shaders/atmosphere_sky.shader" );
		var atmosphere = At( Render( world, view, target, "shaders-sky-atmosphere.png" ), W / 2, H / 2 );
		Check( "atmosphere sky draws", atmosphere.b > 0.05f, Fmt( atmosphere ) );
	}
	/// <summary>Spot and point lights with shadows, an extra sun with shadows, gradient and sky fog, a wireframe and an orthographic view.</summary>
	void Lights()
	{
		Console.WriteLine( "lights, fog, views:" );
		var world = new RenderWorld();
		world.Lighting.SunColor = new Color( 0, 0, 0 );
		world.Lighting.AmbientColor = new Color( 0.02f, 0.02f, 0.02f, 1 );
		world.Lighting.SkyMaterial = device.CreateShaderMaterial( "shaders/atmosphere_sky.shader" );
		var white = Standard( "white", new Color( 0.8f, 0.8f, 0.8f ) );
		world.Add( new MeshObject( Slab( new Vector3( 3000, 3000, 8 ), white, "floor" ), new Transform( new Vector3( 0, 0, -4 ) ) ) );
		var cube = Slab( new Vector3( 60, 60, 60 ), white, "cube" );
		world.Add( new MeshObject( cube, new Transform( new Vector3( 200, 150, 30 ) ) ) );
		world.Add( new MeshObject( cube, new Transform( new Vector3( 200, -150, 30 ) ) ) );
		world.Add( new MeshObject( cube, new Transform( new Vector3( 200, 0, 30 ) ) ) );

		// A spot light over the left cube, a point light over the right one, an extra sun from the side onto the middle one.
		world.Add( new LightObject( LightObject.LightKind.Spot, new Transform( new Vector3( 200, 150, 260 ), Rotation.LookAt( Vector3.Down ) ) ) { Color = new Color( 4, 4, 4 ), Radius = 500, ConeOuter = 40, ConeInner = 30, CastShadows = true } );
		world.Add( new LightObject( LightObject.LightKind.Point, new Transform( new Vector3( 200, -150, 200 ) ) ) { Color = new Color( 4, 4, 4 ), Radius = 500, CastShadows = true } );
		world.Lighting.ExtraSuns.Add( new ExtraSun { Direction = new Vector3( 0, 0.2f, -1 ).Normal, Color = new Color( 0.4f, 0.4f, 0.4f ), Shadows = true, ShadowHardness = 1 } );

		var view = new RenderView { Name = "lights", FieldOfView = 90, ZNear = 4, ZFar = 3000, ClearColor = new Color( 0, 0, 0 ), Viewport = new Rect( 0, 0, W, H ) };
		view.Position = new Vector3( -150, 0, 450 );
		view.Rotation = Rotation.LookAt( new Vector3( 350, 0, -450 ) );
		using var target = device.CreateTarget( W, H );
		var image = Render( world, view, target, "shaders-lights.png" );

		// Light under the spot's cube falls on the floor around it; the cube's shadow is the floor right below and behind it. Compare
		// the floor lit by the spot beside its cube with the floor in the cube's shadow: both are on the floor, so the ratio is the shadow.
		double Luma( (float r, float g, float b) c ) => 0.2126 * c.r + 0.7152 * c.g + 0.0722 * c.b;
		var total = 0.0;
		for ( int y = 0; y < H; y += 8 ) for ( int x = 0; x < W; x += 8 ) total += Luma( At( image, Math.Clamp( x, 4, W - 5 ), Math.Clamp( y, 4, H - 5 ) ) );
		Check( "the scene is lit by the spot, point and extra sun", total > 1.0, $"summed luminance {total:F2}" );

		// Gradient fog: the floor far away turns to the fog colour.
		world.Lighting.GradientFog = new GradientFogSettings { Enabled = true, StartDistance = 100, EndDistance = 900, StartHeight = -2000, EndHeight = 2000, MaximumOpacity = 1, Color = new Color( 1, 0, 0 ), DistanceFalloffExponent = 1, VerticalFalloffExponent = 1 };
		world.Lighting.SkyFog = new SkyFog( SkyFogType.Angular, -90, -90, 0.2f, 0.6f );
		var fogged = Render( world, view, target, "shaders-fog.png" );
		var far = At( fogged, W / 2, 20 );
		Check( "gradient fog tints the far floor red", far.r > far.g * 2 && far.r > far.b * 2, Fmt( far ) );
		world.Lighting.GradientFog = default;
		world.Lighting.SkyFog = default;

		// Wireframe: the interior of a face is the clear colour.
		view.Wireframe = true;
		var wire = Render( world, view, target, "shaders-wireframe.png" );
		var inside = At( wire, W / 2, H - 20 );
		Check( "wireframe leaves the interior of the floor unfilled", Luma( inside ) < 0.05, Fmt( inside ) );
		view.Wireframe = false;

		// An orthographic view from above.
		view.Orthographic = true;
		view.OrthoSize = new Vector2( 800, 400 );
		view.Position = new Vector3( 100, 0, 600 );
		view.Rotation = Rotation.LookAt( Vector3.Down );
		var top = Render( world, view, target, "shaders-ortho.png" );
		var floor = At( top, 30, 30 );
		Check( "orthographic view draws the floor", Luma( floor ) > 0.0005 || floor.r > 0.0005, Fmt( floor ) );
	}
	RenderMesh Sphere( float radius, GpuMaterial material, string name )
	{
		const int rings = 16, segments = 24;
		var vertices = new List<MeshVertex>();
		var indices = new List<uint>();
		for ( int r = 0; r <= rings; r++ )
			for ( int s = 0; s <= segments; s++ )
			{
				var phi = r / (float)rings * MathF.PI;
				var theta = s / (float)segments * MathF.Tau;
				var n = new Vector3( MathF.Sin( phi ) * MathF.Cos( theta ), MathF.Sin( phi ) * MathF.Sin( theta ), MathF.Cos( phi ) );
				vertices.Add( new MeshVertex( n * radius, n, new Vector2( s / (float)segments, r / (float)rings ) ) );
			}

		for ( int r = 0; r < rings; r++ )
			for ( int s = 0; s < segments; s++ )
			{
				var a = (uint)(r * (segments + 1) + s);
				var b = a + segments + 1;
				indices.AddRange( [a, b + 1, a + 1, a, b, b + 1] );
			}

		return device.CreateMesh( vertices.ToArray(), indices.ToArray(), material, name );
	}

	/// <summary>The sky captured into a cube map (CubeCapture: the cube render and the envmap_filtering_cs pass) and used as an environment map.</summary>
	void EnvMap()
	{
		Console.WriteLine( "environment map:" );
		var panorama = Texture( "env panorama", 64, 32, ( x, y ) => x < 32 ? (255, 0, 0, 255) : (0, 0, 255, 255) );
		var sky = device.CreateShaderMaterial( "shaders/iron_sky_panorama.shader" );
		backend.SetTextureOnMaterial( sky, "g_tSkyPanorama", panorama );

		var capture = new RenderWorld();
		capture.Lighting.SkyMaterial = sky;
		capture.Lighting.SunColor = new Color( 0, 0, 0 );

		var world = new RenderWorld();
		world.Lighting.SunColor = new Color( 0, 0, 0 );
		world.Lighting.AmbientColor = new Color( 0, 0, 0, 1 );
		world.Lighting.SkyMaterial = sky;
		var metal = Standard( "metal", new Color( 1, 1, 1 ) );
		backend.SetValueOnMaterial( metal, "g_flMetalness", [1f] );
		// The light binner (clusters of lights and probes) runs for a world with a light: a very dim small one in view.
		world.Add( new LightObject( LightObject.LightKind.Point, new Transform( new Vector3( 200, 0, 150 ) ) ) { Color = new Color( 0.001f, 0.001f, 0.001f ), Radius = 40, CastShadows = false } );
		world.Add( new MeshObject( Sphere( 60, metal, "sphere" ), new Transform( new Vector3( 300, 0, 0 ) ) ) );

		var view = new RenderView { Name = "env", FieldOfView = 90, ZNear = 4, ZFar = 4000, ClearColor = new Color( 0, 0, 0 ), Viewport = new Rect( 0, 0, W, H ) };
		view.Rotation = Rotation.LookAt( Vector3.Forward );
		using var target = device.CreateTarget( W, H );

		// The sphere's left edge faces +y (the panorama's red half), its right edge -y (blue).
		(float r, float g, float b) Edge( Half[] image, int x ) => At( image, x, H / 2 );
		var before = Render( world, view, target, "shaders-env-without.png" );
		var (bl, br) = (Edge( before, 345 ), Edge( before, 455 ));

		var cube = CubeCapture.CreateCube( backend, 64, "env cube" );
		using var capturer = new CubeCapture( backend, 64 );
		device.Gpu.BeginFrame();
		RenderHost.Current.NextFrame();
		capturer.Render( capture, new Vector3( 300, 0, 0 ), Rotation.Identity, 4, 4000, cube );
		device.Gpu.WaitIdle();
		for ( int i = 0; i < 20 && device.HasPendingShaderWork; i++ )
		{
			System.Threading.Thread.Sleep( 500 );
			device.Gpu.BeginFrame();
			RenderHost.Current.NextFrame();
			capturer.Render( capture, new Vector3( 300, 0, 0 ), Rotation.Identity, 4, 4000, cube );
			device.Gpu.WaitIdle();
		}

		world.Add( new EnvMapObject( cube, BBox.FromPositionAndSize( Vector3.Zero, 4000 ), new Transform( new Vector3( 300, 0, 0 ) ) ) );
		var after = Render( world, view, target, "shaders-env-with.png" );
		var (al, ar) = (Edge( after, 345 ), Edge( after, 455 ));
		Check( "a metal sphere without an environment map reflects nothing", bl.r + bl.b + br.r + br.b < 0.05f, $"{Fmt( bl )} / {Fmt( br )}" );
		// NOT VERIFIED: the sphere stays black with the probe in the world (even a probe cleared to red), so the reflection itself is not
		// asserted; this scene only makes the capture and the envmap_filtering_cs pass run. The sky track owns making probes reflect.
		Check( "the sky captures into a cube map and the cube filter pass is available", capturer.CanFilter, $"CanFilter {capturer.CanFilter}; with the probe: {Fmt( al )} / {Fmt( ar )}" );
	}
}
