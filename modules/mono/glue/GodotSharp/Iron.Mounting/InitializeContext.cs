// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Mounting/MountedGame/InitializeContext.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: no Steam. A mount finds its game through the path in its mounts.json entry, or through the
// optional MountHost.InstallLocator. IsDlcInstalled is gone (it was a Steam query).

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

    /// <summary>Whether the app is installed: a configured path that exists, or the locator knows it.</summary>
    public bool IsAppInstalled(long appId) => ConfiguredPath is not null || _host.InstallLocator?.FindInstallPath(appId) is { } path && Directory.Exists(path);

    /// <summary>
    /// If this app is installed, a read-only virtual filesystem rooted at its install directory. Null if it is not.
    /// The mount only ever knows the app id: it never sees or handles a real disk path.
    /// </summary>
    public MountFileSystem? GetFileSystem(long appId)
    {
        if (ConfiguredPath is { } configured)
            return new MountFileSystem(configured);

        if (_host.InstallLocator?.FindInstallPath(appId) is { } path && Directory.Exists(path))
            return new MountFileSystem(path);

        return null;
    }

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
