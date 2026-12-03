// Ported in part from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Scene/Networking/Rpc.Wire.cs (generic arguments travel with the RPC and the receiver
//   closes the method over them), engine/Sandbox.Engine/Scene/Networking/Rpc.Invoker.cs (closed invokers are built
//   once per set of generic arguments and cached)
// Adapted to Iron Engine: s&box sends TypeLibrary identities; Iron sends type names and resolves them only against
// assemblies that are already loaded. Generated code supplies a generic invoker class per RPC, which is closed with
// MakeGenericType here.

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;

namespace Iron.Networking;

/// <summary>
/// Writes and reads <see cref="Type"/>s on the wire, for the generic arguments of RPCs. Used by generated code.
/// </summary>
/// <remarks>
/// Types are resolved only in assemblies that are already loaded, so a message can never make a machine load code.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class NetTypes
{
    private const int MaxDepth = 6;
    private const int MaxArguments = 8;
    private const int MaxArrayRank = 4;
    private const int MaxCachedNames = 4096;

    private enum Kind : byte
    {
        Named,
        Array,
        Generic,
    }

    private static readonly ConcurrentDictionary<(string Assembly, string Name), Type?> Named = new();

    /// <summary>Resolved type names in the cache (tests and diagnostics).</summary>
    internal static int CachedNameCount => Named.Count;

    /// <summary>Write <paramref name="type"/>.</summary>
    public static void Write(NetWriter writer, Type type) => Write(writer, type, 0);

    private static void Write(NetWriter writer, Type type, int depth)
    {
        if (depth > MaxDepth)
            throw new ArgumentException($"Type '{type}' is nested too deeply to be sent over the network", nameof(type));
        if (type.IsArray)
        {
            writer.WriteByte((byte)Kind.Array);
            writer.WriteVarUInt((uint)(type.IsSZArray ? 0 : type.GetArrayRank()));
            Write(writer, type.GetElementType()!, depth + 1);
            return;
        }
        if (type.IsConstructedGenericType)
        {
            var arguments = type.GetGenericArguments();
            writer.WriteByte((byte)Kind.Generic);
            Write(writer, type.GetGenericTypeDefinition(), depth + 1);
            writer.WriteVarUInt((uint)arguments.Length);
            foreach (var argument in arguments)
                Write(writer, argument, depth + 1);
            return;
        }
        if (type.IsPointer || type.IsByRef || type.IsGenericParameter || type.IsFunctionPointer || type.FullName == null)
            throw new ArgumentException($"Type '{type}' cannot be sent over the network", nameof(type));
        writer.WriteByte((byte)Kind.Named);
        writer.WriteString(type.Assembly.GetName().Name);
        writer.WriteString(type.FullName);
    }

    /// <summary>Read a type written by <see cref="Write(NetWriter, Type)"/>.</summary>
    /// <exception cref="NetReadException">The type is malformed or not loaded on this machine.</exception>
    public static Type Read(NetReader reader) => Read(reader, 0);

    private static Type Read(NetReader reader, int depth)
    {
        if (depth > MaxDepth)
            throw new NetReadException("type nested too deeply");
        var kind = (Kind)reader.ReadByte();
        switch (kind)
        {
            case Kind.Array:
            {
                uint rank = reader.ReadVarUInt();
                if (rank > MaxArrayRank)
                    throw new NetReadException("bad array rank");
                var element = Read(reader, depth + 1);
                try
                {
                    return rank == 0 ? element.MakeArrayType() : element.MakeArrayType((int)rank);
                }
                catch (Exception e) when (e is ArgumentException or TypeLoadException or NotSupportedException)
                {
                    throw new NetReadException($"cannot make an array of '{element}'");
                }
            }
            case Kind.Generic:
            {
                var definition = Read(reader, depth + 1);
                uint count = reader.ReadVarUInt();
                if (!definition.IsGenericTypeDefinition || count > MaxArguments || count != definition.GetGenericArguments().Length)
                    throw new NetReadException($"bad generic arguments for '{definition}'");
                var arguments = new Type[count];
                for (int i = 0; i < arguments.Length; i++)
                    arguments[i] = Read(reader, depth + 1);
                try
                {
                    return definition.MakeGenericType(arguments);
                }
                catch (Exception e) when (e is ArgumentException or TypeLoadException or NotSupportedException)
                {
                    throw new NetReadException($"cannot close '{definition}': {e.Message}");
                }
            }
            case Kind.Named:
            {
                string assembly = reader.ReadString() ?? "";
                string name = reader.ReadString() ?? "";
                // Only hits are cached (a peer can send endless unknown names), and only allowed types resolve.
                if (Named.TryGetValue((assembly, name), out var cached) && cached != null)
                    return cached;
                var found = Find(assembly, name);
                if (found == null || !IsAllowed(found))
                    throw new NetReadException($"unknown type '{name}' in '{assembly}'");
                if (Named.Count < MaxCachedNames)
                    Named.TryAdd((assembly, name), found);
                return found;
            }
            default:
                throw new NetReadException("bad type kind");
        }
    }

    // Framework types a generic RPC may be closed over. Anything else from the framework (System.IO.FileInfo,
    // System.Type, delegates...) is refused; types of the game and engine assemblies are allowed.
    private static readonly HashSet<Type> AllowedFrameworkTypes = new()
    {
        typeof(object), typeof(string), typeof(decimal), typeof(Guid), typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan),
        typeof(List<>), typeof(Dictionary<,>), typeof(HashSet<>), typeof(Nullable<>), typeof(KeyValuePair<,>),
        typeof(IList<>), typeof(IReadOnlyList<>), typeof(ICollection<>), typeof(IEnumerable<>), typeof(IDictionary<,>), typeof(IReadOnlyDictionary<,>),
        typeof(ValueTuple<>), typeof(ValueTuple<,>), typeof(ValueTuple<,,>), typeof(ValueTuple<,,,>),
    };

    private static bool IsFramework(Assembly assembly)
    {
        string name = assembly.GetName().Name ?? "";
        return name is "mscorlib" or "netstandard" or "System" || name.StartsWith("System.", StringComparison.Ordinal) ||
            name.StartsWith("Microsoft.", StringComparison.Ordinal);
    }

    private static bool IsAllowed(Type type) =>
        type.IsPrimitive || (type.IsEnum && !IsFramework(type.Assembly)) || AllowedFrameworkTypes.Contains(type) ||
        (!IsFramework(type.Assembly) && !typeof(Delegate).IsAssignableFrom(type));

    private static Type? Find(string assemblyName, string fullName)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic || assembly.GetName().Name != assemblyName)
                continue;
            if (assembly.GetType(fullName, throwOnError: false) is { } type)
                return type;
        }
        return null;
    }

    internal static void UnregisterAssembly(Assembly assembly)
    {
        string? name = assembly.GetName().Name;
        foreach (var key in Named.Keys.Where(k => k.Assembly == name).ToList())
            Named.TryRemove(key, out _);
    }
}

