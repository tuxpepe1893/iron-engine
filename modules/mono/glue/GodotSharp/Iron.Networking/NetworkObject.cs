// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Scene/Networking/NetworkObject.cs (IsProxy/IsOwner rules)
//   engine/Sandbox.Engine/Scene/GameObject/GameObject.Network.cs (NetworkAccessor API, ownership messages,
//   ApplyOwnership version convergence)
// Adapted to Iron Engine: the networked root is an engine object (a Godot node) owned by NetworkSystem; ownership
// messages are internal protocol messages relayed by the host instead of RPCs on the GameObject.

namespace Iron.Networking;

/// <summary>
/// The network state of a networked object root: identity, ownership and network options. Get it from a node with
/// <c>node.Network</c> (Godot) or <see cref="Networking.FindObject"/>.
/// </summary>
public sealed class NetworkObject
{
    internal readonly NetworkSystem System;
    internal readonly LocalSnapshotState Local = new();
    internal readonly Dictionary<Guid, ConnectionObjectState> SentTo = new();
    internal readonly Dictionary<Guid, RemoteSnapshotState> Remote = new();
    internal readonly Dictionary<int, SlotInfo> Slots = new();
    internal readonly HashSet<Guid> CulledFor = new();
    internal List<NetworkComponent> Components = new();

    internal sealed class SlotInfo
    {
        public required object Component;
        public required SyncMemberInfo Member;
        public ISyncInterpolation? Interpolation;
    }

    internal NetworkObject(NetworkSystem system, object root, Guid id)
    {
        System = system;
        Root = root;
        Id = id;
    }

    /// <summary>Unique id of this networked object, the same on every machine.</summary>
    public Guid Id { get; }

    /// <summary>The engine object (Godot node) this is the network state of.</summary>
    public object Root { get; internal set; }

    /// <summary>Whether the object is still registered with an active network system.</summary>
    public bool IsValid => Registered && System.World.IsAlive(Root);

    internal bool Registered { get; set; }

    /// <summary>How the object is networked.</summary>
    public NetworkMode Mode { get; internal set; } = NetworkMode.Object;

    /// <summary>Whether the object was placed in the scene rather than spawned at runtime.</summary>
    public bool IsSceneObject { get; internal set; }

    internal string? SpawnSource { get; set; }
    internal string ParentPath { get; set; } = "";
    /// <summary>When set, <see cref="ParentPath"/> is relative to this networked object's root.</summary>
    internal Guid ParentObjectId { get; set; }
    internal string Name { get; set; } = "";
    internal string ScenePath { get; set; } = "";
    internal bool Enabled { get; set; } = true;
    internal bool CulledLocally { get; set; }

    // Dormancy: an object whose state has not changed for Networking.DormancyDelay seconds is only polled for changes
    // every few network ticks (see NetworkSystem.Sync). Ported idea: s&box NetworkObject.IsDeltaDormant.
    internal long SeenChange { get; set; }
    internal double ActiveAt { get; set; }
    internal int PollPhase { get; } = Random.Shared.Next(NetworkSystem.DormantPollTicks);

    /// <summary>
    /// Whether the object is asleep: its synchronized state has not changed for <see cref="Networking.DormancyDelay"/>
    /// seconds, so this machine only checks it for changes every few network ticks and sends nothing for it. Any change
    /// that is noticed, <see cref="Wake"/> or an ownership change wakes it.
    /// </summary>
    public bool IsDormant { get; internal set; }

    /// <summary>
    /// Wake a dormant object so its next change is picked up on the very next network tick instead of within a few
    /// ticks. Call it right before changing synchronized members of an idle object when that latency matters.
    /// </summary>
    public void Wake()
    {
        IsDormant = false;
        ActiveAt = System.World.Now;
    }

    /// <summary>Id of the owning connection, or <see cref="Guid.Empty"/> when unowned (the host controls it).</summary>
    public Guid OwnerId { get; internal set; }

    /// <summary>Id of the connection that spawned the object.</summary>
    public Guid CreatorId { get; internal set; }

    /// <summary>The owning connection, if any.</summary>
    public Connection? Owner => System.FindConnection(OwnerId);

