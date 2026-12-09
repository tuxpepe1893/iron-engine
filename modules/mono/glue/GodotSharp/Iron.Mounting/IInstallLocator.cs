// Adapted from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Mounting/MountHost/ISteamIntegration.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: there is no Steam client integration. Where a store app is installed is found by reading the
// install manifests the stores leave on disk (see InstallLocators.cs); a game's mounts.json path always wins over them.

namespace Iron.Mounting;

/// <summary>The game stores whose install manifests Iron reads.</summary>
public enum InstallStore
{
    /// <summary>Steam: the app id is the number of the store page, as in <see cref="BaseGameMount.SteamAppId"/>.</summary>
    Steam,

    /// <summary>GOG: the app id is the GOG product id, the number in the <c>goggame-&lt;id&gt;.info</c> file of an install.</summary>
    Gog,

    /// <summary>Epic Games: the app id is the manifest's <c>AppName</c> or <c>CatalogItemId</c>.</summary>
    Epic,
}

/// <summary>
/// Finds where a store app is installed. <see cref="MountHost.InstallLocator"/> is what mounts ask through
/// <see cref="InitializeContext"/>; the Godot integration sets <see cref="InstallLocators.Create()"/>. Mounts only ever
/// receive a read-only <see cref="MountFileSystem"/> from it, never a raw path.
/// </summary>
public interface IInstallLocator
{
    /// <summary>The install directory of the app, or null if it is not installed.</summary>
    string? FindInstallPath(InstallStore store, string appId);
}
