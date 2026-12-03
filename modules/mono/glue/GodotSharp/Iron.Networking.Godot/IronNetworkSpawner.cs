using Godot;
using Iron.Networking;

namespace Iron.Networking.Godot;

// Server-authoritative spawner, s&box spawn-style: the server instantiates a
// scene, stamps the stable NetworkId, and every peer reproduces the identical
// node path under this spawner's SpawnRoot, so the existing node-scoped delta
// RPCs keep routing with no extra identity on the wire. Spawn and despawn use
// reliable RPCs; late joiners receive the full spawn table when they connect.
public partial class IronNetworkSpawner : Node
{
    private readonly SpawnTable _table = new();
    private Node? _root;
    private bool _ready;

    public int SpawnedCount => _table.Count;

    public override void _Ready()
    {
        if (_ready)
            return;
        _ready = true;
        _root = new Node { Name = "SpawnRoot" };
        AddChild(_root);
        GetMultiplayer().PeerConnected += OnPeerConnected;
    }

    public Node? GetSpawned(string networkId)
    {
        var node = _root?.GetNodeOrNull(networkId);
        return node != null && IsInstanceValid(node) ? node : null;
    }

    public Node? Spawn(PackedScene scene, string? networkId = null, Action<Node>? setup = null)
    {
        if (!GetMultiplayer().IsServer() || scene == null)
            return null;
        // A held quiesce lease means a reload generation is swapping: refuse
        // to mutate replicated state rather than interleave with the swap.
        // Incoming spawn traffic still applies; only emission suspends.
        if (IronNetworkObject.EmissionGate?.IsQuiesced == true)
        {
            GD.PushWarning("IronNetworkSpawner: Spawn refused while the network is quiesced for reload.");
            return null;
        }
        string id = string.IsNullOrEmpty(networkId) ? Guid.NewGuid().ToString() : networkId;
        if (_table.Contains(id))
            return GetSpawned(id);
        if (_root == null)
        {
            GD.PushWarning("IronNetworkSpawner: Spawn refused before the spawner enters the scene tree.");
            return null;
        }
        Node instance = scene.Instantiate();
        Attach(id, instance);
        if (FindNetworkObject(instance) == null)
            GD.PushWarning("IronNetworkSpawner: spawned scene has no IronNetworkObject; nothing will replicate on this path.");
        setup?.Invoke(instance);
        byte[] initial = FindNetworkObject(instance)?.CaptureSnapshot() ?? Array.Empty<byte>();
        _table.TryAdd(id, scene.ResourcePath);
        Rpc(new StringName(nameof(ReceiveSpawn)), scene.ResourcePath, id, initial);
        return GetSpawned(id);
    }

    public void Despawn(string networkId)
    {
        if (!GetMultiplayer().IsServer())
            return;
        if (IronNetworkObject.EmissionGate?.IsQuiesced == true)
        {
            GD.PushWarning("IronNetworkSpawner: Despawn refused while the network is quiesced for reload.");
            return;
        }
        Remove(networkId);
        Rpc(new StringName(nameof(ReceiveDespawn)), networkId);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveSpawn(string scenePath, string networkId, byte[] initialState)
    {
        if (!_table.TryAdd(networkId, scenePath))
            return;
        var scene = GD.Load<PackedScene>(scenePath);
        if (scene == null)
        {
            _table.Remove(networkId);
            return;
        }
        Node instance = scene.Instantiate();
        Attach(networkId, instance);
        FindNetworkObject(instance)?.ApplyInitialState(initialState);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveDespawn(string networkId) => Remove(networkId);

    private void OnPeerConnected(long id)
    {
        if (!GetMultiplayer().IsServer())
            return;
        foreach (var (networkId, scenePath) in _table.Snapshot())
            RpcId(id, new StringName(nameof(ReceiveSpawn)), scenePath, networkId, Array.Empty<byte>());
    }

    private void Attach(string networkId, Node instance)
    {
        var networkObject = FindNetworkObject(instance);
        if (networkObject != null)
            networkObject.NetworkId = networkId;
        instance.Name = networkId;
        _root?.AddChild(instance);
    }

    private void Remove(string networkId)
    {
        _table.Remove(networkId);
        GetSpawned(networkId)?.QueueFree();
    }

    private static IronNetworkObject? FindNetworkObject(Node node)
    {
        if (node is IronNetworkObject self)
            return self;
        foreach (var child in node.GetChildren())
        {
            var found = FindNetworkObject(child);
            if (found != null)
                return found;
        }
        return null;
    }
}
