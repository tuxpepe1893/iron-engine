// Iron Engine, MIT License.

using System.Collections.Concurrent;

namespace Iron.HotReload.Compiler;

/// <summary>
/// Watches source files and delivers batches of files whose <em>content</em> actually changed: events are debounced on the trailing edge
/// (default 30 ms) and every candidate is re-hashed, so an editor that writes a file twice, touches it, or re-saves identical text
/// produces one batch or none. Generated and build-output directories (obj, bin, .iron, .godot...) are ignored.
/// </summary>
public sealed class SourceWatcher : IDisposable
{
    public static readonly string[] DefaultIgnoredDirectories = { "obj", "bin", ".iron", ".zen" /* data folder of the earlier Zen builds */, ".godot", ".git", ".vs", ".idea", ".vscode", "node_modules" };

    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly List<(string Real, string Given)> _roots = new();
    private readonly Func<string, bool> _accept;
    private readonly Action<IReadOnlyCollection<string>> _onChanged;
    private readonly HashSet<string> _ignored;
    private readonly int _debounce;
    private readonly object _lock = new();
    private readonly HashSet<string> _dirty = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ulong?> _known = new(StringComparer.Ordinal);
    private readonly Timer _timer;
    private readonly HashSet<string> _always = new(StringComparer.Ordinal);
    private bool _overflow;
    private int _retries;
    private long _firstEventTicks;
    private long _batchStartTicks;
    private bool _disposed;

    /// <summary>UTC time of the first file event of the batch that is being (or was last) delivered: the moment the save happened, before the debounce.</summary>
    public DateTime LastBatchStartUtc => _batchStartTicks == 0 ? DateTime.UtcNow : new DateTime(Interlocked.Read(ref _batchStartTicks), DateTimeKind.Utc);

    /// <summary>Number of batches delivered (tests use it to prove coalescing).</summary>
    public int BatchCount => _batches;
    private int _batches;

    /// <param name="accept">Decides which paths are interesting (extension filter). Paths registered with <see cref="Always"/> bypass the directory ignore list.</param>
    public SourceWatcher(Func<string, bool> accept, Action<IReadOnlyCollection<string>> onChanged, int debounceMilliseconds = 30, IEnumerable<string>? ignoredDirectories = null)
    {
        _accept = accept;
        _onChanged = onChanged;
        _debounce = Math.Max(1, debounceMilliseconds);
        _ignored = new HashSet<string>(ignoredDirectories ?? DefaultIgnoredDirectories, StringComparer.OrdinalIgnoreCase);
        _timer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Starts watching a directory tree (or only its direct children).</summary>
    public void Watch(string directory, bool recursive = true)
    {
        directory = Path.GetFullPath(directory);
        if (!Directory.Exists(directory)) return;
        var real = PathUtil.Canonicalize(directory);
        var watcher = new FileSystemWatcher(directory)
        {
            IncludeSubdirectories = recursive,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
        };
        lock (_lock) _roots.Add((real, directory));
        watcher.Changed += (_, e) => OnEvent(e.FullPath);
        watcher.Created += (_, e) => OnEvent(e.FullPath);
        watcher.Deleted += (_, e) => OnEvent(e.FullPath);
        watcher.Renamed += (_, e) => { OnEvent(e.OldFullPath); OnEvent(e.FullPath); };
        watcher.Error += (_, _) => { lock (_lock) { _overflow = true; } Arm(); };
        watcher.EnableRaisingEvents = true;
        _watchers.Add(watcher);
    }

    /// <summary>Registers a file that must be reported even inside an ignored directory (for example project.assets.json under .iron/).</summary>
    public void Always(string path)
    {
        lock (_lock) _always.Add(Path.GetFullPath(path));
    }

    /// <summary>Records the content hash a file currently has, so re-saving identical content is not reported.</summary>
    public void Prime(string path, ulong? hash)
    {
        lock (_lock) _known[Path.GetFullPath(path)] = hash;
    }

    private string ToGiven(string path)
    {
        lock (_lock)
            foreach (var (real, given) in _roots)
                if (path.StartsWith(real, StringComparison.Ordinal) && (path.Length == real.Length || path[real.Length] == Path.DirectorySeparatorChar))
                    return given + path[real.Length..];
        return path;
    }

    private bool IsIgnored(string path)
    {
        string? relative = null;
        lock (_lock)
        {
            if (_always.Contains(path)) return false;
            foreach (var (_, given) in _roots)
                if (path.StartsWith(given, StringComparison.Ordinal) && (path.Length == given.Length || path[given.Length] == Path.DirectorySeparatorChar))
                {
                    relative = path[given.Length..];
                    break;
                }
        }
        if (relative is null) return false;
        var segments = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length - 1; i++)
            if (_ignored.Contains(segments[i])) return true;
        return false;
    }

