#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Threading.Tasks;
using Godot;

namespace Iron.Mounting;

/// <summary>What a player sees about a mount, from <see cref="Mounts.GetStatus"/>.</summary>
public enum MountStatus
{
    /// <summary>The game was not found (or there is no such mount). Set its path.</summary>
    NotInstalled,

    /// <summary>The game is installed and the mount is not enabled.</summary>
    Installed,

    /// <summary>Enabled and indexing is running right now. A mount that is enabled and not used yet is already <see cref="Mounted"/>: it is indexed on first use.</summary>
    Mounting,

    /// <summary>Enabled and its resources are available.</summary>
    Mounted,

    /// <summary>Indexing failed; <see cref="BaseGameMount.Errors"/> says why. Enabling it again retries.</summary>
    Failed,
}

/// <summary>
/// Game content mounts: games the player owns, found on disk and made available as <c>mount://ident/path</c> resources.
/// This is the Godot side of <see cref="MountHost"/>. It finds the <see cref="BaseGameMount"/> subclasses of the game
/// and its add-ons, reads which are enabled from <c>user://mounts.json</c> and the <c>mounts/enabled</c> project
/// setting, mounts them, and serves their resources to <c>ResourceLoader</c>. It starts by itself when the game
/// assembly loads; call <see cref="Install"/> to do it earlier.
/// </summary>
/// <remarks>
/// <code>
/// Mounts.SetEnabled("rust", true);                                  // remembered in user://mounts.json
/// var texture = GD.Load&lt;Texture2D&gt;("mount://rust/textures/ui/logo.png");
/// byte[]? bytes = Mounts.ReadAllBytes("mount://rust/data/config.bin");
/// </code>
/// </remarks>
public static class Mounts
{
    /// <summary>Where the player's choices are saved.</summary>
    public const string SettingsFilePath = "user://mounts.json";

    /// <summary>
    /// Project setting: the idents of the mounts that are enabled until the player chooses otherwise
    /// (<c>PackedStringArray</c>, default empty).
    /// </summary>
    public const string EnabledSetting = "mounts/enabled";

    /// <summary>
    /// Project setting: enable every installed mount the player has not chosen about (<c>bool</c>, default false).
    /// </summary>
    public const string EnableInstalledByDefaultSetting = "mounts/enable_installed_by_default";

    /// <summary>
    /// Project setting (<c>true</c> by default): a <c>mount://</c> resource of a mount that is not installed or not enabled loads as a
    /// placeholder, with one warning naming the mount, when it is loaded through <c>ResourceLoader</c>. See <see cref="LoadOrFallback"/>.
    /// </summary>
    public const string MissingFallbackSetting = "mounts/missing_fallback";

    /// <summary>
    /// The project folder with one subfolder per mount ident: <c>res://mounts/{ident}/thumbs/</c> holds thumbnails a mount ships and
    /// <c>res://mounts/{ident}/ThirdPartyNotices.txt</c> its third-party notices (the <c>Mounts/{ident}/</c> folders of an s&amp;box project).
    /// It only exists where the project is a folder, as in the editor.
    /// </summary>
    public const string ProjectDirectory = "res://mounts";

    private static readonly MountLogger Log = new("MountingSystem");
    private static readonly object Gate = new();
    private static readonly HashSet<Assembly> Scanned = new();
    private static MountHost? _host;
    private static bool _watching;

    /// <summary>The host that owns the mounts. Starts the integration if it is not running.</summary>
    public static MountHost Host
    {
        get
        {
            Install();
            return _host!;
        }
    }

    /// <summary>
    /// Start the integration: read the project and player settings, find the mounts of every loaded assembly and of
    /// assemblies loaded later, and mount the enabled ones. Safe to call any number of times.
    /// </summary>
    public static void Install()
    {
        if (_host is not null)
            return;

        MountHost host;
        lock (Gate)
        {
            if (_host is not null)
                return;

            MountLogging.Sink = WriteLog;
            MountRuntime.ResultValidator = static result => result is not GodotObject godot || GodotObject.IsInstanceValid(godot);

            host = new MountHost { InstallLocator = InstallLocators.Create() };
            DefineProjectSettings();
            ReadProjectSettings(host);
            host.ProjectDirectory = ProjectSettings.GlobalizePath(ProjectDirectory);
            host.SettingsPath = ProjectSettings.GlobalizePath(SettingsFilePath);
            host.LoadSettings();
            _host = host;
        }

        if (!_watching)
        {
            _watching = true;
            AppDomain.CurrentDomain.AssemblyLoad += (_, args) => RegisterAssembly(args.LoadedAssembly);
        }

        foreach (var directory in DropInDirectories)
            host.LoadDropIns(directory);

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            RegisterAssemblyCore(host, assembly);
        host.MountEnabled();
    }

