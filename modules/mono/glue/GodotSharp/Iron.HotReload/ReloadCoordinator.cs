using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Iron.HotReload;

public sealed class ReloadCoordinator : IDisposable
{
    private Generation? _active;
    private readonly List<WeakReference> _retiring = new();
    private long _retiredAt;
    private bool _faulted;
    private bool _disposed;
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly Assembly[] _shared;
    private readonly List<IReloadRoot> _roots = new();
    private readonly List<IReloadParticipant> _participants = new();
    private readonly List<IReloadAdapter> _adapters = new();
    private readonly List<Type> _closedTypes = new();
    private readonly List<IDisposable> _faultedLeases = new();
    private readonly Action<Exception> _reportError;
    public IReloadHost? Host { get; set; }

    /// <summary>How the live object graph is migrated. Lenient (the default) behaves like s&amp;box hotload.</summary>
    public MigrationOptions Options { get; set; } = MigrationOptions.Default;

    /// <summary>
    /// How many outgoing generations may still be alive (held by running async work, threads or timers) before
    /// another reload is refused. A strict coordinator allows one.
    /// </summary>
    public int MaxRetainedGenerations { get => _maxRetained ?? (Options.Strict ? 1 : 4); set => _maxRetained = value; }
    private int? _maxRetained;

    public string ActiveGeneration => _active?.Id ?? "";
    /// <summary>Every assembly of the active generation (the ones a delta can be applied to).</summary>
    public Assembly[] ActiveAssemblies => _active?.Assemblies ?? throw new ObjectDisposedException(nameof(ReloadCoordinator));
    public Assembly EntryAssembly => _active?.Entry ?? throw new ObjectDisposedException(nameof(ReloadCoordinator));

    public ReloadCoordinator(Generation active, Action<Exception> reportError, params Assembly[] shared)
    {
        _active = active;
        _shared = shared;
        _reportError = reportError;
    }

    public void AddRoot(IReloadRoot root) { CheckThread(); _roots.Add(root); }
    public void RemoveRoot(IReloadRoot root) { CheckThread(); _roots.Remove(root); }
    public void AddParticipant(IReloadParticipant participant) { CheckThread(); _participants.Add(participant); }
    public void AddAdapter(IReloadAdapter adapter) { CheckThread(); _adapters.Add(adapter); }
    public void TrackClosedType(Type type)
    {
        CheckThread();
        if (!type.IsConstructedGenericType || type.ContainsGenericParameters)
            throw new ArgumentException("Expected a closed generic type.", nameof(type));
        if (!_closedTypes.Contains(type)) _closedTypes.Add(type);
    }

    public ReloadResult Reload(string completedGeneration)
    {
        CheckThread();
        if (_faulted)
            return Result(ReloadStatus.Faulted, "", "The previous reload failed to roll back. Restart is required.", TimeSpan.Zero);
        if (!CanRetire())
            return Result(ReloadStatus.Rejected, "", "The outgoing assembly context is still retained. Resolve its roots or restart before reloading again.", TimeSpan.Zero);

        // A swap and an Edit and Continue delta never overlap (the delta applier takes the same lease).
        if (!ReloadSerialization.TryBegin("swap", out var serial))
            return Result(ReloadStatus.WaitingForSafePoint, "", "Another reload is in progress (" + ReloadSerialization.CurrentOwner + ").", TimeSpan.Zero);
        var leases = new Stack<IDisposable>();
        var timer = Stopwatch.StartNew();
        var outgoing = _active!;
        MethodInfo[] failureHooks = [];
        ReloadResult result;
        try
        {
            // The game stops its own work before the pause: a worker it waits for may itself need the gate to finish.
            foreach (var hook in outgoing.StaticHooks<BeforeReloadAttribute>()) Invoke(hook);
            failureHooks = outgoing.StaticHooks<ReloadFailedAttribute>();
            result = PauseAndSwap(completedGeneration, timer, leases);
        }
        catch (AggregateException exception)
        {
            _faulted = true;
            result = Result(ReloadStatus.Faulted, "", exception.ToString(), timer.Elapsed);
        }
        catch (Exception exception)
        {
            result = Result(ReloadStatus.Rejected, "", exception.Message, timer.Elapsed);
        }
        finally
        {
            serial.Dispose();
            while (leases.TryPop(out var lease))
            {
                if (_faulted) { _faultedLeases.Add(lease); continue; }
                try { lease.Dispose(); }
                catch (Exception exception) { _faulted = true; _reportError(exception); }
            }
        }
        // The old generation is still the active one after a rollback, so its hooks can restart what the before hooks stopped.
        if (result.Status != ReloadStatus.Applied && !_faulted && ReferenceEquals(_active, outgoing))
            foreach (var hook in failureHooks) Invoke(hook);
        return result;
    }

    private ReloadResult PauseAndSwap(string completedGeneration, Stopwatch timer, Stack<IDisposable> leases)
    {
        foreach (var participant in _participants.Concat(HotReload.GetParticipants()).Distinct())
        {
            if (!participant.TryPause(out var lease))
            {
                lease?.Dispose();
                return Result(ReloadStatus.WaitingForSafePoint, "", "Managed work has not reached a safe point.", timer.Elapsed);
            }
            if (lease == null)
                throw new InvalidOperationException("Paused participants must return a lease.");
            leases.Push(lease);
        }
        return Swap(completedGeneration, timer);
    }

