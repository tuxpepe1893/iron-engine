using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Borealis;
using Borealis.Backend;
using Borealis.Gpu;
using Sandbox;

namespace Iron.Borealis;

/// <summary>
/// What instances need beyond a shared triangle mesh and the surface's material: lines and points (screen space quads),
/// vertex colours, instance alpha, multimeshes (one object per placement), CPU skinning and blend shapes (a mesh per instance
/// and surface, made again when the pose changes). <see cref="InstanceTable"/> calls in at five places: <see cref="PostBuild"/>
/// and <see cref="BuildMultiMesh"/> when it builds an instance, <see cref="Release"/> when it lets one go,
/// <see cref="Moved"/> after a transform and <see cref="Flush"/> once per frame after the upserts.
/// </summary>
internal sealed class GeometryState : IDisposable
{
	/// <summary>What the CPU needs of a surface to skin and morph it, made once per surface.</summary>
	sealed class Prepared
	{
		/// <summary>Top four bone indices and normalised weights per vertex, as bridge.js topWeights; null without skinning.</summary>
		public int[] Bones;
		public float[] Weights;

		/// <summary>Blend shapes as deltas of positions and normals (normals may be null).</summary>
		public float[][] MorphPos = Array.Empty<float[]>();
		public float[][] MorphNrm = Array.Empty<float[]>();
	}

	/// <summary>One placement of a multimesh: an object per drawable surface.</summary>
	sealed class Placement
	{
		public MeshObject[] Objects;
	}

	/// <summary>What the geometry features hold for one instance.</summary>
	sealed class State
	{
		public InstanceTable.Instance Instance;
		public SkeletonData Skeleton;
		public MultiMeshData MultiMesh;
		public bool Translucent;
		public readonly Dictionary<int, RenderMesh> Deformed = new();
		public readonly List<(InstanceTable.Part Part, SurfaceData Surface)> Lines = new();
		public readonly List<RenderMesh> LineMeshes = new();
		public readonly List<Placement> Placements = new();
		public MeshTable.Entry Mesh;
	}

	readonly SceneRenderer owner;
	readonly Dictionary<int, State> states = new();
	readonly ConditionalWeakTable<SurfaceData, Prepared> prepared = new();
	GpuMaterial lineMaterial;

	public GeometryState( SceneRenderer owner ) => this.owner = owner;

	/// <summary>Number of instances with geometry state (for tests).</summary>
	public int Count => states.Count;

	/// <summary>
	/// Whether surfaces with a vertex colour draw with the vertex_color / iron_unlit surface shaders. OFF: those surfaces draw
	/// black (whatever their shader computes, even a constant) when the mesh has a colour attribute, with the same shaders drawing
	/// right on meshes without one, and no shader or pipeline error is reported; the cause is not found (see README, "Known
	/// gaps"). With it off a mesh's vertex colour is approximated by its mean (<see cref="MaterialTable.TintedVariant"/>).
	/// </summary>
	internal const bool VertexColorVariants = false;

	GpuMaterial LineMaterial => lineMaterial ??= owner.Device.Backend.MaterialFromShader( "shaders/iron_line.shader" );

	static bool Flag( MaterialData d, string name ) => d is not null && d.Flags.TryGetValue( name, out var v ) && v is true;

	/// <summary>
	/// Whether the mesh's vertex colour is the albedo for this material: StandardMaterial3D with "vertex colour as albedo" on,
	/// or any shader material (as materials.js: the colour is used where the mesh has it).
	/// </summary>
	static bool UsesVertexColor( MaterialData d )
	{
		if ( d is null ) return false;
		if ( Flag( d, "color" ) ) return true;
		return !(d.Code.Contains( "StandardMaterial3D" ) || d.Code.Contains( "automatically converted from Godot" ));
	}

