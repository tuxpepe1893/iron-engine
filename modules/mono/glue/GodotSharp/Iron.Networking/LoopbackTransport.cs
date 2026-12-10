namespace Iron.Networking;

/// <summary>
/// An in-process network: servers listen on integer ports and clients connect to <c>"loopback:port"</c>. Packets are
/// queued and delivered when the receiving end polls. Used by unit tests and for local multi-system simulations.
/// </summary>
public sealed class LoopbackNetwork : INetTransportFactory
{
    private readonly Dictionary<int, LoopbackTransport> _servers = new();
    private readonly Random _random;

    /// <summary>Create a network. <paramref name="seed"/> makes packet loss reproducible.</summary>
    public LoopbackNetwork(int seed = 1234) => _random = new Random(seed);

    /// <summary>Probability (0..1) that an unreliable packet is dropped.</summary>
    public double UnreliableLoss { get; set; }

    /// <inheritdoc />
    public INetTransport CreateServer(NetworkTransportKind kind, int port, int maxClients, TransportSecurity? security = null)
    {
        if (_servers.TryGetValue(port, out var existing) && !existing.Closed)
            throw new InvalidOperationException($"Port {port} is in use");
        var server = new LoopbackTransport(this, isServer: true) { Port = port };
        _servers[port] = server;
        return server;
    }

    /// <inheritdoc />
    public INetTransport CreateClient(string target, TransportSecurity? security = null)
    {
        int colon = target.LastIndexOf(':');
        int port = int.Parse(target.AsSpan(colon + 1), System.Globalization.CultureInfo.InvariantCulture);
        var client = new LoopbackTransport(this, isServer: false);
        if (_servers.TryGetValue(port, out var server) && !server.Closed)
            server.Accept(client);
        else
            client.Enqueue(() => client.Listener?.OnConnectionFailed());
        return client;
    }

    /// <summary>
    /// Simulate the process owning <paramref name="transport"/> dying: it stops sending and receiving. With
    /// <paramref name="notifyPeers"/> its peers see the connection drop at once (like a reset TCP connection);
    /// without, they only notice the silence (like a crashed ENet host).
    /// </summary>
    public void Crash(INetTransport transport, bool notifyPeers) => ((LoopbackTransport)transport).Crash(notifyPeers);

    internal bool Drop(NetFlags flags) => (flags & NetFlags.Unreliable) != 0 && (flags & NetFlags.Reliable) == 0 && _random.NextDouble() < UnreliableLoss;
}

/// <summary>
/// One end of a <see cref="LoopbackNetwork"/> connection.
/// </summary>
public sealed class LoopbackTransport : INetTransport
{
    private readonly LoopbackNetwork _network;
    private readonly Queue<Action> _events = new();
    private readonly Dictionary<int, LoopbackTransport> _clients = new();
    private LoopbackTransport? _server;
    private int _nextPeer = 2;

    internal LoopbackTransport(LoopbackNetwork network, bool isServer)
    {
        _network = network;
        IsServer = isServer;
    }

    internal int Port { get; init; }
    internal int PeerIdOnServer { get; private set; }
    internal bool Closed { get; private set; }

    /// <inheritdoc />
    public bool IsServer { get; }

    /// <inheritdoc />
    public INetTransportListener? Listener { get; set; }

    internal void Enqueue(Action action) => _events.Enqueue(action);

    internal void Accept(LoopbackTransport client)
    {
        int id = _nextPeer++;
        _clients[id] = client;
        client._server = this;
        client.PeerIdOnServer = id;
        Enqueue(() => Listener?.OnPeerConnected(id));
        client.Enqueue(() => client.Listener?.OnConnectedToServer());
    }

    /// <inheritdoc />
    public void Send(int peerId, ReadOnlySpan<byte> data, NetFlags flags)
    {
        if (Closed || _network.Drop(flags))
            return;
        var copy = data.ToArray();
        if (IsServer)
        {
            if (_clients.TryGetValue(peerId, out var client) && !client.Closed)
                client.Enqueue(() => client.Listener?.OnPacket(1, copy));
        }
        else if (_server is { Closed: false } server && server._clients.ContainsKey(PeerIdOnServer))
        {
            int from = PeerIdOnServer;
            server.Enqueue(() => server.Listener?.OnPacket(from, copy));
        }
    }

    /// <inheritdoc />
    public void Poll()
    {
        int count = _events.Count;
        for (int i = 0; i < count && !Closed; i++)
            _events.Dequeue()();
    }

    /// <inheritdoc />
    public void DisconnectPeer(int peerId)
    {
        if (!IsServer || !_clients.Remove(peerId, out var client))
            return;
        client.Enqueue(() => client.Listener?.OnServerDisconnected());
        Enqueue(() => Listener?.OnPeerDisconnected(peerId));
    }

    internal void Crash(bool notifyPeers)
    {
        if (Closed)
            return;
        Closed = true;
        _events.Clear();
        if (!notifyPeers)
            return;
        if (IsServer)
        {
            foreach (var client in _clients.Values)
                client.Enqueue(() => client.Listener?.OnServerDisconnected());
        }
        else if (_server is { Closed: false } server && server._clients.ContainsKey(PeerIdOnServer))
        {
            int id = PeerIdOnServer;
            server.Enqueue(() => server.Listener?.OnPeerDisconnected(id));
        }
    }

    /// <inheritdoc />
    public void Close()
    {
        if (Closed)
            return;
        Closed = true;
        _events.Clear();
        if (IsServer)
        {
            foreach (var client in _clients.Values)
                client.Enqueue(() => client.Listener?.OnServerDisconnected());
            _clients.Clear();
        }
        else if (_server != null && _server._clients.Remove(PeerIdOnServer))
        {
            var server = _server;
            int id = PeerIdOnServer;
            server.Enqueue(() => server.Listener?.OnPeerDisconnected(id));
        }
    }

    /// <inheritdoc />
    public string GetAddress(int peerId) => "127.0.0.1";

    /// <inheritdoc />
    public float GetLatency(int peerId) => 0f;
}
