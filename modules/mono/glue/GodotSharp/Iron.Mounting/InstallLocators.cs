// Written for Iron Engine, to fill the place of s&box's ISteamIntegration (engine/Sandbox.Mounting/MountHost/ISteamIntegration.cs
// @ d8a8c6c, sbox-public-mounting in misc/iron/dependencies.json): find a store app's install directory without the store's client,
// from the files the stores leave on disk. Steam: libraryfolders.vdf and appmanifest_<appid>.acf. GOG: the goggame-<id>.info a GOG
// install holds (and the Windows registry key GOG's installer writes). Epic: the launcher's *.item manifests, and legendary's installed.json.

using System.Runtime.InteropServices;
using System.Text.Json;

namespace Iron.Mounting;

/// <summary>Where the stores keep their files on this machine. <see cref="Current"/> reads the real one; tests build their own.</summary>
/// <param name="Os">The operating system, <see cref="OSPlatform.Linux"/>, <see cref="OSPlatform.OSX"/> or <see cref="OSPlatform.Windows"/>.</param>
/// <param name="Home">The user's home directory.</param>
/// <param name="ProgramFilesX86">Windows: the 32-bit Program Files directory, or null.</param>
/// <param name="ProgramFiles">Windows: the Program Files directory, or null.</param>
/// <param name="ProgramData">Windows: the ProgramData directory, or null.</param>
/// <param name="SteamPath">Windows: the Steam directory from the registry (<c>HKCU\Software\Valve\Steam\SteamPath</c>), or null.</param>
public sealed record InstallEnvironment(OSPlatform Os, string Home, string? ProgramFilesX86 = null, string? ProgramFiles = null, string? ProgramData = null, string? SteamPath = null)
{
    /// <summary>The machine this process runs on.</summary>
    public static InstallEnvironment Current
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (OperatingSystem.IsWindows())
            {
                return new InstallEnvironment(OSPlatform.Windows, home,
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    WindowsRegistry.Read(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"));
            }
            return new InstallEnvironment(OperatingSystem.IsMacOS() ? OSPlatform.OSX : OSPlatform.Linux, home);
        }
    }
}

/// <summary>Reads a registry value; only called on Windows.</summary>
internal static class WindowsRegistry
{
    public static string? Read(string key, string name)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try
        {
            return Microsoft.Win32.Registry.GetValue(key, name, null) as string;
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Builds the locators Iron uses by default.</summary>
public static class InstallLocators
{
    /// <summary>Steam, GOG and Epic for this machine, asked in that order.</summary>
    public static IInstallLocator Create() => Create(InstallEnvironment.Current);

    /// <inheritdoc cref="Create()"/>
    public static IInstallLocator Create(InstallEnvironment environment) =>
        new CompositeInstallLocator(new SteamInstallLocator(environment), new GogInstallLocator(environment), new EpicInstallLocator(environment));

    internal static string? ExistingDirectory(string? path) => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path) ? path : null;

    internal static IEnumerable<string> Combine(string? root, params string[] relative) =>
        string.IsNullOrWhiteSpace(root) ? [] : [System.IO.Path.Combine(root, System.IO.Path.Combine(relative))];
}

/// <summary>Asks several locators in order and returns the first answer.</summary>
public sealed class CompositeInstallLocator(params IInstallLocator[] locators) : IInstallLocator
{
    /// <inheritdoc />
    public string? FindInstallPath(InstallStore store, string appId)
    {
        foreach (var locator in locators)
        {
            if (locator.FindInstallPath(store, appId) is { } path)
                return path;
        }
        return null;
    }
}

/// <summary>
/// Steam: every library listed in <c>steamapps/libraryfolders.vdf</c> of a Steam directory (and the Steam directory itself) is searched
/// for <c>steamapps/appmanifest_&lt;appid&gt;.acf</c>, and the app is at <c>steamapps/common/&lt;installdir&gt;</c>. Needs no Steam client.
/// </summary>
public sealed class SteamInstallLocator : IInstallLocator
{
    private readonly string[] _roots;

    /// <summary>Search the Steam directories <paramref name="steamRoots"/>.</summary>
    public SteamInstallLocator(IEnumerable<string> steamRoots) => _roots = steamRoots.ToArray();

    /// <summary>Search the default Steam directories of <paramref name="environment"/>, native, Flatpak and Snap included.</summary>
    public SteamInstallLocator(InstallEnvironment environment) : this(DefaultRoots(environment))
    {
    }

