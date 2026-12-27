// Portions Copyright (c) 2025 Facepunch Studios Ltd. MIT License.
// Derived from Facepunch/sbox-public engine/Sandbox.Hotload/Upgraders/ArrayUpgrader.cs @ 41ce7bed.
// Adapted for Iron Engine: unaffected arrays are shared, and swapped structs
// whose layout did not change are copied bitwise through managed references instead of the IL-emitting converter.

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Iron.HotReload;

[UpgraderGroup(typeof(ReferenceTypeUpgraderGroup))]
internal sealed class ArrayUpgrader : Hotload.InstanceUpgrader
{
    private readonly Dictionary<(Type, Type), bool> _layoutCache = new();
    private readonly Dictionary<Type, bool> _unmanagedCache = new();
    private readonly Dictionary<Type, bool> _skippableElements = new();
    private SkipUpgrader _skip = null!;
    private AutoSkipUpgrader? _autoSkip;

    protected override void OnInitialize()
    {
        _skip = GetUpgrader<SkipUpgrader>();
        _autoSkip = GetUpgraderOrDefault<AutoSkipUpgrader>();
    }

    protected override void OnClearCache()
    {
        _layoutCache.Clear();
        _unmanagedCache.Clear();
        _skippableElements.Clear();
    }

    public override bool ShouldProcessType(Type type) => type.IsArray;

    /// <summary>Types that never change and never reference reloaded objects: bool, float, pointers, plain structs.</summary>
    public bool CanSkipType(Type type)
    {
        if (type.IsPrimitive || type.IsPointer || type == typeof(string)) return true;
        if (_skippableElements.TryGetValue(type, out var skip)) return skip;
        if (type.IsEnum) return _skippableElements[type] = GetNewType(type) == type;
        if (!type.IsValueType && !type.IsSealed) return false;
        return _skippableElements[type] = _skip.ShouldProcessType(type) || (_autoSkip?.ShouldProcessType(type) ?? false);
    }

    protected override bool OnTryCreateNewInstance(object oldInstance, out object? newInstance)
    {
        var oldArray = (Array)oldInstance;
        var oldType = oldArray.GetType();
        var oldElement = oldType.GetElementType()!;
        var newType = GetNewType(oldType);
        if (newType == null)
        {
            Discard($"array element type {oldElement.ToSimpleString()} was removed; the array is replaced with null");
            newInstance = null;
            return true;
        }
        var newElement = newType.GetElementType()!;
        if (newType == oldType && CanSkipType(oldElement))
        {
            newInstance = oldInstance;
            return true;
        }
        var lengths = Enumerable.Range(0, oldArray.Rank).Select(oldArray.GetLength).ToArray();
        var lower = Enumerable.Range(0, oldArray.Rank).Select(oldArray.GetLowerBound).ToArray();
        newInstance = oldArray.Rank == 1 && oldType.IsSZArray
            ? Array.CreateInstance(newElement, oldArray.Length)
            : Array.CreateInstance(newElement, lengths, lower);
        return true;
    }

    protected override bool OnTryUpgradeInstance(object oldInstance, object newInstance, bool createdElsewhere)
    {
        if (ReferenceEquals(oldInstance, newInstance)) return true;
        AddCachedInstance(oldInstance, newInstance);
        ScheduleProcessInstance(oldInstance, newInstance);
        return true;
    }

    protected override int OnProcessInstance(object oldInstance, object newInstance)
    {
        var oldArray = (Array)oldInstance;
        var newArray = (Array)newInstance;
        var oldElement = oldArray.GetType().GetElementType()!;
        var newElement = newArray.GetType().GetElementType()!;
        if (oldArray.Length == 0) return 1;

        if (oldElement == newElement && oldElement.IsValueType && CanSkipType(oldElement))
        {
            Array.Copy(oldArray, newArray, oldArray.Length);
            return 1;
        }
        if (oldElement.IsValueType && !oldElement.IsPrimitive && !oldElement.IsEnum && CanBlockCopy(oldElement, newElement))
        {
            BlockCopy(oldArray, newArray, oldElement);
            return 1;
        }

        var oldPath = CurrentPath;
        if (TracePaths && oldPath != null) CurrentPath = oldPath[typeof(int)];
        try
        {
            var indices = new int[oldArray.Rank];
            for (var i = 0; i < oldArray.Rank; i++) indices[i] = oldArray.GetLowerBound(i);
            for (var count = 0; count < oldArray.Length; count++)
            {
                newArray.SetValue(GetNewInstance(oldArray.GetValue(indices)), indices);
                for (var d = indices.Length - 1; d >= 0; d--)
                {
                    if (++indices[d] < oldArray.GetLowerBound(d) + oldArray.GetLength(d)) break;
                    indices[d] = oldArray.GetLowerBound(d);
                }
            }
        }
        finally { CurrentPath = oldPath; }
        return oldArray.Length;
    }

    /// <summary>
    /// A swapped struct can be copied bitwise when it holds no references, and its fields (names, order, types)
    /// and size are unchanged.
    /// </summary>
    public bool CanBlockCopy(Type oldElement, Type newElement)
    {
        var key = (oldElement, newElement);
        if (_layoutCache.TryGetValue(key, out var cached)) return cached;
        return _layoutCache[key] = CheckLayout(oldElement, newElement);
    }

    private bool CheckLayout(Type oldType, Type newType)
    {
        try
        {
            if (oldType.IsGenericType || newType.IsGenericType) return false;
            if (!IsUnmanaged(oldType) || !IsUnmanaged(newType)) return false;
            if (SizeOf(oldType) != SizeOf(newType)) return false;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var oldFields = oldType.GetFields(flags);
            var newFields = newType.GetFields(flags);
            if (oldFields.Length != newFields.Length) return false;
            for (var i = 0; i < oldFields.Length; i++)
            {
                if (oldFields[i].Name != newFields[i].Name) return false;
                var oldField = oldFields[i].FieldType;
                var newField = newFields[i].FieldType;
                if (oldField != newField && !(oldField.IsValueType && newField.IsValueType && CanBlockCopy(oldField, newField))) return false;
            }
            return true;
        }
        catch (Exception e)
        {
            Log(HotloadEntryType.Warning, $"Exception while checking struct layout of {oldType.FullName}: {e.Message}");
            return false;
        }
    }

    private bool IsUnmanaged(Type type)
    {
        if (_unmanagedCache.TryGetValue(type, out var known)) return known;
        var method = typeof(RuntimeHelpers).GetMethod(nameof(RuntimeHelpers.IsReferenceOrContainsReferences))!.MakeGenericMethod(type);
        return _unmanagedCache[type] = !(bool)method.Invoke(null, null)!;
    }

    private static int SizeOf(Type type) => (int)typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf))!.MakeGenericMethod(type).Invoke(null, null)!;

    private static void BlockCopy(Array oldArray, Array newArray, Type element)
    {
        // Safe for arrays of structs without references: the bytes are plain data.
        var bytes = (long)SizeOf(element) * oldArray.Length;
        ref var source = ref MemoryMarshal.GetArrayDataReference(oldArray);
        ref var destination = ref MemoryMarshal.GetArrayDataReference(newArray);
        for (long done = 0; done < bytes;)
        {
            var chunk = (uint)Math.Min(bytes - done, int.MaxValue);
            Unsafe.CopyBlockUnaligned(ref Unsafe.Add(ref destination, (nint)done), ref Unsafe.Add(ref source, (nint)done), chunk);
            done += chunk;
        }
    }
}
