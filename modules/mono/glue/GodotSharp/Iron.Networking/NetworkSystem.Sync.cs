// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Scene/Networking/DeltaSnapshots/DeltaSnapshotSystem.cs (send/ack/resend loop,
//   per-slot acceptance, sender-timeline timestamps)
//   engine/Sandbox.Engine/Scene/Networking/InterpolatedSyncVar.cs (query at now - interpolation time)
// Adapted to Iron Engine: one unreliable packet stream per connection, split at a fixed payload size instead of
// s&box clusters; the host keeps a mirror of every object's state and relays client-authored values.
// Synced with s&box d8a8c6ce: varint sequence numbers and ownership versions in delta headers (s&box 527afc92).

namespace Iron.Networking;

internal sealed partial class NetworkSystem
{
    /// <summary>Payload size at which a delta packet is split (fits one ENet fragment-free datagram with headroom).</summary>
    internal const int MaxDeltaPacket = 1100;

    /// <summary>A dormant object is read for changes once every this many network ticks.</summary>
    internal const int DormantPollTicks = 8;

    private const double DefaultResendTime = 0.25;
    private uint _snapshotSequence;
    private readonly Dictionary<Guid, Dictionary<uint, SentPacket>> _sentPackets = new();
    private readonly Dictionary<Guid, ClockOffset> _clocks = new();

    private long _tickCount;

    private ClockOffset ClockFor(Guid connection)
    {
        if (!_clocks.TryGetValue(connection, out var clock))
            _clocks[connection] = clock = new ClockOffset();
        return clock;
    }

    private double ResendTimeFor(Connection connection)
    {
        float latency = GetLatency(connection);
        return latency > 0 ? Math.Clamp(latency * 1.5, 0.05, 1.0) : DefaultResendTime;
    }

    private void NetworkTick(double now)
    {
        // Draining for a hot reload: send nothing new, let outstanding packets be acknowledged or expire.
        if (IsDraining)
        {
            ExpireSentPackets(now);
            return;
        }
        _tickCount++;
        double dormancy = Networking.DormancyDelay;
        foreach (var networkObject in _objects.Values)
        {
            if (networkObject.Mode != NetworkMode.Object || networkObject.CulledLocally)
                continue;
            // A dormant object is only read every few ticks; changes received for the host to relay still wake it.
            if (!networkObject.IsDormant || (_tickCount + networkObject.PollPhase) % DormantPollTicks == 0)
                CaptureAuthored(networkObject);
            if (networkObject.SeenChange != networkObject.Local.LastChange)
            {
                networkObject.SeenChange = networkObject.Local.LastChange;
                networkObject.Wake();
            }
            else if (dormancy > 0 && now - networkObject.ActiveAt >= dormancy)
            {
                networkObject.IsDormant = true;
            }
            else if (dormancy <= 0)
            {
                networkObject.IsDormant = false;
            }
        }

        if (IsHost)
        {
            foreach (var connection in RemoteConnections(includeConnecting: false))
            {
                UpdateCulling(connection);
                SendDeltas(connection, now, o => !o.CulledFor.Contains(connection.Id));
            }
        }
        else if (HostConnection != null && Phase == ClientPhase.Active)
        {
            SendUserCommand();
            SendDeltas(HostConnection, now, o => o.Local.Entries.Count > 0);
        }
        ExpireSentPackets(now);
        PruneTombstones();
        ExpireDeferredCreates(now);
    }

    private void UpdateCulling(Connection connection)
    {
        foreach (var networkObject in _objects.Values)
        {
            if (networkObject.Mode != NetworkMode.Object)
                continue;
            bool visible = IsVisibleTo(networkObject, connection);
            bool culled = networkObject.CulledFor.Contains(connection.Id);
            if (visible == !culled)
                continue;
            if (visible)
            {
                networkObject.CulledFor.Remove(connection.Id);
                // Everything goes again: the client may have missed changes while culled.
                networkObject.SentTo.Remove(connection.Id);
            }
            else
            {
                networkObject.CulledFor.Add(connection.Id);
            }
            var w = Begin(MsgType.CullState);
            w.WriteGuid(networkObject.Id);
            w.WriteBool(!visible);
            SendTo(connection, w, NetFlags.Reliable);
        }
    }

