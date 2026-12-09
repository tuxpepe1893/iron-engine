using System;
using System.Threading.Tasks;

namespace Iron.Borealis;

/// <summary>
/// A 2D RGBA8 texture on the CPU (mip 0 of <see cref="TextureTable.Entry.Data"/>): the input of the repacking that maps
/// Godot's separate material textures onto the channel layout of Borealis' standard surface.
/// </summary>
internal sealed class Image
{
	public readonly int Width, Height, Mips;
	public readonly byte[] Data;
	public readonly bool Srgb;

	public Image( int width, int height, int mips, byte[] data, bool srgb )
	{
		Width = width;
		Height = height;
		Mips = mips;
		Data = data;
		Srgb = srgb;
	}

	/// <summary>
	/// The image of a texture table entry; null when it has no kept pixels. <paramref name="uniformSrgb"/> is what the material's
	/// uniform says (<c>source_color</c>, <see cref="MaterialData.TextureIsSrgb"/>): the data is sRGB if either it or the texture says so.
	/// </summary>
	public static Image Of( TextureTable.Entry e, bool uniformSrgb = false )
		=> e is { Data: { } data, Width: > 0, Height: > 0 } && data.Length >= e.Width * e.Height * 4 ? new Image( e.Width, e.Height, e.Mips, data, e.Srgb || uniformSrgb ) : null;

	/// <summary>Bilinear, repeating sample at (u, v) in 0..1: four channels in 0..1 (not linearised).</summary>
	public void Sample( float u, float v, Span<float> rgba )
	{
		var x = u * Width - 0.5f;
		var y = v * Height - 0.5f;
		var x0 = (int)MathF.Floor( x );
		var y0 = (int)MathF.Floor( y );
		var fx = x - x0;
		var fy = y - y0;
		var xa = Wrap( x0, Width );
		var xb = Wrap( x0 + 1, Width );
		var ya = Wrap( y0, Height );
		var yb = Wrap( y0 + 1, Height );
		for ( int c = 0; c < 4; c++ )
		{
			var top = Data[(ya * Width + xa) * 4 + c] * (1 - fx) + Data[(ya * Width + xb) * 4 + c] * fx;
			var bottom = Data[(yb * Width + xa) * 4 + c] * (1 - fx) + Data[(yb * Width + xb) * 4 + c] * fx;
			rgba[c] = (top * (1 - fy) + bottom * fy) * (1f / 255f);
		}
	}

	static int Wrap( int i, int size ) => ((i % size) + size) % size;
}

/// <summary>How a mip level is made from the one above it.</summary>
internal enum MipKind
{
	/// <summary>Channels averaged as stored.</summary>
	Linear,

	/// <summary>RGB averaged in linear light, alpha as stored.</summary>
	Srgb,

	/// <summary>Hemi-octahedral normal in rg (averaged as vectors and normalised), roughness in b.</summary>
	NormalRoughness,
}

/// <summary>
/// The repacking of Godot's material textures into the layouts of Borealis' standard surface (complex packing):
/// the normal map and roughness into one texture (hemi-octahedral normal in rg, roughness in b), the metalness into the
/// alpha of the colour texture (or the green of its own), the occlusion into red, the emission added to its colour.
/// All of it on the CPU, once per texture and parameter change (see <see cref="MaterialTable"/>).
/// </summary>
internal static class MaterialTextures
{
	/// <summary>
	/// Whether the green of a normal map is flipped before encoding. Godot's maps are OpenGL style (green up, towards the top
	/// of the image); Borealis' complex surfaces read them the other way round, as measured by the harness ("normal map" in
	/// MaterialSuite: with a mesh tangent of Godot's convention, green high must light like a light from the top).
	/// </summary>
	public const bool FlipGreen = true;

	static readonly float[] SrgbToLinear = BuildSrgbToLinear();
	static readonly byte[] LinearToSrgb = BuildLinearToSrgb();

	static float[] BuildSrgbToLinear()
	{
		var table = new float[256];
		for ( int i = 0; i < 256; i++ ) table[i] = Space.SrgbToLinear( i / 255f );
		return table;
	}

