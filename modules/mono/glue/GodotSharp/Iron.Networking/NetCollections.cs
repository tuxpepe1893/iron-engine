// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd), API surface of:
//   engine/Sandbox.Engine/Scene/Networking/Containers/NetList.cs, NetDictionary.cs
// Adapted to Iron Engine: s&box replicates an operation log; Iron polls synchronized members every tick and sends
// a changed collection whole, so these types only need to serialize themselves and raise change events.

using System.Collections;
using System.Collections.Specialized;

namespace Iron.Networking;

/// <summary>A synchronized collection that is updated in place when a new value arrives.</summary>
internal interface INetCollection
{
    public void ReplaceFrom(object other);
}

/// <summary>One list edit. A reset means the consumer should read the whole list again.</summary>
public readonly record struct NetListChangeEvent<T>(
    NotifyCollectionChangedAction Type, int Index, int MovedIndex, T? NewValue = default, T? OldValue = default);

/// <summary>One dictionary edit. Key and values are unspecified on reset.</summary>
public readonly record struct NetDictionaryChangeEvent<TKey, TValue>(
    NotifyCollectionChangedAction Type, TKey? Key = default, TValue? NewValue = default, TValue? OldValue = default);

/// <summary>
/// A list that can be used in a <see cref="SyncAttribute"/> member. Changes made by the authority replicate to every
/// other connection.
/// </summary>
/// <typeparam name="T">Element type; must be network-serializable.</typeparam>
public sealed class NetList<T> : IList<T>, IReadOnlyList<T>, IList, INetCollection
{
    void INetCollection.ReplaceFrom(object other)
    {
        var source = (NetList<T>)other;
        if (_items.SequenceEqual(source._items))
            return;
        var change = OnItemChanged is null ? default : DescribeChange(source._items);
        _items.Clear();
        _items.AddRange(source._items);
        Changed(change);
    }

    private readonly List<T> _items;

    /// <summary>Creates an empty synchronized list.</summary>
    public NetList() => _items = new();

    /// <summary>Copies the supplied items in enumeration order.</summary>
    public NetList(IEnumerable<T> collection) => _items = new(collection);

    /// <summary>
    /// Reports individual edits after the list has changed. An incoming snapshot representing more
    /// than one edit raises a single Reset. Equal adjacent elements can make an edit index ambiguous.
    /// </summary>
    public event Action<NetListChangeEvent<T>>? OnItemChanged;

    private void Changed(NetListChangeEvent<T> change)
    {
        OnItemChanged?.Invoke(change);
        OnChanged?.Invoke();
    }

    // Iron receives a whole snapshot. Report a single equivalent edit only if the
    // prefix and suffix agree, without constructing a quadratic diff for batches.
    private NetListChangeEvent<T> DescribeChange(List<T> next)
    {
        int delta = next.Count - Count;
        if (Math.Abs(delta) <= 1)
        {
            int common = Math.Min(Count, next.Count);
            int index = 0;
            var comparer = EqualityComparer<T>.Default;
            while (index < common && comparer.Equals(_items[index], next[index])) index++;
            int oldStart = index + (delta <= 0 ? 1 : 0);
            int newStart = index + (delta >= 0 ? 1 : 0);
            if (_items.Skip(oldStart).SequenceEqual(next.Skip(newStart)))
            {
                if (delta > 0) return new(NotifyCollectionChangedAction.Add, index, index, next[index]);
                if (delta < 0) return new(NotifyCollectionChangedAction.Remove, index, -1, OldValue: _items[index]);
                return new(NotifyCollectionChangedAction.Replace, index, index, next[index], _items[index]);
            }
        }
        return new(NotifyCollectionChangedAction.Reset, -1, -1);
    }

