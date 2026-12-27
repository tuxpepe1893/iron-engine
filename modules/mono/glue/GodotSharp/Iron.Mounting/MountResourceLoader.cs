// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Mounting/MountedAsset/ResourceLoader.cs @ 41ce7be (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: renamed MountResourceLoader because Godot already has a ResourceLoader class. The
// type-to-extension forcing (".vmdl" and friends) is gone, since the extension is part of the path the mount
// registers. GetOrCreate takes an async gate instead of a Lock held across an await (a Lock must be released on the
// thread that took it). A cached result that is no longer valid (IValid, or MountRuntime.ResultValidator for engine
// objects) is loaded again.

namespace Iron.Mounting;

/// <summary>An object that can report that it was destroyed. A cached load result that is not valid is reloaded.</summary>
public interface IValid
{
    /// <summary>Whether the object can still be used.</summary>
    bool IsValid { get; }
}

/// <summary>Hooks the host application provides to the mounting library.</summary>
public static class MountRuntime
{
    /// <summary>
    /// Tells whether a cached load result can still be used. The Godot integration sets this to
    /// <c>GodotObject.IsInstanceValid</c> for engine objects. Null treats every result as valid.
    /// </summary>
    public static Func<object, bool>? ResultValidator { get; set; }

    internal static bool IsAlive(object result) => result is IValid valid ? valid.IsValid : ResultValidator?.Invoke(result) ?? true;
}

/// <summary>
/// A class responsible for loading a single resource. It will cache the result inside.
/// </summary>
public abstract class MountResourceLoader
{
    /// <summary>A logger for resource loaders.</summary>
    protected static readonly MountLogger Log = new("ResourceLoader");

    internal BaseGameMount? Mount { get; private set; }

    /// <summary>The type of resource this file can provide.</summary>
    public ResourceType Type { get; private set; }

    /// <summary>Whether the mount that owned this loader was disabled or refreshed, so the loader is no longer indexed.</summary>
    public bool IsShutdown => _shutdown;
    private volatile bool _shutdown;

    internal event Action? ShutdownActions;

    /// <summary>The path to the asset: <c>mount://ident/relative/path</c>.</summary>
    public string Path { get; private set; } = "";

    /// <summary>The path to the asset inside its mount.</summary>
    public string RelativePath { get; private set; } = "";

    /// <summary>The filename of the asset, without extension.</summary>
    public string Name
    {
        get => field ??= System.IO.Path.GetFileNameWithoutExtension(RelativePath.AsSpan()).ToString();
        private set;
    }

    /// <summary>
    /// A string that changes when this resource's data changes (a file's size and date, a hash). Thumbnails generated for the
    /// resource are cached on disk by it, together with <see cref="BaseGameMount.ContentVersion"/>. Null if the loader cannot say.
    /// </summary>
    public virtual string? ContentVersion => null;

    /// <summary>General tags. Anything you want to do that doesn't fit into the flags.</summary>
    public HashSet<string> Tags => LazyInitializer.EnsureInitialized(ref _tags, static () => new HashSet<string>(StringComparer.OrdinalIgnoreCase))!;
    private HashSet<string>? _tags;

    /// <summary>The tags set so far, without creating the set for a loader that has none.</summary>
    internal IReadOnlyCollection<string> AssignedTags => _tags ?? (IReadOnlyCollection<string>)Array.Empty<string>();

    /// <summary>Flags allow customization of how this resource is treated by the engine.</summary>
    public ResourceFlags Flags { get; set; }

    /// <summary>The folder in which this resource resides.</summary>
    public ResourceFolder? Folder { get; internal set; }

    /// <summary>
    /// The loader this one was resolved from, when its resource is derived from another
    /// resource instead of having a file of its own.
    /// </summary>
    public MountResourceLoader? Parent { get; private set; }

    /// <summary>
    /// Called for a path below this loader's that nothing is registered at, so a resource can offer
    /// others derived from it, such as the clips inside a model, without listing them while mounting.
    /// The returned loader is registered at that path, with this loader as its <see cref="Parent"/>.
    /// It can be called from any thread, and more than once for a path when threads race: only the first
    /// result is kept, the others are shut down. Return a new loader each time.
    /// </summary>
    /// <param name="name">The path below this loader's, including its extension.</param>
    /// <param name="type">The type of resource the returned loader creates.</param>
    protected virtual MountResourceLoader? ResolveChild(string name, out ResourceType type)
    {
        type = default;
        return null;
    }

