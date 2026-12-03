using Godot;

namespace Iron.Networking.Godot;

// Minimal ENet session bootstrap: host a listen server or join one. Returns
// the engine Error so callers can surface diagnostics; the peer is installed
// as the tree's multiplayer peer on success.
public static class IronSession
{
    public static Error Host(SceneTree tree, int port, int maxClients = 32)
    {
        var peer = new ENetMultiplayerPeer();
        var error = peer.CreateServer(port, maxClients);
        if (error != Error.Ok)
            return error;
        tree.Root.GetMultiplayer().MultiplayerPeer = peer;
        return Error.Ok;
    }

    public static Error Join(SceneTree tree, string address, int port)
    {
        var peer = new ENetMultiplayerPeer();
        var error = peer.CreateClient(address, port);
        if (error != Error.Ok)
            return error;
        tree.Root.GetMultiplayer().MultiplayerPeer = peer;
        return Error.Ok;
    }
}
