// Written for Iron Engine. Port of the preview side of s&box's engine/Sandbox.Engine/Game/Mount/MountUtility.cs @ d8a8c6c
// (sbox-public-mounting in misc/iron/dependencies.json): GetPreviewTexture hands out a placeholder that is filled in later
// (RenderJob there), a mount's own thumbnail, a shipped one (BaseGameMount.ThumbsFileSystem) or a generated one is used, at
// most two jobs run at once, and generated thumbnails are cached in memory and on disk (ThumbnailCache there).
// Adapted to Iron Engine: textures are decoded and scaled, models, scenes and prefabs are drawn by a SubViewport; there
// is no Texture.LoadAsync("thumb:") URL to hang it on.

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Iron.Rendering;

namespace Iron.Mounting;

/// <summary>Where a mount resource's thumbnail came from.</summary>
public enum MountThumbnailSource
{
    /// <summary>There is none (yet): not requested, still being made, or this resource cannot have one.</summary>
    None,

    /// <summary>The resource's loader provides it (<see cref="IThumbnailProvider"/>).</summary>
    Provider,

    /// <summary>The mount ships it (<see cref="BaseGameMount.ThumbsFileSystem"/>).</summary>
    Shipped,

    /// <summary>Generated earlier and read from the thumbnail cache on disk.</summary>
    Cache,

    /// <summary>Generated now: a texture scaled down, a model, scene or prefab drawn offscreen.</summary>
    Generated,
}

/// <summary>Counters of where thumbnails came from since the process started (or <see cref="MountUtility.ResetThumbnailStats"/>).</summary>
public readonly record struct MountThumbnailStats(int MemoryHits, int ProviderHits, int ShippedHits, int DiskHits, int Generated, int Failed);

internal static class MountThumbnails
{
    public const int Size = 256;

    /// <summary>Part of the disk cache key: bump it when the way thumbnails are drawn changes.</summary>
    public const int GeneratorVersion = 1;