	/// <summary>The mean linear vertex colour of a surface; null when it is white (nothing to tint).</summary>
	static float[] MeanColor( SurfaceData s )
	{
		var c = s.Col;
		var count = c.Length / 4;
		if ( count == 0 ) return null;
		float r = 0, g = 0, b = 0;
		for ( int i = 0; i < count; i++ ) { r += c[i * 4]; g += c[i * 4 + 1]; b += c[i * 4 + 2]; }
		var mean = new[] { r / count, g / count, b / count };
		return mean[0] > 0.99f && mean[1] > 0.99f && mean[2] > 0.99f ? null : mean;
	}

	static int MaterialId( InstanceData d, MeshTable.Entry mesh, int surface )
		=> d.Override > 0 ? d.Override : surface < d.Mats.Length && d.Mats[surface] > 0 ? d.Mats[surface] : mesh.Materials[surface];

	/// <summary>The material of a triangle surface when it is not the surface's own: vertex colour and alpha variants.</summary>
	GpuMaterial VariantFor( int materialId, SurfaceData surface, float alpha, bool translucent )
	{
		var data = owner.Materials.Get( materialId )?.Data;
		if ( VertexColorVariants && surface.Col is not null && UsesVertexColor( data ) ) return owner.Materials.ColorVariant( materialId, Flag( data, "unshaded" ) );
		if ( surface.Col is not null && UsesVertexColor( data ) && MeanColor( surface ) is { } tint ) return owner.Materials.TintedVariant( materialId, tint, translucent || alpha < 1 );
		if ( translucent || alpha < 1 ) return owner.Materials.TranslucentVariant( materialId );
		return null;
	}

	// ----------------------------------------------------------------------------------------------------------------

	/// <summary>Called at the end of an instance's build: variants, deformed meshes and the line and point surfaces.</summary>
	public void PostBuild( InstanceTable.Instance inst )
	{
		var d = inst.Data;
		var mesh = owner.Meshes.Get( d.Mesh );
		if ( mesh is null ) return;
		var state = new State { Instance = inst, Mesh = mesh };
		var skeleton = d.Skeleton > 0 ? owner.Others.GetSkeleton( d.Skeleton ) : null;
		state.Skeleton = skeleton;
		var seen = new HashSet<int>();
		foreach ( var part in inst.Parts )
		{
			var surface = mesh.Data.Surfaces[part.Surface];
			if ( surface is null ) continue;
			if ( seen.Add( part.Surface ) && VariantFor( MaterialId( d, mesh, part.Surface ), surface, d.Alpha, false ) is { } variant ) part.Object.MaterialOverride = variant;
			if ( !Deforms( surface, d, skeleton ) ) continue;
			if ( !state.Deformed.TryGetValue( part.Surface, out var deformed ) )
			{
				deformed = Deform( mesh, part.Surface, skeleton, d.BlendWeights, out _ );
				state.Deformed[part.Surface] = deformed;
			}

			if ( deformed is not null ) part.Object.Mesh = deformed;
		}

		for ( int s = 0; s < mesh.Data.Surfaces.Count; s++ )
		{
			var surface = mesh.Data.Surfaces[s];
			if ( surface is null || surface.Prim is FrameEnums.PrimTriangles or FrameEnums.PrimTriangleStrip ) continue;
			BuildLine( state, s, surface );
		}

		if ( state.Deformed.Count > 0 || state.Lines.Count > 0 ) states[inst.Id] = state;
	}

	void BuildLine( State state, int s, SurfaceData surface )
	{
		var inst = state.Instance;
		var data = owner.Materials.Get( MaterialId( inst.Data, state.Mesh, s ) )?.Data;
		var tint = data is null ? new[] { 1f, 1f, 1f, 1f } : MaterialTable.FindColor( data, out _ );
		tint[3] *= Math.Clamp( inst.Data.Alpha, 0, 1 );
		var size = data is not null && data.Params.TryGetValue( "point_size", out var p ) && p is float f ? f : 1f;
		var mesh = Lines.Build( owner, surface, inst.Godot ?? inst.Data.Xform, tint, size, $"godot lines {inst.Id}:{s}", out var primitives );
		if ( mesh is null ) return;
		var obj = new MeshObject( mesh, new Transform( Vector3.Zero ) ) { MaterialOverride = LineMaterial, CastShadows = false };
		var part = new InstanceTable.Part { Object = obj, Surface = s, Triangles = primitives };
		inst.Parts.Add( part );
		state.Lines.Add( (part, surface) );
		state.LineMeshes.Add( mesh );
	}

