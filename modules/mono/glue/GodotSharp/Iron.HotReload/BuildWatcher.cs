using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Iron.HotReload;

/// <param name="BuildTime">Build plus publication, measured from the end of the debounce.</param>
/// <param name="WatchTime">First change seen until the build started: debounce, dedupe and build-lock wait.</param>
/// <param name="PublishTime">The part of <paramref name="BuildTime"/> spent publishing the generation.</param>
/// <param name="ChangedAtUtc">UTC time of the first change the build contains; default when the build was requested manually.</param>
public sealed record ReloadBuildResult(long Revision, string? GenerationDirectory, string? Diagnostic, TimeSpan BuildTime,
    TimeSpan WatchTime = default, TimeSpan PublishTime = default, DateTime ChangedAtUtc = default);

public sealed class BuildWatcher : IDisposable
{
    private readonly string _project;
    private readonly string _artifacts;
    private readonly string _configuration;
    private readonly string? _packageCache;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _changed = new(0, 1);
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly HashSet<string> _inputs = new(StringComparer.Ordinal);
    // Content hashes of the Compile items: editors often save twice or re-save unchanged text.
    private readonly ConcurrentDictionary<string, string> _hashes = new(StringComparer.Ordinal);
    // Source files with an event that has not settled yet. An editor that saves by truncating and rewriting raises more than one event, and
    // the first one can see an empty or half written file: a file is hashed only when its events stop, and compared with its last stable hash.
    private readonly Dictionary<string, PendingFile> _pending = new(StringComparer.Ordinal);
    private bool _disposed;
    private readonly TimeSpan _debounce;
    private long _revision;
    private long _firstChangeTicks;
    private long _firstChangeUtcTicks;
    private volatile bool _structureDirty;
    private volatile bool _restored;
    private string? _targetFileName;
    private Task? _worker;
    private ReloadBuildResult? _latest;

    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(50);

    /// <summary>How long a source file must stay quiet before it is hashed.</summary>
    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(25);
    /// <summary>How often a file that is still empty or locked is looked at again before it counts as really empty or unreadable.</summary>
    private const int MaxSettleRetries = 20;
    private static readonly string EmptyHash = Convert.ToHexString(SHA256.HashData(Array.Empty<byte>()));

    private static int _settleGeneration;

    private sealed class PendingFile
    {
        public Timer? Timer;
        public int Retries;
        public int Generation;
        public long FirstTicks;
        public long FirstUtcTicks;
    }

    public BuildWatcher(string project, string artifacts, string configuration = "Debug", string? packageCache = null, TimeSpan? debounce = null)
    {
        _debounce = debounce ?? DefaultDebounce;
        if (configuration is not ("Debug" or "ExportDebug")) throw new ArgumentException("Only development configurations support reload.", nameof(configuration));
        _configuration = configuration;
        _packageCache = packageCache;
        _project = Path.GetFullPath(project);
        _artifacts = Path.GetFullPath(artifacts);
    }

    /// <summary>`dotnet msbuild` evaluations started: one at start, then only after the project files changed.</summary>
    public int Evaluations => Volatile.Read(ref _evaluations);
    /// <summary>`dotnet build` runs started.</summary>
    public int Builds => Volatile.Read(ref _builds);
    private int _evaluations;
    private int _builds;

    public long Revision => Interlocked.Read(ref _revision);
    public ReloadBuildResult? TakeLatest() => Interlocked.Exchange(ref _latest, null);

    public void Start()
    {
        if (_worker != null) throw new InvalidOperationException("Build watcher already started.");
        // Keep watcher continuations off the engine synchronization context so
        // shutdown can join the worker without waiting for another frame.
        // Watch the project tree at once: evaluating the project takes a moment and a save during it must not be lost.
        lock (_inputs) AddWatcher(Path.GetDirectoryName(_project)!, recursive: true);
        _worker = Task.Run(() => RunAsync(_stop.Token));
    }

