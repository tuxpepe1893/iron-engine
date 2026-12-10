namespace Iron.Networking;

/// <summary>
/// Wraps the transports a <see cref="NetworkSystem"/> creates. It measures the traffic of every peer
/// (<see cref="ConnectionStats"/>) and applies the network conditions of <see cref="NetworkTuning"/> (by default
/// <see cref="Networking.FakeLag"/>, <see cref="Networking.FakeJitter"/>, <see cref="Networking.FakePacketLoss"/> and
/// <see cref="Networking.FakePacketDuplication"/>) to what this machine sends, so they work on every transport and can
/// change while a session runs.
/// </summary>
internal sealed class MeteredTransportFactory(INetTransportFactory inner, Func<double> now, Action<byte, int, bool> observer, NetworkTuning tuning) : INetTransportFactory
{
    public INetTransport CreateServer(NetworkTransportKind kind, int port, int maxClients, TransportSecurity? security = null) =>
        new MeteredTransport(inner.CreateServer(kind, port, maxClients, security), now, observer, tuning);

    public INetTransport CreateClient(string target, TransportSecurity? security = null) =>
        new MeteredTransport(inner.CreateClient(target, security), now, observer, tuning);
}

internal sealed class MeteredTransport : INetTransport, INetTransportListener
{
    private sealed class Peer
    {
        public readonly RateMeter In = new();
        public readonly RateMeter Out = new();
        public readonly RateMeter Lost = new();
        // Variation of the delay this machine added to its sends (smoothed like the RFC 3550 jitter), and when it last sent.
        public double LastDelay;
        public double DelayJitter;
        public double LastSend = double.NegativeInfinity;

        public void AddDelay(double delay, double now)
        {
            DelayJitter += (Math.Abs(delay - LastDelay) - DelayJitter) / 16;
            LastDelay = delay;
            LastSend = now;
        }
    }

    // Measured jitter fades out once the machine stops sending.
    private const double JitterWindow = 2;

    private readonly INetTransport _inner;
    private readonly Func<double> _now;
    private readonly Action<byte, int, bool> _observer;
    private readonly NetworkTuning _tuning;
    private readonly Dictionary<int, Peer> _peers = new();
    private readonly Peer _total = new();
    private readonly PriorityQueue<Action, (double Due, long Sequence)> _delayed = new();
    private double _lastReliableDue;
    private long _sequence;

    public MeteredTransport(INetTransport inner, Func<double> now, Action<byte, int, bool> observer, NetworkTuning tuning)
    {
        _inner = inner;
        _now = now;
        _observer = observer;
        _tuning = tuning;
        inner.Listener = this;
    }

    /// <summary>The wrapped transport.</summary>
    public INetTransport Inner => _inner;

    public bool IsServer => _inner.IsServer;

    public INetTransportListener? Listener { get; set; }

    private Peer PeerOf(int peerId)
    {
        if (!_peers.TryGetValue(peerId, out var peer))
            _peers[peerId] = peer = new Peer();
        return peer;
    }

    private static bool Chance(float percent) => percent > 0 && Random.Shared.NextDouble() * 100 < percent;

    public void Send(int peerId, ReadOnlySpan<byte> data, NetFlags flags)
    {
        double now = _now();
        var peer = PeerOf(peerId);
        peer.Out.Add(data.Length, now);
        _total.Out.Add(data.Length, now);
        if (data.Length > 0)
            _observer(data[0], data.Length, false);
        bool unreliable = (flags & NetFlags.Unreliable) != 0 && (flags & NetFlags.Reliable) == 0;
        if (unreliable && Chance(_tuning.EffectiveFakePacketLoss))
        {
            peer.Lost.Add(data.Length, now);
            _total.Lost.Add(data.Length, now);
            return;
        }
        // Reliable packets are never lost or duplicated (a real transport hides both), and keep their order.
        int copies = unreliable && Chance(_tuning.EffectiveFakePacketDuplication) ? 2 : 1;
        byte[]? copy = null;
        for (int i = 0; i < copies; i++)
        {
            double delay = (Math.Max(0, _tuning.EffectiveFakeLag) + Random.Shared.NextDouble() * Math.Max(0, _tuning.EffectiveFakeJitter)) / 1000.0;
            if (delay <= 0 && _delayed.Count == 0)
            {
                peer.AddDelay(0, now);
                _inner.Send(peerId, data, flags);
                continue;
            }
            copy ??= data.ToArray();
            peer.AddDelay(Defer(now + delay, !unreliable, () => _inner.Send(peerId, copy, flags)) - now, now);
        }
    }

