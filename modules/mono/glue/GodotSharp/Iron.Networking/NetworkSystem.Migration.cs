// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/System/NetworkSystem.HostMigration.cs (phases, successor choice,
//   leave announcement + acks, handoff snapshot + ack, becoming host, resync of everyone else)
//   engine/Sandbox.Engine/Scene/Networking/SceneNetworkSystem.cs (ResetForNewHost, OnBecameHost/OnHostChanged)
// Adapted to Iron Engine: s&box's platform sockets let peers reach the successor directly; on a Godot star topology the
// successor opens a new listen server on the port it advertised when it joined, and the others reconnect to it
// with their previous connection id so ownership survives. Unlike s&box, a host that crashes or times out is replaced
// too: see NetworkSystem.HostLoss.cs.
// Synced with s&box 342a97b8: what the successor makes or destroys during a handoff is kept (s&box c199a7bc), and so is
// ownership it changed since the snapshot was taken (aa1b4067). A host that is handing over refuses newcomers
// (29163308, 14ecf7ef) and a join snapshot decides culling once per object (c6ee240c).
// s&box fixes that do not apply to a star topology where every change goes through the host: dd0e73d8 (a peer ahead of
// the host's ownership version: the host's create resets it, see OnObjectCreate), eb291edd (pending collection changes
// are captured before every snapshot, see CaptureAuthored), e4d33aa5 (the delta sequence is one counter per system and
// never resets), 473fb06d (StartHost is synchronous, there is no lobby answer that can arrive during a scene load).

namespace Iron.Networking;

internal sealed partial class NetworkSystem
{
    internal enum MigrationPhase
    {
        None,
        Announcing,
        HandingOff,
        WaitingForHandoff,
        BecomingHost,
        WaitingForNewHost,
        Reconnecting,
    }

    private MigrationPhase _migration;
    private double _migrationStarted;
    private readonly HashSet<Guid> _handoffPendingAcks = new();
    private Connection? _handoffSuccessor;
    private bool _stayAsClient;
    private string? _migrationTarget;
    private Connection? _previousHostForResync;
    private double _nextReconnectAttempt;
    private int _reconnectAttempts;
    private readonly Dictionary<Guid, double> _expectedReconnects = new();
    private TaskCompletionSource? _leaveCompletion;

    internal MigrationPhase Migration => _migration;

    /// <summary>Whether leaving hands the game to another peer.</summary>
    internal bool CanHandoffHost() => IsHost && !Config.DedicatedServer && !Config.DestroyWhenHostLeaves && !Config.Encrypted;

    /// <summary>Earliest fully connected peer that can listen takes over.</summary>
    private Connection? PickSuccessor() => _connectionList
        .Where(c => c != LocalConnection && c.IsActive && c.PeerId > 1 && c.MigrationPort > 0)
        .OrderBy(c => c.Info.JoinOrder)
        .ThenBy(c => c.Info.ConnectionTimeMs)
        .ThenBy(c => c.Id)
        .FirstOrDefault();

    /// <summary>A task that completes when a graceful leave (and any handoff) has finished.</summary>
    internal Task LeaveTask => _leaveCompletion?.Task ?? Task.CompletedTask;

    /// <summary>Hand the game to <paramref name="chosen"/> (see AutoSwitchToBestHost) or, when leaving, to <see cref="PickSuccessor"/>.</summary>
    private bool BeginHostHandoff(Connection? chosen = null)
    {
        if (!IsHost || _transport == null || _migration != MigrationPhase.None)
            return false;
        var peers = RemoteConnections(includeConnecting: true).Where(c => _welcomed.Contains(c.Id)).ToList();
        if (peers.Count == 0)
            return false;
        var successor = chosen ?? (CanHandoffHost() ? PickSuccessor() : null);
        _handoffSuccessor = successor;
        _stayAsClient = chosen != null;
        _migration = MigrationPhase.Announcing;
        _migrationStarted = World.Now;
        _leaveCompletion = new TaskCompletionSource();
        _handoffPendingAcks.Clear();
        foreach (var peer in peers)
            _handoffPendingAcks.Add(peer.Id);
        var w = Begin(MsgType.HostLeaving);
        w.WriteGuid(successor?.Id ?? Guid.Empty);
        w.WriteString(successor != null ? SuccessorAddress(successor) : null);
        w.WriteVarInt(successor?.MigrationPort ?? 0);
        Broadcast(w, NetFlags.Reliable, Guid.Empty, includeConnecting: true);
        return true;
    }

    private string SuccessorAddress(Connection successor)
    {
        string address = GetAddress(successor);
        // IPv4-mapped IPv6 addresses resolve fine for ENet, but strip the mapping for readability.
        return address.StartsWith("::ffff:", StringComparison.Ordinal) ? address[7..] : address;
    }

