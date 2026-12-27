// Imports s&box imagefile, sequence and older KeyValues2 VTEX source descriptors.
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Iron.Gameplay;

/// <summary>A VTEX sequence in playback order. Timing belongs to the consuming sprite or effect.</summary>
public sealed record SboxTextureSequence(IReadOnlyList<Texture2D> Frames, bool IsLooping);

public sealed partial class SboxModels
{
    readonly Dictionary<(string Path, int Index), SboxTextureSequence?> _sequences = new();
    int _textureDepth;

    static string TexturePath(string path)
    {
        path = path.Replace('\\', '/');
        return path.EndsWith("_c", StringComparison.OrdinalIgnoreCase) ? path[..^2] : path;
    }

    /// <summary>Resolve a raw image or the first frame of a project-relative 2D VTEX.
    /// A caller-supplied resolver can provide either the texture itself or its source image.</summary>
    public Texture2D? ResolveTexture(string path)
    {
        path = TexturePath(path);
        if (!Relative(path) || _textureDepth >= 16) return null;
        if (textures.TryGetValue(path, out var known)) return known;
        textures[path] = null; // Prevent cycles between descriptors.
        ++_textureDepth;
        try
        {
            if (textureResolver?.Invoke(path) is { } supplied) return textures[path] = supplied;
            if (path.EndsWith(".vtex", StringComparison.OrdinalIgnoreCase))
                return textures[path] = ReadTexture(path, 0)?.Frames[0];
            return textures[path] = textureResolver == null ? RawImage(path) : null;
        }
        finally { --_textureDepth; }
    }

    /// <summary>Resolve a selected sequence without loading other flipbooks from the same file.</summary>
    public SboxTextureSequence? ResolveTextureSequence(string path, int index = 0)
    {
        path = TexturePath(path);
        if (!Relative(path) || !path.EndsWith(".vtex", StringComparison.OrdinalIgnoreCase) || index < 0) return null;
        if (index != 0) return ReadTexture(path, index);
        if (ResolveTexture(path) is not { } first) return null;
        return _sequences.GetValueOrDefault((path, 0)) ?? new SboxTextureSequence([first], false);
    }

    Texture2D? RawImage(string path)
    {
        string ext = path.GetExtension().ToLowerInvariant();
        if (ext is not ("png" or "jpg" or "jpeg" or "tga" or "exr" or "webp" or "bmp") ||
            AssetFile(path) is not { } source) return null;
        using var file = Godot.FileAccess.Open(source, Godot.FileAccess.ModeFlags.Read);
        if (file == null || file.GetLength() is 0 or > 32 * 1024 * 1024) return null;
        byte[] bytes = file.GetBuffer((long)file.GetLength());
        using var image = new Image();
        var error = ext switch
        {
            "png" => image.LoadPngFromBuffer(bytes),
            "exr" => image.LoadExrFromBuffer(bytes),
            "tga" => image.LoadTgaFromBuffer(bytes),
            "webp" => image.LoadWebpFromBuffer(bytes),
            "bmp" => image.LoadBmpFromBuffer(bytes),
            _ => image.LoadJpgFromBuffer(bytes)
        };
        return error == Error.Ok && !image.IsEmpty() ? ImageTexture.CreateFromImage(image) : null;
    }

    static string Field(JsonElement obj, string key, string fallback = "") =>
        obj.TryGetProperty(key, out var value) ? value.GetString() ?? fallback : fallback;

