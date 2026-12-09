using System;
using System.Collections.Generic;
using NVec3 = System.Numerics.Vector3;
using NVec4 = System.Numerics.Vector4;
using Borealis;
using Borealis.Backend;
using Borealis.Gpu;
using Sandbox;

namespace Iron.Borealis;

/// <summary>
/// Skies of a frame: <see cref="SkyData"/> as Borealis sky materials. ProceduralSkyMaterial and PhysicalSkyMaterial draw with
/// Iron's <c>iron_sky_godot.shader</c> (their Godot formulas), PanoramaSkyMaterial with <c>iron_sky_panorama.shader</c>
/// (an equirectangular texture, sampled directly: no cube map is made). The material is made when a sky is first used and
/// again when its <see cref="SkyData.Version"/> changes.
/// </summary>
internal sealed class SkyState : IDisposable
{
	/// <summary>A sky of the table.</summary>
	public sealed class Entry
	{
		public int Id;
		public SkyData Data;
		public SkyDescription Description;
		public GpuMaterial Material;
		public GpuTexture Panorama, Cover;
		public bool PanoramaSrgb;
		public bool Ready;
	}

	readonly SceneRenderer owner;
	readonly Dictionary<int, Entry> entries = new();
	GpuTexture black;

	public SkyState( SceneRenderer owner ) => this.owner = owner;

	/// <summary>Number of skies made.</summary>
	public int Count => entries.Count;

	/// <summary>The sky of <paramref name="id"/>, made or kept up to date, or null when the frames never sent it or it is not a sky the renderer knows.</summary>
	public Entry Get( int id )
	{
		if ( id <= 0 ) return null;
		var data = owner.Others.GetSky( id );
		if ( data is null ) return null;
		if ( !entries.TryGetValue( id, out var entry ) || !ReferenceEquals( entry.Data, data ) && entry.Data.Version != data.Version )
		{
			Release( entry );
			entry = new Entry { Id = id, Data = data, Description = SkyDescription.From( data.Material ) };
			entries[id] = entry;
		}
		else
		{
			entry.Data = data;
		}

		if ( entry.Description.Kind == SkyKind.None ) return null;
		try
		{
			if ( !entry.Ready ) Make( entry );
			Bind( entry );
		}
		catch ( Exception e )
		{
			owner.Warn( $"sky-{id}", $"sky {id} could not be made: {e.Message}" );
			return null;
		}

		return entry;
	}

	/// <summary>Frees a sky.</summary>
	public void Free( int id )
	{
		if ( !entries.Remove( id, out var entry ) ) return;
		Release( entry );
	}

	static void Release( Entry entry ) => entry?.Material?.Dispose();

	void Make( Entry entry )
	{
		var device = owner.Device;
		var backend = device.Backend;
		var d = entry.Description;
		var name = $"godot sky {entry.Id}";
		if ( d.Kind == SkyKind.Panorama )
		{
			entry.Material = backend.CreateRawMaterial( name, "shaders/iron_sky_panorama.shader" );
		}
		else
		{
			entry.Material = backend.CreateRawMaterial( name, "shaders/iron_sky_godot.shader" );
			backend.SetFeaturesOnMaterial( entry.Material, new Dictionary<string, int> { ["F_MODEL"] = d.Kind == SkyKind.Physical ? 1 : 0 } );
			Set( entry, "g_vSkyTop", d.Top );
			Set( entry, "g_vSkyHorizon", d.Horizon );
			Set( entry, "g_vGroundBottom", d.GroundBottom );
			Set( entry, "g_vGroundHorizon", d.GroundHorizon );
			backend.SetValueOnMaterial( entry.Material, "g_vCurves", new[] { d.InvSkyCurve, d.InvGroundCurve, d.SunAngleMax, d.InvSunCurve } );
			backend.SetValueOnMaterial( entry.Material, "g_vCoverModulate", new[] { d.CoverModulate.X, d.CoverModulate.Y, d.CoverModulate.Z, d.CoverModulate.W } );
			backend.SetValueOnMaterial( entry.Material, "g_vRayleigh", new[] { d.RayleighColor.X, d.RayleighColor.Y, d.RayleighColor.Z, d.Rayleigh } );
			backend.SetValueOnMaterial( entry.Material, "g_vMie", new[] { d.MieColor.X, d.MieColor.Y, d.MieColor.Z, d.Mie } );
			Set( entry, "g_vGroundColor", d.GroundColor );
		}

		entry.Ready = true;
	}

	void Set( Entry entry, string name, NVec3 v ) => owner.Device.Backend.SetValueOnMaterial( entry.Material, name, new[] { v.X, v.Y, v.Z, 0f } );

	GpuTexture Black => black ??= owner.Device.CreateTexture( "black", 0, 0, 0, 255 );