    private void AddWatcher(string directory, bool recursive)
    {
        var watcher = new FileSystemWatcher(directory) { IncludeSubdirectories = recursive };
        watcher.Changed += (_, e) => OnChanged(e.FullPath);
        watcher.Created += (_, e) => OnChanged(e.FullPath);
        watcher.Deleted += (_, e) => OnChanged(e.FullPath);
        watcher.Renamed += (_, e) => { OnChanged(e.OldFullPath); OnChanged(e.FullPath); };
        watcher.Error += (_, _) => RequestBuild();
        watcher.EnableRaisingEvents = true;
        _watchers.Add(watcher);
    }

    public void RequestBuild() => RequestBuild(Stopwatch.GetTimestamp(), DateTime.UtcNow.Ticks);

    private void RequestBuild(long changedTicks, long changedUtcTicks)
    {
        // The first change since the last build started the clock for save-to-applied.
        if (Interlocked.CompareExchange(ref _firstChangeTicks, changedTicks, 0) == 0)
            Interlocked.Exchange(ref _firstChangeUtcTicks, changedUtcTicks);
        Interlocked.Increment(ref _revision);
        try { _changed.Release(); }
        catch (SemaphoreFullException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task RunAsync(CancellationToken cancellation)
    {
        try
        {
            await RefreshInputs(cancellation);
            while (true)
            {
                await _changed.WaitAsync(cancellation);
                long revision;
                do
                {
                    revision = Revision;
                    await Task.Delay(_debounce, cancellation);
                } while (revision != Revision);
                while (_changed.Wait(0)) { }
                // Changes after this point belong to the next build.
                var changedTicks = Interlocked.Exchange(ref _firstChangeTicks, 0);
                var changedUtc = new DateTime(Interlocked.Exchange(ref _firstChangeUtcTicks, 0), DateTimeKind.Utc);
                var timer = Stopwatch.StartNew();
                try
                {
                    using var buildLease = await AcquireBuildLease(cancellation);
                    // Evaluating the project costs a process launch: only after the project itself changed.
                    if (_structureDirty)
                    {
                        _structureDirty = false;
                        _restored = false;
                        await RefreshInputs(cancellation);
                    }
                    var watch = changedTicks == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(changedTicks) - timer.Elapsed;
                    var output = Path.Combine(_artifacts, ".build-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        var arguments = new List<string> { "build", _project, "--nologo", "-c", _configuration, "-o", output, "-clp:ErrorsOnly", "-p:GenerateFullPaths=true" };
                        // Packages were restored by an earlier build of this unchanged project.
                        if (_restored) arguments.Add("--no-restore");
                        Interlocked.Increment(ref _builds);
                        var build = await DotNet(cancellation, msbuildServer: true, arguments.ToArray());
                        if (revision != Revision) continue;
                        if (build.ExitCode != 0)
                        {
                            Interlocked.Exchange(ref _latest, new(revision, null, build.Combined, timer.Elapsed, watch, default, changedUtc));
                            continue;
                        }
                        _restored = true;
                        var publish = Stopwatch.StartNew();
                        // The build directory is private and deleted afterwards: move its files instead of copying them.
                        var generation = GenerationArtifact.Publish(output, _artifacts, _targetFileName!, move: true);
                        if (revision == Revision)
                            Interlocked.Exchange(ref _latest, new(revision, generation, null, timer.Elapsed, watch, publish.Elapsed, changedUtc));
                    }
                    finally { if (Directory.Exists(output)) Directory.Delete(output, recursive: true); }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
                catch (Exception exception)
                {
                    Interlocked.Exchange(ref _latest, new(revision, null, exception.Message, timer.Elapsed, default, default, changedUtc));
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception)
        {
            Interlocked.Exchange(ref _latest, new(Revision, null, exception.Message, TimeSpan.Zero));
        }
    }

    private async Task<FileStream> AcquireBuildLease(CancellationToken cancellation)
    {
        Directory.CreateDirectory(_artifacts);
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                // Editor and debug-player watchers share MSBuild intermediate files.
                // Keep the lock file in place: deleting it can split lock ownership.
                return new FileStream(Path.Combine(_artifacts, ".build.lock"), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) { await Task.Delay(100, cancellation); }
        }
    }

    private async Task RefreshInputs(CancellationToken cancellation)
    {
        var inputs = new HashSet<string>(StringComparer.Ordinal);
        var projects = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>();
        pending.Enqueue(_project);
        while (pending.TryDequeue(out var project))
        {
            if (!projects.Add(project)) continue;
            inputs.Add(project);
            Interlocked.Increment(ref _evaluations);
            var result = await DotNet(cancellation, msbuildServer: false, "msbuild", project, "-nologo", "-getItem:Compile,ProjectReference", "-getProperty:MSBuildAllProjects,TargetFileName", "-p:Configuration=" + _configuration);
            if (result.ExitCode != 0) throw new InvalidOperationException(result.Combined);
            // Only stdout is JSON: the CLI may print notices on stderr (for example that the MSBuild server is unavailable).
            using var json = JsonDocument.Parse(result.Output);
            if (project == _project)
                _targetFileName = json.RootElement.GetProperty("Properties").GetProperty("TargetFileName").GetString();
            foreach (var path in json.RootElement.GetProperty("Properties").GetProperty("MSBuildAllProjects").GetString()!.Split(';', StringSplitOptions.RemoveEmptyEntries))
                inputs.Add(Path.GetFullPath(path, Path.GetDirectoryName(project)!));
            var items = json.RootElement.GetProperty("Items");
            foreach (var item in items.GetProperty("Compile").EnumerateArray())
                inputs.Add(item.GetProperty("FullPath").GetString()!);
            foreach (var item in items.GetProperty("ProjectReference").EnumerateArray())
                pending.Enqueue(item.GetProperty("FullPath").GetString()!);
        }
        if (string.IsNullOrEmpty(_targetFileName))
            throw new InvalidOperationException("The project does not define a TargetFileName.");
        // Baseline for content-hash dedupe: a save that does not change the text is not a change.
        foreach (var path in inputs.Where(p => IsSource(p)))
            if (TryHash(path, out var hash)) _hashes[path] = hash;
        lock (_inputs)
        {
            foreach (var watcher in _watchers) watcher.Dispose();
            _watchers.Clear();
            _inputs.Clear();
            _inputs.UnionWith(inputs);
            // Watch project trees for newly created Compile items as well as evaluated
            // external files/imports. Ignore generated build outputs in OnChanged.
            var directories = projects.Select(p => Path.GetDirectoryName(p)!)
                .Concat(inputs.Select(p => Path.GetDirectoryName(p)!)).Distinct().Where(Directory.Exists);
            foreach (var directory in directories)
                AddWatcher(directory, projects.Any(p => Path.GetDirectoryName(p) == directory));
        }
    }

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    private static bool IsProjectFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".props", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".targets", StringComparison.OrdinalIgnoreCase) ||
            name is "global.json" or "NuGet.Config" or "nuget.config" or "packages.lock.json";
    }

    private static bool TryHash(string path, out string hash)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            hash = Convert.ToHexString(SHA256.HashData(stream));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            hash = "";
            return false;
        }
    }

