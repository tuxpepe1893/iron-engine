using System.Reflection;
using System.Runtime.CompilerServices;

namespace Iron.Networking;

/// <summary>
/// Implement on a type to give it a custom network encoding, usable in <see cref="SyncAttribute"/> members and RPC
/// arguments.
/// </summary>
/// <typeparam name="T">The implementing type.</typeparam>
public interface INetSerializable<T> where T : INetSerializable<T>
{
    /// <summary>Write this value.</summary>
    public void Write(NetWriter writer);

    /// <summary>Read a value written by <see cref="Write"/>.</summary>
    public abstract static T Read(NetReader reader);
}

/// <summary>
/// Registry of network encoders. Built-in types are handled automatically; engines and games add their own with
/// <see cref="Register{T}"/> or <see cref="AddResolver"/>. Resolution happens once per type, never per value.
/// </summary>
public static class NetSerializers
{
    private static readonly object Gate = new();
    private static readonly Dictionary<Type, (Delegate Write, Delegate Read)> Registered = new();
    private static readonly List<Func<Type, (Delegate Write, Delegate Read)?>> Resolvers = new();

    static NetSerializers()
    {
        NetworkBackend.EnsureEngineHooks();
    }

    /// <summary>Register an encoder for <typeparamref name="T"/>. Must happen before the type is first used.</summary>
    public static void Register<T>(Action<NetWriter, T> write, Func<NetReader, T> read)
    {
        lock (Gate)
            Registered[typeof(T)] = (write, read);
    }

    /// <summary>
    /// Add a resolver that can produce encoders for whole families of types (for example every Godot node type).
    /// The delegates must be <c>Action&lt;NetWriter, T&gt;</c> and <c>Func&lt;NetReader, T&gt;</c>.
    /// </summary>
    public static void AddResolver(Func<Type, (Delegate Write, Delegate Read)?> resolver)
    {
        lock (Gate)
            Resolvers.Add(resolver);
    }

    internal static void UnregisterAssembly(System.Reflection.Assembly assembly)
    {
        lock (Gate)
        {
            foreach (var type in Registered.Keys.Where(t => t.Assembly == assembly).ToList())
                Registered.Remove(type);
            Resolvers.RemoveAll(r => r.Method.DeclaringType?.Assembly == assembly);
        }
    }

