namespace Iron.Networking;

/// <summary>
/// Observed multiplayer session state. The engine binding (Phase 6) feeds this from Godot's MultiplayerAPI:
/// HasPeer mirrors HasMultiplayerPeer, RemotePeerCount mirrors GetPeerIds excluding the local id, and
/// ReplicationInFlight mirrors whether synchronizer/spawner traffic is being emitted this tick. Tests feed
/// fakes.
/// </summary>
public interface INetworkSessionState
{
    /// <summary>Whether a multiplayer peer is installed.</summary>
    public bool HasPeer { get; }
    /// <summary>Number of connected remote peers.</summary>
    public int RemotePeerCount { get; }
    /// <summary>Whether replication traffic is being emitted this tick.</summary>
    public bool ReplicationInFlight { get; }
}

/// <summary>
/// A session that can pause its replication for a hot reload. Iron's own network session implements it; the reload
/// participant (<see cref="NetworkQuiesceParticipant"/>) drives it.
/// </summary>
public interface INetworkDrain
{
    /// <summary>
    /// Stop sending replication (delta snapshots and user commands) until the returned scope is disposed. Incoming
    /// packets are still processed and acknowledged. A drain nobody polls through <see cref="IsDrained"/> for a while
    /// ends by itself, so an abandoned reload cannot freeze the session.
    /// </summary>
    public IDisposable BeginDrain();

    /// <summary>
    /// Whether replication sent before the drain began has been acknowledged, or the drain has waited long enough that
    /// anything still unacknowledged will simply be sent again afterwards.
    /// </summary>
    public bool IsDrained { get; }
}
