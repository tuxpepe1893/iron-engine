#nullable enable

using System;
using System.Text;
using System.Text.Json;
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

    /// <summary>The metadata key holding the parsed JSON (a <c>Dictionary</c> or <c>Array</c>) of a <see cref="ResourceType.GameResource"/>.</summary>
    public const string DataMeta = "data";

    /// <summary>The metadata key holding the <c>mount://</c> path a converted resource came from.</summary>
    public const string PathMeta = "mount_path";

    /// <summary>The class a resource of this type is, for <c>ResourceLoader.GetResourceType</c>.</summary>
    public static string GetClassName(ResourceType type) => type switch
    {
        ResourceType.Texture => "Texture2D",
        ResourceType.Sound => "AudioStream",
        ResourceType.Model or ResourceType.Scene or ResourceType.PrefabFile => "PackedScene",
        ResourceType.Material => "Material",
        ResourceType.AnimationClip => "Animation",
        ResourceType.AnimationSkeleton => "PackedScene",
        ResourceType.AnimationGraph => "AnimationNodeStateMachine",
        _ => "Resource",
    };

    /// <summary>
    /// Convert a loader's result. Engine objects pass through; image and audio bytes are decoded; text and everything
    /// else become a plain <see cref="Resource"/> carrying the data as metadata. Skeletons, clips and graphs the mount describes
    /// (<see cref="MountSkeletonData"/>, <see cref="MountAnimationData"/>, <see cref="MountAnimationGraphData"/>) become a scene with a
    /// <c>Skeleton3D</c>, an <c>Animation</c> and an <c>AnimationNodeStateMachine</c>; the JSON of a game resource becomes the <c>data</c> metadata.
    /// </summary>
    public static Resource? Convert(MountResourceLoader loader, object? result, out Error error)
    {
        error = Error.Ok;
        if (loader.Type == ResourceType.GameResource && ParseJson(result) is { } data)
            return Wrap(loader, DataMeta, data);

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
            case Node node:
                return MountModelConverter.PackNode(loader, node, out error);
            case MountModelData model:
                return MountModelConverter.FromModelData(loader, model, out error);
            case MountMaterialData material:
                return MountMeshBuilder.ToMaterial(material, MountModelConverter.TextureResolver(loader));
            case MountSkeletonData skeleton:
                return Build(loader, out error, () => MountModelConverter.PackNode(loader, MountAnimationBuilder.ToSkeleton(skeleton), out _));
            case MountAnimationData animation:
                return Build(loader, out error, () => MountAnimationBuilder.ToAnimation(animation));
            case MountAnimationGraphData graph:
                return Build(loader, out error, () => MountAnimationBuilder.ToStateMachine(graph));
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
            case ResourceType.Model:
            case ResourceType.Scene:
            case ResourceType.PrefabFile:
                return MountModelConverter.FromBytes(loader, bytes, out error);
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

    private static Resource? Build(MountResourceLoader loader, out Error error, Func<Resource?> build)
    {
        try
        {
            var resource = build();
            error = resource is null ? Error.Failed : Error.Ok;
            return resource;
        }
        catch (System.IO.InvalidDataException e)
        {
            GD.PushError($"Mount resource '{loader.Path}' has data that cannot be built: {e.Message}");
            error = Error.FileCorrupt;
            return null;
        }
    }

    /// <summary>The JSON object or array in a result that is text or UTF-8 bytes, as a Godot value, or null if it is anything else.</summary>
    private static Variant? ParseJson(object? result)
    {
        var text = result as string ?? (TryGetBytes(result, out var bytes) ? new UTF8Encoding(false, false).GetString(bytes) : null);
        if (text is null)
            return null;

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? FromJson(document.RootElement) : (Variant?)null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Variant FromJson(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var dictionary = new Godot.Collections.Dictionary();
                foreach (var property in element.EnumerateObject())
                    dictionary[property.Name] = FromJson(property.Value);
                return dictionary;
            case JsonValueKind.Array:
                var array = new Godot.Collections.Array();
                foreach (var item in element.EnumerateArray())
                    array.Add(FromJson(item));
                return array;
            case JsonValueKind.String:
                return element.GetString() ?? "";
            case JsonValueKind.Number:
                return element.TryGetInt64(out var integer) ? Variant.From(integer) : Variant.From(element.GetDouble());
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            default:
                return new Variant();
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
        var texture = MountTextureLoader.TextureFromBytes(bytes, out error);
        if (texture is null)
            GD.PushError($"Mount resource '{loader.Path}' is not an image Godot can decode ({error}). Supported: PNG, JPEG, WebP, BMP, TGA, KTX, SVG and DDS (BC1-BC7 and uncompressed).");
        return texture;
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