    private void SendHostHandoff()
    {
        var successor = _handoffSuccessor;
        if (successor == null || successor.PeerId <= 1)
        {
            FinishLeave();
            return;
        }
        _migration = MigrationPhase.HandingOff;
        var w = Begin(MsgType.HostHandoff);
        w.WriteString(Config.Name);
        w.WriteVarInt(Config.MaxPlayers);
        // The join rules: privacy, password and invite codes, so the new host keeps them.
        Access.Write(w);
        w.WriteBool(Config.Hidden);
        w.WriteByte((byte)Config.Transport);
        w.WriteBool(Config.ClientsCanSpawnObjects);
        w.WriteBool(Config.ClientsCanRefreshObjects);
        w.WriteBool(Config.ClientsCanDestroyObjects);
        w.WriteBool(Config.ShareAddressesForHostMigration);
        w.WriteBool(Config.ClientsCanInvite);
        w.WriteBool(Config.AutoSwitchToBestHost);
        w.WriteSingle(Config.AutoSwitchDelay);
        w.WriteString(Config.Game);
        w.WriteBool(_stayAsClient);
        w.WriteVarUInt((uint)_objects.Count);
        foreach (var networkObject in _objects.Values)
        {
            CaptureAuthored(networkObject);
            WriteCreate(w, networkObject, includeCulled: false);
        }
        SendTo(successor, w, NetFlags.Reliable);
    }

    private void OnHostHandoffAck(Connection source)
    {
        if (_migration == MigrationPhase.HandingOff && source == _handoffSuccessor)
            FinishLeave();
    }

    private void FinishLeave()
    {
        var completion = _leaveCompletion;
        _leaveCompletion = null;
        if (_stayAsClient && _handoffSuccessor is { } successor)
            JoinSuccessorAsClient(successor);
        else
        {
            _migration = MigrationPhase.None;
            Shutdown("Left the lobby");
        }
        completion?.TrySetResult();
    }

    private void PumpMigration(double now)
    {
        switch (_migration)
        {
            case MigrationPhase.Announcing:
                if (_handoffPendingAcks.Count == 0 || now - _migrationStarted > 2.0)
                    SendHostHandoff();
                break;
            case MigrationPhase.HandingOff:
                if (now - _migrationStarted > 6.0)
                    FinishLeave();
                break;
            case MigrationPhase.BecomingHost:
                TryOpenSuccessorServer(now);
                break;
            case MigrationPhase.WaitingForHandoff:
                // The leaving host gives up after 2 s of announcing and 6 s of handing off. If it died in between,
                // the others are already on their way to us (they got our address in HostLeaving): take over with
                // our own copy of the scene, as after a lost host.
                if (now - _migrationStarted > 8.5)
                {
                    World.Log("The leaving host never sent the handoff; taking over with our own state", true);
                    TakeOverWithoutHandoff();
                }
                break;
            case MigrationPhase.WaitingForNewHost:
                // The old host closes after the successor acknowledged; if it lingers, go anyway.
                if (now - _migrationStarted > 3.0)
                    StartReconnect();
                break;
            case MigrationPhase.Reconnecting:
                if (_transport == null && now >= _nextReconnectAttempt)
                    RetryReconnect();
                if (_lossCandidates != null)
                {
                    if (now - _candidateStarted > CandidateWindow)
                        NextLossCandidate();
                }
                else if (now - _migrationStarted > 15.0)
                {
                    _migration = MigrationPhase.None;
                    Shutdown("Could not reach the new host");
                }
                break;
        }
    }

    // ---------------------------------------------------------------- clients

    private void OnHostLeaving(NetReader r)
    {
        Guid successorId = r.ReadGuid();
        string? address = r.ReadString();
        int port = r.ReadVarInt();
        SendToHost(Begin(MsgType.HostLeavingAck), NetFlags.Reliable);
        if (successorId == Guid.Empty)
        {
            _kickReason = "The host left";
            return;
        }
        _previousHostForResync = HostConnection;
        _migrationStarted = World.Now;
        if (successorId == LocalConnection.Id)
        {
            _migration = MigrationPhase.WaitingForHandoff;
            // The handoff snapshot is the leaving host's view from before whatever we make or destroy from here on.
            _handoffMade = new HashSet<Guid>();
            _handoffDestroyed = new HashSet<Guid>();
            return;
        }
        _migration = MigrationPhase.WaitingForNewHost;
        _pendingHostId = successorId;
        _migrationTarget = string.IsNullOrEmpty(address) ? null : FormatTarget(address!, port);
        if (_migrationTarget == null)
            _migration = MigrationPhase.None;
    }

