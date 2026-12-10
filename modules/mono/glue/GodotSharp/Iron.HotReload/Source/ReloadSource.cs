namespace Iron.HotReload;

/// <summary>How a source wants its update applied.</summary>
public enum ReloadUpdateKind
{
    /// <summary>A complete generation directory: the coordinator swaps assemblies and migrates live state.</summary>
    Swap,
    /// <summary>An Edit and Continue delta for method-body edits: no new assembly, no migration.</summary>
    Delta,
    /// <summary>The build failed. The running game is untouched and the diagnostics say why.</summary>
    Failed,
}

public sealed record ReloadDiagnostic(string Severity, string Id, string Message, string? File = null, int Line = 0, int Column = 0)
{
    public bool IsError => string.Equals(Severity, "error", StringComparison.OrdinalIgnoreCase);

    public override string ToString()
    {
        var where = File == null ? "" : Line > 0 ? $"{File}({Line},{Column}): " : File + ": ";
        return $"{where}{Severity.ToLowerInvariant()} {Id}: {Message}";
    }
}

/// <summary>
/// Where the time of one save went. Sources fill Watch, Compile, Emit and Publish; the host adds Apply and Pause.
/// </summary>
public sealed record ReloadStages
{
    /// <summary>First file change seen until compilation starts: debounce, content-hash dedupe and build-lock wait.</summary>
    public TimeSpan Watch { get; init; }
    /// <summary>Compilation (a whole `dotnet build` for the fallback, the in-process compiler otherwise).</summary>
    public TimeSpan Compile { get; init; }
    /// <summary>Producing the artifact: delta emit for a delta, generation publish for a swap.</summary>
    public TimeSpan Emit { get; init; }
    /// <summary>Applying the update in the game: delta application or assembly load, migration and commit.</summary>
    public TimeSpan Apply { get; init; }
    /// <summary>Time participants were paused (swaps only; deltas never pause anything).</summary>
    public TimeSpan Pause { get; init; }

    public TimeSpan Total => Watch + Compile + Emit + Apply;

    public static ReloadStages operator +(ReloadStages a, ReloadStages b) => new()
    {
        Watch = a.Watch + b.Watch,
        Compile = a.Compile + b.Compile,
        Emit = a.Emit + b.Emit,
        Apply = a.Apply + b.Apply,
        Pause = a.Pause + b.Pause,
    };

    public override string ToString() =>
        $"watch {Ms(Watch)}, compile {Ms(Compile)}, emit {Ms(Emit)}, apply {Ms(Apply)}, pause {Ms(Pause)}";

    private static string Ms(TimeSpan span) => span.TotalMilliseconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " ms";
}

public readonly record struct ReloadDeltaOutcome(bool Applied, string? SwapReason = null, bool Busy = false)
{
    public static ReloadDeltaOutcome Done => new(true);
    public static ReloadDeltaOutcome NeedsSwap(string reason) => new(false, reason);
    /// <summary>Nothing was applied because a reload is in progress: the host asks again on a later frame.</summary>
    public static ReloadDeltaOutcome TryLater => new(false, null, true);
}

/// <summary>
/// Applies deltas on the engine thread at a frame boundary. Implementations must leave the loaded assembly unchanged
/// when they return NeedsSwap, and must return NeedsSwap (never Done) when they cannot tell whether an update was applied.
/// The delta is whatever object the source put in <see cref="ReloadUpdate.Delta"/> (an Edit and Continue delta): the
/// pump never looks inside it, so a source and an applier only have to agree on its type with each other.
/// </summary>
public interface IReloadDeltaApplier
{
    public ReloadDeltaOutcome Apply(object delta);
}

public sealed record ReloadUpdate(long Revision, ReloadUpdateKind Kind)
{
    /// <summary>Swap updates: a published generation directory.</summary>
    public string? GenerationDirectory { get; init; }
    /// <summary>Delta updates: the delta for <see cref="IReloadDeltaApplier"/>. Opaque to the host.</summary>
    public object? Delta { get; init; }
    /// <summary>Failed updates carry the errors here; other kinds may carry warnings.</summary>
    public IReadOnlyList<ReloadDiagnostic> Diagnostics { get; init; } = Array.Empty<ReloadDiagnostic>();
    /// <summary>Why this was a swap rather than a delta (rude edit, delta refused, no delta support), or the failure summary.</summary>
    public string? Reason { get; init; }
    public ReloadStages Stages { get; init; } = new();
    /// <summary>UTC time the first change that this update contains was seen. Default when unknown.</summary>
    public DateTime ChangedAtUtc { get; init; }
}