	static byte[] BuildLinearToSrgb()
	{
		var table = new byte[4096];
		for ( int i = 0; i < table.Length; i++ ) table[i] = (byte)MathF.Round( Space.LinearToSrgb( i / 4095f ) * 255f );
		return table;
	}

	static byte EncodeSrgb( float linear ) => LinearToSrgb[(int)MathF.Round( Math.Clamp( linear, 0, 1 ) * 4095f )];

	static byte Byte( float v ) => (byte)MathF.Round( Math.Clamp( v, 0, 1 ) * 255f );

	/// <summary>Number of levels of a full chain down to 1x1.</summary>
	public static int FullMips( int w, int h )
	{
		var n = 1;
		for ( var s = Math.Max( w, h ); s > 1; s >>= 1 ) n++;
		return n;
	}

	/// <summary>The size of the output of repacking <paramref name="inputs"/>: the largest of them.</summary>
	public static (int Width, int Height, int Mips) SizeOf( params Image[] inputs )
	{
		int w = 1, h = 1, mips = 1;
		foreach ( var i in inputs )
		{
			if ( i is null ) continue;
			w = Math.Max( w, i.Width );
			h = Math.Max( h, i.Height );
			mips = Math.Max( mips, i.Mips );
		}

		return (w, h, Math.Min( mips, FullMips( w, h ) ));
	}

	/// <summary>
	/// Runs <paramref name="pixel"/> over every pixel of a <paramref name="width"/> x <paramref name="height"/> image and
	/// returns it with <paramref name="mips"/> levels made with <paramref name="kind"/>. The callback gets (u, v) of the pixel
	/// centre and the four output bytes to fill.
	/// </summary>
	public static byte[] Build( int width, int height, int mips, MipKind kind, PixelFunction pixel )
	{
		var total = 0;
		for ( int m = 0; m < mips; m++ ) total += Math.Max( width >> m, 1 ) * Math.Max( height >> m, 1 ) * 4;
		var chain = new byte[total];
		Parallel.For( 0, height, y =>
		{
			var texel = new byte[4];
			for ( int x = 0; x < width; x++ )
			{
				pixel( (x + 0.5f) / width, (y + 0.5f) / height, texel );
				Buffer.BlockCopy( texel, 0, chain, (y * width + x) * 4, 4 );
			}
		} );

		var offset = 0;
		int sw = width, sh = height;
		for ( int m = 1; m < mips; m++ )
		{
			var dw = Math.Max( sw >> 1, 1 );
			var dh = Math.Max( sh >> 1, 1 );
			var next = offset + sw * sh * 4;
			Downsample( chain, offset, sw, sh, next, dw, dh, kind );
			offset = next;
			sw = dw;
			sh = dh;
		}

		return chain;
	}

	/// <summary>Fills one pixel (four bytes) from its centre (u, v).</summary>
	public delegate void PixelFunction( float u, float v, byte[] rgba );