    /// <summary>
    /// The folders searched for drop-in mounts (<see cref="MountHost.LoadDropIns"/>), those that exist: <c>mounts/</c> in the project folder,
    /// next to the executable and in the user data folder (<c>user://mounts</c>). Each subfolder is one mount package. They are loaded at
    /// startup, so the folder must be filled before the game starts.
    /// </summary>
    public static IReadOnlyList<string> DropInDirectories => new[]
        {
            ProjectSettings.GlobalizePath(ProjectDirectory),
            System.IO.Path.Combine(System.IO.Path.GetDirectoryName(OS.GetExecutablePath()) ?? "", "mounts"),
            ProjectSettings.GlobalizePath("user://mounts"),
        }
        .Select(System.IO.Path.GetFullPath).Distinct().Where(System.IO.Directory.Exists).ToArray();

    /// <summary>Called by the runtime when the game assembly has loaded.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void OnGameAssemblyLoaded(Assembly assembly)
    {
        Install();
        RegisterAssembly(assembly);
        MountCommandLineRunner.Run();
    }

    /// <summary>
    /// Register the mounts declared in <paramref name="assembly"/> and mount the enabled ones. Assemblies are picked up
    /// when they load; call this for one that is loaded some other way. Once per assembly.
    /// </summary>
    public static void RegisterAssembly(Assembly assembly)
    {
        var host = _host;
        if (host is null)
            return; // Install scans every loaded assembly

        RegisterAssemblyCore(host, assembly);
        host.MountEnabled();
    }

    private static void RegisterAssemblyCore(MountHost host, Assembly assembly)
    {
        if (assembly.IsDynamic || ReferenceEquals(assembly, typeof(BaseGameMount).Assembly))
            return;

        try
        {
            if (!assembly.GetReferencedAssemblies().Any(name => name.Name == "Iron.Mounting"))
                return;
        }
        catch (Exception)
        {
            return;
        }

        lock (Gate)
        {
            if (!Scanned.Add(assembly))
                return;
        }

        host.RegisterTypes(assembly);

        var context = AssemblyLoadContext.GetLoadContext(assembly);
        if (context is { IsCollectible: true })
        {
            context.Unloading += _ =>
            {
                host.UnregisterTypes(assembly);
                lock (Gate)
                    Scanned.Remove(assembly);
            };
        }
    }

    /// <summary>All mounts found, installed or not.</summary>
    public static IReadOnlyCollection<BaseGameMount> All => Host.All;

    /// <summary>The mount with this ident, or null.</summary>
    public static BaseGameMount? Get(string ident) => Host.Get(ident);

    /// <summary>Whether the mount is enabled: the player's choice, else the project's default. Says nothing about being installed.</summary>
    public static bool IsEnabled(string ident) => Host.Get(ident) is { } mount ? Host.IsEnabled(mount) : Host.GetSettings(ident).Enabled ?? false;

    /// <summary>
    /// The player's choice for a mount: mounts it (if it is installed) or unmounts it, and saves it to
    /// <c>user://mounts.json</c>. It works for idents that are not loaded yet.
    /// </summary>
    public static void SetEnabled(string ident, bool enabled) => Host.SetEnabled(ident, enabled);

    /// <summary>
    /// The third-party notices a mount declares: the licences of the code and data it includes, from <see cref="BaseGameMount.ThirdPartyNotices"/>
    /// (by default the <c>ThirdPartyNotices.txt</c> in the mount's folder of <see cref="ProjectDirectory"/>). Null if it has none or there is no such mount.
    /// </summary>
    public static string? GetThirdPartyNotices(string ident) => Host.Get(ident) is { } mount ? GetThirdPartyNotices(mount) : null;

