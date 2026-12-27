// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Scene/Networking/SceneNetworkSystem.cs (OnObjectCreate, OnObjectDestroy,
//   OnObjectRefresh, DoOrphanedActions, OnCullStateChangeMessage)
//   engine/Sandbox.Engine/Scene/GameObject/GameObject.Network.cs (NetworkSpawn, Msg_TakeOwnership,
//   Msg_AssignOwnership, Msg_DropOwnership and the Request variants)
//   engine/Sandbox.Engine/Scene/Networking/NetworkObject.cs (DoOrphanedAction)
// Adapted to Iron Engine: objects are engine objects resolved through INetworkWorld; ownership messages are
// protocol messages validated by the host and relayed, applying the same rules on every peer.
// Synced with s&box 342a97b8: objects destroyed during a handoff are not re-created from the older snapshot (s&box c199a7bc),
// and ownership changed since it was taken is kept (s&box aa1b4067).

namespace Iron.Networking;

internal sealed partial class NetworkSystem
{
    private readonly Dictionary<Guid, NetworkObject> _objects = new();
    private readonly Dictionary<object, NetworkObject> _byRoot = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, NetworkObject> _byComponent = new(ReferenceEqualityComparer.Instance);
    private static readonly SyncMemberInfo MetaMember = new NetworkMetaMember();

    internal IReadOnlyCollection<NetworkObject> Objects => _objects.Values;

    internal NetworkObject? FindObject(Guid id) => _objects.TryGetValue(id, out var o) ? o : null;

    internal NetworkObject? FindObjectByRoot(object root) => _byRoot.TryGetValue(root, out var o) ? o : null;

    internal bool TryGetObjectOf(object component, out NetworkObject networkObject)
    {
        if (_byComponent.TryGetValue(component, out networkObject!))
            return true;
        if (_byRoot.TryGetValue(component, out networkObject!))
            return true;
        var root = World.FindRoot(component, r => _byRoot.ContainsKey(r));
        if (root != null && _byRoot.TryGetValue(root, out networkObject!))
            return true;
        networkObject = null!;
        return false;
    }

    internal bool CanSendInstanceRpc(object target) => TryGetObjectOf(target, out _);

    private Guid HostId => HostConnection?.Id ?? LocalConnection.Id;

    /// <summary>The connection that authors <paramref name="member"/> on <paramref name="networkObject"/>.</summary>
    internal Guid AuthorOf(NetworkObject networkObject, SyncMemberInfo member)
    {
        if (member.IsFromHost || networkObject.OwnerId == Guid.Empty)
            return HostId;
        return networkObject.OwnerId;
    }

    // ---------------------------------------------------------------- registration

    private void Register(NetworkObject networkObject)
    {
        _tombstones.Remove(networkObject.Id);
        _handoffDestroyed?.Remove(networkObject.Id);
        _handoffMade?.Add(networkObject.Id);
        _objects[networkObject.Id] = networkObject;
        _byRoot[networkObject.Root] = networkObject;
        networkObject.Registered = true;
        BuildSlots(networkObject);
    }

    private void Unregister(NetworkObject networkObject)
    {
        networkObject.Registered = false;
        if (_objects.Remove(networkObject.Id))
        {
            AddTombstone(networkObject.Id);
            if (_handoffMade != null)
            {
                _handoffMade.Remove(networkObject.Id);
                _handoffDestroyed!.Add(networkObject.Id);
            }
        }
        _byRoot.Remove(networkObject.Root);
        foreach (var component in networkObject.Components)
            _byComponent.Remove(component.Instance);
    }

    private void BuildSlots(NetworkObject networkObject)
    {
        foreach (var component in networkObject.Components)
            _byComponent.Remove(component.Instance);
        var old = new Dictionary<int, NetworkObject.SlotInfo>(networkObject.Slots);
        networkObject.Slots.Clear();
        var components = new List<NetworkComponent> { new(MetaComponentId, networkObject) };
        AddSlot(networkObject, old, MetaComponentId, networkObject, MetaMember);
        foreach (var member in World.GetIntrinsicMembers(networkObject.Root, networkObject.Flags))
            AddSlot(networkObject, old, TransformComponentId, networkObject.Root, member);
        foreach (var component in World.GetComponents(networkObject.Root))
        {
            components.Add(component);
            _byComponent[component.Instance] = networkObject;
            foreach (var member in NetworkTypeRegistry.GetSyncMembers(component.Instance.GetType()))
                AddSlot(networkObject, old, component.Id, component.Instance, member);
        }
        networkObject.Components = components;
    }

    private static void AddSlot(NetworkObject networkObject, Dictionary<int, NetworkObject.SlotInfo> old, int componentId, object component, SyncMemberInfo member)
    {
        int slot = SlotOf(componentId, member.Hash);
        if (old.TryGetValue(slot, out var existing) && ReferenceEquals(existing.Component, component) && existing.Member == member)
        {
            networkObject.Slots[slot] = existing;
            return;
        }
        networkObject.Slots[slot] = new NetworkObject.SlotInfo { Component = component, Member = member, Interpolation = member.CreateInterpolation() };
    }

