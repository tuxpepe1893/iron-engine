// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Scene/Networking/Rpc.cs, Rpc.Attributes.cs, Rpc.InstanceRpc.cs, Rpc.StaticRpc.cs
// Adapted to Iron Engine: s&box wraps RPC method bodies with its IL code generator. Iron's Godot.SourceGenerators
// intercept every call site of an [Rpc.*] method instead (C# interceptors) and route it through RpcRuntime,
// and generate a typed receive-side dispatcher, so no reflection runs per call.

using System.ComponentModel;

namespace Iron.Networking;

/// <summary>
/// Base class of the RPC attributes. Use <see cref="Rpc.BroadcastAttribute"/>, <see cref="Rpc.OwnerAttribute"/>
/// or <see cref="Rpc.HostAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public abstract class NetworkRpcAttribute : Attribute
{
    /// <summary>Who the RPC runs on.</summary>
    public RpcMode Mode { get; }

    /// <summary>Delivery and permission flags.</summary>
    public NetFlags Flags { get; set; }

    private protected NetworkRpcAttribute(RpcMode mode, NetFlags flags)
    {
        Mode = mode;
        Flags = flags;
    }
}

/// <summary>
/// Remote procedure calls. Mark a method on a networked node (or a static method) with one of the nested attributes
/// and calling it runs it over the network.
/// </summary>
/// <remarks>
/// <para>
/// RPC methods must return <c>void</c> and may not take <c>ref</c>/<c>out</c> parameters (<c>in</c> is fine). They may be
/// generic and may be declared in generic types: the generic arguments travel with the call and must be types every
/// machine has loaded.
/// </para>
/// <para>
/// Calls are networked when made directly from C# code compiled with the Godot SDK (the call site is intercepted),
/// from Godot (<c>Callable</c>, signals, <c>Call()</c>), and through <see cref="Call"/>. A C# delegate made from the
/// method group (<c>Action a = Shout;</c>) or <c>MethodInfo.Invoke</c> calls the body directly and runs locally only;
/// wrap the call in a lambda (<c>() =&gt; Shout()</c>) or use <see cref="Call"/> instead.
/// </para>
/// <para>
/// Inside Godot nodes the simple name <c>Rpc</c> refers to <c>Node.Rpc()</c>, so use <see cref="Networking.Caller"/> and
/// <see cref="Networking.FilterInclude(Predicate{Connection})"/> there (the attributes, <c>[Rpc.Broadcast]</c> and friends,
/// work everywhere).
/// </para>
/// </remarks>
public static partial class Rpc
{
    /// <summary>Marks a method as an RPC that runs for everyone, including the caller.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class BroadcastAttribute : NetworkRpcAttribute
    {
        /// <summary>Create the attribute.</summary>
        public BroadcastAttribute(NetFlags flags = NetFlags.Reliable) : base(RpcMode.Broadcast, flags) { }
    }

    /// <summary>Marks a method as an RPC that only runs on the host.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class HostAttribute : NetworkRpcAttribute
    {
        /// <summary>Create the attribute.</summary>
        public HostAttribute(NetFlags flags = NetFlags.Reliable) : base(RpcMode.Host, flags) { }
    }

    /// <summary>Marks a method as an RPC that only runs on the owner of the object (the host if it has no owner).</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class OwnerAttribute : NetworkRpcAttribute
    {
        /// <summary>Create the attribute.</summary>
        public OwnerAttribute(NetFlags flags = NetFlags.Reliable) : base(RpcMode.Owner, flags) { }
    }

    private static Connection? _caller;

    /// <summary>The connection that called the RPC currently executing (the local connection for local calls).</summary>
    public static Connection Caller
    {
        get => _caller ?? Connection.Local;
        internal set => _caller = value;
    }

    /// <summary>The id of <see cref="Caller"/>.</summary>
    public static Guid CallerId => Caller.Id;

    /// <summary>Whether an incoming RPC is being dispatched right now (before its body runs).</summary>
    public static bool Calling { get; internal set; }

    internal static Connection.Filter? Filter { get; private set; }

    private static IDisposable SetFilter(Connection.Filter filter)
    {
        if (Filter.HasValue)
            throw new InvalidOperationException("An RPC filter is already active");
        Filter = filter;
        return new FilterScope();
    }

