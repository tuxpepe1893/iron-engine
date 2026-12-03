// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/System/NetworkSystem.Message.cs (typed handlers keyed by message type,
//   request/response envelopes, handler exceptions never tear down dispatch)
// Adapted to Iron Engine: there is no TypeLibrary, so a message type is identified on the wire by a stable hash of its
// full name and encoded with NetSerializers, falling back to its public fields and settable properties. Handlers are
// registered through the public Networking API and live across sessions; collectible (hot-reloaded) assemblies are
// forgotten when they unload.

using System.Reflection;
using System.Runtime.CompilerServices;

namespace Iron.Networking;

/// <summary>
/// Known message types and their handlers. Message types are recognized on the wire by a stable hash of their full
/// name, so every machine must run the same game assembly. A type becomes known when a handler is registered for it,
/// when it is sent or requested locally, through <see cref="Networking.RegisterMessageType{T}"/>, or (for types
/// declared in assemblies built with the Iron networking generator) on first receipt.
/// </summary>
internal static class NetworkMessages
{
    internal sealed class MessageType
    {
        public required Type Type;
        public required int Id;
        public required Action<NetWriter, object> Write;
        public required Func<NetReader, object?> Read;
        public readonly List<Action<object, Connection, Guid>> Handlers = new();
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<int, MessageType> ById = new();
    private static readonly Dictionary<Type, MessageType> ByType = new();

    /// <summary>Wire id of <paramref name="type"/>.</summary>
    internal static int IdOf(Type type) => NetworkTypeRegistry.StableHash("msg:" + (type.FullName ?? type.Name));

    internal static MessageType Get(Type type)
    {
        lock (Gate)
        {
            if (ByType.TryGetValue(type, out var known))
                return known;
        }
        var (write, read) = MessageCodec.Build(type);
        var entry = new MessageType { Type = type, Id = IdOf(type), Write = write, Read = read };
        lock (Gate)
        {
            if (ByType.TryGetValue(type, out var raced))
                return raced;
            if (ById.TryGetValue(entry.Id, out var clash) && clash.Type != type)
                throw new InvalidOperationException($"Message types {clash.Type} and {type} have the same network id; rename one of them.");
            ById[entry.Id] = entry;
            ByType[type] = entry;
            return entry;
        }
    }

    /// <summary>The type registered under <paramref name="id"/>, discovering it in generator-built assemblies if needed.</summary>
    internal static MessageType? Find(int id)
    {
        lock (Gate)
        {
            if (ById.TryGetValue(id, out var known))
                return known;
        }
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic || (!assembly.IsDefined(typeof(NetworkRegistrationAttribute), false) && assembly != typeof(NetworkMessages).Assembly))
                continue;
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = e.Types.OfType<Type>().ToArray();
            }
            foreach (var type in types)
            {
                if (type.IsAbstract || type.IsInterface || type.ContainsGenericParameters || type.FullName == null || IdOf(type) != id)
                    continue;
                try
                {
                    return Get(type);
                }
                catch (NotSupportedException)
                {
                    return null;
                }
            }
        }
        return null;
    }

    internal static IDisposable AddHandler(Type type, Action<object, Connection, Guid> handler)
    {
        var entry = Get(type);
        lock (Gate)
            entry.Handlers.Add(handler);
        return new Registration(entry, handler);
    }

    internal static Action<object, Connection, Guid>[] HandlersOf(MessageType entry)
    {
        lock (Gate)
            return entry.Handlers.ToArray();
    }

    private sealed class Registration(MessageType entry, Action<object, Connection, Guid> handler) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            lock (Gate)
                entry.Handlers.Remove(handler);
        }
    }

    /// <summary>Forget message types declared in, and handlers defined by, an unloading assembly.</summary>
    internal static void UnregisterAssembly(Assembly assembly)
    {
        lock (Gate)
        {
            foreach (var entry in ByType.Values.ToList())
            {
                if (entry.Type.Assembly == assembly)
                {
                    ByType.Remove(entry.Type);
                    ById.Remove(entry.Id);
                    continue;
                }
                entry.Handlers.RemoveAll(h => h.Method.DeclaringType?.Assembly == assembly || h.Target?.GetType().Assembly == assembly
                    || (h.Target is IHandlerOrigin origin && origin.Origin == assembly));
            }
        }
    }

    /// <summary>Implemented by the wrappers around user handlers so unloading can find the user's assembly.</summary>
    internal interface IHandlerOrigin
    {
        public Assembly? Origin { get; }
    }
}