/// <summary>
/// Produces reload updates for one project. Implementations are persistent host objects: the project watcher with
/// `dotnet build` (<see cref="DotNetBuildReloadSource"/>) and the in-process incremental compiler.
/// </summary>
public interface IReloadSource : IDisposable
{
    public string Name { get; }
    /// <summary>True when the source can return <see cref="ReloadUpdateKind.Delta"/> updates.</summary>
    public bool SupportsDelta { get; }
    /// <summary>Incremented by every observed change and every <see cref="RequestBuild"/>/<see cref="RequireSwap"/>.</summary>
    public long Revision { get; }
    public void Start();
    public void RequestBuild();
    /// <summary>A delta could not be applied: the next update must be a Swap that also contains every edit so far.</summary>
    public void RequireSwap(string reason);
    /// <summary>Takes the newest finished update, if any. Stale updates (older than <see cref="Revision"/>) are discarded by the host.</summary>
    public ReloadUpdate? TakeLatest();
}

public sealed record ReloadSourceContext(string Project, string ArtifactDirectory, string Configuration, string? PackageCache)
{
    /// <summary>The generation directory the process started from. Sources that publish whole assemblies carry its other files over.</summary>
    public string? InitialGeneration { get; init; }
    /// <summary>Where sources that compile in process keep what they compiled between runs (null: nowhere).</summary>
    public string? CacheDirectory { get; init; }
}

/// <summary>Chooses the reload source: `IRON_CSHARP_HOT_RELOAD_COMPILER` (or the `dotnet/hot_reload/compiler` project setting) is auto, service or dotnet.</summary>
public static class ReloadSources
{
    private static readonly Dictionary<string, Func<ReloadSourceContext, IReloadSource?>> Factories = new(StringComparer.OrdinalIgnoreCase);

    public const string Service = "service";
    public const string DotNet = "dotnet";
    public const string CompilerVariable = "IRON_CSHARP_HOT_RELOAD_COMPILER";
    public const string DeltaVariable = "IRON_CSHARP_HOT_RELOAD_DELTA";

    /// <summary>The persistent host plugs its Edit and Continue applier in here. Without one every update is a swap.</summary>
    public static IReloadDeltaApplier? DeltaApplier { get; set; }

    /// <summary>Registers a source factory. A factory returns null when its source cannot run in this process.</summary>
    public static void Register(string name, Func<ReloadSourceContext, IReloadSource?> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);
        lock (Factories) Factories[name] = factory;
    }

    public static void Unregister(string name) { lock (Factories) Factories.Remove(name); }

    public static string Preference(string? value = null)
    {
        value ??= Environment.GetEnvironmentVariable(CompilerVariable);
        return value?.Trim().ToLowerInvariant() switch { "service" => Service, "dotnet" => DotNet, _ => "auto" };
    }

    public static bool DeltaEnabled(string? value = null)
    {
        value ??= Environment.GetEnvironmentVariable(DeltaVariable);
        return value?.Trim() != "0";
    }

    /// <summary>Creates the preferred source. The note explains a fallback ("service" asked for but not available).</summary>
    public static IReloadSource Create(ReloadSourceContext context, out string? note, string? preference = null)
    {
        note = null;
        var wanted = Preference(preference);
        if (wanted != DotNet)
        {
            Func<ReloadSourceContext, IReloadSource?>? factory;
            lock (Factories) Factories.TryGetValue(Service, out factory);
            IReloadSource? source = null;
            if (factory != null)
            {
                try { source = factory(context); }
                catch (Exception exception) { note = $"The in-process compiler failed to start ({exception.Message}); using dotnet build."; }
            }
            if (source != null) return source;
            if (wanted == Service && note == null) note = "The in-process compiler is not available in this build; using dotnet build.";
        }
        return new DotNetBuildReloadSource(context);
    }
}