    private void OnEvent(string rawPath)
    {
        if (_disposed) return;
        var path = ToGiven(rawPath);
        if (IsIgnored(path)) return;
        lock (_lock)
        {
            if (!_accept(path) && !_always.Contains(path))
            {
                // A deleted or renamed directory takes its files with it: report the files we knew inside it.
                var prefix = path + Path.DirectorySeparatorChar;
                var any = false;
                foreach (var known in _known.Keys)
                    if (known.StartsWith(prefix, StringComparison.Ordinal)) { _dirty.Add(known); any = true; }
                if (!any) return;
            }
            else _dirty.Add(path);
            if (_dirty.Count > 0 && _firstEventTicks == 0) _firstEventTicks = DateTime.UtcNow.Ticks;
        }
        Arm();
    }

    private void Arm()
    {
        if (!_disposed) _timer.Change(_debounce, Timeout.Infinite);
    }

    private void Flush()
    {
        string[] candidates;
        bool overflow;
        lock (_lock)
        {
            candidates = _dirty.ToArray();
            _dirty.Clear();
            if (candidates.Length > 0 && _firstEventTicks != 0) { _batchStartTicks = _firstEventTicks; _firstEventTicks = 0; }
            overflow = _overflow;
            _overflow = false;
        }
        var changed = new List<string>();
        var unreadable = new List<string>();
        foreach (var path in candidates)
        {
            ulong? hash = ContentHash.OfFile(path);
            if (hash is null && File.Exists(path)) { unreadable.Add(path); continue; }
            lock (_lock)
            {
                if (_known.TryGetValue(path, out var known) && known == hash) continue;
                _known[path] = hash;
            }
            changed.Add(path);
        }
        if (unreadable.Count > 0 && _retries++ < 20)
        {
            lock (_lock) foreach (var path in unreadable) _dirty.Add(path);
            Arm();
        }
        else if (unreadable.Count == 0) _retries = 0;
        if (changed.Count == 0 && !overflow) return;
        Interlocked.Increment(ref _batches);
        try { _onChanged(overflow ? Array.Empty<string>() : changed); }
        catch { /* a failing consumer must not kill the watcher */ }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }
        _watchers.Clear();
    }
}

internal static class PathUtil
{
    /// <summary>Resolves symbolic links in every directory component (on macOS /var is a link to /private/var, and FSEvents reports the real path).</summary>
    public static string Canonicalize(string path)
    {
        try
        {
            path = Path.GetFullPath(path);
            var info = new DirectoryInfo(path);
            var parts = new Stack<string>();
            for (var current = info; current is not null; current = current.Parent)
            {
                if (current.Parent is null) { parts.Push(current.Name); break; }
                var target = current.LinkTarget is not null ? current.ResolveLinkTarget(returnFinalTarget: true) : null;
                if (target is not null) return Combine(Canonicalize(target.FullName), parts);
                parts.Push(current.Name);
            }
            return Combine("", parts);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return path;
        }

        static string Combine(string root, Stack<string> parts)
        {
            var result = root;
            while (parts.Count > 0)
                result = result.Length == 0 ? parts.Pop() : Path.Combine(result, parts.Pop());
            return result;
        }
    }
}