    private void SendDeltas(Connection connection, double now, Func<NetworkObject, bool> include)
    {
        double resend = ResendTimeFor(connection);
        if (!_budgets.TryGetValue(connection.Id, out var budget))
            _budgets[connection.Id] = budget = new SendBudget { LastRefill = now };
        budget.Refill(now);
        int packets = 0;
        bool exhausted = budget.Credit <= 0;
        var packet = NetWriter.Rent();
        var block = NetWriter.Rent();
        SentPacket? sent = null;
        uint sequence = 0;
        int objectCount = 0;
        int blockEntries = 0;
        try
        {
            void CloseBlock(NetworkObject networkObject)
            {
                if (blockEntries == 0)
                    return;
                packet.WriteGuid(networkObject.Id);
                packet.WriteVarUInt(networkObject.Local.Version);
                packet.WriteVarUInt((uint)blockEntries);
                packet.WriteRaw(block.Span);
                block.Reset();
                blockEntries = 0;
                objectCount++;
            }

            void Flush()
            {
                if (objectCount > 0 && sent != null)
                {
                    var w = Begin(MsgType.Delta);
                    w.WriteVarUInt(sequence);
                    w.WriteDouble(now);
                    w.WriteVarUInt((uint)objectCount);
                    w.WriteRaw(packet.Span);
                    SendTo(connection, w, NetFlags.Unreliable);
                    budget.Credit -= w.Length;
                    if (budget.Credit <= 0 || ++packets >= Math.Max(1, Networking.MaxOutgoingMessagesPerTick))
                        exhausted = true;
                    if (!_sentPackets.TryGetValue(connection.Id, out var byId))
                        _sentPackets[connection.Id] = byId = new Dictionary<uint, SentPacket>();
                    byId[sequence] = sent;
                }
                packet.Reset();
                objectCount = 0;
                sent = null;
            }

            // When the last tick ran out of budget, serve the objects that waited longest first.
            IEnumerable<NetworkObject> order = budget.Congested
                ? _objects.Values.OrderBy(o => o.SentTo.TryGetValue(connection.Id, out var s) ? s.LastSentAt : double.MinValue).ToList()
                : _objects.Values;
            foreach (var networkObject in order)
            {
                if (exhausted)
                    break;
                if (networkObject.Mode != NetworkMode.Object || !include(networkObject))
                    continue;
                if (!networkObject.SentTo.TryGetValue(connection.Id, out var state))
                    networkObject.SentTo[connection.Id] = state = new ConnectionObjectState();
                if (state.ClearGeneration != networkObject.Local.ClearGeneration)
                    state.Reset(networkObject.Local);
                if (state.IsSettled(networkObject.Local))
                    continue;

                bool unacknowledged = false;
                foreach (var entry in networkObject.Local.Entries)
                {
                    // Never echo a value to its author; clients only send what they author.
                    if (entry.Author == connection.Id || (!IsHost && entry.Author != LocalConnection.Id))
                        continue;
                    if (!state.NeedsSend(entry, now, resend))
                    {
                        unacknowledged |= entry.Change > state.Acked[entry.Index];
                        continue;
                    }
                    unacknowledged = true;
                    int size = 8 + entry.Value.Length;
                    if (packet.Length + block.Length + size + 24 > MaxDeltaPacket && packet.Length + block.Length > 0)
                    {
                        CloseBlock(networkObject);
                        Flush();
                        if (exhausted)
                            break;
                    }
                    if (sent == null)
                    {
                        sequence = ++_snapshotSequence;
                        sent = new SentPacket { SentTime = now };
                    }
                    block.WriteInt32(entry.Slot);
                    block.WriteBytes(entry.Value);
                    blockEntries++;
                    sent.Values.Add(new SentValue(networkObject.Id, state.Resets, entry.Index, entry.Change));
                    state.MarkSent(entry, now);
                }
                CloseBlock(networkObject);
                if (!unacknowledged)
                    state.Settle(networkObject.Local);
            }
            Flush();
            budget.Congested = exhausted;
        }
        finally
        {
            NetWriter.Return(packet);
            NetWriter.Return(block);
        }
    }

