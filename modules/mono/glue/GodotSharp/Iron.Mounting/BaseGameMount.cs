// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Mounting/MountedGame/BaseGameMount.cs @ 41ce7be (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine:
//   - No Steam: IsOwned is gone; SteamAppId stays as data (store link and CDN art URLs).
//   - Mounting is synchronous (the s&box MountInternal returned a completed task); indexing is still lazy.
//   - The project file system and thumbnail folder (Register/Unregister) belong to the s&box editor and are gone.
//   - The compiled-resource "_c" suffix handling in GetByPath is gone: Iron paths are the paths the mount registered.
//   - MountContext is a class, so Mount can be async, and it stops working when Mount returns.
//   - MountState is public so a UI can tell Failed from Disabled, and problems are kept in Errors.
//   - Logger is MountLogger, ResourceLoader is MountResourceLoader.

using System.Diagnostics.CodeAnalysis;

namespace Iron.Mounting;

/// <summary>The lifecycle state of a <see cref="BaseGameMount"/>.</summary>
public enum MountState
{
    /// <summary>Not enabled, or shut down. <see cref="BaseGameMount.IsMounted"/> is false.</summary>
    Disabled,

    /// <summary>Enabled, resources are not indexed yet. They are indexed on first use.</summary>
    Pending,

    /// <summary>Indexing is running.</summary>
    Loading,

    /// <summary>Indexed and usable.</summary>
    Ready,

    /// <summary>Indexing threw or reported no success. The mount is disabled; enabling it again retries.</summary>
    Failed,
}

/// <summary>
/// The base class for all mounts. Your mount should implement the abstract methods from this class.
/// A mount is a game's files, found on disk, made available to your game as <c>mount://ident/path</c> resources.
/// </summary>
/// <remarks>
/// A mount needs a public parameterless constructor. It is discovered in the game assembly and in add-on assemblies
/// that reference Iron.Mounting.
/// </remarks>
public abstract class BaseGameMount
{
    /// <summary>
    /// True if this source is installed on the system and can be mounted.
    /// </summary>
    public bool IsInstalled { get; protected set; }

    /// <summary>
    /// True if this mount is enabled. Its resources are indexed on first use.
    /// In <see cref="Mount"/>, set this to true to report successful indexing; reads still report enabled state.
    /// </summary>
    public bool IsMounted
    {
        get => _state is MountState.Pending or MountState.Loading or MountState.Ready;
        protected set => _mountSucceeded = value;
    }

    /// <summary>The lifecycle state. <see cref="MountState.Failed"/> means the last attempt to index failed.</summary>
    public MountState State => _state;

    /// <summary>True once this mount's resources are indexed, so reading them won't block.</summary>
    public bool IsIndexed => _state == MountState.Ready;

    /// <summary>
    /// A short, lowercase string that will be used to uniquely identify this asset source
    /// ie "rust"
    /// </summary>
    public abstract string Ident { get; }

    /// <summary>
    /// The display name of the game this mounts, ie "Rust"
    /// </summary>
    public abstract string Title { get; }

    /// <summary>
    /// The Steam app id this game belongs to, if any. Used to link to the store when it isn't installed.
    /// It is data only: nothing here talks to Steam.
    /// </summary>
    public virtual long? SteamAppId => null;

    /// <summary>The game's Steam store page. Null if this mount doesn't name a Steam app.</summary>
    public virtual string? StoreUrl => SteamAppId is long appId ? $"https://store.steampowered.com/app/{appId}" : null;

    /// <summary>
    /// Wide capsule art for this game, 460x215. Null if this mount doesn't name a Steam app.
    /// </summary>
    public virtual string? CapsuleUrl => GetSteamImageUrl("header.jpg");

    /// <summary>
    /// Portrait library art for this game, 600x900. Null if this mount doesn't name a Steam app.
    /// </summary>
    public virtual string? PortraitUrl => GetSteamImageUrl("library_600x900.jpg");

    /// <summary>
    /// Wide hero banner for this game, 1920x620. Null if this mount doesn't name a Steam app.
    /// </summary>
    public virtual string? HeroUrl => GetSteamImageUrl("library_hero.jpg");

    /// <summary>
    /// This game's logo on transparency. Null if this mount doesn't name a Steam app.
    /// </summary>
    public virtual string? LogoUrl => GetSteamImageUrl("logo.png");

