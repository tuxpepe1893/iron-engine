// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/System/NetworkSystem.Message.cs (Request/Response envelopes around a
//   packed message, response routing by request id, handlers looked up by message type)
//   engine/Sandbox.Engine/Systems/Networking/System/Channel/Connection.Response.cs (response waiters)
//   engine/Sandbox.Engine/Systems/Networking/System/Channel/Connection.cs (SendMessage)
// Adapted to Iron Engine: clients only talk to the host, which relays messages addressed to other clients (s&box's
// Multicast through the host). Requests time out after Networking.RequestTimeout and fail when the target leaves or
// the session ends; s&box requests wait forever.
// Synced with s&box d8a8c6ce: a relayed message from a sender nobody announced is dropped (s&box 0cf2c221).

using System.Collections.Concurrent;

namespace Iron.Networking;

internal sealed partial class NetworkSystem
{
    internal enum MessageKind : byte
    {
        Message,
        Request,
        Response,
    }

    private sealed class PendingRequest
    {
        public required TaskCompletionSource<object?> Completion;
        public required Guid Target;
        public required double Deadline;
    }

    private readonly Dictionary<Guid, PendingRequest> _pendingRequests = new();
    private readonly ConcurrentQueue<(Guid Target, Guid RequestId, object Response)> _queuedResponses = new();

    /// <summary>Send a typed message (or request, or response) to <paramref name="target"/>.</summary>
    internal void SendMessage(Connection target, object message, NetFlags flags, MessageKind kind = MessageKind.Message, Guid requestId = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var type = NetworkMessages.Get(message.GetType());
        var payload = NetWriter.Rent();
        try
        {
            type.Write(payload, message);
            if (target == LocalConnection)
            {
                DispatchMessage(LocalConnection, kind, requestId, type, payload.ToArray());
                return;
            }
            var w = Begin(MsgType.Message);
            w.WriteGuid(LocalConnection.Id);
            w.WriteGuid(target.Id);
            w.WriteByte((byte)kind);
            if (kind != MessageKind.Message)
                w.WriteGuid(requestId);
            w.WriteInt32(type.Id);
            bool reliable = DeliveryFlags(flags) == NetFlags.Reliable;
            w.WriteBool(reliable);
            w.WriteBytes(payload.Span);
            var delivery = reliable ? NetFlags.Reliable : DeliveryFlags(flags);
            if (IsHost)
            {
                if (_welcomed.Contains(target.Id))
                    SendTo(target, w, delivery);
            }
            else
            {
                SendToHost(w, delivery);
            }
        }
        finally
        {
            NetWriter.Return(payload);
        }
    }

    internal Task<object?> SendRequest(Connection target, object message)
    {
        var id = Guid.NewGuid();
        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        double timeout = Networking.RequestTimeout;
        _pendingRequests[id] = new PendingRequest
        {
            Completion = completion,
            Target = target.Id,
            Deadline = timeout > 0 ? World.Now + timeout : double.PositiveInfinity,
        };
        try
        {
            SendMessage(target, message, NetFlags.Reliable, MessageKind.Request, id);
        }
        catch
        {
            _pendingRequests.Remove(id);
            throw;
        }
        return completion.Task;
    }

    internal void SendResponse(Connection target, Guid requestId, object response) =>
        SendMessage(target, response, NetFlags.Reliable, MessageKind.Response, requestId);

