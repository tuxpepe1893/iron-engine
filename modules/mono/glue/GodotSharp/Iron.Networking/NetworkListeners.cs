// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Scene/Components/Markers/INetworkListener.cs, INetworkSpawn.cs, INetworkSnapshot.cs
//   engine/Sandbox.Engine/Scene/Events/ISceneStartup.cs
// Adapted to Iron Engine: implemented by Godot nodes in the current scene instead of components; snapshot data
// uses NetWriter/NetReader instead of ByteStream.

namespace Iron.Networking;

/// <summary>
/// A node implementing this interface reacts to network session events. Connection events are raised on the host.
/// </summary>
public interface INetworkListener
{
    /// <summary>
    /// Called on the host to decide whether to accept a connection. If any listener returns <c>false</c> the
    /// connection is denied with <paramref name="reason"/>.
    /// </summary>
    public bool AcceptConnection(Connection channel, ref string reason) => true;

    /// <summary>Called on the host when someone starts joining.</summary>
    public void OnConnected(Connection channel) { }

    /// <summary>Called on the host when someone leaves.</summary>
    public void OnDisconnected(Connection channel) { }

    /// <summary>Called on the host when someone has loaded the snapshot and entered the game.</summary>
    public void OnActive(Connection channel) { }

    /// <summary>
    /// The host left (or was lost) and this machine is the new host. After a graceful leave the scene holds the old
    /// host's final state; after a lost host it holds the last state this machine received.
    /// </summary>
    public void OnBecameHost(Connection previousHost) { }

    /// <summary>Another machine took over as host and this machine has resynchronized with it.</summary>
    public void OnHostChanged(Connection previousHost, Connection newHost) { }
}

/// <summary>
/// A node implementing this interface is told when the network object it belongs to is spawned.
/// </summary>
public interface INetworkSpawn
{
    /// <summary>Called on every machine when the object is spawned on the network.</summary>
    public void OnNetworkSpawn(Connection? owner);
}

/// <summary>
/// A node implementing this interface can add its own data to the object's spawn and join-snapshot payload.
/// </summary>
public interface INetworkSnapshot
{
    /// <summary>Read data written by <see cref="WriteSnapshot"/>.</summary>
    public void ReadSnapshot(NetReader reader) { }

    /// <summary>Write data sent with the object's full state.</summary>
    public void WriteSnapshot(NetWriter writer) { }
}

/// <summary>
/// A node implementing this interface is told when the networked scene starts.
/// </summary>
public interface ISceneStartup
{
    /// <summary>Called on the host when a lobby is created, after scene objects are networked.</summary>
    public void OnHostInitialize() { }

    /// <summary>Called on a client when it has loaded the host's snapshot.</summary>
    public void OnClientInitialize() { }
}
