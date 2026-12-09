// Adapted from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Mounting/MountHost/ISteamIntegration.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: there is no Steam client integration. The one thing a mount needs from a platform, where a
// store app is installed, is an optional hook; without one a mount finds its game through its mounts.json path.

namespace Iron.Mounting;

/// <summary>
/// Finds where a store app is installed. Optional: an add-on that knows a game launcher's libraries can set
/// <see cref="MountHost.InstallLocator"/>. Mounts only ever receive a read-only <see cref="MountFileSystem"/>
/// from it, never a raw path.
/// </summary>
public interface IInstallLocator
{
    /// <summary>The install directory of the app, or null if it is not installed.</summary>
    string? FindInstallPath(long appId);
}