	static void Downsample( byte[] data, int from, int sw, int sh, int to, int dw, int dh, MipKind kind )
	{
		Parallel.For( 0, dh, y =>
		{
			Span<float> acc = stackalloc float[4];
			for ( int x = 0; x < dw; x++ )
			{
				acc.Clear();
				float nx = 0, ny = 0, nz = 0, rough = 0;
				for ( int j = 0; j < 2; j++ )
				{
					for ( int i = 0; i < 2; i++ )
					{
						var px = Math.Min( x * 2 + i, sw - 1 );
						var py = Math.Min( y * 2 + j, sh - 1 );
						var at = from + (py * sw + px) * 4;
						switch ( kind )
						{
							case MipKind.Srgb:
								acc[0] += SrgbToLinear[data[at]];
								acc[1] += SrgbToLinear[data[at + 1]];
								acc[2] += SrgbToLinear[data[at + 2]];
								acc[3] += data[at + 3];
								break;
							case MipKind.NormalRoughness:
								DecodeNormal( data[at], data[at + 1], out var dx, out var dy, out var dz );
								nx += dx;
								ny += dy;
								nz += dz;
								rough += data[at + 2];
								break;
							default:
								for ( int c = 0; c < 4; c++ ) acc[c] += data[at + c];
								break;
						}
					}
				}

				var o = to + (y * dw + x) * 4;
				switch ( kind )
				{
					case MipKind.Srgb:
						data[o] = EncodeSrgb( acc[0] * 0.25f );
						data[o + 1] = EncodeSrgb( acc[1] * 0.25f );
						data[o + 2] = EncodeSrgb( acc[2] * 0.25f );
						data[o + 3] = (byte)MathF.Round( acc[3] * 0.25f );
						break;
					case MipKind.NormalRoughness:
					{
						var l = MathF.Sqrt( nx * nx + ny * ny + nz * nz );
						if ( l < 1e-6f ) { nx = 0; ny = 0; nz = 1; l = 1; }
						EncodeNormal( nx / l, ny / l, nz / l, out data[o], out data[o + 1] );
						data[o + 2] = (byte)MathF.Round( rough * 0.25f );
						data[o + 3] = 255;
						break;
					}
					default:
						for ( int c = 0; c < 4; c++ ) data[o + c] = (byte)MathF.Round( acc[c] * 0.25f );
						break;
				}
			}
		} );
	}

	/// <summary>The unit normal of a hemi-octahedral texel (Borealis' complex normal maps, standard.shader's HemiOctahedron).</summary>
	public static void DecodeNormal( byte r, byte g, out float x, out float y, out float z )
	{
		float u = r / 255f, v = g / 255f;
		float dx = u + v - 1.00392163f;
		float dy = u - v;
		var dz = 1 - MathF.Abs( dx ) - MathF.Abs( dy );
		var l = MathF.Sqrt( dx * dx + dy * dy + dz * dz );
		x = dx / l;
		y = dy / l;
		z = dz / l;
	}

	/// <summary>Encodes a unit normal with z >= 0 into the rg bytes of a hemi-octahedral texel.</summary>
	public static void EncodeNormal( float x, float y, float z, out byte r, out byte g )
	{
		if ( z < 0 ) z = 0;
		var l1 = MathF.Abs( x ) + MathF.Abs( y ) + z;
		if ( l1 < 1e-8f ) { x = 0; y = 0; l1 = 1; }
		var dx = x / l1;
		var dy = y / l1;
		r = Byte( (dx + dy + 1.00392163f) * 0.5f );
		g = Byte( (dx - dy + 1.00392163f) * 0.5f );
	}

	/// <summary>
	/// Godot's normal map texel (rgb, 0..1) with its depth: the tangent space normal Godot lights with,
	/// <c>normalize( mix( (0, 0, 1), (xy, sqrt( 1 - |xy|^2 )), depth ) )</c>.
	/// </summary>
	public static void GodotNormal( float r, float g, float depth, out float x, out float y, out float z )
	{
		var nx = r * 2 - 1;
		var ny = (FlipGreen ? 1 - g : g) * 2 - 1;
		var nz = MathF.Sqrt( MathF.Max( 0, 1 - nx * nx - ny * ny ) );
		x = nx * depth;
		y = ny * depth;
		z = 1 + (nz - 1) * depth;
		var l = MathF.Sqrt( x * x + y * y + z * z );
		if ( l < 1e-6f ) { x = 0; y = 0; z = 1; return; }
		x /= l;
		y /= l;
		z /= l;
	}

	static float Dot( ReadOnlySpan<float> px, ReadOnlySpan<float> mask ) => px[0] * mask[0] + px[1] * mask[1] + px[2] * mask[2] + px[3] * mask[3];

