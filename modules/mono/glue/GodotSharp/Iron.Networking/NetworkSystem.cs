// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/System/NetworkSystem.cs, NetworkSystem.Host.cs,
//   NetworkSystem.Client.cs, NetworkSystem.Handshake.cs, NetworkSystem.Connections.cs, NetworkSystem.Tables.cs
//   engine/Sandbox.Engine/Scene/Networking/SceneNetworkSystem.cs (OnJoined/OnLeave, listeners, snapshots)
// Adapted to Iron Engine: one class drives a session over an INetTransport (Godot MultiplayerPeer in the engine,
// loopback in tests) and an INetworkWorld (the Godot scene tree). Clients only talk to the host, which relays.
// Synced with s&box 342a97b8: client name and user data are bounded before the host replicates them (s&box 2662db2e).

using System.Security.Cryptography;
using System.Text;

namespace Iron.Networking;

internal enum MsgType : byte
{
    Hello = 1,
    Welcome,
    Reject,
    SnapshotEnd,
    Ready,
    TableFull,
    TableSet,
    TableRemove,
    ObjectCreate,
    ObjectDestroy,
    Ownership,
    ObjectRefresh,
    Delta,
    DeltaAck,
    Rpc,
    CullState,
    HostLeaving,
    HostLeavingAck,
    HostHandoff,
    HostHandoffAck,
    Kick,
    Message,
    UserCommand,
    Heartbeat,
    Voice,
    TablesEnd,
    FileRequest,
    FileData,
    FileError,
    AllowJoin,
    AllowJoinAck,
    Challenge,
    PasswordVerifier,
}

internal enum ClientPhase
{
    None,
    Connecting,
    AwaitingSnapshot,
    Active,
}

/// <summary>
/// Drives one network session. Engine integrations create it through <see cref="Networking"/>; tests create several
/// in one process and switch between them with <see cref="Push"/>.
/// </summary>
internal sealed partial class NetworkSystem : INetTransportListener, INetworkSessionState
{
    // Wire versions: 10 - the password verifier goes to the players who can take over a lost host (PasswordVerifier) instead of the lobby table. 9 - the host handoff carries AutoSwitchToBestHost. 8 - the host opens the handshake with a Challenge and Hello carries a password proof instead of the
    // password. 7 - transform positions and rotations quantized (NetQuantize), delta sequence numbers and
    // ownership versions as varints, user commands carry field flags with aim angles and mouse movement. 6 and
    // earlier - see git history.
    internal const int ProtocolVersion = 10;
    internal const string ConnectionsTable = "$connections";
    internal const string LobbyTable = "$lobby";
    internal static readonly int MetaComponentId = NetworkTypeRegistry.StableHash("$meta");
    internal static readonly int TransformComponentId = NetworkTypeRegistry.StableHash("$transform");

    [ThreadStatic] private static NetworkSystem? _threadCurrent;
    private static NetworkSystem? _globalCurrent;

    /// <summary>The system the static API (<see cref="Networking"/>, <see cref="Connection.Local"/>) refers to.</summary>
    internal static NetworkSystem? Current
    {
        get => _threadCurrent ?? _globalCurrent;
        set => _globalCurrent = value;
    }

    internal readonly INetworkWorld World;
    private readonly INetTransportFactory _factory;
    private INetTransport? _transport;

    private readonly Dictionary<Guid, Connection> _connections = new();
    private readonly Dictionary<int, Connection> _byPeer = new();
    private readonly List<Connection> _connectionList = new();
    private readonly Dictionary<string, StringTable> _tables = new(StringComparer.Ordinal);
    private readonly Queue<(int Peer, byte[] Data)> _deferred = new();

    /// <summary>This system's tuning settings; what they leave unset follows <see cref="Networking"/>.</summary>
    internal NetworkTuning Tuning { get; } = new();

    internal LobbyConfig Config { get; private set; } = new();
    internal Connection LocalConnection { get; private set; }
    internal Connection? HostConnection { get; private set; }
    internal bool IsHost { get; private set; }
    internal bool IsDedicatedServer => IsHost && Config.DedicatedServer;
    internal ClientPhase Phase { get; private set; }
    internal string? ClientTarget { get; private set; }

    /// <summary>Whether a session (hosting, joining or joined) is in progress.</summary>
    internal bool IsSessionActive => _transport != null || _migration != MigrationPhase.None;

    internal bool IsConnecting => !IsHost && Phase is ClientPhase.Connecting or ClientPhase.AwaitingSnapshot;

    internal IReadOnlyList<Connection> AllConnections => _connectionList;

    internal event Action<string>? Ended;

    public NetworkSystem(INetworkWorld world, INetTransportFactory factory)
    {
        World = world;
        Chat.EnsureHandlers();
        _factory = new MeteredTransportFactory(factory, () => World.Now, RecordTraffic, Tuning);
        LocalConnection = new Connection(this, Guid.NewGuid());
        LocalConnection.Info = new ConnectionInfo { Name = Networking.LocalName, State = ConnectionState.Connected };
        _tables[ConnectionsTable] = new StringTable(this, ConnectionsTable);
        _tables[LobbyTable] = new StringTable(this, LobbyTable);
        _tables[LobbyTable].OnChangeOrAdd += OnLobbyRowChanged;
        _tables[ConnectionsTable].OnChangeOrAdd += OnConnectionRowChanged;
        _tables[ConnectionsTable].OnRemoved += OnConnectionRowRemoved;
        _tables[FilesTable] = new StringTable(this, FilesTable);
        _tables[PackagesTable] = new StringTable(this, PackagesTable);
        _tables[FilesTable].OnChangeOrAdd += OnContentTableChanged;
        _tables[PackagesTable].OnChangeOrAdd += OnContentTableChanged;
    }

