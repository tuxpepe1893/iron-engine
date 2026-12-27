// Portions Copyright (c) 2025 Facepunch Studios Ltd. MIT License.
// Behavior derived from Facepunch/sbox-public engine/Sandbox.Hotload/Upgraders/SpecialCases (ListUpgrader,
// DictionaryUpgrader, SetUpgrader, ConcurrentQueueUpgrader, WeakReferenceUpgrader, KeyedCollectionUpgrader) @ 41ce7bed,
// rewritten for Iron Engine's copy-based migration: a container that holds replaced objects is rebuilt through its
// public API (so its internal hashing and ordering invariants hold) and never modified in place.

using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Iron.HotReload;

/// <summary>
/// Rebuilds BCL collections that contain replaced objects. Elements are discovered while the container is being
/// processed; containers whose element types cannot be affected never get here (the skip upgraders keep them).
/// </summary>
internal abstract class ContainerUpgrader : Hotload.InstanceUpgrader
{
    protected abstract bool Handles(Type definition);

    public override bool ShouldProcessType(Type type)
    {
        if (!type.IsConstructedGenericType) return false;
        return Handles(type.GetGenericTypeDefinition());
    }

    protected abstract object CreateEmpty(object oldInstance, Type newType);
    protected abstract void Fill(object oldInstance, object newInstance);
    protected virtual bool Late => false;

    protected override bool OnTryCreateNewInstance(object oldInstance, out object? newInstance)
    {
        var oldType = oldInstance.GetType();
        var newType = GetNewType(oldType);
        if (newType == null)
        {
            Discard($"collection element type of {oldType.ToSimpleString()} was removed; the collection is replaced with null");
            newInstance = null;
            return true;
        }
        newInstance = CreateEmpty(oldInstance, newType);
        return true;
    }

    protected override bool OnTryUpgradeInstance(object oldInstance, object newInstance, bool createdElsewhere)
    {
        AddCachedInstance(oldInstance, newInstance);
        if (Late) ScheduleLateProcessInstance(oldInstance, newInstance);
        else ScheduleProcessInstance(oldInstance, newInstance);
        return true;
    }

    protected override int OnProcessInstance(object oldInstance, object newInstance)
    {
        var oldPath = CurrentPath;
        if (TracePaths && oldPath != null) CurrentPath = oldPath[typeof(int)];
        try { Fill(oldInstance, newInstance); }
        finally { CurrentPath = oldPath; }
        return 1;
    }

    /// <summary>Populates the candidates discovered so far, so that they can be hashed and compared.</summary>
    protected void CompleteCandidates() => Hotload.CompleteCandidates();

    protected static bool IsSimpleKey(Type key) => key.IsPrimitive || key.IsEnum || key == typeof(string) || key == typeof(Guid);

    /// <summary>The comparer of the replacement collection: framework defaults map to the new type's defaults.</summary>
    protected object? MapComparer(object? comparer, Type oldKey, Type newKey, bool equality)
    {
        if (comparer == null) return null;
        var oldDefault = DefaultComparer(oldKey, equality);
        if (ReferenceEquals(comparer, oldDefault)) return DefaultComparer(newKey, equality);
        return GetNewInstance(comparer);
    }

    private static object? DefaultComparer(Type key, bool equality)
        => (equality ? typeof(EqualityComparer<>) : typeof(Comparer<>)).MakeGenericType(key).GetProperty("Default")!.GetValue(null);
}

[UpgraderGroup(typeof(CollectionsUpgraderGroup))]
internal sealed class ListUpgrader : ContainerUpgrader
{
    protected override bool Handles(Type definition) => definition == typeof(List<>);
    protected override object CreateEmpty(object oldInstance, Type newType) => Activator.CreateInstance(newType, ((ICollection)oldInstance).Count)!;

