#nullable enable
// Iron Engine, MIT License.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Iron.HotReload;
using Iron.HotReload.Compiler;

namespace Godot.Bridge;

/// <summary>
/// Creates the persistent in-process compiler source. It lives in GodotSharp (not in Iron.HotReload) so the compiler and Roslyn stay
/// engine-side: a game that does not ship them simply gets the `dotnet build` source.
/// </summary>
internal static class ServiceReloadSourceFactory
{
    /// <summary>Called with notes the user should see (the source fell back).</summary>
    internal static Action<string>? Log;

    private static bool _resolver;

    /// <summary>No compiler type is mentioned here, so a missing Iron.HotReload.Compiler.dll surfaces as an exception from <see cref="CreateCore"/>.</summary>
    public static IReloadSource? Create(ReloadSourceContext context)
    {
        InstallResolver();
        return CreateCore(context);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ServiceReloadSource CreateCore(ReloadSourceContext context) => new(context);

    // GodotSharp.dll is loaded from GodotSharp/Api/<config>; the compiler and Roslyn sit next to it.
    private static void InstallResolver()
    {
        if (_resolver) return;
        _resolver = true;
        var context = AssemblyLoadContext.GetLoadContext(typeof(ServiceReloadSourceFactory).Assembly) ?? AssemblyLoadContext.Default;
        var directories = new List<string>();
        var location = typeof(ServiceReloadSourceFactory).Assembly.Location;
        if (!string.IsNullOrEmpty(location)) directories.Add(Path.GetDirectoryName(location)!);
        var executable = Path.GetDirectoryName(OS.GetExecutablePath());
        if (executable != null)
            foreach (var config in new[] { "Debug", "Release" })
                directories.Add(Path.Combine(executable, "GodotSharp", "Api", config));
        context.Resolving += (loadContext, name) =>
        {
            if (name.Name is not { } file) return null;
            foreach (var directory in directories)
            {
                var path = Path.Combine(directory, file + ".dll");
                if (File.Exists(path)) return loadContext.LoadFromAssemblyPath(path);
            }
            return null;
        };
    }
}

/// <summary>
/// The persistent compiler as a reload source: the project and the projects it references are evaluated once, a file watcher feeds an incremental
/// compiler per project, and every save becomes either Edit and Continue deltas (method bodies: no assembly swap, no migration) or a complete
/// assembly generation, holding every project's assembly, for the coordinator to swap in.
/// Deltas are a chain, so they are handed out in order and never dropped; a delta that cannot be applied makes the next update a complete assembly.
/// </summary>
internal sealed class ServiceReloadSource : IReloadSource
{
    private static readonly TimeSpan SwapGate = TimeSpan.FromSeconds(10);

    private readonly ReloadSourceContext _context;
    private readonly CompileGroup _service;
    // The newest compiled file of every project of the group, so a swap that rebuilds one project carries the others as they are now.
    private readonly Dictionary<string, byte[]> _files = new();
    private readonly object _lock = new();
    private readonly Queue<(ReloadUpdate Update, Guid? Loads)> _queue = new();
    private readonly CancellationTokenSource _stop = new();
    private DotNetBuildReloadSource? _fallback;
    private long _revision;
    private DateTime _changedAt;
    private string? _baseGeneration;
    private Guid? _gateMvid;
    private long _gateSince;
    private bool _disposed;

    public ServiceReloadSource(ReloadSourceContext context)
    {
        _context = context;
        _baseGeneration = context.InitialGeneration;
        var environment = new Dictionary<string, string>();
        if (context.PackageCache != null) environment["NUGET_PACKAGES"] = context.PackageCache;
        _service = new CompileGroup(new CompilerOptions
        {
            ProjectPath = context.Project,
            Evaluator = new MSBuildProjectEvaluator { Configuration = context.Configuration, EnvironmentVariables = environment },
            CacheDirectory = context.CacheDirectory,
            RuntimeCapabilities = DeltaApplier.RuntimeCapabilities,
        });
        _service.ChangesDetected += OnChangesDetected;
        _service.CompileCompleted += Handle;
    }

    public string Name => _fallback?.Name ?? ReloadSources.Service;
    public bool SupportsDelta => _fallback == null;
    public long Revision => _fallback?.Revision ?? Interlocked.Read(ref _revision);

    public void Start() => _ = Task.Run(StartAsync);