    /// <summary>
    /// Steam's CDN serves these for any app id, whether or not the game is installed or owned,
    /// so a mount can show its game off before you have it. There's no square icon here - that
    /// one is keyed by a hash from the web API rather than by app id.
    /// </summary>
    private string? GetSteamImageUrl(string name)
    {
        if (SteamAppId is not long appId) return null;

        return $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/{name}";
    }

    /// <summary>
    /// Allows logging for this specific asset source
    /// </summary>
    protected MountLogger Log => _log ??= new MountLogger(Ident);
    private MountLogger? _log;

    internal MountHost? _host;

    /// <summary>
    /// This mount's entry in mounts.json. Set before <see cref="Initialize"/>.
    /// </summary>
    public MountSettings Config { get; internal set; } = new();

    private readonly List<string> _errors = new();

    /// <summary>Problems reported through <see cref="InitializeContext.AddError"/> and <see cref="MountContext.AddError"/>, and why indexing failed.</summary>
    public IReadOnlyList<string> Errors
    {
        get
        {
            lock (_errors) return _errors.ToArray();
        }
    }

    internal void AddErrorInternal(string message)
    {
        lock (_errors) _errors.Add(message);
        Log.Warning(message);
    }

    /// <summary>The name of the file in <see cref="ProjectFileSystem"/> that holds the third-party notices.</summary>
    public const string ThirdPartyNoticesFileName = "ThirdPartyNotices.txt";

    /// <summary>
    /// The folder this mount keeps its own files in, <c>{MountHost.ProjectDirectory}/{ident}</c> (s&amp;box: the mount's
    /// <c>Mounts/{ident}/</c> project folder), or the drop-in folder the mount was loaded from (<see cref="MountHost.LoadDropIns"/>). Null if there is none. Set before <see cref="Initialize"/>; a mount can
    /// point it somewhere else there.
    /// </summary>
    public MountFileSystem? ProjectFileSystem { get; protected set; }

    /// <summary>
    /// Thumbnails this mount ships, laid out by resource path: <c>{relative path}.png</c> is the thumbnail of the resource at
    /// that path (the layout s&amp;box's <c>mount_generatethumbs</c> writes). By default the <c>thumbs</c> folder of
    /// <see cref="ProjectFileSystem"/>, if it exists. Set before <see cref="Initialize"/>; a mount can point it somewhere else there.
    /// A shipped thumbnail wins over one that is generated.
    /// </summary>
    public MountFileSystem? ThumbsFileSystem { get; protected set; }

    /// <summary>
    /// The third-party notices of this mount: the licences of the code and data it includes or reads. By default the text of
    /// <c>ThirdPartyNotices.txt</c> in <see cref="ProjectFileSystem"/>, or null if there is none (s&amp;box:
    /// <c>Directory.GetThirdPartyNotices</c>). A mount can override this to declare its notices in code.
    /// </summary>
    public virtual string? ThirdPartyNotices =>
        ProjectFileSystem is { } fs && fs.FileExists(ThirdPartyNoticesFileName) ? fs.ReadAllText(ThirdPartyNoticesFileName) : null;

    /// <summary>
    /// A string that changes when the game's files change (a version, a build id, a file's date). Thumbnails generated for this
    /// mount are cached on disk by it. Null if the mount cannot say; the thumbnail cache then keys by the resource's content.
    /// </summary>
    public virtual string? ContentVersion => null;

    /// <summary>
    /// The thumbnail this mount ships for a resource, as PNG bytes, or null if it ships none.
    /// </summary>
    /// <param name="relativePath">The path of the resource inside the mount.</param>
    public byte[]? ReadShippedThumbnail(string relativePath)
    {
        var fs = ThumbsFileSystem;
        var file = MountPaths.Normalize(relativePath) + ".png";
        if (fs is null || !fs.FileExists(file))
            return null;
        return fs.ReadAllBytes(file);
    }

    /// <summary>Whether this mount ships a thumbnail for the resource. See <see cref="ReadShippedThumbnail"/>.</summary>
    public bool HasShippedThumbnail(string relativePath) => ThumbsFileSystem is { } fs && fs.FileExists(MountPaths.Normalize(relativePath) + ".png");