    internal static int SlotOf(int componentId, int memberHash) => unchecked((int)((uint)componentId * 0x9E3779B1u) ^ memberHash);

    private void RegisterSceneObjects()
    {
        foreach (var (root, mode) in World.GetSceneNetworkObjects().ToList())
        {
            if (_byRoot.ContainsKey(root) || mode == NetworkMode.Never)
                continue;
            string path = World.GetScenePath(root);
            var networkObject = new NetworkObject(this, root, DeterministicId("scene", path))
            {
                Mode = mode,
                IsSceneObject = true,
                ScenePath = path,
                CreatorId = LocalConnection.Id,
                Name = World.GetName(root),
                ParentPath = World.GetParentPath(root),
            };
            Register(networkObject);
            CaptureAuthored(networkObject);
        }
        foreach (var pending in _pendingOfflineSpawns.ToList())
        {
            _pendingOfflineSpawns.Remove(pending.Key);
            if (World.IsAlive(pending.Key))
                Spawn(pending.Key, pending.Value, NetworkMode.Object);
        }
    }

    private static readonly Dictionary<object, NetworkSpawnOptions> _pendingOfflineSpawns = new(ReferenceEqualityComparer.Instance);

    /// <summary>Remember an offline spawn so it is networked when a lobby is created.</summary>
    internal static void QueueOfflineSpawn(object root, NetworkSpawnOptions options) => _pendingOfflineSpawns[root] = options;

    internal static bool IsQueuedOffline(object root) => _pendingOfflineSpawns.ContainsKey(root);

    // ---------------------------------------------------------------- spawning

    /// <summary>Spawn <paramref name="root"/> on the network. Returns false if it is already networked or we lack permission.</summary>
    internal bool Spawn(object root, NetworkSpawnOptions options, NetworkMode mode)
    {
        if (_byRoot.ContainsKey(root))
            return false;
        if (!LocalConnection.CanSpawnObjects && !IsHost)
        {
            World.Log($"{World.GetName(root)} is trying to spawn - but we don't have permission!", true);
            return false;
        }
        string? source = World.GetSpawnSource(root);
        if (source == null)
        {
            World.Log($"{World.GetName(root)} cannot be network spawned: it is neither a scene instance nor a type the networking source generator registered (a non-abstract Node type of the game assembly with a public or internal parameterless constructor) nor a built-in class.", true);
            return false;
        }
        if (options.Owner is { IsEmpty: true })
        {
            World.Log($"{World.GetName(root)} cannot be owned by an empty connection.", true);
            return false;
        }
        var networkObject = new NetworkObject(this, root, Guid.NewGuid())
        {
            Mode = mode,
            SpawnSource = source,
            CreatorId = LocalConnection.Id,
            OwnerId = options.Unowned ? Guid.Empty : (options.Owner?.Id ?? LocalConnection.Id),
            Name = World.GetName(root),
            ParentPath = World.GetParentPath(root),
            Enabled = options.StartEnabled,
        };
        // Under another networked object: name that object and the path below it, which every machine resolves the
        // same way, instead of an absolute path that depends on node names (renamed siblings differ per machine).
        if (World.GetParent(root) is { } parent && World.FindRoot(parent, r => _byRoot.ContainsKey(r)) is { } parentRoot)
        {
            networkObject.ParentObjectId = _byRoot[parentRoot].Id;
            networkObject.ParentPath = World.GetRelativePath(parentRoot, parent);
        }
        if (options.OwnerTransfer is { } transfer) networkObject.OwnerTransfer = transfer;
        if (options.OrphanedMode is { } orphaned) networkObject.NetworkOrphaned = orphaned;
        if (options.Flags is { } flags) networkObject.SetFlagsFromNetwork(flags);
        if (options.AlwaysTransmit is { } always) networkObject.SetAlwaysTransmitFromNetwork(always);
        Register(networkObject);
        if (!options.StartEnabled)
            World.SetEnabled(root, false);
        CaptureAll(networkObject);
        var w = Begin(MsgType.ObjectCreate);
        WriteCreate(w, networkObject, includeCulled: false);
        if (IsHost)
            BroadcastCreate(networkObject, w.ToArray(), Guid.Empty);
        else
            SendToHost(w, NetFlags.Reliable);
        NotifySpawn(networkObject);
        return true;
    }

    private void BroadcastCreate(NetworkObject networkObject, byte[] data, Guid except)
    {
        foreach (var connection in RemoteConnections(includeConnecting: true))
        {
            if (connection.Id == except || !_welcomed.Contains(connection.Id))
                continue;
            SendTo(connection, data, NetFlags.Reliable);
            if (!IsVisibleTo(networkObject, connection))
            {
                networkObject.CulledFor.Add(connection.Id);
                var w = Begin(MsgType.CullState);
                w.WriteGuid(networkObject.Id);
                w.WriteBool(true);
                SendTo(connection, w, NetFlags.Reliable);
            }
        }
    }

    private void NotifySpawn(NetworkObject networkObject)
    {
        var owner = networkObject.Owner;
        foreach (var node in World.GetDescendants(networkObject.Root).ToList())
            if (node is INetworkSpawn spawn)
                Safe(() => spawn.OnNetworkSpawn(owner));
    }