	/// <summary>Whether the part's mesh is already in world space (lines and points), so the object keeps an identity transform.</summary>
	public bool IsWorldSpace( InstanceTable.Instance inst, InstanceTable.Part part )
	{
		if ( !states.TryGetValue( inst.Id, out var state ) ) return false;
		foreach ( var (line, _) in state.Lines ) if ( ReferenceEquals( line, part ) ) return true;
		return false;
	}

	/// <summary>The instance's transform changed: lines are in world space and multimeshes are placements of it.</summary>
	public void Moved( InstanceTable.Instance inst )
	{
		if ( inst.Data.MultiMesh > 0 )
		{
			if ( states.TryGetValue( inst.Id, out var multi ) ) Sync( multi );
			return;
		}

		if ( !states.TryGetValue( inst.Id, out var state ) || state.Lines.Count == 0 ) return;
		for ( int i = 0; i < state.Lines.Count; i++ )
		{
			var (part, surface) = state.Lines[i];
			var data = owner.Materials.Get( MaterialId( inst.Data, state.Mesh, part.Surface ) )?.Data;
			var tint = data is null ? new[] { 1f, 1f, 1f, 1f } : MaterialTable.FindColor( data, out _ );
			tint[3] *= Math.Clamp( inst.Data.Alpha, 0, 1 );
			var size = data is not null && data.Params.TryGetValue( "point_size", out var p ) && p is float f ? f : 1f;
			var mesh = Lines.Build( owner, surface, inst.Godot, tint, size, $"godot lines {inst.Id}:{part.Surface}", out _ );
			if ( mesh is null ) continue;
			var old = state.LineMeshes[i];
			part.Object.Mesh = mesh;
			state.LineMeshes[i] = mesh;
			old.Free();
		}
	}

	/// <summary>An instance is let go (its objects have left the world): frees what the features made for it.</summary>
	public void Release( InstanceTable.Instance inst )
	{
		if ( !states.Remove( inst.Id, out var state ) ) return;
		foreach ( var mesh in state.Deformed.Values ) mesh?.Free();
		foreach ( var mesh in state.LineMeshes ) mesh.Free();
	}

	// ----------------------------------------------------------------------------------------------------------------

	/// <summary>Once per frame after the upserts: new skeleton poses and multimesh data reach the instances that use them.</summary>
	public void Flush()
	{
		foreach ( var state in states.Values )
		{
			var inst = state.Instance;
			if ( state.MultiMesh is not null )
			{
				if ( !ReferenceEquals( owner.Others.GetMultiMesh( inst.Data.MultiMesh ), state.MultiMesh ) ) Sync( state );
			}
			else if ( state.Deformed.Count > 0 && inst.Data.Skeleton > 0 )
			{
				var skeleton = owner.Others.GetSkeleton( inst.Data.Skeleton );
				if ( skeleton is null || ReferenceEquals( skeleton, state.Skeleton ) ) continue;
				state.Skeleton = skeleton;
				foreach ( var surface in new List<int>( state.Deformed.Keys ) )
				{
					var fresh = Deform( state.Mesh, surface, skeleton, inst.Data.BlendWeights, out _ );
					var old = state.Deformed[surface];
					state.Deformed[surface] = fresh;
					foreach ( var part in inst.Parts ) if ( part.Surface == surface && fresh is not null ) part.Object.Mesh = fresh;
					old?.Free();
				}
			}
		}
	}

	// ----------------------------------------------------------------------------------------------------------------
	// Skinning and blend shapes.

