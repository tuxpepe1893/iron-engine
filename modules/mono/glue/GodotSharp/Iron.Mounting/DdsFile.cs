// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Game/Mount/TextureLoader.DDS.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: the header reader (DDSReader there) is engine independent and reports a DdsFormat instead of
// an s&box ImageFormat; the creation of the texture is in GodotSharp (MountTextureLoader). Unlike the original, the
// mip levels stay in the DDS order (largest first, which is also Godot's), levels the file is missing are dropped instead
// of failing the file, and the DXGI numbers 34, 41, 49, 54, 61 and the legacy numeric FourCCs are mapped to what they are
// (the original maps 34, 41 and 54 to the formats of the neighbouring DXGI numbers).

using System.Buffers.Binary;

namespace Iron.Mounting;

/// <summary>The pixel formats a DDS file can hold that <see cref="DdsFile"/> understands.</summary>
public enum DdsFormat
{
    /// <summary>BC1 (DXT1): 4x4 blocks of 8 bytes, color with 1 bit of alpha.</summary>
    Bc1,
    /// <summary>BC2 (DXT2, DXT3): 4x4 blocks of 16 bytes, color with explicit 4 bit alpha.</summary>
    Bc2,
    /// <summary>BC3 (DXT4, DXT5): 4x4 blocks of 16 bytes, color with interpolated alpha.</summary>
    Bc3,
    /// <summary>BC4 (ATI1): 4x4 blocks of 8 bytes, one channel.</summary>
    Bc4,
    /// <summary>BC5 (ATI2): 4x4 blocks of 16 bytes, two channels (normal maps).</summary>
    Bc5,
    /// <summary>BC6H: 4x4 blocks of 16 bytes, half float HDR color.</summary>
    Bc6h,
    /// <summary>BC7: 4x4 blocks of 16 bytes, high quality color with alpha.</summary>
    Bc7,
    /// <summary>8 bits per channel, bytes in the order R, G, B, A.</summary>
    Rgba8,
    /// <summary>8 bits per channel, bytes in the order B, G, R, A.</summary>
    Bgra8,
    /// <summary>8 bits per channel, bytes in the order A, B, G, R.</summary>
    Abgr8,
    /// <summary>8 bits per channel, bytes in the order A, R, G, B.</summary>
    Argb8,
    /// <summary>32 bits per pixel, bytes R, G, B and an unused one.</summary>
    Rgbx8,
    /// <summary>32 bits per pixel, bytes B, G, R and an unused one.</summary>
    Bgrx8,
    /// <summary>24 bits per pixel, bytes R, G, B.</summary>
    Rgb8,
    /// <summary>24 bits per pixel, bytes B, G, R.</summary>
    Bgr8,
    /// <summary>16 bits per pixel, 5 red, 6 green, 5 blue.</summary>
    Rgb565,
    /// <summary>One 8 bit alpha channel.</summary>
    A8,
    /// <summary>One 8 bit red channel.</summary>
    R8,
    /// <summary>One 8 bit luminance channel, shown as gray.</summary>
    L8,
    /// <summary>Two 8 bit channels, luminance and alpha.</summary>
    La8,
    /// <summary>Two 8 bit channels, red and green.</summary>
    Rg8,
    /// <summary>One 16 bit unsigned normalized channel.</summary>
    R16,
    /// <summary>One half float channel.</summary>
    R16F,
    /// <summary>Two half float channels.</summary>
    Rg16F,
    /// <summary>Four 16 bit unsigned normalized channels.</summary>
    Rgba16,
    /// <summary>Four half float channels.</summary>
    Rgba16F,
    /// <summary>One float channel.</summary>
    R32F,
    /// <summary>Two float channels.</summary>
    Rg32F,
    /// <summary>Three float channels.</summary>
    Rgb32F,
    /// <summary>Four float channels.</summary>
    Rgba32F,
}

/// <summary>One mip level of a <see cref="DdsFile"/>.</summary>
/// <param name="Level">0 is the full size image.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Offset">Where the level starts, in <see cref="DdsFile.Data"/>.</param>
/// <param name="Length">The size of the level in bytes.</param>
public readonly record struct DdsMip(int Level, int Width, int Height, int Offset, int Length);

