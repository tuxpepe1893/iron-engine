namespace Iron.Networking;

/// <summary>
/// Receives events from an <see cref="INetTransport"/>.
/// </summary>
public interface INetTransportListener
{
    /// <summary>Server side: a peer connected.</summary>
    void OnPeerConnected(int peerId);

    /// <summary>Server side: a peer disconnected.</summary>
    void OnPeerDisconnected(int peerId);

    /// <summary>A packet arrived from <paramref name="peerId"/> (1 is the server).</summary>
    void OnPacket(int peerId, byte[] data);

    /// <summary>Client side: the connection to the server is established.</summary>
    void OnConnectedToServer();

    /// <summary>Client side: the connection attempt failed.</summary>
    void OnConnectionFailed();

    /// <summary>Client side: the server closed the connection or went away.</summary>
    void OnServerDisconnected();
}

/// <summary>
/// A star-topology packet transport: one server (peer 1) and any number of clients. The Godot implementation runs
/// on <c>MultiplayerApi</c>/<c>MultiplayerPeer</c> (ENet, WebSocket or WebRTC); tests use <see cref="LoopbackTransport"/>.
/// </summary>
public interface INetTransport
{
    /// <summary>Whether this end is the server.</summary>
    bool IsServer { get; }

    /// <summary>The listener events are delivered to during <see cref="Poll"/> (or whenever the engine pumps the peer).</summary>
    INetTransportListener? Listener { get; set; }

    /// <summary>Send <paramref name="data"/> to <paramref name="peerId"/>.</summary>
    void Send(int peerId, ReadOnlySpan<byte> data, NetFlags flags);

    /// <summary>Pump the transport and deliver events.</summary>
    void Poll();

    /// <summary>Server side: disconnect a peer after queued reliable messages are delivered.</summary>
    void DisconnectPeer(int peerId);

    /// <summary>Close the transport. No events are delivered afterwards.</summary>
    void Close();

    /// <summary>The address of a peer, if known.</summary>
    string GetAddress(int peerId);

    /// <summary>Round-trip time to a peer in seconds, if known.</summary>
    float GetLatency(int peerId);
}

/// <summary>
/// Creates transports for lobbies, joins and host migration.
/// </summary>
public interface INetTransportFactory
{
    /// <summary>Listen for clients.</summary>
    INetTransport CreateServer(NetworkTransportKind kind, int port, int maxClients);

    /// <summary>
    /// Connect to a server. <paramref name="target"/> is <c>host:port</c> (ENet), a <c>ws://</c>/<c>wss://</c> URL
    /// (WebSocket) or a <c>webrtc://</c>/<c>webrtcs://</c> URL (WebRTC, signaling on that host and port).
    /// </summary>
    INetTransport CreateClient(string target);
}

/// <summary>
/// Opaque handle to a networked object root in the engine's scene (a Godot node, or a test object).
/// </summary>
public readonly record struct NetworkComponent(int Id, object Instance);

/// <summary>
/// Everything the network system needs from the engine's scene: finding, spawning and destroying objects,
/// enumerating their components and reading the clock. The Godot implementation lives in GodotSharp.
/// </summary>
public interface INetworkWorld
{
    /// <summary>Seconds on a monotonic clock.</summary>
    double Now { get; }

    /// <summary>Whether <paramref name="root"/> still exists.</summary>
    bool IsAlive(object root);

    /// <summary>The components (root included) that carry synchronized members or RPCs, with stable ids.</summary>
    IReadOnlyList<NetworkComponent> GetComponents(object root);

    /// <summary>Every object in the subtree of <paramref name="root"/> (root included, nested network roots excluded).</summary>
    IEnumerable<object> GetDescendants(object root);

    /// <summary>Find the networked root that <paramref name="component"/> belongs to, using <paramref name="isRoot"/>.</summary>
    object? FindRoot(object component, Func<object, bool> isRoot);

    /// <summary>The component id of <paramref name="component"/> inside <paramref name="root"/>.</summary>
    int GetComponentId(object root, object component);

    /// <summary>Synchronized members the engine provides for the root itself (transform), or empty.</summary>
    IReadOnlyList<SyncMemberInfo> GetIntrinsicMembers(object root, NetworkFlags flags);

    /// <summary>How <paramref name="root"/> can be recreated on another machine (scene path or type), or <c>null</c>.</summary>
    string? GetSpawnSource(object root);

    /// <summary>The path of the parent of <paramref name="root"/> as other machines can resolve it.</summary>
    string GetParentPath(object root);

    /// <summary>The scene-unique path of a scene-placed object.</summary>
    string GetScenePath(object root);

    /// <summary>The object's name.</summary>
    string GetName(object root);

    /// <summary>Create an object from a spawn source under a parent path.</summary>
    object? Instantiate(string source, string parentPath, string name);

    /// <summary>
    /// Create an object from a spawn source under the node at <paramref name="relativePath"/> below
    /// <paramref name="parentRoot"/>, the root of another networked object (names and absolute paths can differ
    /// between machines, a networked object is the same everywhere).
    /// </summary>
    object? Instantiate(string source, object parentRoot, string relativePath, string name) => null;

    /// <summary>The parent of <paramref name="node"/>, or <c>null</c>.</summary>
    object? GetParent(object node) => null;

    /// <summary>The path of <paramref name="node"/> relative to its ancestor <paramref name="ancestor"/>.</summary>
    string GetRelativePath(object ancestor, object node) => "";

    /// <summary>
    /// Whether a client may spawn objects from <paramref name="source"/> (checked by the host before it creates and
    /// relays a client's spawn). Engine classes and arbitrary resource paths should be refused.
    /// </summary>
    bool IsSpawnAllowed(string source) => true;

    /// <summary>Find a scene-placed object by <see cref="GetScenePath"/>.</summary>
    object? FindSceneObject(string scenePath);

    /// <summary>Scene-placed objects marked <see cref="NetworkMode.Object"/> or <see cref="NetworkMode.Snapshot"/>.</summary>
    IEnumerable<(object Root, NetworkMode Mode)> GetSceneNetworkObjects();

    /// <summary>Destroy an object.</summary>
    void Destroy(object root);

    /// <summary>Enable or disable an object (start-disabled spawns and culling).</summary>
    void SetEnabled(object root, bool enabled);

    /// <summary>Whether <paramref name="root"/> should be transmitted to <paramref name="connection"/>.</summary>
    bool IsVisibleTo(object root, Connection connection);

    /// <summary>Every object in the scene implementing <typeparamref name="T"/>.</summary>
    IEnumerable<T> FindAll<T>() where T : class;

    /// <summary>Path of the current scene, sent to joining clients.</summary>
    string CurrentScenePath { get; }

    /// <summary>Whether a scene change requested by <see cref="LoadScene"/> is still in progress.</summary>
    bool IsLoadingScene { get; }

    /// <summary>Change to the scene at <paramref name="path"/>.</summary>
    void LoadScene(string path);

    /// <summary>
    /// Whether <paramref name="path"/> is a scene of this game itself (not one mounted from the network). A joining
    /// client only loads the host's scene when it is.
    /// </summary>
    bool SceneExists(string path) => true;

    /// <summary>Report a non-fatal problem.</summary>
    void Log(string message, bool warning);
}
