namespace Iron.HotReload;

/// <summary>
/// Adapts <see cref="DeltaApplier"/> to the <see cref="IReloadDeltaApplier"/> the reload pump calls. The delta object a source publishes is a
/// <see cref="ReloadDelta"/>.
/// </summary>
public sealed class DeltaReloadApplier : IReloadDeltaApplier
{
    private readonly DeltaApplier _applier;

    public DeltaReloadApplier(DeltaApplier applier) => _applier = applier ?? throw new ArgumentNullException(nameof(applier));

    /// <summary>The last result, for diagnostics (timings of the inspection, the runtime call and the handlers).</summary>
    public DeltaResult? Last { get; private set; }

    public ReloadDeltaOutcome Apply(object delta)
    {
        if (delta is not ReloadDelta reloadDelta)
            return ReloadDeltaOutcome.NeedsSwap("the source published a delta this host cannot read (" + delta.GetType().Name + ")");
        var result = _applier.Apply(reloadDelta);
        Last = result;
        return result.Status switch
        {
            DeltaStatus.Applied => ReloadDeltaOutcome.Done,
            DeltaStatus.Busy => ReloadDeltaOutcome.TryLater,
            _ => ReloadDeltaOutcome.NeedsSwap(result.Reason ?? "the delta was refused"),
        };
    }
}