/// <summary>
/// The header of a DDS (DirectDraw Surface) file and where its mip levels are. Understands the legacy header (FourCC
/// and bit masks) and the DX10 extension header. Only the first surface is read of a cube map or a texture array.
/// </summary>
public sealed class DdsFile
{
    private const uint Magic = 0x20534444; // "DDS "
    private const uint FlagMipMapCount = 0x20000;
    private const uint FlagDepth = 0x800000;
    private const uint PfAlpha = 0x1, PfAlphaOnly = 0x2, PfFourCC = 0x4, PfRgb = 0x40, PfLuminance = 0x20000;
    private const uint Caps2Cubemap = 0x200;

    /// <summary>Width in pixels.</summary>
    public int Width { get; }

    /// <summary>Height in pixels.</summary>
    public int Height { get; }

    /// <summary>The depth of a volume texture, 1 for an image.</summary>
    public int Depth { get; }

    /// <summary>The mip levels the header declares (1 when it declares none).</summary>
    public int DeclaredMipCount { get; }

    /// <summary>The pixel format.</summary>
    public DdsFormat Format { get; }

    /// <summary>Whether the DX10 header says the data is sRGB encoded.</summary>
    public bool IsSrgb { get; }

    /// <summary>Whether a BC6H file holds signed values (DXGI BC6H_SF16) instead of unsigned ones.</summary>
    public bool IsSignedFloat { get; }

    /// <summary>Whether the file is a cube map (only its first face is read).</summary>
    public bool IsCubemap { get; }

    /// <summary>Whether the format stores 4x4 blocks.</summary>
    public bool IsCompressed => IsBlockCompressed(Format);

    /// <summary>The offset of the pixel data in the file.</summary>
    public int DataOffset { get; }

    /// <summary>The pixel data: the mip levels of the first surface, largest first, and what follows them.</summary>
    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>The mip levels that are completely in the file, largest first. Never empty.</summary>
    public IReadOnlyList<DdsMip> Mips { get; }

    /// <summary>Whether the file has every level down to 1x1, as the mip chain of a texture needs.</summary>
    public bool HasCompleteMipChain => Mips.Count == FullMipCount(Width, Height) && Mips.Count == DeclaredMipCount;

    private DdsFile(int width, int height, int depth, int declaredMips, DdsFormat format, bool srgb, bool signedFloat, bool cubemap, int dataOffset, ReadOnlyMemory<byte> data, DdsMip[] mips)
    {
        Width = width;
        Height = height;
        Depth = depth;
        DeclaredMipCount = declaredMips;
        Format = format;
        IsSrgb = srgb;
        IsSignedFloat = signedFloat;
        IsCubemap = cubemap;
        DataOffset = dataOffset;
        Data = data;
        Mips = mips;
    }

    /// <summary>Whether the bytes start with the DDS magic number.</summary>
    public static bool HasMagic(ReadOnlySpan<byte> bytes) => bytes.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == Magic;

    /// <summary>Whether the format is one of the block compressed ones.</summary>
    public static bool IsBlockCompressed(DdsFormat format) => format <= DdsFormat.Bc7;

    /// <summary>The number of levels from <paramref name="width"/> by <paramref name="height"/> down to 1x1.</summary>
    public static int FullMipCount(int width, int height)
    {
        var count = 1;
        for (var size = Math.Max(width, height); size > 1; size >>= 1)
            count++;
        return count;
    }