    private async Task StartAsync()
    {
        try
        {
            var first = await _service.InitializeAsync(_stop.Token).ConfigureAwait(false);
            // A generator that cannot load would produce an assembly without the Godot script glue, which swaps in as a game that
            // silently lost its scripts. Better to give up on the in-process compiler. ZHR0001 is an analyzer that failed to load, or no generator
            // loaded while an analyzer file is missing (the whole session then uses dotnet build, without delta updates); ZHR0002 (file absent
            // while other generators did load) is only reported.
            if (first.Diagnostics.FirstOrDefault(d => d.Id == "ZHR0001") is { } loadFailure) throw new InvalidOperationException(loadFailure.Message);
            // The game runs the build it started from, which is not the compiler's image: an unedited game is left alone. The compiler's image is the
            // baseline that deltas chain from, so it is adopted at the first real change, as a complete assembly, and deltas follow it.
            if (first.Kind == CompileKind.Structural) { LogCompiled(first); Remember(first); }
            else Handle(first);
            _service.StructuralOnNextChange();
            // Edits made while the project was being compiled are caught by the check that follows watching.
            _service.StartWatching();
            _ = _service.RequestCompileAsync(null);
            ServiceReloadSourceFactory.Log?.Invoke($"C# hot reload: in-process compiler ready ({first.FormatTimings()}; {first.Generators.Count} generators; {_service.Projects.Count} project(s))");
            foreach (var diagnostic in first.Diagnostics.Where(d => d.Level >= DiagnosticLevel.Warning).Take(5))
                ServiceReloadSourceFactory.Log?.Invoke("C# hot reload: " + diagnostic);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception exception)
        {
            // The compiler could not start (no dotnet, restore failure, broken project): `dotnet build` still works.
            ServiceReloadSourceFactory.Log?.Invoke("C# hot reload: the in-process compiler failed to start, using dotnet build instead: " + exception.Message);
            var fallback = new DotNetBuildReloadSource(_context);
            lock (_lock)
            {
                if (_disposed) { fallback.Dispose(); return; }
                _fallback = fallback;
                _revision++;
            }
            fallback.Start();
        }
    }

    public void RequestBuild()
    {
        if (_fallback != null) { _fallback.RequestBuild(); return; }
        lock (_lock) _changedAt = _changedAt == default ? DateTime.UtcNow : _changedAt;
        _ = _service.RequestStructuralAsync();
    }

    public void RequireSwap(string reason)
    {
        if (_fallback != null) { _fallback.RequireSwap(reason); return; }
        lock (_lock)
        {
            // Deltas made against the assembly that could not take them cannot be applied either.
            var kept = _queue.Where(item => item.Update.Kind != ReloadUpdateKind.Delta).ToArray();
            _queue.Clear();
            foreach (var item in kept) _queue.Enqueue(item);
            _changedAt = _changedAt == default ? DateTime.UtcNow : _changedAt;
        }
        _ = _service.RequestStructuralAsync();
    }