    private readonly Dictionary<Guid, SendBudget> _budgets = new();

    private void ExpireSentPackets(double now)
    {
        foreach (var byId in _sentPackets.Values)
        {
            List<uint>? expired = null;
            foreach (var (id, packet) in byId)
                if (now - packet.SentTime > 5.0)
                    (expired ??= new()).Add(id);
            if (expired != null)
                foreach (var id in expired)
                    byId.Remove(id);
        }
    }

    private void OnDeltaAck(NetReader r, Connection source)
    {
        uint sequence = r.ReadVarUInt();
        if (!_sentPackets.TryGetValue(source.Id, out var byId) || !byId.Remove(sequence, out var packet))
            return;
        foreach (var value in packet.Values)
        {
            if (!_objects.TryGetValue(value.ObjectId, out var networkObject))
                continue;
            if (!networkObject.SentTo.TryGetValue(source.Id, out var state) || state.Resets != value.Resets)
                continue;
            state.EnsureSize(value.Index + 1);
            if (value.Change > state.Acked[value.Index])
                state.Acked[value.Index] = value.Change;
        }
    }

    private void OnDelta(NetReader r, Connection source)
    {
        uint sequence = r.ReadVarUInt();
        double senderTime = r.ReadDouble();
        uint objectCount = r.ReadVarUInt();
        double now = World.Now;
        var clock = ClockFor(source.Id);
        clock.Sample(senderTime, now);
        double time = clock.ToLocal(senderTime);
        double sendInterval = 1.0 / Math.Clamp(Networking.UpdateRate, 1, 500);

        // Acknowledged at the end, and only when every block was applied or can never apply: an object we do not
        // know yet, or a version ahead of ours, means a reliable ObjectCreate or Ownership message is still on its
        // way (unreliable deltas overtake reliable traffic). Without an ack the sender resends, and the resend
        // applies once that message arrived. Blocks that did apply are harmlessly resent.
        bool ack = true;
        for (uint i = 0; i < objectCount; i++)
        {
            Guid id = r.ReadGuid();
            uint wideVersion = r.ReadVarUInt();
            if (wideVersion > ushort.MaxValue)
                throw new NetReadException("ownership version out of range");
            ushort version = (ushort)wideVersion;
            uint entries = r.ReadVarUInt();
            _objects.TryGetValue(id, out var networkObject);
            if (networkObject == null ? !_tombstones.ContainsKey(id) : (short)(version - networkObject.Local.Version) > 0)
                ack = false;
            bool usable = networkObject != null && networkObject.Local.Version == version;
            RemoteSnapshotState? remote = null;
            if (usable && !networkObject!.Remote.TryGetValue(source.Id, out remote))
                networkObject.Remote[source.Id] = remote = new RemoteSnapshotState();
            for (uint e = 0; e < entries; e++)
            {
                int slot = r.ReadInt32();
                var value = r.ReadBytesSpan();
                if (!usable || !networkObject!.Slots.TryGetValue(slot, out var info))
                    continue;
                var author = AuthorOf(networkObject, info.Member);
                if (IsHost ? author != source.Id : author == LocalConnection.Id)
                    continue;
                if (!remote!.Accept(slot, sequence))
                    continue;
                var bytes = value.ToArray();
                if (info.Interpolation != null && networkObject.Interpolation)
                {
                    try
                    {
                        info.Interpolation.Push(new NetReader(bytes), time, sendInterval, now, InterpolationDelay);
                    }
                    catch (NetReadException)
                    {
                        continue;
                    }
                }
                else
                {
                    ApplySlotValue(networkObject, info, bytes);
                }
                if (IsHost)
                    networkObject.Local.Set(slot, bytes, author);
            }
        }
        if (ack)
        {
            var w = Begin(MsgType.DeltaAck);
            w.WriteVarUInt(sequence);
            SendTo(source, w, NetFlags.Unreliable);
        }
    }