    /// <summary>Make this the current system on this thread until the scope is disposed.</summary>
    public IDisposable Push()
    {
        var previous = _threadCurrent;
        _threadCurrent = this;
        return new PushScope(previous);
    }

    private sealed class PushScope(NetworkSystem? previous) : IDisposable
    {
        public void Dispose() => _threadCurrent = previous;
    }

    internal StringTable GetTable(string name)
    {
        if (!_tables.TryGetValue(name, out var table))
            _tables[name] = table = new StringTable(this, name);
        return table;
    }

    private long NextJoinOrder() => _connectionList.Count == 0 ? 1 : _connectionList.Max(c => c.Info.JoinOrder) + 1;

    internal Connection? FindConnection(Guid id) => _connections.TryGetValue(id, out var c) ? c : null;

    // ---------------------------------------------------------------- lifecycle

    /// <summary>Start hosting a lobby.</summary>
    public void StartHost(LobbyConfig config)
    {
        if (IsSessionActive)
            throw new InvalidOperationException("A network session is already active");
        if (config.Encrypted && config.Transport == NetworkTransportKind.WebRTC)
            throw new ArgumentException("Encrypted does not apply to WebRTC, which is always encrypted", nameof(config));
        Config = config;
        ResetTraffic();
        StartJoinAccess(config);
        _transport = _factory.CreateServer(config.Transport, config.Port, Math.Max(1, config.MaxPlayers + (config.DedicatedServer ? 0 : -1)), config.Encrypted ? config.Security : null);
        _transport.Listener = this;
        BecomeHostCore(LocalConnection.Id);
        PublishPendingContent();
        PublishLobbyInfo();
        foreach (var (key, value) in config.Data)
            GetTable(LobbyTable).SetString(key, value);
        RegisterSceneObjects();
        foreach (var startup in World.FindAll<ISceneStartup>().ToList())
            Safe(() => startup.OnHostInitialize());
    }

    // How often the host sends snapshots is its setting; everyone else follows it.
    private void OnLobbyRowChanged(string key)
    {
        if (key == UpdateRateKey && !IsHost)
            Tuning.HostUpdateRate = float.TryParse(GetTable(LobbyTable).GetString(key), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var rate) && rate > 0 ? rate : 0;
    }

    private const string UpdateRateKey = "$update_rate";
    private float _publishedUpdateRate;

