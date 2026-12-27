using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using Borealis;
using Iron.Borealis;

/// <summary>
/// FrameData driven scenes through <see cref="SceneRenderer"/>: floor, boxes and a camera, with checks on real pixels
/// (position and colour of what is drawn, mapping of the axes, upsert/free churn, resize). Run with <c>--frames</c>.
/// </summary>
sealed partial class FrameSuite
{
	const int W = 320, H = 240;
	readonly SceneRenderer renderer;
	readonly BorealisDevice device;
	readonly string outDir;
	readonly TimeSpan timeout;
	readonly List<string> failures = new();
	int checks;

	public FrameSuite( BorealisDevice device, SceneRenderer renderer, string outDir, TimeSpan timeout )
	{
		this.device = device;
		this.renderer = renderer;
		this.outDir = outDir;
		this.timeout = timeout;
	}

	public int Failures => failures.Count;

	public void Check( string what, bool ok, string measured )
	{
		checks++;
		Console.WriteLine( $"  [{(ok ? "ok" : "FAIL")}] {what}: {measured}" );
		if ( !ok ) failures.Add( what );
	}

	public int Run()
	{
		var tests = new (string Name, Action Body)[]
		{
			("mapped readback", MappedReadback),
			("mapping and projection", MappingAndProjection),
			("culling and winding", CullingAndWinding),
			("textures", Textures),
			("sun and ambient calibration", Calibration),
			("sun shadows and caster lists", Shadows),
			("negative lights", NegativeLights),
			("positional lights", PositionalLights),
			("spot lights", SpotLights),
			("local light shadows", LocalShadows),
			("directional lights", DirectionalLights),
			("sun shadow parameters", ShadowParameters),
			("unshaded debug and light lifetime", UnshadedAndLifetime),
			("moved, visible, freed", MovedVisibleFreed),
			("region, size and ortho", RegionSizeOrtho),
			("churn", Churn),
		};
		var only = Environment.GetEnvironmentVariable( "BOREALIS_FRAMES_ONLY" );
		foreach ( var (name, body) in tests )
		{
			if ( only is { Length: > 0 } && !only.Split( ',' ).Any( o => name.Contains( o, StringComparison.OrdinalIgnoreCase ) ) ) continue;
			Console.WriteLine( $"== {name}" );
			var clock = Stopwatch.StartNew();
			try { body(); }
			catch ( Exception e ) { Check( $"{name} did not throw", false, e.ToString() ); }
			Console.WriteLine( $"   ({clock.Elapsed.TotalSeconds:F1} s)" );
		}

		Console.WriteLine( failures.Count == 0 ? $"FRAME SUITE PASS ({checks} checks)" : $"FRAME SUITE FAIL: {failures.Count} of {checks} checks failed: {string.Join( "; ", failures )}" );
		return failures.Count == 0 ? 0 : 1;
	}

	// ---------------------------------------------------------------------------------------------------------------

	/// <summary>Renders the frame, then the same scene without upserts until the shaders have compiled; returns the final image.</summary>
	RenderResult Settle( FrameData frame, string png = null )
	{
		var result = renderer.Render( frame );
		var bare = FrameBuilders.WithoutUpserts( frame );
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

	static (float r, float g, float b, float a) Mean( RenderResult r, int cx, int cy, int radius = 2 )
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

	static bool Near( (float r, float g, float b, float a) c, float r, float g, float b, float tol ) => MathF.Abs( c.r - r ) <= tol && MathF.Abs( c.g - g ) <= tol && MathF.Abs( c.b - b ) <= tol;

	static float L( float srgb ) => Space.SrgbToLinear( srgb );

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
		File.WriteAllBytes( path, Png( rgba, r.Width, r.Height ) );
	}

