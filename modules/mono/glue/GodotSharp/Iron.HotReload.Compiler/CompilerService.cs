// Portions Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// Design follows Facepunch/sbox-public engine/Sandbox.Compiling/Compiler/{Compiler.cs,Compiler.Build.cs,Compiler.SyntaxTree.cs,IncrementalCompileState.cs}
// @ d8a8c6cefb6c5a98015e435745b914e911a53f9a: a long-lived compilation that is updated with ReplaceSyntaxTrees, trees reused by content
// hash, references replaced only when they changed, generator state kept between compiles, last good state kept after errors.
// Iron Engine additions Copyright (c) Iron Engine contributors, MIT License.

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Iron.HotReload.Compiler;

/// <summary>
/// A persistent, in-process, incremental C# compiler for one project. After the first (structural) compile, an edit that only changes
/// member bodies is turned into an Edit and Continue delta in about a hundred milliseconds without running MSBuild, source generators or a
/// full emit; any other edit produces a complete new assembly image. Nothing here references Iron.HotReload: callers apply the results.
/// </summary>
public sealed class CompilerService : IDisposable
{
    private sealed class Snapshot
    {
        public required ProjectModel Model;
        public required ImmutableDictionary<string, SyntaxTree> UserTrees;
        public required ImmutableDictionary<string, ulong> Hashes;
        public required ImmutableArray<SyntaxTree> GeneratedTrees;
        public required CSharpCompilation Compilation;
        public required ModuleState Module;
        public required ImmutableDictionary<string, (long Length, long Ticks)> ReferenceStamps;
        public required ImmutableDictionary<string, ulong> InputHashes;
        public required ulong EnvKey;
        public long Sequence;
    }

    private readonly CompilerOptions _options;
    private readonly IProjectEvaluator _evaluator;
    private readonly SourceCache _cache = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, (long Length, long Ticks, MetadataReference Reference)> _references = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _disposed = new();
    private GeneratorHost? _generators;
    private IReadOnlyList<DiagnosticInfo> _generatorLoadDiagnostics = Array.Empty<DiagnosticInfo>();
    private ProjectModel? _generatorModel;
    private Snapshot? _snapshot;
    private long _sequence;

    private readonly object _pumpLock = new();
    private HashSet<string> _pending = new(StringComparer.Ordinal);
    private bool _pendingAll;
    private List<TaskCompletionSource<CompileResult>> _waiters = new();
    private CancellationTokenSource? _inflight;
    private Task? _pump;
    private SourceWatcher? _watcher;

    public CompilerService(CompilerOptions options)
    {
        _options = options;
        _evaluator = options.Evaluator ?? new MSBuildProjectEvaluator();
    }

    /// <summary>Raised after every compile that finished (not for superseded ones), from a thread-pool thread.</summary>
    public event Action<CompileResult>? CompileCompleted;

    /// <summary>
    /// Raised by the file watcher when a batch of changed files was detected, before the compile starts. The argument is the UTC time of the
    /// first file event of the batch (the save itself). Called from a thread-pool thread.
    /// </summary>
    public event Action<DateTime>? ChangesDetected;

    private int _forceStructural;
    // Deltas committed since the generators last ran: what they produce from method bodies no longer describes the compiled code.
    private int _deltasSinceGenerators;

    /// <summary>
    /// Makes the next compile a structural build that produces a complete assembly image even when only bodies changed. Hosts use it when a delta
    /// could not be applied: the next image then contains every edit so far and starts a new delta chain.
    /// </summary>
    public Task<CompileResult> RequestStructuralAsync()
    {
        Interlocked.Exchange(ref _forceStructural, 1);
        return RequestCompileAsync(null);
    }

    public ProjectModel? Project => _snapshot?.Model;
    public CompileResult? LastResult { get; private set; }
    public bool IsInitialized => _snapshot is not null;
    /// <summary>Number of times the project was evaluated through the evaluator.</summary>
    public int EvaluationCount => _evaluations;
    private int _evaluations;

    // ===== public API ==============================================================================================================

    /// <summary>Evaluates the project and performs the first full compile. Safe to call again: it then behaves like <see cref="CompileAsync"/>.</summary>
    public Task<CompileResult> InitializeAsync(CancellationToken cancellationToken = default) => CompileAsync(null, cancellationToken);

