// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Game/Mount/MountUtility.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: IsMountPath, TryParse, FindLoader, and the preview side: GetPreviewTexture (a placeholder texture that is
// filled in when the thumbnail is ready, like the RenderJob texture there) and GenerateThumbs (s&box's mount_generatethumbs
// console command, writing PNGs into a folder a mount can ship). The drawing is MountThumbnails.cs.

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace Iron.Mounting;

/// <summary>Helpers for <c>mount://</c> paths and the resources behind them.</summary>
public static class MountUtility
{
    /// <summary>The width and height of a preview texture. Previews are RGBA8, the picture fitted and centered on transparency.</summary>
    public const int ThumbnailSize = MountThumbnails.Size;

    private static readonly MountLogger Log = new("MountUtility");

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

    /// <summary>
    /// Where generated thumbnails are kept between runs: one PNG per thumbnail, in a folder per mount, named by a hash of the
    /// mount ident, the resource path, its version (<see cref="MountResourceLoader.ContentVersion"/>,
    /// <see cref="BaseGameMount.ContentVersion"/>, else a hash of what the loader returns) and the generator version, so a changed
    /// resource gets a new thumbnail. The editor sets it to a folder in its cache; null (the default, for a game) keeps thumbnails in memory only.
    /// </summary>
    public static string? ThumbnailCacheDirectory
    {
        get => MountThumbnails.CacheDirectory;
        set => MountThumbnails.CacheDirectory = value;
    }

    /// <summary>
    /// Whether this process can draw models, scenes and prefabs offscreen. False without a display and rendering (a headless run):
    /// those resources then have no generated thumbnail and <see cref="CanPreview"/> is false for them, so a UI shows a type icon.
    /// Textures are scaled down by the CPU and always can.
    /// </summary>
    public static bool CanRenderPreviews => MountThumbnails.CanRender;

    /// <summary>
    /// Whether <see cref="GetPreviewTexture(MountResourceLoader)"/> returns a texture for this resource: its loader provides a
    /// thumbnail, the mount ships one, or one can be generated (a texture, or a model, scene or prefab when <see cref="CanRenderPreviews"/>).
    /// </summary>
    public static bool CanPreview(MountResourceLoader loader) => MountThumbnails.CanPreview(loader);

    /// <summary>Raised on the main thread when a requested preview finished, with the resource's <c>mount://</c> path. A UI redraws.</summary>
    public static event Action<string>? PreviewReady;

    internal static void RaisePreviewReady(string path)
    {
        try { PreviewReady?.Invoke(path); }
        catch (Exception e) { Log.Warning(e, "A PreviewReady handler threw."); }
    }

    /// <summary>
    /// A preview texture for the resource at a <c>mount://</c> path, <see cref="ThumbnailSize"/> squared. Null if the path is not a
    /// resource or it cannot have one (see <see cref="CanPreview"/>). The texture is returned at once; until the thumbnail is
    /// ready it is transparent, and it is updated in place when it is (<see cref="PreviewReady"/> says when). The same texture is
    /// returned for the same resource while the mount stays enabled. Call it on the main thread.
    /// </summary>
    public static Texture2D? GetPreviewTexture(string loaderPath) => FindLoader(loaderPath) is { } loader ? MountThumbnails.Get(loader) : null;

    /// <inheritdoc cref="GetPreviewTexture(string)" />
    public static Texture2D? GetPreviewTexture(MountResourceLoader loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return MountThumbnails.Get(loader);
    }

    /// <summary>
    /// Like <see cref="GetPreviewTexture(string)"/>, but waits for the thumbnail and returns null if it could not be made.
    /// May be called from any thread; the main thread must keep running (do not block it on the task).
    /// </summary>
    public static Task<Texture2D?> GetPreviewTextureAsync(string loaderPath) => FindLoader(loaderPath) is { } loader ? MountThumbnails.GetAsync(loader) : Task.FromResult<Texture2D?>(null);

    /// <summary>The preview texture of a resource whose thumbnail is ready, or null; never starts one.</summary>
    public static Texture2D? PeekPreviewTexture(string loaderPath) => MountThumbnails.Peek(FindLoader(loaderPath));

    /// <summary>Where the thumbnail of a resource came from, <see cref="MountThumbnailSource.None"/> if it is not ready.</summary>
    public static MountThumbnailSource GetPreviewSource(string loaderPath) => MountThumbnails.GetSource(FindLoader(loaderPath));

    /// <summary>Where thumbnails came from since the process started or <see cref="ResetThumbnailStats"/>: memory, the provider, shipped files, the disk cache, or generated.</summary>
    public static MountThumbnailStats GetThumbnailStats() => MountThumbnails.Stats;