    private void OnMessage(NetReader r, Connection source)
    {
        int start = r.Position;
        Guid from = r.ReadGuid();
        Guid to = r.ReadGuid();
        var kind = (MessageKind)r.ReadByte();
        if (kind > MessageKind.Response)
            throw new NetReadException("unknown message kind");
        Guid requestId = kind != MessageKind.Message ? r.ReadGuid() : Guid.Empty;
        int typeId = r.ReadInt32();
        bool reliable = r.ReadBool();
        var payload = r.ReadBytes() ?? Array.Empty<byte>();

        Connection sender;
        if (IsHost)
        {
            if (from != source.Id)
                return;
            sender = source;
            if (to != LocalConnection.Id)
            {
                // Relay to another client; it learns who sent it from the header.
                if (FindConnection(to) is { } target && target != source && _welcomed.Contains(target.Id))
                {
                    var consumed = r.ConsumedSince(start);
                    var data = new byte[1 + consumed.Length];
                    data[0] = (byte)MsgType.Message;
                    consumed.CopyTo(data.AsSpan(1));
                    SendTo(target, data, reliable ? NetFlags.Reliable : NetFlags.Unreliable);
                }
                return;
            }
        }
        else
        {
            if (to != LocalConnection.Id)
                return;
            // Never as whoever passed it on: that is the host, and a sender nobody announced is not.
            sender = from == source.Id ? source : FindConnection(from)!;
            if (sender == null)
                return;
        }

        var type = NetworkMessages.Find(typeId);
        if (type == null)
        {
            World.Log($"Unknown message type {typeId} from {sender}; register it with Networking.RegisterMessageType<T>()", true);
            if (kind == MessageKind.Response)
                FailRequest(requestId, new InvalidOperationException($"The response type {typeId} is unknown on this machine; register it with Networking.RegisterMessageType<T>()"));
            return;
        }
        DispatchMessage(sender, kind, requestId, type, payload);
    }

    private void DispatchMessage(Connection source, MessageKind kind, Guid requestId, NetworkMessages.MessageType type, byte[] payload)
    {
        object? message;
        try
        {
            var reader = new NetReader(payload);
            message = type.Read(reader);
        }
        catch (Exception e) when (e is NetReadException or InvalidCastException or ArgumentException or MissingMethodException)
        {
            World.Log($"Malformed {type.Type.Name} message from {source}: {e.Message}", true);
            if (kind == MessageKind.Response)
                FailRequest(requestId, new InvalidDataException($"Malformed {type.Type.Name} response: {e.Message}"));
            return;
        }

        if (kind == MessageKind.Response)
        {
            if (_pendingRequests.TryGetValue(requestId, out var pending) && pending.Target == source.Id)
            {
                _pendingRequests.Remove(requestId);
                pending.Completion.TrySetResult(message);
            }
            return;
        }
        if (message == null)
        {
            World.Log($"Got a null {type.Type.Name} message from {source}", true);
            return;
        }
        var handlers = NetworkMessages.HandlersOf(type);
        if (handlers.Length == 0)
        {
            World.Log($"Unhandled message type {type.Type} from {source}", true);
            return;
        }
        foreach (var handler in handlers)
        {
            try
            {
                handler(message, source, requestId);
            }
            catch (Exception e)
            {
                World.Log($"Error handling {type.Type.Name} message from {source}: {e}", false);
            }
        }
    }

    /// <summary>Queue a response produced off the engine thread (by an async request handler); sent on the next tick.</summary>
    internal void QueueResponse(Guid target, Guid requestId, object response) => _queuedResponses.Enqueue((target, requestId, response));

    private void PumpMessages(double now)
    {
        while (_queuedResponses.TryDequeue(out var queued))
        {
            if (FindConnection(queued.Target) is { } target)
            {
                try
                {
                    SendResponse(target, queued.RequestId, queued.Response);
                }
                catch (Exception e)
                {
                    World.Log($"Could not send a {queued.Response.GetType().Name} response: {e.Message}", true);
                }
            }
        }
        if (_pendingRequests.Count == 0)
            return;
        List<Guid>? expired = null;
        foreach (var (id, pending) in _pendingRequests)
            if (now >= pending.Deadline)
                (expired ??= new()).Add(id);
        if (expired != null)
            foreach (var id in expired)
                FailRequest(id, new TimeoutException("The request was not answered in time (Networking.RequestTimeout)"));
    }

    private void FailRequest(Guid requestId, Exception error)
    {
        if (_pendingRequests.Remove(requestId, out var pending))
            pending.Completion.TrySetException(error);
    }

    /// <summary>Fail the requests waiting on <paramref name="connection"/> (it left), or every request when null.</summary>
    private void FailRequestsTo(Guid? connection, string reason)
    {
        foreach (var (id, pending) in _pendingRequests.ToList())
            if (connection == null || pending.Target == connection)
                FailRequest(id, new OperationCanceledException(reason));
    }
}