    /// <summary>The owning connection, if any (s&amp;box alias).</summary>
    public Connection? OwnerConnection => Owner;

    /// <summary>Whether the local connection owns the object.</summary>
    public bool IsOwner => OwnerId != Guid.Empty && OwnerId == System.LocalConnection.Id;

    /// <summary>Whether nobody owns the object.</summary>
    public bool IsUnowned => OwnerId == Guid.Empty;

    /// <summary>Whether the local connection spawned the object.</summary>
    public bool IsCreator => CreatorId == System.LocalConnection.Id;

    /// <summary>
    /// Whether the object is controlled by someone else. Proxies receive their synchronized state from the network
    /// and should not simulate it.
    /// </summary>
    public bool IsProxy => !(IsOwner || (IsUnowned && (System.IsHost || !System.IsSessionActive)));

    /// <summary>Who may change ownership. Defaults to <see cref="Iron.Networking.OwnerTransfer.Fixed"/>.</summary>
    public OwnerTransfer OwnerTransfer { get; internal set; } = OwnerTransfer.Fixed;

    /// <summary>What happens when the owner disconnects. Defaults to <see cref="Iron.Networking.NetworkOrphaned.Destroy"/>.</summary>
    public NetworkOrphaned NetworkOrphaned { get; internal set; } = NetworkOrphaned.Destroy;

    /// <summary>Network behavior flags. Only the controlling connection can change them.</summary>
    public NetworkFlags Flags
    {
        get => _flags;
        set
        {
            if (IsProxy || _flags == value) return;
            _flags = value;
            if ((value & NetworkFlags.NoInterpolation) != 0)
                ClearInterpolation();
        }
    }

    private NetworkFlags _flags;

    internal void SetFlagsFromNetwork(NetworkFlags flags)
    {
        if (_flags == flags) return;
        _flags = flags;
        if ((flags & NetworkFlags.NoInterpolation) != 0)
            ClearInterpolation();
    }

    /// <summary>
    /// Whether the object is sent to every connection regardless of <c>INetworkVisible</c>. Only the controlling
    /// connection can change it.
    /// </summary>
    public bool AlwaysTransmit
    {
        get => _alwaysTransmit;
        set
        {
            if (!IsProxy) _alwaysTransmit = value;
        }
    }

    private bool _alwaysTransmit = true;

    internal void SetAlwaysTransmitFromNetwork(bool value) => _alwaysTransmit = value;

    /// <summary>Whether the transform and interpolated members are interpolated on proxies.</summary>
    public bool Interpolation
    {
        get => (Flags & NetworkFlags.NoInterpolation) == 0;
        set => Flags = value ? Flags & ~NetworkFlags.NoInterpolation : Flags | NetworkFlags.NoInterpolation;
    }

    /// <summary>Enable interpolation. Returns whether the local connection controls the object.</summary>
    public bool EnableInterpolation()
    {
        if (IsProxy) return false;
        Interpolation = true;
        return true;
    }

    /// <summary>Disable interpolation. Returns whether the local connection controls the object.</summary>
    public bool DisableInterpolation()
    {
        if (IsProxy) return false;
        Interpolation = false;
        return true;
    }

    /// <summary>Drop buffered interpolation so the next update snaps (for teleports).</summary>
    public bool ClearInterpolation()
    {
        foreach (var slot in Slots.Values)
            slot.Interpolation?.Clear();
        return true;
    }

    /// <summary>Change what happens when the owner disconnects. Returns whether the local connection controls the object.</summary>
    public bool SetOrphanedMode(NetworkOrphaned action)
    {
        if (IsProxy) return false;
        NetworkOrphaned = action;
        return true;
    }

    /// <summary>Change who may transfer ownership. Returns whether the local connection controls the object.</summary>
    public bool SetOwnerTransfer(OwnerTransfer option)
    {
        if (IsProxy) return false;
        OwnerTransfer = option;
        return true;
    }

    /// <summary>
    /// Become the owner. Whether this succeeds depends on <see cref="OwnerTransfer"/>; with
    /// <see cref="Iron.Networking.OwnerTransfer.Request"/> the host decides.
    /// </summary>
    public bool TakeOwnership()
    {
        if (!Registered || IsOwner) return false;
        System.RequestOwnership(this, OwnershipKind.Take, System.LocalConnection.Id);
        return true;
    }

