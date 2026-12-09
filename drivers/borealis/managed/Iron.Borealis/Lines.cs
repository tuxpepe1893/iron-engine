using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Borealis;
using Borealis.Backend;
using Borealis.Source2.Shaders;
using Borealis.Vulkan;
using Sandbox;

// The shader suite of the harness draws vertex colour shaders on a mesh with the colour stream (IronVertex).
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo( "Iron.Borealis.Harness" )]

namespace Iron.Borealis;

/// <summary>
/// The vertex of meshes that need more than <see cref="MeshVertex"/>: a colour (sRGB, as the surface shaders read it) and a
/// second uv set. Lines and points use the same layout with other meanings (see shaders/iron_line.shader).
/// </summary>
[StructLayout( LayoutKind.Sequential )]
internal struct IronVertex
{
	public Vector3 Position;
	public Vector3 Normal;
	public Vector2 Uv;
	public Vector4 Tangent;
	/// <summary>RGBA8, sRGB (the format Borealis' own model vertices use for the colour stream).</summary>
	public uint Color;
	public Vector2 Uv2;

	/// <summary>Packs a colour (sRGB rgb, linear alpha) to <see cref="Color"/>.</summary>
	public static uint Pack( Vector4 c )
	{
		static uint B( float v ) => (uint)MathF.Round( Math.Clamp( v, 0, 1 ) * 255 );
		return B( c.x ) | B( c.y ) << 8 | B( c.z ) << 16 | B( c.w ) << 24;
	}

	/// <summary>The layout: position, normal, uv, uv2, tangent and colour.</summary>
	public static readonly VertexLayout Layout = new( Marshal.SizeOf<IronVertex>(),
	[
		new( VertexSemantic.Position, 0, VertexFormat.Float3, 0 ),
		new( VertexSemantic.Normal, 0, VertexFormat.Float3, 12 ),
		new( VertexSemantic.TexCoord, 0, VertexFormat.Float2, 24 ),
		new( VertexSemantic.Tangent, 0, VertexFormat.Float4, 32 ),
		new( VertexSemantic.Color, 0, VertexFormat.UByte4Norm, 48 ),
		new( VertexSemantic.TexCoord, 1, VertexFormat.Float2, 52 ),
	] );

	/// <summary>A mesh of these vertices (triangles, 32 bit indices), outside the GPU driven pages.</summary>
	public static RenderMesh Create( BackendDevice device, IronVertex[] vertices, uint[] indices, GpuMaterial material, string name )
	{
		var mins = vertices[0].Position;
		var maxs = mins;
		foreach ( var v in vertices )
		{
			mins = Vector3.Min( mins, v.Position );
			maxs = Vector3.Max( maxs, v.Position );
		}

		return BackendMesh.Create<IronVertex>( device, vertices, Layout, indices, new BBox( mins, maxs ), material, name );
	}
}

/// <summary>
/// Line, line strip and point surfaces as screen space quads (shaders/iron_line.shader). The quads are in world space (the
/// shader has no object transform), so a mesh is built per instance and surface and again when the instance moves.
/// </summary>
internal static class Lines
{
	/// <summary>Width of a line in pixels (GL_LINES of the three.js renderer drew 1).</summary>
	public const float LineWidth = 1.5f;

	/// <summary>Number of primitives (segments or points) of a surface.</summary>
	public static int Count( SurfaceData s )
	{
		var n = s.Idx?.Length ?? s.Pos.Length / 3;
		return s.Prim switch
		{
			FrameEnums.PrimLines => n / 2,
			FrameEnums.PrimLineStrip => Math.Max( 0, n - 1 ),
			FrameEnums.PrimPoints => n,
			_ => 0,
		};
	}

