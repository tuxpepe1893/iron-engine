using System;
using System.Collections.Generic;
using Borealis;
using Sandbox;

namespace Iron.Borealis;

/// <summary>
/// The instance table: one <see cref="MeshObject"/> (a "part") per drawable surface of an instance, in the
/// <see cref="RenderWorld"/> while the instance is visible or casts a shadow for a light. Parts are rebuilt lazily
/// (<see cref="Instance.Rebuild"/>) when the instance, its mesh or one of its materials changed.
/// </summary>
internal sealed class InstanceTable : IDisposable
{
	/// <summary>An instance of the table.</summary>
	public sealed class Instance
	{
		/// <summary>Id.</summary>
		public int Id;

		/// <summary>The last upsert.</summary>
		public InstanceData Data;

		/// <summary>World transform, Borealis space.</summary>
		public Transform Transform;

		/// <summary>World transform as sent (Godot space, 16 floats), kept current by <see cref="Move"/>.</summary>
		public float[] Godot;

		/// <summary>Objects of the instance, one per surface drawn.</summary>
		public readonly List<Part> Parts = new();

		/// <summary>Parts have to be built again before the next draw.</summary>
		public bool Rebuild = true;

		/// <summary>The parts are in the world.</summary>
		public bool InWorld;

		/// <summary>Frame number it was last visible in; casting is decided by the caster lists.</summary>
		public long Mark;

		/// <summary>Whether the instance casts shadows (as last set on its objects).</summary>
		public bool Casts = true;

		/// <summary>Mesh and material ids the instance is indexed under.</summary>
		public readonly List<int> LinkedMaterials = new();
		public int LinkedMesh;
	}

	/// <summary>One surface of an instance.</summary>
	public sealed class Part
	{
		/// <summary>The Borealis object.</summary>
		public MeshObject Object;

		/// <summary>
		/// Billboards only: the object that casts the shadow (not drawn in the main view). The drawn object faces the camera, its
		/// shadow faces the light, as in Godot, where the billboard vertex code turns the object to whichever camera renders the pass.
		/// </summary>
		public MeshObject Shadow;

		/// <summary>Surface index.</summary>
		public int Surface;

		/// <summary>Triangles of the surface.</summary>
		public int Triangles;

		/// <summary>The material's billboard mode (0 none, 1 enabled, 2 Y-billboard) and whether it keeps the scale.</summary>
		public int Billboard;
		public bool KeepScale;

		/// <summary>A next pass or overlay drawn over the surface's own material: not counted, casts no shadow.</summary>
		public bool Extra;
	}

	readonly SceneRenderer owner;
	readonly Dictionary<int, Instance> instances = new();
	readonly Dictionary<int, HashSet<Instance>> byMesh = new();
	readonly Dictionary<int, HashSet<Instance>> byMaterial = new();
	readonly List<Instance> inWorld = new();
	long frame;

	public InstanceTable( SceneRenderer owner ) => this.owner = owner;

	/// <summary>Number of instances held.</summary>
	public int Count => instances.Count;

	/// <summary>Number of instances whose objects are in the world.</summary>
	public int InWorldCount => inWorld.Count;

	/// <summary>The instance of <paramref name="id"/>, or null.</summary>
	public Instance Get( int id ) => instances.GetValueOrDefault( id );

	/// <summary>Creates or replaces an instance (<c>instances</c> upsert).</summary>
	public void Upsert( InstanceData d )
	{
		if ( !instances.TryGetValue( d.Id, out var inst ) )
		{
			inst = new Instance { Id = d.Id };
			instances[d.Id] = inst;
		}
		else
		{
			Unlink( inst );
		}

		inst.Data = d;
		inst.Transform = Space.Transform( d.Xform );
		inst.Godot = d.Xform;
		inst.Rebuild = true;
		Link( inst );
	}

	/// <summary>New transforms (<c>moved</c>).</summary>
	public void Move( int[] ids, float[] transforms )
	{
		for ( int i = 0; i < ids.Length && (i + 1) * 16 <= transforms.Length; i++ )
		{
			if ( !instances.TryGetValue( ids[i], out var inst ) ) continue;
			inst.Transform = Space.Transform( transforms, i * 16 );
			inst.Godot = transforms.AsSpan( i * 16, 16 ).ToArray();
			if ( inst.Data.MultiMesh <= 0 ) foreach ( var part in inst.Parts ) if ( part.Object.Mesh is not null && !owner.Geometry.IsWorldSpace( inst, part ) ) part.Object.Transform = inst.Transform;
			owner.Geometry.Moved( inst );
		}
	}