    private void PublishUpdateRate()
    {
        _publishedUpdateRate = Tuning.EffectiveUpdateRate;
        GetTable(LobbyTable).SetString(UpdateRateKey, _publishedUpdateRate.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private void BecomeHostCore(Guid localId)
    {
        IsHost = true;
        Tuning.HostUpdateRate = 0;
        Phase = ClientPhase.Active;
        LocalConnection.Id = localId;
        var info = LocalConnection.Info;
        if (string.IsNullOrEmpty(info.Name)) info.Name = Networking.LocalName;
        info.IsHost = true;
        info.State = ConnectionState.Connected;
        info.Permissions = ConnectionPermissions.All;
        if (info.ConnectionTimeMs == 0)
            info.ConnectionTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        AddConnection(LocalConnection);
        HostConnection = LocalConnection;
        LocalConnection.PeerId = 1;
        PublishConnection(LocalConnection);
    }

    /// <summary>Republish the lobby name, slots and flags after <see cref="Config"/> changed (host only).</summary>
    internal void RefreshLobbyInfo()
    {
        if (IsHost)
            PublishLobbyInfo();
    }

    private void PublishLobbyInfo()
    {
        var lobby = GetTable(LobbyTable);
        lobby.SetString("$name", Config.Name);
        lobby.SetString("$max_players", Config.MaxPlayers.ToString(System.Globalization.CultureInfo.InvariantCulture));
        lobby.SetString("$game", Config.Game);
        PublishUpdateRate();
        lobby.SetString("$map", World.CurrentScenePath);
        lobby.SetString("$dedicated", Config.DedicatedServer ? "1" : "0");
        lobby.SetString("$migration", CanHandoffHost() ? "1" : "0");
        // Recovering from a lost host needs the successors' addresses (see LobbyConfig.ShareAddressesForHostMigration).
        lobby.SetString("$loss_migration", CanHandoffHost() && Config.ShareAddressesForHostMigration ? "1" : "0");
        // What a successor needs to reopen the lobby if this host disappears without handing it over.
        lobby.SetString("$transport", ((int)Config.Transport).ToString(System.Globalization.CultureInfo.InvariantCulture));
        lobby.SetString("$privacy", ((int)Access.Privacy).ToString(System.Globalization.CultureInfo.InvariantCulture));
        lobby.SetString("$password", Access.HasPassword ? "1" : "0");
        lobby.SetString("$client_invites", Config.ClientsCanInvite ? "1" : "0");
        var permissions = (Config.ClientsCanSpawnObjects ? ConnectionPermissions.SpawnObjects : 0)
            | (Config.ClientsCanRefreshObjects ? ConnectionPermissions.RefreshObjects : 0)
            | (Config.ClientsCanDestroyObjects ? ConnectionPermissions.DestroyObjects : 0);
        lobby.SetString("$permissions", ((int)permissions).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Connect to a host.</summary>
    public void StartClient(string target)
    {
        if (IsSessionActive)
            throw new InvalidOperationException("A network session is already active");
        (target, _inviteToken) = ParseInvite(target);
        ResetTraffic();
        ConnectTransport(target);
    }

    private void ConnectTransport(string target)
    {
        ClientTarget = target;
        IsHost = false;
        Phase = ClientPhase.Connecting;
        _transport = _factory.CreateClient(target, Networking.Security);
        _transport.Listener = this;
    }

    /// <summary>Process incoming packets, run the network tick and apply interpolation. Call once per frame.</summary>
    public void Tick()
    {
        using var scope = Push();
        // This poll can only establish how long the host was silent at its start.
        // Scene loads and callbacks may block while more heartbeats queue up.
        double pollStarted = World.Now;
        _transport?.Poll();
        ProcessDeferred();
        double now = World.Now;
        if (IsSessionActive && (IsHost || Phase == ClientPhase.Active))
        {
            DetectDestroyedObjects();
            double interval = 1.0 / Tuning.EffectiveUpdateRate;
            if (now >= _nextNetworkTick)
            {
                _nextNetworkTick = Math.Max(_nextNetworkTick + interval, now - interval);
                NetworkTick(now);
            }
            ApplyInterpolation(now);
        }
        PumpMessages(now);
        PumpMigration(now);
        ExpireDrain(now);
        if (IsHost)
        {
            SendHeartbeats(now);
            ExpireMigrationReconnects(now);
            PumpBestHost(now);
            PumpUploads();
        }
        else
        {
            CheckHostTimeout(pollStarted);
        }
    }

    private double _nextNetworkTick;

    /// <summary>End the session immediately without host migration.</summary>
    public void Shutdown(string reason)
    {
        using var scope = Push();
        if (_transport == null && _migration == MigrationPhase.None)
            return;
        var transport = _transport;
        _transport = null;
        _migration = MigrationPhase.None;
        _lossCandidates = null;
        _handoff = null;
        _handoffMade = null;
        _handoffDestroyed = null;
        transport?.Close();
        CleanupObjects();
        _connections.Clear();
        _connectionList.Clear();
        _byPeer.Clear();
        // Our own connection id is the same in the next session, and a host's, too, when we join a restarted lobby:
        // nothing measured against a peer carries over.
        _clocks.Clear();
        _sentPackets.Clear();
        _budgets.Clear();
        _takeoverVerifier = "";
        Tuning.HostUpdateRate = 0;
        HostConnection = null;
        IsHost = false;
        Phase = ClientPhase.None;
        FailRequestsTo(null, "The network session ended: " + reason);
        ResetContentTransfers();
        _packageRefs.Clear();
        _pendingTokens.Clear();
        _inviteToken = null;
        foreach (var table in _tables.Values)
            table.ApplyFull(Array.Empty<KeyValuePair<string, byte[]>>());
        Ended?.Invoke(reason);
    }

    /// <summary>Leave the session: the host hands it to a successor when possible, then everything closes.</summary>
    public void Disconnect()
    {
        using var scope = Push();
        if (IsHost && BeginHostHandoff())
            return;
        if (IsHost)
            BroadcastKick("The host closed the lobby");
        Shutdown("Disconnected");
    }

    /// <summary>Whether a graceful disconnect is still in progress.</summary>
    internal bool IsLeaving => _migration is MigrationPhase.Announcing or MigrationPhase.HandingOff;

    // ---------------------------------------------------------------- INetworkSessionState

    bool INetworkSessionState.HasPeer => _transport != null;

    int INetworkSessionState.RemotePeerCount => IsHost ? _byPeer.Count : (_transport != null ? 1 : 0);

    bool INetworkSessionState.ReplicationInFlight => _transport != null && (IsHost ? _byPeer.Count > 0 : Phase != ClientPhase.None);

    // ---------------------------------------------------------------- connections

    private void AddConnection(Connection connection)
    {
        if (_connections.TryAdd(connection.Id, connection))
            _connectionList.Add(connection);
    }

    private void RemoveConnection(Connection connection)
    {
        if (_connections.Remove(connection.Id))
            _connectionList.Remove(connection);
        if (connection.PeerId > 1 && _byPeer.TryGetValue(connection.PeerId, out var mapped) && mapped == connection)
            _byPeer.Remove(connection.PeerId);
        foreach (var networkObject in _objects.Values)
        {
            networkObject.SentTo.Remove(connection.Id);
            networkObject.Remote.Remove(connection.Id);
            networkObject.CulledFor.Remove(connection.Id);
        }
        _sentPackets.Remove(connection.Id);
        _clocks.Remove(connection.Id);
        _budgets.Remove(connection.Id);
        if (connection != LocalConnection)
            FailRequestsTo(connection.Id, $"{connection} left the session");
        _uploads.Remove(connection.Id);
    }

    internal void PublishConnection(Connection connection)
    {
        if (!IsHost)
            return;
        GetTable(ConnectionsTable).Set(connection.Id.ToString(), connection.Info.ToBytes());
    }

    private void OnConnectionRowChanged(string key)
    {
        if (IsHost || !Guid.TryParse(key, out var id))
            return;
        if (!GetTable(ConnectionsTable).TryGetValue(key, out var bytes))
            return;
        var info = ConnectionInfo.Read(new NetReader(bytes));
        var connection = id == LocalConnection.Id ? LocalConnection : FindConnection(id);
        if (connection == null)
        {
            connection = new Connection(this, id);
            AddConnection(connection);
        }
        connection.Info = info;
        if (info.IsHost)
            HostConnection = connection;
    }

    private void OnConnectionRowRemoved(string key)
    {
        if (IsHost || !Guid.TryParse(key, out var id))
            return;
        if (FindConnection(id) is { } connection && connection != LocalConnection && connection != HostConnection)
            RemoveConnection(connection);
    }

    internal float GetLatency(Connection connection)
    {
        if (_transport == null) return 0;
        if (IsHost) return connection.PeerId > 1 ? _transport.GetLatency(connection.PeerId) : 0;
        return connection == HostConnection ? _transport.GetLatency(1) : 0;
    }

    internal string GetAddress(Connection connection)
    {
        if (_transport == null) return "unknown";
        if (IsHost) return connection.PeerId > 1 ? _transport.GetAddress(connection.PeerId) : "local";
        return connection == HostConnection ? _transport.GetAddress(1) : "unknown";
    }

    internal void Kick(Connection connection, string reason)
    {
        if (IsHost && connection.IsEmpty)
        {
            ConnectionLeft(connection);
            return;
        }
        if (!IsHost || connection == LocalConnection || connection.PeerId <= 1)
            return;
        // The transport delivers the kick before it closes, so the peer stays known for a moment: take it out of the
        // welcomed set first, so nothing it still sends (such as a new invite code) is acted on, then forget its codes
        // (the one it got in with is already used up).
        _welcomed.Remove(connection.Id);
        Access.ForgetSource(connection.Id);
        var w = Begin(MsgType.Kick);
        w.WriteString(reason);
        SendTo(connection, w, NetFlags.Reliable);
        _transport?.DisconnectPeer(connection.PeerId);
    }

    private void BroadcastKick(string reason)
    {
        var w = Begin(MsgType.Kick);
        w.WriteString(reason);
        Broadcast(w, NetFlags.Reliable, Guid.Empty, includeConnecting: true);
    }

    private IEnumerable<Connection> RemoteConnections(bool includeConnecting) =>
        _connectionList.Where(c => c != LocalConnection && c.PeerId > 1 && (includeConnecting || c.IsActive)).ToList();

    // ---------------------------------------------------------------- sending

    private readonly NetWriter _messageWriter = new(1024);

    internal NetWriter Begin(MsgType type)
    {
        _messageWriter.Reset();
        _messageWriter.WriteByte((byte)type);
        return _messageWriter;
    }

    internal void SendTo(Connection connection, NetWriter writer, NetFlags flags) => SendTo(connection, writer.Span, flags);

    private void SendTo(Connection connection, ReadOnlySpan<byte> data, NetFlags flags)
    {
        if (_transport == null)
            return;
        if (IsHost)
        {
            if (connection.PeerId <= 1)
                return;
            _transport.Send(connection.PeerId, data, flags);
        }
        else
        {
            if (connection != HostConnection)
                return;
            _transport.Send(1, data, flags);
        }
        connection.MessagesSent++;
    }

    private void SendToHost(NetWriter writer, NetFlags flags)
    {
        if (_transport == null || IsHost)
            return;
        _transport.Send(1, writer.Span, flags);
        if (HostConnection != null)
            HostConnection.MessagesSent++;
    }

    private void Broadcast(NetWriter writer, NetFlags flags, Guid except, bool includeConnecting) =>
        Broadcast(writer.Span.ToArray(), flags, except, includeConnecting);

    private void Broadcast(byte[] data, NetFlags flags, Guid except, bool includeConnecting)
    {
        foreach (var connection in RemoteConnections(includeConnecting))
            if (connection.Id != except && connection.Info.State >= ConnectionState.Connecting && _welcomed.Contains(connection.Id))
                SendTo(connection, data, flags);
    }

    private readonly HashSet<Guid> _welcomed = new();

    internal void BroadcastTableSet(StringTable table, string key, byte[] value)
    {
        if (!IsHost || _transport == null) return;
        var w = Begin(MsgType.TableSet);
        w.WriteString(table.Name);
        w.WriteString(key);
        w.WriteBytes(value);
        Broadcast(w, NetFlags.Reliable, Guid.Empty, includeConnecting: true);
    }

    internal void BroadcastTableRemove(StringTable table, string key)
    {
        if (!IsHost || _transport == null) return;
        var w = Begin(MsgType.TableRemove);
        w.WriteString(table.Name);
        w.WriteString(key);
        Broadcast(w, NetFlags.Reliable, Guid.Empty, includeConnecting: true);
    }

    // ---------------------------------------------------------------- transport events

    void INetTransportListener.OnPeerConnected(int peerId)
    {
        // The handshake starts with a challenge, which the client's Hello has to answer.
        using var scope = Push();
        var nonce = RandomNumberGenerator.GetBytes(JoinAccess.NonceBytes);
        _challenges[peerId] = nonce;
        var w = Begin(MsgType.Challenge);
        w.WriteBytes(nonce);
        w.WriteBytes(Access.PasswordSalt);
        _transport?.Send(peerId, w.Span, NetFlags.Reliable);
    }

    // What each peer that has not said Hello yet was asked to prove. Used once.
    private readonly Dictionary<int, byte[]> _challenges = new();

    void INetTransportListener.OnPeerDisconnected(int peerId)
    {
        using var scope = Push();
        _challenges.Remove(peerId);
        if (!IsHost || !_byPeer.TryGetValue(peerId, out var connection))
            return;
        _byPeer.Remove(peerId);
        _welcomed.Remove(connection.Id);
        if (_handoffPendingAcks.Remove(connection.Id))
            return;
        if (IsLeaving)
            return;
        ConnectionLeft(connection);
    }

    private void ConnectionLeft(Connection connection)
    {
        bool wasActive = connection.Info.State == ConnectionState.Connected || _activated.Contains(connection.Id);
        _activated.Remove(connection.Id);
        GetTable(ConnectionsTable).Remove(connection.Id.ToString());
        RemoveConnection(connection);
        if (wasActive)
            Chat.AnnounceLeft(connection);
        NotifyListeners(l => l.OnDisconnected(connection));
        DoOrphanedActions(connection.Id);
        PublishLobbyInfo();
    }

    private readonly HashSet<Guid> _activated = new();

    internal ChatState ChatState { get; } = new();

    void INetTransportListener.OnPacket(int peerId, byte[] data)
    {
        using var scope = Push();
        // Hold messages back while the host's content installs or its scene loads; downloads keep flowing.
        if (!IsHost && (World.IsLoadingScene || _joinContentPending || _deferred.Count > 0) && !(data.Length > 0 && IsImmediateClientMessage(data[0])))
        {
            _lastHostPacket = World.Now;
            _deferred.Enqueue((peerId, data));
            return;
        }
        var clientTransport = IsHost ? null : _transport;
        HandlePacket(peerId, data);
        // SceneTree can dispatch packets before Tick. A slow local handler must not
        // consume the timeout, and a handler can also replace the session entirely.
        if (clientTransport != null && ReferenceEquals(clientTransport, _transport))
            _lastHostPacket = World.Now;
    }

    void INetTransportListener.OnConnectedToServer()
    {
        using var scope = Push();
        Phase = ClientPhase.Connecting;
        var host = (_pendingHostId != Guid.Empty ? FindConnection(_pendingHostId) : null) ?? new Connection(this, _pendingHostId);
        host.PeerId = 1;
        HostConnection = host;
        // The host's Challenge comes first; Hello answers it.
    }

    private void OnChallenge(NetReader r)
    {
        byte[] nonce = r.ReadBytes() ?? Array.Empty<byte>();
        byte[] salt = r.ReadBytes() ?? Array.Empty<byte>();
        var w = Begin(MsgType.Hello);
        w.WriteVarInt(ProtocolVersion);
        w.WriteString(LocalConnection.Info.Name);
        // The password itself is never sent; a host without one gets no proof.
        w.WriteBytes(salt.Length > 0 ? JoinAccess.MakeProof(Networking.Password, salt, nonce) : Array.Empty<byte>());
        w.WriteGuid(_reconnectAs);
        w.WriteBytes(_reconnectAs != Guid.Empty && _reconnectToken != null ? _reconnectToken : Array.Empty<byte>());
        w.WriteVarInt(AnnouncedMigrationPort);
        w.WriteVarUInt((uint)Networking.UserData.Count);
        foreach (var (key, value) in Networking.UserData)
        {
            w.WriteString(key);
            w.WriteString(value);
        }
        w.WriteString(_inviteToken);
        _transport?.Send(1, w.Span, NetFlags.Reliable);
    }

    void INetTransportListener.OnConnectionFailed()
    {
        using var scope = Push();
        if (_migration == MigrationPhase.Reconnecting)
        {
            RetryReconnect();
            return;
        }
        Shutdown("Could not connect");
    }

    void INetTransportListener.OnServerDisconnected()
    {
        using var scope = Push();
        if (_migration is MigrationPhase.WaitingForNewHost or MigrationPhase.Reconnecting)
        {
            StartReconnect();
            return;
        }
        if (_migration == MigrationPhase.BecomingHost)
            return;
        if (_kickReason == null && OnHostTransportLost())
            return;
        Shutdown(_kickReason ?? "Lost connection to the host");
    }

    private string? _kickReason;

    private static int TargetPort(string? target)
    {
        if (string.IsNullOrEmpty(target)) return LobbyConfig.DefaultPort;
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && (uri.Scheme.StartsWith("ws", StringComparison.Ordinal) || uri.Scheme.StartsWith("webrtc", StringComparison.Ordinal)))
            return uri.Port > 0 ? uri.Port : LobbyConfig.DefaultPort;
        int colon = target.LastIndexOf(':');
        return colon >= 0 && int.TryParse(target.AsSpan(colon + 1), out var port) ? port : LobbyConfig.DefaultPort;
    }

    private void ProcessDeferred()
    {
        while (_deferred.Count > 0 && !World.IsLoadingScene && !_joinContentPending)
        {
            var (peer, data) = _deferred.Dequeue();
            HandlePacket(peer, data);
        }
    }

    private void HandlePacket(int peerId, byte[] data)
    {
        if (data.Length == 0)
            return;
        // A successor that listens before it is the host has no session to welcome anyone into yet, and what a newcomer
        // sends must not be taken for the old host's: it is told to try again, anything else is dropped.
        if (_migration == MigrationPhase.BecomingHost && _transport is { IsServer: true })
        {
            if ((MsgType)data[0] == MsgType.Hello)
                RejectPeer(peerId, "The lobby is changing host, try again in a moment");
            return;
        }
        Connection? source;
        if (IsHost)
        {
            _byPeer.TryGetValue(peerId, out source);
        }
        else
        {
            source = HostConnection;
        }
        if (source != null)
            source.MessagesReceived++;
        var reader = new NetReader(data, 1, data.Length - 1);
        var type = (MsgType)data[0];
        try
        {
            if (IsHost)
                HandleHostMessage(peerId, source, type, reader);
            else
                HandleClientMessage(type, reader);
        }
        catch (Exception e) when (e is NetReadException or OverflowException or ArgumentException)
        {
            World.Log($"Malformed {type} message from peer {peerId}: {e.Message}", true);
            if (IsHost && source != null)
                Kick(source, "Malformed message");
        }
    }

    private void HandleHostMessage(int peerId, Connection? source, MsgType type, NetReader r)
    {
        if (type == MsgType.Hello)
        {
            // A peer that already has a Connection must not get a second one: it would never be removed and would
            // count against the player limit.
            if (source == null)
                OnHello(peerId, r);
            return;
        }
        if (source == null)
            return;
        switch (type)
        {
            case MsgType.Ready: OnReady(source); break;
            case MsgType.ObjectCreate: OnObjectCreate(r, source); break;
            case MsgType.ObjectDestroy: OnObjectDestroy(r, source); break;
            case MsgType.Ownership: OnOwnership(r, source); break;
            case MsgType.ObjectRefresh: OnObjectRefresh(r, source); break;
            case MsgType.Delta: OnDelta(r, source); break;
            case MsgType.DeltaAck: OnDeltaAck(r, source); break;
            case MsgType.Rpc: OnRpc(r, source); break;
            case MsgType.HostLeavingAck: _handoffPendingAcks.Remove(source.Id); break;
            case MsgType.HostHandoffAck: OnHostHandoffAck(source); break;
            case MsgType.Message: OnMessage(r, source); break;
            case MsgType.UserCommand: OnUserCommand(r, source); break;
            case MsgType.Voice: OnVoiceFromClient(r, source); break;
            case MsgType.FileRequest: OnFileRequest(r, source); break;
            case MsgType.AllowJoin: OnAllowJoin(r, source); break;
        }
    }

    private void HandleClientMessage(MsgType type, NetReader r)
    {
        var host = HostConnection!;
        switch (type)
        {
            case MsgType.Challenge: OnChallenge(r); break;
            case MsgType.Welcome: OnWelcome(r); break;
            case MsgType.Reject: _kickReason = DescribeKick(r.ReadString()); Shutdown(_kickReason ?? "Rejected"); break;
            case MsgType.Kick: _kickReason = DescribeKick(r.ReadString()); break;
            case MsgType.AllowJoinAck: OnAllowJoinAck(r); break;
            case MsgType.PasswordVerifier: _takeoverVerifier = r.ReadString() ?? ""; break;
            case MsgType.TableFull: ReadTableFull(r); break;
            case MsgType.TableSet: GetTable(r.ReadString() ?? "").ApplySet(r.ReadString() ?? "", r.ReadBytes() ?? Array.Empty<byte>()); break;
            case MsgType.TableRemove: GetTable(r.ReadString() ?? "").ApplyRemove(r.ReadString() ?? ""); break;
            case MsgType.ObjectCreate: OnObjectCreate(r, host); break;
            case MsgType.SnapshotEnd: OnSnapshotEnd(); break;
            case MsgType.ObjectDestroy: OnObjectDestroy(r, host); break;
            case MsgType.Ownership: OnOwnership(r, host); break;
            case MsgType.ObjectRefresh: OnObjectRefresh(r, host); break;
            case MsgType.Delta: OnDelta(r, host); break;
            case MsgType.DeltaAck: OnDeltaAck(r, host); break;
            case MsgType.Rpc: OnRpc(r, host); break;
            case MsgType.CullState: OnCullState(r); break;
            case MsgType.HostLeaving: OnHostLeaving(r); break;
            case MsgType.HostHandoff: OnHostHandoff(r); break;
            case MsgType.Message: OnMessage(r, host); break;
            case MsgType.Heartbeat: break;
            case MsgType.Voice: OnVoiceFromHost(r); break;
            case MsgType.TablesEnd: OnTablesEnd(); break;
            case MsgType.FileData: OnFileData(r); break;
            case MsgType.FileError: OnFileError(r); break;
        }
    }

    // ---------------------------------------------------------------- handshake (host)

    private void OnHello(int peerId, NetReader r)
    {
        if (_byPeer.ContainsKey(peerId))
            return;
        int protocol = r.ReadVarInt();
        string name = r.ReadString() ?? "Player";
        if (name.Length > Connection.MaxNameLength)
            name = name[..Connection.MaxNameLength];
        byte[] proof = r.ReadBytes() ?? Array.Empty<byte>();
        Guid previousId = r.ReadGuid();
        byte[] reconnectToken = r.ReadBytes() ?? Array.Empty<byte>();
        int migrationPort = r.ReadVarInt();
        var userData = new Dictionary<string, string>();
        uint count = r.ReadVarUInt();
        for (uint i = 0; i < count; i++)
        {
            string key = r.ReadString() ?? "";
            string value = r.ReadString() ?? "";
            // The host replicates user data to every peer, so a client only gets to publish a small amount of it.
            if (Connection.IsValidUserData(key, value) && (userData.Count < Connection.MaxUserDataEntries || userData.ContainsKey(key)))
                userData[key] = value;
        }
        if (protocol != ProtocolVersion)
        {
            RejectPeer(peerId, "Protocol version mismatch");
            return;
        }
        string? inviteToken = r.ReadString();
        // A challenge answers one Hello, so a recorded proof is of no use.
        if (!_challenges.Remove(peerId, out var nonce))
        {
            RejectPeer(peerId, "No challenge");
            return;
        }
        // A host that is leaving has told everyone it knows who the successor is: a newcomer would be welcomed by
        // a session that is about to close, without the successor ever hearing of it (s&box 29163308, 14ecf7ef).
        if (_migration != MigrationPhase.None)
        {
            RejectPeer(peerId, "The lobby is changing host, try again in a moment");
            return;
        }

        // Connection ids are public (every client has the connections table): a peer may only take an expected
        // connection over when it also presents that connection's reconnect secret. Players coming back to the new
        // host after a host change were let in by the old one.
        bool validReconnect = IsValidReconnect(previousId, reconnectToken);
        bool usedToken = false, knowsPassword = true;
        string? rejection = null;
        if (Networking.Bans.IsBanned(name, _transport?.GetAddress(peerId) ?? "", out string banReason))
            rejection = string.IsNullOrEmpty(banReason) ? "You are banned from this server" : "Banned: " + banReason;
        else if (!validReconnect)
            rejection = CheckJoinAccess(proof, nonce, inviteToken, out usedToken, out knowsPassword);
        if (rejection == null && PlayerCount() >= Config.MaxPlayers && !validReconnect)
            rejection = "The lobby is full";
        if (rejection != null)
        {
            RejectPeer(peerId, rejection);
            return;
        }

        bool reconnect = validReconnect && _expectedReconnects.Remove(previousId);
        Connection connection;
        if (reconnect && FindConnection(previousId) is { } existing)
        {
            connection = existing;
            connection.Input.Clear();
            // A player's standing as a successor was decided when it first joined; its Hello cannot raise it.
            if (existing.Info.MigrationPort <= 0)
                migrationPort = 0;
        }
        else
        {
            reconnect = false;
            connection = new Connection(this, Guid.NewGuid());
            connection.Info = new ConnectionInfo
            {
                ConnectionTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                JoinOrder = NextJoinOrder(),
                Permissions = (Config.ClientsCanSpawnObjects ? ConnectionPermissions.SpawnObjects : 0)
                    | (Config.ClientsCanRefreshObjects ? ConnectionPermissions.RefreshObjects : 0)
                    | (Config.ClientsCanDestroyObjects ? ConnectionPermissions.DestroyObjects : 0),
            };
        }
        // A player that did not prove the password (it came in with an invite code) cannot be a successor: that would
        // hand it the password verifier (see SendTakeoverVerifier). The port is the client's own claim.
        if (!reconnect && !knowsPassword)
            migrationPort = 0;
        connection.PeerId = peerId;
        connection.Info.Name = name;
        connection.Info.MigrationPort = migrationPort;
        // Clients need each other's address to reach a successor if this host disappears, but publishing it reveals
        // the player's IP to everyone: only when the lobby opted in, and only for peers that can become host.
        connection.Info.Address = CanHandoffHost() && Config.ShareAddressesForHostMigration && migrationPort > 0 ? SuccessorAddress(connection) : "";
        connection.Info.UserData = userData;
        connection.Info.State = ConnectionState.Connecting;
        connection.Info.IsHost = false;
        // A fresh secret on every Welcome; only its hash is published.
        connection.ReconnectToken = RandomNumberGenerator.GetBytes(16);
        connection.Info.ReconnectTokenHash = SHA256.HashData(connection.ReconnectToken);

        if (!reconnect)
        {
            string reason = "Connection refused";
            foreach (var listener in World.FindAll<INetworkListener>().ToList())
            {
                bool accepted = true;
                try
                {
                    accepted = listener.AcceptConnection(connection, ref reason);
                }
                catch (Exception e)
                {
                    World.Log($"INetworkListener.AcceptConnection threw: {e}", true);
                }
                if (!accepted)
                {
                    RejectPeer(peerId, reason);
                    return;
                }
            }
        }

        // An invite code lets one player in, once.
        if (usedToken)
            Access.ConsumeToken(inviteToken);

        _byPeer[peerId] = connection;
        AddConnection(connection);
        PublishConnection(connection);
        if (reconnect)
            _reconnected.Add(connection.Id);
        else
            NotifyListeners(l => l.OnConnected(connection));

        SendWelcome(connection);
        PublishLobbyInfo();
    }

    private readonly HashSet<Guid> _reconnected = new();

    internal int PlayerCount() => _connectionList.Count(c => !(c == LocalConnection && IsDedicatedServer));

    private void RejectPeer(int peerId, string reason)
    {
        var w = Begin(MsgType.Reject);
        w.WriteString(reason);
        _transport?.Send(peerId, w.Span, NetFlags.Reliable);
        _transport?.DisconnectPeer(peerId);
    }

    private void SendWelcome(Connection connection)
    {
        var w = Begin(MsgType.Welcome);
        w.WriteGuid(connection.Id);
        w.WriteGuid(LocalConnection.Id);
        w.WriteString(World.CurrentScenePath);
        w.WriteDouble(World.Now);
        w.WriteBytes(connection.ReconnectToken ?? Array.Empty<byte>());
        SendTo(connection, w, NetFlags.Reliable);
        connection.ReconnectToken = null;
        _welcomed.Add(connection.Id);
        SendTakeoverVerifier(connection);

        PublishMounts();
        foreach (var table in _tables.Values)
        {
            w = Begin(MsgType.TableFull);
            table.WriteFull(w);
            SendTo(connection, w, NetFlags.Reliable);
        }
        // The client installs network files and server packages now, then loads the scene, then reads the objects.
        SendTo(connection, Begin(MsgType.TablesEnd), NetFlags.Reliable);

        foreach (var networkObject in _objects.Values.ToList())
        {
            if (!networkObject.Registered)
                continue;
            CaptureAuthored(networkObject);
            // One answer for both: what the joiner is told and what the host sends it (s&box c6ee240c).
            bool culled = !IsVisibleTo(networkObject, connection);
            w = Begin(MsgType.ObjectCreate);
            WriteCreate(w, networkObject, includeCulled: culled);
            SendTo(connection, w, NetFlags.Reliable);
            if (culled)
                networkObject.CulledFor.Add(connection.Id);
            else
                networkObject.CulledFor.Remove(connection.Id);
        }
        SendTo(connection, Begin(MsgType.SnapshotEnd), NetFlags.Reliable);
    }

    private void OnReady(Connection connection)
    {
        if (connection.Info.State == ConnectionState.Connected)
            return;
        connection.Info.State = ConnectionState.Connected;
        PublishConnection(connection);
        if (_reconnected.Remove(connection.Id))
            return;
        _activated.Add(connection.Id);
        NotifyListeners(l => l.OnActive(connection));
        Chat.AnnounceJoined(connection);
    }

    // ---------------------------------------------------------------- handshake (client)

    private Guid _reconnectAs;
    /// <summary>The secret the current host gave this client; presented to a new host after a migration.</summary>
    private byte[]? _reconnectToken;

    private bool IsValidReconnect(Guid previousId, byte[] token)
    {
        if (previousId == Guid.Empty || token.Length == 0 || !_expectedReconnects.ContainsKey(previousId))
            return false;
        if (FindConnection(previousId) is not { } connection || connection.Info.ReconnectTokenHash.Length != 32)
            return false;
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(token), connection.Info.ReconnectTokenHash);
    }
    private bool _resyncing;

    private void OnWelcome(NetReader r)
    {
        Guid yourId = r.ReadGuid();
        Guid hostId = r.ReadGuid();
        string scenePath = r.ReadString() ?? "";
        r.ReadDouble();
        _reconnectToken = r.ReadBytes();

        _resyncing = _migration == MigrationPhase.Reconnecting;
        _lastHostPacket = World.Now;
        if (LocalConnection.Id != yourId)
        {
            _connections.Remove(LocalConnection.Id);
            _connectionList.Remove(LocalConnection);
            LocalConnection.Id = yourId;
        }
        AddConnection(LocalConnection);
        if (string.IsNullOrEmpty(LocalConnection.Info.Name)) LocalConnection.Info.Name = Networking.LocalName;
        var host = FindConnection(hostId);
        if (host == null)
        {
            host = HostConnection != null && HostConnection.Id == Guid.Empty ? HostConnection : new Connection(this, hostId);
            host.Id = hostId;
            AddConnection(host);
        }
        host.PeerId = 1;
        HostConnection = host;
        if (_previousHostForResync != null && _previousHostForResync != host)
            RemoveConnection(_previousHostForResync);
        Phase = ClientPhase.AwaitingSnapshot;
        _snapshotSeen.Clear();
        // Requests made to a previous host are void; the content check after the tables asks this one again.
        _downloads.Clear();
        _downloadTotal = _downloadDone = 0;
        _pendingScenePath = _resyncing ? null : scenePath;
    }

    private Guid _pendingHostId;

    private void ReadTableFull(NetReader r)
    {
        string name = r.ReadString() ?? "";
        uint count = r.ReadVarUInt();
        var entries = new List<KeyValuePair<string, byte[]>>((int)Math.Min(count, 4096));
        for (uint i = 0; i < count; i++)
            entries.Add(new(r.ReadString() ?? "", r.ReadBytes() ?? Array.Empty<byte>()));
        GetTable(name).ApplyFull(entries);
    }

    private readonly HashSet<Guid> _snapshotSeen = new();

    private void OnSnapshotEnd()
    {
        // Scene objects the host no longer has, and (after a host change) objects the new host doesn't know.
        foreach (var networkObject in _objects.Values.ToList())
        {
            if (_snapshotSeen.Contains(networkObject.Id))
                continue;
            if (networkObject.IsSceneObject || _resyncing)
                DestroyLocal(networkObject);
        }
        if (!_resyncing)
        {
            foreach (var (root, _) in World.GetSceneNetworkObjects().ToList())
                if (!_byRoot.ContainsKey(root))
                    World.Destroy(root);
        }
        Phase = ClientPhase.Active;
        LocalConnection.Info.State = ConnectionState.Connected;
        SendToHost(Begin(MsgType.Ready), NetFlags.Reliable);
        ResendPendingInvites();

        if (_resyncing)
        {
            _resyncing = false;
            var previous = _previousHostForResync ?? new Connection(this, Guid.Empty);
            _previousHostForResync = null;
            _migration = MigrationPhase.None;
            _lossCandidates = null;
            NotifyListeners(l => l.OnHostChanged(previous, HostConnection!));
            return;
        }
        foreach (var startup in World.FindAll<ISceneStartup>().ToList())
            Safe(() => startup.OnClientInitialize());
        Networking.RaiseConnected();
    }

    // ---------------------------------------------------------------- listeners

    internal void NotifyListeners(Action<INetworkListener> call)
    {
        foreach (var listener in World.FindAll<INetworkListener>().ToList())
            Safe(() => call(listener));
    }

    private void Safe(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            World.Log(e.ToString(), false);
        }
    }

    internal static Guid DeterministicId(string scope, string path)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(scope + "\n" + path));
        return new Guid(hash);
    }
}