    /// <summary>How many seconds a model thumbnail waits for the renderer's shaders to compile before it gives up (the result is not kept, a later request tries again).</summary>
    public static ulong ThumbnailShaderTimeoutSeconds
    {
        get => MountThumbnails.ShaderTimeoutSeconds;
        set => MountThumbnails.ShaderTimeoutSeconds = value;
    }

    /// <summary>Zero the counters of <see cref="GetThumbnailStats"/>.</summary>
    public static void ResetThumbnailStats() => MountThumbnails.ResetStats();

    /// <summary>Forget the thumbnails held in memory, and with <paramref name="includingDisk"/> the ones in <see cref="ThumbnailCacheDirectory"/>.</summary>
    public static void ClearThumbnailCache(bool includingDisk = false) => MountThumbnails.Clear(includingDisk);

    /// <summary>
    /// Generate the thumbnail of every scene, prefab and model of a mount and write them as PNGs below
    /// <paramref name="outputDirectory"/> (the layout <see cref="BaseGameMount.ThumbsFileSystem"/> reads: <c>{path}.png</c>), so a
    /// mount can ship them (s&amp;box: <c>mount_generatethumbs</c>). The default folder is the mount's thumbs folder,
    /// <c>res://mounts/{ident}/thumbs</c>. Returns how many were written; models, scenes and prefabs need <see cref="CanRenderPreviews"/>.
    /// </summary>
    public static async Task<int> GenerateThumbs(string ident, string? outputDirectory = null, params ResourceType[] types)
    {
        var mount = Mounts.Get(ident);
        if (mount is null)
        {
            Log.Error($"Mount '{ident}' not found");
            return 0;
        }
        if (!mount.IsMounted)
        {
            Log.Error($"Mount '{ident}' is not mounted");
            return 0;
        }

        types = types.Length > 0 ? types : [ResourceType.Scene, ResourceType.PrefabFile, ResourceType.Model];
        var loaders = await Task.Run(() => types.SelectMany(mount.GetAll).OrderBy(l => l.RelativePath, StringComparer.Ordinal).ToArray()).ConfigureAwait(false);
        Log.Info($"Generating thumbs for {loaders.Length} resource(s) from {mount.Title}..");

        var written = 0;
        foreach (var loader in loaders)
        {
            if (await WriteThumbnailAsync(loader, outputDirectory).ConfigureAwait(false))
                written++;
        }

        Log.Info($"..complete! {written} written");
        return written;
    }

    /// <summary>
    /// Generate the thumbnail of one resource and write it below <paramref name="outputDirectory"/> (see <see cref="GenerateThumbs"/>).
    /// False if the resource is not found or has no thumbnail to make.
    /// </summary>
    public static async Task<bool> GenerateThumb(string loaderPath, string? outputDirectory = null)
    {
        var loader = FindLoader(loaderPath);
        if (loader is null)
        {
            Log.Error($"Mount resource not found: '{loaderPath}'");
            return false;
        }
        return await WriteThumbnailAsync(loader, outputDirectory).ConfigureAwait(false);
    }

    private static async Task<bool> WriteThumbnailAsync(MountResourceLoader loader, string? outputDirectory)
    {
        var mount = loader.Mount;
        if (mount is null)
            return false;

        var directory = outputDirectory ?? mount.ThumbsFileSystem?.RootPath
            ?? (Mounts.Host.ProjectDirectory is { Length: > 0 } root ? System.IO.Path.Combine(root, mount.Ident, "thumbs") : null);
        if (directory is null)
        {
            Log.Error($"Mount '{mount.Ident}' has nowhere to write thumbs");
            return false;
        }

        try
        {
            // Not the thumbnail the mount ships already: this makes the one to ship.
            var (image, _) = await MountThumbnails.BuildAsync(loader, useShipped: false).ConfigureAwait(false);
            using (image)
            {
                if (image is null)
                {
                    Log.Warning($"No thumbnail for '{loader.Path}'.. skipping!");
                    return false;
                }

                var file = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, loader.RelativePath + ".png"));
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                await File.WriteAllBytesAsync(file, image.SavePngToBuffer()).ConfigureAwait(false);
                Log.Info($"Written {file}");
                return true;
            }
        }
        catch (Exception e)
        {
            Log.Error($"Failed to generate thumbnail for '{loader.Path}': {e}");
            return false;
        }
    }
}

/// <summary>The thumbnail of a <see cref="MountResourceInfo"/>, which lives in the engine independent library.</summary>
public static class MountResourceInfoExtensions
{
    /// <summary>
    /// The resource's preview texture (<see cref="MountUtility.GetPreviewTexture(string)"/>), or null if it cannot have one.
    /// The Iron counterpart of s&amp;box's <c>MountResourceInfo.Thumbnail</c>.
    /// </summary>
    public static Texture2D? GetThumbnail(this MountResourceInfo info) => MountUtility.GetPreviewTexture(info.Path);
}
