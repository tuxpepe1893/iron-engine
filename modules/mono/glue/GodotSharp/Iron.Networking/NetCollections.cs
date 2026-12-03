// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd), API surface of:
//   engine/Sandbox.Engine/Scene/Networking/Containers/NetList.cs, NetDictionary.cs
// Adapted to Iron Engine: s&box replicates an operation log; Iron polls synchronized members every tick and sends
// a changed collection whole, so these types only need to serialize themselves and raise change events.

using System.Collections;

namespace Iron.Networking;

/// <summary>A synchronized collection that is updated in place when a new value arrives.</summary>
internal interface INetCollection
{
    public void ReplaceFrom(object other);
}

/// <summary>
/// A list that can be used in a <see cref="SyncAttribute"/> member. Changes made by the authority replicate to every
/// other connection.
/// </summary>
/// <typeparam name="T">Element type; must be network-serializable.</typeparam>
public sealed class NetList<T> : IList<T>, IReadOnlyList<T>, INetCollection
{
    void INetCollection.ReplaceFrom(object other)
    {
        var source = (NetList<T>)other;
        if (_items.SequenceEqual(source._items))
            return;
        _items.Clear();
        _items.AddRange(source._items);
        OnChanged?.Invoke();
    }

    private readonly List<T> _items = new();

    /// <summary>Raised after the contents change, locally or from the network.</summary>
    public event Action? OnChanged;

    /// <inheritdoc cref="List{T}.Count" />
    public int Count => _items.Count;

    /// <inheritdoc />
    public bool IsReadOnly => false;

    /// <inheritdoc cref="List{T}.this" />
    public T this[int index]
    {
        get => _items[index];
        set
        {
            _items[index] = value;
            OnChanged?.Invoke();
        }
    }

    /// <inheritdoc cref="List{T}.Add" />
    public void Add(T item)
    {
        _items.Add(item);
        OnChanged?.Invoke();
    }

    /// <inheritdoc cref="List{T}.Clear" />
    public void Clear()
    {
        _items.Clear();
        OnChanged?.Invoke();
    }

    /// <inheritdoc cref="List{T}.Contains" />
    public bool Contains(T item) => _items.Contains(item);

    /// <inheritdoc />
    public void CopyTo(T[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);

    /// <inheritdoc cref="List{T}.IndexOf(T)" />
    public int IndexOf(T item) => _items.IndexOf(item);

    /// <inheritdoc cref="List{T}.Insert" />
    public void Insert(int index, T item)
    {
        _items.Insert(index, item);
        OnChanged?.Invoke();
    }

    /// <inheritdoc cref="List{T}.Remove" />
    public bool Remove(T item)
    {
        bool removed = _items.Remove(item);
        if (removed) OnChanged?.Invoke();
        return removed;
    }

    /// <inheritdoc cref="List{T}.RemoveAt" />
    public void RemoveAt(int index)
    {
        _items.RemoveAt(index);
        OnChanged?.Invoke();
    }

    /// <inheritdoc />
    public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();

    internal void WriteTo(NetWriter writer)
    {
        writer.WriteVarUInt((uint)_items.Count);
        foreach (var item in _items)
            NetSerializer<T>.Write(writer, item);
    }

    internal static NetList<T> ReadFrom(NetReader reader)
    {
        var list = new NetList<T>();
        uint count = reader.ReadVarUInt();
        if (count > (uint)reader.Remaining) throw new NetReadException("list longer than the message");
        for (uint i = 0; i < count; i++)
            list._items.Add(NetSerializer<T>.Read(reader));
        return list;
    }
}

/// <summary>
/// A dictionary that can be used in a <see cref="SyncAttribute"/> member. Changes made by the authority replicate to
/// every other connection.
/// </summary>
/// <typeparam name="TKey">Key type; must be network-serializable.</typeparam>
/// <typeparam name="TValue">Value type; must be network-serializable.</typeparam>
public sealed class NetDictionary<TKey, TValue> : IDictionary<TKey, TValue>, IReadOnlyDictionary<TKey, TValue>, INetCollection where TKey : notnull
{
    void INetCollection.ReplaceFrom(object other)
    {
        var source = (NetDictionary<TKey, TValue>)other;
        _items.Clear();
        foreach (var (key, value) in source._items)
            _items[key] = value;
        OnChanged?.Invoke();
    }

