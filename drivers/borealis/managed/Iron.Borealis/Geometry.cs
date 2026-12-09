using System;
using System.Collections.Generic;
using Borealis;
using Borealis.Backend;
using Sandbox;

namespace Iron.Borealis;

/// <summary>
/// The mesh table: Godot meshes (<see cref="MeshData"/>) as one Borealis <see cref="RenderMesh"/> per triangle surface,
/// in Borealis space (inches, Z up) so instances carry no unit conversion. Core support: triangle lists and strips with
/// positions, normals, uvs and tangents. Surfaces that are lines, points or have no triangles are kept as null entries
/// (surface indices have to match the ones of the instances); the feature tracks fill vertex colours, second uv, skinning
/// and blend shapes (<see cref="Build"/>), lines and points (custom objects), and multimeshes (<see cref="MultiMeshes"/>).
/// </summary>
internal sealed class MeshTable : IDisposable
{
	/// <summary>A mesh of the table.</summary>
	public sealed class Entry
	{
		/// <summary>Id.</summary>
		public int Id;

		/// <summary>The upsert (kept for the feature tracks that rebuild from it).</summary>
		public MeshData Data;

		/// <summary>One per surface: null for surfaces that cannot be drawn.</summary>
		public RenderMesh[] Surfaces = Array.Empty<RenderMesh>();

		/// <summary>Default material id of each surface.</summary>
		public int[] Materials = Array.Empty<int>();

		/// <summary>Triangles of each surface.</summary>
		public int[] Triangles = Array.Empty<int>();

		/// <summary>Surfaces with the winding and the normals reversed, made when a cull_front material first draws them.</summary>
		public RenderMesh[] Flipped;
	}

	readonly SceneRenderer owner;
	readonly Dictionary<int, Entry> entries = new();

	public MeshTable( SceneRenderer owner ) => this.owner = owner;

	/// <summary>Number of meshes held.</summary>
	public int Count => entries.Count;

	/// <summary>The entry of <paramref name="id"/>, or null.</summary>
	public Entry Get( int id ) => id > 0 && entries.TryGetValue( id, out var e ) ? e : null;

	/// <summary>Creates a mesh, replacing the one with the same id (instances of it rebuild).</summary>
	public void Upsert( MeshData m )
	{
		Free( m.Id );
		var entry = new Entry { Id = m.Id, Data = m };
		var count = m.Surfaces.Count;
		entry.Surfaces = new RenderMesh[count];
		entry.Materials = new int[count];
		entry.Triangles = new int[count];
		for ( int i = 0; i < count; i++ )
		{
			var s = m.Surfaces[i];
			if ( s is null ) continue;
			s.Tan ??= Tangents.Compute( s );
			entry.Materials[i] = s.Mat;
			try
			{
				var mesh = Build( m, s, $"godot mesh {m.Id}:{i}", out var triangles );
				entry.Surfaces[i] = mesh;
				entry.Triangles[i] = triangles;
			}
			catch ( Exception e )
			{
				owner.Warn( $"mesh-{m.Id}-{i}", $"surface {i} of mesh {m.Id} was not built: {e.Message}" );
			}
		}

		entries[m.Id] = entry;
		owner.Instances.MeshChanged( m.Id );
	}

	/// <summary>Frees a mesh: the objects drawing it leave the world first.</summary>
	public void Free( int id )
	{
		if ( !entries.Remove( id, out var entry ) ) return;
		owner.Instances.MeshChanged( id );
		foreach ( var s in entry.Surfaces ) s?.Free();
		if ( entry.Flipped is { } flipped ) foreach ( var s in flipped ) s?.Free();
	}

	/// <summary>
	/// The surface with its faces turned inside out (winding reversed, normals negated): what a cull_front material draws, as
	/// the faces Godot would keep are the ones facing away. Made on first use and freed with the mesh.
	/// </summary>
	public RenderMesh FlippedSurface( Entry entry, int surface )
	{
		entry.Flipped ??= new RenderMesh[entry.Surfaces.Length];
		if ( entry.Flipped[surface] is { } made ) return made;
		var s = entry.Data.Surfaces[surface];
		if ( s is null || entry.Surfaces[surface] is null ) return null;
		var vertexCount = s.Pos.Length / 3;
		var order = TriangleIndices( s, vertexCount );
		// TriangleIndices turned Godot's clockwise into Borealis' counter clockwise; the flipped copy goes back (a, b, c) order.
		var idx = new int[order.Length];
		for ( int i = 0; i + 2 < order.Length; i += 3 )
		{
			idx[i] = (int)order[i];
			idx[i + 1] = (int)order[i + 1];
			idx[i + 2] = (int)order[i + 2];
		}

		var copy = new SurfaceData { Prim = FrameEnums.PrimTriangles, Pos = s.Pos, Uv = s.Uv, Tan = s.Tan, Col = s.Col, Idx = idx, Mat = s.Mat };
		if ( s.Nrm is { } n )
		{
			copy.Nrm = new float[n.Length];
			for ( int i = 0; i < n.Length; i++ ) copy.Nrm[i] = -n[i];
		}

		return entry.Flipped[surface] = Build( entry.Data, copy, $"godot mesh {entry.Id}:{surface} flipped", out _ );
	}