    private const int MaxEntries = 256;
    private static readonly MountLogger Log = new("MountThumbnails");
    private static readonly SemaphoreSlim Slots = new(2);
    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.OrdinalIgnoreCase);
    private static bool _subscribed;
    private static long _tick;
    private static int _memoryHits, _providerHits, _shippedHits, _diskHits, _generated, _failed;

    private sealed class Entry
    {
        public required MountResourceLoader Loader;
        public required ImageTexture Texture;
        public Task Completion = Task.CompletedTask;
        public MountThumbnailSource Source;
        public long LastUsed;
        public bool Done;
        public long FailedAt;
    }

    /// <summary>How long a thumbnail that could not be made stays a failure before the next request tries again.</summary>
    private const long RetryAfterMs = 30_000;

    /// <summary>The most thumbnails kept in the disk cache of all mounts; the least recently used go first.</summary>
    private const int MaxDiskEntries = 4096;
    private const int PruneEvery = 64;
    private const double RenderTimeoutSeconds = 10;
    internal static ulong ShaderTimeoutSeconds = 120;
    private static int _writes;

    public static string? CacheDirectory { get; set; }

    public static bool CanRender
    {
        get
        {
            try
            {
                return DisplayServer.GetName() != "headless" && Engine.GetMainLoop() is SceneTree;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public static MountThumbnailStats Stats => new(
        Volatile.Read(ref _memoryHits), Volatile.Read(ref _providerHits), Volatile.Read(ref _shippedHits),
        Volatile.Read(ref _diskHits), Volatile.Read(ref _generated), Volatile.Read(ref _failed));

    public static void ResetStats()
    {
        _memoryHits = _providerHits = _shippedHits = _diskHits = _generated = _failed = 0;
    }

    /// <summary>Whether a preview can be made for a loader's resource here: it has its own or a shipped thumbnail, or this process can generate one.</summary>
    public static bool CanPreview(MountResourceLoader loader)
    {
        if (loader.IsShutdown || loader.Mount is not { } mount)
            return false;
        return loader is IThumbnailProvider || mount.HasShippedThumbnail(loader.RelativePath) || CanGenerate(loader.Type);
    }

    private static bool CanGenerate(ResourceType type) => type switch
    {
        ResourceType.Texture => true,
        ResourceType.Model or ResourceType.Scene or ResourceType.PrefabFile => CanRender,
        _ => false,
    };

    // ----- the cache of requests -----

    /// <summary>The preview texture of a loader: ready, or a transparent placeholder that is updated when it is. Main thread.</summary>
    public static Texture2D? Get(MountResourceLoader loader)
    {
        if (!CanPreview(loader))
            return null;
        return GetOrStart(loader).Texture;
    }

    /// <summary>The texture of a request that has finished with a thumbnail, without starting one.</summary>
    public static Texture2D? Peek(MountResourceLoader? loader)
    {
        if (loader is null)
            return null;
        lock (Entries)
        {
            if (Entries.TryGetValue(loader.Path, out var entry) && ReferenceEquals(entry.Loader, loader) && entry.Done && entry.Source != MountThumbnailSource.None
                && GodotObject.IsInstanceValid(entry.Texture))
                return entry.Texture;
        }
        return null;
    }

    public static MountThumbnailSource GetSource(MountResourceLoader? loader)
    {
        if (loader is null)
            return MountThumbnailSource.None;
        lock (Entries)
            return Entries.TryGetValue(loader.Path, out var entry) && ReferenceEquals(entry.Loader, loader) && entry.Done ? entry.Source : MountThumbnailSource.None;
    }

    /// <summary>Request a preview and wait for it. Null if the resource has none and cannot get one.</summary>
    public static async Task<Texture2D?> GetAsync(MountResourceLoader loader)
    {
        if (!CanPreview(loader))
            return null;
        var entry = await OnMain(() => GetOrStart(loader)).ConfigureAwait(false);
        await entry.Completion.ConfigureAwait(false);
        return entry.Source == MountThumbnailSource.None || !GodotObject.IsInstanceValid(entry.Texture) ? null : entry.Texture;
    }

    private static Entry GetOrStart(MountResourceLoader loader)
    {
        EnsureSubscribed();
        lock (Entries)
        {
            if (Entries.TryGetValue(loader.Path, out var existing) && ReferenceEquals(existing.Loader, loader) && !loader.IsShutdown && GodotObject.IsInstanceValid(existing.Texture))
            {
                existing.LastUsed = ++_tick;
                if (existing.Done && existing.Source != MountThumbnailSource.None)
                    Interlocked.Increment(ref _memoryHits);
                else if (existing.Done && existing.Source == MountThumbnailSource.None && System.Environment.TickCount64 - existing.FailedAt >= RetryAfterMs)
                {
                    // A failure is remembered for a while (a corrupt file would be decoded again on every redraw), then tried again
                    // into the same texture, which callers may be holding.
                    existing.Done = false;
                    existing.Completion = Task.Run(() => ProduceAsync(existing));
                }
                return existing;
            }

            using var blank = Image.CreateEmpty(Size, Size, false, Image.Format.Rgba8);
            var entry = new Entry { Loader = loader, Texture = ImageTexture.CreateFromImage(blank), LastUsed = ++_tick };
            Entries[loader.Path] = entry;
            Trim();
            entry.Completion = Task.Run(() => ProduceAsync(entry));
            return entry;
        }
    }

    // Forget the least recently used finished requests. Textures that callers hold stay valid: they are reference counted.
    private static void Trim()
    {
        while (Entries.Count > MaxEntries)
        {
            var oldest = Entries.Where(pair => pair.Value.Done).OrderBy(pair => pair.Value.LastUsed).Select(pair => pair.Key).FirstOrDefault();
            if (oldest is null)
                return;
            Entries.Remove(oldest);
        }
    }

    private static void EnsureSubscribed()
    {
        if (_subscribed)
            return;
        _subscribed = true;
        // A disabled mount's thumbnails go: the loaders they belong to are gone.
        Mounts.StateChanged += mount =>
        {
            // Also on a refresh, which leaves the mount enabled but shuts its old loaders down.
            var disabled = !mount.IsMounted;
            lock (Entries)
            {
                foreach (var key in Entries.Where(pair => pair.Value.Loader.IsShutdown || (disabled && ReferenceEquals(pair.Value.Loader.Mount, mount))).Select(pair => pair.Key).ToArray())
                    Entries.Remove(key);
            }
        };
    }

    public static void Clear(bool includingDisk)
    {
        lock (Entries)
            Entries.Clear();
        if (includingDisk && CacheDirectory is { Length: > 0 } dir && Directory.Exists(dir))
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException e) { Log.Warning(e, "Couldn't clear the thumbnail cache."); }
        }
    }

    private static async Task ProduceAsync(Entry entry)
    {
        var loader = entry.Loader;
        try
        {
            var (image, source) = await BuildAsync(loader, useShipped: true).ConfigureAwait(false);
            using (image)
            {
                if (image is not null && !loader.IsShutdown)
                {
                    await OnMain(() =>
                    {
                        if (GodotObject.IsInstanceValid(entry.Texture))
                            entry.Texture.Update(image);
                        return true;
                    }).ConfigureAwait(false);
                    entry.Source = source;
                }
                else
                {
                    entry.Source = MountThumbnailSource.None;
                }
            }
        }
        catch (Exception e)
        {
            Interlocked.Increment(ref _failed);
            Log.Warning(e, $"Couldn't make the thumbnail of '{loader.Path}'.");
        }
        finally
        {
            entry.FailedAt = System.Environment.TickCount64;
            entry.Done = true;
        }

        await OnMain(() =>
        {
            MountUtility.RaisePreviewReady(loader.Path);
            return true;
        }).ConfigureAwait(false);
    }

    // ----- making a thumbnail -----

    /// <summary>
    /// Find or make the thumbnail of a resource: its loader's, one the mount ships (unless <paramref name="useShipped"/> is false,
    /// which is what generating files to ship wants), the disk cache, else a new one. The image is <see cref="Size"/> squared, RGBA8.
    /// </summary>
    public static async Task<(Image? Image, MountThumbnailSource Source)> BuildAsync(MountResourceLoader loader, bool useShipped)
    {
        var mount = loader.Mount;
        if (mount is null || loader.IsShutdown)
            return (null, MountThumbnailSource.None);

        if (useShipped)
        {
            if (loader is IThumbnailProvider provider)
            {
                var own = await OnMain(() => provider.Thumbnail is { } texture && GodotObject.IsInstanceValid(texture) ? texture.GetImage() : null).ConfigureAwait(false);
                if (Normalize(own) is { } fitted)
                {
                    Interlocked.Increment(ref _providerHits);
                    return (fitted, MountThumbnailSource.Provider);
                }
            }

            if (ReadShipped(mount, loader) is { } shipped)
            {
                Interlocked.Increment(ref _shippedHits);
                return (shipped, MountThumbnailSource.Shipped);
            }
        }

        if (!CanGenerate(loader.Type))
            return (null, MountThumbnailSource.None);

        await Slots.WaitAsync().ConfigureAwait(false);
        object? result = null;
        try
        {
            // Without a version from the mount, the version is a hash of what the loader returns (which is loaded anyway).
            // Results that have no data to hash (a built node tree, an engine object) have no version: such a thumbnail is
            // made again each run and not kept on disk, as a changed file could not be told from an unchanged one.
            var version = loader.ContentVersion ?? mount.ContentVersion;
            if (version is null)
            {
                result = await loader.GetOrCreate().ConfigureAwait(false);
                version = MountDigest.Of(result);
            }

            string? key = null;
            if (version is not null)
            {
                key = MountDigest.Key(mount.Ident, loader.RelativePath.ToLowerInvariant(), version, GeneratorVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (ReadDisk(mount.Ident, key) is { } cached)
                {
                    Interlocked.Increment(ref _diskHits);
                    return (cached, MountThumbnailSource.Cache);
                }
            }

            result ??= await loader.GetOrCreate().ConfigureAwait(false);
            if (result is null || loader.IsShutdown)
                return (null, MountThumbnailSource.None);

            Image? drawn = loader.Type == ResourceType.Texture ? await DecodeTextureAsync(result).ConfigureAwait(false) : await RenderAsync(loader).ConfigureAwait(false);
            if (Normalize(drawn) is not { } image)
            {
                Interlocked.Increment(ref _failed);
                return (null, MountThumbnailSource.None);
            }

            Interlocked.Increment(ref _generated);
            if (key is not null)
                WriteDisk(mount.Ident, key, image);
            return (image, MountThumbnailSource.Generated);
        }
        finally
        {
            Slots.Release();
            // A node tree the loader built is turned into a scene and freed by loading it. When that did not happen (the mount
            // was disabled in between, the render failed) nobody owns the tree: free it here.
            if (result is Node tree)
                await OnMain(() => { if (GodotObject.IsInstanceValid(tree) && !tree.IsInsideTree()) tree.Free(); return true; }).ConfigureAwait(false);
        }
    }

    private static Image? ReadShipped(BaseGameMount mount, MountResourceLoader loader)
    {
        try
        {
            if (mount.ReadShippedThumbnail(loader.RelativePath) is not { } bytes)
                return null;
            var image = new Image();
            if (image.LoadPngFromBuffer(bytes) != Error.Ok)
            {
                image.Dispose();
                Log.Warning($"The thumbnail that '{mount.Ident}' ships for '{loader.RelativePath}' is not a PNG.");
                return null;
            }
            return Normalize(image);
        }
        catch (Exception e)
        {
            Log.Warning(e, $"Couldn't read the shipped thumbnail of '{loader.Path}'.");
            return null;
        }
    }

    private static async Task<Image?> DecodeTextureAsync(object result)
    {
        switch (result)
        {
            case byte[] bytes:
                return MountTextureLoader.FromBytes(bytes, out _);
            case Image image when GodotObject.IsInstanceValid(image):
                return (Image)image.Duplicate();
            case Texture2D texture:
                return await OnMain(() => GodotObject.IsInstanceValid(texture) ? texture.GetImage() : null).ConfigureAwait(false);
            default:
                return null;
        }
    }

    /// <summary>Scale an image to fit <see cref="Size"/> squared, centered on transparency, as RGBA8. Takes the image. Null if it is null, empty or cannot be decompressed.</summary>
    public static Image? Normalize(Image? image)
    {
        if (image is null || !GodotObject.IsInstanceValid(image) || image.IsEmpty())
            return null;

        if (image.IsCompressed() && image.Decompress() != Error.Ok)
        {
            image.Dispose();
            return null;
        }
        if (image.HasMipmaps())
            image.ClearMipmaps();
        if (image.GetFormat() != Image.Format.Rgba8)
            image.Convert(Image.Format.Rgba8);

        int width = image.GetWidth(), height = image.GetHeight();
        var scale = (float)Size / Math.Max(width, height);
        int scaledWidth = Math.Clamp((int)MathF.Round(width * scale), 1, Size), scaledHeight = Math.Clamp((int)MathF.Round(height * scale), 1, Size);
        if (scaledWidth != width || scaledHeight != height)
            image.Resize(scaledWidth, scaledHeight, scale > 1f ? Image.Interpolation.Nearest : Image.Interpolation.Lanczos);

        var canvas = Image.CreateEmpty(Size, Size, false, Image.Format.Rgba8);
        canvas.BlitRect(image, new Rect2I(0, 0, scaledWidth, scaledHeight), new Vector2I((Size - scaledWidth) / 2, (Size - scaledHeight) / 2));
        image.Dispose();
        return canvas;
    }

    // ----- the disk cache -----

    private static string? CachePath(string ident, string key) =>
        CacheDirectory is { Length: > 0 } dir ? System.IO.Path.Combine(dir, ident.ToLowerInvariant(), key + ".png") : null;

    private static Image? ReadDisk(string ident, string key)
    {
        try
        {
            if (CachePath(ident, key) is not { } path || !File.Exists(path))
                return null;
            var image = new Image();
            if (image.LoadPngFromBuffer(File.ReadAllBytes(path)) != Error.Ok || image.GetWidth() != Size || image.GetHeight() != Size)
            {
                image.Dispose();
                return null;
            }
            if (image.GetFormat() != Image.Format.Rgba8)
                image.Convert(Image.Format.Rgba8);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow); // least recently used goes first when pruning
            return image;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteDisk(string ident, string key, Image image)
    {
        try
        {
            if (CachePath(ident, key) is not { } path)
                return;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            var temp = path + "." + System.Environment.CurrentManagedThreadId + ".tmp";
            File.WriteAllBytes(temp, image.SavePngToBuffer());
            File.Move(temp, path, overwrite: true);
            if (Interlocked.Increment(ref _writes) % PruneEvery == 1)
                PruneDisk();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning(e, "Couldn't write the thumbnail cache.");
        }
    }

    /// <summary>Keep the disk cache to <see cref="MaxDiskEntries"/> files: entries of old content versions and of mounts that are no more go.</summary>
    private static void PruneDisk()
    {
        try
        {
            if (CacheDirectory is not { Length: > 0 } dir || !Directory.Exists(dir))
                return;
            var files = new DirectoryInfo(dir).EnumerateFiles("*.png", SearchOption.AllDirectories).ToList();
            foreach (var file in files.OrderByDescending(f => f.LastWriteTimeUtc).Skip(MaxDiskEntries))
                file.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning(e, "Couldn't prune the thumbnail cache.");
        }
    }

    // ----- drawing a model -----

    private static async Task<Image?> RenderAsync(MountResourceLoader loader)
    {
        // Loading the resource builds nodes and scenes: the main thread's work. The loader's result is cached, so this does not load twice.
        var scene = await OnMain(() => Mounts.Load<Resource>(loader.Path) as PackedScene).ConfigureAwait(false);
        if (scene is null)
            return null;
        return await OnMainAsync(() => RenderSceneAsync(scene)).ConfigureAwait(false);
    }

    private static async Task<Image?> RenderSceneAsync(PackedScene scene)
    {
        if (Engine.GetMainLoop() is not SceneTree tree)
            return null;
        var instance = scene.Instantiate();
        if (instance is not Node3D model)
        {
            instance?.Free(); // a 2D scene or a plain node: nothing to draw
            return null;
        }

        var viewport = new SubViewport
        {
            Size = new Vector2I(Size, Size),
            TransparentBg = true,
            OwnWorld3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Once,
        };
        try
        {
            tree.Root.AddChild(viewport);
            viewport.AddChild(model);

            var bounds = Bounds(model);
            if (bounds is not { } box)
                return null;

            var center = box.GetCenter();
            var radius = Math.Max(box.Size.Length() * 0.5f, 0.01f);
            var camera = new Camera3D { Fov = 40f, Near = Math.Max(radius * 0.01f, 0.001f), Far = radius * 20f };
            viewport.AddChild(camera);
            var distance = radius / MathF.Sin(Mathf.DegToRad(camera.Fov * 0.5f)) * 1.05f;
            camera.Position = center + new Vector3(1f, 0.8f, 1f).Normalized() * distance;
            camera.LookAt(center, Vector3.Up);
            camera.Current = true;

            var sun = new DirectionalLight3D { LightEnergy = 1.2f };
            viewport.AddChild(sun);
            sun.LookAtFromPosition(center + new Vector3(0.5f, 1f, 0.8f) * distance, center, Vector3.Up);
            viewport.AddChild(new WorldEnvironment
            {
                Environment = new Godot.Environment
                {
                    BackgroundMode = Godot.Environment.BGMode.Color,
                    BackgroundColor = new Color(0, 0, 0, 0),
                    AmbientLightSource = Godot.Environment.AmbientSource.Color,
                    AmbientLightColor = new Color(0.6f, 0.6f, 0.65f),
                    AmbientLightEnergy = 0.8f,
                },
            });

            // The viewport draws on the frame after the one that adds it. An editor that does not draw (a minimized window) never
            // emits FramePostDraw: give up instead of holding the slot.
            if (!await WaitAsync(tree, tree, SceneTree.SignalName.ProcessFrame))
            {
                Log.Warning("The editor did not draw in time; no thumbnail of a model was made.");
                return null;
            }

            // Borealis draws stand-in surfaces while it compiles a shader or a pipeline, and a picture of those must not be kept:
            // draw again until a draw began and ended with nothing compiling. Not ready in time: no thumbnail now, a later request tries again.
            var giveUpAt = Time.GetTicksMsec() + ShaderTimeoutSeconds * 1000;
            while (true)
            {
                var compilingBefore = Renderer3DStatus.ShadersPending?.Invoke() ?? false;
                viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
                viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                if (!await WaitAsync(tree, RenderingServer.Singleton, RenderingServerInstance.SignalName.FramePostDraw))
                {
                    Log.Warning("The editor did not draw in time; no thumbnail of a model was made.");
                    return null;
                }
                if (!compilingBefore && !(Renderer3DStatus.ShadersPending?.Invoke() ?? false))
                    break;
                if (Time.GetTicksMsec() >= giveUpAt)
                {
                    Log.Warning($"The shaders of a model were still compiling after {ShaderTimeoutSeconds} s; no thumbnail was made.");
                    return null;
                }
                await Task.Delay(100);
            }
            var image = viewport.GetTexture()?.GetImage();
            return image is { } drawn && !drawn.IsEmpty() ? drawn : null;
        }
        finally
        {
            viewport.GetParent()?.RemoveChild(viewport);
            viewport.Free();
        }
    }

    /// <summary>
    /// Wait for a signal of the main thread. False when <see cref="RenderTimeoutSeconds"/> of frames went by without it; a frame that
    /// blocked the main thread (the first Borealis frame loads and compiles for tens of seconds) counts a second at most, as a timer
    /// of the scene tree would count it whole and expire before the draw it waits for is reported.
    /// </summary>
    private static async Task<bool> WaitAsync(SceneTree tree, GodotObject source, StringName signal)
    {
        var done = new TaskCompletionSource<bool>();
        double idle = 0;
        var last = Time.GetTicksMsec();
        var onSignal = Callable.From(() => { done.TrySetResult(true); });
        var onFrame = Callable.From(() =>
        {
            var now = Time.GetTicksMsec();
            idle += Math.Min(now - last, 1000UL) / 1000.0;
            last = now;
            if (idle >= RenderTimeoutSeconds)
                done.TrySetResult(false);
        });
        source.Connect(signal, onSignal, (uint)GodotObject.ConnectFlags.OneShot);
        tree.Connect(SceneTree.SignalName.ProcessFrame, onFrame);
        var signaled = await done.Task;
        if (GodotObject.IsInstanceValid(source) && source.IsConnected(signal, onSignal))
            source.Disconnect(signal, onSignal);
        tree.Disconnect(SceneTree.SignalName.ProcessFrame, onFrame);
        return signaled;
    }

    private static Aabb? Bounds(Node root)
    {
        Aabb? total = null;
        void Visit(Node node)
        {
            if (node is VisualInstance3D { Visible: true } visual && visual.GetAabb() is { } local && local.Size != Vector3.Zero)
            {
                var world = visual.GlobalTransform * local;
                total = total is { } sofar ? sofar.Merge(world) : world;
            }
            foreach (var child in node.GetChildren())
                Visit(child);
        }
        Visit(root);
        return total;
    }

    // ----- running on the main thread -----

    /// <summary>Run engine work on the main thread without blocking the caller: the continuation of the returned task runs wherever it is awaited.</summary>
    public static Task<T> OnMain<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Run()
        {
            try { done.SetResult(work()); }
            catch (Exception e) { done.SetException(e); }
        }
        if (MountMainThread.IsMain)
            Run();
        else
            Callable.From(Run).CallDeferred();
        return done.Task;
    }

    /// <summary>Like <see cref="OnMain{T}(Func{T})"/> for async work.</summary>
    public static Task<T> OnMainAsync<T>(Func<Task<T>> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        async void Run()
        {
            try { done.SetResult(await work()); }
            catch (Exception e) { done.SetException(e); }
        }
        if (MountMainThread.IsMain)
            Run();
        else
            Callable.From(Run).CallDeferred();
        return done.Task;
    }
}
