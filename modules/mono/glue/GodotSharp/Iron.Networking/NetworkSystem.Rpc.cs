// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Scene/Networking/Rpc.Wire.cs (message layout, SendMessage by mode, IncomingRpc)
//   engine/Sandbox.Engine/Scene/Networking/Rpc.InstanceRpc.cs (owner/host targeting, permission checks)
// Adapted to Iron Engine: targets are (network object id, component id) and methods are found in the generated
// NetworkTypeRegistry; filters are resolved to explicit recipient ids by the caller so the host can relay them.
// Synced with s&box 342a97b8: RPC flags without a delivery mode are reliable (s&box 1ebe7ed3, #6995).

namespace Iron.Networking;

internal sealed partial class NetworkSystem
{
    private enum RpcTargetKind : byte
    {
        Object,
        Static,
    }

    private enum RecipientKind : byte
    {
        All,
        List,
        Single,
    }

    internal void SendRpc(object? target, int methodId, RpcMode mode, NetFlags flags, NetWriter args, Connection.Filter? filter)
    {
        NetworkObject? networkObject = null;
        int componentId = 0;
        if (target != null)
        {
            if (!TryGetObjectOf(target, out networkObject))
                return;
            componentId = World.GetComponentId(networkObject.Root, target);
        }

        RecipientKind recipientKind = RecipientKind.All;
        List<Guid>? recipients = null;
        Guid single = Guid.Empty;
        switch (mode)
        {
            case RpcMode.Broadcast:
                if (filter is { } f)
                {
                    recipientKind = RecipientKind.List;
                    recipients = _connectionList.Where(c => c != LocalConnection && f.IsRecipient(c)).Select(c => c.Id).ToList();
                    if (recipients.Count == 0)
                        return;
                }
                break;
            case RpcMode.Owner:
                recipientKind = RecipientKind.Single;
                single = networkObject != null && networkObject.OwnerId != Guid.Empty ? networkObject.OwnerId : HostId;
                break;
            case RpcMode.Host:
                recipientKind = RecipientKind.Single;
                single = HostId;
                break;
        }
        if (recipientKind == RecipientKind.Single && (single == LocalConnection.Id || single == Guid.Empty))
            return;

        var w = Begin(MsgType.Rpc);
        w.WriteByte((byte)(target == null ? RpcTargetKind.Static : RpcTargetKind.Object));
        w.WriteGuid(networkObject?.Id ?? Guid.Empty);
        w.WriteInt32(componentId);
        w.WriteInt32(methodId);
        w.WriteGuid(LocalConnection.Id);
        w.WriteByte((byte)recipientKind);
        if (recipientKind == RecipientKind.List)
        {
            w.WriteVarUInt((uint)recipients!.Count);
            foreach (var id in recipients) w.WriteGuid(id);
        }
        else if (recipientKind == RecipientKind.Single)
        {
            w.WriteGuid(single);
        }
        w.WriteBytes(args.Span);
        var data = w.ToArray();
        var delivery = DeliveryFlags(flags);
        if (IsHost)
            RouteRpc(data, LocalConnection, recipientKind, recipients, single, delivery);
        else
            _transport?.Send(1, data, delivery);
    }

    /// <summary>
    /// The delivery of a flags value. With neither <see cref="NetFlags.Reliable"/> nor <see cref="NetFlags.Unreliable"/>
    /// set, a message is unreliable when it asks for <see cref="NetFlags.DiscardOnDelay"/> (which only applies to
    /// unreliable messages) and reliable otherwise, so permission-only flags such as HostOnly stay reliable.
    /// </summary>
    internal static NetFlags DeliveryFlags(NetFlags flags)
    {
        bool reliable = (flags & NetFlags.Reliable) != 0;
        bool unreliable = (flags & NetFlags.Unreliable) != 0 || (!reliable && (flags & NetFlags.DiscardOnDelay) != 0);
        return unreliable && !reliable ? NetFlags.Unreliable | (flags & (NetFlags.SendImmediate | NetFlags.DiscardOnDelay)) : NetFlags.Reliable;
    }

    /// <summary>Host: deliver an RPC message to its recipients (and run it here if we're one of them).</summary>
    private void RouteRpc(byte[] data, Connection caller, RecipientKind kind, List<Guid>? recipients, Guid single, NetFlags delivery)
    {
        // A set: a recipient listed many times still gets one copy.
        var targets = new HashSet<Connection>(ReferenceEqualityComparer.Instance);
        if (kind == RecipientKind.All)
            targets.UnionWith(_connectionList);
        else if (kind == RecipientKind.List)
            targets.UnionWith(recipients!.Select(FindConnection).OfType<Connection>());
        else if (FindConnection(single) is { } c)
            targets.Add(c);
        bool runHere = false;
        foreach (var connection in targets)
        {
            if (connection == caller)
                continue;
            if (connection == LocalConnection)
            {
                runHere = true;
                continue;
            }
            if (_welcomed.Contains(connection.Id))
                SendTo(connection, data, delivery);
        }
        if (runHere && caller != LocalConnection)
            DispatchRpc(new NetReader(data, 1, data.Length - 1), caller);
    }

