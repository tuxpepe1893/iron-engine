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

		/// <summary>Surface index.</summary>
		public int Surface;

		/// <summary>Triangles of the surface.</summary>
		public int Triangles;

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
			foreach ( var part in inst.Parts ) owner.World.Remove( part.Object );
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
					Tint = d.Alpha < 1 ? new Color( 1, 1, 1, Math.Clamp( d.Alpha, 0, 1 ) ) : Color.White,
					CastShadows = inst.Casts && pass == 0,
					RenderOrder = material.Priority + pass,
				};
				inst.Parts.Add( new Part { Object = obj, Surface = s, Triangles = mesh.Triangles[s], Extra = pass > 0 } );
				pass++;
			}
		}

		owner.Geometry.PostBuild( inst );
		if ( wasInWorld ) Enter( inst );
	}

	void Enter( Instance inst )
	{
		foreach ( var part in inst.Parts ) owner.World.Add( part.Object );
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
			foreach ( var part in inst.Parts ) owner.World.Remove( part.Object );
			inst.InWorld = false;
			inWorld.RemoveAt( i );
		}
	}

	void Place( Instance inst, bool casts )
	{
		if ( inst.Casts != casts )
		{
			inst.Casts = casts;
			foreach ( var part in inst.Parts ) part.Object.CastShadows = casts && !part.Extra;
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