	/// <summary>
	/// The normal and roughness texture of the complex surface: hemi-octahedral normal in rg, roughness in b.
	/// Roughness is <c>dot( roughnessTexture, roughnessMask ) * roughness</c>, or the green of <paramref name="orm"/>
	/// (which has no scale), or just <paramref name="roughness"/>. Any input may be null.
	/// </summary>
	public static (int Width, int Height, int Mips, byte[] Chain) NormalRoughness( Image normal, float normalDepth, Image rough, float[] roughMask, float roughness, Image orm )
	{
		var (w, h, mips) = SizeOf( normal, rough, orm );
		var mask = roughMask ?? new float[] { 0, 1, 0, 0 };
		var chain = Build( w, h, mips, MipKind.NormalRoughness, ( u, v, o ) =>
		{
			Span<float> px = stackalloc float[4];
			float nx = 0, ny = 0, nz = 1;
			if ( normal is not null )
			{
				normal.Sample( u, v, px );
				GodotNormal( px[0], px[1], normalDepth, out nx, out ny, out nz );
			}

			var r = roughness;
			if ( orm is not null )
			{
				orm.Sample( u, v, px );
				r = px[1];
			}
			else if ( rough is not null )
			{
				rough.Sample( u, v, px );
				r = Dot( px, mask ) * roughness;
			}

			EncodeNormal( nx, ny, nz, out o[0], out o[1] );
			o[2] = Byte( r );
			o[3] = 255;
		} );
		return (w, h, mips, chain);
	}

	/// <summary>One value: <c>dot( source, mask ) * scale</c> in every colour channel (the occlusion's red, the metalness's green).</summary>
	public static (int Width, int Height, int Mips, byte[] Chain) Channel( Image source, float[] mask, float scale, int target )
	{
		var (w, h, mips) = SizeOf( source );
		var chain = Build( w, h, mips, MipKind.Linear, ( u, v, o ) =>
		{
			Span<float> px = stackalloc float[4];
			source.Sample( u, v, px );
			var value = Byte( Dot( px, mask ) * scale );
			o[0] = target == 0 ? value : (byte)255;
			o[1] = target == 1 ? value : (byte)255;
			o[2] = 255;
			o[3] = 255;
		} );
		return (w, h, mips, chain);
	}

	/// <summary>
	/// The colour texture with the metalness in its alpha (the complex surface reads opaque materials' metalness there):
	/// <paramref name="albedo"/> (white where null) and <c>dot( metal, mask ) * scale</c>.
	/// </summary>
	public static (int Width, int Height, int Mips, byte[] Chain) AlbedoWithMetalness( Image albedo, Image metal, float[] mask, float scale, bool ormBlue )
	{
		var (w, h, mips) = SizeOf( albedo, metal );
		var chain = Build( w, h, mips, MipKind.Srgb, ( u, v, o ) =>
		{
			Span<float> px = stackalloc float[4];
			if ( albedo is not null )
			{
				albedo.Sample( u, v, px );
				o[0] = Byte( px[0] );
				o[1] = Byte( px[1] );
				o[2] = Byte( px[2] );
			}
			else
			{
				o[0] = o[1] = o[2] = 255;
			}

			metal.Sample( u, v, px );
			o[3] = Byte( ormBlue ? px[2] : Dot( px, mask ) * scale );
		} );
		return (w, h, mips, chain);
	}

	/// <summary>
	/// The emission texture plus the emission colour (Godot's default add operator, <c>emission + texture</c>), summed in linear
	/// light and written as sRGB (clipped at 1; the energy is applied by the surface).
	/// </summary>
	public static (int Width, int Height, int Mips, byte[] Chain) EmissionAdd( Image texture, float[] colorSrgb )
	{
		var (w, h, mips) = SizeOf( texture );
		float cr = Space.SrgbToLinear( colorSrgb[0] ), cg = Space.SrgbToLinear( colorSrgb[1] ), cb = Space.SrgbToLinear( colorSrgb[2] );
		var chain = Build( w, h, mips, MipKind.Srgb, ( u, v, o ) =>
		{
			Span<float> px = stackalloc float[4];
			texture.Sample( u, v, px );
			o[0] = EncodeSrgb( Space.SrgbToLinear( px[0] ) + cr );
			o[1] = EncodeSrgb( Space.SrgbToLinear( px[1] ) + cg );
			o[2] = EncodeSrgb( Space.SrgbToLinear( px[2] ) + cb );
			o[3] = 255;
		} );
		return (w, h, mips, chain);
	}
}
