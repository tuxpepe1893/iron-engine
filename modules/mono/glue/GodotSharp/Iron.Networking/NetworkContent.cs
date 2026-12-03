// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/Tables/SmallNetworkFiles.cs, LargeNetworkFiles.cs, ServerPackages.cs
//   engine/Sandbox.Engine/Systems/Filesystem/AssetDownloadCache.cs (IsLegalDownload)
//   engine/Sandbox.GameInstance/GameInstanceDll.Network.cs (ShouldUseLargeDownload, the join-time install order)
// Adapted to Iron Engine: there is no package service, so a server package is a resource pack (.pck or .zip) that the
// host mounts and serves itself; clients download it from the host, cache it by content hash and mount it with the
// engine's resource pack loader. Small and large network files share one table; small ones carry their bytes, large
// ones are downloaded from the host unless an identical file is already present. Content is checked with SHA-256.

using System.Security.Cryptography;

namespace Iron.Networking;

/// <summary>
/// What the network system needs from the engine to send files and server packages to clients: reading local files,
/// a download cache and mounting content. Implemented by the engine's <see cref="INetworkWorld"/> (the Godot world
/// mounts content as resource packs); when the world does not implement it, network files and server packages are
/// unavailable.
/// </summary>
public interface INetworkContent
{
    /// <summary>
    /// Read a file: a project file (<c>res://</c> path, including content mounted earlier) or, for server packages, the
    /// path the host passed to <see cref="ServerPackages.Add"/>. <c>null</c> when it does not exist.
    /// </summary>
    public byte[]? ReadFile(string path);

    /// <summary>A cached download by its SHA-256 (lower-case hex), or <c>null</c>.</summary>
    public byte[]? ReadCache(string hash);

    /// <summary>Store a verified download by its SHA-256 (lower-case hex).</summary>
    public void WriteCache(string hash, byte[] data);

    /// <summary>
    /// Mount files at their <c>res://</c> paths, replacing any existing file, so the engine's resource loader finds
    /// them. Paths are project-relative (<c>maps/arena.tscn</c>).
    /// </summary>
    public void MountFiles(IReadOnlyList<KeyValuePair<string, byte[]>> files);

    /// <summary>
    /// Mount the cached package <paramref name="hash"/> (originally <paramref name="name"/>, whose extension tells the
    /// format) over the project files. Returns whether it was mounted.
    /// </summary>
    public bool MountPackage(string hash, string name);

    /// <summary>Whether the package with this hash is already mounted in this process.</summary>
    public bool IsPackageMounted(string hash);
}

/// <summary>
/// A file or package as advertised by the host: its size and SHA-256, and for small files the contents.
/// </summary>
internal readonly record struct NetworkFileInfo(long Size, string Hash, byte[]? Data)
{
    public byte[] ToBytes()
    {
        var w = new NetWriter(48 + (Data?.Length ?? 0));
        w.WriteInt64(Size);
        w.WriteString(Hash);
        if (Data != null)
            w.WriteBytes(Data);
        else
            w.WriteNullBytes();
        return w.ToArray();
    }

    public static NetworkFileInfo Read(byte[] bytes)
    {
        var r = new NetReader(bytes);
        long size = r.ReadInt64();
        string hash = r.ReadString() ?? "";
        var data = r.ReadBytes();
        return new NetworkFileInfo(size, hash, data is { Length: > 0 } ? data : null);
    }
}

/// <summary>
/// Files the host sends to every client, mounted at the same <c>res://</c> path before the client loads the host's
/// scene (s&amp;box network files). Small files travel inside the session's tables; large ones are downloaded from the
/// host unless the client already has an identical file. Changes reach connected clients too.
/// </summary>
/// <remarks>
/// Paths are project paths (<c>res://maps/arena.tscn</c> or <c>maps/arena.tscn</c>). Executables and engine or project
/// configuration files are never sent. Mounted content stays mounted until the process exits, because the engine
/// cannot unmount resource packs.
/// </remarks>
public static class NetworkFiles
{
    /// <summary>Files at or above this size (64 KiB) are downloaded on demand instead of sent with the tables.</summary>
    public const int LargeFileSize = 64 * 1024;

