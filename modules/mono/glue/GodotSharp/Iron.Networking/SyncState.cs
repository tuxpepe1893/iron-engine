namespace Iron.Networking;

/// <summary>
/// Authority-side dirty tracking for one replicated object: snapshots member values, collects what changed
/// since the last tick, and applies decoded deltas on peers. The transport (RPC, synchronizer, or test
/// loopback) owns delivery; this class owns comparison and assignment only.
/// </summary>
public sealed class SyncState
{
    private readonly object _target;
    private readonly IReadOnlyList<SyncMember> _members;
    private readonly object?[] _snapshot;

    /// <summary>Track <paramref name="members"/> of <paramref name="target"/>.</summary>
    public SyncState(object target, IReadOnlyList<SyncMember> members)
    {
        _target = target;
        _members = members;
        _snapshot = new object?[members.Count];
        Snapshot();
    }

    /// <summary>Mark every current value clean.</summary>
    public void Snapshot()
    {
        for (int i = 0; i < _members.Count; i++)
            _snapshot[i] = _members[i].Read(_target);
    }

    /// <summary>
    /// Full snapshot for late joiners: current values of every member, marked clean so the sender does not
    /// immediately rebroadcast them as dirt.
    /// </summary>
    public List<(string Name, Type MemberType, object? Value)> CollectAll()
    {
        var all = new List<(string, Type, object?)>();
        for (int i = 0; i < _members.Count; i++)
        {
            var current = _members[i].Read(_target);
            all.Add((_members[i].Name, _members[i].MemberType, current));
            _snapshot[i] = current;
        }
        return all;
    }

    /// <summary>Members changed since the last collection, marked clean.</summary>
    public List<(string Name, Type MemberType, object? Value)> CollectDirty()
    {
        var dirty = new List<(string, Type, object?)>();
        for (int i = 0; i < _members.Count; i++)
        {
            var current = _members[i].Read(_target);
            if (!Equals(current, _snapshot[i]))
            {
                dirty.Add((_members[i].Name, _members[i].MemberType, current));
                _snapshot[i] = current;
            }
        }
        return dirty;
    }

    /// <summary>Apply a decoded delta.</summary>
    public void Apply(IReadOnlyList<(string Name, object? Value)> delta)
    {
        foreach (var (name, value) in delta)
        {
            int index = -1;
            for (int i = 0; i < _members.Count; i++)
                if (_members[i].Name == name) { index = i; break; }
            if (index < 0)
                throw new InvalidOperationException($"replicated member '{name}' is not in the schema");
            var member = _members[index];
            if (value != null && !member.MemberType.IsInstanceOfType(value))
                throw new InvalidOperationException($"replicated member '{name}' value type mismatch");
            member.Write(_target, value);
            _snapshot[index] = value;
        }
    }
}
