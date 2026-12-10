using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Borealis;
using Borealis.Backend;
using Iron.Borealis;
using Sandbox;

/// <summary>
/// The geometry features through <see cref="SceneRenderer"/>: lines and points, vertex colours, multimeshes, skinned meshes,
/// blend shapes, instance alpha and the wireframe debug draw, each with checks on real pixels. Run with <c>--geometry</c>.
/// </summary>
sealed class GeometrySuite
{
	const int W = 400, H = 300;
	readonly SceneRenderer renderer;
	readonly BorealisDevice device;
	readonly string outDir;
	readonly TimeSpan timeout;
	readonly List<string> failures = new();
	int checks;

	public GeometrySuite( BorealisDevice device, SceneRenderer renderer, string outDir, TimeSpan timeout )
	{
		this.device = device;
		this.renderer = renderer;
		this.outDir = outDir;
		this.timeout = timeout;
	}

	public int Run()
	{
		var tests = new (string Name, Action Body)[]
		{
			("lines, strips and points", LinesAndPoints),
			("vertex colours and second uv", VertexColors),
			("vertex colour gradient", VertexGradient),
			("multimesh", MultiMesh),
			("skinned strip", Skinning),
			("blend shape", BlendShape),
			("billboard of a deformed mesh", BillboardDeformed),
			("instance alpha", Alpha),
			("wireframe", Wireframe),
			("churn", Churn),
		};
		foreach ( var (name, body) in tests )
		{
			Console.WriteLine( $"== {name}" );
			var clock = Stopwatch.StartNew();
			try { body(); }
			catch ( Exception e ) { Check( $"{name} did not throw", false, e.ToString() ); }
			Console.WriteLine( $"   ({clock.Elapsed.TotalSeconds:F1} s)" );
		}

		Console.WriteLine( failures.Count == 0 ? $"GEOMETRY SUITE PASS ({checks} checks)" : $"GEOMETRY SUITE FAIL: {failures.Count} of {checks} checks failed: {string.Join( "; ", failures )}" );
		return failures.Count == 0 ? 0 : 1;
	}

	void Check( string what, bool ok, string measured )
	{
		checks++;
		Console.WriteLine( $"  [{(ok ? "ok" : "FAIL")}] {what}: {measured}" );
		if ( !ok ) failures.Add( what );
	}

	static float L( float srgb ) => Iron.Borealis.Space.SrgbToLinear( srgb );

	// ---------------------------------------------------------------------------------------------------------------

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

	/// <summary>
	/// Surface shaders compile and build their pipelines in the background and draw a stand-in meanwhile without telling
	/// <c>ShadersPending</c>: keep rendering until <paramref name="ready"/> holds for the image (the check that follows then
	/// asserts the same pixels), or the timeout passes and the check reports the last image.
	/// </summary>
	RenderResult SettleUntil( FrameData frame, Func<RenderResult, bool> ready, string png = null )
	{
		var bare = FrameBuilders.WithoutUpserts( frame );
		var result = renderer.Render( frame );
		var clock = Stopwatch.StartNew();
		while ( !ready( result ) && clock.Elapsed < timeout )
		{
			System.Threading.Thread.Sleep( 100 );
			result = renderer.Render( bare );
		}

		if ( png is not null ) WritePng( result, Path.Combine( outDir, png ) );
		return result;
	}

	static (float r, float g, float b, float a) Px( RenderResult r, int x, int y )
	{
		x = Math.Clamp( x, 0, r.Width - 1 ); y = Math.Clamp( y, 0, r.Height - 1 );
		var half = MemoryMarshal.Cast<byte, Half>( r.Pixels.Span );
		var p = y * r.Width * 4 + x * 4;
		return ((float)half[p], (float)half[p + 1], (float)half[p + 2], (float)half[p + 3]);
	}

	static bool Near( (float r, float g, float b, float a) c, float r, float g, float b, float tol ) => MathF.Abs( c.r - r ) <= tol && MathF.Abs( c.g - g ) <= tol && MathF.Abs( c.b - b ) <= tol;

	static string Fmt( (float r, float g, float b, float a) c ) => $"({c.r:F3}, {c.g:F3}, {c.b:F3})";

	/// <summary>Whether a pixel within <paramref name="radius"/> of (x, y) has the colour.</summary>
	static bool Any( RenderResult r, float x, float y, int radius, float cr, float cg, float cb, float tol )
	{
		for ( int dy = -radius; dy <= radius; dy++ )
			for ( int dx = -radius; dx <= radius; dx++ )
				if ( Near( Px( r, (int)MathF.Round( x ) + dx, (int)MathF.Round( y ) + dy ), cr, cg, cb, tol ) ) return true;
		return false;
	}

	void WritePng( RenderResult r, string path )
	{
		Directory.CreateDirectory( Path.GetDirectoryName( path ) );
		var rgba = new byte[r.Width * r.Height * 4];
		for ( int y = 0; y < r.Height; y++ )
			for ( int x = 0; x < r.Width; x++ )
			{
				var p = Px( r, x, y );
				var o = (y * r.Width + x) * 4;
				rgba[o] = (byte)MathF.Round( Iron.Borealis.Space.LinearToSrgb( Math.Clamp( p.r, 0, 1 ) ) * 255 );
				rgba[o + 1] = (byte)MathF.Round( Iron.Borealis.Space.LinearToSrgb( Math.Clamp( p.g, 0, 1 ) ) * 255 );
				rgba[o + 2] = (byte)MathF.Round( Iron.Borealis.Space.LinearToSrgb( Math.Clamp( p.b, 0, 1 ) ) * 255 );
				rgba[o + 3] = 255;
			}
		File.WriteAllBytes( path, FrameSuite.Png( rgba, r.Width, r.Height ) );
	}

