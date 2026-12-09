using System;
using System.Collections.Generic;
using Borealis;
using Borealis.Backend;
using Borealis.Gpu;
using Sandbox;

namespace Iron.Borealis;

/// <summary>
/// Materials derived from a Godot material for the geometry features: the alpha blended twin of a material (instances whose
/// alpha is below one), and the surfaces that read the mesh's vertex colour (vertex_color.shader, lit, and iron_unlit.shader,
/// unshaded). A variant is made on first use and made again when the material is upserted again.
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
	readonly Dictionary<(int, int, bool), Variant> tintedVariants = new();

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
	/// The material of <paramref name="id"/> with its colour multiplied by <paramref name="tint"/>, the mean vertex colour of a
	/// surface (linear rgb), drawn translucent when <paramref name="translucent"/>. The stand-in for vertex colours as albedo (see
	/// <see cref="GeometryState.VertexColorVariants"/>): right for a mesh of one colour, the mean of the gradient otherwise. Meshes
	/// whose means agree to 1/64 share a material.
	/// </summary>
	public GpuMaterial TintedVariant( int id, float[] tint, bool translucent )
	{
		var data = Get( id )?.Data ?? EmptyData;
		var q = Math.Clamp( (int)MathF.Round( tint[0] * 63 ), 0, 63 ) << 12 | Math.Clamp( (int)MathF.Round( tint[1] * 63 ), 0, 63 ) << 6 | Math.Clamp( (int)MathF.Round( tint[2] * 63 ), 0, 63 );
		var key = (id, q, translucent);
		if ( tintedVariants.TryGetValue( key, out var v ) )
		{
			if ( ReferenceEquals( v.Data, data ) ) return v.Material;
			v.Material?.Dispose();
		}

		var quantized = new[] { (q >> 12 & 63) / 63f, (q >> 6 & 63) / 63f, (q & 63) / 63f };
		var entry = new Entry { Id = id, Data = data, ForceTranslucent = translucent, VertexTint = quantized };
		Apply( entry );
		tintedVariants[key] = new Variant { Data = data, Material = entry.Material, Entry = entry };
		return entry.Material;
	}

	/// <summary>
	/// A surface that multiplies the albedo by the mesh's vertex colour: lit (vertex_color.shader) or unshaded (iron_unlit.shader),
	/// with the colour and albedo texture of material <paramref name="id"/>.
	/// </summary>
	public GpuMaterial ColorVariant( int id, bool unshaded )
	{
		var data = Get( id )?.Data ?? EmptyData;
		if ( colorVariants.TryGetValue( (id, unshaded), out var v ) )
		{
			if ( ReferenceEquals( v.Data, data ) && !TexturesChanged( v ) ) return v.Material;
			v.Material?.Dispose();
		}

		var backend = owner.Device.Backend;
		var shader = unshaded ? "shaders/iron_unlit.shader" : "shaders/vertex_color.shader";
		var material = backend.CreateMaterial( $"godot material {id} vertex colour", shader );
		if ( !owner.Device.CompileSurface( shader, out var error ) ) owner.Warn( shader, error );
		var color = FindColor( data, out _ );
		backend.SetValueOnMaterial( material, "g_vColorTint", new[] { color[0], color[1], color[2], 0f } );
		GpuTexture albedo = null;
		foreach ( var name in TextureParams )
		{
			if ( data.Textures.TryGetValue( name, out var reference ) && owner.Textures.Get( reference.Id )?.Texture is { } t ) { albedo = t; break; }
		}

		backend.SetTextureOnMaterial( material, "g_tColor", albedo ?? owner.Device.WhiteTexture );
		backend.SetTextureOnMaterial( material, "g_tNormal", owner.Device.FlatNormalTexture );
		backend.SetTextureOnMaterial( material, "g_tAmbientOcclusion", owner.Device.WhiteTexture );
		colorVariants[(id, unshaded)] = new Variant { Data = data, Material = material, Entry = new Entry { Id = id, Data = data, Material = material } };
		return material;
	}

	bool TexturesChanged( Variant v )
	{
		// A texture that arrived after the variant was made (the albedo was white then) makes the variant stale.
		foreach ( var name in TextureParams )
		{
			if ( v.Data.Textures.TryGetValue( name, out var reference ) && owner.Textures.Get( reference.Id ) is not null && !v.Entry.Bindings.ContainsKey( "seen" + reference.Id ) )
			{
				v.Entry.Bindings["seen" + reference.Id] = 1;
				return true;
			}
		}

		return false;
	}

	void DisposeVariants()
	{
		foreach ( var v in translucentVariants.Values ) v.Material?.Dispose();
		foreach ( var v in colorVariants.Values ) v.Material?.Dispose();
		foreach ( var v in tintedVariants.Values ) v.Material?.Dispose();
		tintedVariants.Clear();
		translucentVariants.Clear();
		colorVariants.Clear();
	}
}
