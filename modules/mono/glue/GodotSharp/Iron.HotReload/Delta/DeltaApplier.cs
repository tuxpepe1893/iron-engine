using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.CompilerServices;

namespace Iron.HotReload;

/// <summary>
/// Serializes everything that changes the loaded code: assembly swaps and delta applications. The engine thread is
/// the only one that reloads, so this guards against re-entry (a handler or participant that asks for a reload
/// while one runs), not against threads.
/// </summary>
public static class ReloadSerialization
{
    private static string? _owner;

    public static string? CurrentOwner => Volatile.Read(ref _owner);

    public static bool TryBegin(string owner, out IDisposable lease)
    {
        if (Interlocked.CompareExchange(ref _owner, owner, null) != null)
        {
            lease = null!;
            return false;
        }
        lease = new Lease();
        return true;
    }

    private sealed class Lease : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) Volatile.Write(ref _owner, null);
        }
    }
}

/// <summary>
/// Applies compiler deltas to the assemblies of the running generation with Edit and Continue
/// (<c>MetadataUpdater.ApplyUpdate</c>). A body-only edit replaces the method in place: instances, statics,
/// delegates and in-flight async methods are untouched, nothing is paused and nothing is migrated. Anything a
/// delta cannot express safely is answered with <see cref="DeltaStatus.NeedsSwap"/> and a reason, and the caller
/// loads a new generation instead.
/// </summary>
public sealed class DeltaApplier
{
    private sealed class ModuleState
    {
        public int Applied;
        public bool Tainted;
    }

    private readonly Func<IEnumerable<Assembly>> _assemblies;
    private readonly DeltaPolicyOptions _options;
    private readonly IMetadataUpdateBackend _backend;
    private readonly Action<Exception> _reportError;
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private bool _debuggerExplained;
    private readonly Dictionary<Guid, ModuleState> _modules = new();

