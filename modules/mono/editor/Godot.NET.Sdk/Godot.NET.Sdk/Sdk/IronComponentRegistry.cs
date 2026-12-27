#nullable enable
using Godot;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using Iron.Networking;
using System.Reflection;
using System.Text.Json;

namespace Iron.Gameplay;

/// <summary>How an imported Vector3 is translated from the source coordinate system.</summary>
public enum SboxVectorMode
{
    /// <summary>Convert forward/left/up inches to right/up/back metres.</summary>
    Position,
    /// <summary>Change axes without scaling.</summary>
    Direction,
    /// <summary>Preserve all three numbers verbatim.</summary>
    Raw
}

/// <summary>Allow the registry to bind a serialized value to this compiled member.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class PropertyAttribute : Attribute
{
    /// <summary>Exact serialized name. Defaults to the C# member name.</summary>
    public string? Name { get; set; }
    public string? Title { get; set; }
    public SboxVectorMode VectorMode { get; set; } = SboxVectorMode.Position;
}

/// <summary>Fallback for an omitted [Property]. The value uses the same conversion and vector
/// mode as a serialized property. Without this attribute, C# member initializers are preserved.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class DefaultValueAttribute(object? value) : Attribute
{
    public object? Value { get; } = value;
}

/// <summary>Explicit mappings from serialized component names to compiled gameplay types.</summary>
public sealed class SboxComponentRegistry
{
    internal sealed record Entry(Func<Component> Create, Action<Component, JsonElement, SboxScene> Configure);
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);

    /// <summary>Register a compiled component. Without a callback, bind only members marked [Property].
    /// A callback replaces that binding for custom conversions. Both paths can resolve
    /// later siblings and cross-references because all registered components are attached before it runs.</summary>
    public SboxComponentRegistry Register<T>(string name, Action<T, JsonElement, SboxScene>? configure = null)
        where T : Component, new()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        entries.Add(name, new Entry(static () => new T(),
            configure == null ? PropertyBinder(typeof(T)) : (instance, data, scene) => configure((T)instance, data, scene)));
        return this;
    }

    private sealed record Binding(Type Type, SboxVectorMode Mode, Action<object, object?> Set);

    // Inspect only types supplied by game code, once per registration. Include private
    // members on base scripts but never expose the Component or Godot API to scene data.
    private static Action<Component, JsonElement, SboxScene> PropertyBinder(Type type)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.DeclaredOnly |
            BindingFlags.Public | BindingFlags.NonPublic;
        var bindings = new Dictionary<string, Binding>(StringComparer.Ordinal);
        var defaults = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        for (Type? current = type; current != null && current != typeof(Component); current = current.BaseType)
        {
            foreach (var member in current.GetMembers(flags))
            {
                if (member is not (PropertyInfo or FieldInfo) ||
                    member.GetCustomAttribute<PropertyAttribute>(inherit: false) is not { } attr) continue;
                string name = attr.Name ?? member.Name;
                Binding binding = member switch
                {
                    FieldInfo field when !field.IsInitOnly => new(field.FieldType, attr.VectorMode, field.SetValue),
                    PropertyInfo property when property.SetMethod != null && property.GetIndexParameters().Length == 0 =>
                        new(property.PropertyType, attr.VectorMode, property.SetValue),
                    _ => throw new InvalidOperationException($"[Property] {current.Name}.{member.Name} is not writable")
                };
                if (string.IsNullOrWhiteSpace(name) || !bindings.TryAdd(name, binding))
                    throw new InvalidOperationException($"Invalid or duplicate [Property] name '{name}' on {type.Name}");
                if (member.GetCustomAttribute<DefaultValueAttribute>(inherit: false) is { } fallback)
                    defaults.Add(name, JsonSerializer.SerializeToElement(fallback.Value));
            }
        }

        return (component, data, scene) =>
        {
            // Convert the entire input before invoking any property setter on this component.
            var converted = new Dictionary<string, object?>(StringComparer.Ordinal);
            void Read(string name, JsonElement input)
            {
                if (!bindings.TryGetValue(name, out var binding)) return;
                try
                {
                    if (converted.ContainsKey(name)) throw new FormatException("Duplicate property");
                    converted.Add(name, scene.PropertyValue(input, binding.Type, binding.Mode));
                }
                catch (Exception e) when (ConversionError(e))
                {
                    throw new FormatException($"Invalid {type.Name}.{name} ({binding.Type.Name}): {e.Message}", e);
                }
            }
            foreach (var field in data.EnumerateObject()) Read(field.Name, field.Value);
            foreach (var (name, fallback) in defaults)
                if (!converted.ContainsKey(name)) Read(name, fallback);
            foreach (var (name, value) in converted)
            {
                try { bindings[name].Set(component, value); }
                catch (Exception e) when (ConversionError(e))
                {
                    throw new FormatException($"Cannot set {type.Name}.{name}: {e.GetBaseException().Message}", e);
                }
            }
        };
    }

    internal static bool ConversionError(Exception error) => error is FormatException or InvalidOperationException
        or OverflowException or ArgumentException or TargetInvocationException or InvalidCastException;

    internal Entry? Find(string name) => entries.GetValueOrDefault(name);
}

