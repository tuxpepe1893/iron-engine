using System.IO;
using System.IO.Compression;

namespace Borealis.Source2.Compression;

/// <summary>
/// Zstandard decompression, through .NET's <see cref="ZstandardDecoder"/>. Compiled shaders
/// (<c>VFX_COMPRESSION_ZSTD_DICT</c>), KV3 blocks, texture mips and map visibility are compressed with it.
/// </summary>
public static class Zstd
{
	/// <summary>
	/// Decompress every frame in <paramref name="source"/> into <paramref name="destination"/>, which must be large
	/// enough. Returns the bytes written. The data is untrusted (a package's): a corrupt or truncated frame, or one that
	/// doesn't fit, throws <see cref="InvalidDataException"/>.
	/// </summary>
	public static int Decompress( ReadOnlySpan<byte> source, Span<byte> destination, ZstandardDictionary dictionary = null )
	{
		if ( source.IsEmpty ) return 0;

		var decoded = dictionary is null
			? ZstandardDecoder.TryDecompress( source, destination, out var written )
			: ZstandardDecoder.TryDecompress( source, destination, out written, dictionary );

		if ( !decoded ) throw new InvalidDataException( $"Zstandard data of {source.Length} bytes is corrupt, truncated or more than {destination.Length} bytes" );
		return written;
	}

	/// <summary>
	/// Decompress to a new array of <paramref name="size"/> bytes, which must be exactly what the frames hold.
	/// </summary>
	public static byte[] Decompress( ReadOnlySpan<byte> source, int size, ZstandardDictionary dictionary = null )
	{
		if ( size < 0 ) throw new InvalidDataException( $"Zstandard data of {size} bytes" );
		var output = new byte[size];
		var written = Decompress( source, output, dictionary );
		if ( written != size ) throw new InvalidDataException( $"Zstandard data held {written} bytes, expected {size}" );
		return output;
	}

	/// <summary>
	/// The dictionary vfx compresses compiled shaders with (<c>g_VfxZStdDictionary</c>). Iron Engine doesn't vendor it (it is
	/// Valve's data), so a compiled <c>.shader_c</c> that needs it can't be read: this throws <see cref="InvalidDataException"/>,
	/// which the shader library handles as an unreadable file. Slang and <c>.shader</c> sources are unaffected.
	/// </summary>
	public static ZstandardDictionary VfxDictionary => throw new InvalidDataException( "Compiled shaders (.shader_c) aren't supported: the vfx Zstandard dictionary isn't included in this build" );
}