    protected override void Fill(object oldInstance, object newInstance)
    {
        var oldList = (IList)oldInstance;
        var newList = (IList)newInstance;
        newList.Clear();
        var oldElement = oldList.GetType().GetGenericArguments()[0];
        var newElement = newList.GetType().GetGenericArguments()[0];
        var array = GetUpgrader<ArrayUpgrader>();
        if (oldElement == newElement && oldElement.IsValueType && array.CanSkipType(oldElement))
        {
            foreach (var item in oldList) newList.Add(item);
            return;
        }
        foreach (var item in oldList)
            newList.Add(GetNewInstance(item));
    }
}

/// <summary>Queue, Stack, LinkedList and the lock-free variants: rebuilt in their enumeration order.</summary>
[UpgraderGroup(typeof(CollectionsUpgraderGroup))]
internal sealed class SequenceUpgrader : ContainerUpgrader
{
    protected override bool Handles(Type d) => d == typeof(Queue<>) || d == typeof(Stack<>) || d == typeof(LinkedList<>) ||
        d == typeof(ConcurrentQueue<>) || d == typeof(ConcurrentStack<>) || d == typeof(ConcurrentBag<>);

    protected override object CreateEmpty(object oldInstance, Type newType) => Activator.CreateInstance(newType)!;

    protected override void Fill(object oldInstance, object newInstance)
    {
        var definition = oldInstance.GetType().GetGenericTypeDefinition();
        var items = ((IEnumerable)oldInstance).Cast<object?>().Select(GetNewInstance).ToList();
        var type = newInstance.GetType();
        // Stack enumerators yield the top first, so they are replayed bottom first.
        if (definition == typeof(Stack<>) || definition == typeof(ConcurrentStack<>)) items.Reverse();
        var method = definition == typeof(Queue<>) || definition == typeof(ConcurrentQueue<>) ? "Enqueue"
            : definition == typeof(Stack<>) || definition == typeof(ConcurrentStack<>) ? "Push"
            : definition == typeof(ConcurrentBag<>) ? "Add" : "AddLast";
        var add = type.GetMethod(method, new[] { type.GetGenericArguments()[0] })!;
        foreach (var item in items) add.Invoke(newInstance, new[] { item });
    }
}

[UpgraderGroup(typeof(CollectionsUpgraderGroup))]
internal sealed class SetUpgrader : ContainerUpgrader
{
    protected override bool Handles(Type d) => d == typeof(HashSet<>) || d == typeof(SortedSet<>);
    protected override bool Late => true;

    protected override object CreateEmpty(object oldInstance, Type newType)
    {
        var oldType = oldInstance.GetType();
        var definition = oldType.GetGenericTypeDefinition();
        var oldKey = oldType.GetGenericArguments()[0];
        var newKey = newType.GetGenericArguments()[0];
        if (Strict && !IsSimpleKey(newKey) && oldKey != newKey)
            throw Reject("set elements require a side-effect-free hash adapter");
        var comparer = oldType.GetProperty("Comparer")!.GetValue(oldInstance);
        var mapped = MapComparer(comparer, oldKey, newKey, definition == typeof(HashSet<>));
        return Activator.CreateInstance(newType, mapped)!;
    }

    protected override void Fill(object oldInstance, object newInstance)
    {
        var add = newInstance.GetType().GetMethod("Add")!;
        var items = ((IEnumerable)oldInstance).Cast<object?>().ToArray();
        var retained = 0;
        foreach (var old in items)
        {
            var mapped = GetNewInstance(old);
            if (mapped != null || old == null) items[retained++] = mapped;
        }
        CompleteCandidates();
        for (var i = 0; i < retained; i++)
        {
            if (!(bool)add.Invoke(newInstance, new[] { items[i] })!)
                Discard("set elements became duplicates");
        }
    }
}