    /// <summary>The bytes one pixel takes (uncompressed formats) or one 4x4 block takes (compressed formats).</summary>
    public static int GetUnitSize(DdsFormat format) => format switch
    {
        DdsFormat.Bc1 or DdsFormat.Bc4 => 8,
        DdsFormat.Bc2 or DdsFormat.Bc3 or DdsFormat.Bc5 or DdsFormat.Bc6h or DdsFormat.Bc7 => 16,
        DdsFormat.Rgba8 or DdsFormat.Bgra8 or DdsFormat.Abgr8 or DdsFormat.Argb8 or DdsFormat.Rgbx8 or DdsFormat.Bgrx8 => 4,
        DdsFormat.Rgb8 or DdsFormat.Bgr8 => 3,
        DdsFormat.Rgb565 or DdsFormat.La8 or DdsFormat.Rg8 or DdsFormat.R16 or DdsFormat.R16F => 2,
        DdsFormat.A8 or DdsFormat.R8 or DdsFormat.L8 => 1,
        DdsFormat.Rg16F or DdsFormat.R32F => 4,
        DdsFormat.Rgba16 or DdsFormat.Rgba16F or DdsFormat.Rg32F => 8,
        DdsFormat.Rgb32F => 12,
        DdsFormat.Rgba32F => 16,
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>The size in bytes of one mip level.</summary>
    public static long GetMipSize(DdsFormat format, int width, int height)
    {
        if (IsBlockCompressed(format))
            return (long)Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * GetUnitSize(format);
        return (long)width * height * GetUnitSize(format);
    }

    /// <summary>Read a DDS file. Throws <see cref="InvalidDataException"/> for a file that is not one, <see cref="NotSupportedException"/> for a format that is not understood.</summary>
    public static DdsFile Parse(ReadOnlyMemory<byte> bytes)
    {
        var span = bytes.Span;
        if (span.Length < 128)
            throw new InvalidDataException("File too small for a DDS header.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(span) != Magic)
            throw new InvalidDataException("Not a valid DDS file.");
        if (U32(span, 4) != 124)
            throw new InvalidDataException("Invalid DDS header size.");

        var flags = U32(span, 8);
        var height = U32(span, 12);
        var width = U32(span, 16);
        var depth = (flags & FlagDepth) != 0 ? U32(span, 24) : 1u;
        var mipCount = (flags & FlagMipMapCount) != 0 ? U32(span, 28) : 1u;
        if (width == 0 || height == 0 || width > 1 << 16 || height > 1 << 16)
            throw new InvalidDataException($"Invalid DDS size {width}x{height}.");
        if (U32(span, 76) != 32)
            throw new InvalidDataException("Invalid DDS pixel format size.");

        var pfFlags = U32(span, 80);
        var fourCC = U32(span, 84);
        var bitCount = U32(span, 88);
        uint rMask = U32(span, 92), gMask = U32(span, 96), bMask = U32(span, 100), aMask = U32(span, 104);
        var caps2 = U32(span, 112);

        var dataOffset = 128;
        var srgb = false;
        var signedFloat = false;
        DdsFormat format;
        if ((pfFlags & PfFourCC) != 0 && fourCC == 0x30315844) // "DX10"
        {
            if (span.Length < 148)
                throw new InvalidDataException("File too small for the DX10 header.");
            var dxgi = U32(span, 128);
            var arraySize = U32(span, 140);
            dataOffset = 148;
            format = FromDxgi(dxgi, out srgb);
            signedFloat = dxgi == 96;
            _ = arraySize; // only the first element is read
        }
        else if ((pfFlags & PfFourCC) != 0)
        {
            format = FromFourCC(fourCC);
        }
        else
        {
            format = FromMasks(pfFlags, bitCount, rMask, gMask, bMask, aMask);
        }

        if (depth > 1)
            throw new NotSupportedException("Volume DDS textures are not supported.");
        if (span.Length <= dataOffset)
            throw new InvalidDataException("No data in the DDS file.");

        var data = bytes[dataOffset..];
        var levels = new List<DdsMip>();
        int w = (int)width, h = (int)height, offset = 0;
        var declared = (int)Math.Max(1u, Math.Min(mipCount, 32u));
        for (var level = 0; level < declared; level++)
        {
            var size = GetMipSize(format, w, h);
            if (offset + size > data.Length)
                break;
            levels.Add(new DdsMip(level, w, h, offset, (int)size));
            offset += (int)size;
            if (w == 1 && h == 1)
                break;
            w = Math.Max(1, w >> 1);
            h = Math.Max(1, h >> 1);
        }
        if (levels.Count == 0)
            throw new InvalidDataException($"Truncated DDS: the first level needs {GetMipSize(format, (int)width, (int)height)} bytes, the file has {data.Length}.");

        return new DdsFile((int)width, (int)height, (int)depth, declared, format, srgb, signedFloat, (caps2 & Caps2Cubemap) != 0, dataOffset, data, levels.ToArray());
    }

    private static uint U32(ReadOnlySpan<byte> span, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(span[offset..]);

    private static DdsFormat FromDxgi(uint dxgi, out bool srgb)
    {
        srgb = dxgi is 72 or 75 or 78 or 91 or 29 or 99;
        return dxgi switch
        {
            70 or 71 or 72 => DdsFormat.Bc1,
            73 or 74 or 75 => DdsFormat.Bc2,
            76 or 77 or 78 => DdsFormat.Bc3,
            79 or 80 or 81 => DdsFormat.Bc4,
            82 or 83 or 84 => DdsFormat.Bc5,
            94 or 95 or 96 => DdsFormat.Bc6h,
            97 or 98 or 99 => DdsFormat.Bc7,
            2 => DdsFormat.Rgba32F,
            6 => DdsFormat.Rgb32F,
            10 => DdsFormat.Rgba16F,
            11 => DdsFormat.Rgba16,
            16 => DdsFormat.Rg32F,
            34 => DdsFormat.Rg16F,
            41 => DdsFormat.R32F,
            54 => DdsFormat.R16F,
            56 => DdsFormat.R16,
            28 or 29 => DdsFormat.Rgba8,
            87 or 91 => DdsFormat.Bgra8,
            88 => DdsFormat.Bgrx8,
            49 => DdsFormat.Rg8,
            61 => DdsFormat.R8,
            65 => DdsFormat.A8,
            _ => throw new NotSupportedException($"Unsupported DXGI format: {dxgi}"),
        };
    }

    private static DdsFormat FromFourCC(uint fourCC)
    {
        switch (fourCC)
        {
            case 36: return DdsFormat.Rgba16;
            case 111: return DdsFormat.R16F;
            case 112: return DdsFormat.Rg16F;
            case 113: return DdsFormat.Rgba16F;
            case 114: return DdsFormat.R32F;
            case 115: return DdsFormat.Rg32F;
            case 116: return DdsFormat.Rgba32F;
        }

        var text = new string([(char)(fourCC & 0xFF), (char)((fourCC >> 8) & 0xFF), (char)((fourCC >> 16) & 0xFF), (char)((fourCC >> 24) & 0xFF)]);
        return text switch
        {
            "DXT1" => DdsFormat.Bc1,
            "DXT2" or "DXT3" => DdsFormat.Bc2,
            "DXT4" or "DXT5" => DdsFormat.Bc3,
            "ATI1" or "BC4U" or "BC4S" => DdsFormat.Bc4,
            "ATI2" or "BC5U" or "BC5S" => DdsFormat.Bc5,
            _ => throw new NotSupportedException($"Unsupported FourCC: {text}"),
        };
    }

    private static DdsFormat FromMasks(uint flags, uint bits, uint r, uint g, uint b, uint a)
    {
        if ((flags & PfRgb) != 0)
        {
            var hasAlpha = (flags & PfAlpha) != 0;
            if (bits == 32)
            {
                if (hasAlpha)
                {
                    if (r == 0x00ff0000u && g == 0x0000ff00u && b == 0x000000ffu && a == 0xff000000u) return DdsFormat.Bgra8;
                    if (r == 0xff000000u && g == 0x00ff0000u && b == 0x0000ff00u && a == 0x000000ffu) return DdsFormat.Abgr8;
                    if (r == 0x000000ffu && g == 0x0000ff00u && b == 0x00ff0000u && a == 0xff000000u) return DdsFormat.Rgba8;
                    if (r == 0x0000ff00u && g == 0x00ff0000u && b == 0xff000000u && a == 0x000000ffu) return DdsFormat.Argb8;
                    throw new NotSupportedException("Unsupported 32-bit RGBA mask configuration.");
                }
                if (r == 0x00ff0000u && g == 0x0000ff00u && b == 0x000000ffu) return DdsFormat.Bgrx8;
                if (r == 0x000000ffu && g == 0x0000ff00u && b == 0x00ff0000u) return DdsFormat.Rgbx8;
                throw new NotSupportedException("Unsupported 32-bit RGB mask configuration.");
            }

            if (!hasAlpha && bits == 24)
            {
                if (r == 0x00ff0000u && g == 0x0000ff00u && b == 0x000000ffu) return DdsFormat.Bgr8;
                if (r == 0x000000ffu && g == 0x0000ff00u && b == 0x00ff0000u) return DdsFormat.Rgb8;
                throw new NotSupportedException("Unsupported 24-bit RGB mask configuration.");
            }

            if (bits == 16 && r == 0xf800u && g == 0x07e0u && b == 0x001fu)
                return DdsFormat.Rgb565;
        }

        if ((flags & PfAlphaOnly) != 0 && bits == 8)
            return DdsFormat.A8;

        if ((flags & PfLuminance) != 0)
        {
            var hasAlpha = (flags & PfAlpha) != 0;
            if (hasAlpha && bits == 16) return DdsFormat.La8;
            if (!hasAlpha && bits == 8) return DdsFormat.L8;
            if (!hasAlpha && bits == 16) return DdsFormat.R16;
        }

        throw new NotSupportedException("Unsupported pixel format.");
    }
}
