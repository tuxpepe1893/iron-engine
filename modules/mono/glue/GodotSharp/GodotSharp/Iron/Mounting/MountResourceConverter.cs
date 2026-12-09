#nullable enable

using System;
using System.Text;
using Godot;

namespace Iron.Mounting;

/// <summary>
/// Turns what a mount's resource loader produced into a Godot <see cref="Resource"/>, so
/// <c>ResourceLoader.Load("mount://ident/path")</c> can return it.
/// </summary>
internal static class MountResourceConverter
{
    /// <summary>The metadata key holding the bytes of a <see cref="ResourceType.Binary"/> resource.</summary>
    public const string BytesMeta = "bytes";

    /// <summary>The metadata key holding the text of a <see cref="ResourceType.Text"/> resource.</summary>
    public const string TextMeta = "text";

    /// <summary>The metadata key holding the <c>mount://</c> path a converted resource came from.</summary>
    public const string PathMeta = "mount_path";

    /// <summary>The class a resource of this type is, for <c>ResourceLoader.GetResourceType</c>.</summary>
    public static string GetClassName(ResourceType type) => type switch
    {
        ResourceType.Texture => "Texture2D",
        ResourceType.Sound => "AudioStream",
        _ => "Resource",
    };

    /// <summary>
    /// Convert a loader's result. Engine objects pass through; image and audio bytes are decoded; text and everything
    /// else become a plain <see cref="Resource"/> carrying the data as metadata.
    /// </summary>
    public static Resource? Convert(MountResourceLoader loader, object? result, out Error error)
    {
        error = Error.Ok;
        switch (result)
        {
            case null:
                error = Error.FileCantOpen;
                return null;
            case Image image: // an Image is a Resource too, but not one that can be drawn
                return GodotObject.IsInstanceValid(image) ? ImageTexture.CreateFromImage(image) : Fail(out error, Error.FileCantOpen);
            case Resource resource:
                return GodotObject.IsInstanceValid(resource) ? resource : Fail(out error, Error.FileCantOpen);
            case string text:
                return Wrap(loader, TextMeta, text);
        }

        if (!TryGetBytes(result, out var bytes))
        {
            GD.PushError($"Mount resource '{loader.Path}' produced a {result.GetType().FullName}, which cannot be turned into a Godot resource. Return a Resource, an Image, bytes or a string.");
            error = Error.FileUnrecognized;
            return null;
        }

        switch (loader.Type)
        {
            case ResourceType.Texture:
                return DecodeTexture(loader, bytes, out error);
            case ResourceType.Sound:
                return DecodeSound(loader, bytes, out error);
            case ResourceType.Text:
                return Wrap(loader, TextMeta, new UTF8Encoding(false).GetString(bytes));
            default:
                return Wrap(loader, BytesMeta, bytes);
        }
    }

    /// <summary>The bytes of a loader result, if it is bytes.</summary>
    public static bool TryGetBytes(object? result, out byte[] bytes)
    {
        switch (result)
        {
            case byte[] array:
                bytes = array;
                return true;
            case Memory<byte> memory:
                bytes = memory.ToArray();
                return true;
            case ReadOnlyMemory<byte> readOnly:
                bytes = readOnly.ToArray();
                return true;
            default:
                bytes = Array.Empty<byte>();
                return false;
        }
    }

    private static Resource? Fail(out Error error, Error value)
    {
        error = value;
        return null;
    }

    private static Resource Wrap(MountResourceLoader loader, string key, Variant value)
    {
        var resource = new Resource();
        resource.SetMeta(key, value);
        resource.SetMeta(PathMeta, loader.Path);
        return resource;
    }

    private static ImageTexture? DecodeTexture(MountResourceLoader loader, byte[] bytes, out Error error)
    {
        var image = new Image();
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 'P' && bytes[2] == 'N' && bytes[3] == 'G')
            error = image.LoadPngFromBuffer(bytes);
        else if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8)
            error = image.LoadJpgFromBuffer(bytes);
        else if (bytes.Length >= 12 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' && bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
            error = image.LoadWebpFromBuffer(bytes);
        else if (bytes.Length >= 2 && bytes[0] == 'B' && bytes[1] == 'M')
            error = image.LoadBmpFromBuffer(bytes);
        else
            error = image.LoadTgaFromBuffer(bytes); // no signature to sniff

        if (error != Error.Ok || image.IsEmpty())
        {
            GD.PushError($"Mount resource '{loader.Path}' is not an image Godot can decode ({error}).");
            error = error == Error.Ok ? Error.FileCorrupt : error;
            return null;
        }
        return ImageTexture.CreateFromImage(image);
    }

    private static Resource? DecodeSound(MountResourceLoader loader, byte[] bytes, out Error error)
    {
        string? className = null;
        if (bytes.Length >= 12 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' && bytes[8] == 'W' && bytes[9] == 'A' && bytes[10] == 'V' && bytes[11] == 'E')
            className = "AudioStreamWAV";
        else if (bytes.Length >= 4 && bytes[0] == 'O' && bytes[1] == 'g' && bytes[2] == 'g' && bytes[3] == 'S')
            className = "AudioStreamOggVorbis";
        else if (bytes.Length >= 3 && ((bytes[0] == 'I' && bytes[1] == 'D' && bytes[2] == '3') || (bytes[0] == 0xFF && (bytes[1] & 0xE0) == 0xE0)))
            className = "AudioStreamMP3";

        if (className is null)
        {
            GD.PushError($"Mount resource '{loader.Path}' is not WAV, Ogg Vorbis or MP3 audio.");
            error = Error.FileUnrecognized;
            return null;
        }

        // The decoders are static methods of classes that can be left out of a build, so they are reached through
        // ClassDB by name: a missing module is a clean error instead of a missing type.
        if (!ClassDB.ClassExists(className) || !ClassDB.CanInstantiate(className))
        {
            GD.PushError($"Mount resource '{loader.Path}' needs {className}, which this build of the engine does not have.");
            error = Error.Unavailable;
            return null;
        }

        using var decoder = ClassDB.Instantiate(className).AsGodotObject();
        var stream = decoder.Call("load_from_buffer", bytes).As<Resource>();
        if (stream is null)
        {
            GD.PushError($"Mount resource '{loader.Path}' could not be decoded as {className}.");
            error = Error.FileCorrupt;
            return null;
        }

        error = Error.Ok;
        return stream;
    }
}