    internal static readonly HashSet<string> Pending = new(StringComparer.Ordinal);

    /// <summary>
    /// Network a project file. Host only (or before creating a lobby). Returns <c>false</c> when the file does not
    /// exist, may not be downloaded (see <see cref="IsLegalDownload"/>), or the engine cannot provide content.
    /// </summary>
    public static bool Add(string path)
    {
        NetworkBackend.EnsureEngineHooks();
        var normalized = Normalize(path);
        if (normalized == null)
            return false;
        if (NetworkSystem.Current is { IsSessionActive: true } system)
            return system.AddNetworkFile(normalized);
        if (NetworkBackend.World is not INetworkContent content || content.ReadFile("res://" + normalized) == null)
            return false;
        Pending.Add(normalized);
        return true;
    }

    /// <summary>Stop networking a file. Clients that already have it keep it mounted.</summary>
    public static void Remove(string path)
    {
        var normalized = Normalize(path);
        if (normalized == null)
            return;
        Pending.Remove(normalized);
        NetworkSystem.Current?.RemoveNetworkFile(normalized);
    }

    /// <summary>The networked files (project-relative paths).</summary>
    public static IReadOnlyCollection<string> All =>
        NetworkSystem.Current is { IsSessionActive: true } system ? system.GetTable(NetworkSystem.FilesTable).Entries.Keys.ToList() : Pending.ToList();

    /// <summary>Whether this client is still downloading network files or server packages.</summary>
    public static bool IsDownloading => NetworkSystem.Current?.IsDownloadingContent ?? false;

    /// <summary>Progress of the current downloads, 0 to 1 (1 when nothing is downloading).</summary>
    public static float DownloadProgress => NetworkSystem.Current?.ContentDownloadProgress ?? 1f;

    /// <summary>
    /// Whether <paramref name="path"/> may be sent to clients (port of s&amp;box <c>AssetDownloadCache.IsLegalDownload</c>):
    /// a relative path without <c>..</c> or <c>:</c>, with a plain extension that is not an executable, a native or
    /// managed library, a script or engine/project configuration.
    /// </summary>
    public static bool IsLegalDownload(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length < 3 || path.Contains("..", StringComparison.Ordinal) ||
            path.Contains(':') || path.Contains('\\') || path.StartsWith('/') || path.Any(char.IsControl))
            return false;
        var extension = Path.GetExtension(path);
        if (string.IsNullOrWhiteSpace(extension) || extension.AsSpan(1).IndexOfAnyExcept(LegalExtensionChars) >= 0)
            return false;
        if (NeverDownloadExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            return false;
        var name = Path.GetFileName(path);
        return !NeverDownloadNames.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    private static readonly System.Buffers.SearchValues<char> LegalExtensionChars =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_");

    // s&box's list plus what Iron could load as code or configuration: native libraries, GDExtensions, C# sources and
    // projects, shell scripts, and the files that configure the engine and project.
    private static readonly string[] NeverDownloadExtensions =
    {
        ".dll", ".exe", ".bat", ".cmd", ".msi", ".scr", ".com", ".cpl", ".vbs", ".ps1", ".reg",
        ".so", ".dylib", ".gdextension", ".cs", ".csproj", ".sln", ".sh", ".iron", ".zen", ".godot", ".pdb",
        // Content that runs code or can instantiate arbitrary nodes and scripts: Panorama scripts and layouts (which
        // can hold inline scripts), scenes, resources, shaders, and packs that could carry any of them. Packs go
        // through ServerPackages, which the player must accept.
        ".js", ".mjs", ".xml", ".tscn", ".scn", ".tres", ".res", ".pck", ".zip", ".pcz", ".gd", ".gdshader",
    };

    private static readonly string[] NeverDownloadNames = { "override.cfg", "export_presets.cfg", "NuGet.Config" };

    /// <summary>A project-relative path for <paramref name="path"/> (with or without <c>res://</c>), or <c>null</c>.</summary>
    internal static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        path = path.Trim();
        if (path.StartsWith("res://", StringComparison.Ordinal))
            path = path.Substring(6);
        path = path.TrimStart('/');
        return IsLegalDownload(path) ? path : null;
    }

