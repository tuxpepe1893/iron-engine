// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Mounting/MountedGame/InitializeContext.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: no Steam client. A mount finds its game through the path in its mounts.json entry, which wins, or
// through MountHost.InstallLocator, which reads the install manifests of Steam, GOG and Epic. IsDlcInstalled is gone (it was a Steam query).

namespace Iron.Mounting;

/// <summary>What <see cref="BaseGameMount"/> gives a mount to detect its game.</summary>
public readonly ref struct InitializeContext
{
    private readonly MountHost _host;
    private readonly BaseGameMount _mount;

    internal InitializeContext(MountHost host, BaseGameMount mount)
    {
        _host = host;
        _mount = mount;
    }

    /// <summary>Record a problem found while detecting the game. It is kept in <see cref="BaseGameMount.Errors"/>.</summary>
    public void AddError(string message) => _mount.AddErrorInternal(message);

    /// <summary>
    /// The install directory from this mount's mounts.json entry, if it is set and exists. Null otherwise. This is
    /// how a dedicated server, or a game outside every library, tells the mount where its game is.
    /// </summary>
    private string? ConfiguredPath
    {
        get
        {
            var path = _mount.Config.Path;
            if (string.IsNullOrWhiteSpace(path))
                return null;

            return Directory.Exists(path) ? path : null;
        }
    }

    /// <summary>Whether the Steam app is installed: a configured path that exists, or the locator knows it.</summary>
    public bool IsAppInstalled(long appId) => IsAppInstalled(InstallStore.Steam, appId.ToString());

    /// <summary>Whether the app of a store is installed: a configured path that exists, or the locator knows it.</summary>
    public bool IsAppInstalled(InstallStore store, string appId) => ConfiguredPath is not null || FindInstalled(store, appId) is not null;

    /// <summary>
    /// If this Steam app is installed, a read-only virtual filesystem rooted at its install directory. Null if it is not.
    /// The mount only ever knows the app id: it never sees or handles a real disk path.
    /// </summary>
    public MountFileSystem? GetFileSystem(long appId) => GetFileSystem(InstallStore.Steam, appId.ToString());

    /// <summary>
    /// Like <see cref="GetFileSystem(long)"/> for an app of any store: a GOG product id or an Epic app name. A mount that
    /// is sold on several stores tries each in turn.
    /// </summary>
    public MountFileSystem? GetFileSystem(InstallStore store, string appId) =>
        (ConfiguredPath ?? FindInstalled(store, appId)) is { } path ? new MountFileSystem(path) : null;

    private string? FindInstalled(InstallStore store, string appId) =>
        _host.InstallLocator?.FindInstallPath(store, appId) is { } path && Directory.Exists(path) ? path : null;

    /// <summary>
    /// A read-only filesystem rooted at the install directory from this mount's mounts.json entry. Null if it is not
    /// set or does not exist. For a mount that has no store app.
    /// </summary>
    public MountFileSystem? GetFileSystem() => ConfiguredPath is { } path ? new MountFileSystem(path) : null;

    /// <summary>
    /// A read-only filesystem rooted at <paramref name="directory"/>, for a mount that probes known locations itself.
    /// Null if the directory does not exist.
    /// </summary>
    public MountFileSystem? GetFileSystem(string directory) => Directory.Exists(directory) ? new MountFileSystem(directory) : null;
}