	/// <summary>
	/// Builds the Borealis mesh of one surface; null when it cannot be drawn (yet): not triangles, or no triangle. Lines and
	/// points are not meshes of the table: they are built per instance (<see cref="Lines"/>).
	/// </summary>
	RenderMesh Build( MeshData mesh, SurfaceData s, string name, out int triangleCount )
	{
		triangleCount = 0;
		if ( s.Prim != FrameEnums.PrimTriangles && s.Prim != FrameEnums.PrimTriangleStrip ) return null;
		return Create( owner, s, s.Pos, s.Nrm, s.Tan, name, true, out triangleCount );
	}

	/// <summary>
	/// A mesh of the triangles of <paramref name="s"/> with the given (possibly deformed) positions, normals and tangents.
	/// Surfaces with a vertex colour or a second uv set get the <see cref="IronVertex"/> layout, the others
	/// <see cref="MeshVertex"/>. Null where there is no triangle.
	/// </summary>
	internal static RenderMesh Create( SceneRenderer owner, SurfaceData s, float[] pos, float[] nrm, float[] tan, string name, bool pooled, out int triangleCount )
	{
		triangleCount = 0;
		var vertexCount = pos.Length / 3;
		if ( vertexCount == 0 ) return null;

		var indices = TriangleIndices( s, vertexCount );
		if ( indices.Length == 0 ) return null;
		triangleCount = indices.Length / 3;

		var vertices = new MeshVertex[vertexCount];
		for ( int v = 0; v < vertexCount; v++ )
		{
			vertices[v].Position = Space.Point( pos, v * 3 );
			if ( nrm is not null && nrm.Length >= (v + 1) * 3 ) vertices[v].Normal = Space.Direction( nrm, v * 3 );
			if ( s.Uv is { } uv && uv.Length >= (v + 1) * 2 ) vertices[v].Uv = new Vector2( uv[v * 2], uv[v * 2 + 1] );
			if ( tan is not null && tan.Length >= (v + 1) * 4 )
			{
				var d = Space.Direction( tan, v * 4 );
				vertices[v].Tangent = new Vector4( d.x, d.y, d.z, tan[v * 4 + 3] );
			}
		}

		if ( nrm is null || nrm.Length < vertexCount * 3 ) SmoothNormals( vertices, indices );

		if ( !GeometryState.VertexColorVariants || (s.Col is null && s.Uv2 is null) ) return BackendMesh.Create( owner.Device.Backend, vertices, indices, owner.Materials.Default, name, pooled );

		// The vertex colour is read as sRGB by the surface shaders and stored linear by Godot.
		if ( tan is null || tan.Length < vertexCount * 4 ) ComputeTangents( vertices, indices );
		var rich = new IronVertex[vertexCount];
		for ( int v = 0; v < vertexCount; v++ )
		{
			rich[v] = new IronVertex { Position = vertices[v].Position, Normal = vertices[v].Normal, Uv = vertices[v].Uv, Tangent = vertices[v].Tangent, Color = 0xFFFFFFFF };
			rich[v].Uv2 = s.Uv2 is { } uv2 && uv2.Length >= (v + 1) * 2 ? new Vector2( uv2[v * 2], uv2[v * 2 + 1] ) : vertices[v].Uv;
			if ( s.Col is { } c && c.Length >= (v + 1) * 4 )
				rich[v].Color = IronVertex.Pack( new Vector4( Space.LinearToSrgb( c[v * 4] ), Space.LinearToSrgb( c[v * 4 + 1] ), Space.LinearToSrgb( c[v * 4 + 2] ), c[v * 4 + 3] ) );
		}

		return IronVertex.Create( owner.Device.Backend, rich, indices, owner.Materials.Default, name );
	}