    private void WriteCreate(NetWriter w, NetworkObject networkObject, bool includeCulled)
    {
        w.WriteGuid(networkObject.Id);
        w.WriteString(networkObject.IsSceneObject ? null : networkObject.SpawnSource);
        w.WriteString(networkObject.IsSceneObject ? networkObject.ScenePath : null);
        w.WriteString(networkObject.ParentPath);
        w.WriteGuid(networkObject.ParentObjectId);
        w.WriteString(networkObject.Name);
        w.WriteByte((byte)networkObject.Mode);
        w.WriteGuid(networkObject.OwnerId);
        w.WriteGuid(networkObject.CreatorId);
        w.WriteBool(networkObject.Enabled);
        w.WriteBool(includeCulled);
        w.WriteUInt16(networkObject.Local.Version);
        WriteFullState(w, networkObject, authoredBy: null);
        WriteCustomSnapshots(w, networkObject);
    }

    private void WriteFullState(NetWriter w, NetworkObject networkObject, Guid? authoredBy)
    {
        var entries = networkObject.Local.Entries.Where(e => authoredBy == null || e.Author == authoredBy).ToList();
        w.WriteVarUInt((uint)entries.Count);
        foreach (var entry in entries)
        {
            w.WriteInt32(entry.Slot);
            w.WriteBytes(entry.Value);
        }
    }

    private void WriteCustomSnapshots(NetWriter w, NetworkObject networkObject)
    {
        var snapshots = new List<(int Id, byte[] Data)>();
        var scratch = new NetWriter();
        foreach (var node in World.GetDescendants(networkObject.Root))
        {
            if (node is not INetworkSnapshot snapshot)
                continue;
            scratch.Reset();
            try
            {
                snapshot.WriteSnapshot(scratch);
            }
            catch (Exception e)
            {
                World.Log($"INetworkSnapshot.WriteSnapshot threw: {e}", true);
                continue;
            }
            snapshots.Add((World.GetComponentId(networkObject.Root, node), scratch.ToArray()));
        }
        w.WriteVarUInt((uint)snapshots.Count);
        foreach (var (id, data) in snapshots)
        {
            w.WriteInt32(id);
            w.WriteBytes(data);
        }
    }

    private void ReadCustomSnapshots(NetReader r, NetworkObject networkObject)
    {
        uint count = r.ReadVarUInt();
        var byId = new Dictionary<int, INetworkSnapshot>();
        foreach (var node in World.GetDescendants(networkObject.Root))
            if (node is INetworkSnapshot snapshot)
                byId[World.GetComponentId(networkObject.Root, node)] = snapshot;
        for (uint i = 0; i < count; i++)
        {
            int id = r.ReadInt32();
            var data = r.ReadBytes() ?? Array.Empty<byte>();
            if (byId.TryGetValue(id, out var target))
                Safe(() => target.ReadSnapshot(new NetReader(data)));
        }
    }