	/// <summary>
	/// The quads of a surface: <paramref name="world"/> is the instance's, the colour is multiplied by <paramref name="tint"/> (linear rgb, alpha).
	/// </summary>
	public static RenderMesh Build( SceneRenderer owner, SurfaceData s, float[] world, float[] tint, float pointSize, string name, out int primitives )
	{
		primitives = Count( s );
		if ( primitives == 0 ) return null;
		var vertexCount = s.Pos.Length / 3;
		var points = new Vector3[vertexCount];
		var colors = new Vector4[vertexCount];
		for ( int v = 0; v < vertexCount; v++ )
		{
			float x = s.Pos[v * 3], y = s.Pos[v * 3 + 1], z = s.Pos[v * 3 + 2];
			points[v] = Space.Point( world[0] * x + world[4] * y + world[8] * z + world[12], world[1] * x + world[5] * y + world[9] * z + world[13], world[2] * x + world[6] * y + world[10] * z + world[14] );
			var c = s.Col is { } col && col.Length >= (v + 1) * 4 ? new Vector4( col[v * 4], col[v * 4 + 1], col[v * 4 + 2], col[v * 4 + 3] ) : Vector4.One;
			colors[v] = Encode( c, tint );
		}

		int At( int i ) => s.Idx is null ? i : s.Idx[i];
		var vertices = new List<IronVertex>( primitives * 4 );
		var indices = new List<uint>( primitives * 6 );
		void Segment( int a, int b )
		{
			if ( (uint)a >= (uint)vertexCount || (uint)b >= (uint)vertexCount ) return;
			var first = (uint)vertices.Count;
			foreach ( var (from, to, side) in new[] { (a, b, -1f), (a, b, 1f), (b, a, 1f), (b, a, -1f) } )
			{
				var vertex = new IronVertex { Position = points[from], Normal = points[to], Tangent = new Vector4( LineWidth / 2, side, 0, 0 ), Color = IronVertex.Pack( colors[from] ), Uv = default };
				vertices.Add( vertex );
			}

			indices.AddRange( [first, first + 1, first + 2, first, first + 2, first + 3, first, first + 2, first + 1, first, first + 3, first + 2] );
		}

		if ( s.Prim == FrameEnums.PrimPoints )
		{
			var half = Math.Max( pointSize, 2f ) / 2; // at least 2 px: a smaller square can miss every pixel centre
			for ( int i = 0; i < primitives; i++ )
			{
				var p = At( i );
				if ( (uint)p >= (uint)vertexCount ) continue;
				var first = (uint)vertices.Count;
				foreach ( var (cx, cy) in new[] { (-1f, -1f), (1f, -1f), (1f, 1f), (-1f, 1f) } )
					vertices.Add( new IronVertex { Position = points[p], Normal = points[p], Tangent = new Vector4( half, 0, 1, 0 ), Color = IronVertex.Pack( colors[p] ), Uv = new Vector2( cx, cy ) } );
				indices.AddRange( [first, first + 1, first + 2, first, first + 2, first + 3, first, first + 2, first + 1, first, first + 3, first + 2] );
			}
		}
		else if ( s.Prim == FrameEnums.PrimLines )
		{
			for ( int i = 0; i + 1 < (s.Idx?.Length ?? vertexCount); i += 2 ) Segment( At( i ), At( i + 1 ) );
		}
		else
		{
			for ( int i = 0; i + 1 < (s.Idx?.Length ?? vertexCount); i++ ) Segment( At( i ), At( i + 1 ) );
		}

		if ( vertices.Count == 0 ) return null;
		return IronVertex.Create( owner.Device.Backend, vertices.ToArray(), indices.ToArray(), owner.Materials.Default, name );
	}

	/// <summary>The sRGB colour the shader reads: the vertex colour (linear, as Godot stores it) times the material's tint.</summary>
	static Vector4 Encode( Vector4 c, float[] tint )
	{
		var r = c.x * Space.SrgbToLinear( tint[0] );
		var g = c.y * Space.SrgbToLinear( tint[1] );
		var b = c.z * Space.SrgbToLinear( tint[2] );
		return new Vector4( Space.LinearToSrgb( r ), Space.LinearToSrgb( g ), Space.LinearToSrgb( b ), c.w * tint[3] );
	}
}
