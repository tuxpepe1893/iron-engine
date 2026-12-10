// Modelled on Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd): LobbyConfig.AutoSwitchToBestHost, which
//   engine/Sandbox.Engine/Systems/Networking/System/LobbyConfig.cs now marks obsolete ("the host only changes when the
//   current host leaves"). Iron keeps the option: the host hands the game to the best-connected peer after a delay.
// Adapted to Iron Engine: a star topology only measures every peer's link to the host, so "best connected" is the peer
// whose link to the host is clearly better than the typical one; the host then leaves through the normal handoff and
// rejoins the game as a client of the new host.

namespace Iron.Networking;

internal sealed partial class NetworkSystem
{
    /// <summary>A peer must score at most this fraction of the median to be called the best connected.</summary>
    internal const double BestHostFraction = 0.5;

    /// <summary>... and by at least this many milliseconds, so that low latencies never trigger a switch.</summary>
    internal const double BestHostMargin = 50;

    private double _nextBestHostCheck;
    /// <summary>
    /// Set on a host that got the game from an automatic switch. Scores only measure links to the current host, so the
    /// old host would look best from here and the game would go back and forth; it stays until this host hands over.
    /// </summary>
    private bool _autoSwitchHeld;
    private Guid _bestHost;
    private double _bestHostSince;

    /// <summary>Round-trip time in milliseconds plus 10 ms per percent of packet loss: lower is better.</summary>
    private double LinkScore(Connection connection)
    {
        var stats = GetStats(connection);
        return stats.Ping + stats.PacketLoss * 1000;
    }

    /// <summary>The eligible peer whose link to this host is clearly better than most, or null.</summary>
    private Connection? FindBestHost()
    {
        var peers = RemoteConnections(includeConnecting: false).Where(c => !c.IsEmpty && GetStats(c).Ping >= 0).ToList();
        if (peers.Count < 2)
            return null;
        var scores = peers.Select(LinkScore).OrderBy(score => score).ToList();
        double median = scores.Count % 2 == 1 ? scores[scores.Count / 2] : (scores[scores.Count / 2 - 1] + scores[scores.Count / 2]) / 2;
        var best = peers.Where(c => c.MigrationPort > 0).MinBy(LinkScore);
        if (best == null)
            return null;
        double score = LinkScore(best);
        return score > 0 && score <= median * BestHostFraction && median - score >= BestHostMargin ? best : null;
    }

    private void PumpBestHost(double now)
    {
        if (!Config.AutoSwitchToBestHost || _autoSwitchHeld || !CanHandoffHost() || _migration != MigrationPhase.None || now < _nextBestHostCheck)
            return;
        _nextBestHostCheck = now + 1;
        var best = FindBestHost();
        if (best == null)
        {
            _bestHost = Guid.Empty;
            return;
        }
        if (best.Id != _bestHost)
        {
            _bestHost = best.Id;
            _bestHostSince = now;
        }
        else if (now - _bestHostSince >= Config.AutoSwitchDelay)
        {
            _bestHost = Guid.Empty;
            BeginHostHandoff(best);
        }
    }

    /// <summary>
    /// After handing the game to <paramref name="successor"/>: stop hosting and reconnect to it as a new player, the way a
    /// client does after a host change. Objects stay where they are and are matched against the new host's snapshot.
    /// </summary>
    private void JoinSuccessorAsClient(Connection successor)
    {
        _stayAsClient = false;
        string target = FormatTarget(SuccessorAddress(successor), successor.MigrationPort);
        var previous = new Connection(this, LocalConnection.Id) { Info = LocalConnection.Info };
        var transport = _transport;
        _transport = null;
        transport?.Close();
        foreach (var connection in _connectionList.Where(c => c != LocalConnection).ToList())
            RemoveConnection(connection);
        _byPeer.Clear();
        _welcomed.Clear();
        _challenges.Clear();
        _expectedReconnects.Clear();
        HostConnection = null;
        IsHost = false;
        LocalConnection.Info.IsHost = false;
        ClientTarget = target;
        _reconnectAs = Guid.Empty;
        _previousHostForResync = previous;
        _migrationTarget = target;
        _migration = MigrationPhase.Reconnecting;
        _migrationStarted = World.Now;
        _reconnectAttempts = 0;
        // The successor opens its listen server a moment after it acknowledged the handoff.
        _nextReconnectAttempt = World.Now + 0.5;
        Phase = ClientPhase.Connecting;
    }
}