    private void OnObjectCreate(NetReader r, Connection source)
    {
        int start = r.Position;
        Guid id = r.ReadGuid();
        string? spawnSource = r.ReadString();
        string? scenePath = r.ReadString();
        string parentPath = r.ReadString() ?? "";
        Guid parentObjectId = r.ReadGuid();
        string name = r.ReadString() ?? "";
        var mode = (NetworkMode)r.ReadByte();
        Guid owner = r.ReadGuid();
        Guid creator = r.ReadGuid();
        bool enabled = r.ReadBool();
        bool culled = r.ReadBool();
        ushort version = r.ReadUInt16();

        if (IsHost)
        {
            // A client spawned something: check it may, then relay. A client chooses only what the game allows it to
            // spawn (never an engine class or an arbitrary resource path), for itself or nobody.
            if (!source.CanSpawnObjects || creator != source.Id || scenePath != null || _objects.ContainsKey(id) ||
                spawnSource == null || !World.IsSpawnAllowed(spawnSource) || (owner != source.Id && owner != Guid.Empty) ||
                !Enum.IsDefined(mode) || parentObjectId == id)
            {
                World.Log($"Refused spawn of {name} from {source}", true);
                if (!_objects.ContainsKey(id))
                    AddTombstone(id);
                SkipCreateTail(r);
                return;
            }
        }
        else if (Phase == ClientPhase.AwaitingSnapshot)
        {
            _snapshotSeen.Add(id);
        }

        var existing = FindObject(id);
        NetworkObject networkObject;
        if (existing != null)
        {
            networkObject = existing;
            // A handoff snapshot is older than what the successor did since: ownership only moves forward.
            bool keepOwnership = _applyingHandoff && networkObject.IsOwnershipAheadOf(version, owner);
            if (!keepOwnership && (version != networkObject.Local.Version || owner != networkObject.OwnerId))
            {
                networkObject.Local.Version = version;
                var previousOwner = networkObject.OwnerId;
                networkObject.OwnerId = owner;
                if (previousOwner != owner)
                    OnOwnerChanged(networkObject);
            }
        }
        else
        {
            // Destroyed here since the host began handing off: the handoff snapshot is older than that.
            if (_handoffDestroyed?.Contains(id) == true)
            {
                SkipCreateTail(r);
                return;
            }
            object? parentRoot = null;
            if (scenePath == null && parentObjectId != Guid.Empty)
            {
                parentRoot = FindObject(parentObjectId)?.Root;
                if (parentRoot == null)
                {
                    // The parent object has not arrived yet: create this one once it does.
                    SkipCreateTail(r);
                    DeferCreate(parentObjectId, r.ConsumedSince(start).ToArray(), source);
                    return;
                }
            }
            object? root = scenePath != null ? World.FindSceneObject(scenePath)
                : spawnSource == null ? null
                : parentRoot != null ? World.Instantiate(spawnSource, parentRoot, parentPath, name)
                : World.Instantiate(spawnSource, parentPath, name);
            if (root == null)
            {
                World.Log($"Could not create network object {name} ({spawnSource ?? scenePath})", true);
                AddTombstone(id);
                SkipCreateTail(r);
                return;
            }
            if (_byRoot.TryGetValue(root, out var stale))
                Unregister(stale);
            networkObject = new NetworkObject(this, root, id)
            {
                Mode = mode,
                SpawnSource = spawnSource,
                IsSceneObject = scenePath != null,
                ScenePath = scenePath ?? "",
                ParentPath = parentPath,
                ParentObjectId = parentObjectId,
                Name = name,
                OwnerId = owner,
                CreatorId = creator,
                Enabled = enabled,
            };
            networkObject.Local.Version = version;
            Register(networkObject);
        }

        networkObject.Enabled = enabled;
        ApplyFullState(r, networkObject, source, acceptAll: true, skipLocallyAuthored: existing != null);
        ReadCustomSnapshots(r, networkObject);
        World.SetEnabled(networkObject.Root, enabled && !culled);
        networkObject.CulledLocally = culled;

        if (IsHost)
        {
            CaptureAll(networkObject);
            var consumed = r.ConsumedSince(start);
            byte[] relay = new byte[1 + consumed.Length];
            relay[0] = (byte)MsgType.ObjectCreate;
            consumed.CopyTo(relay.AsSpan(1));
            BroadcastCreate(networkObject, relay, source.Id);
        }
        if (existing == null)
            NotifySpawn(networkObject);
        ReplayDeferredCreates(networkObject.Id);
    }

    // Creates waiting for their parent object, by parent id.
    private readonly Dictionary<Guid, List<(byte[] Data, Connection Source, double Time)>> _deferredCreates = new();
    private int _deferredCreateCount;
    private const int MaxDeferredCreates = 256;

    private void DeferCreate(Guid parentId, byte[] message, Connection source)
    {
        if (_deferredCreateCount >= MaxDeferredCreates)
        {
            World.Log("Too many network objects are waiting for their parent; dropping one", true);
            return;
        }
        if (!_deferredCreates.TryGetValue(parentId, out var list))
            _deferredCreates[parentId] = list = new();
        list.Add((message, source, World.Now));
        _deferredCreateCount++;
    }

    private void ReplayDeferredCreates(Guid parentId)
    {
        if (!_deferredCreates.Remove(parentId, out var list))
            return;
        _deferredCreateCount -= list.Count;
        foreach (var (data, source, _) in list)
        {
            if (source != LocalConnection && FindConnection(source.Id) == null && source != HostConnection)
                continue;
            OnObjectCreate(new NetReader(data), source);
        }
    }

    private void ExpireDeferredCreates(double now)
    {
        if (_deferredCreateCount == 0)
            return;
        foreach (var (parentId, list) in _deferredCreates.ToList())
        {
            int removed = list.RemoveAll(e => now - e.Time > 30.0);
            _deferredCreateCount -= removed;
            if (list.Count == 0)
                _deferredCreates.Remove(parentId);
        }
    }

    private static void SkipCreateTail(NetReader r)
    {
        uint entries = r.ReadVarUInt();
        for (uint i = 0; i < entries; i++) { r.ReadInt32(); r.ReadBytesSpan(); }
        uint custom = r.ReadVarUInt();
        for (uint i = 0; i < custom; i++) { r.ReadInt32(); r.ReadBytesSpan(); }
    }

    /// <summary>
    /// Apply a full state block. With <paramref name="acceptAll"/> every slot applies (creation, or anything from the
    /// host); otherwise only slots <paramref name="source"/> authors. <paramref name="skipLocallyAuthored"/> keeps
    /// values this machine authors on objects it already had.
    /// </summary>
    private void ApplyFullState(NetReader r, NetworkObject networkObject, Connection source, bool acceptAll, bool skipLocallyAuthored)
    {
        uint count = r.ReadVarUInt();
        for (uint i = 0; i < count; i++)
        {
            int slot = r.ReadInt32();
            var value = r.ReadBytes() ?? Array.Empty<byte>();
            if (!networkObject.Slots.TryGetValue(slot, out var info))
                continue;
            var author = AuthorOf(networkObject, info.Member);
            if (!acceptAll && author != source.Id)
                continue;
            // BecomeHostCore has already made us the host. The departing host still authored
            // the final FromHost and unowned slots. Preserve only our own newer owner edits.
            bool inheritedHostSlot = _applyingHandoff && (info.Member.IsFromHost || networkObject.OwnerId == Guid.Empty);
            if (skipLocallyAuthored && author == LocalConnection.Id && !inheritedHostSlot)
                continue;
            info.Interpolation?.Clear();
            ApplySlotValue(networkObject, info, value);
            if (IsHost)
                networkObject.Local.Set(slot, value, author);
        }
        foreach (var remote in networkObject.Remote.Values)
            remote.Clear();
    }

