namespace Iron.Networking;

/// <summary>
/// Splits decoded deltas into immediately-applied members and smoothing targets for the presentation layer.
/// Members flagged Interpolate whose value is a smoothable primitive become targets; everything else applies
/// directly. Unknown members and mistyped smoothing values throw so peers with divergent schemas fail loudly
/// instead of desyncing quietly.
/// </summary>
public static class SyncPartition
{
    /// <summary>Split <paramref name="decoded"/> into <paramref name="direct"/> assignments and smoothing <paramref name="targets"/>.</summary>
    public static void Partition(
        IReadOnlyList<(string Name, object? Value)> decoded,
        Func<string, (Type MemberType, IronSyncFlags Flags)?> lookup,
        List<(string Name, object? Value)> direct,
        Dictionary<string, object> targets)
    {
        foreach (var (name, value) in decoded)
        {
            var info = lookup(name)
                ?? throw new InvalidOperationException($"replicated member '{name}' is not in the schema");
            if (value != null && info.Flags.HasFlag(IronSyncFlags.Interpolate) && SyncInterpolation.IsInterpolatable(info.MemberType))
            {
                if (value.GetType() != info.MemberType)
                    throw new InvalidOperationException($"replicated member '{name}' value type mismatch");
                targets[name] = value;
            }
            else
            {
                direct.Add((name, value));
            }
        }
    }
}