    internal static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}

/// <summary>
/// Resource packs (<c>.pck</c> or <c>.zip</c>) the host has mounted and every client must mount before joining
/// (s&amp;box server packages). Clients download a package from the host unless they have it cached, then mount it with
/// the engine's resource pack loader. Requirements are reference counted.
/// </summary>
public static class ServerPackages
{
    internal static readonly Dictionary<string, int> Pending = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether this client mounts the server packages a host requires. A package can replace nothing of the game
    /// (it is mounted without overwriting existing files), but it can add scenes, resources and UI scripts, and the
    /// host may be any player. Off by default: a host that requires packages is refused unless this is on or
    /// <see cref="Consent"/> agrees.
    /// </summary>
    public static bool AcceptFromHosts { get; set; }

    /// <summary>
    /// Asked with the package names when a host requires packages and <see cref="AcceptFromHosts"/> is off. Return
    /// <c>true</c> to mount them for this session (for example after asking the player).
    /// </summary>
    public static Func<IReadOnlyList<string>, bool>? Consent { get; set; }

    /// <summary>
    /// Mount a resource pack here and require every client to mount it. Host only (or before creating a lobby).
    /// <paramref name="path"/> is any path the engine can read (<c>res://</c>, <c>user://</c> or absolute).
    /// Returns <c>false</c> when the pack cannot be read or mounted.
    /// </summary>
    public static bool Add(string path)
    {
        if (!IsPackageName(path))
            return false;
        NetworkBackend.EnsureEngineHooks();
        if (NetworkSystem.Current is { IsSessionActive: true } system)
            return system.AddServerPackage(path);
        if (NetworkBackend.World is not INetworkContent content || !MountLocal(content, path, out _))
            return false;
        Pending[path] = Pending.TryGetValue(path, out var count) ? count + 1 : 1;
        return true;
    }

    /// <summary>
    /// Release one requirement added with <see cref="Add"/>. When none are left, new clients no longer download it
    /// (the pack stays mounted here and on clients that have it).
    /// </summary>
    public static void Remove(string path)
    {
        if (Pending.TryGetValue(path, out var count))
        {
            if (count <= 1) Pending.Remove(path);
            else Pending[path] = count - 1;
        }
        NetworkSystem.Current?.RemoveServerPackage(path);
    }

    /// <summary>The required packages, by the path the host added them with.</summary>
    public static IReadOnlyCollection<string> Required =>
        NetworkSystem.Current is { IsSessionActive: true } system ? system.GetTable(NetworkSystem.PackagesTable).Entries.Keys.ToList() : Pending.Keys.ToList();

    internal static bool IsPackageName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1024 || path.Any(char.IsControl))
            return false;
        var extension = Path.GetExtension(path);
        return extension.Equals(".pck", StringComparison.OrdinalIgnoreCase) || extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".pcz", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Read, cache and mount a pack on this machine.</summary>
    internal static bool MountLocal(INetworkContent content, string path, out NetworkFileInfo info)
    {
        info = default;
        var data = content.ReadFile(path);
        if (data == null)
            return false;
        var hash = NetworkFiles.Hash(data);
        info = new NetworkFileInfo(data.LongLength, hash, null);
        if (content.IsPackageMounted(hash))
            return true;
        if (content.ReadCache(hash) == null)
            content.WriteCache(hash, data);
        return content.MountPackage(hash, path);
    }
}