/// <summary>
/// Encodes message objects: with <see cref="NetSerializers"/> when the type is supported, otherwise member by member
/// over public instance fields and settable properties in ordinal name order.
/// </summary>
internal static class MessageCodec
{
    internal static (Action<NetWriter, object> Write, Func<NetReader, object?> Read) Build(Type type)
    {
        if (type.IsAbstract || type.IsInterface || type.ContainsGenericParameters || type.IsPointer || type.IsByRef || typeof(Delegate).IsAssignableFrom(type))
            throw new NotSupportedException($"Message type {type} must be a concrete class or struct.");
        if (NetSerializers.IsSupported(type))
        {
            var method = typeof(MessageCodec).GetMethod(nameof(Serialized), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type);
            return ((Action<NetWriter, object>, Func<NetReader, object?>))method.Invoke(null, null)!;
        }
        return MemberWise(type);
    }

    private static (Action<NetWriter, object>, Func<NetReader, object?>) Serialized<T>() =>
        ((w, value) => NetSerializer<T>.Write(w, (T)value), r => NetSerializer<T>.Read(r));

    private sealed record Member(string Name, Func<object, object?> Get, Action<object, object?> Set, Action<NetWriter, object?> Write, Func<NetReader, object?> Read);

    private static (Action<NetWriter, object>, Func<NetReader, object?>) MemberWise(Type type)
    {
        var members = new List<Member>();
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            members.Add(Describe(type, field.Name, field.FieldType, field.GetValue, field.SetValue));
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.GetMethod is not { IsPublic: true } || property.SetMethod == null)
                continue;
            members.Add(Describe(type, property.Name, property.PropertyType, property.GetValue, property.SetValue));
        }
        members.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        bool reference = !type.IsValueType;
        bool hasDefaultConstructor = type.IsValueType || type.GetConstructor(Type.EmptyTypes) != null;

        void Write(NetWriter w, object value)
        {
            foreach (var member in members)
                member.Write(w, member.Get(value));
        }

        object? Read(NetReader r)
        {
            object instance = hasDefaultConstructor ? Activator.CreateInstance(type)! : RuntimeHelpers.GetUninitializedObject(type);
            foreach (var member in members)
                member.Set(instance, member.Read(r));
            return instance;
        }

        if (!reference)
            return (Write, Read);
        return ((w, value) =>
        {
            w.WriteBool(value != null);
            if (value != null)
                Write(w, value);
        }, r => r.ReadBool() ? Read(r) : null);
    }

    private static Member Describe(Type owner, string name, Type memberType, Func<object, object?> get, Action<object, object?> set)
    {
        if (!NetSerializers.IsSupported(memberType))
            throw new NotSupportedException($"Message type {owner}: member {name} of type {memberType} cannot be sent over the network. Implement INetSerializable<T> or call NetSerializers.Register.");
        var method = typeof(MessageCodec).GetMethod(nameof(Boxed), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(memberType);
        var (write, read) = ((Action<NetWriter, object?>, Func<NetReader, object?>))method.Invoke(null, null)!;
        return new Member(name, get, set, write, read);
    }

    private static (Action<NetWriter, object?>, Func<NetReader, object?>) Boxed<T>() =>
        ((w, value) => NetSerializer<T>.Write(w, (T)value!), r => NetSerializer<T>.Read(r));
}
