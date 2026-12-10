// Portions Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// Design follows Facepunch/sbox-public engine/Sandbox.Compiling/Compiler/{Compiler.cs,Compiler.Build.cs,Compiler.SyntaxTree.cs,IncrementalCompileState.cs}
// @ 342a97b8 (the unreadable-source failure of 81484367 is ported): a long-lived compilation that is updated with ReplaceSyntaxTrees, trees reused by content
// hash, references replaced only when they changed, generator state kept between compiles, last good state kept after errors.
// Iron Engine additions Copyright (c) Iron Engine contributors, MIT License.

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using System.Text;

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
        /// <summary>Hash of the embedded resources the committed image carries.</summary>
        public required ulong ResourceKey;
        public long Sequence;
    }

    private readonly CompilerOptions _options;
    private readonly HashSet<string> _runtimeCapabilities;
    private readonly IProjectEvaluator _evaluator;
    private readonly SourceCache _cache = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, (long Length, long Ticks, MetadataReference Reference)> _references = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _disposed = new();
    private readonly CompileCache? _compileCache;
    private GeneratorHost? _generators;
    // Files of the compiles that failed since the last one that did not: a failure leaves the committed state alone, so the next compile must read them
    // again even when it is asked about other files only. Used under _gate.
    private readonly HashSet<string> _failedPaths = new(StringComparer.Ordinal);
    private IReadOnlyList<DiagnosticInfo> _generatorLoadDiagnostics = Array.Empty<DiagnosticInfo>();
    private ProjectModel? _generatorModel;
    private Snapshot? _snapshot;
    private long _sequence;
    // Assemblies compiled in memory that replace the files a reference path names (set by CompileGroup for ProjectReferences).
    private ImmutableDictionary<string, AssemblyImage> _referenceImages = ImmutableDictionary<string, AssemblyImage>.Empty.WithComparers(StringComparer.Ordinal);

    private readonly CompilePump<CompileResult> _pump;
    private SourceWatcher? _watcher;

    public CompilerService(CompilerOptions options)
    {
        _options = options;
        _runtimeCapabilities = options.RuntimeCapabilities.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        _evaluator = options.Evaluator ?? new MSBuildProjectEvaluator();
        _pump = new CompilePump<CompileResult>((paths, token) => CompileAsync(paths, token), result => CompileCompleted?.Invoke(result), _disposed.Token);
        if (options.CacheDirectory is { } cache) _compileCache = new CompileCache(cache, options.CacheLimitBytes);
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
        ForceStructural();
        return RequestCompileAsync(null);
    }

    internal void ForceStructural() => Interlocked.Exchange(ref _forceStructural, 1);

    private int _structuralOnChange;

    /// <summary>
    /// Makes the first compile that finds a changed file a structural build, and starts no compile itself: a compile that finds nothing changed stays
    /// <see cref="CompileKind.NoChange"/>. A host that runs another build than the compiler's first image uses it to adopt that image at the first real edit.
    /// </summary>
    public void StructuralOnNextChange() => Interlocked.Exchange(ref _structuralOnChange, 1);

    internal void ClearStructuralOnNextChange() => Interlocked.Exchange(ref _structuralOnChange, 0);

    /// <summary>Replaces the files that <paramref name="images"/> names by compiled images: the next compile references them and, when one differs, rebuilds.</summary>
    internal void SetReferenceImages(ImmutableDictionary<string, AssemblyImage> images) => Volatile.Write(ref _referenceImages, images);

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
            if (changedPaths is not null && _failedPaths.Count > 0) changedPaths = changedPaths.Union(_failedPaths, StringComparer.Ordinal).ToArray();
            var result = await Task.Run(() => CompileCore(changedPaths, token), token).ConfigureAwait(false);
            if (result.Kind != CompileKind.Failed) _failedPaths.Clear();
            else
            {
                _failedPaths.UnionWith(result.ChangedFiles);
                if (changedPaths is not null) _failedPaths.UnionWith(changedPaths);
            }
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
    public Task<CompileResult> RequestCompileAsync(IEnumerable<string>? paths = null) => _pump.Request(paths);

    /// <summary>
    /// Starts watching the project's sources. Every batch of content-changed files is compiled and reported through <see cref="CompileCompleted"/>.
    /// The service must have been initialized.
    /// </summary>
    public void StartWatching()
    {
        if (_watcher is not null) return;
        var watched = new HashSet<string>(WatchedFiles(), StringComparer.Ordinal);
        var watcher = new SourceWatcher(path => IsRelevant(path, watched), changed =>
        {
            try { ChangesDetected?.Invoke(_watcher?.LastBatchStartUtc ?? DateTime.UtcNow); } catch { /* subscriber bugs must not stop the watcher */ }
            _ = RequestCompileAsync(changed.Count == 0 ? null : changed);
        },
            _options.DebounceMilliseconds, _options.IgnoredDirectories);
        WatchInto(watcher);
        _watcher = watcher;
    }

    /// <summary>Files other than .cs sources whose change matters (project inputs, analyzer config, additional files, embedded resources).</summary>
    internal IEnumerable<string> WatchedFiles()
    {
        var model = (_snapshot ?? throw new InvalidOperationException("call InitializeAsync first")).Model;
        return model.InputFiles.Concat(model.AdditionalFiles).Concat(model.EditorConfigFiles).Concat(model.Resources.Select(r => r.Path));
    }

    /// <summary>Registers this project's source directories and input files with <paramref name="watcher"/> and primes the content hashes.</summary>
    internal void WatchInto(SourceWatcher watcher)
    {
        var snapshot = _snapshot ?? throw new InvalidOperationException("call InitializeAsync first");
        var model = snapshot.Model;
        var roots = new HashSet<string>(StringComparer.Ordinal) { model.ProjectDirectory };
        foreach (var source in model.SourceFiles) // sources may live outside the project directory (linked files)
        {
            var directory = Path.GetDirectoryName(source)!;
            if (!roots.Any(r => IsUnder(directory, r))) roots.Add(directory);
        }
        foreach (var root in roots) watcher.Watch(root, recursive: true);
        foreach (var input in WatchedFiles())
        {
            watcher.Always(input);
            var directory = Path.GetDirectoryName(input)!;
            if (!roots.Any(r => IsUnder(directory, r)) && !IsToolchainPath(directory)) watcher.Watch(directory, recursive: false);
            watcher.Prime(input, ContentHash.OfFile(input));
        }
        foreach (var (path, hash) in snapshot.Hashes) watcher.Prime(path, hash);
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
        var images = Volatile.Read(ref _referenceImages);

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

        // A file that exists but cannot be read (still locked, no permission) must fail the compile: without it the assembly would lack its types.
        var unreadable = missing.Where(File.Exists).ToArray();
        if (unreadable.Length > 0)
            return Finish(clock, CompileKind.Failed, unreadable.ToList(), reevaluated, reason: "source file unreadable",
                diagnostics: unreadable.Select(f => new DiagnosticInfo("ZHR0005", DiagnosticLevel.Error, "couldn't read " + f, f, 0, 0, 0, 0)).ToArray());

        // ---- what changed relative to the committed state? ----
        var changedFiles = new List<string>();
        var syntaxErrors = new List<Diagnostic>();
        var refStamps = StampReferences(model, images);
        bool refsChanged, membershipChanged, envChanged = false, resourcesChanged = false;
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

        // Embedded resources are only re-read when the project was evaluated again (a .resx is regenerated by MSBuild, and every resource file is an input).
        ImmutableArray<(string Name, byte[] Bytes)> resources = default;
        if (snapshot is null || reevaluated)
        {
            if (!TryReadResources(model, out resources, out var absent))
                return Finish(clock, CompileKind.Failed, changedFiles, reevaluated, reason: "embedded resource missing",
                    diagnostics: new[] { new DiagnosticInfo("ZHR0003", DiagnosticLevel.Error, "embedded resource file not found: " + absent, absent, 0, 0, 0, 0) });
            if (snapshot is not null && ResourceKey(resources) != snapshot.ResourceKey) { envChanged = true; resourcesChanged = true; }
        }

        var requested = snapshot is not null && Volatile.Read(ref _forceStructural) == 1;
        var adopting = snapshot is not null && !requested && changedFiles.Count > 0 && Volatile.Read(ref _structuralOnChange) == 1;
        var forced = requested || adopting;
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
                var attempt = snapshot.Module.EmitDelta(snapshot.Compilation, next, edits, _runtimeCapabilities, ct);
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
            reason = requested ? "a full assembly was requested" : adopting ? "first change: the compiler's build replaces the one the game started from" : refsChanged ? "references changed" : membershipChanged ? "source files added or removed" : optionsChanged ? "compilation options changed" :
                resourcesChanged ? "embedded resources changed" : envChanged ? "analyzers or analyzer config changed" : "deltas disabled";
        }
        else reason = "initial build";

        if (forced) Interlocked.Exchange(ref _forceStructural, 0);
        var built = await BuildStructural(clock, snapshot, model, parseKey, loaded, refStamps, images, resources, optionsChanged || refsChanged || envChanged, changedFiles, reevaluated, reason ?? "structural change", ct).ConfigureAwait(false);
        // A complete image ends the wait for the first change; a failed build does not: the game still runs the build it started from.
        if (built.Kind != CompileKind.Failed) Interlocked.Exchange(ref _structuralOnChange, 0);
        return built;
    }

    private async Task<CompileResult> BuildStructural(
        Clock clock, Snapshot? snapshot, ProjectModel model, string parseKey, Dictionary<string, LoadedSource> loaded,
        ImmutableDictionary<string, (long, long)> refStamps, ImmutableDictionary<string, AssemblyImage> images, ImmutableArray<(string Name, byte[] Bytes)> resources,
        bool environmentChanged, List<string> changedFiles, bool reevaluated, string reason, CancellationToken ct)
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

        if (resources.IsDefault && !TryReadResources(model, out resources, out var missing))
            return Finish(clock, CompileKind.Failed, changedFiles, reevaluated, reason: "embedded resource missing",
                diagnostics: new[] { new DiagnosticInfo("ZHR0003", DiagnosticLevel.Error, "embedded resource file not found: " + missing, missing, 0, 0, 0, 0) });
        var references = BuildReferences(model, images);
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
        var cacheKey = _compileCache is null ? null : CacheKey(model, trees, images, resources, additional, configHash);
        var hit = snapshot is null && cacheKey is not null ? _compileCache!.TryGet(cacheKey) : null;
        GeneratorHost.Run? run = null;
        ImmutableArray<SyntaxTree> generated;
        CSharpCompilation full;
        byte[] pe, pdb;
        DiagnosticInfo[] diagnostics;
        IReadOnlyList<GeneratorRunInfo> infos = Array.Empty<GeneratorRunInfo>();
        if (hit is not null)
        {
            // Same inputs as an earlier compile: its image and generator output are what the compiler would produce again.
            generated = hit.Generated.Select(g => CSharpSyntaxTree.ParseText(SourceText.From(g.Text, Encoding.UTF8), model.ParseOptions, g.Path)).ToImmutableArray();
            full = input.AddSyntaxTrees(generated);
            (pe, pdb) = (hit.Assembly, hit.Pdb);
            diagnostics = _generatorLoadDiagnostics.ToArray();
            reason = "restored from the compile cache";
            clock.Mark("cache");
        }
        else
        {
            run = _generators!.Execute(input, model.ParseOptions, configs, additional, declKey, textKey, envKey, _options.GeneratorPolicy, ct);
            clock.Mark("generators");

            generated = run.Trees;
            full = input.AddSyntaxTrees(generated);
            using var peStream = new MemoryStream();
            using var pdbStream = new MemoryStream();
            var emitOptions = new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb, pdbFilePath: model.AssemblyName + ".pdb");
            var manifest = resources.Select(r => new ResourceDescription(r.Name, () => new MemoryStream(r.Bytes), isPublic: true)).ToArray();
            var emit = full.Emit(peStream, pdbStream, manifestResources: manifest, options: emitOptions, cancellationToken: ct);
            clock.Mark("emit");
            diagnostics = _generatorLoadDiagnostics.Concat(DiagnosticInfo.From(run.Diagnostics.Concat(emit.Diagnostics))).ToArray();
            infos = run.Infos;
            if (!emit.Success)
                return Finish(clock, CompileKind.Failed, changedFiles, reevaluated, reason: "compile errors", diagnostics: diagnostics, generators: infos);
            pe = peStream.ToArray();
            pdb = pdbStream.ToArray();
            // An image built while a generator failed would be served again at every start: only complete outputs are kept.
            if (!run.Diagnostics.Any(d => d.Id is "ZHR0002" or "CS8784" or "CS8785"))
                _compileCache?.Put(cacheKey!, new CachedCompile(pe, pdb, generated.Select(t => new CachedSource(t.FilePath, t.GetText().ToString())).ToArray()));
        }
        ct.ThrowIfCancellationRequested();
        var module = ModuleState.Create(full, pe, pdb);
        clock.Mark("baseline");

        var next = new Snapshot
        {
            Model = model,
            UserTrees = trees.ToImmutableDictionary(t => t.FilePath, StringComparer.Ordinal),
            Hashes = trees.ToImmutableDictionary(t => t.FilePath, t => loaded[t.FilePath].Hash, StringComparer.Ordinal),
            GeneratedTrees = generated,
            Compilation = full,
            Module = module,
            ReferenceStamps = refStamps,
            InputHashes = ComputeInputHashes(model),
            EnvKey = envKey,
            ResourceKey = ResourceKey(resources),
            Sequence = Interlocked.Increment(ref _sequence),
        };
        var previous = _snapshot;
        if (run is not null) _generators!.Commit(run);
        Interlocked.Exchange(ref _deltasSinceGenerators, 0); // the body-reading generators ran against the text that was just compiled
        Commit(next);
        previous?.Module.Dispose();
        var image = new AssemblyImage { AssemblyName = model.AssemblyName, Assembly = pe, Pdb = pdb, Mvid = module.Mvid };
        return Finish(clock, CompileKind.Structural, changedFiles, reevaluated, reason: reason, image: image, diagnostics: diagnostics, generators: infos);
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
            ResourceKey = old.ResourceKey,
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

    private static ImmutableDictionary<string, (long, long)> StampReferences(ProjectModel model, ImmutableDictionary<string, AssemblyImage> images)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, (long, long)>(StringComparer.Ordinal);
        foreach (var reference in model.References)
        {
            if (images.TryGetValue(reference, out var image)) { builder[reference] = ImageStamp(image); continue; }
            try
            {
                var info = new FileInfo(reference);
                builder[reference] = info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : (-1, -1);
            }
            catch (IOException) { builder[reference] = (-1, -1); }
        }
        return builder.ToImmutable();
    }

    // A compiled image has no file stamp: its length and the start of its MVID say whether it is the same build.
    private static (long, long) ImageStamp(AssemblyImage image) => (image.Assembly.Length, BitConverter.ToInt64(image.Mvid.ToByteArray()));

    private ImmutableArray<MetadataReference> BuildReferences(ProjectModel model, ImmutableDictionary<string, AssemblyImage> images)
    {
        var references = ImmutableArray.CreateBuilder<MetadataReference>(model.References.Length);
        foreach (var path in model.References)
        {
            long length, ticks;
            AssemblyImage? image = images.GetValueOrDefault(path);
            if (image is not null) (length, ticks) = ImageStamp(image);
            else
            {
                var info = new FileInfo(path);
                if (!info.Exists) continue;
                (length, ticks) = (info.Length, info.LastWriteTimeUtc.Ticks);
            }
            if (!_references.TryGetValue(path, out var cached) || cached.Length != length || cached.Ticks != ticks)
            {
                cached = (length, ticks, image is not null ? MetadataReference.CreateFromImage(image.Assembly, filePath: path) : MetadataReference.CreateFromFile(path));
                _references[path] = cached;
            }
            references.Add(cached.Reference);
        }
        return references.ToImmutable();
    }

    private static bool TryReadResources(ProjectModel model, out ImmutableArray<(string Name, byte[] Bytes)> resources, out string missing)
    {
        var builder = ImmutableArray.CreateBuilder<(string, byte[])>(model.Resources.Length);
        missing = "";
        foreach (var resource in model.Resources)
        {
            try { builder.Add((resource.Name, File.ReadAllBytes(resource.Path))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                missing = resource.Path;
                resources = default;
                return false;
            }
        }
        resources = builder.ToImmutable();
        return true;
    }

    private static ulong ResourceKey(ImmutableArray<(string Name, byte[] Bytes)> resources)
    {
        var key = 0UL;
        foreach (var (name, bytes) in resources)
            key = ContentHash.Combine(ContentHash.Combine(key, ContentHash.FastHash64(name)), System.IO.Hashing.XxHash3.HashToUInt64(bytes));
        return key;
    }

    /// <summary>Hashes everything that decides the emitted image, so an entry found by it can never be stale.</summary>
    private string CacheKey(
        ProjectModel model, ImmutableArray<SyntaxTree> trees, ImmutableDictionary<string, AssemblyImage> images,
        ImmutableArray<(string Name, byte[] Bytes)> resources, ImmutableArray<AdditionalText> additional, ulong configHash)
    {
        var key = new CompileCache.Key().Add(model.ProjectPath).Add(model.AssemblyName).Add(model.OptionsKey);
        foreach (var tree in trees)
            key.Add(tree.FilePath).Add(tree.GetText().GetChecksum().AsSpan());
        foreach (var reference in model.References)
        {
            if (images.TryGetValue(reference, out var image)) key.Add(reference).Add(image.Mvid.ToByteArray());
            else key.AddReference(reference);
        }
        foreach (var analyzer in model.Analyzers) key.Add(Path.GetFileName(analyzer)).Add(File.Exists(analyzer) ? System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(analyzer)) : Array.Empty<byte>());
        foreach (var identity in _generators!.Identities) key.Add(identity);
        key.Add((long)configHash);
        foreach (var file in additional) key.Add(file.Path).Add(file.GetText()!.GetChecksum().AsSpan());
        foreach (var (name, bytes) in resources) key.Add(name).Add(System.Security.Cryptography.SHA256.HashData(bytes));
        return key.Finish();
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
        var loadDiagnostics = created.LoadDiagnostics.ToList();
        // Analyzer files that are gone and nothing loaded before: the assembly would lack its generated code. Same id as a failed load, so the editor falls back to `dotnet build`.
        if (created.Count == 0 && model.Analyzers.Count(a => !File.Exists(a)) is > 0 and var absent)
            loadDiagnostics.Add(new DiagnosticInfo(GeneratorHost.LoadFailedId, DiagnosticLevel.Warning,
                $"no source generator could be loaded: {absent} of the {model.Analyzers.Length} analyzer file(s) of the project are missing", null, 0, 0, 0, 0));
        _generatorLoadDiagnostics = loadDiagnostics;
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

    internal static bool IsRelevant(string path, HashSet<string> explicitFiles)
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