	/// <summary>Frees an instance: its objects leave the world.</summary>
	public void Free( int id )
	{
		if ( !instances.Remove( id, out var inst ) ) return;
		Unlink( inst );
		inWorld.Remove( inst );
		Release( inst );
	}

	/// <summary>The mesh of this id was created, replaced or freed: the instances that draw it rebuild.</summary>
	public void MeshChanged( int meshId )
	{
		if ( meshId <= 0 || !byMesh.TryGetValue( meshId, out var set ) ) return;
		foreach ( var inst in set )
		{
			// A freed mesh must not be drawn: the objects leave the world now (Build puts them back when they are visible).
			inst.Rebuild = true;
			if ( inst.InWorld ) inWorld.Remove( inst );
			Release( inst );
		}
	}

	/// <summary>A material was created, updated or freed: the instances that use it rebuild (the objects look it up again).</summary>
	public void MaterialChanged( int materialId ) => Mark( byMaterial, materialId );

	/// <summary>A material's Borealis material was replaced by another (see <see cref="MaterialTable"/>).</summary>
	public void MaterialReplaced( int materialId ) => Mark( byMaterial, materialId );

	void Mark( Dictionary<int, HashSet<Instance>> index, int id )
	{
		if ( id <= 0 || !index.TryGetValue( id, out var set ) ) return;
		foreach ( var inst in set ) inst.Rebuild = true;
	}

	void Link( Instance inst )
	{
		var d = inst.Data;
		inst.LinkedMesh = d.Mesh;
		Add( byMesh, d.Mesh, inst );
		LinkMaterial( inst, d.Override );
		LinkMaterial( inst, d.Overlay );
		foreach ( var m in d.Mats ) LinkMaterial( inst, m );
		if ( d.Mesh > 0 && owner.Meshes.Get( d.Mesh ) is { } mesh )
		{
			foreach ( var m in mesh.Materials ) LinkMaterial( inst, m );
		}
	}

	void LinkMaterial( Instance inst, int id )
	{
		if ( id <= 0 ) return;
		inst.LinkedMaterials.Add( id );
		Add( byMaterial, id, inst );
	}

	void Unlink( Instance inst )
	{
		Remove( byMesh, inst.LinkedMesh, inst );
		foreach ( var m in inst.LinkedMaterials ) Remove( byMaterial, m, inst );
		inst.LinkedMaterials.Clear();
		inst.LinkedMesh = 0;
	}

	static void Add( Dictionary<int, HashSet<Instance>> index, int id, Instance inst )
	{
		if ( id <= 0 ) return;
		if ( !index.TryGetValue( id, out var set ) ) index[id] = set = new HashSet<Instance>();
		set.Add( inst );
	}

	static void Remove( Dictionary<int, HashSet<Instance>> index, int id, Instance inst )
	{
		if ( id > 0 && index.TryGetValue( id, out var set ) && set.Remove( inst ) && set.Count == 0 ) index.Remove( id );
	}

	/// <summary>Takes the objects of an instance out of the world and forgets them.</summary>
	void Release( Instance inst )
	{
		if ( inst.InWorld )
		{
			foreach ( var part in inst.Parts ) { owner.World.Remove( part.Object ); if ( part.Shadow is not null ) owner.World.Remove( part.Shadow ); }
			inst.InWorld = false;
		}

		owner.Geometry.Release( inst );
		inst.Parts.Clear();
	}

	/// <summary>
	/// The objects of an instance: its mesh's surfaces with their materials (instance override, then the surface override
	/// of <see cref="InstanceData.Mats"/>, then the mesh's own). The extension point for next pass, overlay, multimesh,
	/// skinning and blend shapes.
	/// </summary>
	void Build( Instance inst )
	{
		var wasInWorld = inst.InWorld;
		Release( inst );
		inst.Rebuild = false;
		Unlink( inst );
		Link( inst );
		var d = inst.Data;
		if ( d.MultiMesh > 0 )
		{
			owner.Geometry.BuildMultiMesh( inst );
			if ( wasInWorld ) Enter( inst );
			return;
		}

		var mesh = owner.Meshes.Get( d.Mesh );
		if ( mesh is null ) return;

		for ( int s = 0; s < mesh.Surfaces.Length; s++ )
		{
			var geometry = mesh.Surfaces[s];
			if ( geometry is null ) continue;
			var id = d.Override > 0 ? d.Override : s < d.Mats.Length && d.Mats[s] > 0 ? d.Mats[s] : mesh.Materials[s];
			// The surface's material, its next passes, then the instance's overlay and its passes (as bridge.js).
			var pass = 0;
			foreach ( var material in owner.Materials.Passes( id, d.Overlay ) )
			{
				var obj = new MeshObject( material.CullFront ? owner.Meshes.FlippedSurface( mesh, s ) ?? geometry : geometry, inst.Transform )
				{
					MaterialOverride = material.Material,
					Attributes = owner.ReceiverLayers( d.Layers ),
					Tint = d.Alpha < 1 ? new Color( 1, 1, 1, Math.Clamp( d.Alpha, 0, 1 ) ) : Color.White,
					CastShadows = inst.Casts && pass == 0,
					RenderOrder = material.Priority + pass,
				};
				var part = new Part { Object = obj, Surface = s, Triangles = mesh.Triangles[s], Extra = pass > 0, Billboard = material.Info?.Billboard ?? 0, KeepScale = material.Info?.KeepScale ?? false };
				if ( part.Billboard != 0 && pass == 0 )
				{
					part.Shadow = new MeshObject( obj.Mesh, inst.Transform ) { MaterialOverride = obj.MaterialOverride, GameLayers = false, CastShadows = inst.Casts, RenderOrder = obj.RenderOrder };
					obj.CastShadows = false;
				}

				inst.Parts.Add( part );
				pass++;
			}
		}

		owner.Geometry.PostBuild( inst );
		if ( wasInWorld ) Enter( inst );
	}

