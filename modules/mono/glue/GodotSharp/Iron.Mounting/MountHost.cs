// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Mounting/MountHost/MountHost.cs, Configuration.cs and ISteamIntegration.cs (replaced by
//   IInstallLocator) @ 41ce7be (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine:
//   - Public and thread safe, with the mounts.json load and save, the enabled policy and listeners added.
//   - No dedicated-server switch: a configured path always wins, whatever the process.
//   - Mount and Unmount are synchronous (enabling a mount never waited for anything).
//   - A mount of the same ident from a reloaded copy of the same assembly replaces the old one.

using System.Reflection;
using System.Runtime.Loader;

namespace Iron.Mounting;

/// <summary>
/// Holds all of the mounts and acts as a single access point. The Godot integration owns one, see <c>Mounts</c> in
/// GodotSharp; the library works without an engine, which is how it is tested.
/// </summary>
public sealed partial class MountHost : IDisposable
{
    private readonly MountLogger _log = new("MountingSystem");
    private readonly object _gate = new();
    private readonly Dictionary<string, BaseGameMount> _sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingMounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MountSettings> _settings = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IMountEvents> _listeners = new();

    /// <summary>
    /// Where installed games are found when a mount asks for a store app, after its mounts.json path. Null for none, as in the
    /// tests; the Godot integration sets <see cref="InstallLocators.Create()"/>.
    /// </summary>
    public IInstallLocator? InstallLocator { get; set; }