    /// <summary>Whether values of <paramref name="type"/> can be sent over the network.</summary>
    public static bool IsSupported(Type type)
    {
        try
        {
            return Resolve(type) != null;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    internal static (Delegate Write, Delegate Read)? Resolve(Type type)
    {
        lock (Gate)
        {
            if (Registered.TryGetValue(type, out var found))
                return found;
            foreach (var resolver in Resolvers)
                if (resolver(type) is { } resolved)
                    return resolved;
        }
        return BuiltIn(type);
    }

    private static (Delegate, Delegate)? BuiltIn(Type type)
    {
        if (type == typeof(bool)) return Pair<bool>((w, v) => w.WriteBool(v), r => r.ReadBool());
        if (type == typeof(byte)) return Pair<byte>((w, v) => w.WriteByte(v), r => r.ReadByte());
        if (type == typeof(sbyte)) return Pair<sbyte>((w, v) => w.WriteByte((byte)v), r => (sbyte)r.ReadByte());
        if (type == typeof(short)) return Pair<short>((w, v) => w.WriteInt16(v), r => r.ReadInt16());
        if (type == typeof(ushort)) return Pair<ushort>((w, v) => w.WriteUInt16(v), r => r.ReadUInt16());
        if (type == typeof(int)) return Pair<int>((w, v) => w.WriteInt32(v), r => r.ReadInt32());
        if (type == typeof(uint)) return Pair<uint>((w, v) => w.WriteUInt32(v), r => r.ReadUInt32());
        if (type == typeof(long)) return Pair<long>((w, v) => w.WriteInt64(v), r => r.ReadInt64());
        if (type == typeof(ulong)) return Pair<ulong>((w, v) => w.WriteUInt64(v), r => r.ReadUInt64());
        if (type == typeof(float)) return Pair<float>((w, v) => w.WriteSingle(v), r => r.ReadSingle());
        if (type == typeof(double)) return Pair<double>((w, v) => w.WriteDouble(v), r => r.ReadDouble());
        if (type == typeof(char)) return Pair<char>((w, v) => w.WriteUInt16(v), r => (char)r.ReadUInt16());
        if (type == typeof(string)) return Pair<string?>((w, v) => w.WriteString(v), r => r.ReadString());
        if (type == typeof(Guid)) return Pair<Guid>((w, v) => w.WriteGuid(v), r => r.ReadGuid());
        if (type == typeof(byte[])) return Pair<byte[]?>((w, v) => { if (v == null) w.WriteNullBytes(); else w.WriteBytes(v); }, r => r.ReadBytes());
        if (type == typeof(TimeSpan)) return Pair<TimeSpan>((w, v) => w.WriteInt64(v.Ticks), r => new TimeSpan(r.ReadInt64()));
        if (type == typeof(Connection)) return Pair<Connection?>((w, v) => w.WriteGuid(v?.Id ?? Guid.Empty), r => Connection.Find(r.ReadGuid()));

        if (type.IsEnum)
            return Generic(nameof(EnumPair), type);
        if (type.IsArray && type.GetArrayRank() == 1)
            return Generic(nameof(ArrayPair), type.GetElementType()!);
        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            var arguments = type.GetGenericArguments();
            if (definition == typeof(Nullable<>)) return Generic(nameof(NullablePair), arguments);
            if (definition == typeof(List<>)) return Generic(nameof(ListPair), arguments);
            if (definition == typeof(Dictionary<,>)) return Generic(nameof(DictionaryPair), arguments);
            if (definition == typeof(NetList<>)) return Generic(nameof(NetListPair), arguments);
            if (definition == typeof(NetDictionary<,>)) return Generic(nameof(NetDictionaryPair), arguments);
        }
        foreach (var candidate in type.GetInterfaces())
            if (candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(INetSerializable<>) && candidate.GetGenericArguments()[0] == type)
                return Generic(nameof(SerializablePair), type);
        return null;
    }

    private static (Delegate, Delegate) Pair<T>(Action<NetWriter, T> write, Func<NetReader, T> read) => (write, read);

    private static (Delegate, Delegate) Generic(string name, params Type[] arguments)
    {
        var method = typeof(NetSerializers).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(arguments);
        return ((Delegate, Delegate))method.Invoke(null, null)!;
    }

    private static (Delegate, Delegate) EnumPair<T>() where T : struct, Enum
    {
        int size = Unsafe.SizeOf<T>();
        return size switch
        {
            1 => Pair<T>((w, v) => w.WriteByte(Unsafe.As<T, byte>(ref v)), r => { byte b = r.ReadByte(); return Unsafe.As<byte, T>(ref b); }),
            2 => Pair<T>((w, v) => w.WriteUInt16(Unsafe.As<T, ushort>(ref v)), r => { ushort b = r.ReadUInt16(); return Unsafe.As<ushort, T>(ref b); }),
            4 => Pair<T>((w, v) => w.WriteVarInt(Unsafe.As<T, int>(ref v)), r => { int b = r.ReadVarInt(); return Unsafe.As<int, T>(ref b); }),
            _ => Pair<T>((w, v) => w.WriteInt64(Unsafe.As<T, long>(ref v)), r => { long b = r.ReadInt64(); return Unsafe.As<long, T>(ref b); }),
        };
    }

    private static (Delegate, Delegate) ArrayPair<T>() => Pair<T[]?>(
        (w, v) =>
        {
            if (v == null) { w.WriteVarUInt(0); return; }
            w.WriteVarUInt((uint)v.Length + 1);
            foreach (var item in v) NetSerializer<T>.Write(w, item);
        },
        r =>
        {
            uint prefix = r.ReadVarUInt();
            if (prefix == 0) return null;
            int count = CheckedCount(prefix - 1, r);
            var result = new T[count];
            for (int i = 0; i < count; i++) result[i] = NetSerializer<T>.Read(r);
            return result;
        });

    private static (Delegate, Delegate) NullablePair<T>() where T : struct => Pair<T?>(
        (w, v) => { w.WriteBool(v.HasValue); if (v.HasValue) NetSerializer<T>.Write(w, v.Value); },
        r => r.ReadBool() ? NetSerializer<T>.Read(r) : null);

    private static (Delegate, Delegate) ListPair<T>() => Pair<List<T>?>(
        (w, v) =>
        {
            if (v == null) { w.WriteVarUInt(0); return; }
            w.WriteVarUInt((uint)v.Count + 1);
            foreach (var item in v) NetSerializer<T>.Write(w, item);
        },
        r =>
        {
            uint prefix = r.ReadVarUInt();
            if (prefix == 0) return null;
            int count = CheckedCount(prefix - 1, r);
            var result = new List<T>(count);
            for (int i = 0; i < count; i++) result.Add(NetSerializer<T>.Read(r));
            return result;
        });

    private static (Delegate, Delegate) DictionaryPair<TKey, TValue>() where TKey : notnull => Pair<Dictionary<TKey, TValue>?>(
        (w, v) =>
        {
            if (v == null) { w.WriteVarUInt(0); return; }
            w.WriteVarUInt((uint)v.Count + 1);
            foreach (var (key, value) in v) { NetSerializer<TKey>.Write(w, key); NetSerializer<TValue>.Write(w, value); }
        },
        r =>
        {
            uint prefix = r.ReadVarUInt();
            if (prefix == 0) return null;
            int count = CheckedCount(prefix - 1, r);
            var result = new Dictionary<TKey, TValue>(count);
            for (int i = 0; i < count; i++) result[NetSerializer<TKey>.Read(r)] = NetSerializer<TValue>.Read(r);
            return result;
        });

    private static (Delegate, Delegate) NetListPair<T>() => Pair<NetList<T>?>(
        (w, v) => { w.WriteBool(v != null); v?.WriteTo(w); },
        r => r.ReadBool() ? NetList<T>.ReadFrom(r) : null);

    private static (Delegate, Delegate) NetDictionaryPair<TKey, TValue>() where TKey : notnull => Pair<NetDictionary<TKey, TValue>?>(
        (w, v) => { w.WriteBool(v != null); v?.WriteTo(w); },
        r => r.ReadBool() ? NetDictionary<TKey, TValue>.ReadFrom(r) : null);

    private static (Delegate, Delegate) SerializablePair<T>() where T : INetSerializable<T> => Pair<T>(
        (w, v) => v.Write(w),
        r => T.Read(r));

    private static int CheckedCount(uint count, NetReader reader)
    {
        // Every element takes at least one byte, so a count beyond the remaining bytes is malformed.
        if (count > (uint)reader.Remaining)
            throw new NetReadException("collection longer than the message");
        return (int)count;
    }
}

/// <summary>
/// The resolved encoder for <typeparamref name="T"/>, cached in a static generic field so serialization never
/// reflects per call.
/// </summary>
/// <typeparam name="T">The value type.</typeparam>
public static class NetSerializer<T>
{
    private static Action<NetWriter, T>? _write;
    private static Func<NetReader, T>? _read;

    private static void Ensure()
    {
        if (_write != null)
            return;
        var resolved = NetSerializers.Resolve(typeof(T))
            ?? throw new NotSupportedException($"Type {typeof(T)} cannot be sent over the network. Implement INetSerializable<T> or call NetSerializers.Register.");
        _read = (Func<NetReader, T>)resolved.Read;
        _write = (Action<NetWriter, T>)resolved.Write;
    }

    /// <summary>Write <paramref name="value"/>.</summary>
    public static void Write(NetWriter writer, T value)
    {
        Ensure();
        _write!(writer, value);
    }

    /// <summary>Read a value.</summary>
    public static T Read(NetReader reader)
    {
        Ensure();
        return _read!(reader);
    }
}
