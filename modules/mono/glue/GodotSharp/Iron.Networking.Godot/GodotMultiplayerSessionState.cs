using Godot;
using Iron.Networking;

namespace Iron.Networking.Godot;

// Live INetworkSessionState fed by a MultiplayerApi. RemotePeerCount
// excludes the local peer; ReplicationInFlight is conservatively true while
// any remote peer is connected (the Phase 6 drain refines this with the
// quiesce latch once emission can be suspended mid-session).
public sealed class GodotMultiplayerSessionState(MultiplayerApi multiplayer) : INetworkSessionState
{
    private readonly MultiplayerApi _multiplayer = multiplayer;

    public bool HasPeer => _multiplayer.HasMultiplayerPeer();

    public int RemotePeerCount
    {
        get
        {
            if (!HasPeer) return 0;
            int self = _multiplayer.GetUniqueId();
            int remotes = 0;
            foreach (int id in _multiplayer.GetPeers())
                if (id != self) remotes++;
            return remotes;
        }
    }

    public bool ReplicationInFlight => RemotePeerCount > 0;
}
