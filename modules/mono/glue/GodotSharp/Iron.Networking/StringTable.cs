// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/Tables/StringTable.cs
// Adapted to Iron Engine: values are opaque byte arrays replicated whole on change (s&box batches dirty entries
// per tick); the table is public so games can replicate their own host-authored data.

namespace Iron.Networking;

/// <summary>
/// A host-authoritative key/value table replicated to every connection. Clients receive the full table when they
/// join and every change afterwards, reliably and in order.
/// </summary>
public sealed class StringTable
{
    private readonly Dictionary<string, byte[]> _entries = new(StringComparer.Ordinal);
    private readonly NetworkSystem? _system;

    internal StringTable(NetworkSystem? system, string name)
    {
        _system = system;
        Name = name;
    }

    /// <summary>Table name, unique per session.</summary>
    public string Name { get; }

    /// <summary>Current entries.</summary>
    public IReadOnlyDictionary<string, byte[]> Entries => _entries;

    /// <summary>Raised on every machine when an entry is added or changed.</summary>
    public event Action<string>? OnChangeOrAdd;

    /// <summary>Raised on every machine when an entry is removed.</summary>
    public event Action<string>? OnRemoved;

    /// <summary>Set an entry. Host only (or offline).</summary>
    public void Set(string key, byte[] value)
    {
        RequireAuthority();
        if (_entries.TryGetValue(key, out var old) && old.AsSpan().SequenceEqual(value))
            return;
        _entries[key] = value;
        _system?.BroadcastTableSet(this, key, value);
        OnChangeOrAdd?.Invoke(key);
    }

    /// <summary>Set an entry to a UTF-8 string. Host only.</summary>
    public void SetString(string key, string value) => Set(key, System.Text.Encoding.UTF8.GetBytes(value));

    /// <summary>Remove an entry. Host only.</summary>
    public void Remove(string key)
    {
        RequireAuthority();
        if (!_entries.Remove(key))
            return;
        _system?.BroadcastTableRemove(this, key);
        OnRemoved?.Invoke(key);
    }

    /// <summary>Get an entry.</summary>
    public bool TryGetValue(string key, out byte[] value) => _entries.TryGetValue(key, out value!);

    /// <summary>Get an entry as a UTF-8 string, or <paramref name="defaultValue"/>.</summary>
    public string GetString(string key, string defaultValue = "") =>
        _entries.TryGetValue(key, out var value) ? System.Text.Encoding.UTF8.GetString(value) : defaultValue;

    private void RequireAuthority()
    {
        if (_system != null && _system.IsSessionActive && !_system.IsHost)
            throw new InvalidOperationException($"Only the host can change string table '{Name}'");
    }

    internal void ApplySet(string key, byte[] value)
    {
        _entries[key] = value;
        OnChangeOrAdd?.Invoke(key);
    }

    internal void ApplyRemove(string key)
    {
        if (_entries.Remove(key))
            OnRemoved?.Invoke(key);
    }

    internal void ApplyFull(IEnumerable<KeyValuePair<string, byte[]>> entries)
    {
        var removed = _entries.Keys.ToList();
        _entries.Clear();
        foreach (var (key, value) in entries)
        {
            _entries[key] = value;
            removed.Remove(key);
            OnChangeOrAdd?.Invoke(key);
        }
        foreach (var key in removed)
            OnRemoved?.Invoke(key);
    }

    internal void WriteFull(NetWriter writer)
    {
        writer.WriteString(Name);
        writer.WriteVarUInt((uint)_entries.Count);
        foreach (var (key, value) in _entries)
        {
            writer.WriteString(key);
            writer.WriteBytes(value);
        }
    }
}
