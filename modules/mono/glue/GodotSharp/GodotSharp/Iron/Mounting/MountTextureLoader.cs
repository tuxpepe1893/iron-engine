// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Game/Mount/TextureLoader.DDS.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: TextureLoader.FromDds there builds an s&box Texture from the header reader; here the header
// is read by Iron.Mounting.DdsFile and the pixels become a Godot Image (and an ImageTexture), converting the channel
// orders and formats Godot has no format for.

#nullable enable

using System;
using System.IO;
using Godot;

namespace Iron.Mounting;

/// <summary>
/// Decodes the image files mounts ship into Godot images and textures: PNG, JPEG, WebP, BMP, TGA, KTX, SVG and DDS.
/// </summary>
public static class MountTextureLoader
{
    /// <summary>
    /// Decode image bytes. The format is recognized by its signature; bytes that match none are tried as TGA, which has
    /// no signature. Returns null with <paramref name="error"/> set when the bytes cannot be decoded.
    /// </summary>
    public static Image? FromBytes(byte[] bytes, out Error error)
    {
        // Nothing to sniff, and the decoders print an error for each way an empty buffer fails.
        if (bytes.Length == 0)
        {
            error = Error.FileCorrupt;
            return null;
        }

        var image = new Image();
        try
        {
            if (DdsFile.HasMagic(bytes))
            {
                image.Dispose();
                return FromDdsImage(bytes, out error);
            }

            if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 'P' && bytes[2] == 'N' && bytes[3] == 'G')
                error = image.LoadPngFromBuffer(bytes);
            else if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8)
                error = image.LoadJpgFromBuffer(bytes);
            else if (bytes.Length >= 12 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' && bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
                error = image.LoadWebpFromBuffer(bytes);
            else if (bytes.Length >= 2 && bytes[0] == 'B' && bytes[1] == 'M')
                error = image.LoadBmpFromBuffer(bytes);
            else if (bytes.Length >= 12 && bytes[0] == 0xAB && bytes[1] == 'K' && bytes[2] == 'T' && bytes[3] == 'X')
                error = image.LoadKtxFromBuffer(bytes);
            else if (LooksLikeSvg(bytes))
                error = image.LoadSvgFromBuffer(bytes);
            else if (bytes.Length < 18)
                error = Error.FileCorrupt; // shorter than a TGA header: not an image
            else
                error = image.LoadTgaFromBuffer(bytes); // no signature to sniff
        }
        catch (Exception)
        {
            image.Dispose();
            throw;
        }