	void Enter( Instance inst )
	{
		foreach ( var part in inst.Parts ) { owner.World.Add( part.Object ); if ( part.Shadow is not null ) owner.World.Add( part.Shadow ); }
		inst.InWorld = true;
	}

	/// <summary>
	/// Puts exactly the visible instances and the shadow casters of the lights into the world (the others leave it) and
	/// updates their shadow casting. <paramref name="castAll"/>: a shadow casting light has no caster list, so everything
	/// visible casts.
	/// </summary>
	public void Update( int[] visible, HashSet<int> casters, bool castAll, out int drawCalls, out long primitives, out int shadowCasters )
	{
		frame++;
		drawCalls = 0;
		primitives = 0;
		shadowCasters = 0;

		foreach ( var id in visible )
		{
			if ( !instances.TryGetValue( id, out var inst ) ) continue;
			inst.Mark = frame;
			Place( inst, castAll || casters.Contains( id ) );
			if ( !inst.InWorld ) continue;
			foreach ( var part in inst.Parts )
			{
				drawCalls++;
				primitives += part.Triangles;
				if ( inst.Casts && !part.Extra ) shadowCasters++;
			}
		}

		foreach ( var id in casters )
		{
			if ( !instances.TryGetValue( id, out var inst ) || inst.Mark == frame ) continue;
			inst.Mark = frame;
			Place( inst, true );
			if ( inst.InWorld ) foreach ( var part in inst.Parts ) if ( !part.Extra ) shadowCasters++;
		}

		// What was in the world last frame and is neither visible nor a caster leaves it.
		for ( int i = inWorld.Count - 1; i >= 0; i-- )
		{
			var inst = inWorld[i];
			if ( inst.Mark == frame && instances.ContainsKey( inst.Id ) ) continue;
			foreach ( var part in inst.Parts ) { owner.World.Remove( part.Object ); if ( part.Shadow is not null ) owner.World.Remove( part.Shadow ); }
			inst.InWorld = false;
			inWorld.RemoveAt( i );
		}
	}

	/// <summary>
	/// Turns the objects of billboard materials to the camera (<paramref name="camera"/>: Godot's camera transform, 16 floats), as
	/// the shader BaseMaterial3D generates does: the basis becomes the camera's (Y-billboard: the camera's right, the object's up and
	/// their cross product), the origin stays, and the object's scale is dropped unless the material keeps it.
	/// </summary>
	public void ApplyBillboards( float[] camera )
	{
		foreach ( var inst in inWorld )
		{
			if ( inst.Data.MultiMesh > 0 || inst.Godot is null ) continue;
			foreach ( var part in inst.Parts )
			{
				if ( part.Billboard == 0 || part.Object.Mesh is null || owner.Geometry.IsWorldSpace( inst, part ) ) continue;
				part.Object.Transform = Space.Transform( BillboardMatrix( inst.Godot, camera, part.Billboard, part.KeepScale ) );
				if ( part.Shadow is not { } shadow ) continue;
				// What the features changed on the drawn object (a deformed mesh, a variant material) follows to the shadow's.
				if ( !ReferenceEquals( shadow.Mesh, part.Object.Mesh ) ) shadow.Mesh = part.Object.Mesh;
				if ( !ReferenceEquals( shadow.MaterialOverride, part.Object.MaterialOverride ) ) shadow.MaterialOverride = part.Object.MaterialOverride;
				var facing = ShadowCamera( inst.Godot, camera );
				var m = BillboardMatrix( inst.Godot, facing, part.Billboard, part.KeepScale );
				// The shadow quad faces the light and so cuts the drawn quad: the part of it behind the cut would shadow the billboard
				// itself. Moving the shadow behind the drawn quad along the light (by its bounding radius) clears that; only the shadow
				// on the ground slides by that much.
				if ( !ReferenceEquals( facing, camera ) )
				{
					var radius = part.Object.LocalBounds.Extents.Length / Space.Inches * MathF.Max( 1f, MathF.Max( Len( m, 0 ), MathF.Max( Len( m, 4 ), Len( m, 8 ) ) ) );
					m[12] -= facing[8] * radius; m[13] -= facing[9] * radius; m[14] -= facing[10] * radius;
				}

				shadow.Transform = Space.Transform( m );
			}
		}
	}

