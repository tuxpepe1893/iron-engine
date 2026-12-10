// Iron Engine extension of the host migration ported from s&box (NetworkSystem.HostMigration.cs), which only migrates
// when the host leaves gracefully. Here the session also survives a host that crashes or drops off the network:
// the host sends heartbeats, clients notice silence (or a dropped transport), every remaining client elects the same
// successor from the replicated connection table, and the successor rebuilds the session from its own copy of the
// scene while everyone else reconnects to it with their old connection id.

namespace Iron.Networking;

internal sealed partial class NetworkSystem
{
    /// <summary>Seconds between host heartbeats; any packet from the host also counts as a sign of life.</summary>
    internal const double HeartbeatInterval = 0.5;

    private double _lastHostPacket;
    private double _nextHeartbeat;
    private List<Guid>? _lossCandidates;
    private int _lossCandidateIndex;
    private double _candidateStarted;

    /// <summary>The port this machine announces for host migration; negative uses <see cref="Networking.HostMigrationPort"/>.</summary>
    internal int LocalMigrationPort { get; set; } = -1;

    private int AnnouncedMigrationPort =>
        LocalMigrationPort >= 0 ? LocalMigrationPort : Networking.HostMigrationPort > 0 ? Networking.HostMigrationPort : TargetPort(ClientTarget);

    /// <summary>Whether this client is recovering from a host that went away without handing the session over.</summary>
    internal bool IsRecoveringFromHostLoss => _lossCandidates != null;

    /// <summary>How long a client keeps trying one elected successor before moving to the next.</summary>
    private static double CandidateWindow => Math.Max(5.0, Networking.HostTimeout);

    internal INetTransport? Transport => (_transport as MeteredTransport)?.Inner ?? _transport;

    private void SendHeartbeats(double now)
    {
        if (now < _nextHeartbeat || _transport == null)
            return;
        _nextHeartbeat = now + HeartbeatInterval;
        if (_welcomed.Count > 0)
            Broadcast(Begin(MsgType.Heartbeat), NetFlags.Unreliable, Guid.Empty, includeConnecting: true);
    }

    private void CheckHostTimeout(double now)
    {
        double timeout = Networking.HostTimeout;
        if (timeout <= 0 || IsHost || _transport == null || Phase != ClientPhase.Active || _migration != MigrationPhase.None)
            return;
        if (now - _lastHostPacket <= timeout)
            return;
        World.Log($"No word from the host for {now - _lastHostPacket:F1} s", true);
        if (!TryMigrateAfterHostLoss())
            Shutdown("The host timed out");
    }

    /// <summary>
    /// The host is gone without a handoff. Elect the successor every client agrees on (earliest joined, fully
    /// connected, able to listen) and either become host or reconnect to it. Returns false when the session cannot
    /// continue.
    /// </summary>
    private bool TryMigrateAfterHostLoss()
    {
        if (IsHost || Phase != ClientPhase.Active || HostConnection == null || _kickReason != null)
            return false;
        if (GetTable(LobbyTable).GetString("$migration") != "1" || GetTable(LobbyTable).GetString("$loss_migration") != "1")
            return false;
        var lost = HostConnection;
        var candidates = _connectionList
            .Where(c => c != lost && c.Info.State == ConnectionState.Connected && c.MigrationPort > 0
                && (c == LocalConnection || !string.IsNullOrEmpty(c.Info.Address)))
            .OrderBy(c => c.Info.JoinOrder)
            .ThenBy(c => c.Info.ConnectionTimeMs)
            .ThenBy(c => c.Id)
            .Select(c => c.Id)
            .ToList();
        if (!candidates.Contains(LocalConnection.Id))
            return false;
        World.Log($"Lost the host {lost}; successors in order: {string.Join(", ", candidates.Select(id => FindConnection(id)?.ToString() ?? id.ToString()))}", true);
        _lossCandidates = candidates;
        _handoffMade = null;
        _handoffDestroyed = null;
        _lossCandidateIndex = 0;
        _previousHostForResync = lost;
        StartLossCandidate();
        return true;
    }