        if (error != Error.Ok || image.IsEmpty())
        {
            error = error == Error.Ok ? Error.FileCorrupt : error;
            image.Dispose();
            return null;
        }
        return image;
    }

    /// <summary>Decode image bytes into a texture. Null with <paramref name="error"/> set when they cannot be decoded.</summary>
    public static ImageTexture? TextureFromBytes(byte[] bytes, out Error error)
    {
        var image = FromBytes(bytes, out error);
        return image is null ? null : ImageTexture.CreateFromImage(image);
    }

    /// <summary>
    /// Creates a texture from a DDS byte buffer. Block compressed images keep their format (BC1, BC2, BC3, BC4, BC5, BC6H
    /// and BC7), uncompressed ones are converted to the nearest Godot format. The mip levels are kept when the file has
    /// the whole chain. Throws <see cref="InvalidDataException"/> or <see cref="NotSupportedException"/>.
    /// </summary>
    public static ImageTexture FromDds(byte[] bytes) => ImageTexture.CreateFromImage(FromDdsImage(bytes));

    /// <summary>Like <see cref="FromDds(byte[])"/>, but the image, and errors as a code.</summary>
    public static Image? FromDdsImage(byte[] bytes, out Error error)
    {
        try
        {
            var image = FromDdsImage(bytes);
            error = Error.Ok;
            return image;
        }
        catch (NotSupportedException)
        {
            error = Error.Unavailable;
            return null;
        }
        catch (InvalidDataException)
        {
            error = Error.FileCorrupt;
            return null;
        }
    }

    /// <summary>The image of a DDS file. Throws <see cref="InvalidDataException"/> or <see cref="NotSupportedException"/>.</summary>
    public static Image FromDdsImage(byte[] bytes)
    {
        var dds = DdsFile.Parse(bytes);
        var mips = dds.HasCompleteMipChain ? dds.Mips : [dds.Mips[0]];
        var data = new MemoryStream();
        Image.Format target = default;
        foreach (var mip in mips)
        {
            var level = dds.Data.Span.Slice(mip.Offset, mip.Length);
            var converted = Convert(dds, level, mip.Width, mip.Height, out target);
            data.Write(converted);
        }

        var image = Image.CreateFromData(dds.Width, dds.Height, mips.Count > 1, target, data.ToArray());
        if (image is null || image.IsEmpty())
            throw new InvalidDataException("Godot could not create an image from the DDS data.");
        return image;
    }

    private static bool LooksLikeSvg(byte[] bytes)
    {
        var length = Math.Min(bytes.Length, 512);
        var head = System.Text.Encoding.UTF8.GetString(bytes, 0, length);
        return head.Contains("<svg", StringComparison.Ordinal);
    }

    private static byte[] Convert(DdsFile dds, ReadOnlySpan<byte> level, int width, int height, out Image.Format format)
    {
        var pixels = width * height;
        switch (dds.Format)
        {
            case DdsFormat.Bc1: format = Image.Format.Dxt1; return level.ToArray();
            case DdsFormat.Bc2: format = Image.Format.Dxt3; return level.ToArray();
            case DdsFormat.Bc3: format = Image.Format.Dxt5; return level.ToArray();
            case DdsFormat.Bc4: format = Image.Format.RgtcR; return level.ToArray();
            case DdsFormat.Bc5: format = Image.Format.RgtcRg; return level.ToArray();
            case DdsFormat.Bc6h: format = dds.IsSignedFloat ? Image.Format.BptcRgbf : Image.Format.BptcRgbfu; return level.ToArray();
            case DdsFormat.Bc7: format = Image.Format.BptcRgba; return level.ToArray();

            case DdsFormat.Rgba8: format = Image.Format.Rgba8; return level.ToArray();
            case DdsFormat.Bgra8: return Swizzle4(level, pixels, 2, 1, 0, 3, out format);
            case DdsFormat.Abgr8: return Swizzle4(level, pixels, 3, 2, 1, 0, out format);
            case DdsFormat.Argb8: return Swizzle4(level, pixels, 1, 2, 3, 0, out format);
            case DdsFormat.Rgbx8: return Swizzle4(level, pixels, 0, 1, 2, -1, out format);
            case DdsFormat.Bgrx8: return Swizzle4(level, pixels, 2, 1, 0, -1, out format);
            case DdsFormat.Rgb8: format = Image.Format.Rgb8; return level.ToArray();
            case DdsFormat.Bgr8:
            {
                var result = new byte[pixels * 3];
                for (var i = 0; i < pixels; i++)
                {
                    result[i * 3] = level[i * 3 + 2];
                    result[i * 3 + 1] = level[i * 3 + 1];
                    result[i * 3 + 2] = level[i * 3];
                }
                format = Image.Format.Rgb8;
                return result;
            }
            case DdsFormat.Rgb565:
            {
                // Godot's RGB565 is the same 16 bit layout.
                format = Image.Format.Rgb565;
                return level.ToArray();
            }
            case DdsFormat.A8:
            {
                // No alpha only format: white with the alpha, which is what an alpha mask looks like when it is drawn.
                var result = new byte[pixels * 4];
                for (var i = 0; i < pixels; i++)
                {
                    result[i * 4] = result[i * 4 + 1] = result[i * 4 + 2] = 255;
                    result[i * 4 + 3] = level[i];
                }
                format = Image.Format.Rgba8;
                return result;
            }
            case DdsFormat.R8: format = Image.Format.R8; return level.ToArray();
            case DdsFormat.L8: format = Image.Format.L8; return level.ToArray();
            case DdsFormat.La8: format = Image.Format.La8; return level.ToArray();
            case DdsFormat.Rg8: format = Image.Format.Rg8; return level.ToArray();
            case DdsFormat.R16: format = Image.Format.R16; return level.ToArray();
            case DdsFormat.Rgba16: format = Image.Format.Rgba16; return level.ToArray();
            case DdsFormat.R16F: format = Image.Format.Rh; return level.ToArray();
            case DdsFormat.Rg16F: format = Image.Format.Rgh; return level.ToArray();
            case DdsFormat.Rgba16F: format = Image.Format.Rgbah; return level.ToArray();
            case DdsFormat.R32F: format = Image.Format.Rf; return level.ToArray();
            case DdsFormat.Rg32F: format = Image.Format.Rgf; return level.ToArray();
            case DdsFormat.Rgb32F: format = Image.Format.Rgbf; return level.ToArray();
            case DdsFormat.Rgba32F: format = Image.Format.Rgbaf; return level.ToArray();
            default: throw new NotSupportedException($"Unsupported DDS format {dds.Format}.");
        }
    }

    // Reorders four byte pixels to R, G, B, A: each of the arguments is the source byte of that channel, -1 for opaque.
    private static byte[] Swizzle4(ReadOnlySpan<byte> level, int pixels, int r, int g, int b, int a, out Image.Format format)
    {
        var result = new byte[pixels * 4];
        for (var i = 0; i < pixels; i++)
        {
            var p = i * 4;
            result[p] = level[p + r];
            result[p + 1] = level[p + g];
            result[p + 2] = level[p + b];
            result[p + 3] = a < 0 ? (byte)255 : level[p + a];
        }
        format = Image.Format.Rgba8;
        return result;
    }
}
