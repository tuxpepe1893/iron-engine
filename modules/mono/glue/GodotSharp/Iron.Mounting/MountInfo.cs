// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Game/Mount/MountInfo.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: the thumbnail is not part of the engine independent library (a Godot Texture2D is offered by
// Iron.Mounting.IThumbnailProvider in GodotSharp), and MountResourceInfo also carries the resource type.

namespace Iron.Mounting;

/// <summary>Information about a single mount.</summary>
public readonly struct MountInfo
{
    /// <summary>A short, lowercase string that uniquely identifies the mount.</summary>
    public string Ident { get; init; }

    /// <summary>The display name of the game.</summary>
    public string Title { get; init; }

    /// <summary>Is this source available: is the game installed, so that it can be mounted?</summary>
    public bool Available { get; init; }

    /// <summary>Is this active and mounted?</summary>
    public bool Mounted { get; init; }

    /// <summary>The lifecycle state, to tell a mount that failed to index from one that is disabled.</summary>
    public MountState State { get; init; }

    /// <summary>Describe a mount.</summary>
    public MountInfo(BaseGameMount mount)
    {
        Ident = mount.Ident;
        Title = mount.Title;
        Available = mount.IsInstalled;
        Mounted = mount.IsMounted;
        State = mount.State;
    }
}

/// <summary>Information about a mount resource.</summary>
public readonly struct MountResourceInfo
{
    /// <inheritdoc cref="MountResourceLoader.Path" />
    public string Path { get; init; }

    /// <inheritdoc cref="MountResourceLoader.Name" />
    public string Name { get; init; }

    /// <summary>The display title for this resource, if provided by the loader.</summary>
    public string? Title { get; init; }

    /// <inheritdoc cref="MountResourceLoader.Type" />
    public ResourceType Type { get; init; }

    /// <inheritdoc cref="MountResourceLoader.Flags" />
    public ResourceFlags Flags { get; init; }

    /// <inheritdoc cref="MountResourceLoader.Tags" />
    public IReadOnlyCollection<string> Tags { get; init; }

    /// <summary>Describe a resource.</summary>
    public MountResourceInfo(MountResourceLoader loader)
    {
        Name = loader.Name;
        Path = loader.Path;
        Title = (loader as ITitleProvider)?.Title;
        Type = loader.Type;
        Flags = loader.Flags;
        Tags = loader.AssignedTags.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

/// <summary>
/// A mount resource with a display title, shown beside its file name (a map's name, like "Hangar" for E1M1).
/// </summary>
public interface ITitleProvider
{
    /// <summary>The display title, or null to show only the file name.</summary>
    string? Title { get; }
}