    /// <summary>The Steam directories to look in, in order. They need not exist.</summary>
    public static IReadOnlyList<string> DefaultRoots(InstallEnvironment environment)
    {
        var home = environment.Home;
        if (environment.Os == OSPlatform.Windows)
        {
            return [.. InstallLocators.Combine(environment.SteamPath), .. InstallLocators.Combine(environment.ProgramFilesX86, "Steam"), .. InstallLocators.Combine(environment.ProgramFiles, "Steam")];
        }
        if (environment.Os == OSPlatform.OSX)
            return [home.TrimEnd('/', '\\') + "/Library/Application Support/Steam"];

        return
        [
            Path.Combine(home, ".local", "share", "Steam"),
            Path.Combine(home, ".steam", "steam"),
            Path.Combine(home, ".steam", "root"),
            Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"),
            Path.Combine(home, "snap", "steam", "common", ".local", "share", "Steam"),
        ];
    }

    /// <summary>Every Steam library found: the Steam directories that exist and the ones their <c>libraryfolders.vdf</c> lists.</summary>
    public IReadOnlyList<string> GetLibraries()
    {
        var libraries = new List<string>();
        foreach (var root in _roots)
        {
            if (!Directory.Exists(root))
                continue;

            AddLibrary(libraries, root);
            var folders = Vdf.ParseFile(Path.Combine(root, "steamapps", "libraryfolders.vdf"))?["libraryfolders"];
            if (folders is null)
                continue;

            foreach (var (_, entry) in folders.Children)
            {
                // Current Steam: "0" { "path" "..." ... }. Old Steam: "1" "D:\\SteamLibrary".
                if ((entry.Value ?? entry.GetString("path")) is { Length: > 0 } path)
                    AddLibrary(libraries, path);
            }
        }
        return libraries;
    }

    private static void AddLibrary(List<string> libraries, string path)
    {
        if (!Directory.Exists(path))
            return;

        var full = Path.GetFullPath(path);
        if (!libraries.Contains(full, StringComparer.Ordinal))
            libraries.Add(full);
    }

    /// <inheritdoc />
    public string? FindInstallPath(InstallStore store, string appId)
    {
        if (store != InstallStore.Steam || !long.TryParse(appId, out var id) || id <= 0)
            return null;

        foreach (var library in GetLibraries())
        {
            var steamapps = Path.Combine(library, "steamapps");
            var manifest = Vdf.ParseFile(Path.Combine(steamapps, $"appmanifest_{id}.acf"))?["AppState"];
            if (manifest?.GetString("installdir") is not { Length: > 0 } installDir || installDir.Contains("..") || Path.IsPathRooted(installDir))
                continue;

            if (InstallLocators.ExistingDirectory(Path.Combine(steamapps, "common", installDir)) is { } path)
                return path;
        }
        return null;
    }
}

/// <summary>
/// GOG: a GOG install holds <c>goggame-&lt;id&gt;.info</c> in its directory. Every directory one level below the library folders
/// (GOG Galaxy's <c>Games</c> folder, <c>GOG Games</c>, Heroic's <c>Games/Heroic</c>) is searched for it. On Windows the installer's registry key
/// <c>HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\&lt;id&gt;</c> is asked first. GOG Galaxy's own database is not read.
/// </summary>
public sealed class GogInstallLocator : IInstallLocator
{
    private readonly string[] _libraries;

    /// <summary>Search below the folders <paramref name="libraries"/>.</summary>
    public GogInstallLocator(IEnumerable<string> libraries) => _libraries = libraries.ToArray();

    /// <summary>Search the default GOG library folders of <paramref name="environment"/>.</summary>
    public GogInstallLocator(InstallEnvironment environment) : this(DefaultLibraries(environment))
    {
    }

    /// <summary>The folders GOG games are installed below by default, in order. They need not exist.</summary>
    public static IReadOnlyList<string> DefaultLibraries(InstallEnvironment environment)
    {
        if (environment.Os == OSPlatform.Windows)
        {
            return
            [
                .. InstallLocators.Combine(environment.ProgramFilesX86, "GOG Galaxy", "Games"),
                .. InstallLocators.Combine(environment.ProgramFiles, "GOG Galaxy", "Games"),
                .. InstallLocators.Combine(environment.ProgramFilesX86, "GOG Games"),
                Path.Combine(Path.GetPathRoot(environment.Home) ?? "C:\\", "GOG Games"),
            ];
        }

        return [Path.Combine(environment.Home, "GOG Games"), Path.Combine(environment.Home, "Games", "Heroic")];
    }

