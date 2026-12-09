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
/// surface (lit, unlit, translucent, additive, alpha tested), vertex_color, line, Iron's iron_unlit and iron_sky_panorama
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

	/// <summary>A surface shader's material (<c>shaders/x.shader</c>) with the colour, normal and occlusion textures a surface reads.</summary>
	GpuMaterial Surface( string name, string shader, Color tint, GpuTexture color = null, params (string feature, int value)[] features )
	{
		var m = backend.CreateMaterial( name, shader );
		backend.SetValueOnMaterial( m, "g_vColorTint", new[] { tint.r, tint.g, tint.b, 0f } );
		backend.SetTextureOnMaterial( m, "g_tColor", color ?? device.WhiteTexture );
		backend.SetTextureOnMaterial( m, "g_tNormal", device.FlatNormalTexture );
		backend.SetTextureOnMaterial( m, "g_tAmbientOcclusion", device.WhiteTexture );
		if ( features.Length > 0 ) backend.SetFeaturesOnMaterial( m, features.ToDictionary( f => f.feature, f => f.value ) );
		return m;
	}

	RenderMesh Slab( Vector3 size, GpuMaterial material, string name )
	{
		// A box facing -X (toward the camera) with texture coordinates 0..1 on that face.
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

	Half[] Render( RenderWorld world, RenderView view, ViewTarget target, string png )
	{
		var frames = device.RenderUntilSettled( world, view, target, timeout );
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
		Sky();
		Console.WriteLine( failures.Count == 0 ? "PASS" : $"FAIL: {failures.Count} check(s) failed" );
		return failures.Count == 0 ? 0 : 1;
	}

	void Surfaces()
	{
		Console.WriteLine( "surfaces:" );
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
			("iron_unlit", Surface( "iron unlit", "shaders/iron_unlit.shader", new Color( 1f, 1f, 1f ), green )),
			("iron_unlit translucent", Surface( "iron unlit translucent", "shaders/iron_unlit.shader", new Color( 1f, 0f, 0f ), null, ("F_TRANSLUCENT", 1) )),
		};
		backend.SetValueOnMaterial( slots[2].material, "g_flOpacityScale", [0.5f] );
		backend.SetValueOnMaterial( slots[7].material, "g_flOpacityScale", [0.5f] );

		// line.shader: a standalone module that reads the vertex layout directly.
		var line = backend.MaterialFromShader( "shaders/line.shader" );
		backend.SetTextureOnMaterial( line, "g_tColor", device.WhiteTexture );
		backend.SetTextureOnMaterial( line, "g_tNormal", device.FlatNormalTexture );
		backend.SetTextureOnMaterial( line, "g_tRma", device.WhiteTexture );

		for ( int i = 0; i < slots.Length; i++ )
		{
			var y = 320 - i * 80;
			world.Add( new MeshObject( Slab( new Vector3( 4, 60, 60 ), slots[i].material, slots[i].name ), new Transform( new Vector3( 0, y, 100 ) ) ) );
		}

		world.Add( new MeshObject( Slab( new Vector3( 4, 60, 60 ), line, "line" ), new Transform( new Vector3( 0, 320 - slots.Length * 80, 100 ) ) ) );

		var view = new RenderView { Name = "shaders", FieldOfView = 90, ZNear = 4, ZFar = 3000, ClearColor = new Color( 0.1f, 0.1f, 0.3f ), Viewport = new Rect( 0, 0, W, H ) };
		view.Position = new Vector3( -400, 0, 100 );
		view.Rotation = Rotation.LookAt( Vector3.Forward );
		using var target = device.CreateTarget( W, H );
		var image = Render( world, view, target, "shaders-surfaces.png" );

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
		Check( "vertex_color draws its tint", c5.r > 0.02f && c5.g > 0.02f && c5.b < c5.r * 0.2f, Fmt( c5 ) );
		// The harness meshes have no colour stream, so vertex colour is what the layout defaults to (f, measured on vertex_color's
		// white channel); iron_unlit must multiply by the same value.
		var f = c5.r;
		var c6 = At( image, ColumnOf( -160 ), row );
		Check( "iron_unlit is the texture times the tint, unlit", Near( c6, 0f, f, 0f, 0.03f ), $"{Fmt( c6 )}, vertex colour default {f:F3}" );
		var c7 = At( image, ColumnOf( -240 ), row );
		Check( "iron_unlit translucent blends half red over the backdrop", Near( c7, 0.5f * f + 0.5f * Lin( 0.5f ), 0.5f * Lin( 0.5f ), 0.5f * Lin( 0.5f ), 0.03f ), Fmt( c7 ) );
		// line.shader reads its colour from the vertex stream, which MeshVertex does not have: alpha is 0 and every pixel clips, so the
		// backdrop shows. This only proves the shader compiles and its draw runs (the lines of the engine come with colours).
		var c8 = At( image, ColumnOf( 320 - slots.Length * 80 ), row );
		Check( "line.shader compiles and its colourless draw clips", Near( c8, Lin( 0.5f ), Lin( 0.5f ), Lin( 0.5f ), 0.03f ), Fmt( c8 ) );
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
}