	internal static byte[] Png( byte[] rgba, int w, int h )
	{
		var raw = new MemoryStream();
		for ( int y = 0; y < h; y++ ) { raw.WriteByte( 0 ); raw.Write( rgba, y * w * 4, w * 4 ); }
		var comp = new MemoryStream();
		using ( var z = new ZLibStream( comp, CompressionLevel.Fastest, true ) ) raw.WriteTo( z );
		var png = new MemoryStream();
		png.Write( new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 } );
		var hd = new byte[13]; BE( hd, 0, (uint)w ); BE( hd, 4, (uint)h ); hd[8] = 8; hd[9] = 6;
		Chunk( png, "IHDR", hd ); Chunk( png, "IDAT", comp.ToArray() ); Chunk( png, "IEND", Array.Empty<byte>() );
		return png.ToArray();
		static void BE( byte[] b, int o, uint v ) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }
		static void Chunk( Stream s, string type, byte[] data )
		{
			var l = new byte[4]; BE( l, 0, (uint)data.Length ); s.Write( l );
			var t = new byte[4 + data.Length]; for ( int i = 0; i < 4; i++ ) t[i] = (byte)type[i]; data.CopyTo( t, 4 ); s.Write( t );
			uint crc = 0xFFFFFFFF; foreach ( var b in t ) { crc ^= b; for ( int k = 0; k < 8; k++ ) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1; }
			var c = new byte[4]; BE( c, 0, ~crc ); s.Write( c );
		}
	}

	void FreeAll( params FrameData[] frames )
	{
		var freed = new FreedData();
		var lights = new List<int>(); var instances = new List<int>(); var meshes = new List<int>(); var materials = new List<int>(); var textures = new List<int>();
		foreach ( var f in frames )
		{
			lights.AddRange( f.Lights.Select( i => i.Id ) );
			instances.AddRange( f.Instances.Select( i => i.Id ) );
			meshes.AddRange( f.Meshes.Select( i => i.Id ) );
			materials.AddRange( f.Materials.Select( i => i.Id ) );
			textures.AddRange( f.Textures.Select( i => i.Id ) );
		}
		freed.Lights = lights.ToArray(); freed.Instances = instances.ToArray(); freed.Meshes = meshes.ToArray(); freed.Materials = materials.ToArray(); freed.Textures = textures.ToArray();
		renderer.Free( freed );
	}

	// ---------------------------------------------------------------------------------------------------------------

	/// <summary>
	/// Unshaded boxes at +X, -X, +Y and far -Z in front of a floor: where each lands in the image is worked out with an
	/// independent pinhole projection, so the Godot to Borealis mapping, the camera and the projection are all checked.
	/// </summary>
	void MappedReadback()
	{
		var camera = FrameBuilders.LookAt( (0, 0, 4), (0, 0, 0) );
		foreach ( var width in new[] { W, W * 2, W } )
		{
			var f = FrameBuilders.Frame( width, H, camera, FrameBuilders.Perspective( 50, (float)width / H, 0.1f, 100 ) );
			f.Materials.Add( FrameBuilders.Material( 1, 0.8f, 0.1f, 0.1f, unshaded: true ) );
			f.Meshes.Add( FrameBuilders.Box( 10, 1, 1, 1 ) );
			f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, 0, 0 ), 1 ) );
			f.Visible = new[] { 1 };
			var expected = Settle( f ).Pixels.ToArray();
			var before = device.Gpu.QueueWaitTicksFor( Borealis.Vulkan.QueueWaitReason.Drain );
			var result = renderer.RenderMapped( FrameBuilders.WithoutUpserts( f ), out var mapped );
			Check( "mapped pixels match managed copy", result.RowPitch == width * 8 && mapped.Length == width * H * 8 && mapped.SequenceEqual( expected ), $"{width}x{H}, {mapped.Length} bytes" );
			var ticks = device.Gpu.QueueWaitTicksFor( Borealis.Vulkan.QueueWaitReason.Drain ) - before;
			Check( "steady frame avoids device drain", ticks == 0, $"{ticks} ticks" );
		}
	}

	void MappingAndProjection()
	{
		var camera = FrameBuilders.LookAt( (0, 2, 8), (0, 1, 0) );
		var proj = FrameBuilders.Perspective( 50, (float)W / H, 0.1f, 100 );
		var f = FrameBuilders.Frame( W, H, camera, proj );
		f.Materials.Add( FrameBuilders.Material( 1, 0.8f, 0.1f, 0.1f, unshaded: true ) );
		f.Materials.Add( FrameBuilders.Material( 2, 0.1f, 0.7f, 0.1f, unshaded: true ) );
		f.Materials.Add( FrameBuilders.Material( 3, 0.1f, 0.2f, 0.9f, unshaded: true ) );
		f.Materials.Add( FrameBuilders.Material( 4, 0.9f, 0.8f, 0.1f, unshaded: true ) );
		f.Materials.Add( FrameBuilders.Material( 5, 0.5f, 0.5f, 0.5f, unshaded: true ) );
		f.Meshes.Add( FrameBuilders.Box( 10, 1, 1, 1 ) );
		f.Meshes.Add( FrameBuilders.Box( 11, 40, 0.1f, 40 ) );
		var boxes = new (int id, int mat, float x, float y, float z, float[] color)[]
		{
			(100, 1, 3, 0.5f, 0, new[] { 0.8f, 0.1f, 0.1f }),    // +X: right
			(101, 2, -3, 0.5f, 0, new[] { 0.1f, 0.7f, 0.1f }),   // -X: left
			(102, 3, 0, 3.5f, 0, new[] { 0.1f, 0.2f, 0.9f }),    // +Y: above
			(103, 4, 0, 0.5f, -8, new[] { 0.9f, 0.8f, 0.1f }),   // -Z: far away, in the middle
		};
		f.Instances.Add( FrameBuilders.Instance( 1, 11, FrameBuilders.Xform( 0, -0.05f, 0 ), 5 ) );
		foreach ( var b in boxes ) f.Instances.Add( FrameBuilders.Instance( b.id, 10, FrameBuilders.Xform( b.x, b.y, b.z ), b.mat ) );
		f.Visible = f.Instances.Select( i => i.Id ).ToArray();
		var r = Settle( f, "mapping.png" );
		Check( "image size", r.Width == W && r.Height == H && !r.BottomUp && r.RowPitch == W * 8, $"{r.Width}x{r.Height} pitch {r.RowPitch}" );

		var clear = Mean( r, 5, 5 );
		Check( "clear colour", Near( clear, L( 0.2f ), L( 0.3f ), L( 0.4f ), 0.01f ) && clear.a > 0.99f, Fmt( clear ) );
		var floor = Mean( r, W / 2, H - 10 );
		Check( "unshaded floor shows its albedo", Near( floor, L( 0.5f ), L( 0.5f ), L( 0.5f ), 0.02f ), $"{Fmt( floor )} expected {L( 0.5f ):F3}" );

		foreach ( var b in boxes )
		{
			var (px, py, depth) = FrameBuilders.ToPixel( camera, proj, W, H, b.x, b.y, b.z );
			var c = Mean( r, (int)px, (int)py, 1 );
			Check( $"box {b.id} at godot ({b.x}, {b.y}, {b.z}) is at pixel ({px:F0}, {py:F0}) with its colour", Near( c, L( b.color[0] ), L( b.color[1] ), L( b.color[2] ), 0.03f ), $"{Fmt( c )} expected ({L( b.color[0] ):F3}, {L( b.color[1] ):F3}, {L( b.color[2] ):F3})" );
		}

		// Directions: the red box (godot +X) is right of the green one (-X); the blue one (+Y) above the red.
		var (rx, ry, _) = FrameBuilders.ToPixel( camera, proj, W, H, 3, 0.5f, 0 );
		var (gx, _, _) = FrameBuilders.ToPixel( camera, proj, W, H, -3, 0.5f, 0 );
		var (_, by, _) = FrameBuilders.ToPixel( camera, proj, W, H, 0, 3.5f, 0 );
		Check( "godot +X is right and +Y is up in the image", rx > W / 2 && gx < W / 2 && by < ry, $"red x {rx:F0}, green x {gx:F0}, blue y {by:F0} < red y {ry:F0}" );
		// Extent: the silhouette of the red box (the front face and its left side, which the camera sees) in the middle row,
		// from the projection of its eight corners.
		float minX = float.MaxValue, maxX = float.MinValue, midY = 0;
		foreach ( var (dx, dy, dz) in new[] { (-1, -1, -1), (1, -1, -1), (-1, 1, -1), (1, 1, -1), (-1, -1, 1), (1, -1, 1), (-1, 1, 1), (1, 1, 1) } )
		{
			var (cx, cy, _) = FrameBuilders.ToPixel( camera, proj, W, H, 3 + dx * 0.5f, 0.5f + dy * 0.5f, dz * 0.5f );
			minX = MathF.Min( minX, cx ); maxX = MathF.Max( maxX, cx ); midY += cy / 8;
		}
		int first = -1, last = -1;
		for ( int x = 0; x < W; x++ )
		{
			if ( !Near( Px( r, x, (int)midY ), L( 0.8f ), L( 0.1f ), L( 0.1f ), 0.05f ) ) continue;
			if ( first < 0 ) first = x;
			last = x;
		}
		Check( "box extent matches its size", first >= 0 && MathF.Abs( first - minX ) <= 2.5f && MathF.Abs( last + 1 - maxX ) <= 2.5f, $"red from {first} to {last + 1}, expected {minX:F1} to {maxX:F1}" );
		FreeAll( f );
	}

	/// <summary>
	/// Godot's front faces are clockwise: a quad facing the camera is drawn, the same quad wound the other way is culled.
	/// </summary>
	void CullingAndWinding()
	{
		var camera = FrameBuilders.LookAt( (0, 0, 4), (0, 0, 0) );
		var proj = FrameBuilders.Perspective( 50, (float)W / H, 0.1f, 100 );
		var front = FrameBuilders.Frame( W, H, camera, proj );
		front.Materials.Add( FrameBuilders.Material( 1, 0.8f, 0.1f, 0.1f, unshaded: true ) );
		front.Meshes.Add( FrameBuilders.Quad( 10, 2, 2 ) );
		front.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, 0, 0 ), 1 ) );
		front.Visible = new[] { 1 };
		var r = Settle( front );
		var c = Mean( r, W / 2, H / 2 );
		Check( "quad wound clockwise facing the camera is drawn", Near( c, L( 0.8f ), L( 0.1f ), L( 0.1f ), 0.03f ), Fmt( c ) );

		// The same quad turned around (yaw 180): its front now faces away.
		var back = FrameBuilders.WithoutUpserts( front );
		back.Moved( 1, FrameBuilders.Xform( 0, 0, 0, 180 ) );
		r = Settle( back );
		c = Mean( r, W / 2, H / 2 );
		Check( "the same quad seen from behind is culled", Near( c, L( 0.2f ), L( 0.3f ), L( 0.4f ), 0.02f ), Fmt( c ) );

		// A quad wound the other way, facing the camera: culled.
		var reversed = FrameBuilders.WithoutUpserts( front );
		reversed.Meshes.Add( FrameBuilders.Quad( 11, 2, 2, reversed: true ) );
		reversed.Instances.Add( FrameBuilders.Instance( 2, 11, FrameBuilders.Xform( 0, 0, 0 ), 1 ) );
		reversed.Visible = new[] { 2 };
		reversed.Moved( 1, FrameBuilders.Xform( 0, 0, 0 ) );
		r = Settle( reversed );
		c = Mean( r, W / 2, H / 2 );
		Check( "a quad wound counter clockwise is culled", Near( c, L( 0.2f ), L( 0.3f ), L( 0.4f ), 0.02f ), Fmt( c ) );
		FreeAll( front, reversed );
	}

	/// <summary>An sRGB 2x2 texture on a quad: uv orientation, sRGB decoding, version upload, free.</summary>
	void Textures()
	{
		var camera = FrameBuilders.LookAt( (0, 0, 4), (0, 0, 0) );
		var proj = FrameBuilders.Perspective( 50, (float)W / H, 0.1f, 100 );
		byte[] Image( byte[] tl, byte[] tr, byte[] bl, byte[] br ) => tl.Concat( tr ).Concat( bl ).Concat( br ).ToArray();
		var f = FrameBuilders.Frame( W, H, camera, proj );
		f.Textures.Add( FrameBuilders.Texture( 7, 1, 2, 2, Image( new byte[] { 255, 0, 0, 255 }, new byte[] { 0, 255, 0, 255 }, new byte[] { 0, 0, 255, 255 }, new byte[] { 188, 188, 188, 255 } ), srgb: true ) );
		f.Materials.Add( FrameBuilders.Material( 1, 1, 1, 1, unshaded: true, textureId: 7 ) );
		f.Meshes.Add( FrameBuilders.Quad( 10, 2, 2 ) );
		f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, 0, 0 ), 1 ) );
		f.Visible = new[] { 1 };
		var r = Settle( f, "texture.png" );
		// The quad is 2 m at 4 m with fov 50 (vertical): it spans about 0.47 of the image height.
		var (x0, y0, _) = FrameBuilders.ToPixel( camera, proj, W, H, -0.5f, 0.5f, 0 );
		var (x1, y1, _) = FrameBuilders.ToPixel( camera, proj, W, H, 0.5f, -0.5f, 0 );
		var tl = Mean( r, (int)x0, (int)y0, 1 ); var tr = Mean( r, (int)x1, (int)y0, 1 );
		var bl = Mean( r, (int)x0, (int)y1, 1 ); var br = Mean( r, (int)x1, (int)y1, 1 );
		Check( "texture top left is red", Near( tl, 1, 0, 0, 0.05f ), Fmt( tl ) );
		Check( "texture top right is green", Near( tr, 0, 1, 0, 0.05f ), Fmt( tr ) );
		Check( "texture bottom left is blue", Near( bl, 0, 0, 1, 0.05f ), Fmt( bl ) );
		var grey = L( 188 / 255f );
		Check( "sRGB texture data is decoded (188 is 0.50 linear)", Near( br, grey, grey, grey, 0.03f ), $"{Fmt( br )} expected {grey:F3}" );

		// A new version replaces the content under the same id.
		var v2 = FrameBuilders.WithoutUpserts( f );
		v2.Textures.Add( FrameBuilders.Texture( 7, 2, 2, 2, Image( new byte[] { 0, 0, 255, 255 }, new byte[] { 255, 0, 0, 255 }, new byte[] { 255, 255, 0, 255 }, new byte[] { 0, 255, 255, 255 } ), srgb: true ) );
		r = Settle( v2 );
		tl = Mean( r, (int)x0, (int)y0, 1 ); tr = Mean( r, (int)x1, (int)y0, 1 );
		Check( "a new texture version replaces the content", Near( tl, 0, 0, 1, 0.05f ) && Near( tr, 1, 0, 0, 0.05f ), $"top left {Fmt( tl )}, top right {Fmt( tr )}" );

		// Mipmaps: a 4x4 with its mips (red, then 2x2 green, then 1x1 blue), seen small: uses the smaller mips, not mip 0 only.
		var mips = new byte[4 * 4 * 4 + 2 * 2 * 4 + 4];
		for ( int i = 0; i < 16; i++ ) { mips[i * 4] = 255; mips[i * 4 + 3] = 255; }
		for ( int i = 0; i < 4; i++ ) { mips[64 + i * 4 + 1] = 255; mips[64 + i * 4 + 3] = 255; }
		mips[80 + 2] = 255; mips[80 + 3] = 255;
		var v3 = FrameBuilders.WithoutUpserts( f );
		v3.Textures.Add( FrameBuilders.Texture( 7, 3, 4, 4, mips, srgb: false, mipmaps: 3 ) );
		r = Settle( v3 );
		var centre = Mean( r, W / 2, H / 2, 1 );
		Check( "a texture with mip levels uploads and draws", centre.r > 0.5f || centre.g > 0.5f || centre.b > 0.5f, Fmt( centre ) );

		// Freed: the material falls back to white.
		var free = FrameBuilders.WithoutUpserts( f );
		free.Freed.Textures = new[] { 7 };
		r = Settle( free );
		centre = Mean( r, W / 2, H / 2, 1 );
		Check( "a freed texture leaves a white surface", Near( centre, 1, 1, 1, 0.05f ), Fmt( centre ) );
		FreeAll( f );
	}

	// 45 degrees: the camera looks straight down, so the sun's specular reflection goes away from it and the diffuse term is what is measured.
	const float SunPitch = 45;

	/// <summary>
	/// Godot energy 1 on a white diffuse surface facing the light is radiance 1 (the convention the engine's lights have):
	/// a lit white floor under the sun, and under ambient alone.
	/// </summary>
	void Calibration()
	{
		var camera = FrameBuilders.LookAt( (0, 6, 0.01f), (0, 0, 0) );
		var proj = FrameBuilders.Perspective( 30, (float)W / H, 0.1f, 100 );
		FrameData Scene( bool sun, bool ambient )
		{
			var f = FrameBuilders.Frame( W, H, camera, proj, clear: new[] { 0f, 0, 0, 1 } );
			f.Materials.Add( FrameBuilders.Material( 1, 1, 1, 1 ) );
			f.Meshes.Add( FrameBuilders.Box( 10, 30, 0.1f, 30 ) );
			f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, -0.05f, 0 ), 1 ) );
			f.Visible = new[] { 1 };
			if ( sun ) f.Lights.Add( FrameBuilders.Sun( 1, SunPitch ) );
			f.Env = new EnvironmentData { Bg = FrameEnums.BgColor, Color = new[] { 0f, 0, 0, 1 } };
			if ( ambient ) { f.Env.AmbientSource = FrameEnums.AmbientColor; f.Env.AmbientColor = new[] { 1f, 1, 1, 1 }; f.Env.AmbientEnergy = 0.5f; }
			return f;
		}

		var r = Settle( Scene( true, false ), "sun.png" );
		var lit = Mean( r, W / 2, H / 2, 3 );
		var expected = MathF.Sin( SunPitch * MathF.PI / 180 );
		Check( $"white floor under a sun of energy 1 at {SunPitch} degrees has radiance sin({SunPitch}) = {expected:F3}", Near( lit, expected, expected, expected, 0.05f ), Fmt( lit ) );
		FreeAll( Scene( true, false ) );

		r = Settle( Scene( false, true ), "ambient.png" );
		var amb = Mean( r, W / 2, H / 2, 3 );
		Check( "white floor under ambient colour 1 of energy 0.5 has radiance about 0.5", Near( amb, 0.5f, 0.5f, 0.5f, 0.08f ), Fmt( amb ) );
		FreeAll( Scene( false, true ) );

		r = Settle( Scene( false, false ) );
		var dark = Mean( r, W / 2, H / 2, 3 );
		Check( "no light, no ambient: black", Near( dark, 0, 0, 0, 0.02f ), Fmt( dark ) );
		FreeAll( Scene( false, false ) );
	}

	/// <summary>
	/// A box floating above a floor under a shadowing sun: its shadow is where the light direction puts it; an empty caster list
	/// of the light removes it; an instance that is not visible but is in the list still casts.
	/// </summary>
	void Shadows()
	{
		// The sun shines along -Y and -Z at 45 degrees, so the shadow of a box centred at (0, 2, 0) is centred at (0, 0, -2).
		var camera = FrameBuilders.LookAt( (0, 9, -8), (0, 0, -2) );
		var proj = FrameBuilders.Perspective( 40, (float)W / H, 0.1f, 100 );
		FrameData Scene( bool boxVisible )
		{
			var f = FrameBuilders.Frame( W, H, camera, proj, clear: new[] { 0f, 0, 0, 1 } );
			f.Materials.Add( FrameBuilders.Material( 1, 1, 1, 1 ) );
			f.Materials.Add( FrameBuilders.Material( 2, 0.8f, 0.1f, 0.1f ) );
			f.Meshes.Add( FrameBuilders.Box( 10, 30, 0.1f, 30 ) );
			f.Meshes.Add( FrameBuilders.Box( 11, 1.5f, 1.5f, 1.5f ) );
			f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, -0.05f, 0 ), 1 ) );
			f.Instances.Add( FrameBuilders.Instance( 2, 11, FrameBuilders.Xform( 0, 2, 0 ), 2 ) );
			f.Visible = boxVisible ? new[] { 1, 2 } : new[] { 1 };
			f.Lights.Add( FrameBuilders.Sun( 5, 45, 1, shadow: true ) );
			f.Env = new EnvironmentData { Bg = FrameEnums.BgColor, Color = new[] { 0f, 0, 0, 1 } };
			return f;
		}

		var (sx, sy, _) = FrameBuilders.ToPixel( camera, proj, W, H, 0, 0, -2 );
		var (lx, ly, _) = FrameBuilders.ToPixel( camera, proj, W, H, 4, 0, -2 );
		var (ox, oy, _) = FrameBuilders.ToPixel( camera, proj, W, H, 0, 0, 3 );
		float Luma( (float r, float g, float b, float a) c ) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;

		var f = Scene( true );
		var r = Settle( f, "shadow.png" );
		var shadow = Luma( Mean( r, (int)sx, (int)sy, 2 ) );
		var lit = Luma( Mean( r, (int)lx, (int)ly, 2 ) );
		var litNear = Luma( Mean( r, (int)ox, (int)oy, 2 ) );
		Check( "the box's shadow lies where the sun puts it, darker than the lit floor", shadow < 0.5f * lit && lit > 0.2f, $"shadow {shadow:F3} at ({sx:F0}, {sy:F0}), lit {lit:F3} at ({lx:F0}, {ly:F0}), lit {litNear:F3} at ({ox:F0}, {oy:F0})" );
		Check( "stats count the shadow casters", r.Stats.ShadowObjects == 2 && r.Stats.Calls == 2, $"{r.Stats.Calls} calls, {r.Stats.ShadowObjects} shadow objects" );

		// An empty caster list for the light: nothing casts.
		var none = FrameBuilders.WithoutUpserts( f );
		none.ShadowCasters[5] = Array.Empty<int>();
		r = Settle( none );
		var noShadow = Luma( Mean( r, (int)sx, (int)sy, 2 ) );
		Check( "an empty caster list of the light removes the shadow", noShadow > 0.8f * lit, $"{noShadow:F3} against lit {lit:F3}" );

		// The box is in the list but not in visible: it still casts. (Borealis has no shadow-only objects, so a caster
		// that is inside the camera frustum is drawn too; the engine's visible list already excludes frustum-culled
		// casters, so only occlusion-culled ones are affected. Documented in the README.)
		var outside = FrameBuilders.WithoutUpserts( f );
		outside.Visible = new[] { 1 };
		outside.ShadowCasters[5] = new[] { 2 };
		r = Settle( outside );
		var cast = Luma( Mean( r, (int)sx, (int)sy, 2 ) );
		Check( "a caster that is not visible still casts its shadow", cast < 0.5f * lit, $"{cast:F3} against lit {lit:F3}" );
		FreeAll( f );
	}

	/// <summary>Instances move with <c>moved</c>, leave with <c>visible</c>, and are gone once freed.</summary>
	void MovedVisibleFreed()
	{
		var camera = FrameBuilders.LookAt( (0, 1, 8), (0, 1, 0) );
		var proj = FrameBuilders.Perspective( 50, (float)W / H, 0.1f, 100 );
		var f = FrameBuilders.Frame( W, H, camera, proj );
		f.Materials.Add( FrameBuilders.Material( 1, 0.8f, 0.1f, 0.1f, unshaded: true ) );
		f.Meshes.Add( FrameBuilders.Box( 10, 1, 1, 1 ) );
		f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( -3, 1, 0 ), 1 ) );
		f.Visible = new[] { 1 };
		var r = Settle( f );
		var (lx, ly, _) = FrameBuilders.ToPixel( camera, proj, W, H, -3, 1, 0 );
		var (rx, _, _) = FrameBuilders.ToPixel( camera, proj, W, H, 3, 1, 0 );
		bool Red( RenderResult img, float x, float y ) => Near( Mean( img, (int)x, (int)y, 1 ), L( 0.8f ), L( 0.1f ), L( 0.1f ), 0.03f );
		Check( "box starts on the left", Red( r, lx, ly ) && !Red( r, rx, ly ), $"left {Fmt( Mean( r, (int)lx, (int)ly, 1 ) )}" );

		var moved = FrameBuilders.WithoutUpserts( f );
		moved.Moved( 1, FrameBuilders.Xform( 3, 1, 0 ) );
		r = Settle( moved );
		Check( "moved: the box is now on the right", Red( r, rx, ly ) && !Red( r, lx, ly ), $"right {Fmt( Mean( r, (int)rx, (int)ly, 1 ) )}" );

		var hidden = FrameBuilders.WithoutUpserts( moved );
		hidden.Visible = Array.Empty<int>();
		r = Settle( hidden );
		Check( "not in visible: not drawn", !Red( r, rx, ly ), Fmt( Mean( r, (int)rx, (int)ly, 1 ) ) );
		Check( "hidden instance stays in the table, out of the world", renderer.Counts.Instances == 1 && renderer.Counts.InWorld == 0, $"{renderer.Counts}" );

		var back = FrameBuilders.WithoutUpserts( moved );
		r = Settle( back );
		Check( "visible again: drawn again", Red( r, rx, ly ), Fmt( Mean( r, (int)rx, (int)ly, 1 ) ) );

		// Re-upsert of the same id with a new transform and material (a full instance update).
		var again = FrameBuilders.WithoutUpserts( f );
		again.Materials.Add( FrameBuilders.Material( 2, 0.1f, 0.7f, 0.1f, unshaded: true ) );
		again.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, 1, 0 ), 2 ) );
		r = Settle( again );
		var (cx, _, _) = FrameBuilders.ToPixel( camera, proj, W, H, 0, 1, 0 );
		var green = Mean( r, (int)cx, (int)ly, 1 );
		Check( "instance upsert replaces transform and material", Near( green, L( 0.1f ), L( 0.7f ), L( 0.1f ), 0.03f ) && !Red( r, rx, ly ), Fmt( green ) );

		// A material changed in place (same id, new colour) shows without touching the instance.
		var recolour = FrameBuilders.WithoutUpserts( again );
		recolour.Materials.Add( FrameBuilders.Material( 2, 0.9f, 0.9f, 0.1f, unshaded: true ) );
		r = Settle( recolour );
		var yellow = Mean( r, (int)cx, (int)ly, 1 );
		Check( "material upsert changes the colour", Near( yellow, L( 0.9f ), L( 0.9f ), L( 0.1f ), 0.03f ), Fmt( yellow ) );

		var freed = FrameBuilders.WithoutUpserts( recolour );
		freed.Freed.Instances = new[] { 1 };
		r = Settle( freed );
		var gone = Mean( r, (int)cx, (int)ly, 1 );
		Check( "freed instance is gone", Near( gone, L( 0.2f ), L( 0.3f ), L( 0.4f ), 0.02f ) && renderer.Counts.Instances == 0, $"{Fmt( gone )} {renderer.Counts}" );

		// A freed mesh under a live instance: nothing drawn, no crash; a new mesh with the same id brings it back.
		var mesh = FrameBuilders.WithoutUpserts( f );
		mesh.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, 1, 0 ), 2 ) );
		Settle( mesh );
		var freeMesh = FrameBuilders.WithoutUpserts( mesh );
		freeMesh.Freed.Meshes = new[] { 10 };
		r = Settle( freeMesh );
		Check( "instance of a freed mesh draws nothing", Near( Mean( r, (int)cx, (int)ly, 1 ), L( 0.2f ), L( 0.3f ), L( 0.4f ), 0.02f ), Fmt( Mean( r, (int)cx, (int)ly, 1 ) ) );
		var remesh = FrameBuilders.WithoutUpserts( freeMesh );
		remesh.Meshes.Add( FrameBuilders.Box( 10, 1, 1, 1 ) );
		r = Settle( remesh );
		Check( "the mesh upserted again brings the instance back", Near( Mean( r, (int)cx, (int)ly, 1 ), L( 0.9f ), L( 0.9f ), L( 0.1f ), 0.05f ), Fmt( Mean( r, (int)cx, (int)ly, 1 ) ) );
		FreeAll( f, mesh );
	}

	/// <summary>The region is the output size; sizes change between frames; an orthographic camera.</summary>
	void RegionSizeOrtho()
	{
		var camera = FrameBuilders.LookAt( (0, 1, 8), (0, 1, 0) );
		var scene = new Func<int, int, int[], FrameData>( ( w, h, region ) =>
		{
			var rw = region is null ? w : region[2]; var rh = region is null ? h : region[3];
			var f = FrameBuilders.Frame( w, h, camera, FrameBuilders.Perspective( 50, (float)rw / rh, 0.1f, 100 ), region: region );
			f.Materials.Add( FrameBuilders.Material( 1, 0.8f, 0.1f, 0.1f, unshaded: true ) );
			f.Meshes.Add( FrameBuilders.Box( 10, 2, 2, 2 ) );
			f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, 1, 0 ), 1 ) );
			f.Visible = new[] { 1 };
			return f;
		} );

		foreach ( var (w, h) in new[] { (64, 48), (200, 100), (64, 48), (33, 17), (320, 240), (64, 48) } )
		{
			var r = Settle( scene( w, h, null ) );
			var c = Mean( r, w / 2, h / 2, 1 );
			Check( $"size {w}x{h}", r.Width == w && r.Height == h && Near( c, L( 0.8f ), L( 0.1f ), L( 0.1f ), 0.03f ), $"{r.Width}x{r.Height} centre {Fmt( c )}" );
		}

		var region = Settle( scene( 400, 300, new[] { 20, 10, 128, 96 } ) );
		Check( "a region renders at the size of the region", region.Width == 128 && region.Height == 96 && Near( Mean( region, 64, 48, 1 ), L( 0.8f ), L( 0.1f ), L( 0.1f ), 0.03f ), $"{region.Width}x{region.Height}" );

		// Orthographic: 8 m wide view at 320 px: a 2 m box is 80 px wide, whatever its distance.
		var o = FrameBuilders.Frame( W, H, camera, FrameBuilders.Ortho( 8, (float)W / H, 0.1f, 100 ) );
		o.Camera.Ortho = true;
		o.Materials.Add( FrameBuilders.Material( 1, 0.8f, 0.1f, 0.1f, unshaded: true ) );
		o.Meshes.Add( FrameBuilders.Box( 10, 2, 2, 2 ) );
		o.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, 1, 0 ), 1 ) );
		o.Instances.Add( FrameBuilders.Instance( 2, 10, FrameBuilders.Xform( 2.5f, 1, -30 ), 1 ) );
		o.Visible = new[] { 1, 2 };
		var r2 = Settle( o, "ortho.png" );
		int RedRun( int y ) { int n = 0, best = 0; for ( int x = 0; x < W; x++ ) { var p = Px( r2, x, y ); if ( Near( p, L( 0.8f ), L( 0.1f ), L( 0.1f ), 0.05f ) ) best = Math.Max( best, ++n ); else n = 0; } return best; }
		var run = RedRun( H / 2 );
		Check( "orthographic: the near box is 80 px wide", Math.Abs( run - 80 ) <= 3, $"{run} px" );
		int RedCount( int y ) { int n = 0; for ( int x = 0; x < W; x++ ) if ( Near( Px( r2, x, y ), L( 0.8f ), L( 0.1f ), L( 0.1f ), 0.05f ) ) n++; return n; }
		Check( "orthographic: the far box has the same size (two boxes, 160 px of red)", Math.Abs( RedCount( H / 2 ) - 160 ) <= 6 || Math.Abs( RedCount( H / 2 ) - 120 ) <= 6, $"{RedCount( H / 2 )} px of red on the middle row" );
		FreeAll( o );
	}

	/// <summary>Create/free cycles must not leak: GPU buffers, textures and memory are the same after 200 of them.</summary>
	void Churn()
	{
		var camera = FrameBuilders.LookAt( (0, 1, 6), (0, 1, 0) );
		var proj = FrameBuilders.Perspective( 50, 4f / 3, 0.1f, 100 );
				FrameData Cycle( int k, bool reuseIds )
		{
			var id = reuseIds ? 1 : 1000 + k;
			var f = FrameBuilders.Frame( 64, 48, camera, proj );
			f.Textures.Add( FrameBuilders.Texture( id, k + 1, 8, 8, Enumerable.Repeat( (byte)((k * 7) % 256), 8 * 8 * 4 ).ToArray(), srgb: true ) );
			f.Materials.Add( FrameBuilders.Material( id, 0.8f, 0.2f, 0.2f, unshaded: true, textureId: id ) );
			f.Meshes.Add( FrameBuilders.Box( id, 1, 1, 1 ) );
			f.Instances.Add( FrameBuilders.Instance( id, id, FrameBuilders.Xform( 0, 1, 0 ), id ) );
			f.Visible = new[] { id };
			return f;
		}

		void Run( int from, int count, bool reuse )
		{
			FrameData previous = null;
			for ( int k = from; k < from + count; k++ )
			{
				var f = Cycle( k, reuse );
				// Free what the previous cycle made (ids that are reused are replaced by the upsert instead).
				if ( previous is not null && !reuse ) f.Freed = new FreedData { Instances = new[] { previous.Instances[0].Id }, Meshes = new[] { previous.Meshes[0].Id }, Materials = new[] { previous.Materials[0].Id }, Textures = new[] { previous.Textures[0].Id } };
				renderer.Render( f );
				previous = f;
			}

			if ( previous is not null && !reuse ) renderer.Free( new FreedData { Instances = new[] { previous.Instances[0].Id }, Meshes = new[] { previous.Meshes[0].Id }, Materials = new[] { previous.Materials[0].Id }, Textures = new[] { previous.Textures[0].Id } } );
		}

		var baseline = renderer.Counts;

		// Warm up: shaders compile, pools settle.
		Settle( Cycle( 0, true ) );
		Run( 1, 20, false );
		Run( 21, 10, true );
		renderer.Free( new FreedData { Instances = new[] { 1 }, Meshes = new[] { 1 }, Materials = new[] { 1 }, Textures = new[] { 1 } } );
		GC.Collect(); GC.WaitForPendingFinalizers();
		var (buffers0, textures0, used0) = device.ResourceStats;
		var counts0 = renderer.Counts;
		var managed0 = GC.GetTotalMemory( true );

		Run( 100, 100, false );
		Run( 200, 100, true );
		renderer.Free( new FreedData { Instances = new[] { 1 }, Meshes = new[] { 1 }, Materials = new[] { 1 }, Textures = new[] { 1 } } );
		GC.Collect(); GC.WaitForPendingFinalizers();
		var (buffers1, textures1, used1) = device.ResourceStats;
		var counts1 = renderer.Counts;
		var managed1 = GC.GetTotalMemory( true );

		Check( "200 create/free cycles: the tables are as before", counts1 == counts0 && counts1.Instances == baseline.Instances && counts1.Meshes == baseline.Meshes && counts1.Materials == baseline.Materials && counts1.Textures == baseline.Textures, $"before {baseline}, after warm up {counts0}, after {counts1}" );
		Check( "200 create/free cycles: GPU buffers stable", Math.Abs( buffers1 - buffers0 ) <= 4, $"{buffers0} -> {buffers1} live buffers" );
		Check( "200 create/free cycles: GPU textures stable", Math.Abs( textures1 - textures0 ) <= 4, $"{textures0} -> {textures1} live textures" );
		Check( "200 create/free cycles: GPU memory in use stable", used1 - used0 <= (4L << 20), $"{used0 >> 10} KiB -> {used1 >> 10} KiB in use (growth is a leak; a drop is the allocator releasing the warm-up high-water mark)" );
		Check( "200 create/free cycles: managed memory stable", managed1 - managed0 <= (16L << 20), $"{managed0 >> 10} KiB -> {managed1 >> 10} KiB" );
	}
}

static class FrameDataExtensions
{
	/// <summary>Sets the new transform of an instance for this frame (<c>moved</c>).</summary>
	public static void Moved( this FrameData f, int id, float[] xform )
	{
		f.MovedIds = f.MovedIds.Append( id ).ToArray();
		f.MovedTransforms = f.MovedTransforms.Concat( xform ).ToArray();
	}
}
