using System;
using System.Collections.Generic;
using System.Linq;
using Borealis;
using Borealis.Backend;
using Borealis.Gpu;

namespace Iron.Borealis;

/// <summary>
/// The texture table: <see cref="TextureData"/> uploads by id (<c>frame.textures</c>), as Borealis textures. A re-upload
/// with a new version makes a new texture and frees the old one; the materials that name the id are told to bind again.
/// Cube, array and 3d textures are kept as data only so far (Borealis' <see cref="TextureDesc"/> has no sampled cube or
/// array): the feature tracks for the sky and environment extend <see cref="Upload"/>.
/// </summary>
internal sealed class TextureTable : IDisposable
{
	/// <summary>A texture of the table.</summary>
	public sealed class Entry
	{
		/// <summary>Id.</summary>
		public int Id;

		/// <summary>Version of the last upload.</summary>
		public long Version;

		/// <summary>The GPU texture; null for the kinds that are not uploaded (see the class remarks).</summary>
		public GpuTexture Texture;

		/// <summary>Description of the upload (without the data).</summary>
		public string Type;

		/// <summary>Whether the data is sRGB encoded.</summary>
		public bool Srgb;

		/// <summary>Size of mip 0.</summary>
		public int Width, Height, Layers;

		/// <summary>"rgba8" or "rgba16f".</summary>
		public string Format;

		/// <summary>Mip levels uploaded.</summary>
		public int Mips = 1;

		/// <summary>
		/// The uploaded bytes (all mips) of a 2d rgba8 texture, kept on the CPU for the material conversions that repack
		/// channels (<see cref="MaterialTextures"/>); null once dropped over the budget (<see cref="RetainBudget"/>) or for other kinds.
		/// </summary>
		public byte[] Data;

		/// <summary>
		/// Mean colour of a 2d texture over the sphere of an equirectangular panorama (the flat ambient of a panorama sky): of the
		/// bytes taken as sRGB (decoded to linear first) and as they are. The same for rgba16f.
		/// </summary>
		public System.Numerics.Vector3 AverageDecoded, AverageRaw;

		/// <summary>
		/// A 2:1 texture (an equirectangular panorama) shrunk to at most 256 x 128, RGB as stored (0 to 1 for rgba8, not decoded;
		/// the half floats of rgba16f), for the CPU's sky probe; null for other textures.
		/// </summary>
		public float[] Thumb;

		/// <summary>Size of <see cref="Thumb"/>.</summary>
		public int ThumbWidth, ThumbHeight;

		/// <summary>
		/// <see cref="Thumb"/>, made on first use for 8 bit textures from their retained pixels (so ordinary 2:1 textures do not
		/// keep a thumbnail); false when the texture is no panorama or its pixels were dropped.
		/// </summary>
		public bool EnsureThumb()
		{
			if ( Thumb is null && Data is not null ) (Thumb, ThumbWidth, ThumbHeight) = PanoramaAverage.Thumbnail( Type, Width, Height, Format, Data );
			return Thumb is not null;
		}
	}

	/// <summary>Bytes of texture data kept for repacking; over it the largest sRGB (colour) textures lose theirs first.</summary>
	public long RetainBudget = 512L << 20;
	long retained;

	readonly SceneRenderer owner;
	readonly Dictionary<int, Entry> entries = new();

	public TextureTable( SceneRenderer owner )
	{
		this.owner = owner;
		RetainBudget = owner.Settings.TextureRetainBytes;
	}

	/// <summary>Number of textures held.</summary>
	public int Count => entries.Count;

	/// <summary>The texture of <paramref name="id"/>, or null.</summary>
	public Entry Get( int id ) => entries.TryGetValue( id, out var e ) ? e : null;

	/// <summary>Creates or replaces a texture. The same version again is a no-op.</summary>
	public void Upsert( TextureData t )
	{
		if ( entries.TryGetValue( t.Id, out var existing ) && existing.Version == t.Version && existing.Type == t.Type ) return;

		GpuTexture texture = null;
		try
		{
			texture = Upload( t );
		}
		catch ( Exception e )
		{
			owner.Warn( $"texture-{t.Id}", $"texture {t.Id} ({t.Type} {t.Width}x{t.Height} {t.Format}) was not uploaded: {e.Message}" );
		}

		var entry = existing ?? new Entry { Id = t.Id };
		var old = entry.Texture;
		entry.Version = t.Version;
		entry.Type = t.Type;
		entry.Srgb = t.Srgb;
		entry.Width = t.Width;
		entry.Height = t.Height;
		entry.Layers = t.Layers;
		entry.Format = t.Format;
		entry.Mips = texture is null ? 1 : Math.Max( 1, Math.Min( t.Mipmaps, MipCount( t.Width, t.Height ) ) );
		entry.AverageDecoded = PanoramaAverage.Of( t, true );
		entry.AverageRaw = PanoramaAverage.Of( t, false );
		// Float panoramas keep their thumbnail now (their pixels are not retained); 8 bit ones make it when a sky asks (EnsureThumb).
		(entry.Thumb, entry.ThumbWidth, entry.ThumbHeight) = t.Format == "rgba16f" ? PanoramaAverage.Thumbnail( t ) : (null, 0, 0);
		entry.Texture = texture;
		Retain( entry, t.Type == "2d" && t.Format == "rgba8" && texture is not null ? t.Data : null );
		entries[t.Id] = entry;

		// What names the texture binds the new one before the old one goes.
		owner.Materials.TextureChanged( t.Id );
		old?.Dispose();
	}

