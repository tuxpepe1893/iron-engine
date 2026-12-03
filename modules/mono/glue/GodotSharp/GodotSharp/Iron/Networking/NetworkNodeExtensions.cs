// API shape follows Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Scene/GameObject/GameObject.Network.cs (NetworkSpawn overloads, Network accessor, IsProxy)

#nullable enable

using Godot;

namespace Iron.Networking;

/// <summary>
/// Networking entry points on Godot nodes, the counterpart of s&amp;box's <c>GameObject.NetworkSpawn()</c>,
/// <c>GameObject.Network</c> and <c>IsProxy</c>.
/// </summary>
public static class NetworkNodeExtensions
{
    /// <summary>
    /// Network this node and its subtree, owned by the local connection. The node must be in the scene tree and must be
    /// recreatable elsewhere: an instanced scene, a C# Node type of the game assembly with a public or internal parameterless constructor, or a built-in class.
    /// Without an active session the node is networked when a lobby is created.
    /// </summary>
    public static bool NetworkSpawn(this Node node) => NetworkSpawn(node, new NetworkSpawnOptions());

    /// <summary>Network this node, owned by <paramref name="owner"/> (or unowned when <c>null</c>).</summary>
    public static bool NetworkSpawn(this Node node, Connection? owner) =>
        NetworkSpawn(node, new NetworkSpawnOptions { Owner = owner, Unowned = owner == null });

    /// <summary>Network this node with explicit options.</summary>
    public static bool NetworkSpawn(this Node node, NetworkSpawnOptions options)
    {
        GodotNetworking.Install();
        return Networking.Spawn(node, options, NetworkMode.Object);
    }

    /// <summary>Network this node and give ownership to <paramref name="owner"/>.</summary>
    public static bool NetworkSpawn(this Node node, bool enabled, Connection? owner) =>
        NetworkSpawn(node, new NetworkSpawnOptions { StartEnabled = enabled, Owner = owner, Unowned = owner == null });

    /// <summary>The networked object this node belongs to, or <c>null</c> when it is not networked.</summary>
    public static NetworkObject? GetNetwork(this Node node) => Networking.FindObjectOf(node);

    /// <summary>
    /// Whether this node is controlled by another machine: networked and neither owned locally nor (when unowned) run
    /// by the local host. Proxies should not simulate; they receive state.
    /// </summary>
    public static bool IsProxy(this Node node) => Networking.FindObjectOf(node)?.IsProxy ?? false;

    /// <summary>Despawn this networked node everywhere (or just free it when it is not networked).</summary>
    public static void NetworkDestroy(this Node node)
    {
        if (Networking.FindObjectOf(node) is { } networkObject && networkObject.Root == node)
            networkObject.Destroy();
        else
            node.QueueFree();
    }

    /// <summary>How a scene-placed node is networked when the scene starts (stored as node metadata).</summary>
    public static NetworkMode GetNetworkMode(this Node node)
    {
        if (!node.HasMeta(GodotNetworkWorld.NetworkModeMeta))
            return NetworkMode.Never;
        var value = node.GetMeta(GodotNetworkWorld.NetworkModeMeta);
        return value.VariantType switch
        {
            Variant.Type.Int => (NetworkMode)value.AsInt32(),
            Variant.Type.String or Variant.Type.StringName => System.Enum.TryParse<NetworkMode>(value.AsString(), true, out var mode) ? mode : NetworkMode.Never,
            _ => NetworkMode.Never,
        };
    }

    /// <summary>Mark a scene-placed node as networked (<see cref="NetworkMode.Object"/> or <see cref="NetworkMode.Snapshot"/>).</summary>
    public static void SetNetworkMode(this Node node, NetworkMode mode) => node.SetMeta(GodotNetworkWorld.NetworkModeMeta, (int)mode);

    extension(Node node)
    {
        /// <summary>The networked object this node belongs to, or <c>null</c>. Same as <see cref="GetNetwork"/>.</summary>
        public NetworkObject? Network => Networking.FindObjectOf(node);
    }
}