    // A game hook must never fail or abort a reload.
    private void Invoke(MethodInfo hook)
    {
        try { hook.Invoke(null, null); }
        catch (Exception exception) { _reportError(exception is TargetInvocationException { InnerException: { } inner } ? inner : exception); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private ReloadResult Swap(string directory, Stopwatch timer)
    {
        Generation? candidate = null;
        MigrationContext? context = null;
        var committed = false;
        var stages = new Dictionary<string, double>();
        var stage = Stopwatch.StartNew();
        void Mark(string name) { stages[name] = stage.Elapsed.TotalMilliseconds; stage.Restart(); }
        try
        {
            candidate = Generation.Load(directory, _shared);
            Mark("load");
            var warnings = new List<string>();
            warnings.AddRange(_active!.ValidateCooperativeExecution(Options));
            foreach (var warning in candidate.ValidateCooperativeExecution(Options))
                if (!warnings.Contains(warning)) warnings.Add(warning);
            var closedTypes = _closedTypes.Concat(_active.ReferencedGenericStatics()).Distinct().ToArray();
            // Validate candidate generic access before its code can be published.
            _ = candidate.ReferencedGenericStatics().ToArray();
            Mark("validate");
            context = new MigrationContext(candidate.ReplacementsFor(_active!), Options, _adapters.Concat(HotReload.GetAdapters()).ToArray());
            using var transaction = new ReloadTransaction();
            Mark("setup");
            transaction.Prepare(_roots.Concat(HotReload.GetRoots()), context);
            Mark("roots");
            var staticTypes = _active!.StaticRootTypes().Where(t => Host?.OwnsStaticType(t) != true).Concat(closedTypes).ToArray();
            foreach (var (field, value) in context.PrepareStatics(staticTypes))
                transaction.Stage(new StaticRoot(field), value);
            Mark("statics");
            Host?.Prepare(_active!, candidate, context, transaction);
            Mark("host");
            // Continuations and other writes into persistent objects commit with the roots, or not at all.
            foreach (var (root, value) in context.DeferredWrites.ToArray())
                transaction.Stage(root, value);
            var newClosedTypes = closedTypes.Select(context.MapType).ToArray();
            Mark("map");
            transaction.Commit();
            committed = true;
            Mark("commit");
            // From here the candidate is the active generation: nothing below may report the reload as rejected.
            var outgoing = _active!;
            _active = candidate;
            candidate = null;
            _closedTypes.Clear();
            _closedTypes.AddRange(newClosedTypes);
            try { Host?.Committed(context); }
            catch (Exception exception) { _reportError(exception); }
            _retiring.Add(outgoing.Lifetime);
            _retiredAt = Stopwatch.GetTimestamp();
            outgoing.Dispose();
            transaction.Notify(_reportError);
            HotloadResult? report = null;
            try { report = context.Complete(); }
            catch (Exception exception) { _reportError(exception); }
            Mark("finish");
            if (report != null)
                foreach (var pair in stages) report.Stages[pair.Key] = pair.Value;
            if (report != null)
                foreach (var warning in warnings)
                    report.AddEntry(new HotloadResultEntry(HotloadEntryType.Warning, $"{warning}"));
            return Result(ReloadStatus.Applied, _active.Id, null, timer.Elapsed) with { Migration = report };
        }
        catch (Exception exception) when (committed)
        {
            // The new generation is running: the reload happened, with an error. The report callback is the game's, so it may throw too.
            try { _reportError(exception); }
            catch { /* the result below carries the message */ }
            return Result(ReloadStatus.Applied, _active!.Id, exception.Message, timer.Elapsed);
        }
        finally
        {
            if (!committed) context?.Abandon();
            candidate?.Dispose();
        }
    }

    // Invoke on subsequent frames, outside the stack that performed migration.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool CanRetire()
    {
        CheckThread();
        _retiring.RemoveAll(w => !w.IsAlive);
        if (_retiring.Count < MaxRetainedGenerations) return true;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
        _retiring.RemoveAll(w => !w.IsAlive);
        return _retiring.Count < MaxRetainedGenerations;
    }

    public TimeSpan RetirementAge => _retiring.Count == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(_retiredAt);

    private ReloadResult Result(ReloadStatus status, string generation, string? diagnostic, TimeSpan elapsed)
        => new(status, generation, diagnostic, elapsed);

    private sealed class StaticRoot(FieldInfo info) : IReloadRoot
    {
        // Not named "field": inside a property accessor that is a keyword since C# 14.
        public string Name => $"static {info.DeclaringType}.{info.Name}";
        public object? Read() => info.GetValue(null);
        public void Write(object? value) => info.SetValue(null, value);
    }

    private void CheckThread()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("Reload coordinator must run on its owning engine thread.");
    }

    public void Dispose()
    {
        CheckThread();
        _roots.Clear();
        _participants.Clear();
        _adapters.Clear();
        Host = null;
        _closedTypes.Clear();
        // Faulted pause leases deliberately stay held until the host tears down
        // execution; releasing them here could resume a partially restored graph.
        _faultedLeases.Clear();
        _active?.Dispose();
        _active = null;
        _disposed = true;
    }
}