	static readonly float[] Clear = { 0.2f, 0.3f, 0.4f, 1f };
	static (float r, float g, float b) ClearLin => (L( 0.2f ), L( 0.3f ), L( 0.4f ));

	/// <summary>A frame looking at the origin from (0, 0, 6) with the clear colour above.</summary>
	static FrameData Front( float[] camera = null )
	{
		var cam = camera ?? FrameBuilders.LookAt( (0, 0, 6), (0, 0, 0) );
		return FrameBuilders.Frame( W, H, cam, FrameBuilders.Perspective( 50, (float)W / H, 0.1f, 100 ), Clear );
	}

	static MaterialData Unshaded( int id, float r, float g, float b, float a = 1 )
	{
		var m = FrameBuilders.Material( id, r, g, b, unshaded: true );
		m.Params["albedo"] = new[] { r, g, b, a };
		return m;
	}

	/// <summary>A shader material (not StandardMaterial3D): colour parameter only, as the editor's gizmos are.</summary>
	static MaterialData Shader( int id, float r, float g, float b, float a = 1 )
	{
		var m = new MaterialData { Id = id, Valid = true, Code = "shader_type spatial;" };
		m.Params["albedo"] = new[] { r, g, b, a };
		return m;
	}

	static float[] Pix( float[] cam, float[] proj, float x, float y, float z )
	{
		var (px, py, _) = FrameBuilders.ToPixel( cam, proj, W, H, x, y, z );
		return new[] { px, py };
	}

	// ---------------------------------------------------------------------------------------------------------------