    /// <inheritdoc />
    public string? FindInstallPath(InstallStore store, string appId)
    {
        if (store != InstallStore.Gog || !long.TryParse(appId, out var id) || id <= 0)
            return null;

        if (InstallLocators.ExistingDirectory(WindowsRegistry.Read($@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\GOG.com\Games\{id}", "path")) is { } registered)
            return registered;

        var info = $"goggame-{id}.info";
        foreach (var library in _libraries)
        {
            if (!Directory.Exists(library))
                continue;

            if (File.Exists(Path.Combine(library, info)))
                return library;

            IEnumerable<string> games;
            try
            {
                games = Directory.EnumerateDirectories(library).OrderBy(p => p, StringComparer.Ordinal).ToArray();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var game in games)
            {
                if (File.Exists(Path.Combine(game, info)))
                    return game;
            }
        }
        return null;
    }
}

/// <summary>
/// Epic Games: the launcher writes one <c>*.item</c> JSON manifest per install (<c>AppName</c>, <c>CatalogItemId</c>,
/// <c>InstallLocation</c>) to its <c>Manifests</c> folder, and legendary (the command-line launcher Heroic uses on Linux) keeps an
/// <c>installed.json</c> of <c>install_path</c> by app name. The app id is an <c>AppName</c> or a <c>CatalogItemId</c>, case-insensitive.
/// </summary>
public sealed class EpicInstallLocator : IInstallLocator
{
    private readonly string[] _manifestFolders;
    private readonly string[] _legendaryFiles;

    /// <summary>Read the <c>*.item</c> files of <paramref name="manifestFolders"/> and the legendary <paramref name="legendaryFiles"/>.</summary>
    public EpicInstallLocator(IEnumerable<string> manifestFolders, IEnumerable<string> legendaryFiles)
    {
        _manifestFolders = manifestFolders.ToArray();
        _legendaryFiles = legendaryFiles.ToArray();
    }

    /// <summary>Read the default manifest locations of <paramref name="environment"/>.</summary>
    public EpicInstallLocator(InstallEnvironment environment) : this(DefaultManifestFolders(environment), DefaultLegendaryFiles(environment))
    {
    }

    /// <summary>The launcher's manifest folders, in order. They need not exist.</summary>
    public static IReadOnlyList<string> DefaultManifestFolders(InstallEnvironment environment)
    {
        if (environment.Os == OSPlatform.Windows)
            return [.. InstallLocators.Combine(environment.ProgramData, "Epic", "EpicGamesLauncher", "Data", "Manifests")];
        if (environment.Os == OSPlatform.OSX)
            return [Path.Combine(environment.Home, "Library", "Application Support", "Epic", "EpicGamesLauncher", "Data", "Manifests")];
        return [];
    }

    /// <summary>The legendary and Heroic install lists, in order. They need not exist.</summary>
    public static IReadOnlyList<string> DefaultLegendaryFiles(InstallEnvironment environment) =>
        environment.Os == OSPlatform.Windows
            ? []
            :
            [
                Path.Combine(environment.Home, ".config", "legendary", "installed.json"),
                Path.Combine(environment.Home, ".config", "heroic", "legendaryConfig", "legendary", "installed.json"),
            ];

    /// <inheritdoc />
    public string? FindInstallPath(InstallStore store, string appId)
    {
        if (store != InstallStore.Epic || string.IsNullOrWhiteSpace(appId))
            return null;

        foreach (var folder in _manifestFolders)
        {
            if (!Directory.Exists(folder))
                continue;

            foreach (var file in Directory.EnumerateFiles(folder, "*.item").OrderBy(p => p, StringComparer.Ordinal))
            {
                if (ReadJson(file) is not { } document)
                    continue;

                using (document)
                {
                    var root = document.RootElement;
                    if ((Matches(root, "AppName", appId) || Matches(root, "CatalogItemId", appId)) && GetString(root, "InstallLocation") is { } location
                        && InstallLocators.ExistingDirectory(location) is { } path)
                        return path;
                }
            }
        }

        foreach (var file in _legendaryFiles)
        {
            if (ReadJson(file) is not { } document)
                continue;

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    continue;

                foreach (var game in document.RootElement.EnumerateObject())
                {
                    if (game.Name.Equals(appId, StringComparison.OrdinalIgnoreCase) && game.Value.ValueKind == JsonValueKind.Object
                        && InstallLocators.ExistingDirectory(GetString(game.Value, "install_path")) is { } path)
                        return path;
                }
            }
        }
        return null;
    }

    private static bool Matches(JsonElement element, string property, string appId) => GetString(element, property)?.Equals(appId, StringComparison.OrdinalIgnoreCase) == true;

    private static string? GetString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static JsonDocument? ReadJson(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return JsonDocument.Parse(stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null; // not there, or half written by the launcher
        }
    }
}