	bool Deforms( SurfaceData surface, InstanceData d, SkeletonData skeleton )
		=> (skeleton is not null && surface.Bones is not null && surface.Weights is not null)
			|| (d.BlendWeights is { Length: > 0 } && surface.Morph is { Count: > 0 });

	Prepared Prepare( MeshTable.Entry mesh, SurfaceData s )
	{
		if ( prepared.TryGetValue( s, out var done ) ) return done;
		var p = new Prepared();
		var vertexCount = s.Pos.Length / 3;
		if ( s.Bones is not null && s.Weights is not null && vertexCount > 0 )
		{
			// bridge.js topWeights: the four heaviest influences of each vertex, normalised.
			var per = s.Bones.Length / vertexCount;
			p.Bones = new int[vertexCount * 4];
			p.Weights = new float[vertexCount * 4];
			var order = new int[Math.Max( per, 1 )];
			for ( int v = 0; v < vertexCount; v++ )
			{
				if ( per == 4 )
				{
					for ( int k = 0; k < 4; k++ ) { p.Bones[v * 4 + k] = s.Bones[v * 4 + k]; p.Weights[v * 4 + k] = s.Weights[v * 4 + k]; }
					continue;
				}

				for ( int k = 0; k < per; k++ ) order[k] = k;
				var at = v * per;
				Array.Sort( order, 0, per, Comparer<int>.Create( ( a, b ) => s.Weights[at + b].CompareTo( s.Weights[at + a] ) ) );
				float sum = 0;
				for ( int k = 0; k < 4 && k < per; k++ )
				{
					p.Bones[v * 4 + k] = s.Bones[at + order[k]];
					p.Weights[v * 4 + k] = s.Weights[at + order[k]];
					sum += p.Weights[v * 4 + k];
				}

				if ( sum > 0 ) for ( int k = 0; k < 4; k++ ) p.Weights[v * 4 + k] /= sum;
			}
		}

		if ( s.Morph is { Count: > 0 } morph )
		{
			// The engine blends normalised shapes as base + sum(w * (shape - base)), relative ones as base + sum(w * shape).
			var relative = mesh.Data.BsRelative;
			p.MorphPos = new float[morph.Count][];
			p.MorphNrm = new float[morph.Count][];
			for ( int k = 0; k < morph.Count; k++ )
			{
				var shape = morph[k];
				if ( relative ) { p.MorphPos[k] = shape.Pos; p.MorphNrm[k] = shape.Nrm; continue; }
				var dp = new float[shape.Pos.Length];
				for ( int i = 0; i < dp.Length && i < s.Pos.Length; i++ ) dp[i] = shape.Pos[i] - s.Pos[i];
				p.MorphPos[k] = dp;
				if ( shape.Nrm is not null && s.Nrm is not null )
				{
					var dn = new float[shape.Nrm.Length];
					for ( int i = 0; i < dn.Length && i < s.Nrm.Length; i++ ) dn[i] = shape.Nrm[i] - s.Nrm[i];
					p.MorphNrm[k] = dn;
				}
			}
		}

		prepared.Add( s, p );
		return p;
	}