    private void ApplySlotValue(NetworkObject networkObject, NetworkObject.SlotInfo info, byte[] value)
    {
        try
        {
            info.Member.Read(info.Component, new NetReader(value));
        }
        catch (Exception e) when (e is NetReadException or InvalidCastException or NotSupportedException)
        {
            World.Log($"Bad value for {info.Member.Name} on {networkObject.Name}: {e.Message}", true);
        }
    }

    // ---------------------------------------------------------------- capture

    /// <summary>Store every slot this machine authors into the local snapshot state.</summary>
    internal void CaptureAuthored(NetworkObject networkObject)
    {
        var scratch = NetWriter.Rent();
        try
        {
            foreach (var (slot, info) in networkObject.Slots)
            {
                var author = AuthorOf(networkObject, info.Member);
                if (author != LocalConnection.Id)
                {
                    if (IsHost) networkObject.Local.SetAuthor(slot, author);
                    continue;
                }
                scratch.Reset();
                try
                {
                    info.Member.Write(info.Component, scratch);
                }
                catch (Exception e) when (e is InvalidCastException or NotSupportedException or NullReferenceException)
                {
                    continue;
                }
                networkObject.Local.Set(slot, scratch.Span, author);
            }
        }
        finally
        {
            NetWriter.Return(scratch);
        }
    }

    /// <summary>Store every slot regardless of author (spawning, handoff).</summary>
    private void CaptureAll(NetworkObject networkObject)
    {
        var scratch = NetWriter.Rent();
        try
        {
            foreach (var (slot, info) in networkObject.Slots)
            {
                var author = AuthorOf(networkObject, info.Member);
                if (author != LocalConnection.Id && networkObject.Local.Lookup.ContainsKey(slot))
                {
                    networkObject.Local.SetAuthor(slot, author);
                    continue;
                }
                scratch.Reset();
                try
                {
                    info.Member.Write(info.Component, scratch);
                }
                catch (Exception e) when (e is InvalidCastException or NotSupportedException or NullReferenceException)
                {
                    continue;
                }
                networkObject.Local.Set(slot, scratch.Span, author);
            }
        }
        finally
        {
            NetWriter.Return(scratch);
        }
    }

    // ---------------------------------------------------------------- destroying

    internal void DestroyObject(NetworkObject networkObject, bool destroyRoot)
    {
        if (!networkObject.Registered)
            return;
        bool allowed = IsHost || (networkObject.IsOwner && LocalConnection.CanDestroyObjects);
        if (!allowed)
        {
            World.Log($"Not allowed to destroy {networkObject.Name}", true);
            return;
        }
        var w = Begin(MsgType.ObjectDestroy);
        w.WriteGuid(networkObject.Id);
        if (IsHost)
            Broadcast(w, NetFlags.Reliable, Guid.Empty, includeConnecting: true);
        else
            SendToHost(w, NetFlags.Reliable);
        Unregister(networkObject);
        if (destroyRoot && World.IsAlive(networkObject.Root))
            World.Destroy(networkObject.Root);
    }

    private void DestroyLocal(NetworkObject networkObject)
    {
        Unregister(networkObject);
        if (World.IsAlive(networkObject.Root))
            World.Destroy(networkObject.Root);
    }

    private void OnObjectDestroy(NetReader r, Connection source)
    {
        var id = r.ReadGuid();
        var networkObject = FindObject(id);
        if (networkObject == null)
            return;
        if (IsHost)
        {
            if (!(networkObject.OwnerId == source.Id && source.CanDestroyObjects))
            {
                // Not allowed: tell the sender the object still exists by sending it again.
                SendObjectTo(networkObject, source);
                return;
            }
            var relay = Begin(MsgType.ObjectDestroy);
            relay.WriteGuid(id);
            Broadcast(relay, NetFlags.Reliable, source.Id, includeConnecting: true);
        }
        DestroyLocal(networkObject);
    }

    /// <summary>Objects whose roots were freed by game code: tell everyone if we controlled them.</summary>
    private void DetectDestroyedObjects()
    {
        List<NetworkObject>? gone = null;
        bool reloaded = false;
        foreach (var networkObject in _objects.Values)
        {
            if (World.IsAlive(networkObject.Root))
                continue;
            // A hot reload replaced the root's wrapper: the object lives on and must never be destroyed for everyone.
            if (NetworkBackend.ReloadSuccessor?.Invoke(networkObject.Root) != null)
                reloaded = true;
            else
                (gone ??= new()).Add(networkObject);
        }
        if (reloaded)
            RebindAfterReload(null);
        if (gone == null)
            return;
        foreach (var networkObject in gone)
        {
            if (IsHost || (networkObject.IsOwner && LocalConnection.CanDestroyObjects))
                DestroyObject(networkObject, destroyRoot: false);
            else
                Unregister(networkObject);
        }
    }

