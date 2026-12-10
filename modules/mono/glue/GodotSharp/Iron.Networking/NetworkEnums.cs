// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/System/NetworkEnums.cs, LobbyPrivacy.cs
//   engine/Sandbox.Engine/Scene/Networking/SyncFlags.cs, NetworkFlags.cs, NetworkMode.cs,
//   NetworkOrphaned.cs, OwnerTransfer.cs
// Adapted to Iron Engine: the obsolete Query alias is kept as a plain flag because Iron polls every
// synchronized member (see SyncAttribute).

namespace Iron.Networking;

/// <summary>
/// Describes how a network message or RPC is delivered and who may send it.
/// </summary>
[Flags]
public enum NetFlags : uint
{
    /// <summary>No flags. Treated as <see cref="Reliable"/>.</summary>
    None = 0,

    /// <summary>
    /// Message will be sent unreliably. It may not arrive and it may be received out of order. Good for
    /// frequent cosmetic updates such as effects.
    /// </summary>
    Unreliable = 1,

    /// <summary>
    /// Message will be sent reliably and in order. Multiple attempts will be made until the recipient has received it.
    /// </summary>
    Reliable = 2,

    /// <summary>
    /// Message will not be grouped with other messages. Godot transports send every packet immediately, so this only
    /// selects the unreliable-ordered channel when combined with <see cref="Unreliable"/>.
    /// </summary>
    SendImmediate = 4,

    /// <summary>
    /// Message will be dropped if it can't be sent quickly. Only applicable to unreliable messages.
    /// </summary>
    DiscardOnDelay = 8,

    /// <summary>Only the host may call this RPC.</summary>
    HostOnly = 16,

    /// <summary>Only the owner of the object (or the host when it has no owner) may call this RPC.</summary>
    OwnerOnly = 32,

    /// <summary>Unreliable, sent immediately, dropped if delayed.</summary>
    UnreliableNoDelay = Unreliable | SendImmediate | DiscardOnDelay,
}

/// <summary>
/// Describes the behavior of network synchronization for a <see cref="SyncAttribute"/> member.
/// </summary>
[Flags]
public enum SyncFlags : uint
{
    /// <summary>The owner of the object authors the value (the host when the object has no owner).</summary>
    None = 0,

    /// <summary>The host authors the value regardless of who owns the object.</summary>
    FromHost = 1,

    /// <summary>
    /// Poll the member for changes. Iron always polls synchronized members once per network tick, so this flag only
    /// exists for source compatibility with s&amp;box code.
    /// </summary>
    Query = 2,

    /// <summary>
    /// The value is interpolated between network updates on proxies. Supported for <see cref="float"/>,
    /// <see cref="double"/> and the Godot vector, quaternion, basis, transform and color types.
    /// </summary>
    Interpolate = 4,
}

/// <summary>
/// Describes the behavior of network objects.
/// </summary>
[Flags]
public enum NetworkFlags
{
    /// <summary>Default behavior.</summary>
    None = 0,

    /// <summary>Disable network transform interpolation for this networked object.</summary>
    NoInterpolation = 1,

    /// <summary>Disable position synchronization for the transform of this networked object.</summary>
    NoPositionSync = 2,

    /// <summary>Disable rotation synchronization for the transform of this networked object.</summary>
    NoRotationSync = 4,

    /// <summary>Disable scale synchronization for the transform of this networked object.</summary>
    NoScaleSync = 8,

    /// <summary>Disable synchronization for the entire transform of this networked object.</summary>
    NoTransformSync = NoPositionSync | NoRotationSync | NoScaleSync,
}

/// <summary>
/// Specifies how a node should be networked.
/// </summary>
public enum NetworkMode
{
    /// <summary>Never network this node.</summary>
    Never,

    /// <summary>
    /// Network this node as a single network object. Objects networked this way can have an owner, synchronized
    /// members marked with <see cref="SyncAttribute"/> and RPCs.
    /// </summary>
    Object,

    /// <summary>
    /// Send this node to joining clients as part of the join snapshot only. It is never updated afterwards.
    /// </summary>
    Snapshot,
}

/// <summary>
/// Specifies what happens when the owner of a networked object disconnects.
/// </summary>
public enum NetworkOrphaned
{
    /// <summary>Destroy the networked object.</summary>
    Destroy,

    /// <summary>Assign the host as the owner.</summary>
    Host,

    /// <summary>Randomly assign another connection as the owner.</summary>
    Random,

    /// <summary>Clear the owner of the networked object.</summary>
    ClearOwner,
}

/// <summary>
/// Specifies who can control ownership of a networked object.
/// </summary>
public enum OwnerTransfer
{
    /// <summary>Anyone can take, assign or drop ownership.</summary>
    Takeover,

    /// <summary>Only the host can change the ownership.</summary>
    Fixed,

    /// <summary>Anyone can request ownership changes from the host, which applies them.</summary>
    Request,
}

/// <summary>
/// Who an RPC runs on.
/// </summary>
public enum RpcMode : byte
{
    /// <summary>Runs on every connection including the caller.</summary>
    Broadcast,

    /// <summary>Runs on the owner of the object, or the host if it has no owner.</summary>
    Owner,

    /// <summary>Runs on the host only.</summary>
    Host,
}

/// <summary>
/// Who may find and join a lobby.
/// </summary>
public enum LobbyPrivacy
{
    /// <summary>
    /// This lobby is open to everyone. It answers <see cref="Networking.QueryLobbies(float)"/> unless
    /// <see cref="LobbyConfig.Hidden"/> is set.
    /// </summary>
    Public,

    /// <summary>
    /// Nobody can join this lobby without an invite code from <see cref="Networking.CreateInvite"/>, whatever the
    /// password.
    /// </summary>
    Private,
}

/// <summary>
/// The transport a lobby listens on.
/// </summary>
public enum NetworkTransportKind
{
    /// <summary>UDP via ENet (default, desktop).</summary>
    ENet,

    /// <summary>WebSocket (works in web exports as a client).</summary>
    WebSocket,

    /// <summary>
    /// WebRTC data channels (peer-to-peer, NAT traversal through ICE). Clients join with <c>webrtc://host:port</c>; the
    /// host serves the signaling on the lobby port. Needs a WebRTC implementation: built in on web exports, the
    /// webrtc-native extension on desktop.
    /// </summary>
    WebRTC,
}