	void LinesAndPoints()
	{
		var camera = FrameBuilders.LookAt( (0, 5, 3), (0, 0, 0) );
		var f = Front( camera );
		var proj = f.Camera.Proj;
		f.Materials.Add( Shader( 1, 1, 1, 1 ) );       // white lines
		f.Materials.Add( Shader( 2, 1, 0.1f, 0.1f ) ); // red strip
		f.Materials.Add( Shader( 3, 0.1f, 1, 0.1f ) ); // green points

		// An editor like grid on y = 0: lines along X and Z.
		var grid = new List<float>();
		for ( int i = -3; i <= 3; i++ )
		{
			grid.AddRange( new float[] { -3, 0, i, 3, 0, i } );
			grid.AddRange( new float[] { i, 0, -3, i, 0, 3 } );
		}

		f.Meshes.Add( new MeshData { Id = 10, Surfaces = { new SurfaceData { Prim = FrameEnums.PrimLines, Pos = grid.ToArray(), Mat = 1 } } } );
		// A line strip (a "V") above the grid and a few points.
		f.Meshes.Add( new MeshData { Id = 11, Surfaces = { new SurfaceData { Prim = FrameEnums.PrimLineStrip, Pos = new float[] { -2, 1, 0, 0, 2, 0, 2, 1, 0 }, Mat = 2 } } } );
		f.Meshes.Add( new MeshData { Id = 12, Surfaces = { new SurfaceData { Prim = FrameEnums.PrimPoints, Pos = new float[] { -2, 0.5f, -2, 2, 0.5f, -2 }, Mat = 3 } } } );
		f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Identity() ) );
		f.Instances.Add( FrameBuilders.Instance( 2, 11, FrameBuilders.Identity() ) );
		f.Instances.Add( FrameBuilders.Instance( 3, 12, FrameBuilders.Identity() ) );
		f.Visible = new[] { 1, 2, 3 };
		var r = Settle( f, "geometry-lines.png" );

		var white = (L( 1 ), L( 1 ), L( 1 ));
		var onLines = 0; var total = 0;
		for ( int i = -3; i <= 3; i++ )
		{
			foreach ( var t in new[] { -2.4f, -1.1f, 0.3f, 1.7f, 2.6f } )
			{
				// along X at z = i and along Z at x = i
				foreach ( var (x, z) in new[] { (t, (float)i), ((float)i, t) } )
				{
					var p = Pix( camera, proj, x, 0, z );
					if ( p[0] < 2 || p[1] < 2 || p[0] > W - 3 || p[1] > H - 3 ) continue; // outside the image
					total++;
					if ( Any( r, p[0], p[1], 1, white.Item1, white.Item2, white.Item3, 0.1f ) ) onLines++;
					else Console.WriteLine( $"    miss at godot ({x}, 0, {z}) pixel {p[0]:F1},{p[1]:F1}: {Fmt( Px( r, (int)MathF.Round( p[0] ), (int)MathF.Round( p[1] ) ) )}" );
				}
			}
		}

		Check( "every sampled point of the 14 grid lines is drawn white (within 1 px)", onLines == total, $"{onLines} of {total}" );
		// Between two lines the clear colour shows: the middle of the cell (0.5, 0, 0.5).
		var cell = Pix( camera, proj, 0.5f, 0, 0.5f );
		var cellPixel = Px( r, (int)cell[0], (int)cell[1] );
		Check( "the middle of a grid cell is the clear colour", Near( cellPixel, ClearLin.r, ClearLin.g, ClearLin.b, 0.02f ), Fmt( cellPixel ) );
		// Width: perpendicular to the line at z = 0 (a horizontal line in the image), pixels 4 px away are the clear colour.
		var mid = Pix( camera, proj, 0.5f, 0, 0 );
		var above = Px( r, (int)mid[0], (int)mid[1] - 4 );
		var below = Px( r, (int)mid[0], (int)mid[1] + 4 );
		var rows = 0;
		for ( int dy = -4; dy <= 4; dy++ ) if ( Near( Px( r, (int)mid[0], (int)MathF.Round( mid[1] ) + dy ), white.Item1, white.Item2, white.Item3, 0.1f ) ) rows++;
		Check( "a line is 1 to 3 pixels wide", rows >= 1 && rows <= 3, $"{rows} white rows at x {mid[0]:F0}" );
		Check( "pixels 4 px beside a line are not the line", !Near( above, white.Item1, white.Item2, white.Item3, 0.1f ) && !Near( below, white.Item1, white.Item2, white.Item3, 0.1f ), $"{Fmt( above )} / {Fmt( below )}" );

		var red = (L( 1 ), L( 0.1f ), L( 0.1f ));
		var strip = 0; var stripTotal = 0;
		foreach ( var t in new[] { 0.1f, 0.35f, 0.6f, 0.9f } )
		{
			// both legs of the V: (-2,1) to (0,2) and (0,2) to (2,1)
			foreach ( var (x, y) in new[] { (-2 + 2 * t, 1 + t), (2 * t, 2 - t) } )
			{
				var p = Pix( camera, proj, x, y, 0 );
				stripTotal++;
				if ( Any( r, p[0], p[1], 1, red.Item1, red.Item2, red.Item3, 0.1f ) ) strip++;
			}
		}

		Check( "the line strip is drawn red along both legs", strip == stripTotal, $"{strip} of {stripTotal}" );
		var green = (L( 0.1f ), L( 1 ), L( 0.1f ));
		var dots = 0;
		foreach ( var x in new[] { -2f, 2f } )
		{
			var p = Pix( camera, proj, x, 0.5f, -2 );
			if ( Any( r, p[0], p[1], 0, green.Item1, green.Item2, green.Item3, 0.1f ) ) dots++;
		}

		Check( "points are drawn as green dots", dots == 2, $"{dots} of 2" );
		Check( "stats count segments and points", r.Stats.Primitives == 14 + 2 + 2 && r.Stats.Calls == 3, $"calls {r.Stats.Calls}, primitives {r.Stats.Primitives}" );

		// Moving the instance moves its lines: the strip one metre to the right.
		var moved = FrameBuilders.WithoutUpserts( f );
		moved.MovedIds = new[] { 2 };
		moved.MovedTransforms = FrameBuilders.Xform( 1, 0, 0 );
		r = Settle( moved );
		var shifted = Pix( camera, proj, 1.0f, 2, 0 );
		var old = Pix( camera, proj, 0.0f, 2, 0 );
		Check( "a moved line instance is drawn at its new place", Any( r, shifted[0], shifted[1], 1, red.Item1, red.Item2, red.Item3, 0.1f ) && !Any( r, old[0], old[1] - 8, 1, red.Item1, red.Item2, red.Item3, 0.1f ), $"apex at {shifted[0]:F0},{shifted[1]:F0}" );
	}

	// ---------------------------------------------------------------------------------------------------------------

	static MeshData ColoredQuad( int id, float[] rgbaLinear, int material )
	{
		var q = FrameBuilders.Quad( id, 2, 2, material );
		var s = q.Surfaces[0];
		s.Col = new float[16];
		for ( int v = 0; v < 4; v++ ) Array.Copy( rgbaLinear, 0, s.Col, v * 4, 4 );
		return q;
	}

	void VertexColors()
	{
		var camera = FrameBuilders.LookAt( (0, 0, 6), (0, 0, 0) );
		var f = Front( camera );
		var standard = FrameBuilders.Material( 1, 1, 1, 1, unshaded: true );
		standard.Flags["color"] = true;
		var plain = FrameBuilders.Material( 2, 1, 1, 1, unshaded: true );
		f.Materials.Add( standard );
		f.Materials.Add( plain );
		// Linear vertex colour (0.25, 0.5, 1).
		f.Meshes.Add( ColoredQuad( 10, new[] { 0.25f, 0.5f, 1f, 1f }, 1 ) );
		f.Meshes.Add( ColoredQuad( 11, new[] { 0.25f, 0.5f, 1f, 1f }, 2 ) );
		f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( -1.5f, 0, 0 ) ) );
		f.Instances.Add( FrameBuilders.Instance( 2, 11, FrameBuilders.Xform( 1.5f, 0, 0 ) ) );
		f.Visible = new[] { 1, 2 };
		var a = Pix( camera, f.Camera.Proj, -1.5f, 0, 0 );
		var b = Pix( camera, f.Camera.Proj, 1.5f, 0, 0 );
		// A quad of one colour: linear (0.25, 0.5, 1) on an unshaded material.
		var r = Settle( f, "geometry-vertex-colors.png" );
		var c1 = Px( r, (int)a[0], (int)a[1] );
		var c2 = Px( r, (int)b[0], (int)b[1] );
		Check( "vertex colour as albedo: a mesh of one colour shows it (linear 0.25, 0.5, 1, unshaded)", Near( c1, 0.25f, 0.5f, 1f, 0.03f ), Fmt( c1 ) );
		Check( "a material without the flag draws plain", Near( c2, 1, 1, 1, 0.03f ), Fmt( c2 ) );
	}

	/// <summary>A quad whose left vertices are red and right vertices blue (linear), its colours set from the vertex positions.</summary>
	static MeshData GradientQuad( int id, int material )
	{
		var q = FrameBuilders.Quad( id, 2, 2, material );
		var s = q.Surfaces[0];
		s.Col = new float[s.Pos.Length / 3 * 4];
		for ( int v = 0; v < s.Pos.Length / 3; v++ )
		{
			var right = s.Pos[v * 3] > 0;
			s.Col[v * 4] = right ? 0 : 1; s.Col[v * 4 + 1] = 0; s.Col[v * 4 + 2] = right ? 1 : 0; s.Col[v * 4 + 3] = 1;
		}

		return q;
	}

	void VertexGradient()
	{
		var camera = FrameBuilders.LookAt( (0, 0, 6), (0, 0, 0) );
		var f = Front( camera );
		var unlit = FrameBuilders.Material( 1, 1, 1, 1, unshaded: true );
		unlit.Flags["color"] = true;
		var lit = FrameBuilders.Material( 2, 1, 1, 1 );
		lit.Flags["color"] = true;
		f.Materials.Add( unlit );
		f.Materials.Add( lit );
		f.Meshes.Add( GradientQuad( 10, 1 ) );
		f.Meshes.Add( GradientQuad( 11, 2 ) );
		f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( -1.5f, 1.2f, 0 ) ) );
		f.Instances.Add( FrameBuilders.Instance( 2, 11, FrameBuilders.Xform( 1.5f, -1.2f, 0 ) ) );
		f.Lights.Add( MaterialBuilders.SunDir( 1, 0, 0, -1, 2 ) );
		f.Visible = new[] { 1, 2 };
		var r = Settle( f, "geometry-vertex-gradient.png" );
		foreach ( var (name, x, y) in new[] { ("unshaded", -1.5f, 1.2f), ("lit", 1.5f, -1.2f) } )
		{
			var l = Pix( camera, f.Camera.Proj, x - 0.8f, y, 0 );
			var m = Pix( camera, f.Camera.Proj, x, y, 0 );
			var rr = Pix( camera, f.Camera.Proj, x + 0.8f, y, 0 );
			var cl = Px( r, (int)l[0], (int)l[1] );
			var cm = Px( r, (int)m[0], (int)m[1] );
			var cr = Px( r, (int)rr[0], (int)rr[1] );
			Check( $"vertex colour gradient ({name}): red towards the left edge, blue towards the right", cl.r > 3 * cl.b && cl.r > 0.05f && cr.b > 3 * cr.r && cr.b > 0.05f, $"{Fmt( cl )} / {Fmt( cr )}" );
			Check( $"vertex colour gradient ({name}): the middle is a mix of both, not the mean everywhere", cm.r > 0.02f && cm.b > 0.02f && cl.r > 1.5f * cm.r && cr.b > 1.5f * cm.b, $"{Fmt( cl )} / {Fmt( cm )} / {Fmt( cr )}" );
			Check( $"vertex colour gradient ({name}): no green", cl.g < 0.03f && cm.g < 0.03f && cr.g < 0.03f, $"{cl.g:F3} {cm.g:F3} {cr.g:F3}" );
		}
	}

	// ---------------------------------------------------------------------------------------------------------------

	static MultiMeshData Grid( int id, int mesh, int columns, int rows, int count, bool colors )
	{
		var stride = colors ? 16 : 12;
		var data = new float[columns * rows * stride];
		for ( int i = 0; i < columns * rows; i++ )
		{
			int cx = i % columns, cy = i / columns;
			var s = i * stride;
			// rows of the 3x4 matrix: identity basis scaled by 0.5, then the origin
			data[s] = 0.5f; data[s + 3] = (cx - (columns - 1) / 2f) * 0.6f;
			data[s + 5] = 0.5f; data[s + 7] = (cy - (rows - 1) / 2f) * 0.5f;
			data[s + 10] = 0.5f; data[s + 11] = 0;
			if ( colors ) { data[s + 12] = cx / (float)(columns - 1); data[s + 13] = 1 - cy / (float)(rows - 1); data[s + 14] = 0.2f; data[s + 15] = 1; }
		}

		return new MultiMeshData { Id = id, Mesh = mesh, Count = count, Capacity = columns * rows, Stride = stride, HasColor = colors, ColorOffset = 12, Data = data };
	}

	void MultiMesh()
	{
		var camera = FrameBuilders.LookAt( (0, 0, 9), (0, 0, 0) );
		var f = Front( camera );
		f.Materials.Add( FrameBuilders.Material( 1, 1, 1, 1, unshaded: true ) );
		f.Meshes.Add( FrameBuilders.Box( 10, 1, 1, 1 ) );
		f.MultiMeshes.Add( Grid( 20, 10, 10, 10, 100, true ) );
		var inst = FrameBuilders.Instance( 1, 10, FrameBuilders.Identity(), 1 );
		inst.MultiMesh = 20;
		f.Instances.Add( inst );
		f.Visible = new[] { 1 };
		var r = Settle( f, "geometry-multimesh.png" );
		Check( "multimesh of 100 cubes: 100 draw calls", r.Stats.Calls == 100 && r.Stats.Primitives == 100 * 12, $"calls {r.Stats.Calls}, primitives {r.Stats.Primitives}" );
		var bad = 0;
		for ( int i = 0; i < 100; i++ )
		{
			int cx = i % 10, cy = i / 10;
			var x = (cx - 4.5f) * 0.6f; var y = (cy - 4.5f) * 0.5f;
			var p = Pix( camera, f.Camera.Proj, x, y, 0.25f );
			var c = Px( r, (int)p[0], (int)p[1] );
			// per placement colour (r = cx / 9, g = 1 - cy / 9, b = 0.2) times the white material, drawn unshaded
			if ( !Near( c, cx / 9f, 1 - cy / 9f, 0.2f, 0.04f ) ) { bad++; if ( bad < 4 ) Console.WriteLine( $"    cube {i} at pixel {p[0]:F0},{p[1]:F0}: {Fmt( c )} expected ({cx / 9f:F2}, {1 - cy / 9f:F2}, 0.20)" ); }
		}

		Check( "each of the 100 cubes is at its place with its own colour", bad == 0, $"{bad} wrong" );
		var between = Pix( camera, f.Camera.Proj, 0f, 0.25f, 0.25f );
		var gapPixel = Px( r, (int)between[0], (int)between[1] );
		Check( "between two columns of cubes is the clear colour", Near( gapPixel, ClearLin.r, ClearLin.g, ClearLin.b, 0.02f ), Fmt( gapPixel ) );

		// Fewer instances: only the first 40 (the bottom four rows) remain.
		var fewer = FrameBuilders.WithoutUpserts( f );
		fewer.MultiMeshes.Add( Grid( 20, 10, 10, 10, 40, true ) );
		r = Settle( fewer, "geometry-multimesh-40.png" );
		var top = Pix( camera, f.Camera.Proj, 0.3f - 0.3f + (0 - 4.5f) * 0.6f, (9 - 4.5f) * 0.5f, 0.25f );
		var topPixel = Px( r, (int)top[0], (int)top[1] );
		var bottom = Pix( camera, f.Camera.Proj, (0 - 4.5f) * 0.6f, (0 - 4.5f) * 0.5f, 0.25f );
		var bottomPixel = Px( r, (int)bottom[0], (int)bottom[1] );
		Check( "count 40: the cubes of the top row are gone and the bottom row stays", r.Stats.Calls == 40 && Near( topPixel, ClearLin.r, ClearLin.g, ClearLin.b, 0.02f ) && !Near( bottomPixel, ClearLin.r, ClearLin.g, ClearLin.b, 0.05f ), $"calls {r.Stats.Calls}, top {Fmt( topPixel )}, bottom {Fmt( bottomPixel )}" );

		// The instance's own transform applies on top of the placements: moved up by 1.
		var moved = FrameBuilders.WithoutUpserts( fewer );
		moved.MovedIds = new[] { 1 };
		moved.MovedTransforms = FrameBuilders.Xform( 0, 1, 0 );
		r = Settle( moved );
		var shifted = Pix( camera, f.Camera.Proj, (0 - 4.5f) * 0.6f, (0 - 4.5f) * 0.5f + 1, 0.25f );
		var shiftedPixel = Px( r, (int)shifted[0], (int)shifted[1] );
		Check( "moving the multimesh instance moves every placement", Near( shiftedPixel, 0f, 1f, 0.2f, 0.05f ), $"{Fmt( shiftedPixel )} at {shifted[0]:F0},{shifted[1]:F0}" );
	}

	// ---------------------------------------------------------------------------------------------------------------

	/// <summary>A strip in the XY plane facing +Z, 0.4 wide, three rows of vertices at y = 0, 1 and 2, bound to two bones.</summary>
	static MeshData Strip( int id, int material )
	{
		float[] pos = new float[18], nrm = new float[18];
		var bones = new int[12]; var weights = new float[12];
		for ( int row = 0; row < 3; row++ )
			for ( int side = 0; side < 2; side++ )
			{
				var v = row * 2 + side;
				pos[v * 3] = side == 0 ? -0.2f : 0.2f; pos[v * 3 + 1] = row; pos[v * 3 + 2] = 0;
				nrm[v * 3 + 2] = 1;
				// bone 0 below, bone 1 above, the middle row shared
				bones[v * 2] = 0; bones[v * 2 + 1] = 1;
				var w1 = row == 0 ? 0 : row == 1 ? 0.5f : 1;
				weights[v * 2] = 1 - w1; weights[v * 2 + 1] = w1;
			}

		// Eight influences would also do; two per vertex are padded to four.
		var b4 = new int[24]; var w4 = new float[24];
		for ( int v = 0; v < 6; v++ ) { b4[v * 4] = bones[v * 2]; b4[v * 4 + 1] = bones[v * 2 + 1]; w4[v * 4] = weights[v * 2]; w4[v * 4 + 1] = weights[v * 2 + 1]; }
		// Godot's front faces are clockwise: (0, 2, 1) of the counter clockwise (0, 1, 2) for each cell.
		var idx = new List<int>();
		for ( int row = 0; row < 2; row++ )
		{
			var a = row * 2; var b = a + 1; var c = a + 2; var d = a + 3;
			idx.AddRange( new[] { a, c, b, b, c, d } );
		}

		return new MeshData { Id = id, Surfaces = { new SurfaceData { Prim = FrameEnums.PrimTriangles, Pos = pos, Nrm = nrm, Bones = b4, Weights = w4, Idx = idx.ToArray(), Mat = material } } };
	}

	/// <summary>Two bone matrices (3x4 rows): identity, and a quarter turn clockwise about the joint (0, 1, 0).</summary>
	static float[] BentPose( float degrees )
	{
		var a = degrees * MathF.PI / 180;
		var c = MathF.Cos( a ); var s = MathF.Sin( a );
		// p' = R (p - j) + j with R = [c s; -s c] (clockwise for positive degrees), j = (0, 1)
		return new[]
		{
			1f, 0, 0, 0,   0, 1, 0, 0,   0, 0, 1, 0,
			c, s, 0, -s,  -s, c, 0, 1 - c,  0, 0, 1, 0,
		};
	}

	void Skinning()
	{
		var camera = FrameBuilders.LookAt( (0, 1, 6), (0, 1, 0) );
		var f = Front( camera );
		f.Materials.Add( FrameBuilders.Material( 1, 0.9f, 0.6f, 0.1f, unshaded: true ) );
		f.Meshes.Add( Strip( 10, 1 ) );
		f.Skeletons.Add( new SkeletonData { Id = 30, Bones = BentPose( 90 ) } );
		var inst = FrameBuilders.Instance( 1, 10, FrameBuilders.Identity(), 1 );
		inst.Skeleton = 30;
		f.Instances.Add( inst );
		f.Visible = new[] { 1 };
		var r = Settle( f, "geometry-skinned.png" );
		var orange = (L( 0.9f ), L( 0.6f ), L( 0.1f ));
		bool Has( RenderResult img, float x, float y ) { var p = Pix( camera, f.Camera.Proj, x, y, 0 ); return Near( Px( img, (int)p[0], (int)p[1] ), orange.Item1, orange.Item2, orange.Item3, 0.05f ); }
		bool Clear_( RenderResult img, float x, float y ) { var p = Pix( camera, f.Camera.Proj, x, y, 0 ); var c = Px( img, (int)p[0], (int)p[1] ); return Near( c, ClearLin.r, ClearLin.g, ClearLin.b, 0.03f ); }
		// Bent 90 degrees about (0, 1): the lower half stays vertical, the upper half lies along +X from y = 1.
		Check( "the lower half of the strip stays upright", Has( r, 0, 0.5f ), "pixel at (0, 0.5)" );
		Check( "the upper half is bent to the right", Has( r, 0.6f, 1.0f ) && Has( r, 0.9f, 1.0f ), "pixels at (0.6, 1.0) and (0.9, 1.0)" );
		Check( "where the straight strip would be is empty", Clear_( r, 0, 1.8f ), "pixel at (0, 1.8)" );

		// The pose changes: straight again (angle 0).
		var straight = FrameBuilders.WithoutUpserts( f );
		straight.Skeletons.Add( new SkeletonData { Id = 30, Bones = BentPose( 0 ) } );
		r = Settle( straight );
		Check( "a new pose straightens it", Has( r, 0, 1.8f ) && Clear_( r, 0.8f, 1.0f ), "pixel at (0, 1.8) filled, (0.8, 1.0) empty" );

		// Without the skeleton id the surface is drawn in its bind pose, which is the same as the straight pose.
		Check( "stats count the triangles", r.Stats.Calls == 1 && r.Stats.Primitives == 4, $"calls {r.Stats.Calls}, primitives {r.Stats.Primitives}" );
	}

	// ---------------------------------------------------------------------------------------------------------------

	/// <summary>
	/// A billboard instance whose mesh is deformed (skinned or blend shaped) is drawn from a copy of the mesh with the
	/// deformation applied; the billboard still has to turn to the camera.
	/// </summary>
	void BillboardDeformed()
	{
		var camera = FrameBuilders.LookAt( (0, 1, 6), (0, 1, 0) );
		var color = (L( 0.2f ), L( 0.9f ), L( 0.3f ));
		foreach ( var (name, yaw, mode) in new[] { ("sliver without billboard mode", 75f, ""), ("billboard mode Enabled", 75f, "\t// Billboard Mode: Enabled\n") } )
		{
			var f = Front( camera );
			var m = MaterialBuilders.Base( 1, 0.2f, 0.9f, 0.3f ).Flag( "unshaded", true );
			m.Code += mode;
			f.Materials.Add( m );
			var mesh = Strip( 10, 1 );
			var surface = mesh.Surfaces[0];
			surface.Bones = null; surface.Weights = null;
			var shape = (float[])surface.Pos.Clone();
			for ( int v = 4; v < 6; v++ ) shape[v * 3] += 1;
			surface.Morph = new List<MorphData> { new() { Pos = shape } };
			f.Meshes.Add( mesh );
			var inst = FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, 0, 0, yaw ), 1 );
			inst.BlendWeights = new[] { 0.5f };
			f.Instances.Add( inst );
			f.Visible = new[] { 1 };
			var r = Settle( f, mode.Length == 0 ? "geometry-billboard-deformed-off.png" : "geometry-billboard-deformed.png" );
			var inside = Pix( camera, f.Camera.Proj, 0.45f, 1.9f, 0 );
			var inPixel = Px( r, (int)inside[0], (int)inside[1] );
			var drawn = Near( inPixel, color.Item1, color.Item2, color.Item3, 0.05f );
			if ( mode.Length == 0 ) Check( $"deformed mesh, {name}: the strip turned 75 degrees does not cover the pixel", !drawn, Fmt( inPixel ) );
			else Check( $"deformed mesh, {name}: the blend shaped strip faces the camera (top row moved to the right)", drawn, Fmt( inPixel ) );
		}
	}

	void BlendShape()
	{
		var camera = FrameBuilders.LookAt( (0, 1, 6), (0, 1, 0) );
		var f = Front( camera );
		f.Materials.Add( FrameBuilders.Material( 1, 0.2f, 0.9f, 0.3f, unshaded: true ) );
		// Two stacked quads (the strip without bones); the shape moves the top row 1 m to the right.
		var mesh = Strip( 10, 1 );
		var surface = mesh.Surfaces[0];
		surface.Bones = null; surface.Weights = null;
		var shape = (float[])surface.Pos.Clone();
		for ( int v = 4; v < 6; v++ ) shape[v * 3] += 1;
		surface.Morph = new List<MorphData> { new() { Pos = shape } };
		f.Meshes.Add( mesh );
		var inst = FrameBuilders.Instance( 1, 10, FrameBuilders.Identity(), 1 );
		inst.BlendWeights = new[] { 0.5f };
		f.Instances.Add( inst );
		f.Visible = new[] { 1 };
		var r = Settle( f, "geometry-blendshape.png" );
		var color = (L( 0.2f ), L( 0.9f ), L( 0.3f ));
		// Normalized shape at weight 0.5: the top row moved 0.5 to the right, so the upper cell is a parallelogram: at y = 1.9 its
		// centre is at x = 0.45; at y = 1.9 the straight position x = 0 is already outside.
		var inside = Pix( camera, f.Camera.Proj, 0.45f, 1.9f, 0 );
		var outside = Pix( camera, f.Camera.Proj, -0.1f, 1.9f, 0 );
		var inPixel = Px( r, (int)inside[0], (int)inside[1] );
		var outPixel = Px( r, (int)outside[0], (int)outside[1] );
		Check( "blend shape at weight 0.5 moves the top by half the shape", Near( inPixel, color.Item1, color.Item2, color.Item3, 0.05f ) && Near( outPixel, ClearLin.r, ClearLin.g, ClearLin.b, 0.03f ), $"inside {Fmt( inPixel )}, outside {Fmt( outPixel )}" );

		// Relative: the shape is a delta, here +1 on the top row, the same result at weight 0.5.
		var relative = FrameBuilders.WithoutUpserts( f );
		var rel = Strip( 10, 1 );
		var rs = rel.Surfaces[0];
		rs.Bones = null; rs.Weights = null;
		var delta = new float[rs.Pos.Length];
		for ( int v = 4; v < 6; v++ ) delta[v * 3] = 1;
		rs.Morph = new List<MorphData> { new() { Pos = delta } };
		rel.BsRelative = true;
		relative.Meshes.Add( rel );
		relative.Instances.Add( inst );
		r = Settle( relative );
		inPixel = Px( r, (int)inside[0], (int)inside[1] );
		outPixel = Px( r, (int)outside[0], (int)outside[1] );
		Check( "relative blend shapes give the same", Near( inPixel, color.Item1, color.Item2, color.Item3, 0.05f ) && Near( outPixel, ClearLin.r, ClearLin.g, ClearLin.b, 0.03f ), $"inside {Fmt( inPixel )}, outside {Fmt( outPixel )}" );

		// Weight 0: undeformed.
		var zero = FrameBuilders.WithoutUpserts( f );
		var inst0 = FrameBuilders.Instance( 1, 10, FrameBuilders.Identity(), 1 );
		inst0.BlendWeights = new[] { 0f };
		zero.Instances.Add( inst0 );
		r = Settle( zero );
		var straightTop = Pix( camera, f.Camera.Proj, 0, 1.9f, 0 );
		Check( "weight 0 leaves the mesh as it was", Near( Px( r, (int)straightTop[0], (int)straightTop[1] ), color.Item1, color.Item2, color.Item3, 0.05f ) && Near( Px( r, (int)inside[0], (int)inside[1] ), ClearLin.r, ClearLin.g, ClearLin.b, 0.03f ), "pixels at (0, 1.9) and (0.45, 1.9)" );
	}

	// ---------------------------------------------------------------------------------------------------------------

	void Alpha()
	{
		var camera = FrameBuilders.LookAt( (0, 0, 6), (0, 0, 0) );
		var f = Front( camera );
		f.Materials.Add( FrameBuilders.Material( 1, 0.2f, 0.2f, 0.2f, unshaded: true ) ); // dark backdrop
		f.Materials.Add( FrameBuilders.Material( 2, 1, 0, 0, unshaded: true ) );
		f.Meshes.Add( FrameBuilders.Quad( 10, 6, 6, 1 ) );
		f.Meshes.Add( FrameBuilders.Quad( 11, 2, 2, 2 ) );
		f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, 0, -1 ), 1 ) );
		f.Instances.Add( FrameBuilders.Instance( 2, 11, FrameBuilders.Xform( -1, 0, 0 ), 2, 0.5f ) );
		f.Instances.Add( FrameBuilders.Instance( 3, 11, FrameBuilders.Xform( 1, 0, 0 ), 2, 1f ) );
		f.Visible = new[] { 1, 2, 3 };
		var r = Settle( f, "geometry-alpha.png" );
		var a = Pix( camera, f.Camera.Proj, -1, 0, 0 );
		var b = Pix( camera, f.Camera.Proj, 1, 0, 0 );
		var half = Px( r, (int)a[0], (int)a[1] );
		var full = Px( r, (int)b[0], (int)b[1] );
		var back = L( 0.2f );
		Check( "an instance with alpha 0.5 blends with what is behind it", Near( half, 0.5f + 0.5f * back, 0.5f * back, 0.5f * back, 0.05f ), $"{Fmt( half )} expected ({0.5f + 0.5f * back:F3}, {0.5f * back:F3}, {0.5f * back:F3})" );
		Check( "an instance with alpha 1 is opaque", Near( full, 1, 0, 0, 0.02f ), Fmt( full ) );
	}

	// ---------------------------------------------------------------------------------------------------------------

	void Wireframe()
	{
		var camera = FrameBuilders.LookAt( (0, 0, 6), (0, 0, 0) );
		var f = Front( camera );
		f.Materials.Add( FrameBuilders.Material( 1, 1, 0, 0, unshaded: true ) );
		f.Meshes.Add( FrameBuilders.Quad( 10, 3, 3, 1 ) );
		f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Identity(), 1 ) );
		f.Visible = new[] { 1 };
		var solid = Settle( f );
		var centre = Pix( camera, f.Camera.Proj, 0.3f, 0.2f, 0 );
		Check( "solid: the quad is filled", Near( Px( solid, (int)centre[0], (int)centre[1] ), 1, 0, 0, 0.03f ), Fmt( Px( solid, (int)centre[0], (int)centre[1] ) ) );
		var wire = FrameBuilders.WithoutUpserts( f );
		wire.Debug = FrameEnums.DebugWireframe;
		var r = Settle( wire, "geometry-wireframe.png" );
		var inside = Px( r, (int)centre[0], (int)centre[1] );
		var edge = Pix( camera, f.Camera.Proj, -1.5f, 0.5f, 0 );
		Check( "wireframe: the face is not filled", !Near( inside, 1, 0, 0, 0.1f ), Fmt( inside ) );
		var lit = 0;
		for ( int dx = -2; dx <= 2; dx++ ) if ( Px( r, (int)edge[0] + dx, (int)edge[1] ) is var c && (c.r > 0.5f && c.g > 0.5f || c.r > 0.9f) ) lit++;
		Check( "wireframe: the edge of the quad is drawn", lit > 0, $"{lit} bright pixels around ({edge[0]:F0}, {edge[1]:F0})" );

		// The lines have the material's colour, are continuous and are not hidden by faces (nothing is filled): a green 1 by 1 quad
		// 1 unit behind the red 3 by 3 one shows its left edge through it. A depth prepass of the faces would hide that edge, and
		// lines tested against it would z-fight into dashes.
		f.Visible = new[] { 1, 2 };
		wire = FrameBuilders.WithoutUpserts( f );
		wire.Materials.Add( FrameBuilders.Material( 2, 0, 1, 0, unshaded: true ) );
		wire.Meshes.Add( FrameBuilders.Quad( 11, 1, 1, 2 ) );
		wire.Instances.Add( FrameBuilders.Instance( 2, 11, FrameBuilders.Xform( 0, 0, -1 ), 2 ) );
		wire.Debug = FrameEnums.DebugWireframe;
		r = Settle( wire, "geometry-wireframe-colour.png" );
		int Gaps( float x, float z, float y0, float y1, float cr, float cg, float cb )
		{
			var gaps = 0;
			for ( int step = 0; step <= 20; step++ )
			{
				var p = Pix( camera, f.Camera.Proj, x, y0 + (y1 - y0) * step / 20f, z );
				if ( !Any( r, p[0], p[1], 1, cr, cg, cb, 0.15f ) ) gaps++;
			}
			return gaps;
		}

		Check( "wireframe: the left edge of the red quad is continuous and red", Gaps( -1.5f, 0, -1.4f, 1.4f, 1, 0, 0 ) == 0, $"{Gaps( -1.5f, 0, -1.4f, 1.4f, 1, 0, 0 )} of 21 samples have no red line" );
		Check( "wireframe: the edge of the quad behind it shows through, green", Gaps( -0.5f, -1, -0.4f, 0.4f, 0, 1, 0 ) == 0, $"{Gaps( -0.5f, -1, -0.4f, 0.4f, 0, 1, 0 )} of 21 samples have no green line" );
	}

	// ---------------------------------------------------------------------------------------------------------------

	void Churn()
	{
		// Skinned, line and multimesh instances created and freed over and over must not grow the tables or the GPU resources.
		var camera = FrameBuilders.LookAt( (0, 1, 8), (0, 1, 0) );
		FrameData Make( int round )
		{
			var f = Front( camera );
			f.Materials.Add( Shader( 1, 1, 1, 1 ) );
			f.Materials.Add( FrameBuilders.Material( 2, 1, 1, 1, unshaded: true ) );
			f.Meshes.Add( Strip( 10, 2 ) );
			f.Meshes.Add( new MeshData { Id = 11, Surfaces = { new SurfaceData { Prim = FrameEnums.PrimLines, Pos = new float[] { -1, 0, 0, 1, 0, 0 }, Mat = 1 } } } );
			f.Meshes.Add( FrameBuilders.Box( 12, 1, 1, 1 ) );
			f.MultiMeshes.Add( Grid( 20, 12, 4, 4, 16, true ) );
			f.Skeletons.Add( new SkeletonData { Id = 30, Bones = BentPose( round * 3 ) } );
			var skinned = FrameBuilders.Instance( 1, 10, FrameBuilders.Identity(), 2 ); skinned.Skeleton = 30;
			var multi = FrameBuilders.Instance( 3, 12, FrameBuilders.Identity(), 2 ); multi.MultiMesh = 20;
			f.Instances.Add( skinned );
			f.Instances.Add( FrameBuilders.Instance( 2, 11, FrameBuilders.Xform( 0, round % 3, 0 ) ) );
			f.Instances.Add( multi );
			f.Visible = new[] { 1, 2, 3 };
			return f;
		}

		var warm = Make( 0 );
		Settle( warm );
		var counts = renderer.Counts;
		var gpu = device.ResourceStats;
		for ( int round = 1; round <= 60; round++ )
		{
			var f = Make( round );
			f.Freed = new FreedData { Instances = new[] { 1, 2, 3 }, Meshes = new[] { 10, 11, 12 }, MultiMeshes = new[] { 20 }, Skeletons = new[] { 30 } };
			renderer.Render( f );
		}

		Settle( Make( 61 ) );
		var after = renderer.Counts;
		var gpuAfter = device.ResourceStats;
		Check( "churn: tables do not grow", after == counts, $"{counts} -> {after}" );
		Check( "churn: GPU buffers and textures do not grow", gpuAfter.Buffers <= gpu.Buffers + 4 && gpuAfter.Textures <= gpu.Textures + 4, $"buffers {gpu.Buffers} -> {gpuAfter.Buffers}, textures {gpu.Textures} -> {gpuAfter.Textures}" );
	}
}
