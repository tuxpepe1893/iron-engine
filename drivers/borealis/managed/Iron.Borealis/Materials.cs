using System;
using System.Collections.Generic;
using Borealis;
using Borealis.Backend;
using Borealis.Gpu;
using Sandbox;

namespace Iron.Borealis;

/// <summary>
/// The material table: Godot materials (<see cref="MaterialData"/>) as Borealis materials of the standard Slang surface
/// (thirdparty/borealis/game/core/shaders/standard.shader). Core support: the albedo colour and albedo texture of
/// StandardMaterial3D / ORMMaterial3D (and the colour and first texture parameter of other shaders, as the three.js
/// renderer fell back to) and unshaded. Everything else a feature track adds in <see cref="Apply"/>: roughness, metallic,
/// normal map, emission, AO, uv transform, cull mode, transparency (blend, alpha scissor), next pass and overlay.
/// A material keeps one Borealis material for its whole life: parameters change in place, so users of the id need not
/// rebuild (a track that must swap the Borealis material calls <see cref="InstanceTable.MaterialReplaced"/>).
/// </summary>
internal sealed partial class MaterialTable : IDisposable
{
	/// <summary>Parameter names the colour is looked up under, in order (as materials.js).</summary>
	public static readonly string[] ColorParams = { "albedo", "albedo_color", "base_color", "color", "modulate", "tint", "fill_color", "line_color", "main_color" };

	/// <summary>Texture names the albedo texture is looked up under, in order (as materials.js).</summary>
	public static readonly string[] TextureParams = { "texture_albedo", "albedo_texture", "base_texture", "main_texture", "albedo_tex", "tex", "texture", "tex_albedo", "main_tex" };

	/// <summary>A material of the table.</summary>
	public sealed class Entry
	{
		/// <summary>Id.</summary>
		public int Id;

		/// <summary>The last upsert.</summary>
		public MaterialData Data;

		/// <summary>The Borealis material.</summary>
		public GpuMaterial Material;

		/// <summary>Uniform name to the texture id it is bound to, for the rebinding when a texture is replaced.</summary>
		public readonly Dictionary<string, int> Bindings = new();

		/// <summary>Draw with alpha blending whatever the material says (instances with alpha below one, see MaterialVariants.cs).</summary>
		public bool ForceTranslucent;
	}

	readonly SceneRenderer owner;
	readonly Dictionary<int, Entry> entries = new();
	GpuMaterial defaultMaterial;

	public MaterialTable( SceneRenderer owner ) => this.owner = owner;

	/// <summary>Number of materials held.</summary>
	public int Count => entries.Count;

	/// <summary>The material for surfaces without one: white, lit.</summary>
	public GpuMaterial Default => defaultMaterial ??= owner.Device.CreateLitMaterial( "Godot default", Color.White );

	/// <summary>The entry of <paramref name="id"/>, or null.</summary>
	public Entry Get( int id ) => id > 0 && entries.TryGetValue( id, out var e ) ? e : null;

	/// <summary>The Borealis material of <paramref name="id"/>; the default when there is none (0, -1, unknown).</summary>
	public GpuMaterial Resolve( int id ) => Get( id )?.Material ?? Default;

	/// <summary>Creates or updates a material.</summary>
	public void Upsert( MaterialData m )
	{
		if ( !entries.TryGetValue( m.Id, out var entry ) )
		{
			entry = new Entry { Id = m.Id };
			entries[m.Id] = entry;
		}

		entry.Data = m;
		try
		{
			Apply( entry );
		}
		catch ( Exception e )
		{
			owner.Warn( $"material-{m.Id}", $"material {m.Id} could not be applied: {e.Message}" );
		}

		owner.Instances.MaterialChanged( m.Id );
	}

	/// <summary>Frees a material. Instances that used it draw with the default one.</summary>
	public void Free( int id )
	{
		if ( !entries.Remove( id, out var entry ) ) return;
		owner.Instances.MaterialChanged( id );
		entry.Material?.Dispose();
	}

	/// <summary>
	/// Sets the Borealis material from the Godot one. The extension point of the material track: it may replace
	/// <see cref="Entry.Material"/> (then call <see cref="InstanceTable.MaterialReplaced"/>) or set more values.
	/// </summary>
	void Apply( Entry entry )
	{
		var data = entry.Data;
		var backend = owner.Device.Backend;
		var color = FindColor( data, out _ );
		if ( entry.Material is null ) entry.Material = backend.CreateMaterial( $"godot material {data.Id}", new Color( color[0], color[1], color[2] ) );
		else backend.SetValueOnMaterial( entry.Material, "g_vColorTint", new[] { color[0], color[1], color[2], 0f } );

		// Albedo texture: the first of the usual names that is bound; white where there is none.
		var bound = false;
		entry.Bindings.Clear();
		foreach ( var name in TextureParams )
		{
			if ( !data.Textures.TryGetValue( name, out var reference ) ) continue;
			entry.Bindings["g_tColor"] = reference.Id;
			bound = true;
			break;
		}

		BindTextures( entry );
		if ( !bound ) backend.SetTextureOnMaterial( entry.Material, "g_tColor", owner.Device.WhiteTexture );

		// Without compiled materials the standard surface's other textures are ours to set (as BorealisDevice.CreateLitMaterial):
		// a flat normal with roughness 0.5, white occlusion. Left unset the surface draws black.
		backend.SetTextureOnMaterial( entry.Material, "g_tNormal", owner.Device.FlatNormalTexture );
		backend.SetTextureOnMaterial( entry.Material, "g_tAmbientOcclusion", owner.Device.WhiteTexture );

		backend.SetFeaturesOnMaterial( entry.Material, new Dictionary<string, int> { ["F_UNLIT"] = data.Flags.TryGetValue( "unshaded", out var u ) && u is true ? 1 : 0, ["F_TRANSLUCENT"] = entry.ForceTranslucent ? 1 : 0 } );
	}

	void BindTextures( Entry entry )
	{
		var backend = owner.Device.Backend;
		foreach ( var (slot, id) in entry.Bindings )
		{
			var texture = owner.Textures.Get( id )?.Texture;
			backend.SetTextureOnMaterial( entry.Material, slot, texture ?? owner.Device.WhiteTexture );
		}
	}

	/// <summary>A texture was created, replaced or freed: the materials that name it bind the new one.</summary>
	public void TextureChanged( int textureId )
	{
		foreach ( var entry in entries.Values )
		{
			if ( entry.Material is null ) continue;
			foreach ( var id in entry.Bindings.Values )
			{
				if ( id != textureId ) continue;
				BindTextures( entry );
				break;
			}
		}
	}

	/// <summary>The colour of a material (sRGB rgb, alpha) by <see cref="ColorParams"/>; white where there is none.</summary>
	public static float[] FindColor( MaterialData data, out bool found )
	{
		foreach ( var name in ColorParams )
		{
			if ( data.Params.TryGetValue( name, out var value ) && value is float[] { Length: >= 3 } c )
			{
				found = true;
				return new[] { c[0], c[1], c[2], c.Length > 3 ? c[3] : 1f };
			}
		}

		found = false;
		return new[] { 1f, 1f, 1f, 1f };
	}

	public void Dispose()
	{
		foreach ( var e in entries.Values ) e.Material?.Dispose();
		entries.Clear();
		DisposeVariants();
		defaultMaterial?.Dispose();
		defaultMaterial = null;
	}
}