    // Objects destroyed or refused here recently: deltas for them are acknowledged (they will never apply) instead
    // of being left for the sender to resend forever.
    private readonly Dictionary<Guid, double> _tombstones = new();
    private const int MaxTombstones = 4096;
    private const double TombstoneSeconds = 60.0;

    private void AddTombstone(Guid id)
    {
        if (_tombstones.Count >= MaxTombstones)
            PruneTombstones(force: true);
        _tombstones[id] = World.Now;
    }

    private void PruneTombstones(bool force = false)
    {
        if (_tombstones.Count == 0)
            return;
        double now = World.Now;
        List<Guid>? old = null;
        foreach (var (id, time) in _tombstones)
            if (now - time > TombstoneSeconds)
                (old ??= new()).Add(id);
        if (old != null)
            foreach (var id in old)
                _tombstones.Remove(id);
        if (force && _tombstones.Count >= MaxTombstones)
            foreach (var id in _tombstones.OrderBy(p => p.Value).Take(_tombstones.Count / 2).Select(p => p.Key).ToList())
                _tombstones.Remove(id);
    }

    /// <summary>Delay used when the arrival jitter is zero: two update intervals.</summary>
    internal static double BaseInterpolation => 2.0 / Math.Clamp(Networking.UpdateRate, 1, 500);

    private double _autoInterpolation;
    private double _interpolationUpdated;

    /// <summary>How far in the past interpolated values are rendered: the pinned value or the measured one.</summary>
    internal double InterpolationDelay => Networking.InterpolationOverride > 0
        ? Networking.InterpolationOverride
        : _autoInterpolation > 0 ? _autoInterpolation : BaseInterpolation;

    // Two update intervals plus the worst arrival jitter of any sender. A bigger target is taken at once (starving the
    // buffer shows as stutter); a smaller one is approached slowly so the render time does not jump back and forth.
    private void UpdateInterpolationDelay(double now)
    {
        double jitter = 0;
        foreach (var clock in _clocks.Values)
            jitter = Math.Max(jitter, clock.Jitter(now));
        double target = Math.Clamp(BaseInterpolation + jitter, BaseInterpolation, 1.0);
        double elapsed = Math.Clamp(now - _interpolationUpdated, 0, 1.0);
        _interpolationUpdated = now;
        _autoInterpolation = _autoInterpolation <= 0 || target > _autoInterpolation
            ? target
            : Math.Max(target, _autoInterpolation - elapsed * 0.05);
    }

    private void ApplyInterpolation(double now)
    {
        UpdateInterpolationDelay(now);
        double interpolationTime = InterpolationDelay;
        double renderTime = now - interpolationTime;
        double cullBefore = now - interpolationTime * 3;
        foreach (var networkObject in _objects.Values)
        {
            if (!networkObject.Interpolation || networkObject.CulledLocally)
                continue;
            foreach (var info in networkObject.Slots.Values)
            {
                if (info.Interpolation == null)
                    continue;
                if (AuthorOf(networkObject, info.Member) == LocalConnection.Id)
                    continue;
                try
                {
                    info.Interpolation.Apply(info.Component, renderTime, cullBefore);
                }
                catch (InvalidCastException)
                {
                }
            }
        }
    }
}