/// <summary>Dictionary, SortedDictionary, SortedList and ConcurrentDictionary: keys are rehashed by the new instance.</summary>
[UpgraderGroup(typeof(CollectionsUpgraderGroup))]
internal sealed class DictionaryUpgrader : ContainerUpgrader
{
    protected override bool Handles(Type d) => d == typeof(Dictionary<,>) || d == typeof(SortedDictionary<,>) || d == typeof(SortedList<,>) || d == typeof(ConcurrentDictionary<,>);
    // Keys must be fully populated before they are hashed, so entries are added after the plain instances were filled.
    protected override bool Late => true;

    protected override object CreateEmpty(object oldInstance, Type newType)
    {
        var oldType = oldInstance.GetType();
        var definition = oldType.GetGenericTypeDefinition();
        var oldKey = oldType.GetGenericArguments()[0];
        var newKey = newType.GetGenericArguments()[0];
        // Rehashing arbitrary user keys runs their GetHashCode; strict migrations refuse that.
        if (Strict && !IsSimpleKey(newKey) && oldKey != newKey)
            throw Reject("dictionary keys require a side-effect-free hash adapter");
        var comparer = oldType.GetProperty("Comparer")!.GetValue(oldInstance);
        var mapped = MapComparer(comparer, oldKey, newKey, equality: definition == typeof(Dictionary<,>) || definition == typeof(ConcurrentDictionary<,>));
        return Activator.CreateInstance(newType, mapped)!;
    }

    protected override void Fill(object oldInstance, object newInstance)
    {
        var target = (IDictionary)newInstance;
        // Snapshot before running replacement constructors. Reuse the same storage for migrated entries.
        var source = (IDictionary)oldInstance;
        var entries = new DictionaryEntry[source.Count];
        var count = 0;
        foreach (DictionaryEntry entry in source)
        {
            if (count == entries.Length) throw Reject("dictionary changed during migration");
            entries[count++] = entry;
        }
        if (count != entries.Length) throw Reject("dictionary changed during migration");

        var retained = 0;
        foreach (var entry in entries)
        {
            var key = GetNewInstance(entry.Key);
            if (key != null) entries[retained++] = new DictionaryEntry(key, GetNewInstance(entry.Value));
        }
        CompleteCandidates();
        var expected = 0;
        var warned = false;
        for (var i = 0; i < retained; i++)
        {
            var entry = entries[i];
            try
            {
                target.Add(entry.Key, entry.Value);
                expected++;
            }
            catch (ArgumentException) when (target.Contains(entry.Key))
            {
                if (!warned) Discard("dictionary keys became duplicates");
                warned = true;
            }
        }
        // ConcurrentDictionary.Count takes every stripe lock.
        if (target.Count != expected) throw Reject("dictionary changed during migration");
    }
}

/// <summary>WeakReference, WeakReference&lt;T&gt; and ConditionalWeakTable follow their live targets.</summary>
[UpgraderGroup(typeof(CollectionsUpgraderGroup))]
internal sealed class WeakReferenceUpgrader : ContainerUpgrader
{
    protected override bool Handles(Type d) => d == typeof(WeakReference<>) || d == typeof(ConditionalWeakTable<,>);

    public override bool ShouldProcessType(Type type) => type == typeof(WeakReference) || base.ShouldProcessType(type);

    protected override bool OnTryCreateNewInstance(object oldInstance, out object? newInstance)
    {
        if (oldInstance is WeakReference weak)
        {
            var target = weak.Target;
            var migrated = target == null ? null : GetNewInstance(target);
            newInstance = new WeakReference(migrated, weak.TrackResurrection);
            AddCachedInstance(oldInstance, newInstance);
            return true;
        }
        return base.OnTryCreateNewInstance(oldInstance, out newInstance);
    }