    /// <summary>Queues the action; returns when it will run.</summary>
    private double Defer(double due, bool ordered, Action action)
    {
        if (ordered)
            due = _lastReliableDue = Math.Max(due, _lastReliableDue);
        _delayed.Enqueue(action, (due, _sequence++));
        return due;
    }

    public void Poll()
    {
        double now = _now();
        while (_delayed.TryPeek(out var action, out var priority) && priority.Due <= now)
        {
            _delayed.Dequeue();
            action();
        }
        _inner.Poll();
    }

    public void DisconnectPeer(int peerId)
    {
        // The kick that precedes a disconnect may still be waiting in the queue.
        if (_delayed.Count == 0)
            _inner.DisconnectPeer(peerId);
        else
            Defer(_now(), true, () => _inner.DisconnectPeer(peerId));
    }

    public void Close()
    {
        _delayed.Clear();
        _inner.Close();
    }

    public string GetAddress(int peerId) => _inner.GetAddress(peerId);

    public float GetLatency(int peerId) => _inner.GetLatency(peerId) is var measured && measured < 0
        ? measured
        : measured + (Math.Max(0, _tuning.EffectiveFakeLag) + Math.Max(0, _tuning.EffectiveFakeJitter) / 2f) / 1000f;

    /// <summary>The transport's variance plus the measured variation of the delay simulated on this machine's sends.</summary>
    public float GetJitter(int peerId) => _inner.GetJitter(peerId) + (_peers.TryGetValue(peerId, out var peer) && _now() - peer.LastSend < JitterWindow ? (float)peer.DelayJitter : 0);

    public float GetPacketLoss(int peerId) => _peers.TryGetValue(peerId, out var peer) ? Loss(peerId, peer, _now()) : 0;

    private float Loss(int peerId, Peer peer, double now)
    {
        float sent = peer.Out.PacketsPerSecond(now);
        float simulated = sent > 0 ? Math.Min(1, peer.Lost.PacketsPerSecond(now) / sent) : 0;
        return 1 - (1 - simulated) * (1 - _inner.GetPacketLoss(peerId));
    }

    /// <summary>The measurements of one peer.</summary>
    public ConnectionStats GetStats(int peerId) => _peers.TryGetValue(peerId, out var peer) ? Describe(peer, GetLatency(peerId), GetJitter(peerId), Loss(peerId, peer, _now())) : new ConnectionStats { Ping = -1 };

    /// <summary>Everything this transport sent and received; ping, jitter and loss are averaged over the peers (the ping over those measured).</summary>
    public ConnectionStats GetTotals()
    {
        double now = _now();
        float ping = 0, jitter = 0, loss = 0;
        int measured = 0;
        foreach (var (peerId, peer) in _peers)
        {
            if (GetLatency(peerId) is var latency and >= 0)
            {
                ping += latency;
                measured++;
            }
            jitter += GetJitter(peerId);
            loss += Loss(peerId, peer, now);
        }
        int count = Math.Max(1, _peers.Count);
        return Describe(_total, measured > 0 ? ping / measured : -1, jitter / count, loss / count);
    }

    private ConnectionStats Describe(Peer peer, float latency, float jitter, float loss)
    {
        double now = _now();
        return new ConnectionStats
        {
            Ping = latency < 0 ? -1 : latency * 1000f,
            Jitter = jitter * 1000f,
            PacketLoss = loss,
            InBytesPerSecond = peer.In.BytesPerSecond(now),
            OutBytesPerSecond = peer.Out.BytesPerSecond(now),
            InMessagesPerSecond = peer.In.PacketsPerSecond(now),
            OutMessagesPerSecond = peer.Out.PacketsPerSecond(now),
            InBytes = peer.In.TotalBytes,
            OutBytes = peer.Out.TotalBytes,
            InMessages = peer.In.TotalPackets,
            OutMessages = peer.Out.TotalPackets,
        };
    }

    public void OnPeerConnected(int peerId) => Listener?.OnPeerConnected(peerId);

    public void OnPeerDisconnected(int peerId)
    {
        Listener?.OnPeerDisconnected(peerId);
        _peers.Remove(peerId);
    }

    public void OnPacket(int peerId, byte[] data)
    {
        double now = _now();
        PeerOf(peerId).In.Add(data.Length, now);
        _total.In.Add(data.Length, now);
        if (data.Length > 0)
            _observer(data[0], data.Length, true);
        Listener?.OnPacket(peerId, data);
    }

    public void OnConnectedToServer() => Listener?.OnConnectedToServer();

    public void OnConnectionFailed() => Listener?.OnConnectionFailed();

    public void OnServerDisconnected() => Listener?.OnServerDisconnected();
}