public sealed partial class SboxScene
{
    private bool bindingComponents;

    // An explicit value allowlist keeps binding independent of runtime JSON type
    // metadata and avoids invoking constructors or converters from scene data.
    internal object? PropertyValue(JsonElement value, Type type, SboxVectorMode mode)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        if (value.ValueKind == JsonValueKind.Null)
        {
            if (!type.IsValueType || underlying != null) return null;
            throw new FormatException("Null requires a reference or nullable value");
        }
        type = underlying ?? type;
        if (type.IsSZArray)
        {
            var element = type.GetElementType()!;
            var array = Array.CreateInstance(element, value.GetArrayLength());
            FillSequence(array, element, value, mode);
            return array;
        }
        if (type.IsConstructedGenericType)
        {
            // Use only known containers, never a constructor chosen by JSON or a user-defined
            // collection implementation. Interface properties receive a standard concrete value.
            var definition = type.GetGenericTypeDefinition();
            var args = type.GetGenericArguments();
            bool set = definition == typeof(HashSet<>) || definition == typeof(ISet<>) ||
                definition == typeof(IReadOnlySet<>);
            if (set || definition == typeof(List<>) || definition == typeof(IList<>) ||
                definition == typeof(ICollection<>) || definition == typeof(IEnumerable<>) ||
                definition == typeof(IReadOnlyList<>) || definition == typeof(IReadOnlyCollection<>) ||
                definition == typeof(NetList<>))
            {
                var concrete = definition == typeof(NetList<>) ? type : typeof(List<>).MakeGenericType(args);
                var list = (IList)Activator.CreateInstance(concrete)!;
                FillSequence(list, args[0], value, mode);
                return set ? Activator.CreateInstance(typeof(HashSet<>).MakeGenericType(args), new object[] { list }) : list;
            }
            if (definition == typeof(Dictionary<,>) || definition == typeof(IDictionary<,>) ||
                definition == typeof(IReadOnlyDictionary<,>) || definition == typeof(NetDictionary<,>))
            {
                var concrete = definition == typeof(NetDictionary<,>) ? type : typeof(Dictionary<,>).MakeGenericType(args);
                var dictionary = (IDictionary)Activator.CreateInstance(concrete)!;
                foreach (var field in value.EnumerateObject())
                {
                    try
                    {
                        var key = DictionaryKey(field.Name, args[0]);
                        if (dictionary.Contains(key)) throw new FormatException("Duplicate dictionary key");
                        dictionary.Add(key, PropertyValue(field.Value, args[1], mode));
                    }
                    catch (Exception e) when (SboxComponentRegistry.ConversionError(e))
                    {
                        throw new FormatException($"Key '{field.Name}': {e.Message}", e);
                    }
                }
                return dictionary;
            }
        }
        if (typeof(Node).IsAssignableFrom(type))
        {
            var resolved = ResolveReference(value);
            if (resolved == null || !type.IsInstanceOfType(resolved))
                throw new FormatException($"Unresolved or incompatible reference to {type.Name}");
            return resolved;
        }
        if (type.IsEnum)
        {
            if (value.ValueKind is JsonValueKind.String or JsonValueKind.Number) return EnumValue(type, value.ToString());
            throw new FormatException($"Invalid {type.Name} value");
        }
        switch (Type.GetTypeCode(type))
        {
            case TypeCode.String: return value.GetString();
            case TypeCode.Boolean: return value.GetBoolean();
            case TypeCode.Byte: return value.GetByte();
            case TypeCode.SByte: return value.GetSByte();
            case TypeCode.Int16: return value.GetInt16();
            case TypeCode.UInt16: return value.GetUInt16();
            case TypeCode.Int32: return value.GetInt32();
            case TypeCode.UInt32: return value.GetUInt32();
            case TypeCode.Int64: return value.GetInt64();
            case TypeCode.UInt64: return value.GetUInt64();
            case TypeCode.Decimal: return value.GetDecimal();
            case TypeCode.Single:
                float f = value.GetSingle();
                return float.IsFinite(f) ? f : throw new FormatException("Non-finite number");
            case TypeCode.Double:
                double d = value.GetDouble();
                return double.IsFinite(d) ? d : throw new FormatException("Non-finite number");
        }
        if (type == typeof(Guid)) return value.GetGuid();
        if (type == typeof(Vector2))
        {
            var v = Values(value.GetString()!, 2);
            return new Vector2(v[0], v[1]);
        }
        if (type == typeof(Vector3))
        {
            var v = Values(value.GetString()!, 3);
            var direction = new Vector3(-v[1], v[2], -v[0]);
            return mode switch
            {
                SboxVectorMode.Position => direction * MetresPerInch,
                SboxVectorMode.Direction => direction,
                SboxVectorMode.Raw => new Vector3(v[0], v[1], v[2]),
                _ => throw new FormatException("Invalid vector mode")
            };
        }
        if (type == typeof(Color) || type == typeof(Vector4) || type == typeof(Quaternion))
        {
            var v = Values(value.GetString()!, 4);
            if (type == typeof(Color)) return new Color(v[0], v[1], v[2], v[3]);
            if (type == typeof(Vector4)) return new Vector4(v[0], v[1], v[2], v[3]);
            var q = new Quaternion(-v[1], v[2], -v[0], v[3]);
            if (!float.IsFinite(q.LengthSquared()) || q.LengthSquared() < 1e-12f)
                throw new FormatException("Invalid quaternion");
            return q.Normalized();
        }
        throw new FormatException($"Unsupported [Property] type {type.Name}, register a conversion callback");
    }

    private void FillSequence(IList items, Type element, JsonElement value, SboxVectorMode mode)
    {
        int index = 0;
        foreach (var entry in value.EnumerateArray())
        {
            try
            {
                var item = PropertyValue(entry, element, mode);
                if (items.IsFixedSize) items[index] = item;
                else items.Add(item);
            }
            catch (Exception e) when (SboxComponentRegistry.ConversionError(e))
            {
                throw new FormatException($"Element [{index}]: {e.Message}", e);
            }
            ++index;
        }
    }

    private static object EnumValue(Type type, string text)
    {
        if (Enum.TryParse(type, text, true, out var result) &&
            (Enum.IsDefined(type, result!) || type.IsDefined(typeof(FlagsAttribute), false))) return result!;
        throw new FormatException($"Invalid {type.Name} value");
    }

    private static object DictionaryKey(string name, Type type)
    {
        if (type == typeof(string)) return name;
        if (type == typeof(Guid)) return Guid.Parse(name);
        if (type.IsEnum) return EnumValue(type, name);
        if (type == typeof(bool) || Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.UInt64)
            return Convert.ChangeType(name, type, CultureInfo.InvariantCulture);
        throw new FormatException($"Unsupported dictionary key type {type.Name}");
    }

    /// <summary>Bind explicitly registered component types on a detached scene. No script path or class
    /// is loaded from the document. Configure callbacks should only mutate their own new component.</summary>
    public int BindComponents(SboxComponentRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        if (bindingComponents || Root.IsInsideTree() || Root.GetParent() != null)
            throw new InvalidOperationException("Bind components once per batch before attaching the scene");
        var pending = new List<(int Index, string Type, SboxComponentRegistry.Entry Entry, Guid? Id)>();
        var ids = new HashSet<Guid>();
        for (int i = 0; i < UnhandledComponents.Count; ++i)
        {
            var (_, data) = UnhandledComponents[i];
            string type = Text(data, "__type");
            if (registry.Find(type) is not { } entry) continue;
            Guid? id = null;
            if (data.TryGetProperty("__guid", out var guid))
            {
                id = guid.GetGuid();
                if (Objects.ContainsKey(id.Value) || !ids.Add(id.Value)) throw new FormatException($"Duplicate GUID {id}");
            }
            pending.Add((i, type, entry, id));
        }
        if (pending.Count == 0) return 0;
        // Parenting can install additional [RequireComponent] siblings immediately. Snapshot
        // existing components on affected owners so a failed attempt can be retried cleanly.
        var existing = new Dictionary<Node, HashSet<ulong>>();
        foreach (var item in pending)
        {
            var owner = UnhandledComponents[item.Index].Owner;
            if (existing.ContainsKey(owner)) continue;
            var before = new HashSet<ulong>();
            foreach (Node child in owner.GetChildren())
                if (child is Component) before.Add(child.GetInstanceId());
            existing.Add(owner, before);
        }
        var diagnostics = Warnings.ToArray();
        var created = new List<Component>(pending.Count);
        bindingComponents = true;
        try
        {
            foreach (var item in pending)
            {
                var (owner, data) = UnhandledComponents[item.Index];
                var instance = item.Entry.Create();
                created.Add(instance);
                instance.Name = instance.GetType().Name;
                Attach(owner, instance, data);
            }
            for (int i = 0; i < pending.Count; ++i)
            {
                var item = pending[i];
                item.Entry.Configure.Invoke(created[i], UnhandledComponents[item.Index].Data, this);
            }
        }
        catch
        {
            for (int i = created.Count - 1; i >= 0; --i)
            {
                if (pending[i].Id is Guid id) Objects.Remove(id);
                if (GodotObject.IsInstanceValid(created[i])) created[i].Free();
            }
            foreach (var (owner, before) in existing)
            {
                if (!GodotObject.IsInstanceValid(owner)) continue;
                foreach (Node child in owner.GetChildren())
                    if (GodotObject.IsInstanceValid(child) && child is Component && !before.Contains(child.GetInstanceId()))
                        child.Free();
            }
            Warnings.Clear();
            Warnings.AddRange(diagnostics);
            throw;
        }
        finally { bindingComponents = false; }

        for (int i = pending.Count - 1; i >= 0; --i)
        {
            var item = pending[i];
            Warnings.Remove($"Unsupported component {item.Type} on {UnhandledComponents[item.Index].Owner.Name}");
            UnhandledComponents.RemoveAt(item.Index);
        }
        return pending.Count;
    }
}