    /// <inheritdoc cref="GetThirdPartyNotices(string)" />
    public static string? GetThirdPartyNotices(BaseGameMount mount)
    {
        try
        {
            return mount.ThirdPartyNotices is { Length: > 0 } notices ? notices : null;
        }
        catch (Exception e)
        {
            Log.Warning(e, $"Couldn't read the third-party notices of '{mount.Ident}'.");
            return null;
        }
    }

    /// <summary>Where the player said the game is installed (<see cref="SetPath"/>), or null when it is found by itself.</summary>
    public static string? GetPath(string ident) => Host.GetSettings(ident).Path;

    /// <summary>What to tell the player about a mount: found or not, mounted, failed. See <see cref="MountStatus"/>.</summary>
    public static MountStatus GetStatus(string ident) => Host.Get(ident) is not { } mount ? MountStatus.NotInstalled : mount.State switch
    {
        MountState.Failed => MountStatus.Failed,
        MountState.Loading => MountStatus.Mounting,
        _ when mount.IsMounted => MountStatus.Mounted,
        _ when !mount.IsInstalled => MountStatus.NotInstalled,
        _ => MountStatus.Installed,
    };

    /// <summary>Tell a mount where its game is installed, for games that cannot be found any other way. Saved to <c>user://mounts.json</c>.</summary>
    public static void SetPath(string ident, string? path) => Host.SetPath(ident, path);

    /// <summary>Detect the game again and re-index it if it is mounted. Use after files changed.</summary>
    public static void Refresh(string ident) => Host.Refresh(ident);

    /// <summary>Read <c>user://mounts.json</c> and the project settings again, and mount what is enabled now. It does not unmount.</summary>
    public static void Reload()
    {
        var host = Host;
        ReadProjectSettings(host);
        host.LoadSettings();
        host.MountEnabled();
    }

    /// <summary>Raised after a mount was enabled or disabled, including when its first-use indexing fails. May run on any thread.</summary>
    public static event Action<BaseGameMount>? StateChanged
    {
        add => Host.StateChanged += value;
        remove => Host.StateChanged -= value;
    }

    /// <summary>Raised after mounts were added, replaced or removed (an assembly loaded or unloaded). May run on any thread.</summary>
    public static event Action? MountsChanged
    {
        add => Host.MountsChanged += value;
        remove => Host.MountsChanged -= value;
    }

    /// <summary>Be told when mounts are enabled and disabled.</summary>
    public static void AddListener(IMountEvents listener) => Host.AddListener(listener);

    /// <summary>Stop being told.</summary>
    public static void RemoveListener(IMountEvents listener) => Host.RemoveListener(listener);

    /// <summary>The resource loader at a <c>mount://ident/path</c>, or null if there is none or the mount is not enabled.</summary>
    public static MountResourceLoader? GetLoader(string path)
    {
        if (!MountPaths.TryParse(path, out var ident, out var relative))
            return null;

        var mount = Host.Get(ident);
        return mount?.ReadConsistent(m => m.IsMounted ? m.GetByPath(relative) : null);
    }

    /// <summary>True when <paramref name="path"/> is a <c>mount://</c> path.</summary>
    public static bool IsMountPath(string? path) => MountPaths.IsMountPath(path);

    /// <summary>Whether a <c>mount://</c> resource exists. Indexes the mount on first use.</summary>
    public static bool Exists(string path) => GetLoader(path) is not null;

    /// <summary>
    /// Load a <c>mount://</c> resource as a Godot resource. This is what <c>ResourceLoader.Load</c> does for these paths:
    /// resources a mount builds pass through, image bytes become an <see cref="ImageTexture"/>, WAV, Ogg Vorbis and MP3
    /// bytes become an audio stream, and anything else a plain <see cref="Resource"/> with the data in its metadata
    /// (<c>bytes</c> or <c>text</c>). Null with <paramref name="error"/> set if it cannot be loaded. Blocks until loaded.
    /// </summary>
    public static Resource? Load(string path, out Error error)
    {
        var loader = GetLoader(path);
        if (loader is null)
        {
            error = Error.FileNotFound;
            return null;
        }

        // Loading twice gives the same resource while it is alive (s&box: one resource per mount resource).
        if (MountResourceCache.GetCached(loader) is { } cached)
        {
            error = Error.Ok;
            return cached;
        }

        var result = LoadResult(loader);
        var resource = MountResourceConverter.Convert(loader, result, out error);
        if (resource is null)
            return null;

        // The mount was disabled or refreshed while this loaded (a threaded ResourceLoader request): the caller would
        // cache the resource under a path that no longer exists, so it fails like a load after the disable would.
        if (loader.IsShutdown)
        {
            error = Error.Unavailable;
            return null;
        }

        // Disabling or refreshing the mount takes what it made out of ResourceLoader's cache.
        return MountResourceCache.Track(loader, resource);
    }