    private readonly Dictionary<TKey, TValue> _items = new();

    /// <summary>Raised after the contents change, locally or from the network.</summary>
    public event Action? OnChanged;

    /// <inheritdoc cref="Dictionary{TKey,TValue}.this" />
    public TValue this[TKey key]
    {
        get => _items[key];
        set
        {
            _items[key] = value;
            OnChanged?.Invoke();
        }
    }

    /// <inheritdoc cref="Dictionary{TKey,TValue}.Keys" />
    public ICollection<TKey> Keys => _items.Keys;

    /// <inheritdoc cref="Dictionary{TKey,TValue}.Values" />
    public ICollection<TValue> Values => _items.Values;

    IEnumerable<TKey> IReadOnlyDictionary<TKey, TValue>.Keys => _items.Keys;

    IEnumerable<TValue> IReadOnlyDictionary<TKey, TValue>.Values => _items.Values;

    /// <inheritdoc cref="Dictionary{TKey,TValue}.Count" />
    public int Count => _items.Count;

    /// <inheritdoc />
    public bool IsReadOnly => false;

    /// <inheritdoc cref="Dictionary{TKey,TValue}.Add(TKey, TValue)" />
    public void Add(TKey key, TValue value)
    {
        _items.Add(key, value);
        OnChanged?.Invoke();
    }

    /// <inheritdoc />
    public void Add(KeyValuePair<TKey, TValue> item) => Add(item.Key, item.Value);

    /// <inheritdoc cref="Dictionary{TKey,TValue}.Clear" />
    public void Clear()
    {
        _items.Clear();
        OnChanged?.Invoke();
    }

    /// <inheritdoc />
    public bool Contains(KeyValuePair<TKey, TValue> item) => ((ICollection<KeyValuePair<TKey, TValue>>)_items).Contains(item);

    /// <inheritdoc cref="Dictionary{TKey,TValue}.ContainsKey" />
    public bool ContainsKey(TKey key) => _items.ContainsKey(key);

    /// <inheritdoc />
    public void CopyTo(KeyValuePair<TKey, TValue>[] array, int arrayIndex) => ((ICollection<KeyValuePair<TKey, TValue>>)_items).CopyTo(array, arrayIndex);

    /// <inheritdoc cref="Dictionary{TKey,TValue}.Remove(TKey)" />
    public bool Remove(TKey key)
    {
        bool removed = _items.Remove(key);
        if (removed) OnChanged?.Invoke();
        return removed;
    }

    /// <inheritdoc />
    public bool Remove(KeyValuePair<TKey, TValue> item) => Contains(item) && Remove(item.Key);

    /// <inheritdoc cref="Dictionary{TKey,TValue}.TryGetValue" />
    public bool TryGetValue(TKey key, out TValue value) => _items.TryGetValue(key, out value!);

    /// <inheritdoc />
    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();

    internal void WriteTo(NetWriter writer)
    {
        writer.WriteVarUInt((uint)_items.Count);
        foreach (var (key, value) in _items)
        {
            NetSerializer<TKey>.Write(writer, key);
            NetSerializer<TValue>.Write(writer, value);
        }
    }

    internal static NetDictionary<TKey, TValue> ReadFrom(NetReader reader)
    {
        var dictionary = new NetDictionary<TKey, TValue>();
        uint count = reader.ReadVarUInt();
        if (count > (uint)reader.Remaining) throw new NetReadException("dictionary longer than the message");
        for (uint i = 0; i < count; i++)
            dictionary._items[NetSerializer<TKey>.Read(reader)] = NetSerializer<TValue>.Read(reader);
        return dictionary;
    }
}
