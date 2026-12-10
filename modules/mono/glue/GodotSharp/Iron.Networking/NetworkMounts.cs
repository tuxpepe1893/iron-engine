// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Utility/BlobDataSerializer.cs (commit 71829bf4, "Snapshots reference blobs from mounted files
//   instead of sending them": the sender names the mounted file, the receiver loads it from its own mounts and warns
//   when it does not have it)
// Adapted to Iron Engine: what the host names is a game mount (ident and version) and not a file, and it names it in a
// table the client reads at join, before it loads the host's scene. Clients never receive mounted files, because they
// belong to another game: a client that does not have the game gets placeholders (see Mounts.LoadOrFallback) or is
// refused, as the game decides.

namespace Iron.Networking;

/// <summary>
/// What the network system needs from the engine to check game mounts: which mounts a scene uses, and whether and how
/// this machine has them. Implemented by the engine's <see cref="INetworkWorld"/> (the Godot world uses
/// <c>Iron.Mounting.Mounts</c>); when the world does not implement it, a client treats every required mount as missing.
/// </summary>
public interface INetworkMounts
{
    /// <summary>The idents of the mounts the scene at <paramref name="scenePath"/> and the scenes it includes refer to.</summary>
    public IReadOnlyCollection<string> FindSceneMounts(string scenePath);

    /// <summary>
    /// The version of the installed mount <paramref name="ident"/> (empty when it has none), or <c>null</c> when this
    /// machine has no such mount installed.
    /// </summary>
    public string? GetMountVersion(string ident);

    /// <summary>Enable the mount for this session if it is not already. Returns whether it is mounted afterwards.</summary>
    public bool Mount(string ident);
}

/// <summary>Why a mount the host uses is not usable on this machine.</summary>
public enum MissingMountReason
{
    /// <summary>The game is not installed (or no mount with that ident exists in this build).</summary>
    NotInstalled,

    /// <summary>The game is installed but the mount could not be enabled.</summary>
    FailedToMount,

    /// <summary>The mount is usable, but its version differs from the host's, so its files may differ.</summary>
    VersionMismatch,
}

/// <summary>A mount the host's scene uses that this client cannot use as the host does.</summary>
/// <param name="Ident">The mount's ident.</param>
/// <param name="HostVersion">The host's version of it (empty when it has none).</param>
/// <param name="LocalVersion">This machine's version, or <c>null</c> when it is not installed.</param>
/// <param name="Reason">What is wrong.</param>
public readonly record struct MissingMount(string Ident, string HostVersion, string? LocalVersion, MissingMountReason Reason);

/// <summary>
/// The game mounts the host's scene uses, which clients check when they join. The host lists them (<see cref="Require"/>,
/// plus the mounts its current scene refers to, found automatically); a client mounts the ones it has installed and
/// reports the rest through <see cref="Decide"/> and <see cref="Missing"/>. Mounted files are never sent: a client
/// without the game keeps its placeholders (<c>mounts/missing_fallback</c>), or the game refuses it.
/// </summary>
public static class NetworkMounts
{
    internal static readonly HashSet<string> Pending = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Asked on a joining client with the mounts it is missing (or has in another version). Return <c>true</c> to join
    /// anyway (the default when this is null: the problem is logged and the game continues with placeholders) or
    /// <c>false</c> to leave the game.
    /// </summary>
    public static Func<IReadOnlyList<MissingMount>, bool>? Decide { get; set; }

    /// <summary>What the last join check found missing on this client (empty when everything was there, and reset when this machine starts hosting).</summary>
    public static IReadOnlyList<MissingMount> Missing { get; internal set; } = Array.Empty<MissingMount>();

    /// <summary>
    /// Tell clients that the game needs the mount <paramref name="ident"/>, for mounts the scene does not refer to by
    /// path (resources the game loads by code). Host only (or before creating a lobby); picked up by clients that join
    /// afterwards.
    /// </summary>
    public static void Require(string ident)
    {
        if (!string.IsNullOrWhiteSpace(ident))
            Pending.Add(ident.Trim());
    }

    /// <summary>Stop requiring a mount added with <see cref="Require"/>.</summary>
    public static void Remove(string ident) => Pending.Remove(ident.Trim());

    /// <summary>
    /// The mounts clients are told about: those added with <see cref="Require"/> and the ones the scene uses, as the
    /// host last published them. Before a lobby exists, only those added with <see cref="Require"/>.
    /// </summary>
    public static IReadOnlyCollection<string> Required =>
        NetworkSystem.Current is { IsSessionActive: true } system ? system.GetTable(NetworkSystem.MountsTable).Entries.Keys.ToList() : Pending.ToList();
}