	/// <summary>The surface with the blend shape weights applied, then skinned by the skeleton's bone matrices.</summary>
	RenderMesh Deform( MeshTable.Entry mesh, int index, SkeletonData skeleton, float[] weights, out int triangles )
	{
		var s = mesh.Data.Surfaces[index];
		var p = Prepare( mesh, s );
		var pos = (float[])s.Pos.Clone();
		var nrm = (float[])s.Nrm?.Clone();
		var tan = (float[])s.Tan?.Clone();
		if ( weights is not null )
		{
			for ( int k = 0; k < p.MorphPos.Length && k < weights.Length; k++ )
			{
				var w = weights[k];
				if ( MathF.Abs( w ) < 1e-6f ) continue;
				var dp = p.MorphPos[k];
				for ( int i = 0; i < pos.Length && i < dp.Length; i++ ) pos[i] += w * dp[i];
				if ( nrm is not null && p.MorphNrm[k] is { } dn ) for ( int i = 0; i < nrm.Length && i < dn.Length; i++ ) nrm[i] += w * dn[i];
			}
		}

		if ( skeleton is not null && p.Bones is not null )
		{
			var bones = skeleton.Bones;
			var boneCount = bones.Length / 12;
			for ( int v = 0; v * 3 + 2 < pos.Length && v * 4 + 3 < p.Bones.Length; v++ )
			{
				float x = pos[v * 3], y = pos[v * 3 + 1], z = pos[v * 3 + 2];
				float nx = nrm is null ? 0 : nrm[v * 3], ny = nrm is null ? 0 : nrm[v * 3 + 1], nz = nrm is null ? 0 : nrm[v * 3 + 2];
				float ox = 0, oy = 0, oz = 0, onx = 0, ony = 0, onz = 0, total = 0;
				for ( int k = 0; k < 4; k++ )
				{
					var w = p.Weights[v * 4 + k];
					var b = p.Bones[v * 4 + k];
					if ( w <= 0 || (uint)b >= (uint)boneCount ) continue;
					var m = b * 12;
					ox += w * (bones[m] * x + bones[m + 1] * y + bones[m + 2] * z + bones[m + 3]);
					oy += w * (bones[m + 4] * x + bones[m + 5] * y + bones[m + 6] * z + bones[m + 7]);
					oz += w * (bones[m + 8] * x + bones[m + 9] * y + bones[m + 10] * z + bones[m + 11]);
					onx += w * (bones[m] * nx + bones[m + 1] * ny + bones[m + 2] * nz);
					ony += w * (bones[m + 4] * nx + bones[m + 5] * ny + bones[m + 6] * nz);
					onz += w * (bones[m + 8] * nx + bones[m + 9] * ny + bones[m + 10] * nz);
					total += w;
				}

				if ( total <= 0 ) continue;
				pos[v * 3] = ox; pos[v * 3 + 1] = oy; pos[v * 3 + 2] = oz;
				if ( nrm is not null )
				{
					var l = MathF.Sqrt( onx * onx + ony * ony + onz * onz );
					if ( l > 1e-8f ) { nrm[v * 3] = onx / l; nrm[v * 3 + 1] = ony / l; nrm[v * 3 + 2] = onz / l; }
				}
			}
		}

		return MeshTable.Create( owner, s, pos, nrm, tan, $"godot mesh {mesh.Id}:{index} deformed", false, out triangles );
	}

	// ----------------------------------------------------------------------------------------------------------------
	// Multimeshes.

	/// <summary>Builds the placements of a multimesh instance.</summary>
	public void BuildMultiMesh( InstanceTable.Instance inst )
	{
		var d = inst.Data;
		var multi = owner.Others.GetMultiMesh( d.MultiMesh );
		if ( multi is null ) return;
		var mesh = owner.Meshes.Get( multi.Mesh > 0 ? multi.Mesh : d.Mesh );
		if ( mesh is null ) return;
		var state = new State { Instance = inst, Mesh = mesh };
		states[inst.Id] = state;
		Sync( state );
	}