    /// <summary>
    /// <see cref="Load(string, out Error)"/>, or when the resource's mount is not installed or not enabled and the project setting
    /// <see cref="MissingFallbackSetting"/> is on, a placeholder so that the scene using it still loads: a checkerboard texture or
    /// material, an empty mesh in a scene, silent audio, an empty animation, or a plain <see cref="Resource"/>. One warning names the
    /// mount. This is what <c>ResourceLoader.Load</c> does for these paths. The placeholder has the <c>missing_mount</c> metadata
    /// holding the mount's ident and is replaced by the real resource when the mount is enabled and the path is loaded again.
    /// </summary>
    public static Resource? LoadOrFallback(string path, out Error error)
    {
        // A load that starts with the mount enabled and fails (it was disabled meanwhile) fails: it is not a missing game.
        if (GetLoader(path) is not null)
            return Load(path, out error);

        error = Error.FileNotFound;
        if (MountFallbacks.TryCreate(path) is not { } fallback)
            return null;

        error = Error.Ok;
        return fallback;
    }

    /// <summary>Load a <c>mount://</c> resource as a Godot resource, or null. See <see cref="Load(string, out Error)"/>.</summary>
    public static T? Load<T>(string path) where T : Resource => Load(path, out _) as T;

    /// <summary>Information about every mount found, installed or not: ident, title, installed, mounted, state.</summary>
    public static MountInfo[] GetInfo() => Host.All.Select(mount => new MountInfo(mount)).ToArray();

    /// <summary>
    /// Metadata of a <c>mount://</c> resource: its name, title, type and flags. Null if the mount or the resource does not
    /// exist. Indexes the mount on first use.
    /// </summary>
    public static MountResourceInfo? GetMetadata(string path)
    {
        if (!MountPaths.TryParse(path, out var ident, out var relative))
            return null;

        var mount = Host.Get(ident);
        if (mount is null)
        {
            Log.Warning($"Couldn't find source \"{ident}\"");
            return null;
        }

        var loader = mount.GetByPath(relative);
        if (loader is null)
        {
            Log.Warning($"Couldn't find file \"{path}\" in {mount.Ident}");
            return null;
        }
        return new MountResourceInfo(loader);
    }

    /// <summary>
    /// The resources of a mount that a query lists, ordered by path: filter by name, tag (<c>tag:prop</c>), flag and type, with
    /// developer-only resources left out unless <see cref="MountResourceQuery.IncludeDeveloperOnly"/> is set. Indexes the mount
    /// on first use. Empty if there is no such mount or it is not mounted.
    /// </summary>
    public static MountResourceInfo[] Find(string ident, MountResourceQuery query) =>
        Host.Get(ident) is { IsMounted: true } mount ? mount.Find(query).Select(loader => new MountResourceInfo(loader)).ToArray() : [];

    /// <summary>
    /// Mount a game now, if it can be: enables it for this run without remembering the choice, and waits for its resources
    /// to be indexed. Returns null if there is no such mount, it failed, or it did not index; returns the mount unmounted if
    /// it is not installed.
    /// </summary>
    public static async Task<BaseGameMount?> MountAsync(string ident)
    {
        var mount = Host.Get(ident);
        if (mount is null || mount.State == MountState.Failed)
            return null;
        if (!mount.IsInstalled)
            return mount;

        SetMounted(ident, true);
        if (!await mount.PrepareAsync().ConfigureAwait(false) || !mount.IsMounted)
            return null;
        return mount;
    }

