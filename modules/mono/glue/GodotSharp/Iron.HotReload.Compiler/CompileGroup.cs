// Portions Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// Design follows Facepunch/sbox-public engine/Sandbox.Compiling/CompileGroup.cs and Compiler.cs @ d8a8c6cefb6c5a98015e435745b914e911a53f9a:
// one compiler per project, built in dependency order, every project's files watched, and the outputs of one change handed over together.
// Iron Engine additions Copyright (c) Iron Engine contributors, MIT License.

using System.Collections.Immutable;
using System.Diagnostics;

namespace Iron.HotReload.Compiler;

/// <summary>
/// What one pass over a <see cref="CompileGroup"/> produced. <see cref="Results"/> are the per-project results to deliver, dependencies first:
/// all of them <see cref="CompileKind.Structural"/> (a complete image of every changed project, to be swapped in together), or all of them
/// <see cref="CompileKind.Delta"/> (in the order they were made), or the failures of a <see cref="CompileKind.Failed"/> pass.
/// </summary>
public sealed class GroupResult
{
    public required CompileKind Kind { get; init; }
    public required IReadOnlyList<CompileResult> Results { get; init; }
    public string? Reason { get; init; }
    public double TotalMilliseconds { get; init; }
    public bool Succeeded => Kind != CompileKind.Failed;
    public IReadOnlyList<DiagnosticInfo> Diagnostics => Results.SelectMany(r => r.Diagnostics).ToArray();
    public IReadOnlyList<GeneratorRunInfo> Generators => Results.SelectMany(r => r.Generators).ToArray();
    public double Stage(string name) => Results.Sum(r => r.Stage(name));
    public string FormatTimings() => string.Join(", ", Results.SelectMany(r => r.Timings).GroupBy(t => t.Stage).Select(g => $"{g.Key} {g.Sum(t => t.Milliseconds):0.#} ms")) + $" (total {TotalMilliseconds:0.#} ms)";
    public override string ToString() => $"{Kind}{(Reason is null ? "" : " (" + Reason + ")")}: {FormatTimings()}";
}

/// <summary>
/// The in-process compiler for a project and the C# projects it references (ProjectReference: sibling class libraries, add-ons). The reference
/// graph is evaluated once; every project gets its own <see cref="CompilerService"/>, compiled in dependency order, and the compiled image of a
/// project stands in for its file when a dependent compiles, so a change in a library recompiles (and type-checks) everything that uses it.
/// A pass delivers its results together: when any project needs a new assembly, every project that has had deltas since its last complete image is
/// emitted again, so the host can swap one consistent set of assemblies in. A project that cannot compile fails the pass and blocks the projects
/// that depend on it; what the other projects produced in the meantime is kept and delivered with the next successful pass.
/// </summary>
public sealed class CompileGroup : IDisposable
{
    private sealed class Member
    {
        public required CompilerService Service;
        public required string Path;
        public required string Output;
        public required ImmutableArray<Member> Dependencies;
        public required HashSet<string> References;
        public HashSet<string> Pending = new(StringComparer.Ordinal);
        public bool PendingAll;
        /// <summary>Deltas were produced since the last complete image: only a new image contains them.</summary>
        public bool Dirty;
        /// <summary>The project references changed while running: the service's baseline is ahead of what the host loaded, so every pass fails until the game restarts.</summary>
        public bool ReferencesChanged;
    }

    private sealed class PrimedEvaluator : IProjectEvaluator
    {
        private readonly IProjectEvaluator _inner;
        private ProjectModel? _model;
        public PrimedEvaluator(IProjectEvaluator inner, ProjectModel model) { _inner = inner; _model = model; }
        public Task<ProjectModel> EvaluateAsync(string projectPath, CancellationToken cancellationToken) =>
            Interlocked.Exchange(ref _model, null) is { } primed ? Task.FromResult(primed) : _inner.EvaluateAsync(projectPath, cancellationToken);
    }

    private readonly CompilerOptions _options;
    private readonly IProjectEvaluator _evaluator;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _disposed = new();
    private readonly CompilePump<GroupResult> _pump;
    private readonly List<(Member Member, CompileResult Result)> _undelivered = new();
    private List<Member> _members = new();
    private ImmutableDictionary<string, AssemblyImage> _images = ImmutableDictionary<string, AssemblyImage>.Empty.WithComparers(StringComparer.Ordinal);
    private SourceWatcher? _watcher;
    private int _forceAll;

    /// <param name="options">The options of the root project; every project of the group is compiled with them (extra generators included).</param>
    public CompileGroup(CompilerOptions options)
    {
        _options = options;
        _evaluator = options.Evaluator ?? new MSBuildProjectEvaluator();
        _pump = new CompilePump<GroupResult>((paths, token) => CompileAsync(paths, token), result => CompileCompleted?.Invoke(result), _disposed.Token);
    }