    /// <summary>
    /// Compiles pending changes. <paramref name="changedPaths"/> names the files that may have changed (null means check every tracked file).
    /// Throws <see cref="OperationCanceledException"/> if cancelled; the committed state is then untouched.
    /// </summary>
    public async Task<CompileResult> CompileAsync(IReadOnlyCollection<string>? changedPaths = null, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposed.Token);
        var token = linked.Token;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var result = await Task.Run(() => CompileCore(changedPaths, token), token).ConfigureAwait(false);
            LastResult = result;
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Asks for a compile of the given files, coalescing with other requests: a compile in flight is cancelled when newer changes arrive and the
    /// work restarts once with the union of all changed files. The task completes with the result of the compile that covered this request.
    /// </summary>
    public Task<CompileResult> RequestCompileAsync(IEnumerable<string>? paths = null)
    {
        var waiter = new TaskCompletionSource<CompileResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pumpLock)
        {
            if (paths is null || _pendingAll) _pendingAll = true;
            else foreach (var path in paths) _pending.Add(Path.GetFullPath(path));
            if (paths is not null && !paths.Any()) _pendingAll = true;
            _waiters.Add(waiter);
            try { _inflight?.Cancel(); } catch (ObjectDisposedException) { }
            _pump ??= Task.Run(PumpAsync);
        }
        return waiter.Task;
    }

    /// <summary>
    /// Starts watching the project's sources. Every batch of content-changed files is compiled and reported through <see cref="CompileCompleted"/>.
    /// The service must have been initialized.
    /// </summary>
    public void StartWatching()
    {
        var snapshot = _snapshot ?? throw new InvalidOperationException("call InitializeAsync first");
        if (_watcher is not null) return;
        var model = snapshot.Model;
        var watched = new HashSet<string>(model.InputFiles.Concat(model.AdditionalFiles).Concat(model.EditorConfigFiles), StringComparer.Ordinal);
        var watcher = new SourceWatcher(path => IsRelevant(path, watched), changed =>
        {
            try { ChangesDetected?.Invoke(_watcher?.LastBatchStartUtc ?? DateTime.UtcNow); } catch { /* subscriber bugs must not stop the watcher */ }
            _ = RequestCompileAsync(changed.Count == 0 ? null : changed);
        },
            _options.DebounceMilliseconds, _options.IgnoredDirectories);
        var roots = new HashSet<string>(StringComparer.Ordinal) { model.ProjectDirectory };
        foreach (var source in model.SourceFiles) // sources may live outside the project directory (linked files)
        {
            var directory = Path.GetDirectoryName(source)!;
            if (!roots.Any(r => IsUnder(directory, r))) roots.Add(directory);
        }
        foreach (var root in roots) watcher.Watch(root, recursive: true);
        foreach (var input in model.InputFiles.Concat(model.AdditionalFiles).Concat(model.EditorConfigFiles))
        {
            watcher.Always(input);
            var directory = Path.GetDirectoryName(input)!;
            if (!roots.Any(r => IsUnder(directory, r)) && !IsToolchainPath(directory)) watcher.Watch(directory, recursive: false);
            watcher.Prime(input, ContentHash.OfFile(input));
        }
        foreach (var (path, hash) in snapshot.Hashes) watcher.Prime(path, hash);
        _watcher = watcher;
    }

    public void StopWatching()
    {
        _watcher?.Dispose();
        _watcher = null;
    }

    public int WatcherBatchCount => _watcher?.BatchCount ?? 0;

    public void Dispose()
    {
        try { _disposed.Cancel(); } catch (ObjectDisposedException) { }
        StopWatching();
        _gate.Wait();
        try
        {
            _snapshot?.Module.Dispose();
            _snapshot = null;
            _generators?.Dispose();
            _generators = null;
        }
        finally { _gate.Release(); }
    }

    // ===== coalescing pump =========================================================================================================

    private async Task PumpAsync()
    {
        while (true)
        {
            HashSet<string> batch;
            bool all;
            List<TaskCompletionSource<CompileResult>> waiters;
            CancellationTokenSource source;
            lock (_pumpLock)
            {
                if (_pending.Count == 0 && !_pendingAll)
                {
                    _pump = null;
                    return;
                }
                batch = _pending;
                _pending = new HashSet<string>(StringComparer.Ordinal);
                all = _pendingAll;
                _pendingAll = false;
                waiters = _waiters;
                _waiters = new List<TaskCompletionSource<CompileResult>>();
                source = _inflight = new CancellationTokenSource();
            }
            CompileResult? result = null;
            Exception? failure = null;
            try
            {
                result = await CompileAsync(all ? null : batch, source.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!_disposed.IsCancellationRequested)
            {
                // Superseded by newer changes: do the work again with everything accumulated.
                lock (_pumpLock)
                {
                    _pending.UnionWith(batch);
                    if (all) _pendingAll = true;
                    _waiters.InsertRange(0, waiters);
                    if (ReferenceEquals(_inflight, source)) _inflight = null;
                }
                source.Dispose();
                continue;
            }
            catch (OperationCanceledException e)
            {
                failure = e;
            }
            catch (Exception e)
            {
                failure = e;
            }
            lock (_pumpLock)
                if (ReferenceEquals(_inflight, source)) _inflight = null;
            source.Dispose();
            if (result is not null)
            {
                try { CompileCompleted?.Invoke(result); } catch { /* subscriber bugs must not stop the pump */ }
                foreach (var waiter in waiters) waiter.TrySetResult(result);
            }
            else
            {
                foreach (var waiter in waiters) waiter.TrySetException(failure!);
                if (_disposed.IsCancellationRequested)
                {
                    lock (_pumpLock) _pump = null;
                    return;
                }
            }
        }
    }

    // ===== the compile =============================================================================================================

    private sealed class Clock
    {
        private readonly Stopwatch _total = Stopwatch.StartNew();
        private readonly Stopwatch _stage = Stopwatch.StartNew();
        public readonly List<StageTiming> Stages = new();
        public void Mark(string name)
        {
            Stages.Add(new StageTiming(name, _stage.Elapsed.TotalMilliseconds));
            _stage.Restart();
        }
        public double Total => _total.Elapsed.TotalMilliseconds;
    }

    private async Task<CompileResult> CompileCore(IReadOnlyCollection<string>? changedPaths, CancellationToken ct)
    {
        var clock = new Clock();
        var snapshot = _snapshot;
        var reevaluated = false;

        // ---- project (re)evaluation: first compile, or a project input changed, or the Compile glob gained/lost a file ----
        ProjectModel model;
        if (snapshot is null)
        {
            model = await EvaluateAsync(ct).ConfigureAwait(false);
            reevaluated = true;
            clock.Mark("evaluate");
        }
        else
        {
            model = snapshot.Model;
            if (NeedsReevaluation(snapshot, changedPaths))
            {
                model = await EvaluateAsync(ct).ConfigureAwait(false);
                reevaluated = true;
                clock.Mark("evaluate");
            }
        }

        // ---- scan: read + hash the files that may have changed, reusing unchanged syntax trees ----
        var parseKey = model.ParseKey;
        var optionsChanged = snapshot is not null && model.OptionsKey != snapshot.Model.OptionsKey;
        var sourceSet = new HashSet<string>(model.SourceFiles, StringComparer.Ordinal);
        var loaded = new Dictionary<string, LoadedSource>(StringComparer.Ordinal);
        var missing = new List<string>();
        IEnumerable<string> toLoad;
        if (snapshot is null || changedPaths is null || optionsChanged || reevaluated) toLoad = model.SourceFiles;
        else toLoad = changedPaths.Where(sourceSet.Contains);
        var loadList = toLoad.Distinct(StringComparer.Ordinal).ToArray();
        var results = new LoadedSource?[loadList.Length];
        Parallel.For(0, loadList.Length, new ParallelOptions { CancellationToken = ct }, i => results[i] = _cache.Load(loadList[i], model.ParseOptions, parseKey));
        for (var i = 0; i < loadList.Length; i++)
        {
            if (results[i] is { } source) loaded[loadList[i]] = source;
            else missing.Add(loadList[i]);
        }
        clock.Mark("scan");

        // ---- what changed relative to the committed state? ----
        var changedFiles = new List<string>();
        var syntaxErrors = new List<Diagnostic>();
        var refStamps = StampReferences(model);
        bool refsChanged, membershipChanged, envChanged = false;
        if (snapshot is null)
        {
            refsChanged = membershipChanged = false;
            changedFiles.AddRange(loaded.Keys);
        }
        else
        {
            refsChanged = !SameStamps(refStamps, snapshot.ReferenceStamps) || !model.References.SequenceEqual(snapshot.Model.References);
            var oldSources = snapshot.UserTrees.Keys;
            membershipChanged = loaded.Count + missing.Count > 0 && (reevaluated || changedPaths is null) &&
                (!oldSources.ToHashSet(StringComparer.Ordinal).SetEquals(loaded.Keys) || missing.Count > 0);
            if (!reevaluated && changedPaths is not null && missing.Count > 0) membershipChanged = true;
            // The same analyzers restored somewhere else (another NuGet root) are not a change: the generators, their output and the assembly stay the same.
            envChanged = reevaluated && (!SameAnalyzers(snapshot.Model.Analyzers, model.Analyzers) || !model.AdditionalFiles.SequenceEqual(snapshot.Model.AdditionalFiles) ||
                !model.EditorConfigFiles.SequenceEqual(snapshot.Model.EditorConfigFiles));
            foreach (var (path, source) in loaded)
                if (!snapshot.Hashes.TryGetValue(path, out var hash) || hash != source.Hash) changedFiles.Add(path);
            var inputsChanged = ComputeInputHashes(model).Where(p => !snapshot.InputHashes.TryGetValue(p.Key, out var h) || h != p.Value).Any();
            envChanged |= inputsChanged && snapshot.Model.EditorConfigFiles.Concat(snapshot.Model.AdditionalFiles).Any(f => changedPaths is null || changedPaths.Contains(f));
        }
        foreach (var path in changedFiles)
            if (loaded.TryGetValue(path, out var source))
                syntaxErrors.AddRange(source.Tree.GetDiagnostics(ct).Where(d => d.Severity == DiagnosticSeverity.Error));
        clock.Mark("parse");

        if (syntaxErrors.Count > 0)
            return Finish(clock, CompileKind.Failed, changedFiles, reevaluated, reason: "syntax errors", diagnostics: DiagnosticInfo.From(syntaxErrors));

        var forced = snapshot is not null && Volatile.Read(ref _forceStructural) == 1;
        var noStructuralInputs = snapshot is not null && !refsChanged && !membershipChanged && !optionsChanged && !envChanged && !forced;
        if (noStructuralInputs && changedFiles.Count == 0)
        {
            if (reevaluated) CommitModel(snapshot!, model, refStamps);
            return Finish(clock, CompileKind.NoChange, changedFiles, reevaluated);
        }

        // ---- fast path: member bodies only -> Edit and Continue delta ----
        string? reason = null;
        if (noStructuralInputs && _options.EnableDeltas)
        {
            var pairs = new List<(SyntaxTree Old, SyntaxTree New, TreeChange Change)>();
            foreach (var path in changedFiles)
            {
                var change = ChangeClassifier.Classify(snapshot!.UserTrees[path], loaded[path].Tree);
                if (change.Kind == ChangeKind.Structural) { reason = $"{Path.GetFileName(path)}: {change.Reason}"; pairs = null!; break; }
                pairs.Add((snapshot.UserTrees[path], loaded[path].Tree, change));
            }
            clock.Mark("classify");
            if (reason is null)
            {
                var next = snapshot!.Compilation;
                foreach (var (oldTree, newTree, _) in pairs) next = next.ReplaceSyntaxTree(oldTree, newTree);
                var edits = pairs.Where(p => p.Change.Kind == ChangeKind.BodiesOnly).ToArray();
                clock.Mark("replace-trees");
                if (edits.Length == 0)
                {
                    // Comments / whitespace only: nothing to emit, but keep the compilation on the current trees.
                    ct.ThrowIfCancellationRequested();
                    Commit(CloneWith(snapshot, model, loaded, next, snapshot.GeneratedTrees, snapshot.Module, refStamps, snapshot.EnvKey, advance: false));
                    return Finish(clock, CompileKind.NoChange, changedFiles, reevaluated, reason: "only comments or whitespace changed");
                }
                var attempt = snapshot.Module.EmitDelta(snapshot.Compilation, next, edits, _options.AllowDeltaAdditions, ct);
                clock.Mark("delta");
                switch (attempt.Status)
                {
                    case DeltaStatus.Ok:
                        ct.ThrowIfCancellationRequested();
                        snapshot.Module.Advance(attempt.Baseline!);
                        Interlocked.Increment(ref _deltasSinceGenerators);
                        Commit(CloneWith(snapshot, model, loaded, next, snapshot.GeneratedTrees, snapshot.Module, refStamps, snapshot.EnvKey, advance: true));
                        return Finish(clock, CompileKind.Delta, changedFiles, reevaluated, delta: attempt.Delta, diagnostics: DiagnosticInfo.From(attempt.Diagnostics));
                    case DeltaStatus.CompileErrors:
                        return Finish(clock, CompileKind.Failed, changedFiles, reevaluated, reason: "compile errors", diagnostics: DiagnosticInfo.From(attempt.Diagnostics));
                    default:
                        reason = attempt.Reason;
                        break;
                }
            }
        }
        else if (snapshot is not null)
        {
            reason = forced ? "a full assembly was requested" : refsChanged ? "references changed" : membershipChanged ? "source files added or removed" : optionsChanged ? "compilation options changed" :
                envChanged ? "analyzers or analyzer config changed" : "deltas disabled";
        }
        else reason = "initial build";

        if (forced) Interlocked.Exchange(ref _forceStructural, 0);
        return await BuildStructural(clock, snapshot, model, parseKey, loaded, refStamps, optionsChanged || refsChanged || envChanged, changedFiles, reevaluated, reason ?? "structural change", ct).ConfigureAwait(false);
    }

    private async Task<CompileResult> BuildStructural(
        Clock clock, Snapshot? snapshot, ProjectModel model, string parseKey, Dictionary<string, LoadedSource> loaded,
        ImmutableDictionary<string, (long, long)> refStamps, bool environmentChanged, List<string> changedFiles, bool reevaluated, string reason, CancellationToken ct)
    {
        // Every tracked file must be in `loaded` for a full build.
        foreach (var path in model.SourceFiles)
        {
            if (loaded.ContainsKey(path)) continue;
            var source = _cache.Load(path, model.ParseOptions, parseKey);
            if (source is not null) loaded[path] = source;
        }
        var trees = model.SourceFiles.Where(loaded.ContainsKey).Select(p => loaded[p].Tree).ToImmutableArray();
        var newSyntaxErrors = loaded.Values.Where(s => snapshot is null || !snapshot.Hashes.TryGetValue(s.Path, out var h) || h != s.Hash)
            .SelectMany(s => s.Tree.GetDiagnostics(ct).Where(d => d.Severity == DiagnosticSeverity.Error)).ToList();
        if (newSyntaxErrors.Count > 0)
            return Finish(clock, CompileKind.Failed, changedFiles, reevaluated, reason: "syntax errors", diagnostics: DiagnosticInfo.From(newSyntaxErrors));
        clock.Mark("load");

        var references = BuildReferences(model);
        CSharpCompilation input;
        if (snapshot is null || model.OptionsKey != snapshot.Model.OptionsKey)
        {
            input = CSharpCompilation.Create(model.AssemblyName, trees, references, model.CompilationOptions);
        }
        else
        {
            input = snapshot.Compilation.RemoveSyntaxTrees(snapshot.GeneratedTrees);
            var wanted = trees.ToDictionary(t => t.FilePath, StringComparer.Ordinal);
            var removed = snapshot.UserTrees.Where(p => !wanted.ContainsKey(p.Key)).Select(p => p.Value).ToArray();
            if (removed.Length > 0) input = input.RemoveSyntaxTrees(removed);
            var added = trees.Where(t => !snapshot.UserTrees.ContainsKey(t.FilePath)).ToArray();
            if (added.Length > 0) input = input.AddSyntaxTrees(added);
            foreach (var tree in trees)
                if (snapshot.UserTrees.TryGetValue(tree.FilePath, out var old) && !ReferenceEquals(old, tree))
                    input = input.ReplaceSyntaxTree(old, tree);
            if (!snapshot.Model.References.SequenceEqual(model.References) || !SameStamps(refStamps, snapshot.ReferenceStamps))
                input = input.WithReferences(references); // only when the reference set (or one of its files) changed
        }
        clock.Mark("replace-trees");

        // ---- source generators (their previous output is replayed when their inputs did not change) ----
        EnsureGenerators(model);
        var configs = GeneratorHost.CreateOptionsProvider(model.EditorConfigFiles, out var configHash);
        var additional = model.AdditionalFiles.Select(f => (f, SourceCache.TryReadText(f, out _))).Where(p => p.Item2 is not null)
            .Select(p => (AdditionalText)new GeneratorHost.FileText(p.f, p.Item2!)).ToImmutableArray();
        var envKey = ContentHash.Combine(ContentHash.OfStrings(new[] { model.OptionsKey }.Concat(model.Analyzers).Concat(model.References)),
            ContentHash.Combine(configHash, ContentHash.OfStrings(additional.Select(a => a.GetText()!.ToString()))));
        foreach (var (path, (length, ticks)) in refStamps.OrderBy(p => p.Key, StringComparer.Ordinal))
            envKey = ContentHash.Combine(envKey, ContentHash.Combine((ulong)length, (ulong)ticks));
        ulong declKey = 0, textKey = 0;
        foreach (var tree in trees.OrderBy(t => t.FilePath, StringComparer.Ordinal))
        {
            declKey = ContentHash.Combine(declKey, ContentHash.OfStrings(new[] { tree.FilePath }) ^ ChangeClassifier.DeclarationFingerprint(tree));
            textKey = ContentHash.Combine(textKey, loaded[tree.FilePath].Hash);
        }
        var run = _generators!.Execute(input, model.ParseOptions, configs, additional, declKey, textKey, envKey, _options.GeneratorPolicy, ct);
        clock.Mark("generators");

        var full = input.AddSyntaxTrees(run.Trees);
        using var peStream = new MemoryStream();
        using var pdbStream = new MemoryStream();
        var emitOptions = new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb, pdbFilePath: model.AssemblyName + ".pdb");
        var emit = full.Emit(peStream, pdbStream, options: emitOptions, cancellationToken: ct);
        clock.Mark("emit");
        var diagnostics = _generatorLoadDiagnostics
            .Concat(DiagnosticInfo.From(run.Diagnostics.Concat(emit.Diagnostics))).ToArray();
        if (!emit.Success)
            return Finish(clock, CompileKind.Failed, changedFiles, reevaluated, reason: "compile errors", diagnostics: diagnostics, generators: run.Infos);

        var pe = peStream.ToArray();
        var pdb = pdbStream.ToArray();
        ct.ThrowIfCancellationRequested();
        var module = ModuleState.Create(full, pe, pdb);
        clock.Mark("baseline");

        var next = new Snapshot
        {
            Model = model,
            UserTrees = trees.ToImmutableDictionary(t => t.FilePath, StringComparer.Ordinal),
            Hashes = trees.ToImmutableDictionary(t => t.FilePath, t => loaded[t.FilePath].Hash, StringComparer.Ordinal),
            GeneratedTrees = run.Trees,
            Compilation = full,
            Module = module,
            ReferenceStamps = refStamps,
            InputHashes = ComputeInputHashes(model),
            EnvKey = envKey,
            Sequence = Interlocked.Increment(ref _sequence),
        };
        var previous = _snapshot;
        _generators.Commit(run);
        Interlocked.Exchange(ref _deltasSinceGenerators, 0); // the body-reading generators ran against the text that was just compiled
        Commit(next);
        previous?.Module.Dispose();
        var image = new AssemblyImage { AssemblyName = model.AssemblyName, Assembly = pe, Pdb = pdb, Mvid = module.Mvid };
        return Finish(clock, CompileKind.Structural, changedFiles, reevaluated, reason: reason, image: image, diagnostics: diagnostics, generators: run.Infos);
    }

    // ===== helpers =================================================================================================================

    private CompileResult Finish(
        Clock clock, CompileKind kind, List<string> changedFiles, bool reevaluated, string? reason = null, IReadOnlyList<DiagnosticInfo>? diagnostics = null,
        DeltaResult? delta = null, AssemblyImage? image = null, IReadOnlyList<GeneratorRunInfo>? generators = null)
        => new()
        {
            Kind = kind,
            Reason = reason,
            Diagnostics = diagnostics ?? Array.Empty<DiagnosticInfo>(),
            Delta = delta,
            Image = image,
            ChangedFiles = changedFiles.ToArray(),
            Timings = clock.Stages.ToArray(),
            Generators = generators ?? Array.Empty<GeneratorRunInfo>(),
            TotalMilliseconds = clock.Total,
            Sequence = _snapshot?.Sequence ?? 0,
            ProjectReevaluated = reevaluated,
            GeneratedMetadataStale = Volatile.Read(ref _deltasSinceGenerators) > 0,
        };

    private static bool SameStamps(ImmutableDictionary<string, (long, long)> a, ImmutableDictionary<string, (long, long)> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (key, value) in a)
            if (!b.TryGetValue(key, out var other) || other != value) return false;
        return true;
    }

    private void Commit(Snapshot snapshot) => _snapshot = snapshot;

    private void CommitModel(Snapshot snapshot, ProjectModel model, ImmutableDictionary<string, (long, long)> stamps)
    {
        snapshot.Model = model;
        snapshot.ReferenceStamps = stamps;
        snapshot.InputHashes = ComputeInputHashes(model);
    }

    private Snapshot CloneWith(
        Snapshot old, ProjectModel model, Dictionary<string, LoadedSource> loaded, CSharpCompilation compilation, ImmutableArray<SyntaxTree> generated,
        ModuleState module, ImmutableDictionary<string, (long, long)> stamps, ulong envKey, bool advance)
    {
        var trees = old.UserTrees.ToBuilder();
        var hashes = old.Hashes.ToBuilder();
        foreach (var (path, source) in loaded)
            if (trees.ContainsKey(path)) { trees[path] = source.Tree; hashes[path] = source.Hash; }
        return new Snapshot
        {
            Model = model,
            UserTrees = trees.ToImmutable(),
            Hashes = hashes.ToImmutable(),
            GeneratedTrees = generated,
            Compilation = compilation,
            Module = module,
            ReferenceStamps = stamps,
            InputHashes = ComputeInputHashes(model),
            EnvKey = envKey,
            Sequence = advance ? Interlocked.Increment(ref _sequence) : old.Sequence,
        };
    }

    private async Task<ProjectModel> EvaluateAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _evaluations);
        return await _evaluator.EvaluateAsync(_options.ProjectPath, ct).ConfigureAwait(false);
    }

    private bool NeedsReevaluation(Snapshot snapshot, IReadOnlyCollection<string>? changedPaths)
    {
        if (changedPaths is null) return false;
        var model = snapshot.Model;
        foreach (var path in changedPaths)
        {
            if (snapshot.InputHashes.TryGetValue(path, out var known))
            {
                if (ContentHash.OfFile(path) != known) return true;
                continue;
            }
            if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) continue;
            var inModel = snapshot.UserTrees.ContainsKey(path);
            var exists = File.Exists(path);
            if (inModel && !exists) return true; // removed
            if (!inModel && exists && IsUnder(path, model.ProjectDirectory) && !IsIgnoredPath(path, model)) return true; // may have joined the Compile glob
        }
        return false;
    }

    private bool IsIgnoredPath(string path, ProjectModel model)
    {
        var relative = Path.GetRelativePath(model.ProjectDirectory, path);
        var segments = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length - 1; i++)
            if (_options.IgnoredDirectories.Contains(segments[i], StringComparer.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static ImmutableDictionary<string, ulong> ComputeInputHashes(ProjectModel model)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, ulong>(StringComparer.Ordinal);
        foreach (var path in model.InputFiles.Concat(model.EditorConfigFiles).Concat(model.AdditionalFiles))
            builder[path] = ContentHash.OfFile(path) ?? 0;
        return builder.ToImmutable();
    }

    private static ImmutableDictionary<string, (long, long)> StampReferences(ProjectModel model)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, (long, long)>(StringComparer.Ordinal);
        foreach (var reference in model.References)
        {
            try
            {
                var info = new FileInfo(reference);
                builder[reference] = info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : (-1, -1);
            }
            catch (IOException) { builder[reference] = (-1, -1); }
        }
        return builder.ToImmutable();
    }

    private ImmutableArray<MetadataReference> BuildReferences(ProjectModel model)
    {
        var references = ImmutableArray.CreateBuilder<MetadataReference>(model.References.Length);
        foreach (var path in model.References)
        {
            var info = new FileInfo(path);
            if (!info.Exists) continue;
            var length = info.Length;
            var ticks = info.LastWriteTimeUtc.Ticks;
            if (!_references.TryGetValue(path, out var cached) || cached.Length != length || cached.Ticks != ticks)
            {
                cached = (length, ticks, MetadataReference.CreateFromFile(path));
                _references[path] = cached;
            }
            references.Add(cached.Reference);
        }
        return references.ToImmutable();
    }

    private void EnsureGenerators(ProjectModel model)
    {
        if (_generators is not null && _generatorModel is not null && SameAnalyzers(_generatorModel.Analyzers, model.Analyzers))
        {
            // The same analyzers found somewhere else (an editor build restores the packages into its own cache) are still the same generators.
            _generatorModel = model;
            return;
        }
        // Whatever the analyzer load reports (missing file, bad image, load or construction failure) goes on every structural result while it holds.
        var created = new GeneratorHost(model.Analyzers, _options.AdditionalGenerators, _options.IsGeneratorBodyInsensitive, _options.IsGeneratorSkipped);
        if (created.Count == 0 && _generators is { Count: > 0 })
        {
            // Not one generator could be loaded from the new location: keep the working ones rather than emit an assembly without generated code.
            var failures = created.LoadDiagnostics.ToList();
            failures.Add(new DiagnosticInfo(GeneratorHost.NotLoadedId, DiagnosticLevel.Warning,
                $"no source generator could be loaded from the {model.Analyzers.Length} analyzer(s) of the current project evaluation; keeping the {_generators.Count} generator(s) loaded before", null, 0, 0, 0, 0));
            _generatorLoadDiagnostics = failures;
            created.Dispose();
            return;
        }
        _generators?.Dispose();
        _generators = created;
        _generatorLoadDiagnostics = created.LoadDiagnostics.ToList();
        _generatorModel = model;
    }

    private static bool SameAnalyzers(ImmutableArray<string> before, ImmutableArray<string> after)
    {
        if (before.SequenceEqual(after)) return true;
        if (before.Length != after.Length) return false;
        for (var i = 0; i < before.Length; i++)
        {
            if (!string.Equals(Path.GetFileName(before[i]), Path.GetFileName(after[i]), StringComparison.OrdinalIgnoreCase)) return false;
            if (ContentHash.OfFile(before[i]) is not { } hash || hash != ContentHash.OfFile(after[i])) return false;
        }
        return true;
    }

    private static readonly string[] RelevantExtensions = { ".cs", ".csproj", ".props", ".targets", ".editorconfig", ".globalconfig", ".json", ".config", ".additionalfile" };

    private static bool IsRelevant(string path, HashSet<string> explicitFiles)
    {
        if (explicitFiles.Contains(path)) return true;
        var extension = Path.GetExtension(path);
        return RelevantExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) &&
               (extension.Equals(".cs", StringComparison.OrdinalIgnoreCase) || extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(path) is "global.json" or "Directory.Build.props" or "Directory.Build.targets" or "Directory.Packages.props" or "nuget.config" or "NuGet.Config");
    }

    private static bool IsUnder(string path, string directory) =>
        path.StartsWith(directory, StringComparison.Ordinal) && (path.Length == directory.Length || path[directory.Length] == Path.DirectorySeparatorChar);

    private static bool IsToolchainPath(string directory) =>
        directory.Contains($"{Path.DirectorySeparatorChar}dotnet{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
        directory.Contains($"{Path.DirectorySeparatorChar}.nuget{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
}