    /// <summary>
    /// Mount or unmount a game. With <paramref name="savePreference"/> false, which is s&amp;box's default, the player's choice in
    /// <c>mounts.json</c> is left alone: this is for tools and one-off use (see <see cref="SetEnabled"/> for the player's
    /// choice). A mount that is installed and enabled by the settings is mounted again by the next <see cref="Reload"/>.
    /// </summary>
    public static void SetMounted(string ident, bool mounted, bool savePreference = false)
    {
        if (savePreference)
        {
            SetEnabled(ident, mounted);
            return;
        }

        if (mounted)
            Host.Mount(ident);
        else
            Host.Unmount(ident);
    }

    /// <summary>The Godot class a <c>mount://</c> resource is, or an empty string if there is none.</summary>
    public static string GetResourceType(string path) => GetLoader(path) is { } loader ? MountResourceConverter.GetClassName(loader.Type) : "";

    /// <summary>
    /// The bytes of a <c>mount://</c> file: its bytes if the mount loads bytes, its UTF-8 text if it loads text.
    /// Null if there is no such file, or what it loads is not data. Blocks until loaded.
    /// </summary>
    public static byte[]? ReadAllBytes(string path)
    {
        var loader = GetLoader(path);
        return loader is null ? null : ToBytes(LoadResult(loader));
    }

    /// <summary>Like <see cref="ReadAllBytes"/>, without blocking the caller.</summary>
    public static async Task<byte[]?> ReadAllBytesAsync(string path)
    {
        var loader = await Task.Run(() => GetLoader(path)).ConfigureAwait(false);
        return loader is null ? null : ToBytes(await loader.GetOrCreate().ConfigureAwait(false));
    }

    /// <summary>The UTF-8 text of a <c>mount://</c> file, or null. See <see cref="ReadAllBytes"/>.</summary>
    public static string? ReadAllText(string path)
    {
        var loader = GetLoader(path);
        if (loader is null)
            return null;

        var result = LoadResult(loader);
        return result as string ?? (ToBytes(result) is { } bytes ? new UTF8Encoding(false).GetString(bytes) : null);
    }

    private static byte[]? ToBytes(object? result)
    {
        if (result is string text)
            return new UTF8Encoding(false).GetBytes(text);
        return MountResourceConverter.TryGetBytes(result, out var bytes) ? bytes : null;
    }

    /// <summary>
    /// Run a loader on the thread pool and wait for it. A mount's loader may await without
    /// <c>ConfigureAwait(false)</c>, which on the main thread would wait for the main thread forever. While it waits, the main
    /// thread runs the engine work the loader asks for (see <see cref="MountMainThread"/>).
    /// </summary>
    private static object? LoadResult(MountResourceLoader loader) => MountMainThread.Wait(Task.Run(() => loader.GetOrCreate()));

    private static void WriteLog(MountLogLevel level, string source, string message)
    {
        switch (level)
        {
            case MountLogLevel.Warning:
                GD.PushWarning($"[{source}] {message}");
                break;
            case MountLogLevel.Error:
                GD.PushError($"[{source}] {message}");
                break;
            default:
                GD.Print($"[{source}] {message}");
                break;
        }
    }

    private static void DefineProjectSettings()
    {
        DefineSetting(EnabledSetting, Array.Empty<string>(), Variant.Type.PackedStringArray);
        DefineSetting(EnableInstalledByDefaultSetting, false, Variant.Type.Bool);
        DefineSetting(MissingFallbackSetting, true, Variant.Type.Bool);
    }

    private static void DefineSetting(string name, Variant initial, Variant.Type type)
    {
        if (!ProjectSettings.HasSetting(name))
            ProjectSettings.SetSetting(name, initial);
        ProjectSettings.SetInitialValue(name, initial);
        ProjectSettings.AddPropertyInfo(new Godot.Collections.Dictionary
        {
            { "name", name },
            { "type", (int)type },
        });
        ProjectSettings.SetAsBasic(name, true);
    }

    private static void ReadProjectSettings(MountHost host)
    {
        host.DefaultEnabled.Clear();
        foreach (var ident in ProjectSettings.GetSetting(EnabledSetting, Array.Empty<string>()).AsStringArray())
        {
            if (!string.IsNullOrWhiteSpace(ident))
                host.DefaultEnabled.Add(ident.Trim());
        }
        host.EnableInstalledByDefault = ProjectSettings.GetSetting(EnableInstalledByDefaultSetting, false).AsBool();
    }
}