    /// <summary>
    /// Idents that are enabled when the player has not chosen. The Godot integration fills this from the
    /// <c>mounts/enabled</c> project setting.
    /// </summary>
    public HashSet<string> DefaultEnabled { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Enable every installed mount the player has not chosen about, whether or not it is in <see cref="DefaultEnabled"/>.
    /// This is what s&amp;box does. Off by default: a project lists the games it supports.
    /// </summary>
    public bool EnableInstalledByDefault { get; set; }

    /// <summary>
    /// A folder with one subfolder per mount ident, as the <c>Mounts/{ident}/</c> folders of an s&amp;box project:
    /// <c>{ident}/thumbs/</c> holds thumbnails the mount ships (<see cref="BaseGameMount.ThumbsFileSystem"/>) and
    /// <c>{ident}/ThirdPartyNotices.txt</c> the licence notices of the mount's third-party code and data
    /// (<see cref="BaseGameMount.ThirdPartyNotices"/>). The Godot integration points this at <c>res://mounts</c>.
    /// Read when a mount is initialized. Null for none.
    /// </summary>
    public string? ProjectDirectory { get; set; }

    /// <summary>The file <see cref="LoadSettings()"/> and <see cref="SaveSettings()"/> use. Null for none.</summary>
    public string? SettingsPath { get; set; }

    /// <summary>
    /// Called after a mount was enabled or disabled, including when first-use indexing fails. Runs on the thread
    /// that caused the change, outside the mount's locks.
    /// </summary>
    public event Action<BaseGameMount>? StateChanged;

    /// <summary>
    /// Called after mounts were added, replaced or removed, for example because an assembly loaded or unloaded (a UI that
    /// lists the mounts refreshes itself). Runs on the thread that caused the change, outside the host's locks.
    /// </summary>
    public event Action? MountsChanged;

    private void RaiseMountsChanged()
    {
        try { MountsChanged?.Invoke(); }
        catch (Exception e) { _log.Warning(e, "A MountsChanged handler threw."); }
    }

    /// <summary>Every mount's settings by ident, including mounts that are not loaded. Each mount holds on to its own entry.</summary>
    public IReadOnlyDictionary<string, MountSettings> Settings
    {
        get
        {
            lock (_gate) return new Dictionary<string, MountSettings>(_settings, StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>All loaded mounts, in no particular order.</summary>
    public IReadOnlyCollection<BaseGameMount> All
    {
        get
        {
            lock (_gate) return _sources.Values.ToArray();
        }
    }

    /// <summary>Stop watching and shut down every mount.</summary>
    public void Dispose()
    {
        BaseGameMount[] sources;
        lock (_gate)
        {
            sources = _sources.Values.ToArray();
            _sources.Clear();
            _pendingMounts.Clear();
        }

        foreach (var source in sources)
            source.ShutdownInternal();
    }

    /// <summary>Get a mount by its ident, or null.</summary>
    public BaseGameMount? Get(string ident)
    {
        lock (_gate) return _sources.GetValueOrDefault(ident);
    }

    /// <summary>The settings entry of an ident, created if there is none yet.</summary>
    public MountSettings GetSettings(string ident)
    {
        lock (_gate)
        {
            if (!_settings.TryGetValue(ident, out var settings))
                _settings[ident] = settings = new MountSettings();
            return settings;
        }
    }

    /// <summary>Be told when mounts are enabled and disabled. A listener's exception is logged, never thrown at the caller.</summary>
    public void AddListener(IMountEvents listener)
    {
        lock (_gate) _listeners.Add(listener);
    }

    /// <summary>Stop being told. See <see cref="AddListener"/>.</summary>
    public void RemoveListener(IMountEvents listener)
    {
        lock (_gate) _listeners.Remove(listener);
    }

    internal void RaiseStateChanged(BaseGameMount mount, bool mounted)
    {
        IMountEvents[] listeners;
        lock (_gate) listeners = _listeners.ToArray();

        try { StateChanged?.Invoke(mount); }
        catch (Exception e) { _log.Warning(e, $"A StateChanged handler for '{mount.Ident}' threw."); }

        foreach (var listener in listeners)
        {
            try
            {
                if (mounted)
                    listener.OnMountEnabled(mount);
                else
                    listener.OnMountDisabled(mount);
            }
            catch (Exception e)
            {
                _log.Warning(e, $"A mount listener for '{mount.Ident}' threw.");
            }
        }
    }

    /// <summary>
    /// Create the mount of <paramref name="targetType"/> and detect its game. Mounts that were enabled before their
    /// assembly was unloaded come back enabled. Failures are logged and skipped.
    /// </summary>
    public BaseGameMount? Register(Type targetType)
    {
        BaseGameMount mount;
        try
        {
            mount = (BaseGameMount)Activator.CreateInstance(targetType)!;
            var ident = mount.Ident;
            if (string.IsNullOrWhiteSpace(ident))
                throw new InvalidOperationException("Ident is empty.");
        }
        catch (Exception e)
        {
            _log.Error($"Failed to create {targetType.Name}: {e}");
            return null;
        }

        // Detection may block. Keep the prior generation visible until a replacement
        // has initialized successfully, and never expose a partially initialized mount.
        try
        {
            mount.Config = GetSettings(mount.Ident);
            mount.InitializeInternal(this);
        }
        catch (Exception e)
        {
            _log.Error($"Failed to initialize {targetType.Name}: {e}");
            return null;
        }

        BaseGameMount? replaced = null;
        string? clash = null;
        bool wasPending;
        lock (_gate)
        {
            if (_sources.TryGetValue(mount.Ident, out var existing))
            {
                var existingAssembly = existing.GetType().Assembly;
                // The one replacement is a hot reload: a copy of the assembly, same name, in a load context that gets unloaded, replacing one loaded the same way.
                // Anything else (a drop-in package, a second path) would silently take the mount over.
                if (existingAssembly != targetType.Assembly && existingAssembly.GetName().Name == targetType.Assembly.GetName().Name &&
                    AssemblyLoadContext.GetLoadContext(existingAssembly)?.IsCollectible == true && AssemblyLoadContext.GetLoadContext(targetType.Assembly)?.IsCollectible == true)
                {
                    replaced = existing;
                    _sources.Remove(mount.Ident);
                }
                else
                {
                    clash = $"Failed to initialize {targetType.Name}: a mount with ident '{mount.Ident}' already exists ({existing.GetType().FullName} from '{Describe(existingAssembly)}'), " +
                        $"and '{Describe(targetType.Assembly)}' is not a hot reload of that assembly.";
                }
            }

            wasPending = clash is null && _pendingMounts.Remove(mount.Ident);
            if (clash is null)
                _sources[mount.Ident] = mount;
        }

        // Logged outside the lock: the log captures a stack trace, which can load an assembly, and that wakes the
        // AssemblyLoad handler, which takes this lock on another thread.
        if (clash is not null)
        {
            _log.Error(clash);
            return null;
        }

        var wasMounted = replaced?.IsMounted ?? false;
        replaced?.ShutdownInternal();

        if (wasPending || wasMounted)
            mount.MountInternal();

        RaiseMountsChanged();
        return mount;
    }

    private static string Describe(Assembly assembly) => assembly.Location is { Length: > 0 } location ? location : assembly.FullName ?? "(in memory)";

    /// <summary>Register every <see cref="BaseGameMount"/> subclass declared in <paramref name="assembly"/>. Their game detection runs in parallel.</summary>
    public void RegisterTypes(Assembly assembly)
    {
        var types = FindMountTypes(assembly);
        if (types.Length == 0)
            return;

        if (types.Length == 1)
            Register(types[0]);
        else
            Parallel.ForEach(types, type => Register(type));

        lock (_gate) _pendingMounts.Clear();
    }

    /// <summary>The concrete mount types of an assembly that can be created: public, with a public parameterless constructor.</summary>
    public static Type[] FindMountTypes(Assembly assembly)
    {
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            types = e.Types.Where(t => t is not null).ToArray()!;
        }
        catch (Exception)
        {
            return [];
        }

        return types
            .Where(t => typeof(BaseGameMount).IsAssignableFrom(t) && !t.IsAbstract && !t.IsGenericTypeDefinition && t.GetConstructor(Type.EmptyTypes) is not null)
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Shut down and remove every mount declared in <paramref name="assembly"/>, for example because its load context
    /// unloads. Mounts that were enabled come back enabled when the next assembly registers them.
    /// </summary>
    public void UnregisterTypes(Assembly assembly)
    {
        KeyValuePair<string, BaseGameMount>[] declared;
        lock (_gate)
        {
            declared = _sources.Where(p => p.Value.GetType().Assembly == assembly).ToArray();
            foreach (var (ident, source) in declared)
            {
                if (source.IsMounted)
                    _pendingMounts.Add(ident);
                _sources.Remove(ident);
            }
        }

        foreach (var (_, source) in declared)
            source.ShutdownInternal();

        if (declared.Length > 0)
            RaiseMountsChanged();
    }

    /// <summary>
    /// Whether the mount is enabled: the player's choice in mounts.json, else <see cref="DefaultEnabled"/>, else
    /// <see cref="EnableInstalledByDefault"/>. Says nothing about being installed.
    /// </summary>
    public bool IsEnabled(BaseGameMount mount)
    {
        return mount.Config.Enabled ?? (EnableInstalledByDefault || DefaultEnabled.Contains(mount.Ident));
    }

    /// <summary>Mount everything that is installed, enabled and not mounted. A mount that failed to index is left alone; mount it by ident to retry.</summary>
    public void MountEnabled()
    {
        foreach (var source in All)
        {
            if (source.IsInstalled && !source.IsMounted && source.State != MountState.Failed && IsEnabled(source))
                source.MountInternal();
        }
    }

    /// <summary>Mount this asset source now. Returns false if there is no such mount or it is not installed.</summary>
    public bool Mount(string ident)
    {
        var source = Get(ident);
        if (source is null)
            return false;
        return source.IsMounted || source.MountInternal();
    }

    /// <summary>Unmount this asset source. Its resources are released.</summary>
    public void Unmount(string ident)
    {
        Get(ident)?.ShutdownInternal();
    }

    /// <summary>
    /// Record the player's choice and apply it: mount the game if enabled and installed, unmount it if disabled.
    /// Saves mounts.json when <see cref="SettingsPath"/> is set. Works for idents that are not loaded (yet).
    /// </summary>
    public void SetEnabled(string ident, bool enabled)
    {
        GetSettings(ident).Enabled = enabled;
        if (enabled)
            Mount(ident);
        else
            Unmount(ident);

        if (SettingsPath is not null)
            SaveSettings();
    }

    /// <summary>Set where a game is installed, for games that cannot be found any other way, and detect it again.</summary>
    public void SetPath(string ident, string? path)
    {
        GetSettings(ident).Path = string.IsNullOrWhiteSpace(path) ? null : path;
        Refresh(ident);

        if (SettingsPath is not null)
            SaveSettings();
    }

    /// <summary>Unmount and detect the game again, then mount it if it is enabled and installed. Use after files changed.</summary>
    public void Refresh(string ident)
    {
        var source = Get(ident);
        if (source is null)
            return;

        var wasMounted = source.IsMounted;
        source.RefreshInternal();

        if (!wasMounted && source.IsInstalled && IsEnabled(source))
            source.MountInternal();
    }

    /// <summary>Read <see cref="SettingsPath"/> into the settings. Does nothing if it is not set.</summary>
    public void LoadSettings()
    {
        if (SettingsPath is not null)
            LoadSettings(SettingsPath);
    }

    /// <summary>
    /// Read a mounts.json. Entries update the settings in place, since mounts hold their own entry, and entries the
    /// file does not mention are left as they are. Does not mount or unmount anything.
    /// </summary>
    public void LoadSettings(string path)
    {
        var loaded = MountSettingsFile.Load(path);
        foreach (var (ident, entry) in loaded)
        {
            var settings = GetSettings(ident);
            settings.Enabled = entry.Enabled;
            settings.Path = entry.Path;
        }
    }

    /// <summary>Write the settings to <see cref="SettingsPath"/>. Does nothing if it is not set.</summary>
    public void SaveSettings()
    {
        if (SettingsPath is not null)
            SaveSettings(SettingsPath);
    }

    /// <summary>Write the settings, including those of mounts that are not loaded, to a mounts.json.</summary>
    public void SaveSettings(string path)
    {
        KeyValuePair<string, MountSettings>[] entries;
        lock (_gate) entries = _settings.ToArray();
        MountSettingsFile.Save(path, entries);
    }
}