    /// <param name="assemblies">The assemblies of the active generation, evaluated on every apply (they change when a swap commits).</param>
    public DeltaApplier(Func<IEnumerable<Assembly>> assemblies, DeltaPolicyOptions? options = null, Action<Exception>? reportError = null,
        IMetadataUpdateBackend? backend = null)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        _assemblies = assemblies;
        _options = options ?? DeltaPolicyOptions.FromEnvironment();
        _backend = backend ?? new RuntimeMetadataUpdateBackend();
        _reportError = reportError ?? (_ => { });
    }

    public DeltaApplier(Generation generation, DeltaPolicyOptions? options = null, Action<Exception>? reportError = null, IMetadataUpdateBackend? backend = null)
        : this(() => generation.Assemblies, options, reportError, backend) { }

    /// <summary>True when this process can apply deltas at all (see <see cref="DeltaPolicy.CheckEnvironment"/> for the rest).</summary>
    public static bool IsSupported => MetadataUpdater.IsSupported;

    /// <summary>The Edit and Continue capabilities of this runtime, space separated (empty when it cannot take deltas).</summary>
    public static string RuntimeCapabilities => new RuntimeMetadataUpdateBackend().Capabilities;

    /// <summary>
    /// Finds the metadata update handlers of the loaded assemblies ahead of time. The first delta otherwise pays
    /// for the scan; the handlers' own first run is slow too (tens to a few hundred ms cold, a millisecond afterwards).
    /// Call it when the engine is idle.
    /// </summary>
    public void Warm() => MetadataUpdateHandlers.Discover();

    /// <summary>Number of deltas applied to the module with this MVID so far.</summary>
    public int AppliedCount(Guid moduleVersionId) => _modules.TryGetValue(moduleVersionId, out var state) ? state.Applied : 0;

    /// <summary>True when a failed apply left the module with this MVID possibly half updated. Only a swap clears that.</summary>
    public bool IsTainted(Guid moduleVersionId) => _modules.TryGetValue(moduleVersionId, out var state) && state.Tainted;

    /// <summary>Decides without applying anything.</summary>
    public DeltaResult Check(ReloadDelta delta)
    {
        CheckThread();
        var timer = Stopwatch.StartNew();
        var refusal = Evaluate(delta, out var assembly, out _, out var inspection);
        if (refusal != null) return refusal with { InspectTime = timer.Elapsed };
        return new DeltaResult(DeltaStatus.Applied, DeltaRefusal.None, null, timer.Elapsed, default, default,
            Describe(assembly!.ManifestModule, inspection!), true, Array.Empty<string>());
    }

    /// <summary>
    /// Applies the delta. Call this on the engine thread at a frame boundary. No participant has to pause: Edit and
    /// Continue never moves or rewrites an object, and frames already running keep running the old body.
    /// </summary>
    public DeltaResult Apply(ReloadDelta delta)
    {
        CheckThread();
        if (HotReload.Status is ReloadStatus.Reloading or ReloadStatus.WaitingForSafePoint || !ReloadSerialization.TryBegin("delta", out var lease))
            return new DeltaResult(DeltaStatus.Busy, DeltaRefusal.None, "a reload is in progress (" + (ReloadSerialization.CurrentOwner ?? HotReload.Status.ToString()) + ")",
                default, default, default, Array.Empty<string>(), true, Array.Empty<string>());
        using (lease) return ApplyCore(delta);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private DeltaResult ApplyCore(ReloadDelta delta)
    {
        var inspectTimer = Stopwatch.StartNew();
        var refusal = Evaluate(delta, out var assembly, out var state, out var inspection);
        if (refusal?.Refusal == DeltaRefusal.DebuggerAttached)
        {
            // Every save while debugging is a swap; the reason is long, so the log carries it once.
            refusal = refusal with { Reason = _debuggerExplained ? "a debugger is attached" : refusal.Reason };
            _debuggerExplained = true;
        }
        if (refusal != null) return refusal with { InspectTime = inspectTimer.Elapsed };
        var inspect = inspectTimer.Elapsed;
        var methods = Describe(assembly!.ManifestModule, inspection!);
        var applyTimer = Stopwatch.StartNew();
        try { _backend.Apply(assembly, delta.Metadata, delta.IL, delta.Pdb); }
        catch (Exception exception)
        {
            // The runtime applies metadata, IL and method entry points in stages. Whether it stopped before or after
            // changing anything is not reported, so the module can no longer be trusted until a swap replaces it.
            state!.Tainted = true;
            _reportError(exception);
            return new DeltaResult(DeltaStatus.NeedsSwap, DeltaRefusal.ApplyFailed,
                "the runtime failed to apply the delta (" + exception.GetType().Name + ": " + exception.Message + "); the module may be partly updated",
                inspect, applyTimer.Elapsed, default, Array.Empty<string>(), false, Array.Empty<string>());
        }
        var apply = applyTimer.Elapsed;
        state!.Applied++;
        DeltaPatches.Record(assembly, inspection!.UpdatedMethods);

        var handlerTimer = Stopwatch.StartNew();
        var warnings = MetadataUpdateHandlers.Invoke(inspection!.UpdatedTypes.Select(t => ResolveType(assembly.ManifestModule, t)).Where(t => t != null).ToArray()!,
            exception => { _reportError(exception); });
        return new DeltaResult(DeltaStatus.Applied, DeltaRefusal.None, null, inspect, apply, handlerTimer.Elapsed, methods, false, warnings);
    }

    private DeltaResult? Evaluate(ReloadDelta delta, out Assembly? assembly, out ModuleState? state, out DeltaInspection? inspection)
    {
        ArgumentNullException.ThrowIfNull(delta);
        assembly = null;
        state = null;
        inspection = null;
        var live = _assemblies().ToArray();
        var liveModules = live.Select(a => a.ManifestModule.ModuleVersionId).ToHashSet();
        foreach (var gone in _modules.Keys.Where(m => !liveModules.Contains(m)).ToArray()) _modules.Remove(gone); // a swapped-out module
        assembly = live.FirstOrDefault(a => a.ManifestModule.ModuleVersionId == delta.ModuleVersionId);
        if (assembly == null)
            return DeltaResult.Swap(DeltaRefusal.ModuleMismatch,
                $"no loaded assembly has MVID {delta.ModuleVersionId} ({delta.ModuleName}); the delta was made for a different build");
        if (!_modules.TryGetValue(delta.ModuleVersionId, out state)) _modules[delta.ModuleVersionId] = state = new ModuleState();
        if (state.Tainted)
            return DeltaResult.Swap(DeltaRefusal.Tainted, "an earlier delta failed part way; the module has to be replaced by a swap", unchanged: false);
        if (delta.Sequence != 0 && delta.Sequence != state.Applied + 1)
            return DeltaResult.Swap(DeltaRefusal.OutOfSequence, $"delta {delta.Sequence} arrived after {state.Applied} applied deltas");
        var environment = DeltaPolicy.CheckEnvironment(assembly, _options, _backend);
        if (environment != null) return environment;
        return DeltaPolicy.CheckDelta(delta, assembly, _backend.Capabilities, out inspection);
    }

    private static IReadOnlyList<string> Describe(Module module, DeltaInspection inspection)
        => inspection.UpdatedMethods.Select(token =>
        {
            try { var m = module.ResolveMethod(token)!; return m.DeclaringType + "." + m.Name; }
            catch (ArgumentException) { return "0x" + token.ToString("X8"); }
        }).ToArray();

    private static Type? ResolveType(Module module, int token)
    {
        try { return module.ResolveType(token); } catch (ArgumentException) { return null; }
    }

    private void CheckThread()
    {
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("Deltas must be applied on the engine thread that created the applier.");
    }
}

