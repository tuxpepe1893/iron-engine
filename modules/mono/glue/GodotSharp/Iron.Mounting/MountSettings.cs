// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Mounting/MountHost/MountSettings.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: public, and read and written as user://mounts.json by MountSettingsFile.

namespace Iron.Mounting;

/// <summary>
/// A mount's entry in mounts.json.
/// </summary>
public sealed class MountSettings
{
    /// <summary>
    /// Whether to mount this game at startup. An unset preference falls back to the project default
    /// (<see cref="MountHost.DefaultEnabled"/> and <see cref="MountHost.EnableInstalledByDefault"/>).
    /// </summary>
    public bool? Enabled { get; set; }

    /// <summary>
    /// The game's install directory. Used when the game cannot be found any other way, for example on a dedicated
    /// server or when the game is not in a library the mount knows about.
    /// </summary>
    public string? Path { get; set; }
}