    private void OnChanged(string path)
    {
        var segments = Path.GetRelativePath(Path.GetDirectoryName(_project)!, path).Split(Path.DirectorySeparatorChar);
        if (segments.Any(s => s is "bin" or "obj" or ".git" or ".godot" or ".iron" or ".zen") ||
            Path.GetFullPath(path).StartsWith(_artifacts + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return;
        if (IsSource(path))
        {
            ScheduleSettle(path);
            return;
        }
        lock (_inputs)
        {
            if (IsProjectFile(path))
            {
                _structureDirty = true;
                RequestBuild();
            }
            else if (_inputs.Contains(path)) RequestBuild();
        }
    }

    private void ScheduleSettle(string path)
    {
        lock (_pending)
        {
            if (_disposed) return;
            if (!_pending.TryGetValue(path, out var pending))
                _pending[path] = pending = new PendingFile { FirstTicks = Stopwatch.GetTimestamp(), FirstUtcTicks = DateTime.UtcNow.Ticks };
            pending.Retries = 0;
            int generation = pending.Generation = Interlocked.Increment(ref _settleGeneration);
            // A new timer per event: a callback of the old one that is already queued sees a stale generation and returns.
            pending.Timer?.Dispose();
            pending.Timer = new Timer(_ => Settle(path, generation), null, SettleDelay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// Runs when the events of a source file have stopped for <see cref="SettleDelay"/>. A save that leaves the text unchanged is not a change.
    /// An empty file is a rewrite in progress (or a new file that has no text yet) and a locked file is being written: both are looked at again
    /// for a while before they count. A deleted file is a change.
    /// </summary>
    private void Settle(string path, int generation)
    {
        lock (_pending)
        {
            if (_disposed || !_pending.TryGetValue(path, out var pending) || pending.Generation != generation) return;
            bool known = _hashes.TryGetValue(path, out var knownHash);
            if (TryHash(path, out var hash))
            {
                if (hash == EmptyHash && hash != knownHash && pending.Retries++ < MaxSettleRetries)
                {
                    pending.Timer!.Change(SettleDelay, Timeout.InfiniteTimeSpan);
                    return;
                }
                if (known && knownHash == hash) { Finish(path, pending); return; }
                _hashes[path] = hash;
            }
            else if (File.Exists(path))
            {
                if (pending.Retries++ < MaxSettleRetries)
                {
                    pending.Timer!.Change(SettleDelay, Timeout.InfiniteTimeSpan);
                    return;
                }
                _hashes.TryRemove(path, out _);
            }
            else _hashes.TryRemove(path, out _);
            var (ticks, utcTicks) = (pending.FirstTicks, pending.FirstUtcTicks);
            Finish(path, pending);
            RequestBuild(ticks, utcTicks);
        }
    }

    private void Finish(string path, PendingFile pending)
    {
        _pending.Remove(path);
        pending.Timer?.Dispose();
    }

    /// <summary>A finished `dotnet` process: <see cref="Output"/> is stdout, <see cref="Error"/> is stderr, <see cref="Combined"/> is both for messages.</summary>
    private readonly record struct DotNetResult(int ExitCode, string Output, string Error)
    {
        public string Combined => Output + Error;
    }

    /// <param name="msbuildServer">
    /// Whether the CLI may use its MSBuild server. A build is long and repeated, and a warm server makes the next one faster. An evaluation is one
    /// short call: it gains nothing from a server, and on a loaded machine the CLI waits for one to start before it falls back to an in-process run.
    /// </param>
    private async Task<DotNetResult> DotNet(CancellationToken cancellation, bool msbuildServer, params string[] arguments)
    {
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        if (_packageCache != null) info.Environment["NUGET_PACKAGES"] = _packageCache;
        if (!msbuildServer) info.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        using var registration = cancellation.Register(() => { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
        var stdout = process.StandardOutput.ReadToEndAsync(cancellation);
        var stderr = process.StandardError.ReadToEndAsync(cancellation);
        await process.WaitForExitAsync(cancellation);
        return new DotNetResult(process.ExitCode, await stdout, await stderr);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _worker?.GetAwaiter().GetResult();
        lock (_inputs) foreach (var watcher in _watchers) watcher.Dispose();
        lock (_pending)
        {
            _disposed = true;
            foreach (var pending in _pending.Values) pending.Timer?.Dispose();
            _pending.Clear();
        }
        _stop.Dispose();
        _changed.Dispose();
    }
}