    private sealed class FilterScope : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Filter = null;
        }
    }

    /// <summary>Only send RPCs called in this scope to the specified connections.</summary>
    public static IDisposable FilterInclude(IEnumerable<Connection> connections) => SetFilter(new Connection.Filter(Connection.Filter.FilterType.Include, connections));

    /// <summary>Only send RPCs called in this scope to connections matching <paramref name="predicate"/>.</summary>
    public static IDisposable FilterInclude(Predicate<Connection> predicate) => SetFilter(new Connection.Filter(Connection.Filter.FilterType.Include, predicate));

    /// <summary>Only send RPCs called in this scope to <paramref name="connection"/>.</summary>
    public static IDisposable FilterInclude(Connection connection) => SetFilter(new Connection.Filter(Connection.Filter.FilterType.Include, c => c == connection));

    /// <summary>Don't send RPCs called in this scope to connections matching <paramref name="predicate"/>.</summary>
    public static IDisposable FilterExclude(Predicate<Connection> predicate) => SetFilter(new Connection.Filter(Connection.Filter.FilterType.Exclude, predicate));

    /// <summary>Don't send RPCs called in this scope to the specified connections.</summary>
    public static IDisposable FilterExclude(IEnumerable<Connection> connections) => SetFilter(new Connection.Filter(Connection.Filter.FilterType.Exclude, connections));

    /// <summary>Don't send RPCs called in this scope to <paramref name="connection"/>.</summary>
    public static IDisposable FilterExclude(Connection connection) => SetFilter(new Connection.Filter(Connection.Filter.FilterType.Exclude, c => c == connection));

    /// <summary>
    /// Call an RPC through reflection, networked exactly like a direct call (the counterpart of
    /// <see cref="System.Reflection.MethodBase.Invoke(object, object[])"/>, which only runs the body locally).
    /// </summary>
    /// <param name="method">The RPC method. Generic RPCs must be called directly.</param>
    /// <param name="target">The instance, or <c>null</c> for a static RPC.</param>
    /// <param name="args">The arguments.</param>
    /// <exception cref="ArgumentException"><paramref name="method"/> is not an RPC of a loaded assembly.</exception>
    /// <exception cref="NotSupportedException"><paramref name="method"/> is generic or declared in a generic type.</exception>
    public static void Call(System.Reflection.MethodInfo method, object? target, params object?[] args)
    {
        ArgumentNullException.ThrowIfNull(method);
        var rpc = NetworkTypeRegistry.FindRpc(method) ?? throw new ArgumentException($"'{method.DeclaringType?.Name}.{method.Name}' is not an RPC", nameof(method));
        var call = rpc.Call ?? throw new NotSupportedException($"RPC '{rpc.DeclaringType.Name}.{rpc.Name}' is generic; call it directly");
        if (!rpc.IsStatic && target == null)
            throw new ArgumentNullException(nameof(target), $"RPC '{rpc.Name}' is an instance method");
        args ??= new object?[] { null };
        if (args.Length != rpc.ParameterTypes!.Length)
            throw new System.Reflection.TargetParameterCountException($"RPC '{rpc.Name}' takes {rpc.ParameterTypes.Length} arguments");
        call(rpc.IsStatic ? null : target, args);
    }

    internal static RpcScope Enter(Connection caller)
    {
        var scope = new RpcScope(_caller, Filter);
        _caller = caller;
        Filter = null;
        return scope;
    }

    internal static void Restore(Connection? caller, Connection.Filter? filter)
    {
        _caller = caller;
        Filter = filter;
    }

    /// <summary>
    /// Does <paramref name="callerIsHost"/>/<paramref name="callerId"/> have permission to invoke an RPC with
    /// <paramref name="flags"/> on an object owned by <paramref name="ownerId"/>?
    /// </summary>
    /// <remarks>Port of s&amp;box <c>Rpc.HasInstancePermission</c>.</remarks>
    internal static bool HasPermission(bool callerIsHost, Guid callerId, bool targetValid, Guid ownerId, NetFlags flags)
    {
        if ((flags & NetFlags.HostOnly) != 0 && !callerIsHost)
            return false;
        if ((flags & NetFlags.OwnerOnly) != 0)
        {
            // If the target is gone we can't be sure the caller owns it, so assume not.
            if (!targetValid)
                return false;
            bool hasOwner = ownerId != Guid.Empty;
            if ((hasOwner && ownerId != callerId) || (!hasOwner && !callerIsHost))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Whether an RPC should run on this machine given its mode and our relationship to the target.
    /// </summary>
    /// <remarks>Port of the local-execution part of s&amp;box <c>Rpc.OnCallInstanceRpc</c>.</remarks>
    internal static bool RunsHere(RpcMode mode, bool isOwnerOrHostOfUnowned, bool isHost) => mode switch
    {
        RpcMode.Owner => isOwnerOrHostOfUnowned,
        RpcMode.Host => isHost,
        _ => true,
    };
}

/// <summary>
/// An RPC call in progress, produced by <see cref="RpcRuntime"/>. Used by generated code only.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct RpcCall
{
    internal RpcCall(NetWriter writer, NetworkSystem system, object? target, int methodId, RpcMode mode, NetFlags flags)
    {
        Writer = writer;
        System = system;
        Target = target;
        MethodId = methodId;
        Mode = mode;
        Flags = flags;
    }

    /// <summary>Where the generated code writes the arguments. <c>null</c> when nothing is sent.</summary>
    public NetWriter? Writer { get; }

    internal NetworkSystem? System { get; }
    internal object? Target { get; }
    internal int MethodId { get; }
    internal RpcMode Mode { get; }
    internal NetFlags Flags { get; }
}

/// <summary>
/// Entry points the networking source generator calls from RPC interceptors.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class RpcRuntime
{
    /// <summary>Start a call of instance RPC <paramref name="methodId"/> on <paramref name="target"/>.</summary>
    public static RpcCall BeginInstance(object target, int methodId, RpcMode mode, NetFlags flags)
    {
        var system = NetworkSystem.Current;
        if (system == null || !system.IsSessionActive || !system.CanSendInstanceRpc(target))
            return default;
        return new RpcCall(NetWriter.Rent(), system, target, methodId, mode, flags);
    }

    /// <summary>Start a call of static RPC <paramref name="methodId"/>.</summary>
    public static RpcCall BeginStatic(int methodId, RpcMode mode, NetFlags flags)
    {
        var system = NetworkSystem.Current;
        if (system == null || !system.IsSessionActive)
            return default;
        return new RpcCall(NetWriter.Rent(), system, null, methodId, mode, flags);
    }

    /// <summary>Send a call whose arguments have been written.</summary>
    public static void Send(in RpcCall call)
    {
        if (call.Writer == null || call.System == null)
            return;
        try
        {
            call.System.SendRpc(call.Target, call.MethodId, call.Mode, call.Flags, call.Writer, Rpc.Filter);
        }
        finally
        {
            NetWriter.Return(call.Writer);
        }
    }

    /// <summary>Whether the local body of the RPC should run for a call made on this machine.</summary>
    public static bool ShouldInvokeLocally(object? target, RpcMode mode, NetFlags flags)
    {
        if (Rpc.Filter is { } filter && !filter.IsRecipient(Connection.Local))
            return false;
        var system = NetworkSystem.Current;
        bool isHost = Networking.IsHost;
        Guid ownerId = Guid.Empty;
        bool valid = true;
        if (target != null && system != null && system.TryGetObjectOf(target, out var networkObject))
        {
            ownerId = networkObject.OwnerId;
            valid = networkObject.IsValid;
        }
        bool isOwner = ownerId == Guid.Empty ? isHost : ownerId == Connection.Local.Id;
        if (!Rpc.RunsHere(mode, isOwner, isHost))
            return false;
        return Rpc.HasPermission(isHost, Connection.Local.Id, valid, ownerId, flags);
    }

    /// <summary>
    /// Make a networked call of RPC <paramref name="methodId"/> with boxed arguments, as generated Godot method
    /// trampolines do for calls through <c>Callable</c>, signals and <c>Call()</c>. Returns <c>false</c> (and does
    /// nothing) when the RPC has no registered networked entry, so the caller runs the method directly.
    /// </summary>
    public static bool TryCall(object? target, int methodId, object?[] args)
    {
        if (NetworkTypeRegistry.FindRpc(methodId) is not { Call: { } call })
            return false;
        call(target, args);
        return true;
    }

    /// <summary>
    /// Enter the local body of an RPC: <see cref="Rpc.Caller"/> becomes the local connection and the active filter is
    /// suspended until the returned scope is disposed.
    /// </summary>
    public static RpcScope EnterLocal() => Rpc.Enter(Connection.Local);
}

/// <summary>
/// Restores <see cref="Rpc.Caller"/> and the RPC filter when disposed. Used by generated code only.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct RpcScope : IDisposable
{
    private readonly Connection? _oldCaller;
    private readonly Connection.Filter? _oldFilter;
    private readonly bool _active;

    internal RpcScope(Connection? oldCaller, Connection.Filter? oldFilter)
    {
        _oldCaller = oldCaller;
        _oldFilter = oldFilter;
        _active = true;
    }

    /// <summary>Restore the previous caller and filter.</summary>
    public void Dispose()
    {
        if (_active)
            Rpc.Restore(_oldCaller, _oldFilter);
    }
}
