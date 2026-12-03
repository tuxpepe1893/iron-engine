using System.Reflection;
using Godot;
using Iron.Networking;

namespace Iron.Networking.Godot;

// Godot-aware member scan: BCL primitives behave exactly as in SyncModel,
// while engine structs decompose into synthetic float members
// ("Position.x") so the codec, fingerprint, and schema guard keep working
// unchanged. Vector2/3/4, Quaternion (x/y/z/w), and Color (r/g/b/a) are
// supported; anything else follows the BCL validation errors.
public static class GodotSyncModel
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly IReadOnlyDictionary<Type, string[]> Components = new Dictionary<Type, string[]>
    {
        [typeof(Vector2)] = new[] { "x", "y" },
        [typeof(Vector3)] = new[] { "x", "y", "z" },
        [typeof(Vector4)] = new[] { "x", "y", "z", "w" },
        [typeof(Quaternion)] = new[] { "x", "y", "z", "w" },
        [typeof(Color)] = new[] { "r", "g", "b", "a" },
    };

    public static IReadOnlyList<SyncMember> Scan(Type type)
    {
        var members = new List<SyncMember>();
        for (var current = type; current != null && current != typeof(object); current = current.BaseType)
        {
            foreach (var field in current.GetFields(Declared))
            {
                var attribute = field.GetCustomAttribute<IronSyncAttribute>(true);
                if (attribute == null) continue;
                if (field.IsStatic) throw new InvalidOperationException($"[IronSync] {type}.{field.Name}: replicated members must be instance members");
                AddMember(members, type, field.Name, field.FieldType, attribute.Flags, field.GetValue!, field.SetValue);
            }
            foreach (var property in current.GetProperties(Declared))
            {
                var attribute = property.GetCustomAttribute<IronSyncAttribute>(true);
                if (attribute == null) continue;
                if (property.GetGetMethod(true)?.IsStatic == true) throw new InvalidOperationException($"[IronSync] {type}.{property.Name}: replicated members must be instance members");
                if (property.GetGetMethod(true) == null || property.GetSetMethod(true) == null) throw new InvalidOperationException($"[IronSync] {type}.{property.Name}: replicated properties need a getter and a setter");
                var get = property.GetGetMethod(true)!;
                var set = property.GetSetMethod(true)!;
                AddMember(members, type, property.Name, property.PropertyType, attribute.Flags,
                    target => get.Invoke(target, null),
                    (target, value) => set.Invoke(target, new[] { value }));
            }
        }
        if (members.GroupBy(m => m.Name).Any(g => g.Count() > 1))
            throw new InvalidOperationException($"[IronSync] {type}: duplicate replicated member name");
        members.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return members;
    }

    private static void AddMember(List<SyncMember> members, Type type, string name, Type memberType, IronSyncFlags flags, Func<object, object?> read, Action<object, object?> write)
    {
        if (SyncMember.IsSupported(memberType))
        {
            members.Add(new SyncMember(name, memberType, flags, read, write));
            return;
        }
        if (!Components.TryGetValue(memberType, out var components))
            throw new InvalidOperationException($"[IronSync] {type}.{name}: unsupported type {memberType}");
        foreach (var component in components)
        {
            string componentName = name + "." + component;
            members.Add(new SyncMember(componentName, typeof(float), flags,
                target => ReadComponent(read(target), memberType, component),
                (target, value) => WriteComponent(target, read, write, memberType, component, value)));
        }
    }

    private static object ReadComponent(object? boxed, Type memberType, string component)
    {
        if (boxed == null) throw new InvalidOperationException("replicated struct value is null");
        if (memberType == typeof(Vector2)) { var v = (Vector2)boxed; return component == "x" ? v.X : v.Y; }
        if (memberType == typeof(Vector3)) { var v = (Vector3)boxed; return component == "x" ? v.X : component == "y" ? v.Y : v.Z; }
        if (memberType == typeof(Vector4)) { var v = (Vector4)boxed; return component == "x" ? v.X : component == "y" ? v.Y : component == "z" ? v.Z : v.W; }
        if (memberType == typeof(Quaternion)) { var v = (Quaternion)boxed; return component == "x" ? v.X : component == "y" ? v.Y : component == "z" ? v.Z : v.W; }
        if (memberType == typeof(Color)) { var v = (Color)boxed; return component == "r" ? v.R : component == "g" ? v.G : component == "b" ? v.B : v.A; }
        throw new InvalidOperationException($"unsupported replicated struct {memberType}");
    }

    private static void WriteComponent(object target, Func<object, object?> read, Action<object, object?> write, Type memberType, string component, object? value)
    {
        float f = value is float v ? v : throw new InvalidOperationException("replicated struct component must be a float");
        var boxed = read(target) ?? throw new InvalidOperationException("replicated struct value is null");
        if (memberType == typeof(Vector2)) { var current = (Vector2)boxed; write(target, component == "x" ? new Vector2(f, current.Y) : new Vector2(current.X, f)); return; }
        if (memberType == typeof(Vector3)) { var current = (Vector3)boxed; write(target, component == "x" ? new Vector3(f, current.Y, current.Z) : component == "y" ? new Vector3(current.X, f, current.Z) : new Vector3(current.X, current.Y, f)); return; }
        if (memberType == typeof(Vector4)) { var current = (Vector4)boxed; write(target, component == "x" ? new Vector4(f, current.Y, current.Z, current.W) : component == "y" ? new Vector4(current.X, f, current.Z, current.W) : component == "z" ? new Vector4(current.X, current.Y, f, current.W) : new Vector4(current.X, current.Y, current.Z, f)); return; }
        if (memberType == typeof(Quaternion)) { var current = (Quaternion)boxed; write(target, component == "x" ? new Quaternion(f, current.Y, current.Z, current.W) : component == "y" ? new Quaternion(current.X, f, current.Z, current.W) : component == "z" ? new Quaternion(current.X, current.Y, f, current.W) : new Quaternion(current.X, current.Y, current.Z, f)); return; }
        if (memberType == typeof(Color)) { var current = (Color)boxed; write(target, component == "r" ? new Color(f, current.G, current.B, current.A) : component == "g" ? new Color(current.R, f, current.B, current.A) : component == "b" ? new Color(current.R, current.G, f, current.A) : new Color(current.R, current.G, current.B, f)); return; }
        throw new InvalidOperationException($"unsupported replicated struct {memberType}");
    }
}