    public ReloadUpdate? TakeLatest()
    {
        if (_fallback != null) return _fallback.TakeLatest();
        lock (_lock)
        {
            if (_gateMvid is { } mvid)
            {
                // Updates after a swap were made against the swapped-in assembly: wait until it is loaded (or the swap was given up).
                if (!IsLoaded(mvid) && System.Diagnostics.Stopwatch.GetElapsedTime(_gateSince) < SwapGate) return null;
                _gateMvid = null;
            }
            if (!_queue.TryDequeue(out var item)) return null;
            if (item.Loads is { } loads)
            {
                _gateMvid = loads;
                _gateSince = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            return item.Update with { Revision = _revision };
        }
    }

    private static bool IsLoaded(Guid mvid)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic) continue;
            try { if (assembly.ManifestModule.ModuleVersionId == mvid) return true; }
            catch (NotSupportedException) { }
        }
        return false;
    }

    private void OnChangesDetected(DateTime firstEventUtc)
    {
        lock (_lock) if (_changedAt == default) _changedAt = firstEventUtc;
    }

    private void Handle(GroupResult result)
    {
        if (_disposed) return;
        DateTime changed;
        lock (_lock) { changed = _changedAt; }
        if (result.Kind == CompileKind.NoChange)
        {
            lock (_lock) if (_queue.Count == 0) _changedAt = default;
            return;
        }
        LogCompiled(result);
        try
        {
            var now = DateTime.UtcNow;
            var started = now - TimeSpan.FromMilliseconds(result.TotalMilliseconds);
            var stages = new ReloadStages
            {
                Watch = changed == default ? TimeSpan.Zero : Max(started - changed),
                Compile = TimeSpan.FromMilliseconds(result.Stage("evaluate") + result.Stage("scan") + result.Stage("parse") + result.Stage("classify") +
                    result.Stage("replace-trees") + result.Stage("load") + result.Stage("generators")),
                Emit = TimeSpan.FromMilliseconds(result.Stage("delta") + result.Stage("emit") + result.Stage("baseline")),
            };
            var diagnostics = result.Diagnostics.Select(d => new ReloadDiagnostic(d.Level.ToString().ToLowerInvariant(), d.Id, d.Message, d.FilePath, d.Line, d.Column)).ToArray();
            switch (result.Kind)
            {
                case CompileKind.Failed:
                    Enqueue(new ReloadUpdate(0, ReloadUpdateKind.Failed)
                    {
                        Diagnostics = diagnostics,
                        Stages = stages,
                        ChangedAtUtc = changed,
                        Reason = DotNetBuildReloadSource.Summarize(diagnostics, result.Reason),
                    }, null, supersede: false);
                    break;
                case CompileKind.Delta:
                    // One delta per changed project; each applies to its own assembly.
                    for (var i = 0; i < result.Results.Count; i++)
                        Enqueue(new ReloadUpdate(0, ReloadUpdateKind.Delta)
                        {
                            Delta = ToDelta(result.Results[i].Delta!),
                            Diagnostics = i == 0 ? diagnostics : Array.Empty<ReloadDiagnostic>(),
                            Stages = i == 0 ? stages : new ReloadStages(),
                            ChangedAtUtc = changed,
                            Reason = "method bodies only",
                        }, null, supersede: false);
                    break;
                default:
                    var publish = System.Diagnostics.Stopwatch.StartNew();
                    Remember(result);
                    var entry = _service.Projects[^1].AssemblyName + ".dll";
                    var directory = GenerationArtifact.PublishFiles(_context.ArtifactDirectory, entry, _files, _baseGeneration);
                    _baseGeneration ??= directory;
                    Enqueue(new ReloadUpdate(0, ReloadUpdateKind.Swap)
                    {
                        GenerationDirectory = directory,
                        Diagnostics = diagnostics,
                        Stages = stages with { Emit = stages.Emit + publish.Elapsed },
                        ChangedAtUtc = changed,
                        Reason = result.Reason,
                    }, result.Results[^1].Image!.Mvid, supersede: true);
                    break;
            }
        }
        catch (Exception exception)
        {
            Enqueue(new ReloadUpdate(0, ReloadUpdateKind.Failed)
            {
                Diagnostics = new[] { new ReloadDiagnostic("error", "IRONRELOAD", exception.Message) },
                ChangedAtUtc = changed,
                Reason = exception.Message,
            }, null, supersede: false);
        }
    }

    // One line per compilation, so a log shows how many builds a process ran.
    private static void LogCompiled(GroupResult result) =>
        ServiceReloadSourceFactory.Log?.Invoke($"C# hot reload: compiled {result.Kind} ({result.TotalMilliseconds:F0} ms) [pid {System.Environment.ProcessId}]");

    private void Remember(GroupResult result)
    {
        foreach (var image in result.Results.Select(r => r.Image!))
        {
            _files[image.AssemblyName + ".dll"] = image.Assembly;
            _files[image.AssemblyName + ".pdb"] = image.Pdb;
        }
    }

    private static TimeSpan Max(TimeSpan span) => span < TimeSpan.Zero ? TimeSpan.Zero : span;

    private void Enqueue(ReloadUpdate update, Guid? loads, bool supersede)
    {
        lock (_lock)
        {
            if (supersede) _queue.Clear(); // a complete assembly contains every edit before it
            _queue.Enqueue((update, loads));
            _revision++;
            _changedAt = default;
        }
    }

    private static ReloadDelta ToDelta(Iron.HotReload.Compiler.DeltaResult delta) => new(
        delta.AssemblyName + ".dll",
        delta.ModuleMvid,
        delta.Metadata,
        delta.IL,
        delta.Pdb,
        delta.UpdatedMethods.Select(m => m.Token).ToArray(),
        delta.ChangedTypeTokens.ToArray(),
        delta.Edits.Select(e => new DeltaEdit(e.Kind switch
        {
            "constructor" or "static constructor" => DeltaEditKind.ConstructorBody,
            "accessor" => DeltaEditKind.AccessorBody,
            _ => DeltaEditKind.MethodBody,
        }, e.ContainingType + "." + e.Name)).ToArray(),
        delta.Generation,
        delta.RequiredCapabilities);

    public void Dispose()
    {
        lock (_lock) { _disposed = true; }
        _stop.Cancel();
        _fallback?.Dispose();
        _service.Dispose();
    }
}
