// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Mounting/MountedAsset/ResourceType.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)

namespace Iron.Mounting;

/// <summary>
/// What resource can come out of this file.
/// </summary>
public enum ResourceType
{
    /// <summary>No type.</summary>
    None,

    /// <summary>A <see cref="string"/>.</summary>
    Text,

    /// <summary>The file's bytes (<see cref="byte"/>[]).</summary>
    Binary,

    /// <summary>A model.</summary>
    Model,

    /// <summary>A scene.</summary>
    Scene,

    /// <summary>An image: encoded image bytes (PNG, JPEG, WebP, BMP, TGA) or a resource the mount builds.</summary>
    Texture,

    /// <summary>A sound: encoded audio bytes (WAV, Ogg Vorbis, MP3) or a resource the mount builds.</summary>
    Sound,

    /// <summary>A material.</summary>
    Material,

    /// <summary>A prefab file.</summary>
    PrefabFile,

    /// <summary>A game specific resource. Its result is never cached by the loader.</summary>
    GameResource,

    /// <summary>An animation graph.</summary>
    AnimationGraph,

    /// <summary>An animation skeleton.</summary>
    AnimationSkeleton,

    /// <summary>An animation clip.</summary>
    AnimationClip,
}