    /// <summary>Make <paramref name="connection"/> the owner, subject to <see cref="OwnerTransfer"/>. Refused (with an error) for an empty connection, see <see cref="Networking.AddEmptyConnection"/>.</summary>
    public bool AssignOwnership(Connection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!Registered) return false;
        if (connection.IsEmpty)
        {
            System.World.Log($"Cannot assign {Name} to {connection.Name}: an empty connection has no player behind it.", true);
            return false;
        }
        System.RequestOwnership(this, OwnershipKind.Assign, connection.Id);
        return true;
    }

    /// <summary>Stop owning the object; the host controls it afterwards. The host can always drop ownership.</summary>
    public bool DropOwnership()
    {
        if (!Registered) return false;
        if (!System.IsHost && !IsOwner) return false;
        System.RequestOwnership(this, OwnershipKind.Drop, Guid.Empty);
        return true;
    }

    /// <summary>
    /// Re-send the object's complete state reliably, for example after adding child nodes. Requires
    /// <see cref="Connection.CanRefreshObjects"/> and control of the object.
    /// </summary>
    public void Refresh() => System.Refresh(this);

    /// <summary>Destroy the object on every machine. Requires control of the object and <see cref="Connection.CanDestroyObjects"/>.</summary>
    public void Destroy() => System.DestroyObject(this, true);

    /// <summary>Whether <paramref name="connection"/> currently controls the object (owns it, or is the host of an unowned object).</summary>
    public bool HasControl(Connection connection) => OwnerId == Guid.Empty ? connection.IsHost : OwnerId == connection.Id;

    /// <summary>
    /// Ownership changes propose a new (version, owner) and every peer keeps the greatest, the higher owner id
    /// winning a tie, so racing changes converge everywhere. Returns whether the owner changed.
    /// </summary>
    internal bool ApplyOwnership(ushort snapshotVersion, Guid owner)
    {
        var version = (ushort)(snapshotVersion + 1);
        var ahead = (short)(version - Local.Version);
        if (ahead < 0)
            return false;
        if (ahead == 0 && owner.CompareTo(OwnerId) <= 0)
            return false;
        Local.Version = version;
        Wake();
        bool changed = OwnerId != owner;
        OwnerId = owner;
        return changed;
    }

    /// <summary>Whether our (version, owner) is ahead of the given one: the same order <see cref="ApplyOwnership"/> keeps.</summary>
    internal bool IsOwnershipAheadOf(ushort version, Guid owner)
    {
        var ahead = (short)(Local.Version - version);
        return ahead > 0 || (ahead == 0 && OwnerId.CompareTo(owner) > 0);
    }

    /// <inheritdoc />
    public override string ToString() => $"NetworkObject {Name} ({Id})";
}

internal enum OwnershipKind : byte
{
    Take,
    Assign,
    Drop,
    RequestTake,
    RequestAssign,
    RequestDrop,
}

/// <summary>
/// Options for spawning a networked object.
/// </summary>
/// <remarks>Port of s&amp;box <c>NetworkSpawnOptions</c>.</remarks>
public struct NetworkSpawnOptions
{
    /// <summary>Default options.</summary>
    public static readonly NetworkSpawnOptions Default = new();

    /// <summary>Create default options.</summary>
    public NetworkSpawnOptions() { }

    /// <summary>What happens when the owner disconnects.</summary>
    public NetworkOrphaned? OrphanedMode { get; set; }

    /// <summary>Who may transfer ownership.</summary>
    public OwnerTransfer? OwnerTransfer { get; set; }

    /// <summary>Network flags.</summary>
    public NetworkFlags? Flags { get; set; }

    /// <summary>Whether the object ignores visibility.</summary>
    public bool? AlwaysTransmit { get; set; }

    /// <summary>Whether the object starts enabled.</summary>
    public bool StartEnabled { get; set; } = true;

    /// <summary>The owner. <c>null</c> means the local connection.</summary>
    public Connection? Owner { get; set; }

    /// <summary>Spawn without an owner (host-controlled). Overrides <see cref="Owner"/>.</summary>
    public bool Unowned { get; set; }
}
