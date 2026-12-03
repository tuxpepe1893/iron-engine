namespace Iron.Networking;

/// <summary>
/// Server-side spawn ledger for the spawn protocol: maps stable network ids to scene paths. Adds are
/// idempotent so duplicate or reordered spawn RPCs (and late-joiner catch-up replays) converge instead of
/// double-spawning; Snapshot replays the table to newly connected peers in one pass.
/// </summary>
public sealed class SpawnTable
{
    private readonly Dictionary<string, string> _entries = new();

    /// <summary>Number of spawned entries.</summary>
    public int Count => _entries.Count;

    /// <summary>Record a spawn. Returns <c>false</c> for duplicates or empty arguments.</summary>
    public bool TryAdd(string networkId, string scenePath)
    {
        if (string.IsNullOrEmpty(networkId) || string.IsNullOrEmpty(scenePath))
            return false;
        if (_entries.ContainsKey(networkId))
            return false;
        _entries[networkId] = scenePath;
        return true;
    }

    /// <summary>Forget a spawn.</summary>
    public bool Remove(string networkId) => _entries.Remove(networkId);

    /// <summary>Whether a network id is spawned.</summary>
    public bool Contains(string networkId) => _entries.ContainsKey(networkId);

    /// <summary>The scene path spawned for a network id, or <c>null</c>.</summary>
    public string? ScenePathFor(string networkId) =>
        _entries.TryGetValue(networkId, out var path) ? path : null;

    /// <summary>Every entry, for replay to a late joiner.</summary>
    public IReadOnlyList<(string NetworkId, string ScenePath)> Snapshot() =>
        _entries.Select(kv => (kv.Key, kv.Value)).ToList();
}
