// Adapted from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   Sandbox.Filesystem BaseFileSystem / LocalFileSystem(makereadonly: true) as used by
//   engine/Sandbox.Mounting/MountedGame/InitializeContext.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Reimplemented for Iron Engine over System.IO: a read-only view of one directory that never leaves it.

namespace Iron.Mounting;

/// <summary>
/// A read-only virtual filesystem rooted at a game's install directory. Mounts get this instead of a raw path, so
/// they only ever read below the root: absolute paths and <c>..</c> segments that leave it are rejected. Paths use
/// <c>/</c> (a <c>\</c> is accepted) and are relative to the root.
/// </summary>
public sealed class MountFileSystem
{
    private readonly string _root;

    /// <summary>Create a view of <paramref name="root"/>. The directory does not have to exist yet.</summary>
    public MountFileSystem(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }

    /// <summary>The name of the root directory, for log messages. It does not reveal where it is.</summary>
    public string Name => Path.GetFileName(_root);

    /// <summary>The full path of the root. Only the Godot integration needs it, to write files next to the mount's own data.</summary>
    internal string RootPath => _root;

    /// <summary>A view of the directory <paramref name="directory"/> below the root, or null if it does not exist or leaves the root.</summary>
    public MountFileSystem? GetSubSystem(string directory) => Resolve(directory) is { } full && Directory.Exists(full) ? new MountFileSystem(full) : null;

    /// <summary>Whether the root directory exists.</summary>
    public bool Exists => Directory.Exists(_root);

    /// <summary>Whether a file exists at <paramref name="path"/>.</summary>
    public bool FileExists(string path) => Resolve(path) is { } full && File.Exists(full);

    /// <summary>Whether a directory exists at <paramref name="path"/>. An empty path is the root.</summary>
    public bool DirectoryExists(string path) => Resolve(path) is { } full && Directory.Exists(full);

    /// <summary>Open a file for reading. Throws <see cref="FileNotFoundException"/> if it is missing or outside the root.</summary>
    public Stream OpenRead(string path)
    {
        var full = Resolve(path);
        if (full is null || !File.Exists(full))
            throw new FileNotFoundException($"No file '{path}' in {Name}.");
        return new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
    }

    /// <summary>Read a whole file.</summary>
    public byte[] ReadAllBytes(string path)
    {
        using var stream = OpenRead(path);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>Read a whole file without blocking the caller.</summary>
    public async Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellation = default)
    {
        await using var stream = OpenRead(path);
        var bytes = new byte[stream.Length];
        await stream.ReadExactlyAsync(bytes, cancellation).ConfigureAwait(false);
        return bytes;
    }

    /// <summary>Read a whole file as UTF-8 text.</summary>
    public string ReadAllText(string path) => System.Text.Encoding.UTF8.GetString(ReadAllBytes(path));

    /// <summary>The size of a file in bytes, or -1 if it does not exist.</summary>
    public long GetFileSize(string path) => Resolve(path) is { } full && File.Exists(full) ? new FileInfo(full).Length : -1;

    /// <summary>
    /// Find files below <paramref name="directory"/> matching <paramref name="pattern"/> (<c>*</c> and <c>?</c>).
    /// Returns paths relative to the root, with <c>/</c> separators.
    /// </summary>
    public IEnumerable<string> FindFile(string directory = "", string pattern = "*", bool recursive = false)
    {
        var full = Resolve(directory);
        if (full is null || !Directory.Exists(full))
            return [];
        return Enumerate(full, pattern, recursive, files: true);
    }

    /// <summary>Find directories below <paramref name="directory"/>. Returns paths relative to the root.</summary>
    public IEnumerable<string> FindDirectory(string directory = "", string pattern = "*", bool recursive = false)
    {
        var full = Resolve(directory);
        if (full is null || !Directory.Exists(full))
            return [];
        return Enumerate(full, pattern, recursive, files: false);
    }

    private IEnumerable<string> Enumerate(string full, string pattern, bool recursive, bool files)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = recursive, IgnoreInaccessible = true, ReturnSpecialDirectories = false };
        var entries = files ? Directory.EnumerateFiles(full, pattern, options) : Directory.EnumerateDirectories(full, pattern, options);
        foreach (var entry in entries)
            yield return Path.GetRelativePath(_root, entry).Replace('\\', '/');
    }

    /// <summary>The full path of <paramref name="path"/> below the root, or null if it would leave the root.</summary>
    private string? Resolve(string path)
    {
        if (path is null)
            return null;
        path = path.Replace('\\', '/').Trim('/');
        if (path.Length == 0)
            return _root;
        if (path.Contains('\0') || Path.IsPathRooted(path))
            return null;
        var full = Path.GetFullPath(Path.Combine(_root, path));
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return full.Equals(_root, comparison) || full.StartsWith(_root + Path.DirectorySeparatorChar, comparison) ? full : null;
    }
}