/// <summary>
/// Receive-side dispatch of generic RPCs (generic methods, or methods of generic types). Used by generated code.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class GenericRpc
{
    private sealed class Key : IEquatable<Key>
    {
        public readonly Type Invoker;
        public readonly Type[] Arguments;

        public Key(Type invoker, Type[] arguments)
        {
            Invoker = invoker;
            Arguments = arguments;
        }

        public bool Equals(Key? other) => other != null && other.Invoker == Invoker && other.Arguments.AsSpan().SequenceEqual(Arguments);
        public override bool Equals(object? obj) => Equals(obj as Key);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(Invoker);
            foreach (var argument in Arguments)
                hash.Add(argument);
            return hash.ToHashCode();
        }
    }

    private static readonly ConcurrentDictionary<Key, Action<object?, NetReader>> Closed = new();

    /// <summary>
    /// Create the receive delegate of a generic RPC. <paramref name="invokerDefinition"/> is a generated generic class
    /// whose type parameters are the RPC's (containing types' first, then the method's) and which has a
    /// <c>public static void Invoke(object? target, NetReader reader)</c>. The message carries the type arguments
    /// first (see <see cref="NetTypes"/>), then the method arguments.
    /// </summary>
    public static Action<object?, NetReader> Dispatcher(Type invokerDefinition)
    {
        ArgumentNullException.ThrowIfNull(invokerDefinition);
        if (!invokerDefinition.IsGenericTypeDefinition)
            throw new ArgumentException("Expected a generic type definition", nameof(invokerDefinition));
        int arity = invokerDefinition.GetGenericArguments().Length;
        return (target, reader) =>
        {
            var arguments = new Type[arity];
            for (int i = 0; i < arity; i++)
                arguments[i] = NetTypes.Read(reader);
            Close(invokerDefinition, arguments)(target, reader);
        };
    }

    private const int MaxClosed = 1024;

    internal static Action<object?, NetReader> Close(Type invokerDefinition, Type[] arguments)
    {
        var key = new Key(invokerDefinition, arguments);
        if (Closed.TryGetValue(key, out var cached))
            return cached;
        // Closed generic types are never unloaded: past the bound, new combinations are refused.
        if (Closed.Count >= MaxClosed)
            throw new NetReadException("too many distinct generic RPC argument sets");
        return Closed.GetOrAdd(key, CloseUncached(key));
    }

    private static Action<object?, NetReader> CloseUncached(Key key)
        {
            Type closed;
            try
            {
                closed = key.Invoker.MakeGenericType(key.Arguments);
            }
            catch (ArgumentException e)
            {
                throw new NetReadException($"generic arguments [{string.Join(", ", key.Arguments.Select(a => a.Name))}] do not satisfy the RPC's constraints: {e.Message}");
            }
            var invoke = closed.GetMethod("Invoke", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, new[] { typeof(object), typeof(NetReader) })
                         ?? throw new InvalidOperationException($"{key.Invoker} has no Invoke(object, NetReader)");
            return invoke.CreateDelegate<Action<object?, NetReader>>();
        }

    internal static void UnregisterAssembly(Assembly assembly)
    {
        foreach (var key in Closed.Keys.Where(k => k.Invoker.Assembly == assembly || k.Arguments.Any(a => a.Assembly == assembly)).ToList())
            Closed.TryRemove(key, out _);
    }
}
