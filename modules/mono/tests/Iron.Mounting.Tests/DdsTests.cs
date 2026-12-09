using System.Buffers.Binary;
using Iron.Mounting;

namespace Iron.Mounting.Tests;

internal static class DdsTests
{
    private const uint FlagsBase = 0x1 | 0x2 | 0x4 | 0x1000; // caps, height, width, pixelformat
    private const uint FlagMips = 0x20000;

    /// <summary>A DDS file: the legacy header (FourCC or masks), or the DX10 one when <paramref name="dxgi"/> is set.</summary>
    private static byte[] Build(int width, int height, int mips, byte[] data, string? fourCC = null, uint dxgi = 0,
        uint pfFlags = 0, uint bits = 0, uint r = 0, uint g = 0, uint b = 0, uint a = 0, uint caps2 = 0)
    {
        var header = new byte[128 + (dxgi != 0 ? 20 : 0)];
        void U32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(offset), value);
        U32(0, 0x20534444);
        U32(4, 124);
        U32(8, FlagsBase | (mips > 1 ? FlagMips : 0));
        U32(12, (uint)height);
        U32(16, (uint)width);
        U32(28, (uint)mips);
        U32(76, 32);
        if (dxgi != 0)
        {
            U32(80, 0x4);
            U32(84, 0x30315844);
            U32(128, dxgi);
            U32(132, 3); // 2D
            U32(140, 1);
        }
        else if (fourCC is not null)
        {
            U32(80, 0x4);
            for (var i = 0; i < 4; i++)
                header[84 + i] = (byte)fourCC[i];
        }
        else
        {
            U32(80, pfFlags);
            U32(88, bits);
            U32(92, r);
            U32(96, g);
            U32(100, b);
            U32(104, a);
        }
        U32(112, caps2);
        return [.. header, .. data];
    }

    [MountTest]
    public static void BlockFormatsMapAndSizeTheirLevels()
    {
        // 8x8 with 4 levels: 4 + 1 + 1 + 1 blocks (a level is at least one block).
        var dxt1 = DdsFile.Parse(Build(8, 8, 4, new byte[(4 + 1 + 1 + 1) * 8], fourCC: "DXT1"));
        T.Eq(DdsFormat.Bc1, dxt1.Format, "DXT1");
        T.Check(dxt1.IsCompressed, "compressed");
        T.Eq(4, dxt1.Mips.Count, "four levels");
        T.Check(dxt1.HasCompleteMipChain, "the whole chain");
        T.SequenceEq([0, 32, 40, 48], dxt1.Mips.Select(m => m.Offset), "level offsets, largest first");
        T.SequenceEq([32, 8, 8, 8], dxt1.Mips.Select(m => m.Length), "level sizes");
        T.SequenceEq([8, 4, 2, 1], dxt1.Mips.Select(m => m.Width), "level widths");

        T.Eq(DdsFormat.Bc3, DdsFile.Parse(Build(4, 4, 1, new byte[16], fourCC: "DXT5")).Format, "DXT5");
        T.Eq(DdsFormat.Bc2, DdsFile.Parse(Build(4, 4, 1, new byte[16], fourCC: "DXT3")).Format, "DXT3");
        T.Eq(DdsFormat.Bc4, DdsFile.Parse(Build(4, 4, 1, new byte[8], fourCC: "ATI1")).Format, "ATI1");
        T.Eq(DdsFormat.Bc5, DdsFile.Parse(Build(4, 4, 1, new byte[16], fourCC: "ATI2")).Format, "ATI2");
    }

    [MountTest]
    public static void Dx10HeaderFormatsMap()
    {
        foreach (var (dxgi, format, size, srgb) in new (uint, DdsFormat, int, bool)[]
        {
            (71, DdsFormat.Bc1, 8, false), (72, DdsFormat.Bc1, 8, true), (77, DdsFormat.Bc3, 16, false), (80, DdsFormat.Bc4, 8, false),
            (83, DdsFormat.Bc5, 16, false), (95, DdsFormat.Bc6h, 16, false), (98, DdsFormat.Bc7, 16, false), (99, DdsFormat.Bc7, 16, true),
        })
        {
            var dds = DdsFile.Parse(Build(4, 4, 1, new byte[size], dxgi: dxgi));
            T.Eq(format, dds.Format, $"DXGI {dxgi}");
            T.Eq(srgb, dds.IsSrgb, $"DXGI {dxgi} sRGB");
            T.Eq(148, dds.DataOffset, "data after the DX10 header");
        }
        T.Check(DdsFile.Parse(Build(4, 4, 1, new byte[16], dxgi: 96)).IsSignedFloat, "BC6H signed");
        T.Check(!DdsFile.Parse(Build(4, 4, 1, new byte[16], dxgi: 95)).IsSignedFloat, "BC6H unsigned");

        // The numbers the original port gets wrong: 34 is R16G16_FLOAT, 41 is R32_FLOAT, 54 is R16_FLOAT.
        T.Eq(DdsFormat.Rg16F, DdsFile.Parse(Build(1, 1, 1, new byte[4], dxgi: 34)).Format, "DXGI 34");
        T.Eq(DdsFormat.R32F, DdsFile.Parse(Build(1, 1, 1, new byte[4], dxgi: 41)).Format, "DXGI 41");
        T.Eq(DdsFormat.R16F, DdsFile.Parse(Build(1, 1, 1, new byte[2], dxgi: 54)).Format, "DXGI 54");
        T.Eq(DdsFormat.Rgba8, DdsFile.Parse(Build(1, 1, 1, new byte[4], dxgi: 28)).Format, "DXGI 28");
        T.Eq(DdsFormat.Bgra8, DdsFile.Parse(Build(1, 1, 1, new byte[4], dxgi: 87)).Format, "DXGI 87");
    }

    [MountTest]
    public static void BitMaskFormatsMap()
    {
        const uint Rgb = 0x40, RgbA = 0x41;
        T.Eq(DdsFormat.Bgra8, DdsFile.Parse(Build(1, 1, 1, new byte[4], pfFlags: RgbA, bits: 32, r: 0x00ff0000, g: 0x0000ff00, b: 0xff, a: 0xff000000)).Format, "BGRA");
        T.Eq(DdsFormat.Rgba8, DdsFile.Parse(Build(1, 1, 1, new byte[4], pfFlags: RgbA, bits: 32, r: 0xff, g: 0xff00, b: 0xff0000, a: 0xff000000)).Format, "RGBA");
        T.Eq(DdsFormat.Bgrx8, DdsFile.Parse(Build(1, 1, 1, new byte[4], pfFlags: Rgb, bits: 32, r: 0x00ff0000, g: 0x0000ff00, b: 0xff)).Format, "BGRX");
        T.Eq(DdsFormat.Bgr8, DdsFile.Parse(Build(1, 1, 1, new byte[3], pfFlags: Rgb, bits: 24, r: 0x00ff0000, g: 0x0000ff00, b: 0xff)).Format, "BGR");
        T.Eq(DdsFormat.Rgb565, DdsFile.Parse(Build(1, 1, 1, new byte[2], pfFlags: Rgb, bits: 16, r: 0xf800, g: 0x07e0, b: 0x1f)).Format, "RGB565");
        T.Eq(DdsFormat.A8, DdsFile.Parse(Build(1, 1, 1, new byte[1], pfFlags: 0x2, bits: 8)).Format, "alpha");
        T.Eq(DdsFormat.L8, DdsFile.Parse(Build(1, 1, 1, new byte[1], pfFlags: 0x20000, bits: 8)).Format, "luminance");
        T.Eq(DdsFormat.La8, DdsFile.Parse(Build(1, 1, 1, new byte[2], pfFlags: 0x20001, bits: 16)).Format, "luminance alpha");
        T.Throws<NotSupportedException>(() => DdsFile.Parse(Build(1, 1, 1, new byte[4], pfFlags: RgbA, bits: 32, r: 1, g: 2, b: 4, a: 8)), "odd masks");
    }

    [MountTest]
    public static void IncompleteFilesAndBadHeadersAreHandled()
    {
        // Declares 4 levels but holds the first two: the file is usable, without a complete chain.
        var partial = DdsFile.Parse(Build(8, 8, 4, new byte[(4 + 1) * 8], fourCC: "DXT1"));
        T.Eq(2, partial.Mips.Count, "the levels that are there");
        T.Check(!partial.HasCompleteMipChain, "not complete");

        // Fewer levels than the chain needs, all present: not a complete chain either.
        T.Check(!DdsFile.Parse(Build(8, 8, 1, new byte[32], fourCC: "DXT1")).HasCompleteMipChain, "a single level of an 8x8");
        T.Check(DdsFile.Parse(Build(1, 1, 1, new byte[8], fourCC: "DXT1")).HasCompleteMipChain, "1x1 is its own chain");

        T.Throws<InvalidDataException>(() => DdsFile.Parse(Build(8, 8, 1, new byte[8], fourCC: "DXT1")), "not even the first level");
        T.Throws<InvalidDataException>(() => DdsFile.Parse(new byte[200]), "no magic");
        T.Throws<InvalidDataException>(() => DdsFile.Parse(new byte[20]), "too small");
        T.Throws<NotSupportedException>(() => DdsFile.Parse(Build(4, 4, 1, new byte[16], fourCC: "XXXX")), "unknown FourCC");
        T.Throws<NotSupportedException>(() => DdsFile.Parse(Build(4, 4, 1, new byte[16], dxgi: 1)), "unknown DXGI format");
        T.Check(DdsFile.Parse(Build(4, 4, 1, new byte[16], fourCC: "DXT5", caps2: 0x200)).IsCubemap, "cube map flag");
        T.Check(DdsFile.HasMagic(Build(4, 4, 1, new byte[16], fourCC: "DXT5")), "magic");
        T.Check(!DdsFile.HasMagic("PNG"u8), "no magic in a PNG");
    }

    [MountTest]
    public static void MipSizesFollowTheFormat()
    {
        T.Eq(8L, DdsFile.GetMipSize(DdsFormat.Bc1, 1, 1), "BC1 1x1 is one block");
        T.Eq(32L, DdsFile.GetMipSize(DdsFormat.Bc7, 8, 4), "BC7 8x4 is two blocks");
        T.Eq(48L, DdsFile.GetMipSize(DdsFormat.Bc3, 9, 4), "BC3 9x4 is three blocks");
        T.Eq(16L, DdsFile.GetMipSize(DdsFormat.Rgba8, 2, 2), "RGBA8 2x2");
        T.Eq(6L, DdsFile.GetMipSize(DdsFormat.Rgb8, 2, 1), "RGB8 2x1");
        T.Eq(4, DdsFile.FullMipCount(8, 8), "8x8 has 4 levels");
        T.Eq(5, DdsFile.FullMipCount(16, 2), "16x2 has 5 levels");
    }
}
