using System.Reflection;

namespace Iron.Networking;

/// <summary>
/// Reflection model of one replicated member: name, CLR type, and delegates. Scanning rejects anything the
/// codec cannot round-trip so schema problems surface at registration time, never mid-session.
/// </summary>
/// <param name="Name">Member name.</param>
/// <param name="MemberType">Member CLR type.</param>
/// <param name="Flags">Replication flags.</param>
/// <param name="Read">Reads the member from a target.</param>
/// <param name="Write">Writes the member on a target.</param>
public sealed record SyncMember(string Name, Type MemberType, IronSyncFlags Flags, Func<object, object?> Read, Action<object, object?> Write)
{
    /// <summary>Whether the legacy codec can round-trip <paramref name="type"/>.</summary>
    public static bool IsSupported(Type type) =>
        type == typeof(bool) || type == typeof(byte) || type == typeof(short) || type == typeof(int) ||
        type == typeof(long) || type == typeof(float) || type == typeof(double) || type == typeof(string);
}

/// <summary>Reflection scanner for <see cref="IronSyncAttribute"/> members.</summary>
public static class SyncModel
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>Every replicated member of <paramref name="type"/> and its bases, sorted by name.</summary>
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
                if (!SyncMember.IsSupported(field.FieldType)) throw new InvalidOperationException($"[IronSync] {type}.{field.Name}: unsupported type {field.FieldType}");
                members.Add(new SyncMember(field.Name, field.FieldType, attribute.Flags, field.GetValue!, field.SetValue));
            }
            foreach (var property in current.GetProperties(Declared))
            {
                var attribute = property.GetCustomAttribute<IronSyncAttribute>(true);
                if (attribute == null) continue;
                if (property.GetGetMethod(true)?.IsStatic == true) throw new InvalidOperationException($"[IronSync] {type}.{property.Name}: replicated members must be instance members");
                if (property.GetGetMethod(true) == null || property.GetSetMethod(true) == null) throw new InvalidOperationException($"[IronSync] {type}.{property.Name}: replicated properties need a getter and a setter");
                if (!SyncMember.IsSupported(property.PropertyType)) throw new InvalidOperationException($"[IronSync] {type}.{property.Name}: unsupported type {property.PropertyType}");
                var get = property.GetGetMethod(true)!;
                var set = property.GetSetMethod(true)!;
                members.Add(new SyncMember(property.Name, property.PropertyType, attribute.Flags,
                    target => get.Invoke(target, null),
                    (target, value) => set.Invoke(target, new[] { value })));
            }
        }
        if (members.GroupBy(m => m.Name).Any(g => g.Count() > 1))
            throw new InvalidOperationException($"[IronSync] {type}: duplicate replicated member name");
        members.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return members;
    }
}