    /// <summary>
    /// After a hot reload: point every object, its root and its components at their replacements, and rebuild the
    /// lookups and sync slots from the new objects.
    /// </summary>
    internal void RebindAfterReload(Func<object, object?>? replacementOf)
    {
        object? Successor(object old) => replacementOf?.Invoke(old) ?? NetworkBackend.ReloadSuccessor?.Invoke(old);
        var all = _objects.Values.ToList();
        _byRoot.Clear();
        _byComponent.Clear();
        foreach (var networkObject in all)
        {
            if (Successor(networkObject.Root) is { } root)
                networkObject.Root = root;
            _byRoot[networkObject.Root] = networkObject;
        }
        foreach (var networkObject in all)
        {
            // Register the new generation's types (idempotent) before the slots are built from them.
            foreach (var component in World.GetDescendants(networkObject.Root))
                NetworkTypeRegistry.RegisterAssembly(component.GetType().Assembly);
            BuildSlots(networkObject);
        }
        RebindOfflineSpawns(replacementOf);
    }

    /// <summary>After a hot reload: point queued offline spawns at the replacement objects.</summary>
    internal static void RebindOfflineSpawns(Func<object, object?>? replacementOf)
    {
        foreach (var (root, options) in _pendingOfflineSpawns.ToList())
        {
            if ((replacementOf?.Invoke(root) ?? NetworkBackend.ReloadSuccessor?.Invoke(root)) is { } replacement)
            {
                _pendingOfflineSpawns.Remove(root);
                _pendingOfflineSpawns[replacement] = options;
            }
        }
    }

    private void CleanupObjects()
    {
        foreach (var networkObject in _objects.Values.ToList())
        {
            bool remote = !networkObject.IsSceneObject && networkObject.CreatorId != LocalConnection.Id;
            Unregister(networkObject);
            if (remote && World.IsAlive(networkObject.Root))
                World.Destroy(networkObject.Root);
        }
        _byComponent.Clear();
    }

    // ---------------------------------------------------------------- refresh

    internal void Refresh(NetworkObject networkObject)
    {
        if (!networkObject.Registered)
            return;
        if (!networkObject.HasControl(LocalConnection) || !LocalConnection.CanRefreshObjects)
        {
            World.Log($"Not allowed to refresh {networkObject.Name}", true);
            return;
        }
        BuildSlots(networkObject);
        SendRefresh(networkObject, rescan: true);
    }

    private void SendRefresh(NetworkObject networkObject, bool rescan)
    {
        CaptureAuthored(networkObject);
        var w = Begin(MsgType.ObjectRefresh);
        w.WriteGuid(networkObject.Id);
        w.WriteBool(rescan);
        WriteFullState(w, networkObject, IsHost ? null : LocalConnection.Id);
        WriteCustomSnapshots(w, networkObject);
        if (IsHost)
            Broadcast(w, NetFlags.Reliable, Guid.Empty, includeConnecting: true);
        else
            SendToHost(w, NetFlags.Reliable);
        networkObject.Local.ClearConnections();
    }

    private void OnObjectRefresh(NetReader r, Connection source)
    {
        var id = r.ReadGuid();
        bool rescan = r.ReadBool();
        var networkObject = FindObject(id);
        if (networkObject == null)
        {
            SkipCreateTail(r);
            return;
        }
        if (IsHost && (!networkObject.HasControl(source) || !source.CanRefreshObjects))
        {
            SkipCreateTail(r);
            return;
        }
        if (rescan)
            BuildSlots(networkObject);
        ApplyFullState(r, networkObject, source, acceptAll: !IsHost, skipLocallyAuthored: true);
        ReadCustomSnapshots(r, networkObject);
        if (IsHost)
        {
            var w = Begin(MsgType.ObjectRefresh);
            w.WriteGuid(id);
            w.WriteBool(rescan);
            WriteFullState(w, networkObject, authoredBy: null);
            WriteCustomSnapshots(w, networkObject);
            Broadcast(w, NetFlags.Reliable, source.Id, includeConnecting: true);
        }
    }

    // ---------------------------------------------------------------- ownership

    internal void RequestOwnership(NetworkObject networkObject, OwnershipKind kind, Guid target)
    {
        if (!IsSessionActive)
        {
            // Offline: just apply.
            networkObject.OwnerId = kind == OwnershipKind.Drop ? Guid.Empty : target;
            return;
        }
        // Send our final state before giving control away.
        if (kind != OwnershipKind.Take && networkObject.HasControl(LocalConnection))
            SendRefresh(networkObject, rescan: false);

        bool request = !IsHost && networkObject.OwnerTransfer == OwnerTransfer.Request;
        if (kind == OwnershipKind.Take)
            kind = request ? OwnershipKind.RequestTake : OwnershipKind.Take;
        else if (kind == OwnershipKind.Assign)
            kind = request ? OwnershipKind.RequestAssign : OwnershipKind.Assign;
        else if (kind == OwnershipKind.Drop && !IsHost)
            kind = request ? OwnershipKind.RequestDrop : OwnershipKind.Drop;

        ushort version = networkObject.Local.Version;
        if (kind is OwnershipKind.RequestTake or OwnershipKind.RequestAssign or OwnershipKind.RequestDrop)
        {
            SendOwnership(networkObject.Id, kind, LocalConnection.Id, target, version, Guid.Empty);
            return;
        }
        if (ProcessOwnership(networkObject, kind, LocalConnection, target, version))
            SendOwnership(networkObject.Id, kind, LocalConnection.Id, target, version, Guid.Empty);
    }

