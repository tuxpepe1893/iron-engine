// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Game/Mount/MountUtility.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: IsMountPath, TryParse and FindLoader. The preview texture cache and the thumbnail generation
// commands render with s&box's Model and Scene rendering and have no counterpart here (IThumbnailProvider offers a
// loader's own thumbnail).

#nullable enable

namespace Iron.Mounting;

/// <summary>Helpers for <c>mount://</c> paths and the resources behind them.</summary>
public static class MountUtility
{
    /// <summary>
    /// Is this a <c>mount://</c> resource path? Resources behind such a path are provided by a mounted game and are cached
    /// and reused rather than loaded from disk.
    /// </summary>
    public static bool IsMountPath(string? path) => !string.IsNullOrWhiteSpace(path) && MountPaths.IsMountPath(path);

    /// <summary>Parse the ident out of a mount path. False for a path that is not <c>mount://ident/...</c>.</summary>
    public static bool TryParse(string? path, out string ident)
    {
        ident = "";
        return MountPaths.TryParse(path, out ident, out _);
    }

    /// <summary>Find the resource loader at a mount path, or null. The mount must be enabled.</summary>
    public static MountResourceLoader? FindLoader(string? path) => path is null ? null : Mounts.GetLoader(path);
}