/// <summary>
/// Runs the <c>[assembly: MetadataUpdateHandler]</c> handlers of every loaded assembly after a delta. The runtime
/// does not do this itself: the BCL's own handlers (they clear the reflection caches) and frameworks' handlers
/// (Godot's, ASP.NET's) only run because the host calls them, as <c>dotnet watch</c> does.
/// </summary>
public static class MetadataUpdateHandlers
{
    private sealed record Handler(MethodInfo? ClearCache, MethodInfo? UpdateApplication);

    private static readonly ConditionalWeakTable<Assembly, Handler[]> Cache = new();

    /// <summary>Scans every loaded assembly for handlers (cached per assembly).</summary>
    public static void Discover() => _ = FindHandlers();

    private static List<Handler> FindHandlers()
    {
        var handlers = new List<Handler>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic) continue;
            Handler[] found;
            try { found = Cache.GetValue(assembly, DiscoverIn); }
            catch (Exception exception) when (exception is FileNotFoundException or FileLoadException or BadImageFormatException) { continue; }
            handlers.AddRange(found);
        }
        return handlers;
    }

    /// <summary>Returns the warnings of handlers that threw. A failing handler never undoes the applied delta.</summary>
    public static IReadOnlyList<string> Invoke(Type[] updatedTypes, Action<Exception> report)
    {
        var warnings = new List<string>();
        var handlers = FindHandlers();
        var argument = new object?[] { updatedTypes };
        foreach (var handler in handlers) Call(handler.ClearCache, argument, warnings, report);
        foreach (var handler in handlers) Call(handler.UpdateApplication, argument, warnings, report);
        return warnings;
    }

    private static Handler[] DiscoverIn(Assembly assembly)
    {
        var result = new List<Handler>();
        foreach (var attribute in assembly.GetCustomAttributesData())
        {
            if (attribute.AttributeType.FullName != "System.Reflection.Metadata.MetadataUpdateHandlerAttribute" ||
                attribute.ConstructorArguments.Count != 1 || attribute.ConstructorArguments[0].Value is not Type type) continue;
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            result.Add(new Handler(type.GetMethod("ClearCache", flags, new[] { typeof(Type[]) }), type.GetMethod("UpdateApplication", flags, new[] { typeof(Type[]) })));
        }
        return result.ToArray();
    }

    private static void Call(MethodInfo? method, object?[] argument, List<string> warnings, Action<Exception> report)
    {
        if (method == null) return;
        try { method.Invoke(null, argument); }
        catch (Exception exception)
        {
            var inner = exception is TargetInvocationException { InnerException: { } i } ? i : exception;
            warnings.Add($"{method.DeclaringType}.{method.Name}: {inner.Message}");
            report(inner);
        }
    }
}