    internal void InitializeInternal(MountHost system)
    {
        Interlocked.Increment(ref _generation);
        _state = MountState.Disabled;
        _host = system;
        IsInstalled = false;
        lock (_errors) _errors.Clear();
        ProjectFileSystem = null;
        ThumbsFileSystem = null;
        var projectFolder = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(GetType().Assembly) is DropInLoadContext dropIn
            ? dropIn.Directory
            : system.ProjectDirectory is { Length: > 0 } root && Ident.IndexOfAny(['/', '\\', ':']) < 0 && Ident is not ("." or "..") ? System.IO.Path.Combine(root, Ident) : null;
        if (projectFolder is not null)
        {
            var project = new MountFileSystem(projectFolder);
            if (project.Exists)
            {
                ProjectFileSystem = project;
                ThumbsFileSystem = project.GetSubSystem("thumbs");
            }
        }
        Initialize(new InitializeContext(system, this));
    }

    /// <summary>
    /// Called before publication, potentially on a worker alongside other sources. Use this to check for the presence of the game on disk and
    /// set the IsInstalled property if it is. Acquire resource indexes and persistent archive handles in <see cref="Mount"/>,
    /// since <see cref="Shutdown"/> is only called after mounting has begun.
    /// </summary>
    protected abstract void Initialize(InitializeContext context);

    /// <summary>Enable this mount. Returns false if it is not installed. Indexing happens on first use.</summary>
    internal bool MountInternal()
    {
        if (!MountCore()) return false;
        NotifyStateChanged();
        return true;
    }

    /// <summary>Enable without notifying. Takes <c>_resourcesLock</c>, which the caller may already hold.</summary>
    private bool MountCore()
    {
        lock (_resourcesLock)
        {
            if (!IsInstalled) return false;
            if (IsMounted) return true;
            Interlocked.Increment(ref _generation);
            _state = MountState.Pending;
            return true;
        }
    }

    // Non-zero while a refresh takes the mount down and brings it up again. Queries wait for it: without that, a lookup
    // that lands between the shutdown and the new index would find nothing in a mount that is enabled before and after.
    private int _refreshing;

    // Counts refresh starts and ends: odd while a refresh is in progress. Lets a query that straddles one notice it.
    private int _refreshVersion;

    /// <summary>Wait while a refresh is in progress on another thread, so the caller sees the mount before or after it, never in between.</summary>
    internal void WaitForRefresh()
    {
        if (Volatile.Read(ref _refreshing) == 0) return;
        lock (_resourcesLock) { }
    }

    /// <summary>
    /// Run a lookup so that it sees the mount entirely before or entirely after any refresh: if one began or ended while
    /// <paramref name="query"/> ran, its answer is discarded and it runs again. The thread doing the refresh runs it as is.
    /// </summary>
    internal T ReadConsistent<T>(Func<BaseGameMount, T> query)
    {
        while (true)
        {
            var version = Volatile.Read(ref _refreshVersion);
            if ((version & 1) != 0)
            {
                if (_resourcesLock.IsHeldByCurrentThread) return query(this);
                lock (_resourcesLock) { }
                continue;
            }

            var result = query(this);
            if (version == Volatile.Read(ref _refreshVersion)) return result;
        }
    }

    /// <summary>
    /// Index resources on first use. Set IsMounted to true on success.
    /// This can run on a worker thread, concurrently with other mounts.
    /// Await all child work; do not wait for engine frames or dispatch to a blocked engine queue.
    /// </summary>
    protected abstract Task Mount(MountContext context);

    // Notifications are delivered in the order of the enabled state, even when threads race: each one reports
    // the state at the time it is delivered, and a change that was already reported is skipped.
    private readonly Lock _eventLock = new();
    private bool _notifiedMounted;

    // force: a refresh replaced the loaders without the enabled state ever being seen to change, but subscribers still need to hear of it.
    private void NotifyStateChanged(bool force = false)
    {
        lock (_eventLock)
        {
            var mounted = IsMounted;
            if (mounted == _notifiedMounted && !force)
                return;
            _notifiedMounted = mounted;
            _host?.RaiseStateChanged(this, mounted);
        }
    }

    private volatile MountState _state;
    private bool _mountSucceeded;
    private readonly Lock _resourcesLock = new();
    private readonly AsyncLocal<bool> _insideMount = new();
    private ResourceFolder? _rootFolder;
    private int _generation;
    private readonly Lock _preparationLock = new();
    private Task<bool>? _preparation;
    private int _preparationGeneration;
    private static readonly SemaphoreSlim PreparationSlots = new(2);
    private static readonly AsyncLocal<bool> InsidePreparation = new();