    private string FormatTarget(string address, int port)
    {
        string host = address.Contains(':') ? $"[{address}]" : address;
        if (Config.Transport == NetworkTransportKind.WebRTC || (ClientTarget != null && WebRtcSignal.IsWebRtcTarget(ClientTarget)))
            return $"webrtc://{host}:{port}";
        if (Config.Transport == NetworkTransportKind.WebSocket || (ClientTarget?.StartsWith("ws", StringComparison.Ordinal) ?? false))
            return $"ws://{host}:{port}";
        return $"{host}:{port}";
    }

    private void StartReconnect()
    {
        if (_migrationTarget == null)
        {
            _migration = MigrationPhase.None;
            Shutdown("The host left");
            return;
        }
        var old = _transport;
        _transport = null;
        old?.Close();
        _migration = MigrationPhase.Reconnecting;
        // The reconnect deadline counts from here, not from HostLeaving: the successor may need its full handoff
        // timeout before it listens.
        _migrationStarted = World.Now;
        _reconnectAs = LocalConnection.Id;
        _reconnectAttempts = 0;
        _nextReconnectAttempt = World.Now + 0.25;
        Phase = ClientPhase.Connecting;
    }

    private void RetryReconnect()
    {
        var old = _transport;
        _transport = null;
        old?.Close();
        if (_migrationTarget == null)
            return;
        _reconnectAttempts++;
        _nextReconnectAttempt = World.Now + 0.5;
        try
        {
            _transport = _factory.CreateClient(_migrationTarget);
            _transport.Listener = this;
        }
        catch (Exception e)
        {
            World.Log($"Reconnect to new host failed: {e.Message}", true);
            _transport = null;
        }
    }

    // ---------------------------------------------------------------- successor

    private HandoffState? _handoff;

    /// <summary>Objects made and destroyed here since the leaving host announced us as its successor, null when not tracking.</summary>
    private HashSet<Guid>? _handoffMade;
    private HashSet<Guid>? _handoffDestroyed;
    private bool _applyingHandoff;

    private sealed class HandoffState
    {
        public required LobbyConfig Config;
        /// <summary>The leaving host's objects, or null when the host was lost and our own scene is the state.</summary>
        public required byte[]? Snapshot;
        public required int ObjectCount;
        public required JoinAccess Access;
    }

    private void OnHostHandoff(NetReader r)
    {
        string name = r.ReadString() ?? "";
        int maxPlayers = r.ReadVarInt();
        var access = new JoinAccess();
        access.Read(r);
        var config = new LobbyConfig
        {
            Name = name,
            MaxPlayers = maxPlayers,
            Privacy = access.Privacy,
            Password = access.Password,
            Hidden = r.ReadBool(),
            Transport = (NetworkTransportKind)r.ReadByte(),
            ClientsCanSpawnObjects = r.ReadBool(),
            ClientsCanRefreshObjects = r.ReadBool(),
            ClientsCanDestroyObjects = r.ReadBool(),
            ShareAddressesForHostMigration = r.ReadBool(),
            ClientsCanInvite = r.ReadBool(),
            AutoSwitchToBestHost = r.ReadBool(),
            AutoSwitchDelay = r.ReadSingle(),
            Game = r.ReadString() ?? "",
        };
        config.Port = LocalConnection.MigrationPort > 0 ? LocalConnection.MigrationPort : (Networking.HostMigrationPort > 0 ? Networking.HostMigrationPort : TargetPort(ClientTarget));
        AddLobbyData(config);
        _autoSwitchHeld = r.ReadBool();
        int objectCount = (int)r.ReadVarUInt();
        var snapshot = r.ReadRaw(r.Remaining).ToArray();
        _handoff = new HandoffState { Config = config, Snapshot = snapshot, ObjectCount = objectCount, Access = access };
        SendToHost(Begin(MsgType.HostHandoffAck), NetFlags.Reliable);
        _migration = MigrationPhase.BecomingHost;
        _migrationStarted = World.Now;
        _nextReconnectAttempt = World.Now + 0.1;
    }

    /// <summary>
    /// The game's lobby data (<see cref="LobbyConfig.Data"/> and <see cref="Networking.SetData"/>) lives in the replicated
    /// lobby table, so a successor rebuilds <paramref name="config"/>'s from it: its LAN reply and directory entry list it.
    /// </summary>
    private void AddLobbyData(LobbyConfig config)
    {
        foreach (var (key, value) in GetTable(LobbyTable).Entries)
            if (!key.StartsWith('$'))
                config.Data[key] = System.Text.Encoding.UTF8.GetString(value);
    }