    protected override object CreateEmpty(object oldInstance, Type newType)
    {
        if (newType.GetGenericTypeDefinition() == typeof(ConditionalWeakTable<,>)) return Activator.CreateInstance(newType)!;
        var target = oldInstance.GetType().GetMethod("TryGetTarget")!;
        var args = new object?[] { null };
        var alive = (bool)target.Invoke(oldInstance, args)!;
        var migrated = alive ? GetNewInstance(args[0]) : null;
        return Activator.CreateInstance(newType, migrated)!;
    }

    protected override bool OnTryUpgradeInstance(object oldInstance, object newInstance, bool createdElsewhere)
    {
        if (oldInstance is WeakReference) return false;
        if (oldInstance.GetType().GetGenericTypeDefinition() == typeof(WeakReference<>)) { AddCachedInstance(oldInstance, newInstance); return true; }
        return base.OnTryUpgradeInstance(oldInstance, newInstance, createdElsewhere);
    }

    protected override void Fill(object oldInstance, object newInstance)
    {
        var newType = newInstance.GetType();
        var add = newType.GetMethod("AddOrUpdate")!;
        foreach (var pair in (IEnumerable)oldInstance)
        {
            var pairType = pair.GetType();
            var key = pairType.GetProperty("Key")!.GetValue(pair);
            var value = pairType.GetProperty("Value")!.GetValue(pair);
            var migratedKey = GetNewInstance(key);
            if (migratedKey != null) add.Invoke(newInstance, new[] { migratedKey, GetNewInstance(value) });
        }
    }
}

/// <summary>JsonDocument owns pooled buffers, and JsonSerializerOptions caches contracts of the old types.</summary>
[UpgraderGroup(typeof(RootUpgraderGroup)), AttemptAfter(typeof(ReferenceTypeUpgraderGroup))]
internal sealed class JsonUpgrader : Hotload.InstanceUpgrader
{
    public override bool ShouldProcessType(Type type)
        => type == typeof(System.Text.Json.JsonDocument) || type == typeof(System.Text.Json.JsonElement) || type == typeof(System.Text.Json.JsonSerializerOptions);

    protected override bool OnTryCreateNewInstance(object oldInstance, out object? newInstance)
    {
        if (!oldInstance.GetType().IsValueType && CachedUpgrader.TryGetCachedInstance(oldInstance, out newInstance)) return true;
        switch (oldInstance)
        {
            case System.Text.Json.JsonDocument document:
                newInstance = System.Text.Json.JsonDocument.Parse(document.RootElement.GetRawText());
                AddCachedInstance(oldInstance, newInstance);
                return true;
            case System.Text.Json.JsonElement element:
                newInstance = element.Clone();
                return true;
            default:
                // Options that were used keep a contract cache for the old types; a copy starts with an empty cache.
                var options = (System.Text.Json.JsonSerializerOptions)oldInstance;
                var copy = new System.Text.Json.JsonSerializerOptions(options);
                AddCachedInstance(oldInstance, copy);
                newInstance = copy;
                ScheduleProcessInstance(oldInstance, copy);
                return true;
        }
    }

    protected override bool OnTryUpgradeInstance(object oldInstance, object newInstance, bool createdElsewhere) => false;

    protected override int OnProcessInstance(object oldInstance, object newInstance)
    {
        var options = (System.Text.Json.JsonSerializerOptions)oldInstance;
        var copy = (System.Text.Json.JsonSerializerOptions)newInstance;
        for (var i = 0; i < copy.Converters.Count; i++)
            if (IsSwappedType(options.Converters[i].GetType()) && GetNewInstance(options.Converters[i]) is System.Text.Json.Serialization.JsonConverter converter)
                copy.Converters[i] = converter;
        // The default resolver is stateless; a source-generated context of a reloaded assembly is replaced.
        if (options.TypeInfoResolver != null && IsSwappedType(options.TypeInfoResolver.GetType()) &&
            GetNewInstance(options.TypeInfoResolver) is System.Text.Json.Serialization.Metadata.IJsonTypeInfoResolver resolver)
            copy.TypeInfoResolver = resolver;
        return 1;
    }
}