	/// <summary>
	/// The camera a billboard's shadow is drawn from (Godot space): the shadow casting light's transform (a directional or spot light's
	/// own; an omni light looks at the object), or <paramref name="fallback"/> (the view camera) when no light casts.
	/// </summary>
	static float Len( float[] m, int at ) => MathF.Sqrt( m[at] * m[at] + m[at + 1] * m[at + 1] + m[at + 2] * m[at + 2] );

	float[] ShadowCamera( float[] model, float[] fallback )
	{
		if ( owner.Lights.ShadowLight is not { Xform: { Length: >= 16 } x } light ) return fallback;
		if ( light.Type != FrameEnums.LightOmni ) return x;
		var z = new System.Numerics.Vector3( x[12] - model[12], x[13] - model[13], x[14] - model[14] );
		z = z.LengthSquared() > 1e-12f ? System.Numerics.Vector3.Normalize( z ) : System.Numerics.Vector3.UnitZ;
		var right = System.Numerics.Vector3.Cross( System.Numerics.Vector3.UnitY, z );
		right = right.LengthSquared() > 1e-8f ? System.Numerics.Vector3.Normalize( right ) : System.Numerics.Vector3.UnitX;
		var up = System.Numerics.Vector3.Cross( z, right );
		return [right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0, z.X, z.Y, z.Z, 0, x[12], x[13], x[14], 1];
	}

	/// <summary>The model matrix (Godot space, column-major) of a billboard, see <see cref="ApplyBillboards"/>.</summary>
	internal static float[] BillboardMatrix( float[] model, float[] camera, int mode, bool keepScale )
	{
		static float Len( float[] m, int at ) => MathF.Sqrt( m[at] * m[at] + m[at + 1] * m[at + 1] + m[at + 2] * m[at + 2] );
		var r = new float[16];
		r[12] = model[12]; r[13] = model[13]; r[14] = model[14]; r[15] = 1;
		float sx = keepScale ? Len( model, 0 ) : 1, sy = keepScale ? Len( model, 4 ) : 1, sz = keepScale ? Len( model, 8 ) : 1;
		if ( mode == 1 )
		{
			for ( int i = 0; i < 3; i++ ) { r[i] = camera[i] * sx; r[4 + i] = camera[4 + i] * sy; r[8 + i] = camera[8 + i] * sz; }
			return r;
		}

		// Y-billboard: x = the camera's right, y = the model's y, z = right x y, normalised.
		var right = new System.Numerics.Vector3( camera[0], camera[1], camera[2] );
		var up = new System.Numerics.Vector3( model[4], model[5], model[6] );
		var z = System.Numerics.Vector3.Cross( right, up );
		z = z.LengthSquared() > 1e-12f ? System.Numerics.Vector3.Normalize( z ) : new System.Numerics.Vector3( camera[8], camera[9], camera[10] );
		r[0] = right.X * sx; r[1] = right.Y * sx; r[2] = right.Z * sx;
		// Without keep scale the object's own y column stays (it carries the scale there too).
		r[4] = up.X; r[5] = up.Y; r[6] = up.Z;
		r[8] = z.X * sz; r[9] = z.Y * sz; r[10] = z.Z * sz;
		return r;
	}

	void Place( Instance inst, bool casts )
	{
		if ( inst.Casts != casts )
		{
			inst.Casts = casts;
			foreach ( var part in inst.Parts ) (part.Shadow ?? part.Object).CastShadows = casts && !part.Extra;
		}

		if ( inst.Rebuild ) Build( inst );
		if ( inst.InWorld ) return;
		Enter( inst );
		inWorld.Add( inst );
	}

	public void Dispose()
	{
		foreach ( var inst in instances.Values ) Release( inst );
		instances.Clear();
		byMesh.Clear();
		byMaterial.Clear();
		inWorld.Clear();
	}
}