    /// <summary>
    /// Prepare this enabled mount's resource index on a worker. Concurrent callers share the work.
    /// Returns false if the mount is disabled, refreshed, or fails to index. Does not enable the mount.
    /// Await this before reading resources from UI; synchronous queries can still wait for indexing.
    /// </summary>
    public Task<bool> PrepareAsync()
    {
        if (_state == MountState.Loading && _insideMount.Value) return Task.FromResult(true);
        // Nested dependencies run on this worker, even if a separate request for them is queued.
        if (InsidePreparation.Value)
        {
            EnsureResources();
            return Task.FromResult(_state == MountState.Ready);
        }
        lock (_preparationLock)
        {
            if (_state is MountState.Ready or MountState.Disabled or MountState.Failed)
                return Task.FromResult(_state == MountState.Ready);

            var generation = Volatile.Read(ref _generation);
            if (_preparation is not null && _preparationGeneration == generation) return _preparation;
            _preparationGeneration = generation;
            return _preparation = Task.Run(() => PrepareResourcesAsync(generation));
        }
    }

    private async Task<bool> PrepareResourcesAsync(int generation)
    {
        await PreparationSlots.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureResources(generation);
            return generation == Volatile.Read(ref _generation) && _state == MountState.Ready;
        }
        finally
        {
            PreparationSlots.Release();
        }
    }

    internal void EnsureResources(int? generation = null)
    {
        WaitForRefresh();
        if (_state is MountState.Ready or MountState.Disabled or MountState.Failed) return;
        if (_state == MountState.Loading && _insideMount.Value) return;

        MountResourceLoader[]? failedEntries = null;
        lock (_resourcesLock)
        {
            if (_state != MountState.Pending || (generation.HasValue && generation != _generation)) return;

            _state = MountState.Loading;
            _mountSucceeded = false;
            _rootFolder = ResourceFolder.CreateRoot();
            lock (_entriesLock) _acceptingEntries = true;

            // The mount and its awaited child work can look up entries already registered.
            // Other callers, including shutdown, wait until the entire index is published.
            // A synchronous lookup can also start indexing. Run dependencies inline even
            // when all preparation slots are occupied, and preserve enclosing preparations.
            var context = new MountContext(this);
            var nested = InsidePreparation.Value;
            InsidePreparation.Value = true;
            _insideMount.Value = true;
            try
            {
                AsyncPump.RunSynchronously(() => Mount(context));
                if (_state == MountState.Loading)
                {
                    if (_mountSucceeded)
                    {
                        BuildFolders();
                        _state = MountState.Ready;
                    }
                    else
                    {
                        AddErrorInternal($"Couldn't index mount '{Ident}': it did not report success.");
                        failedEntries = ShutdownResources();
                    }
                }
            }
            catch (Exception e)
            {
                Log.Warning(e, $"Couldn't index mount '{Ident}'.");
                lock (_errors) _errors.Add($"Couldn't index mount '{Ident}': {e.Message}");
                failedEntries = ShutdownResources();
            }
            finally
            {
                context.Close();
                if (failedEntries is not null) _state = MountState.Failed;
                _insideMount.Value = false;
                InsidePreparation.Value = nested;
            }
        }

        if (failedEntries is not null) FinishShutdown(failedEntries);
    }

    private void BuildFolders()
    {
        lock (_entriesLock)
        {
            _rootFolder = ResourceFolder.BuildTree(_entries.Values.Where(x => x.Parent is null));
        }
    }

    internal void ShutdownInternal()
    {
        MountResourceLoader[] entries;
        lock (_resourcesLock)
        {
            if (!IsMounted) return;
            entries = ShutdownResources();
        }

        FinishShutdown(entries);
    }

    private MountResourceLoader[] ShutdownResources()
    {
        Interlocked.Increment(ref _generation);
        var wasIndexed = _state is MountState.Loading or MountState.Ready;
        // Under the lock, so a child resolved on another thread can't be published after this
        lock (_entriesLock)
        {
            _state = MountState.Disabled;
            _acceptingEntries = false;
        }

        if (wasIndexed)
        {
            try { Shutdown(); }
            catch (Exception e) { Log.Warning(e, $"Couldn't shut down mount '{Ident}'."); }
        }

        MountResourceLoader[] entries;
        lock (_entriesLock)
        {
            entries = _entries.Values.ToArray();
            _entries.Clear();
            _entriesByType.Clear();
        }

        _rootFolder = null;
        return entries;
    }

    private void FinishShutdown(MountResourceLoader[] entries, bool force = false)
    {
        // Loader teardown may wait for other resource queries; never hold the mount gate here.
        foreach (var entry in entries)
        {
            try { entry?.ShutdownInternal(); }
            catch (Exception e) { Log.Warning(e, $"Couldn't shut down resource '{entry?.Path}'."); }
        }
        NotifyStateChanged(force);
    }

    /// <summary>
    /// Release resources acquired by <see cref="Mount"/> when the mount is disabled, refreshed, removed, or fails to index.
    /// Called only if mounting began, including when it failed partway through.
    /// </summary>
    protected virtual void Shutdown()
    {
    }

    // Entries are keyed by path inside the mount (RelativePath). Guards the entries: registration, shutdown and publishing resolved children all take it
    private readonly Lock _entriesLock = new();
    private bool _acceptingEntries;
    private readonly Dictionary<string, MountResourceLoader> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ResourceType, List<MountResourceLoader>> _entriesByType = new();

    /// <summary>
    /// Paths longer than this are never looked up.
    /// </summary>
    private const int MaxPathLength = 1024;

    /// <summary>
    /// All of the resources in this game
    /// </summary>
    public IReadOnlyCollection<MountResourceLoader> Resources
    {
        get => ReadConsistent(mount =>
        {
            mount.EnsureResources();
            lock (mount._entriesLock) return mount._entries.Values.ToArray();
        });
    }

    /// <summary>The resources the query lists, ordered by path.</summary>
    public IEnumerable<MountResourceLoader> Find(MountResourceQuery query) =>
        Resources.Where(query.Matches).OrderBy(loader => loader.RelativePath, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Retrieves the resource loader associated with the specified path, if it exists. The path is relative to
    /// the mount, or the full <c>mount://ident/path</c>. Lookups ignore case.
    /// </summary>
    public MountResourceLoader? GetByPath(string path)
        => ReadConsistent(mount => mount.GetByPathCore(path));

    private MountResourceLoader? GetByPathCore(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > MaxPathLength)
            return default;

        EnsureResources();

        var key = path.AsSpan();
        // Accept our own full paths as well as paths relative to the mount.
        var ownPrefixLength = MountPaths.Prefix.Length + Ident.Length + 1;
        if (key.Length > ownPrefixLength
            && key.StartsWith(MountPaths.Prefix, StringComparison.OrdinalIgnoreCase)
            && key.Slice(MountPaths.Prefix.Length, Ident.Length).Equals(Ident, StringComparison.OrdinalIgnoreCase)
            && key[ownPrefixLength - 1] == '/')
        {
            key = key[ownPrefixLength..];
        }

        var split = key.Length;

        while (true)
        {
            MountResourceLoader? parent = null;

            lock (_entriesLock)
            {
                var lookup = _entries.GetAlternateLookup<ReadOnlySpan<char>>();

                if (split == key.Length && lookup.TryGetValue(key, out var entry))
                    return entry;

                if (_state != MountState.Ready)
                    return default;

                // Nothing is registered here, but a resource further up the path might derive one
                for (split = key[..split].LastIndexOf('/'); split > 0; split = key[..split].LastIndexOf('/'))
                {
                    if (lookup.TryGetValue(key[..split], out parent))
                        break;
                }
            }

            if (parent is null)
                return default;

            var name = key[(split + 1)..];
            if (!IsValidChildName(name))
                return default;

            // Outside the lock, a resolver may load or look up other resources of this mount
            var child = parent.ResolveChildInternal(name.ToString());
            if (child is not null)
                return PublishChild(child);
        }
    }

    /// <summary>Whether a resource exists at <paramref name="path"/>. See <see cref="GetByPath"/>.</summary>
    public bool Exists(string path) => GetByPath(path) is not null;

    /// <summary>
    /// A derived resource's name below its parent: no empty, "." or ".." segments and no backslashes,
    /// so it's registered at exactly the path it was asked for.
    /// </summary>
    private static bool IsValidChildName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty || name.Contains('\\'))
            return false;

        foreach (var range in name.Split('/'))
        {
            var segment = name[range];
            if (segment.IsEmpty || segment is "." || segment is "..")
                return false;
        }

        return true;
    }

    /// <summary>
    /// Register a resolved child, unless another thread got there first or the mount has gone away since.
    /// </summary>
    private MountResourceLoader? PublishChild(MountResourceLoader child)
    {
        MountResourceLoader? published;

        lock (_entriesLock)
        {
            if (_entries.TryGetValue(child.RelativePath, out published))
            {
                // Someone else published it first, ours is discarded below
            }
            else if (_state == MountState.Ready && _entries.TryGetValue(child.Parent!.RelativePath, out var parent) && ReferenceEquals(parent, child.Parent))
            {
                AddEntry(child);
                return child;
            }
        }

        child.ShutdownInternal();
        return published;
    }

    /// <summary>
    /// Retrieves all resource loaders of a type
    /// </summary>
    public IReadOnlyCollection<MountResourceLoader> GetAll(ResourceType type)
    {
        EnsureResources();
        lock (_entriesLock)
        {
            return _entriesByType.TryGetValue(type, out var entry) ? entry.ToArray() : [];
        }
    }

    /// <summary>The folder tree of this mount's resources. Null if the mount is not indexed (disabled or failed).</summary>
    public ResourceFolder? RootFolder
    {
        get
        {
            EnsureResources();
            return _rootFolder;
        }
    }

    internal void RegisterFileInternal(MountResourceLoader entry)
    {
        List<MountResourceLoader>? removed = null;

        lock (_entriesLock)
        {
            if (!_acceptingEntries)
            {
                // Mounting is over, this loader would outlive the mount
                removed = [entry];
            }
            else if (_entries.TryGetValue(entry.RelativePath, out var replaced))
            {
                if (ReferenceEquals(replaced, entry))
                    return;

                removed = [];
                RemoveEntryAndChildren(replaced, removed);
                AddEntry(entry);
            }
            else
            {
                AddEntry(entry);
            }
        }

        if (removed is null) return;

        foreach (var loader in removed)
        {
            loader.ShutdownInternal();
        }
    }

    private void AddEntry(MountResourceLoader entry)
    {
        _entries[entry.RelativePath] = entry;
        if (!_entriesByType.TryGetValue(entry.Type, out var list))
            _entriesByType[entry.Type] = list = new List<MountResourceLoader>();
        list.Add(entry);
    }

    /// <summary>
    /// Unregister a loader and every loader resolved from it, adding them to <paramref name="removed"/> to be shut down.
    /// </summary>
    private void RemoveEntryAndChildren(MountResourceLoader entry, List<MountResourceLoader> removed)
    {
        _entries.Remove(entry.RelativePath);
        if (_entriesByType.TryGetValue(entry.Type, out var list))
            list.Remove(entry);
        removed.Add(entry);

        foreach (var child in _entries.Values.Where(x => x.Parent == entry).ToArray())
        {
            RemoveEntryAndChildren(child, removed);
        }
    }

    /// <summary>
    /// Unmount and re-mount the source. Used during development to update the files.
    /// </summary>
    internal void RefreshInternal()
    {
        var host = _host;
        if (host is null) return;

        // If we're not mounted, just initialize again, mount might be installed now.
        if (IsMounted == false)
        {
            InitializeInternal(host);
            return;
        }

        // Shutdown, detection and enabling happen under the resource lock, with queries waiting for the end of it. The
        // loaders' teardown does not: it may wait for queries (see FinishShutdown).
        // Initialize is user code and runs under the lock: it must not wait for another thread that queries this mount.
        MountResourceLoader[]? old = null;
        var enabled = false;
        try
        {
            lock (_resourcesLock)
            {
                if (IsMounted)
                {
                    Volatile.Write(ref _refreshing, 1);
                    Interlocked.Increment(ref _refreshVersion);
                    try
                    {
                        old = ShutdownResources();
                        InitializeInternal(host);
                        enabled = MountCore();
                    }
                    finally
                    {
                        Interlocked.Increment(ref _refreshVersion);
                        Volatile.Write(ref _refreshing, 0);
                    }
                }
            }
        }
        finally
        {
            // Even when Initialize threw: the old loaders still have to be torn down, and subscribers told.
            if (old is not null) FinishShutdown(old, force: true);
            else if (enabled) NotifyStateChanged();
        }
    }
}
