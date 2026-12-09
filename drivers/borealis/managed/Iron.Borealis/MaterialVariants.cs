using System;
using System.Collections.Generic;
using Borealis;
using Borealis.Backend;
using Borealis.Gpu;
using Sandbox;

namespace Iron.Borealis;

/// <summary>
/// Materials derived from a Godot material for the geometry features: the alpha blended twin of a material (instances whose
/// alpha is below one), and the twin that reads the mesh's vertex colour (iron_vertex_color.shader). A variant is made on first use and made again when the material is upserted again.
/// </summary>
internal sealed partial class MaterialTable
{
	sealed class Variant
	{
		public MaterialData Data;
		public GpuMaterial Material;
		public Entry Entry;
	}

	readonly Dictionary<int, Variant> translucentVariants = new();
	readonly Dictionary<(int, bool), Variant> colorVariants = new();

	/// <summary>The data of a material the table does not hold: the white default.</summary>
	static readonly MaterialData EmptyData = new() { Id = 0, Valid = true, Code = "" };

	/// <summary>
	/// The Borealis material of <paramref name="id"/> drawn with alpha blending. <see cref="Entry.ForceTranslucent"/> makes
	/// <c>Apply</c> turn the translucent feature on; the variant is built by the same <c>Apply</c> as the material itself.
	/// </summary>
	public GpuMaterial TranslucentVariant( int id )
	{
		var data = Get( id )?.Data ?? EmptyData;
		if ( translucentVariants.TryGetValue( id, out var v ) )
		{
			if ( ReferenceEquals( v.Data, data ) ) return v.Material;
			v.Material?.Dispose();
		}

		var entry = new Entry { Id = id, Data = data, ForceTranslucent = true };
		Apply( entry );
		translucentVariants[id] = new Variant { Data = data, Material = entry.Material, Entry = entry };
		return entry.Material;
	}

	/// <summary>
	/// The material of <paramref name="id"/> drawn with <c>iron_vertex_color.shader</c>: the same material, with the mesh's vertex colour
	/// multiplied into the albedo per vertex (a gradient stays a gradient), translucent when <paramref name="translucent"/> forces it.
	/// Made on first use and made again when the material is upserted again or one of its textures changes.
	/// </summary>
	public GpuMaterial VertexColorVariant( int id, bool translucent )
	{
		var data = Get( id )?.Data ?? EmptyData;
		var key = (id, translucent);
		if ( colorVariants.TryGetValue( key, out var v ) )
		{
			if ( ReferenceEquals( v.Data, data ) ) return v.Material;
			v.Material?.Dispose();
		}

		var entry = new Entry { Id = id, Data = data, ForceTranslucent = translucent, VertexColored = true };
		Apply( entry );
		colorVariants[key] = new Variant { Data = data, Material = entry.Material, Entry = entry };
		return entry.Material;
	}

	/// <summary>The entries of the variants, for rebinding their textures.</summary>
	IEnumerable<Entry> VariantEntries()
	{
		foreach ( var v in translucentVariants.Values ) yield return v.Entry;
		foreach ( var v in colorVariants.Values ) yield return v.Entry;
	}

	void DisposeVariants()
	{
		foreach ( var v in translucentVariants.Values ) v.Material?.Dispose();
		foreach ( var v in colorVariants.Values ) v.Material?.Dispose();
		translucentVariants.Clear();
		colorVariants.Clear();
	}
}
