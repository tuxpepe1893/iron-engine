using System.Diagnostics;

namespace Iron.HotReload;

/// <summary>What the pump needs from the engine side: applying a generation, publishing, logging.</summary>
public interface IReloadPumpHost
{
    public string ActiveGeneration { get; }
    /// <summary>Swaps to a published generation. May return WaitingForSafePoint; the pump retries on later frames.</summary>
    public ReloadResult Reload(string generationDirectory);
    public void SetStatus(ReloadStatus status);
    public void Publish(ReloadReport report);
    public void ReportError(Exception exception);
    public void Log(string message);
    /// <summary>A reload attempt ended (applied or given up): paused network sessions must resume.</summary>
    public void ReloadEnded();
}

/// <summary>
/// Turns the updates of an <see cref="IReloadSource"/> into reloads, one call per engine frame: swaps go to the
/// coordinator, deltas to the <see cref="IReloadDeltaApplier"/> and anything that cannot be a delta becomes a swap.
/// Keeps the per-stage statistics and the delta-or-swap decision of every save.
/// </summary>
public sealed class ReloadPump
{
    private readonly IReloadSource _source;
    private readonly IReloadPumpHost _host;
    private ReloadUpdate? _pending;
    private long _pendingSince;
    private long _revision;
    // Deltas leave the body-reading generators' output out of date; a successful swap compiles the whole project and regenerates it.
    private bool _metadataStale;
    // A refused delta falls back to a swap: the swap's report still accounts for the delta attempt and the original save.
    private ReloadStages _carriedStages = new();
    private DateTime _carriedChangedAt;
    private string? _carriedReason;
    private ReloadUpdate? _busyDelta;

    public ReloadPump(IReloadSource source, IReloadPumpHost host)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    /// <summary>How much of the migration of a swap is put into the report.</summary>
    public HotloadLogLevel LogLevel { get; init; } = HotloadLogLevel.Warnings;

    public TimeSpan SafePointTimeout { get; init; } = TimeSpan.FromSeconds(1);

    public void Tick()
    {
        if (_source.Revision != _revision)
        {
            _revision = _source.Revision;
            _pending = null;
            _host.SetStatus(ReloadStatus.Building);
        }
        // A delta that met a reload in progress is retried first: deltas are a chain and must not be skipped.
        var update = _busyDelta ?? _source.TakeLatest();
        _busyDelta = null;
        if (update != null && update.Revision == _source.Revision)
        {
            switch (update.Kind)
            {
                case ReloadUpdateKind.Failed:
                    Fail(update);
                    return;
                case ReloadUpdateKind.Delta:
                    ApplyDelta(update);
                    return;
                default:
                    if (update.GenerationDirectory == null) { Fail(update with { Reason = "The source published no generation." }); return; }
                    _pending = update;
                    _pendingSince = Stopwatch.GetTimestamp();
                    break;
            }
        }
        if (_pending?.GenerationDirectory == null)
        {
            _host.ReloadEnded();
            return;
        }
        _host.SetStatus(ReloadStatus.Reloading);
        var result = _host.Reload(_pending.GenerationDirectory);
        if (result.Status == ReloadStatus.WaitingForSafePoint && Stopwatch.GetElapsedTime(_pendingSince) < SafePointTimeout)
        {
            _host.SetStatus(result.Status);
            return;
        }
        _host.ReloadEnded();
        if (result.Status == ReloadStatus.WaitingForSafePoint)
            result = result with { Status = ReloadStatus.Rejected, Diagnostic = "Managed work did not reach a safe point within one second." };
        var pending = _pending;
        _pending = null;
        if (result.Status == ReloadStatus.Applied) _metadataStale = false;
        _host.Publish(Finish(result, ReloadReport.KindSwap, pending, Stopwatch.GetElapsedTime(_pendingSince)));
    }

    // Method-body edits: no new assembly and no migration. Anything the applier cannot do becomes a swap.
    private void ApplyDelta(ReloadUpdate update)
    {
        var applier = ReloadSources.DeltaApplier;
        if (update.Delta == null || applier == null || !ReloadSources.DeltaEnabled())
        {
            Refuse(update, TimeSpan.Zero, update.Delta == null ? "The source published no delta." : applier == null ? "Delta application is not available in this process." : "Delta updates are turned off.");
            return;
        }
        var timer = Stopwatch.StartNew();
        ReloadDeltaOutcome outcome;
        try { outcome = applier.Apply(update.Delta); }
        catch (Exception exception)
        {
            _host.ReportError(exception);
            outcome = ReloadDeltaOutcome.NeedsSwap("Applying the delta threw: " + exception.Message);
        }
        if (outcome.Busy)
        {
            _busyDelta = update;
            return;
        }
        if (!outcome.Applied)
        {
            Refuse(update, timer.Elapsed, outcome.SwapReason ?? "The delta was refused.");
            return;
        }
        _metadataStale = true;
        _host.Publish(Finish(new ReloadResult(ReloadStatus.Applied, _host.ActiveGeneration, null, TimeSpan.Zero), ReloadReport.KindDelta, update, timer.Elapsed));
    }

    private void Refuse(ReloadUpdate update, TimeSpan spent, string reason)
    {
        _carriedStages += update.Stages with { Apply = spent };
        if (_carriedChangedAt == default) _carriedChangedAt = update.ChangedAtUtc;
        _carriedReason = reason;
        _host.Log("C# hot reload: delta refused, swapping instead: " + reason);
        _source.RequireSwap(reason);
        _host.SetStatus(ReloadStatus.Building);
    }

    private void Fail(ReloadUpdate update)
    {
        var text = DotNetBuildReloadSource.Summarize(update.Diagnostics, update.Reason);
        _host.Publish(Finish(new ReloadResult(ReloadStatus.Rejected, "", text, TimeSpan.Zero), ReloadReport.KindNone, update, TimeSpan.Zero));
    }

    private ReloadReport Finish(ReloadResult result, string kind, ReloadUpdate? update, TimeSpan apply)
    {
        var stages = _carriedStages + ((update?.Stages ?? new ReloadStages()) with { Apply = apply, Pause = result.Pause });
        var changed = _carriedChangedAt != default ? _carriedChangedAt : update?.ChangedAtUtc ?? default;
        var reason = _carriedReason ?? update?.Reason;
        _carriedStages = new ReloadStages();
        _carriedChangedAt = default;
        _carriedReason = null;
        var diagnostics = (update?.Diagnostics ?? Array.Empty<ReloadDiagnostic>()).ToList();
        if (result.Status is ReloadStatus.Rejected or ReloadStatus.Faulted && !diagnostics.Any(d => d.IsError))
            diagnostics.Add(new ReloadDiagnostic("error", "IRONRELOAD", result.Diagnostic ?? "The reload was rejected."));
        // BuildTime keeps its meaning: producing the artifact, excluding applying it.
        result = result with { BuildTime = stages.Watch + stages.Compile + stages.Emit };
        return new ReloadReport(result, kind, reason, stages, changed == default ? TimeSpan.Zero : DateTime.UtcNow - changed, diagnostics, _source.Name) { GeneratedMetadataStale = _metadataStale, MigrationNotes = MigrationLog.From(result.Migration, LogLevel) };
    }
}