    static bool Enabled(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    SboxTextureSequence? ReadTexture(string path, int index)
    {
        if (_sequences.TryGetValue((path, index), out var known)) return known;
        _sequences[(path, index)] = null;
        if (AssetFile(path) is not { } source) return null;
        using var file = Godot.FileAccess.Open(source, Godot.FileAccess.ModeFlags.Read);
        if (file == null || file.GetLength() is 0 or > 2 * 1024 * 1024) return null;
        string text = file.GetAsText().TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        try
        {
            SboxTextureSequence? Single(Texture2D? image) => image == null ? null : new([image], false);
            SboxTextureSequence? sequence;
            if (text.StartsWith("<!-- dmx", StringComparison.Ordinal))
                sequence = index == 0 ? Single(LegacyTexture(path, text)) : null;
            else
            {
                using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
                });
                var obj = doc.RootElement;
                if (!Field(obj, "OutputTypeString", "2D").Equals("2D", StringComparison.OrdinalIgnoreCase))
                    throw new FormatException("Expected a 2D texture");
                if (obj.TryGetProperty("Sequences", out var list))
                {
                    if (index >= list.GetArrayLength()) return null;
                    sequence = Flipbook(list[index], Field(obj, "OutputMipAlgorithm") == "Box");
                }
                else if (index == 0 && Field(obj, "$compiler") == "texture" && Field(obj, "$source") == "imagefile")
                    sequence = Single(ImageFile(obj.GetProperty("data")));
                else throw new FormatException("Unsupported texture generator");
            }
            if (sequence == null) Warnings.Add($"{path}: unresolved texture source for sequence {index}");
            return _sequences[(path, index)] = sequence;
        }
        catch (Exception e) when (e is FormatException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Warnings.Add($"{path}: {e.Message}");
            return null;
        }
    }

    static Image Pixels(Texture2D texture)
    {
        using var source = texture.GetImage();
        if (source == null || source.IsEmpty()) throw new FormatException("Missing readable texture pixels");
        // The headless backend can return its stored image. Keep shared sources immutable.
        var image = Image.CreateFromData(source.GetWidth(), source.GetHeight(), source.HasMipmaps(),
            source.GetFormat(), source.GetData());
        if (image.IsCompressed() && image.Decompress() != Error.Ok)
        {
            image.Dispose();
            throw new FormatException("Unsupported texture compression");
        }
        if (image.HasMipmaps()) image.ClearMipmaps();
        return image;
    }

    SboxTextureSequence? Flipbook(JsonElement sequence, bool mipmaps)
    {
        if (ResolveTexture(Field(sequence, "Source")) is not { } texture) return null;
        bool loop = Enabled(sequence, "IsLooping");
        bool sheet = Enabled(sequence, "FlipBook");
        if (!sheet && !mipmaps) return new([texture], loop);
        using var image = Pixels(texture);
        int columns = sheet ? sequence.GetProperty("Columns").GetInt32() : 1;
        int rows = sheet ? sequence.GetProperty("Rows").GetInt32() : 1;
        if (columns < 1 || rows < 1 || columns > image.GetWidth() || rows > image.GetHeight() ||
            (long)columns * rows > 4096) throw new FormatException("Invalid flipbook dimensions");
        int count = sheet && sequence.TryGetProperty("Frames", out var frames) ? frames.GetInt32() : columns * rows;
        if (count <= 0) throw new FormatException("Invalid flipbook frame count");
        count = Math.Min(count, columns * rows);
        var result = new Texture2D[count];
        for (int i = 0; i < count; ++i)
        {
            int x = i % columns, y = i / columns;
            int left = x * image.GetWidth() / columns, top = y * image.GetHeight() / rows;
            using var frame = image.GetRegion(new Rect2I(left, top, (x + 1) * image.GetWidth() / columns - left,
                (y + 1) * image.GetHeight() / rows - top));
            if (mipmaps) frame.GenerateMipmaps();
            result[i] = ImageTexture.CreateFromImage(frame);
        }
        return new(result, loop);
    }

    internal Texture2D? ImageFile(JsonElement data)
    {
        string path = TexturePath(Field(data, "FilePath"));
        var source = ResolveTexture(path);
        if (source == null || path.EndsWith(".vtex", StringComparison.OrdinalIgnoreCase)) return source;
        float Value(string key, float fallback) => data.TryGetProperty(key, out var v) && v.TryGetSingle(out float f)
            && float.IsFinite(f) ? f : fallback;
        int max = (int)Math.Clamp(Value("MaxSize", 4096), 1, 8192);
        bool flipX = Enabled(data, "FlipHorizontal"), flipY = Enabled(data, "FlipVertical");
        bool normals = Enabled(data, "ConvertHeightToNormals"), invert = Enabled(data, "InvertColor");
        float brightness = Value("Brightness", 1), contrast = Value("Contrast", 1), saturation = Value("Saturation", 1);
        float rotate = Value("Rotate", 0) % 360;
        if (rotate % 90 != 0) Warnings.Add($"{path}: only quarter-turn texture rotations are supported");
        if (!flipX && !flipY && !normals && !invert && rotate == 0 && brightness == 1 && contrast == 1 &&
            saturation == 1 && source.GetWidth() <= max && source.GetHeight() <= max) return source;
        using var image = Pixels(source);
        for (int i = 0; i < ((int)(rotate / 90) + 4) % 4; i++) image.Rotate90(ClockDirection.Clockwise);
        Limit(image, max);
        if (brightness != 1 || contrast != 1 || saturation != 1) image.AdjustBcs(brightness, contrast, saturation);
        if (invert)
        {
            image.Convert(Image.Format.Rgba8);
            byte[] pixels = image.GetData();
            for (int i = 0; i < pixels.Length; i += 4)
                for (int channel = 0; channel < 3; ++channel)
                    pixels[i + channel] = (byte)(255 - pixels[i + channel]);
            image.SetData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgba8, pixels);
        }
        if (flipX) image.FlipX();
        if (flipY) image.FlipY();
        if (normals) image.BumpMapToNormalMap(Value("NormalScale", 1));
        return ImageTexture.CreateFromImage(image);
    }

    static void Limit(Image image, int max)
    {
        int size = Math.Max(image.GetWidth(), image.GetHeight());
        if (max <= 0 || size <= max) return;
        image.Resize(Math.Max(1, image.GetWidth() * max / size), Math.Max(1, image.GetHeight() * max / size));
    }

    // These DMX files use typed KeyValues2 properties. Only a single 2D source is supported.
    static readonly Regex Properties = new(@"""(?<key>m_\w+)""\s+""(?:string|int)""\s+""(?<value>[^""]*)""",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    Texture2D? LegacyTexture(string path, string text)
    {
        var values = new Dictionary<string, string>();
        bool mipmaps = false;
        foreach (Match match in Properties.Matches(text))
        {
            string key = match.Groups["key"].Value;
            string value = match.Groups["value"].Value;
            if (key == "m_algorithm" && value == "Box") mipmaps = true;
            if (!values.TryAdd(key, value) && key is "m_fileName" or "m_srcChannels")
                throw new FormatException("Multiple DMX texture inputs or channels");
        }
        if (values.GetValueOrDefault("m_outputTypeString") != "2D" || !values.TryGetValue("m_fileName", out var file))
            throw new FormatException("Expected a 2D DMX texture");
        file = file.Replace(@"\\", "/").Replace('\\', '/');
        if (file.StartsWith("./", StringComparison.Ordinal)) file = path.GetBaseDir().PathJoin(file[2..]);
        if (ResolveTexture(file) is not { } source) return null;
        string src = values.GetValueOrDefault("m_srcChannels", "rgba");
        string dst = values.GetValueOrDefault("m_dstChannels", "rgba");
        if (src.Length != dst.Length || src.Length is < 1 or > 4 || (src + dst).Any(c => !"rgba".Contains(c)))
            throw new FormatException("Invalid DMX texture channel mapping");
        int.TryParse(values.GetValueOrDefault("m_nOutputMaxDimension"), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out int max);
        if (src == "rgba" && dst == src && !mipmaps && (max < 1 || Math.Max(source.GetWidth(), source.GetHeight()) <= max))
            return source;
        using var image = Pixels(source);
        Limit(image, max);
        if (src != "rgba" || dst != src)
        {
            image.Convert(Image.Format.Rgba8);
            byte[] pixels = image.GetData();
            int[] from = src.Select(c => "rgba".IndexOf(c)).ToArray();
            int[] to = dst.Select(c => "rgba".IndexOf(c)).ToArray();
            Span<byte> input = stackalloc byte[4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                var output = pixels.AsSpan(i, 4);
                output.CopyTo(input);
                output.Clear();
                output[3] = 255;
                for (int channel = 0; channel < from.Length; ++channel) output[to[channel]] = input[from[channel]];
            }
            image.SetData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgba8, pixels);
        }
        if (mipmaps) image.GenerateMipmaps();
        return ImageTexture.CreateFromImage(image);
    }
}
