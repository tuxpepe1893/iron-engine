// Written for Iron Engine. s&box ships a placeholder material for mounted content the player does not have
// (game/addons/sandbox/Assets/materials/effects/mount_fallback.vmat); this is the same for every kind of resource: a scene that
// refers to mount://ident/... loads with a placeholder instead of failing when the game is not installed or the mount is disabled.

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Godot;

namespace Iron.Mounting;

/// <summary>
/// Placeholders for <c>mount://</c> resources whose mount is not installed or not enabled: a magenta and black checkerboard
/// (texture, and a material that shows it), an empty mesh in a scene (models, scenes, prefabs, skeletons), silent audio, an
/// empty animation and, for anything else, a plain <see cref="Resource"/>. They carry the mount's ident in the
/// <c>missing_mount</c> metadata. Each mount gets one warning that names it, until it is enabled. Enabling the mount takes the
/// placeholders out of <c>ResourceLoader</c>'s cache, so the next load builds the real resource.
/// </summary>
internal sealed class MountFallbacks : IMountEvents
{
    /// <summary>The metadata key of a placeholder, holding the ident of the mount it stands for.</summary>
    public const string MetaKey = "missing_mount";

    private const int CheckerSize = 64;
    private const int CheckerCell = 8;

    private static readonly MountLogger Log = new("MountingSystem");
    private static readonly string[] TextureExtensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".tga", ".dds", ".ktx", ".svg", ".exr", ".hdr", ".vtex"];
    private static readonly string[] SoundExtensions = [".wav", ".ogg", ".mp3", ".vsnd"];
    private static readonly string[] MaterialExtensions = [".vmat", ".material"];
    private static readonly string[] ModelExtensions = [".vmdl", ".vmap", ".model", ".scene", ".prefab", ".obj", ".glb", ".gltf", ".fbx", ".bsp", ".skeleton"];
    private static readonly string[] AnimationExtensions = [".anim"];

    private static readonly object Gate = new();
    private static readonly Dictionary<string, List<ulong>> Made = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Warned = new(StringComparer.OrdinalIgnoreCase);
    private static MountFallbacks? _listener;

    /// <summary>
    /// A placeholder for a <c>mount://</c> resource whose mount is not installed or not enabled, or null when the project setting
    /// <see cref="Mounts.MissingFallbackSetting"/> is off, the mount is enabled (the file is simply not in it), or the path is not a mount path.
    /// </summary>
    public static Resource? TryCreate(string path)
    {
        if (!MountPaths.TryParse(path, out var ident, out var relative)
            || !ProjectSettings.GetSetting(Mounts.MissingFallbackSetting, true).AsBool())
            return null;

        var mount = Mounts.Get(ident);
        if (mount is { IsMounted: true })
            return null;

        var resource = Create(Path.GetExtension(relative).ToLowerInvariant());
        resource.SetMeta(MetaKey, ident);

        lock (Gate)
        {
            if (_listener is null)
            {
                _listener = new MountFallbacks();
                Mounts.AddListener(_listener);
            }
            if (!Made.TryGetValue(ident, out var ids))
                Made[ident] = ids = new List<ulong>();
            ids.Add(resource.GetInstanceId());
            if (!Warned.Add(ident))
                return resource;
        }

        var why = mount is null || !mount.IsInstalled ? "is not installed" : mount.State == MountState.Failed ? "failed to mount" : "is disabled";
        Log.Warning($"Mount '{ident}'{(mount is null ? "" : $" ({mount.Title})")} {why}: '{path}' and the other resources of this mount are replaced by placeholders. "
            + $"Install the game and enable the mount to see them (project setting {Mounts.MissingFallbackSetting} turns the placeholders off).");
        return resource;
    }

    void IMountEvents.OnMountEnabled(BaseGameMount source)
    {
        ulong[] ids;
        lock (Gate)
        {
            Warned.Remove(source.Ident);
            if (!Made.Remove(source.Ident, out var list))
                return;
            ids = list.ToArray();
        }
        MountResourceCache.EvictIds(ids);
    }

    private static Resource Create(string extension)
    {
        if (Array.IndexOf(TextureExtensions, extension) >= 0)
            return Checkerboard();
        if (Array.IndexOf(MaterialExtensions, extension) >= 0)
            return new StandardMaterial3D { AlbedoTexture = Checkerboard() };
        if (Array.IndexOf(ModelExtensions, extension) >= 0)
            return EmptyScene();
        if (Array.IndexOf(AnimationExtensions, extension) >= 0)
            return new Animation();
        if (Array.IndexOf(SoundExtensions, extension) >= 0 && Silence() is { } silence)
            return silence;
        return new Resource();
    }

    private static ImageTexture Checkerboard()
    {
        var pixels = new byte[CheckerSize * CheckerSize * 4];
        for (var y = 0; y < CheckerSize; y++)
        {
            for (var x = 0; x < CheckerSize; x++)
            {
                var magenta = ((x / CheckerCell) + (y / CheckerCell)) % 2 == 0;
                var i = (y * CheckerSize + x) * 4;
                pixels[i] = magenta ? (byte)255 : (byte)0;
                pixels[i + 2] = magenta ? (byte)255 : (byte)0;
                pixels[i + 3] = 255;
            }
        }
        return ImageTexture.CreateFromImage(Image.CreateFromData(CheckerSize, CheckerSize, false, Image.Format.Rgba8, pixels));
    }

    private static PackedScene EmptyScene()
    {
        var root = new Node3D { Name = "MissingMount" };
        root.AddChild(new MeshInstance3D { Name = "EmptyMesh", Mesh = new ArrayMesh() }, forceReadableName: true);
        root.GetChild(0).Owner = root;
        var scene = new PackedScene();
        scene.Pack(root);
        root.Free();
        return scene;
    }

    // The WAV class can be left out of a build: reached through ClassDB like the decoders in MountResourceConverter.
    private static Resource? Silence()
    {
        if (!ClassDB.ClassExists("AudioStreamWAV") || !ClassDB.CanInstantiate("AudioStreamWAV"))
            return null;
        var stream = ClassDB.Instantiate("AudioStreamWAV").As<Resource>();
        stream.Set("format", 1); // 16 bit
        stream.Set("mix_rate", 44100);
        stream.Set("data", new byte[44100 / 10 * 2]);
        return stream;
    }
}