    private void TryOpenSuccessorServer(double now)
    {
        if (_handoff == null || now < _nextReconnectAttempt)
            return;
        // Let the ack reach the old host before dropping the connection to it.
        var old = _transport;
        if (old != null && !old.IsServer)
        {
            _transport = null;
            old.Close();
        }
        try
        {
            _transport = _factory.CreateServer(_handoff.Config.Transport, _handoff.Config.Port, Math.Max(1, _handoff.Config.MaxPlayers - 1));
            _transport.Listener = this;
        }
        catch (Exception e)
        {
            _transport = null;
            if (now - _migrationStarted > 5.0)
            {
                World.Log($"Could not open the migrated lobby: {e.Message}", false);
                _migration = MigrationPhase.None;
                Shutdown("Host migration failed");
                return;
            }
            _nextReconnectAttempt = now + 0.25;
            return;
        }
        BecomeHost();
    }

    private void BecomeHost()
    {
        var handoff = _handoff!;
        _handoff = null;
        var previousHost = _previousHostForResync ?? HostConnection ?? new Connection(this, Guid.Empty);
        _previousHostForResync = null;
        Config = handoff.Config;
        _migration = MigrationPhase.None;
        _welcomed.Clear();
        _byPeer.Clear();
        _sentPackets.Clear();
        _clocks.Clear();

        if (previousHost != LocalConnection)
            RemoveConnection(previousHost);

        // Our own config is the one we joined with - the game's join rules come from the old host. Our own invite
        // codes the old host never confirmed are kept too.
        Access.CopyFrom(handoff.Access);
        ResendPendingInvites();
        BecomeHostCore(LocalConnection.Id);
        AdoptContentRequirements();

        // Everyone else is expected back with their old id. After a lost host they may first have tried a successor
        // ahead of us, so wait for that too.
        bool lost = handoff.Snapshot == null;
        double deadline = World.Now + (lost ? CandidateWindow + 10.0 : 10.0);
        _lossCandidates = null;
        foreach (var connection in _connectionList.ToList())
        {
            if (connection == LocalConnection)
                continue;
            connection.PeerId = 0;
            connection.Info.State = ConnectionState.Connecting;
            _expectedReconnects[connection.Id] = deadline;
        }

        // The leaving host's final word on every object. A lost host said nothing: our copy of the scene stands.
        if (handoff.Snapshot is { } snapshot)
        {
            var seen = new HashSet<Guid>();
            var reader = new NetReader(snapshot);
            var hostSource = previousHost;
            for (int i = 0; i < handoff.ObjectCount; i++)
            {
                int before = reader.Position;
                var id = new NetReader(snapshot, before, 16).ReadGuid();
                seen.Add(id);
                Phase = ClientPhase.Active;
                ApplyHandoffCreate(reader, hostSource);
            }
            // What the snapshot lacks is gone, except what we made after it was taken.
            foreach (var networkObject in _objects.Values.ToList())
                if (!seen.Contains(networkObject.Id) && _handoffMade?.Contains(networkObject.Id) != true)
                    DestroyLocal(networkObject);
        }
        _handoffMade = null;
        _handoffDestroyed = null;

        foreach (var networkObject in _objects.Values)
        {
            networkObject.Local.ClearConnections();
            networkObject.SentTo.Clear();
            networkObject.Remote.Clear();
            networkObject.CulledFor.Clear();
            CaptureAll(networkObject);
        }

        var connections = GetTable(ConnectionsTable);
        connections.Remove(previousHost.Id.ToString());
        foreach (var connection in _connectionList)
            PublishConnection(connection);
        PublishLobbyInfo();

        NotifyListeners(l => l.OnBecameHost(previousHost));
        NotifyListeners(l => l.OnDisconnected(previousHost));
        DoOrphanedActions(previousHost.Id);
    }

    private void ApplyHandoffCreate(NetReader r, Connection source)
    {
        // Same layout as ObjectCreate; trusted, and objects we own keep our values.
        bool wasHost = IsHost;
        IsHost = false;
        _applyingHandoff = true;
        try
        {
            OnObjectCreate(r, source);
        }
        finally
        {
            IsHost = wasHost;
            _applyingHandoff = false;
        }
    }

    private void ExpireMigrationReconnects(double now)
    {
        if (_expectedReconnects.Count == 0)
            return;
        foreach (var (id, deadline) in _expectedReconnects.ToList())
        {
            if (now < deadline)
                continue;
            _expectedReconnects.Remove(id);
            if (FindConnection(id) is { } connection && connection.PeerId <= 1)
                ConnectionLeft(connection);
        }
    }
}