    private void SendOwnership(Guid objectId, OwnershipKind kind, Guid callerId, Guid target, ushort version, Guid except)
    {
        var w = Begin(MsgType.Ownership);
        w.WriteGuid(objectId);
        w.WriteByte((byte)kind);
        w.WriteGuid(callerId);
        w.WriteGuid(target);
        w.WriteUInt16(version);
        if (IsHost)
            Broadcast(w, NetFlags.Reliable, except, includeConnecting: true);
        else
            SendToHost(w, NetFlags.Reliable);
    }

    private void OnOwnership(NetReader r, Connection source)
    {
        var id = r.ReadGuid();
        var kind = (OwnershipKind)r.ReadByte();
        var callerId = r.ReadGuid();
        var target = r.ReadGuid();
        var version = r.ReadUInt16();
        var networkObject = FindObject(id);
        if (networkObject == null)
            return;
        if (!IsHost)
        {
            // The host already checked this change against its own, current state. Re-checking it against ours
            // (OwnerTransfer travels in unreliable deltas, and culled objects get none) would make us diverge.
            if (source == HostConnection)
                ApplyAuthoritativeOwnership(networkObject, kind, callerId, target, version);
            return;
        }
        Connection caller = source;
        if (callerId != source.Id)
            return;

        if (kind is OwnershipKind.RequestTake or OwnershipKind.RequestAssign or OwnershipKind.RequestDrop)
        {
            if (!IsHost || networkObject.OwnerTransfer != OwnerTransfer.Request)
                return;
            switch (kind)
            {
                case OwnershipKind.RequestTake:
                    HostApplyAndBroadcast(networkObject, OwnershipKind.Assign, caller.Id);
                    break;
                case OwnershipKind.RequestAssign:
                    if (networkObject.HasControl(caller) || networkObject.IsUnowned)
                        HostApplyAndBroadcast(networkObject, OwnershipKind.Assign, target);
                    break;
                case OwnershipKind.RequestDrop:
                    if (networkObject.OwnerId == caller.Id)
                        HostApplyAndBroadcast(networkObject, OwnershipKind.Drop, Guid.Empty);
                    break;
            }
            return;
        }

        if (!ProcessOwnership(networkObject, kind, caller, target, version))
        {
            // The requester applied the change before asking: send it the object as the host has it, which resets
            // its owner and version (the existing-object branch of OnObjectCreate).
            if (kind is OwnershipKind.Take or OwnershipKind.Assign or OwnershipKind.Drop)
                SendObjectTo(networkObject, source);
            return;
        }
        SendOwnership(id, kind, callerId, target, version, source.Id);
    }

    /// <summary>Host: send <paramref name="networkObject"/>'s full current state to one connection.</summary>
    private void SendObjectTo(NetworkObject networkObject, Connection connection)
    {
        CaptureAuthored(networkObject);
        var w = Begin(MsgType.ObjectCreate);
        WriteCreate(w, networkObject, includeCulled: networkObject.CulledFor.Contains(connection.Id));
        SendTo(connection, w, NetFlags.Reliable);
    }

    /// <summary>Client: apply an ownership change relayed by the host without re-checking the transfer rules.</summary>
    private void ApplyAuthoritativeOwnership(NetworkObject networkObject, OwnershipKind kind, Guid callerId, Guid target, ushort version)
    {
        Guid newOwner;
        switch (kind)
        {
            case OwnershipKind.Take: newOwner = callerId; break;
            case OwnershipKind.Assign: newOwner = target; break;
            case OwnershipKind.Drop: newOwner = Guid.Empty; break;
            default: return;
        }
        if (networkObject.ApplyOwnership(version, newOwner))
            OnOwnerChanged(networkObject);
    }

    private void HostApplyAndBroadcast(NetworkObject networkObject, OwnershipKind kind, Guid target)
    {
        ushort version = networkObject.Local.Version;
        if (ProcessOwnership(networkObject, kind, LocalConnection, target, version))
            SendOwnership(networkObject.Id, kind, LocalConnection.Id, target, version, Guid.Empty);
    }