    private void StartLossCandidate()
    {
        var candidates = _lossCandidates!;
        double now = World.Now;
        _candidateStarted = now;
        _migrationStarted = now;
        var id = candidates[_lossCandidateIndex];
        if (id == LocalConnection.Id)
        {
            BeginHostAfterLoss();
            return;
        }
        var candidate = FindConnection(id)!;
        _pendingHostId = id;
        _migrationTarget = FormatTarget(candidate.Info.Address, candidate.MigrationPort);
        StartReconnect();
    }

    /// <summary>The current successor did not answer in time: try the next one.</summary>
    private void NextLossCandidate()
    {
        if (_lossCandidates == null || ++_lossCandidateIndex >= _lossCandidates.Count)
        {
            _migration = MigrationPhase.None;
            Shutdown("Could not reach a new host");
            return;
        }
        World.Log($"Successor {_pendingHostId} did not answer; trying the next one", true);
        StartLossCandidate();
    }

    /// <summary>Open a listen server with the lobby's settings; the scene we have is the session's state.</summary>
    private void BeginHostAfterLoss()
    {
        var lobby = GetTable(LobbyTable);
        int Int(string key, int fallback) => int.TryParse(lobby.GetString(key), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;
        var permissions = (ConnectionPermissions)Int("$permissions", (int)ConnectionPermissions.All);
        bool webSocket = ClientTarget?.StartsWith("ws", StringComparison.Ordinal) ?? false;
        var config = new LobbyConfig
        {
            Name = lobby.GetString("$name", Config.Name),
            MaxPlayers = Int("$max_players", Config.MaxPlayers),
            Privacy = (LobbyPrivacy)Int("$privacy", (int)LobbyPrivacy.Public),
            Password = "",
            Transport = (NetworkTransportKind)Int("$transport", (int)(webSocket ? NetworkTransportKind.WebSocket : NetworkTransportKind.ENet)),
            ClientsCanSpawnObjects = (permissions & ConnectionPermissions.SpawnObjects) != 0,
            ClientsCanRefreshObjects = (permissions & ConnectionPermissions.RefreshObjects) != 0,
            ClientsCanDestroyObjects = (permissions & ConnectionPermissions.DestroyObjects) != 0,
            ShareAddressesForHostMigration = lobby.GetString("$loss_migration") == "1",
            ClientsCanInvite = lobby.GetString("$client_invites") != "0",
            Game = lobby.GetString("$game"),
            Port = LocalConnection.MigrationPort,
        };
        AddLobbyData(config);
        // A lost host could not hand over its invite codes. Keep its privacy and password; the players who were in the
        // game come back with their reconnect secrets.
        var access = new JoinAccess();
        access.Load(config.Privacy, "");
        if (lobby.GetString("$password") == "1")
        {
            // This player may have got in without the password (with an invite code), so the verifier the lost host gave
            // it checks joiners. Without a usable one, nobody new gets in without an invite.
            string verifier = _takeoverVerifier;
            if (Networking.Password.Length > 0 && JoinAccess.MatchesVerifier(verifier, Networking.Password))
                access.Password = Networking.Password;
            else if (!access.LoadVerifier(verifier))
                access.Privacy = LobbyPrivacy.Private;
            config.Password = access.Password;
            config.Privacy = access.Privacy;
        }
        _handoff = new HandoffState { Config = config, Snapshot = null, ObjectCount = 0, Access = access };
        _migration = MigrationPhase.BecomingHost;
        _nextReconnectAttempt = World.Now;
        TryOpenSuccessorServer(World.Now);
    }

    /// <summary>The transport to the host closed. Returns whether the session carries on through migration.</summary>
    private bool OnHostTransportLost()
    {
        if (_migration == MigrationPhase.WaitingForHandoff)
        {
            // We were named successor, but the host went away before the handoff arrived. Everyone else already
            // has our address from HostLeaving.
            TakeOverWithoutHandoff();
            return true;
        }
        return _migration == MigrationPhase.None && TryMigrateAfterHostLoss();
    }

    /// <summary>The named successor never got the handoff: become host with the scene as we have it.</summary>
    private void TakeOverWithoutHandoff()
    {
        _migration = MigrationPhase.None;
        _kickReason = null;
        _lossCandidates = null;
        // No handoff will come: stop tracking what we make or destroy against it.
        _handoffMade = null;
        _handoffDestroyed = null;
        _previousHostForResync ??= HostConnection;
        _migrationStarted = World.Now;
        BeginHostAfterLoss();
    }
}