    private void OnRpc(NetReader r, Connection source)
    {
        if (!IsHost)
        {
            DispatchRpc(r, null);
            return;
        }
        // Host: validate the caller and permissions, then relay.
        var targetKind = (RpcTargetKind)r.ReadByte();
        var objectId = r.ReadGuid();
        int componentId = r.ReadInt32();
        int methodId = r.ReadInt32();
        var callerId = r.ReadGuid();
        var recipientKind = (RecipientKind)r.ReadByte();
        List<Guid>? recipients = null;
        Guid single = Guid.Empty;
        if (recipientKind == RecipientKind.List)
        {
            uint count = r.ReadVarUInt();
            if (count > 4096) throw new NetReadException("too many RPC recipients");
            // Keep each known connection once, in order; unknown ids and the caller itself are dropped.
            var seen = new HashSet<Guid>();
            recipients = new List<Guid>(Math.Min((int)count, _connectionList.Count));
            for (uint i = 0; i < count; i++)
            {
                var id = r.ReadGuid();
                if (id != source.Id && seen.Add(id) && _connections.ContainsKey(id))
                    recipients.Add(id);
            }
        }
        else if (recipientKind == RecipientKind.Single)
        {
            single = r.ReadGuid();
        }
        else if (recipientKind != RecipientKind.All)
        {
            throw new NetReadException("unknown RPC recipient kind");
        }
        var args = r.ReadBytesSpan();
        if (callerId != source.Id)
            return;
        var method = NetworkTypeRegistry.FindRpc(methodId);
        if (method == null || method.IsStatic != (targetKind == RpcTargetKind.Static))
        {
            World.Log($"Unauthorized or unknown RPC {methodId} from {source}", true);
            return;
        }
        var networkObject = objectId == Guid.Empty ? null : FindObject(objectId);
        if (targetKind == RpcTargetKind.Object && networkObject == null)
            return;
        if (!Rpc.HasPermission(false, source.Id, networkObject?.IsValid ?? true, networkObject?.OwnerId ?? Guid.Empty, method.Flags))
            return;
        // The recipient of Owner/Host RPCs is decided here, not by the caller, so stale ownership can't misroute.
        if (method.Mode == RpcMode.Host)
        {
            recipientKind = RecipientKind.Single;
            single = LocalConnection.Id;
        }
        else if (method.Mode == RpcMode.Owner)
        {
            recipientKind = RecipientKind.Single;
            single = networkObject != null && networkObject.OwnerId != Guid.Empty ? networkObject.OwnerId : LocalConnection.Id;
        }
        // Relay a message the host wrote: never the client's bytes, whose recipient list may be thousands of entries
        // long. Receivers ignore the list, so it is sent empty.
        var relay = Begin(MsgType.Rpc);
        relay.WriteByte((byte)targetKind);
        relay.WriteGuid(objectId);
        relay.WriteInt32(componentId);
        relay.WriteInt32(methodId);
        relay.WriteGuid(callerId);
        relay.WriteByte((byte)recipientKind);
        if (recipientKind == RecipientKind.List)
            relay.WriteVarUInt(0);
        else if (recipientKind == RecipientKind.Single)
            relay.WriteGuid(single);
        relay.WriteBytes(args);
        RouteRpc(relay.ToArray(), source, recipientKind, recipients, single, DeliveryFlags(method.Flags));
    }

    private void DispatchRpc(NetReader r, Connection? source)
    {
        var targetKind = (RpcTargetKind)r.ReadByte();
        var objectId = r.ReadGuid();
        int componentId = r.ReadInt32();
        int methodId = r.ReadInt32();
        var callerId = r.ReadGuid();
        var recipientKind = (RecipientKind)r.ReadByte();
        if (recipientKind == RecipientKind.List)
        {
            uint count = r.ReadVarUInt();
            for (uint i = 0; i < count; i++) r.ReadGuid();
        }
        else if (recipientKind == RecipientKind.Single)
        {
            r.ReadGuid();
        }
        var args = r.ReadBytes() ?? Array.Empty<byte>();

        var caller = source ?? FindConnection(callerId) ?? HostConnection;
        if (caller == null)
            return;
        var method = NetworkTypeRegistry.FindRpc(methodId);
        if (method == null || method.IsStatic != (targetKind == RpcTargetKind.Static))
        {
            World.Log($"Unknown RPC with identity '{methodId}'", true);
            return;
        }
        object? target = null;
        NetworkObject? networkObject = null;
        if (targetKind == RpcTargetKind.Object)
        {
            networkObject = FindObject(objectId);
            if (networkObject == null)
            {
                World.Log($"RPC {method.Name}: unknown network object {objectId}", true);
                return;
            }
            foreach (var component in networkObject.Components)
            {
                if (component.Id == componentId && method.IsDeclaredOn(component.Instance))
                {
                    target = component.Instance;
                    break;
                }
            }
            if (target == null)
            {
                World.Log($"RPC {method.Name}: unknown component on {networkObject.Name}", true);
                return;
            }
        }

        bool isOwner = networkObject == null || networkObject.OwnerId == Guid.Empty ? IsHost : networkObject.OwnerId == LocalConnection.Id;
        if (!Rpc.RunsHere(method.Mode, isOwner, IsHost))
            return;
        bool callerIsHost = caller == HostConnection;
        if (!Rpc.HasPermission(callerIsHost, caller.Id, networkObject?.IsValid ?? true, networkObject?.OwnerId ?? Guid.Empty, method.Flags))
            return;

        using var scope = Rpc.Enter(caller);
        try
        {
            method.Invoke(target, new NetReader(args));
        }
        catch (Exception e)
        {
            World.Log($"Error calling RPC '{method.DeclaringType.Name}.{method.Name}' - {e}", false);
        }
    }
}