    /// <summary>
    /// Apply an ownership message with the rules of s&amp;box Msg_TakeOwnership / Msg_AssignOwnership /
    /// Msg_DropOwnership. Returns whether the caller was allowed.
    /// </summary>
    private bool ProcessOwnership(NetworkObject networkObject, OwnershipKind kind, Connection caller, Guid target, ushort version)
    {
        bool callerIsHost = caller == HostConnection || (caller == LocalConnection && IsHost);
        Guid newOwner;
        switch (kind)
        {
            case OwnershipKind.Take:
                if (networkObject.OwnerTransfer != OwnerTransfer.Takeover && !callerIsHost)
                    return false;
                newOwner = caller.Id;
                break;
            case OwnershipKind.Assign:
                if (networkObject.OwnerTransfer != OwnerTransfer.Takeover && !callerIsHost)
                    return false;
                if (!CanOwn(target))
                    return false;
                newOwner = target;
                break;
            case OwnershipKind.Drop:
                if (!callerIsHost)
                {
                    if (networkObject.OwnerTransfer == OwnerTransfer.Request)
                        return false;
                    if (networkObject.OwnerId != caller.Id)
                        return false;
                }
                newOwner = Guid.Empty;
                break;
            default:
                return false;
        }
        if (networkObject.ApplyOwnership(version, newOwner))
            OnOwnerChanged(networkObject);
        return true;
    }

    /// <summary>Host: whether <paramref name="id"/> is a connection that can own objects. An empty connection cannot: clients never hear of it.</summary>
    private bool CanOwn(Guid id) => FindConnection(id) is not { IsEmpty: true };

    private void OnOwnerChanged(NetworkObject networkObject)
    {
        networkObject.Local.ClearConnections();
        foreach (var remote in networkObject.Remote.Values)
            remote.Clear();
        foreach (var (slot, info) in networkObject.Slots)
        {
            var author = AuthorOf(networkObject, info.Member);
            if (IsHost)
                networkObject.Local.SetAuthor(slot, author);
            if (author == LocalConnection.Id)
                info.Interpolation?.Clear();
        }
    }

    // ---------------------------------------------------------------- orphans

    /// <summary>Apply each object's <see cref="NetworkOrphaned"/> action after its owner left (host only).</summary>
    private void DoOrphanedActions(Guid leftId)
    {
        if (!IsHost)
            return;
        var random = new Random();
        foreach (var networkObject in _objects.Values.Where(o => o.OwnerId == leftId).ToList())
        {
            switch (networkObject.NetworkOrphaned)
            {
                case NetworkOrphaned.Destroy:
                    DestroyObject(networkObject, destroyRoot: true);
                    break;
                case NetworkOrphaned.Host:
                    HostApplyAndBroadcast(networkObject, OwnershipKind.Assign, LocalConnection.Id);
                    break;
                case NetworkOrphaned.Random:
                    var candidates = _connectionList.Where(c => c.Id != leftId && c.IsActive && !c.IsEmpty && !(c == LocalConnection && IsDedicatedServer)).ToList();
                    var pick = candidates.Count > 0 ? candidates[random.Next(candidates.Count)].Id : LocalConnection.Id;
                    HostApplyAndBroadcast(networkObject, OwnershipKind.Assign, pick);
                    break;
                case NetworkOrphaned.ClearOwner:
                    HostApplyAndBroadcast(networkObject, OwnershipKind.Drop, Guid.Empty);
                    break;
            }
        }
    }

    // ---------------------------------------------------------------- visibility

    private bool IsVisibleTo(NetworkObject networkObject, Connection connection)
    {
        if (networkObject.AlwaysTransmit || connection == LocalConnection)
            return true;
        try
        {
            return World.IsVisibleTo(networkObject.Root, connection);
        }
        catch (Exception e)
        {
            World.Log($"INetworkVisible threw: {e.Message}", true);
            return true;
        }
    }

    private void OnCullState(NetReader r)
    {
        var networkObject = FindObject(r.ReadGuid());
        bool culled = r.ReadBool();
        if (networkObject == null)
            return;
        networkObject.CulledLocally = culled;
        World.SetEnabled(networkObject.Root, networkObject.Enabled && !culled);
        if (culled)
            networkObject.ClearInterpolation();
    }
}

/// <summary>
/// Synchronizes a network object's own options (flags, orphan mode, ownership transfer, always-transmit) through the
/// same delta path as game members, authored by whoever controls the object.
/// </summary>
internal sealed class NetworkMetaMember : SyncMemberInfo
{
    public NetworkMetaMember() : base("$meta", NetworkTypeRegistry.StableHash("$meta"), SyncFlags.None, typeof(byte[])) { }

    public override void Write(object component, NetWriter writer)
    {
        var o = (NetworkObject)component;
        writer.WriteByte((byte)o.Flags);
        writer.WriteByte((byte)o.NetworkOrphaned);
        writer.WriteByte((byte)o.OwnerTransfer);
        writer.WriteBool(o.AlwaysTransmit);
    }

    public override void Read(object component, NetReader reader)
    {
        var o = (NetworkObject)component;
        o.SetFlagsFromNetwork((NetworkFlags)reader.ReadByte());
        o.NetworkOrphaned = (NetworkOrphaned)reader.ReadByte();
        o.OwnerTransfer = (OwnerTransfer)reader.ReadByte();
        o.SetAlwaysTransmitFromNetwork(reader.ReadBool());
    }

    internal override ISyncInterpolation? CreateInterpolation() => null;
}