    /// <summary>
    /// Resolve a child of this loader, set up but not registered. Its path is exactly this loader's
    /// plus <paramref name="name"/>, the path it was asked for, so the next lookup finds it.
    /// </summary>
    internal MountResourceLoader? ResolveChildInternal(string name)
    {
        var child = ResolveChild(name, out var type);
        if (child is null || child.Mount is not null)
            return null;

        child.Parent = this;
        child.Setup(type, $"{RelativePath}/{name}", Mount!);
        return child;
    }

    internal void InitializeInternal(ResourceType type, string path, BaseGameMount mount)
    {
        // Standardize the path into a mount path
        path = MountPaths.Normalize(path);

        Setup(type, path, mount);
        mount.RegisterFileInternal(this);
    }

    private void Setup(ResourceType type, string path, BaseGameMount mount)
    {
        Mount = mount;
        _shutdown = false;
        RelativePath = path;
        Path = MountPaths.Make(mount.Ident, path);
        Type = type;
        Name = null!; // cut from the path when first read: most loaders of a large index never are
    }

    // A loader may request dependencies before or after an await. Follow this logical
    // call chain only, so unrelated requests can still wait for a shared result.
    private sealed class LoadFrame(MountResourceLoader loader, LoadFrame? parent)
    {
        public volatile MountResourceLoader? Loader = loader;
        public readonly LoadFrame? Parent = parent;
    }

    private static readonly AsyncLocal<LoadFrame?> CurrentLoad = new();
    private object? _cachedResult;
    private readonly SemaphoreSlim _loadGate = new(1, 1);

    internal void InvalidateCachedResult(object? result)
    {
        if (result is not null)
            Interlocked.CompareExchange(ref _cachedResult, null, result);
    }

    /// <summary>
    /// Load the resource, or return the cached result of an earlier load. Concurrent callers wait for one load.
    /// Returns null if loading failed; the exception is logged.
    /// </summary>
    public Task<object?> GetOrCreate() => GetOrCreate(cacheResult: true);

    /// <summary>A bulk bake can reuse an existing resource without retaining every one it loads.</summary>
    internal async Task<object?> GetOrCreate(bool cacheResult)
    {
        if (IsShutdown) return null;
        var cached = Volatile.Read(ref _cachedResult);
        if (cached is not null && MountRuntime.IsAlive(cached))
            return cached;

        var parent = CurrentLoad.Value;
        for (var frame = parent; frame is not null; frame = frame.Parent)
            if (frame.Loader == this) return null;

        await _loadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsShutdown) return null;
            cached = _cachedResult;
            if (cached is not null && MountRuntime.IsAlive(cached))
                return cached;

            var active = new LoadFrame(this, parent);
            CurrentLoad.Value = active;
            object? result = null;
            try
            {
                result = await LoadAsync().ConfigureAwait(false);
                if (IsShutdown) return null;
                if (cacheResult && Type != ResourceType.GameResource)
                    _cachedResult = result;
            }
            catch (Exception e)
            {
                Log.Warning(e, $"Exception when loading '{Path}'");
            }

            finally
            {
                // Detached child tasks may still hold this execution context.
                active.Loader = null;
                CurrentLoad.Value = parent;
            }

            return result;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    /// <summary>Should be implemented to load a specific type. Runs once at a time per loader.</summary>
    protected virtual Task<object?> LoadAsync()
    {
        return Task.FromResult(Load());
    }

    /// <summary>Should be implemented to load a specific type.</summary>
    protected virtual object? Load()
    {
        return null;
    }

    internal void ShutdownInternal()
    {
        _shutdown = true;
        try
        {
            Shutdown();
        }
        finally
        {
            var actions = ShutdownActions;
            ShutdownActions = null;
            actions?.Invoke();
        }
    }

    /// <summary>Called when the loader is removed from its mount. Release anything the loader holds.</summary>
    protected virtual void Shutdown()
    {
    }
}

/// <summary>A resource loader that knows the kind of mount it belongs to.</summary>
public abstract class MountResourceLoader<T> : MountResourceLoader where T : BaseGameMount
{
    /// <summary>The mount this loader belongs to.</summary>
    public T? Host => Mount as T;
}