    bool IList.IsFixedSize => false;
    bool ICollection.IsSynchronized => false;
    object ICollection.SyncRoot => this;
    object? IList.this[int index] { get => this[index]; set => this[index] = (T)value!; }
    int IList.Add(object? value)
    {
        int index = Count;
        Add((T)value!);
        return index;
    }
    void IList.Insert(int index, object? value) => Insert(index, (T)value!);
    void IList.Remove(object? value)
    {
        int index = ((IList)_items).IndexOf(value);
        if (index >= 0) RemoveAt(index);
    }
    bool IList.Contains(object? value) => ((IList)_items).Contains(value);
    int IList.IndexOf(object? value) => ((IList)_items).IndexOf(value);
    void ICollection.CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);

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
            var old = _items[index];
            _items[index] = value;
            Changed(new(NotifyCollectionChangedAction.Replace, index, index, value, old));
        }
    }

    /// <inheritdoc cref="List{T}.Add" />
    public void Add(T item) => Insert(Count, item);

    /// <summary>Appends items in order, raising a change for each addition.</summary>
    public void AddRange(IEnumerable<T> collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        if (ReferenceEquals(collection, this)) collection = _items.ToArray();
        foreach (var item in collection) Add(item);
    }

    /// <inheritdoc cref="List{T}.ForEach"/>
    public void ForEach(Action<T> action) => _items.ForEach(action);

    /// <summary>Evaluates the predicate in order before removing matches from the last index to the first.</summary>
    public int RemoveAll(Predicate<T> match)
    {
        ArgumentNullException.ThrowIfNull(match);
        List<int>? indices = null;
        for (int i = 0; i < Count; i++)
            if (match(_items[i])) (indices ??= new()).Add(i);
        if (indices is null) return 0;
        for (int i = indices.Count - 1; i >= 0; i--) RemoveAt(indices[i]);
        return indices.Count;
    }

    /// <inheritdoc cref="List{T}.Clear" />
    public void Clear()
    {
        _items.Clear();
        Changed(new(NotifyCollectionChangedAction.Reset, -1, -1));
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
        Changed(new(NotifyCollectionChangedAction.Add, index, index, item));
    }

    /// <inheritdoc cref="List{T}.Remove" />
    public bool Remove(T item)
    {
        int index = IndexOf(item);
        if (index < 0) return false;
        RemoveAt(index);
        return true;
    }

    /// <inheritdoc cref="List{T}.RemoveAt" />
    public void RemoveAt(int index)
    {
        var old = _items[index];
        _items.RemoveAt(index);
        Changed(new(NotifyCollectionChangedAction.Remove, index, -1, OldValue: old));
    }

    /// <summary>Returns a shallow copy of the requested range without raising <see cref="OnChanged"/>.</summary>
    public List<T> Slice(int start, int length) => _items.GetRange(start, length);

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
public sealed class NetDictionary<TKey, TValue> : IDictionary<TKey, TValue>, IReadOnlyDictionary<TKey, TValue>, IDictionary, INetCollection where TKey : notnull
{
    void INetCollection.ReplaceFrom(object other)
    {
        var source = (NetDictionary<TKey, TValue>)other;
        var change = DescribeChange(source._items);
        if (change is null) return;
        _items.Clear();
        foreach (var (key, value) in source._items)
            _items[key] = value;
        Changed(change.Value);
    }

    private readonly Dictionary<TKey, TValue> _items = new();

    /// <summary>Reports individual key edits. Incoming snapshots with multiple edits raise a single Reset.</summary>
    public event Action<NetDictionaryChangeEvent<TKey, TValue>>? OnItemChanged;

    private void Changed(NetDictionaryChangeEvent<TKey, TValue> change)
    {
        OnItemChanged?.Invoke(change);
        OnChanged?.Invoke();
    }

    private NetDictionaryChangeEvent<TKey, TValue>? DescribeChange(Dictionary<TKey, TValue> next)
    {
        NetDictionaryChangeEvent<TKey, TValue>? change = null;
        foreach (var (key, old) in _items)
        {
            bool exists = next.TryGetValue(key, out var value);
            if (exists && EqualityComparer<TValue>.Default.Equals(old, value)) continue;
            if (change is not null) return new(NotifyCollectionChangedAction.Reset);
            change = new(exists ? NotifyCollectionChangedAction.Replace : NotifyCollectionChangedAction.Remove, key, value, old);
        }
        foreach (var (key, value) in next)
        {
            if (_items.ContainsKey(key)) continue;
            if (change is not null) return new(NotifyCollectionChangedAction.Reset);
            change = new(NotifyCollectionChangedAction.Add, key, value);
        }
        return change;
    }

    bool IDictionary.IsFixedSize => false;
    bool ICollection.IsSynchronized => false;
    object ICollection.SyncRoot => this;
    ICollection IDictionary.Keys => _items.Keys;
    ICollection IDictionary.Values => _items.Values;
    object? IDictionary.this[object key] { get => ((IDictionary)_items)[key]; set => this[(TKey)key] = (TValue)value!; }
    void IDictionary.Add(object key, object? value) => Add((TKey)key, (TValue)value!);
    bool IDictionary.Contains(object key) => ((IDictionary)_items).Contains(key);
    void IDictionary.Remove(object key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key is TKey typedKey) Remove(typedKey);
    }
    IDictionaryEnumerator IDictionary.GetEnumerator() => ((IDictionary)_items).GetEnumerator();
    void ICollection.CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);

    /// <summary>Raised after the contents change, locally or from the network.</summary>
    public event Action? OnChanged;

    /// <inheritdoc cref="Dictionary{TKey,TValue}.this" />
    public TValue this[TKey key]
    {
        get => _items[key];
        set
        {
            bool exists = _items.TryGetValue(key, out var old);
            _items[key] = value;
            Changed(new(exists ? NotifyCollectionChangedAction.Replace : NotifyCollectionChangedAction.Add, key, value, old));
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
        Changed(new(NotifyCollectionChangedAction.Add, key, value));
    }

    /// <inheritdoc />
    public void Add(KeyValuePair<TKey, TValue> item) => Add(item.Key, item.Value);

    /// <inheritdoc cref="Dictionary{TKey,TValue}.Clear" />
    public void Clear()
    {
        _items.Clear();
        Changed(new(NotifyCollectionChangedAction.Reset));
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
        if (!_items.Remove(key, out var old)) return false;
        Changed(new(NotifyCollectionChangedAction.Remove, key, OldValue: old));
        return true;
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