    /// <summary>Raised after every pass that finished (not for superseded ones), from a thread-pool thread.</summary>
    public event Action<GroupResult>? CompileCompleted;

    /// <summary>Raised by the file watcher when a batch of changed files was detected, with the UTC time of its first event.</summary>
    public event Action<DateTime>? ChangesDetected;

    public bool IsInitialized => _members.Count > 0 && _members[^1].Service.IsInitialized;

    /// <summary>The evaluated projects, dependencies first; the root project is last. Empty before <see cref="InitializeAsync"/>.</summary>
    public IReadOnlyList<ProjectModel> Projects => _members.Select(m => m.Service.Project).Where(p => p is not null).Select(p => p!).ToArray();

    // ===== public API ==============================================================================================================

    /// <summary>Evaluates the reference graph and compiles every project once, dependencies first.</summary>
    public async Task<GroupResult> InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_members.Count == 0) _members = await DiscoverAsync(cancellationToken).ConfigureAwait(false);
        return await CompileAsync(null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Compiles pending changes; <paramref name="changedPaths"/> null means check every tracked file of every project.</summary>
    public async Task<GroupResult> CompileAsync(IReadOnlyCollection<string>? changedPaths = null, CancellationToken cancellationToken = default)
    {
        if (_members.Count == 0) throw new InvalidOperationException("call InitializeAsync first");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposed.Token);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try { return await Task.Run(() => CompileCore(changedPaths, linked.Token), linked.Token).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public Task<GroupResult> RequestCompileAsync(IEnumerable<string>? paths = null) => _pump.Request(paths);

    /// <summary>Makes the next pass emit a complete assembly of every project, even when only bodies changed.</summary>
    public Task<GroupResult> RequestStructuralAsync()
    {
        Interlocked.Exchange(ref _forceAll, 1);
        return _pump.Request(null);
    }

    /// <summary>Makes the first compile that finds a change emit a complete assembly of every changed project; starts no compile.</summary>
    public void StructuralOnNextChange()
    {
        foreach (var member in _members) member.Service.StructuralOnNextChange();
    }

    public void StartWatching()
    {
        if (_watcher is not null) return;
        var watched = new HashSet<string>(_members.SelectMany(m => m.Service.WatchedFiles()), StringComparer.Ordinal);
        var watcher = new SourceWatcher(path => CompilerService.IsRelevant(path, watched), changed =>
        {
            try { ChangesDetected?.Invoke(_watcher?.LastBatchStartUtc ?? DateTime.UtcNow); } catch { /* subscriber bugs must not stop the watcher */ }
            _ = _pump.Request(changed.Count == 0 ? null : changed);
        }, _options.DebounceMilliseconds, _options.IgnoredDirectories);
        foreach (var member in _members) member.Service.WatchInto(watcher);
        _watcher = watcher;
    }

    public void StopWatching()
    {
        _watcher?.Dispose();
        _watcher = null;
    }

    public void Dispose()
    {
        try { _disposed.Cancel(); } catch (ObjectDisposedException) { }
        StopWatching();
        foreach (var member in _members) member.Service.Dispose();
    }

    // ===== the reference graph =====================================================================================================

    private async Task<List<Member>> DiscoverAsync(CancellationToken ct)
    {
        var models = new Dictionary<string, ProjectModel>(StringComparer.Ordinal);
        var root = Path.GetFullPath(_options.ProjectPath);
        var level = new List<string> { root };
        while (level.Count > 0)
        {
            var evaluated = await Task.WhenAll(level.Select(path => _evaluator.EvaluateAsync(path, ct))).ConfigureAwait(false);
            for (var i = 0; i < level.Count; i++) models[level[i]] = evaluated[i];
            level = evaluated.SelectMany(m => m.ProjectReferences).Where(p => !models.ContainsKey(p) && File.Exists(p)).Distinct(StringComparer.Ordinal).ToList();
        }

        // A referenced project joins the group only when the referencing project really consumes the assembly it builds.
        IEnumerable<string> Dependencies(ProjectModel model) => model.ProjectReferences.Where(p => models.TryGetValue(p, out var other) &&
            other.OutputPath.Length > 0 && model.References.Contains(other.OutputPath, StringComparer.Ordinal));
        var members = new Dictionary<string, Member>(StringComparer.Ordinal);
        var order = new List<Member>();
        Member Visit(string path)
        {
            if (members.TryGetValue(path, out var known)) return known;
            var model = models[path];
            var dependencies = Dependencies(model).Select(Visit).ToImmutableArray();
            var member = new Member
            {
                Service = new CompilerService(_options.ForProject(path, new PrimedEvaluator(_evaluator, model))),
                Path = path,
                Output = model.OutputPath,
                Dependencies = dependencies,
                References = model.ProjectReferences.ToHashSet(StringComparer.Ordinal),
            };
            members[path] = member;
            order.Add(member);
            return member;
        }
        Visit(root);
        return order;
    }

    // ===== a pass ===================================================================================================================

    private async Task<GroupResult> CompileCore(IReadOnlyCollection<string>? paths, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        if (Interlocked.Exchange(ref _forceAll, 0) == 1)
            foreach (var member in _members) member.Service.ForceStructural(); // each service keeps the flag until it has built a complete image
        var normalized = paths?.Select(Path.GetFullPath).ToArray();
        foreach (var member in _members)
        {
            if (normalized is null) member.PendingAll = true;
            else member.Pending.UnionWith(normalized);
        }

        var failures = await Pass(ct).ConfigureAwait(false);
        if (failures is null && _undelivered.Any(u => u.Result.Kind == CompileKind.Structural))
        {
            // The swap replaces the whole set of assemblies: a project whose deltas only live in the running process needs its complete image in it.
            var dirty = _members.Where(m => m.Dirty).ToList();
            foreach (var member in dirty) member.Service.ForceStructural();
            if (dirty.Count > 0) failures = await Pass(ct).ConfigureAwait(false);
        }
        if (failures is not null)
            return new GroupResult { Kind = CompileKind.Failed, Results = failures, Reason = failures[0].Reason, TotalMilliseconds = watch.Elapsed.TotalMilliseconds };

        var delivered = _undelivered.Select(u => u).ToList();
        _undelivered.Clear();
        var anyStructural = delivered.Any(u => u.Result.Kind == CompileKind.Structural);
        // The swap carries the compiler's image of every project, also of those that were not rebuilt: none of them waits for a first change any more.
        if (anyStructural) foreach (var member in _members) member.Service.ClearStructuralOnNextChange();
        var results = (anyStructural ? delivered.OrderBy(u => _members.IndexOf(u.Member)) : delivered.AsEnumerable()).Select(u => u.Result).ToArray();
        var reason = results.Length == 1 ? results[0].Reason : string.Join("; ", delivered.Select(u => $"{Path.GetFileNameWithoutExtension(u.Member.Path)}: {u.Result.Reason}"));
        return new GroupResult
        {
            Kind = results.Length == 0 ? CompileKind.NoChange : anyStructural ? CompileKind.Structural : CompileKind.Delta,
            Results = results,
            Reason = reason,
            TotalMilliseconds = watch.Elapsed.TotalMilliseconds,
        };
    }

    /// <summary>Compiles every project once, dependencies first. Returns the failures, or null when every project that was compiled succeeded.</summary>
    private async Task<List<CompileResult>?> Pass(CancellationToken ct)
    {
        List<CompileResult>? failures = null;
        var blocked = new HashSet<Member>();
        foreach (var member in _members)
        {
            if (member.Dependencies.Any(blocked.Contains))
            {
                blocked.Add(member); // keeps its pending files for the pass after the dependency compiles again
                continue;
            }
            var result = member.ReferencesChanged ? null : await member.Service.CompileAsync(member.PendingAll ? null : member.Pending.ToArray(), ct).ConfigureAwait(false);
            member.PendingAll = false;
            member.Pending.Clear();
            if (result is { ProjectReevaluated: true } && !member.Service.Project!.ProjectReferences.ToHashSet(StringComparer.Ordinal).SetEquals(member.References))
                member.ReferencesChanged = true;
            if (member.ReferencesChanged)
                result = new CompileResult
                {
                    Kind = CompileKind.Failed,
                    Reason = "the project references changed",
                    Diagnostics = new[] { new DiagnosticInfo("ZHR0004", DiagnosticLevel.Error,
                        "The project references of " + Path.GetFileName(member.Path) + " changed: restart the game to reload them.", member.Path, 0, 0, 0, 0) },
                };
            switch (result!.Kind)
            {
                case CompileKind.Failed:
                    (failures ??= new()).Add(result);
                    blocked.Add(member);
                    break;
                case CompileKind.Structural:
                    // A complete image holds every earlier edit of the project.
                    _undelivered.RemoveAll(u => u.Member == member);
                    _undelivered.Add((member, result));
                    member.Dirty = false;
                    _images = _images.SetItem(member.Output, result.Image!);
                    foreach (var other in _members) other.Service.SetReferenceImages(_images);
                    break;
                case CompileKind.Delta:
                    _undelivered.Add((member, result));
                    member.Dirty = true;
                    break;
            }
        }
        return failures;
    }
}