	/// <summary>Binds the sky's textures when the table has a new one (a texture is replaced under its id).</summary>
	void Bind( Entry entry )
	{
		var backend = owner.Device.Backend;
		var d = entry.Description;
		if ( d.Kind == SkyKind.Panorama )
		{
			var entryTexture = owner.Textures.Get( d.PanoramaTexture );
			var texture = entryTexture?.Texture;
			var srgb = texture is not null && d.PanoramaSrgb && entryTexture.Format != "rgba16f";
			if ( !ReferenceEquals( texture, entry.Panorama ) || srgb != entry.PanoramaSrgb || entry.Panorama is null )
			{
				entry.Panorama = texture;
				entry.PanoramaSrgb = srgb;
				backend.SetTextureOnMaterial( entry.Material, "g_tSkyPanorama", texture ?? Black );
				backend.SetFeaturesOnMaterial( entry.Material, new Dictionary<string, int> { ["F_CUBEMAP"] = 0, ["F_SRGB"] = srgb ? 1 : 0 } );
			}
		}
		else
		{
			var cover = d.CoverTexture > 0 ? owner.Textures.Get( d.CoverTexture )?.Texture : null;
			if ( !ReferenceEquals( cover, entry.Cover ) || entry.Cover is null )
			{
				entry.Cover = cover;
				backend.SetTextureOnMaterial( entry.Material, "g_tSkyCover", cover ?? Black );
				backend.SetValueOnMaterial( entry.Material, "g_flHasCover", new[] { cover is null ? 0f : 1f, 0, 0, 0 } );
			}
		}
	}

	/// <summary>Sets the suns of a frame on a sky made of <c>iron_sky_godot.shader</c> (the panorama has none).</summary>
	public void SetSuns( Entry entry, IReadOnlyList<SkySun> suns )
	{
		if ( entry.Description.Kind == SkyKind.Panorama ) return;
		var backend = owner.Device.Backend;
		var physical = entry.Description.Kind == SkyKind.Physical;
		var count = Math.Min( SkyModel.MaxSuns, suns.Count );
		backend.SetValueOnMaterial( entry.Material, "g_flSunCount", new[] { (float)count, 0, 0, 0 } );
		for ( int i = 0; i < SkyModel.MaxSuns; i++ )
		{
			var sun = i < count ? suns[i] : new SkySun( NVec3.UnitY, NVec3.Zero, 0, 0.01f );
			backend.SetValueOnMaterial( entry.Material, $"g_vSunDir{i}", new[] { sun.Direction.X, sun.Direction.Y, sun.Direction.Z, sun.Size } );
			// The procedural sky draws the colour times the energy; the physical sky takes the energy apart (g_vPhysical.w).
			var c = physical ? sun.Color : sun.Color * sun.Energy;
			backend.SetValueOnMaterial( entry.Material, $"g_vSunColor{i}", new[] { c.X, c.Y, c.Z, 0f } );
		}

		var d = entry.Description;
		backend.SetValueOnMaterial( entry.Material, "g_vPhysical", new[] { d.MieEccentricity, d.Turbidity, d.SunDiskScale, count > 0 ? suns[0].Energy : 1f } );
	}

	public void Dispose()
	{
		foreach ( var e in entries.Values ) Release( e );
		entries.Clear();
		black?.Dispose();
		black = null;
	}
}

/// <summary>The mean colour of a texture over the sphere an equirectangular panorama covers (the flat ambient of a panorama sky).</summary>
internal static class PanoramaAverage
{
	/// <summary>
	/// Mean of mip 0 of a 2d texture (the bytes of rgba8 decoded from sRGB, or not), each row weighted by its solid angle (sin of the polar angle), from a grid of
	/// at most 128 by 64 samples.
	/// </summary>
	public static NVec3 Of( TextureData t, bool decodeSrgb )
	{
		if ( t.Type != "2d" || t.Width <= 0 || t.Height <= 0 ) return NVec3.Zero;
		var half = t.Format == "rgba16f";
		var bytesPerPixel = half ? 8 : 4;
		if ( t.Data is null || t.Data.Length < t.Width * t.Height * bytesPerPixel ) return NVec3.Zero;

		var columns = Math.Min( 128, t.Width );
		var rows = Math.Min( 64, t.Height );
		var sum = NVec3.Zero;
		var weights = 0f;
		for ( int j = 0; j < rows; j++ )
		{
			var y = Math.Min( t.Height - 1, (int)((j + 0.5f) / rows * t.Height) );
			var weight = MathF.Sin( (j + 0.5f) / rows * MathF.PI );
			for ( int i = 0; i < columns; i++ )
			{
				var x = Math.Min( t.Width - 1, (int)((i + 0.5f) / columns * t.Width) );
				var at = (y * t.Width + x) * bytesPerPixel;
				NVec3 c;
				if ( half )
				{
					c = new NVec3( (float)BitConverter.ToHalf( t.Data, at ), (float)BitConverter.ToHalf( t.Data, at + 2 ), (float)BitConverter.ToHalf( t.Data, at + 4 ) );
				}
				else
				{
					c = new NVec3( t.Data[at], t.Data[at + 1], t.Data[at + 2] ) / 255f;
					if ( decodeSrgb ) c = new NVec3( Space.SrgbToLinear( c.X ), Space.SrgbToLinear( c.Y ), Space.SrgbToLinear( c.Z ) );
				}

				sum += c * weight;
				weights += weight;
			}
		}

		return weights > 0 ? sum / weights : NVec3.Zero;
	}
}