	/// <summary>Makes the objects of a multimesh instance match the multimesh: count, transforms and colours.</summary>
	void Sync( State state )
	{
		var inst = state.Instance;
		var d = inst.Data;
		var multi = owner.Others.GetMultiMesh( d.MultiMesh );
		if ( multi is null ) return;
		var mesh = owner.Meshes.Get( multi.Mesh > 0 ? multi.Mesh : d.Mesh );
		if ( mesh is null ) return;
		state.MultiMesh = multi;
		state.Mesh = mesh;

		var stride = multi.Stride > 0 ? multi.Stride : 12;
		var count = Math.Clamp( multi.Count, 0, multi.Data.Length / stride );
		var color = multi.HasColor && multi.ColorOffset + 3 < stride;
		var translucent = d.Alpha < 1;
		if ( color )
			for ( int i = 0; i < count && !translucent; i++ ) translucent = multi.Data[i * stride + multi.ColorOffset + 3] < 1;

		var surfaces = new List<int>();
		for ( int s = 0; s < mesh.Surfaces.Length; s++ ) if ( mesh.Surfaces[s] is not null ) surfaces.Add( s );

		if ( translucent != state.Translucent || (state.Placements.Count > 0 && state.Placements[0].Objects.Length != surfaces.Count) )
		{
			// The material changes with it: start again.
			Truncate( state, 0 );
			state.Translucent = translucent;
		}

		Truncate( state, count );
		while ( state.Placements.Count < count )
		{
			var objects = new MeshObject[surfaces.Count];
			for ( int k = 0; k < surfaces.Count; k++ )
			{
				var s = surfaces[k];
				var id = MaterialId( d, mesh, s );
				var variant = VariantFor( id, mesh.Data.Surfaces[s], d.Alpha, translucent );
				var obj = new MeshObject( mesh.Surfaces[s], inst.Transform ) { MaterialOverride = variant ?? owner.Materials.Resolve( id ), CastShadows = inst.Casts };
				objects[k] = obj;
				inst.Parts.Add( new InstanceTable.Part { Object = obj, Surface = s, Triangles = mesh.Triangles[s] } );
				if ( inst.InWorld ) owner.World.Add( obj );
			}

			state.Placements.Add( new Placement { Objects = objects } );
		}

		var godot = inst.Godot ?? d.Xform;
		var local = new float[16];
		var world = new float[16];
		for ( int i = 0; i < count; i++ )
		{
			var at = i * stride;
			var data = multi.Data;
			// Rows of a 3x4 matrix to a column-major 4x4, then the instance's transform on top.
			local[0] = data[at]; local[1] = data[at + 4]; local[2] = data[at + 8]; local[3] = 0;
			local[4] = data[at + 1]; local[5] = data[at + 5]; local[6] = data[at + 9]; local[7] = 0;
			local[8] = data[at + 2]; local[9] = data[at + 6]; local[10] = data[at + 10]; local[11] = 0;
			local[12] = data[at + 3]; local[13] = data[at + 7]; local[14] = data[at + 11]; local[15] = 1;
			for ( int c = 0; c < 4; c++ )
				for ( int r = 0; r < 4; r++ )
					world[c * 4 + r] = godot[r] * local[c * 4] + godot[4 + r] * local[c * 4 + 1] + godot[8 + r] * local[c * 4 + 2] + godot[12 + r] * local[c * 4 + 3];
			var transform = Space.Transform( world );
			var tint = Color.White;
			if ( color )
			{
				var o = at + multi.ColorOffset;
				tint = new Color( data[o], data[o + 1], data[o + 2], Math.Clamp( data[o + 3] * d.Alpha, 0, 1 ) );
			}
			else if ( d.Alpha < 1 )
			{
				tint = new Color( 1, 1, 1, Math.Clamp( d.Alpha, 0, 1 ) );
			}

			foreach ( var obj in state.Placements[i].Objects )
			{
				obj.Transform = transform;
				obj.Tint = tint;
			}
		}
	}

	void Truncate( State state, int count )
	{
		var inst = state.Instance;
		while ( state.Placements.Count > count )
		{
			var last = state.Placements[^1];
			state.Placements.RemoveAt( state.Placements.Count - 1 );
			foreach ( var obj in last.Objects ) if ( inst.InWorld ) owner.World.Remove( obj );
			inst.Parts.RemoveRange( inst.Parts.Count - last.Objects.Length, last.Objects.Length );
		}
	}

	public void Dispose()
	{
		foreach ( var state in states.Values )
		{
			foreach ( var mesh in state.Deformed.Values ) mesh?.Free();
			foreach ( var mesh in state.LineMeshes ) mesh.Free();
		}

		states.Clear();
		lineMaterial?.Dispose();
		lineMaterial = null;
	}
}