	/// <summary>Frees a texture.</summary>
	public void Free( int id )
	{
		if ( !entries.Remove( id, out var entry ) ) return;
		Retain( entry, null );
		owner.Materials.TextureChanged( id );
		entry.Texture?.Dispose();
	}

	/// <summary>Replaces the data kept for an entry and enforces <see cref="RetainBudget"/>.</summary>
	void Retain( Entry entry, byte[] data )
	{
		retained -= entry.Data?.LongLength ?? 0;
		entry.Data = data;
		retained += data?.LongLength ?? 0;
		if ( retained <= RetainBudget ) return;

		// Colour (sRGB) textures are the big ones and the least often repacked: they go first, largest first.
		foreach ( var pass in new[] { true, false } )
		{
			while ( retained > RetainBudget )
			{
				Entry biggest = null;
				foreach ( var e in entries.Values.Append( entry ) )
				{
					if ( e.Data is null || e.Srgb != pass || (biggest is not null && e.Data.Length <= biggest.Data.Length) ) continue;
					biggest = e;
				}

				if ( biggest is null ) break;
				retained -= biggest.Data.LongLength;
				biggest.Data = null;
				owner.Warn( $"retain-{biggest.Id}", $"the pixels of texture {biggest.Id} were dropped over the {RetainBudget >> 20} MB repacking budget; materials that repack it (metallic, roughness, normal scale) use their other inputs only" );
			}
		}
	}

	/// <summary>
	/// A texture from <paramref name="chain"/>: <paramref name="mips"/> levels of RGBA8 (or RGBA16F), mip 0 first, tightly
	/// packed. Made by the material conversions.
	/// </summary>
	public GpuTexture CreateFromChain( string name, int width, int height, int mips, byte[] chain, bool half = false )
	{
		var bytesPerPixel = half ? 8 : 4;
		var format = half ? TextureFormat.RGBA16161616F : TextureFormat.RGBA8888;
		var first = width * height * bytesPerPixel;
		var texture = owner.Device.Backend.CreateTexture( new TextureDesc { Width = width, Height = height, Depth = 1, Format = format, Samples = 1, Mips = mips, Data = chain.AsMemory( 0, first ) }, name );
		var handle = ((BackendTexture)texture).Handle;
		var offset = first;
		for ( int mip = 1; mip < mips; mip++ )
		{
			var size = Math.Max( width >> mip, 1 ) * Math.Max( height >> mip, 1 ) * bytesPerPixel;
			if ( offset + size > chain.Length ) break;
			owner.Device.Gpu.WriteTexture( handle, chain.AsSpan( offset, size ), mip );
			offset += size;
		}

		return texture;
	}

	GpuTexture Upload( TextureData t )
	{
		if ( t.Width <= 0 || t.Height <= 0 ) throw new ArgumentException( "empty texture" );
		var half = t.Format == "rgba16f";
		var bytesPerPixel = half ? 8 : 4;
		var format = half ? TextureFormat.RGBA16161616F : TextureFormat.RGBA8888;
		var backend = owner.Device.Backend;
		var name = $"godot texture {t.Id}";

		switch ( t.Type )
		{
			case "2d":
			{
				var mips = Math.Max( 1, Math.Min( t.Mipmaps, MipCount( t.Width, t.Height ) ) );
				var first = t.Width * t.Height * bytesPerPixel;
				if ( t.Data.Length < first ) throw new ArgumentException( $"{t.Data.Length} bytes of data for {first} needed" );
				var texture = backend.CreateTexture( new TextureDesc { Width = t.Width, Height = t.Height, Depth = 1, Format = format, Samples = 1, Mips = mips, Data = t.Data.AsMemory( 0, first ) }, name );
				if ( mips > 1 )
				{
					var handle = ((BackendTexture)texture).Handle;
					var offset = first;
					for ( int mip = 1; mip < mips; mip++ )
					{
						var size = Math.Max( t.Width >> mip, 1 ) * Math.Max( t.Height >> mip, 1 ) * bytesPerPixel;
						if ( offset + size > t.Data.Length ) break;
						owner.Device.Gpu.WriteTexture( handle, t.Data.AsSpan( offset, size ), mip );
						offset += size;
					}
				}

				return texture;
			}
			case "3d":
			{
				var depth = Math.Max( 1, t.Layers );
				var size = t.Width * t.Height * depth * bytesPerPixel;
				if ( t.Data.Length < size ) throw new ArgumentException( $"{t.Data.Length} bytes of data for {size} needed" );
				return backend.CreateTexture( new TextureDesc { Width = t.Width, Height = t.Height, Depth = depth, Format = format, Samples = 1, Mips = 1, Data = t.Data.AsMemory( 0, size ) }, name );
			}
			default:
				owner.Warn( $"texture-type-{t.Type}", $"{t.Type} textures are not supported yet by the Borealis renderer" );
				return null;
		}
	}

	static int MipCount( int w, int h )
	{
		var n = 1;
		for ( var s = Math.Max( w, h ); s > 1; s >>= 1 ) n++;
		return n;
	}

	public void Dispose()
	{
		foreach ( var e in entries.Values ) e.Texture?.Dispose();
		entries.Clear();
		retained = 0;
	}
}
