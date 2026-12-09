// Portions Copyright (c) 2025 Facepunch Studios Ltd. MIT License.
// Attribute and interface contracts follow Facepunch/sbox-public engine/Sandbox.System (SkipHotloadAttribute,
// IHotloadManaged) and engine/Sandbox.Hotload (InitializedByAttribute) @ d8a8c6ce, reimplemented for Iron Engine.

using System.Reflection;
using System.Text;

namespace Iron.HotReload;

/// <summary>
/// Excludes a type or field from migration. On a type of a persistent assembly, its instances are carried over
/// by reference, so they must never (transitively) hold objects of a reloaded assembly. On a field, the value is
/// not copied into the replacement instance (the field stays unset), and a static field is not visited.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
public sealed class SkipHotloadAttribute : Attribute { }

/// <summary>
/// Implemented by objects that want to take part in a reload. Callbacks run on the engine thread; the Destroyed
/// hook runs while the candidate graph is prepared (the old instance must not be modified), the others after
/// the reload committed.
/// </summary>
public interface IHotloadManaged
{
    /// <summary>The old instance is being replaced; store state to hand to its successor.</summary>
    public void Destroyed(Dictionary<string, object?> state) { }

    /// <summary>The new instance was created from a replaced instance (and the state it stored).</summary>
    public void Created(Dictionary<string, object?> state) { }

    /// <summary>The instance was not replaced.</summary>
    public void Persisted() { }

    /// <summary>The instance could not be carried over (its type was removed).</summary>
    public void Failed() { }
}

/// <summary>
/// Names a method that initializes this field on a candidate created by reload, when the field has no
/// counterpart in the live instance. A null name deliberately leaves the field uninitialized.
/// </summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class InitializedByAttribute : Attribute
{
    public string? MethodName { get; }
    public InitializedByAttribute(string? methodName) => MethodName = methodName;
}

internal static class HotloadExtensions
{
    public static bool HasAttribute<T>(this MemberInfo member) where T : Attribute => member.IsDefined(typeof(T), false);

    public static string ToSimpleString(this Type type)
    {
        if (type.IsGenericParameter) return type.Name;
        if (type.IsArray) return type.GetElementType()!.ToSimpleString() + "[" + new string(',', type.GetArrayRank() - 1) + "]";
        if (type.IsByRef) return type.GetElementType()!.ToSimpleString() + "&";
        var builder = new StringBuilder();
        if (type.DeclaringType != null && !type.IsGenericParameter)
            builder.Append(type.DeclaringType.ToSimpleString()).Append('.');
        else if (!string.IsNullOrEmpty(type.Namespace))
            builder.Append(type.Namespace).Append('.');
        var name = type.Name;
        var tick = name.IndexOf('`');
        builder.Append(tick < 0 ? name : name[..tick]);
        if (type.IsGenericType)
            builder.Append('<').Append(string.Join(", ", type.GetGenericArguments().Select(a => a.ToSimpleString()))).Append('>');
        return builder.ToString();
    }

    public static bool IsBackingField(this FieldInfo field)
        => GeneratedName.TryParse(field.Name, out var name) && name.Kind == GeneratedNameKind.AutoPropertyBackingField;

    public static bool TryGetBackedProperty(this FieldInfo field, out PropertyInfo? property)
    {
        if (!GeneratedName.TryParse(field.Name, out var name) || name.Kind != GeneratedNameKind.AutoPropertyBackingField || name.ScopeName == null)
        {
            property = null;
            return false;
        }
        property = field.DeclaringType!.GetProperty(name.ScopeName,
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
        return property != null;
    }
}

internal static class Assert
{
    public static void True(bool condition, string? message = null)
    {
        if (!condition) throw new InvalidOperationException(message ?? "Hotload assertion failed.");
    }

    public static void NotNull(object? value, string? message = null)
    {
        if (value == null) throw new InvalidOperationException(message ?? "Hotload assertion failed: unexpected null.");
    }

    public static void AreEqual<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Hotload assertion failed: expected {expected}, got {actual}.");
    }
}