	/// <summary>Per-vertex tangents from the uv derivatives (what <see cref="BackendMesh.Create"/> does for <see cref="MeshVertex"/>), where the tangent is zero.</summary>
	static void ComputeTangents( MeshVertex[] vertices, uint[] indices )
	{
		var tangents = new Vector3[vertices.Length];
		var bitangents = new Vector3[vertices.Length];
		for ( int i = 0; i + 2 < indices.Length; i += 3 )
		{
			int a = (int)indices[i], b = (int)indices[i + 1], c = (int)indices[i + 2];
			var e1 = vertices[b].Position - vertices[a].Position;
			var e2 = vertices[c].Position - vertices[a].Position;
			var d1 = vertices[b].Uv - vertices[a].Uv;
			var d2 = vertices[c].Uv - vertices[a].Uv;
			var det = d1.x * d2.y - d2.x * d1.y;
			if ( MathF.Abs( det ) < 1e-12f ) continue;
			var r = 1 / det;
			var t = (e1 * d2.y - e2 * d1.y) * r;
			var bt = (e2 * d1.x - e1 * d2.x) * r;
			foreach ( var v in new[] { a, b, c } ) { tangents[v] += t; bitangents[v] += bt; }
		}

		for ( int v = 0; v < vertices.Length; v++ )
		{
			if ( vertices[v].Tangent != Vector4.Zero ) continue;
			var n = vertices[v].Normal;
			var t = tangents[v] - n * Vector3.Dot( n, tangents[v] );
			if ( t.LengthSquared < 1e-12f ) { vertices[v].Tangent = new Vector4( 1, 0, 0, 1 ); continue; }
			t = t.Normal;
			vertices[v].Tangent = new Vector4( t.x, t.y, t.z, Vector3.Dot( Vector3.Cross( n, t ), bitangents[v] ) < 0 ? -1 : 1 );
		}
	}

	/// <summary>
	/// A triangle list in Borealis winding from a triangle list or strip: Godot's front faces are clockwise, Borealis'
	/// counter clockwise (the axes mapping keeps handedness), so the order of each triangle is reversed. Triangles with an
	/// index outside the surface are dropped.
	/// </summary>
	internal static uint[] TriangleIndices( SurfaceData s, int vertexCount )
	{
		var source = s.Idx;
		var count = source?.Length ?? vertexCount;
		int At( int i ) => source is null ? i : source[i];
		var list = new List<uint>( Math.Max( count, 3 ) );
		void Add( int a, int b, int c )
		{
			if ( (uint)a >= (uint)vertexCount || (uint)b >= (uint)vertexCount || (uint)c >= (uint)vertexCount ) return;
			if ( a == b || b == c || a == c ) return;
			list.Add( (uint)a );
			list.Add( (uint)c );
			list.Add( (uint)b );
		}

		if ( s.Prim == FrameEnums.PrimTriangles )
		{
			for ( int i = 0; i + 2 < count; i += 3 ) Add( At( i ), At( i + 1 ), At( i + 2 ) );
		}
		else
		{
			for ( int i = 0; i + 2 < count; i++ )
			{
				if ( (i & 1) == 0 ) Add( At( i ), At( i + 1 ), At( i + 2 ) );
				else Add( At( i + 1 ), At( i ), At( i + 2 ) );
			}
		}

		return list.ToArray();
	}

	/// <summary>Vertex normals from the faces, for meshes without them (in Borealis space, counter clockwise front).</summary>
	internal static void SmoothNormals( MeshVertex[] vertices, uint[] indices )
	{
		var sums = new Vector3[vertices.Length];
		for ( int i = 0; i + 2 < indices.Length; i += 3 )
		{
			int a = (int)indices[i], b = (int)indices[i + 1], c = (int)indices[i + 2];
			var n = Vector3.Cross( vertices[b].Position - vertices[a].Position, vertices[c].Position - vertices[a].Position );
			sums[a] += n;
			sums[b] += n;
			sums[c] += n;
		}

		for ( int v = 0; v < vertices.Length; v++ ) vertices[v].Normal = sums[v].LengthSquared > 0 ? sums[v].Normal : Vector3.Up;
	}

	public void Dispose()
	{
		foreach ( var e in entries.Values )
		{
			foreach ( var s in e.Surfaces ) s?.Free();
			if ( e.Flipped is { } flipped ) foreach ( var s in flipped ) s?.Free();
		}

		entries.Clear();
	}
}

/// <summary>Multimeshes, skeletons and skies: tables only (the feature tracks draw from them).</summary>
internal sealed class MultiMeshTable
{
	readonly Dictionary<int, MultiMeshData> multimeshes = new();
	readonly Dictionary<int, SkeletonData> skeletons = new();
	readonly Dictionary<int, SkyData> skies = new();

	/// <summary>The multimesh of an id, or null.</summary>
	public MultiMeshData GetMultiMesh( int id ) => multimeshes.GetValueOrDefault( id );

	/// <summary>The skeleton of an id, or null.</summary>
	public SkeletonData GetSkeleton( int id ) => skeletons.GetValueOrDefault( id );

	/// <summary>The sky of an id, or null.</summary>
	public SkyData GetSky( int id ) => skies.GetValueOrDefault( id );

	public void Upsert( MultiMeshData m ) => multimeshes[m.Id] = m;
	public void Upsert( SkeletonData s ) => skeletons[s.Id] = s;
	public void Upsert( SkyData s ) => skies[s.Id] = s;
	public void FreeMultiMesh( int id ) => multimeshes.Remove( id );
	public void FreeSkeleton( int id ) => skeletons.Remove( id );
	public void FreeSky( int id ) => skies.Remove( id );
	public int MultiMeshCount => multimeshes.Count;
	public int SkeletonCount => skeletons.Count;
	public int SkyCount => skies.Count;
}
