namespace Iron.Networking;

/// <summary>
/// Describes who may author a replicated value, s&amp;box SyncFlags-style. The default (None) replicates
/// owner to others; FromHost replicates from the host regardless of ownership. Change detection always polls
/// the member (s&amp;box Query semantics); Interpolate marks values the presentation layer should smooth
/// between ticks.
/// </summary>
[Flags]
public enum IronSyncFlags : uint
{
    /// <summary>The owner authors the value.</summary>
    None = 0,
    /// <summary>The host authors the value.</summary>
    FromHost = 1,
    /// <summary>Proxies smooth the value.</summary>
    Interpolate = 2,
}
