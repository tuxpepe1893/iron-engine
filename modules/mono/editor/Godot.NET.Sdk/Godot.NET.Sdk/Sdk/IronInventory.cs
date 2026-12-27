// Local inventory adapted from Facepunch s&box 41ce7bed (MIT), Copyright (c) 2025 Facepunch Studios Ltd.
// Sandbox.Engine/Scene/Components/Game/{Inventory/*.cs,Weapon/{BaseAmmoResource,BaseCombatWeapon*}.cs}
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Session = Iron.Networking.Networking;

namespace Iron.Gameplay;

public partial class BaseAmmoResource : Resource
{
    [Export] public virtual string Title { get; set; } = "";
    [Export] public virtual Texture2D? Icon { get; set; }
    /// <summary>Use the same nonempty key on every peer for resources created in code.</summary>
    [Export] public string AmmoId { get; set; } = "";
    [Export] public virtual int MaxReserve { get; set; } = 120;
}

public partial class BaseAmmoPickup : BaseInventoryItem
{
    [Export] public BaseAmmoResource? AmmoType { get; set; }
    [Export] public int Amount { get; set; } = 30;

    protected override bool OnCanPickup(BaseInventoryComponent inventory) =>
        IsInstanceValid(AmmoType) && Amount > 0 && inventory.GetAmmo(AmmoType) < AmmoType!.MaxReserve;

    protected override bool OnAdding(BaseInventoryComponent inventory)
    {
        if (inventory.GiveAmmo(AmmoType, Amount) > 0) GameObject.Destroy();
        return false; // Consumed pickups never occupy a slot, even in a full hotbar.
    }
}

/// <summary>Place one item component on a dedicated root, separate from the inventory holder.</summary>
public partial class BaseInventoryItem : Component, Component.IPressable
{
    [Export] public string DisplayName { get; set; } = "Item";
    [Export] public Texture2D? DisplayIcon { get; set; }
    [Export] public int Value { get; set; }
    [Export] public int PreferredSlot { get; set; } = -1;
    [Export] public int SlotOrder { get; set; }
    [Export] public bool CanBeDropped { get; set; } = true;
    /// <summary>Stable across slot changes and transfers for this item's lifetime.</summary>
    public Guid ItemId { get; internal set; } = Guid.NewGuid();
    /// <summary>Stable game-defined factory key used by persistence and host migration.</summary>
    [Export] public string ItemKey { get; set; } = "";
    public int Slot { get; internal set; } = -1;
    public BaseInventoryComponent? Inventory { get; internal set; }
    public bool IsActive => Inventory?.ActiveItem == this;
    public virtual bool ShouldAvoid => false;

    protected virtual bool OnCanPickup(BaseInventoryComponent inventory) => true;
    protected virtual bool OnCanSwitchTo() => true;
    protected virtual bool OnHolstering(BaseInventoryItem? next) => true;
    protected virtual void OnEquipped() { }
    protected virtual void OnHolstered() { }
    protected virtual void OnControl() { }
    protected virtual bool OnAdding(BaseInventoryComponent inventory) => true;
    protected virtual void OnAdded(BaseInventoryComponent inventory) { }
    protected virtual void OnRemoved(BaseInventoryComponent inventory) { }
    protected virtual bool OnDrop() => true;
    public bool CanSwitchTo() => OnCanSwitchTo();
    public bool CanPickup(BaseInventoryComponent inventory) => OnCanPickup(inventory);
    internal bool Holstering(BaseInventoryItem? next) => OnHolstering(next);
    internal bool Adding(BaseInventoryComponent inventory) => OnAdding(inventory);
    internal void Added(BaseInventoryComponent inventory) => OnAdded(inventory);
    internal void Removed(BaseInventoryComponent inventory) => OnRemoved(inventory);
    internal void Control() => OnControl();
    internal bool Dropping() => OnDrop();

    private readonly List<(CollisionObject3D Body, uint Layer, uint Mask, bool Frozen)> _filters = new();
    private bool _visible;
    internal Node? RootNode { get; private set; }

    internal void Capture()
    {
        RootNode = GameObject;
        _visible = RootNode is not Node3D spatial || spatial.Visible;
        foreach (var node in GameplayExtensions.Descendants(RootNode, true).Prepend(RootNode))
        {
            if (node is not CollisionObject3D body) continue;
            _filters.Add((body, body.CollisionLayer, body.CollisionMask, body is RigidBody3D { Freeze: true }));
            body.CollisionLayer = body.CollisionMask = 0;
            if (body is RigidBody3D rigid) rigid.Freeze = true;
        }
    }

    internal void SetHeldVisible(bool enabled)
    {
        if (RootNode == null || RootNode.IsDestroyed) return;
        if (RootNode is Node3D spatial) spatial.Visible = enabled && _visible;
        RootNode.ProcessMode = enabled ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
    }

    internal void Equip() { SetHeldVisible(true); OnEquipped(); }
    internal void Holster() { SetHeldVisible(false); OnHolstered(); }

    internal void Restore()
    {
        foreach (var (body, layer, mask, frozen) in _filters)
        {
            if (body.IsDestroyed) continue;
            body.CollisionLayer = layer;
            body.CollisionMask = mask;
            if (body is RigidBody3D rigid) rigid.Freeze = frozen;
        }
        _filters.Clear();
        SetHeldVisible(true);
        RootNode = null;
    }

    private BaseInventoryComponent? PickupInventory(IPressable.Event e)
    {
        if (Inventory != null || !Active || !IsInstanceValid(e.Source)) return null;
        var bag = e.Source.GameObject.GetComponentInParent<BaseInventoryComponent>();
        return bag is { PickupMode: BaseInventoryComponent.PickupBehaviour.Use } && bag.Accepts(this) ? bag : null;
    }

    bool IPressable.CanPress(IPressable.Event e) => PickupInventory(e) != null;
    IPressable.Tooltip? IPressable.GetTooltip(IPressable.Event e) =>
        PickupInventory(e) == null ? null : new(DisplayName, "touch_app", "Pick up");
    bool IPressable.Press(IPressable.Event e)
    {
        var bag = PickupInventory(e);
        if (bag == null) return false;
        var root = GameObject;
        bag.PickupWorldItem(this);
        return Inventory == bag || root.IsDestroyed;
    }
}

/// <summary>Trusted game-provided mappings. Each factory returns a new detached item root.</summary>
public sealed class InventoryCatalog
{
    public Dictionary<string, Func<Node>> ItemFactories { get; } = new(StringComparer.Ordinal);
    public List<BaseAmmoResource> AmmoTypes { get; } = new();
}

public partial class BaseInventoryComponent : Component, Iron.Networking.INetworkListener
{
    public enum InventoryBehaviour { Hotbar, Buckets }
    public enum PickupBehaviour { None, Touch, Use }
    public record struct AmmoGrant(BaseAmmoResource? Type, int Amount);

    [Export] public InventoryBehaviour Behaviour { get; set; }
    [Export] public int MaxSlots { get; set; } = 6;
    [Export] public PickupBehaviour PickupMode { get; set; }
    [Export] public float PickupRadius { get; set; } = 1.2192f;
    [Export] public bool AutoSwitchOnPickup { get; set; } = true;
    [Export] public bool AutoSwitchOnEmpty { get; set; }
    [Export] public bool ManualPumping { get; set; }
    [Export] public bool UsesLoadout { get; set; }
    [Export] public bool GiveOnStart { get; set; } = true;
    public List<Node> StartingItems { get; set; } = new();
    public List<AmmoGrant> StartingAmmo { get; set; } = new();
    [Export] public PackedScene[] StartingScenes { get; set; } = Array.Empty<PackedScene>();

    /// <summary>Display data only. No client prefab paths or gameplay objects are instantiated from a packet.</summary>
    public readonly record struct ItemState(Guid Id, int Slot, int SlotOrder, string DisplayName, int Value,
        bool CanBeDropped, bool ShouldAvoid, string ItemKey = "", int? Clip1 = null, bool IsReloading = false, int? Clip2 = null);
    public sealed record InventorySnapshot(InventoryBehaviour Behaviour, int MaxSlots, Guid ActiveId,
        IReadOnlyList<ItemState> Items, IReadOnlyDictionary<string, int> Ammo);

    private InventorySnapshot? _received;
    /// <summary>True on a peer receiving a networked holder's inventory, including its owning player.</summary>
    public bool IsReplica => _received != null || (Session.IsClient && Session.FindObjectOf(this) != null);
    public event Action<InventorySnapshot>? SnapshotReceived;

    /// <summary>A point-in-time view for HUDs. ActiveId is empty while holstered.</summary>
    public InventorySnapshot Snapshot => _received ?? new InventorySnapshot(Behaviour, MaxSlots,
        ActiveItem?.ItemId ?? Guid.Empty, Array.AsReadOnly(Items.Select(item =>
            new ItemState(item.ItemId, item.Slot, item.SlotOrder, item.DisplayName ?? "", item.Value,
                item.CanBeDropped, item.ShouldAvoid, item.ItemKey ?? "",
                (item as BaseCombatWeapon)?.Clip1, item is BaseCombatWeapon { IsReloading: true },
                (item as BaseCombatWeapon)?.SecondarySnapshot)).ToArray()),
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, int>(new Dictionary<string, int>(_ammo)));

    private static byte[] EncodeInventory(InventorySnapshot state)
    {
        var w = new Iron.Networking.NetWriter();
        bool weapons = state.Items.Any(item => item.Clip1.HasValue);
        bool secondary = state.Items.Any(item => item.Clip2.HasValue);
        w.WriteByte((byte)(secondary ? 4 : weapons ? 3 : 2));
        w.WriteByte((byte)state.Behaviour);
        w.WriteInt32(state.MaxSlots);
        w.WriteGuid(state.ActiveId);
        w.WriteInt32(state.Items.Count);
        foreach (var item in state.Items)
        {
            w.WriteGuid(item.Id);
            w.WriteInt32(item.Slot);
            w.WriteInt32(item.SlotOrder);
            w.WriteString(item.DisplayName);
            w.WriteInt32(item.Value);
            w.WriteBool(item.CanBeDropped);
            w.WriteBool(item.ShouldAvoid);
            w.WriteString(item.ItemKey);
            if (weapons)
            {
                w.WriteBool(item.Clip1.HasValue);
                if (item.Clip1 is int clip)
                {
                    w.WriteInt32(clip);
                    w.WriteBool(item.IsReloading);
                    if (secondary)
                    {
                        w.WriteBool(item.Clip2.HasValue);
                        if (item.Clip2 is int second) w.WriteInt32(second);
                    }
                }
            }
        }
        w.WriteInt32(state.Ammo.Count);
        foreach (var (key, amount) in state.Ammo.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            w.WriteString(key);
            w.WriteInt32(amount);
        }
        return w.ToArray();
    }

    // Keep selection, contents and ammo in one FromHost slot so partial updates cannot leave a dangling selection.
    // The transport already sequences snapshots, retransmits lost changes and supplies the current slot on join.
    [Iron.Networking.HostSync]
    private byte[] InventoryWire
    {
        get => EncodeInventory(Snapshot);
        set
        {
            if (value == null || (Session.IsActive && Session.IsHost)) return;
            InventorySnapshot next;
            try { next = DecodeInventory(new Iron.Networking.NetReader(value)); }
            catch (Iron.Networking.NetReadException) { return; }
            _received = next;
            SnapshotReceived?.Invoke(next);
        }
    }

    private static InventorySnapshot DecodeInventory(Iron.Networking.NetReader r)
    {
        static void Require(bool ok)
        {
            if (!ok) throw new Iron.Networking.NetReadException("Invalid inventory snapshot.");
        }

        int version = r.ReadByte();
        Require(version is 1 or 2 or 3 or 4);
        var behaviour = (InventoryBehaviour)r.ReadByte();
        Require(behaviour is InventoryBehaviour.Hotbar or InventoryBehaviour.Buckets);
        int capacity = r.ReadInt32();
        var active = r.ReadGuid();
        int count = r.ReadInt32();
        // Each item needs at least 31 bytes, including the name prefix.
        Require(count >= 0 && count <= r.Remaining / 31);
        var ids = new HashSet<Guid>();
        var slots = new HashSet<int>();
        var entries = new ItemState[count];
        for (int i = 0; i < count; i++)
        {
            var id = r.ReadGuid();
            int slot = r.ReadInt32();
            Require(id != Guid.Empty && ids.Add(id) && slot >= 0);
            Require(behaviour != InventoryBehaviour.Hotbar || slots.Add(slot));
            entries[i] = new ItemState(id, slot, r.ReadInt32(), r.ReadString() ?? "", r.ReadInt32(), r.ReadBool(), r.ReadBool(),
                version >= 2 ? r.ReadString() ?? "" : "");
            if (version >= 3 && r.ReadBool())
            {
                int clip = r.ReadInt32();
                bool reload = r.ReadBool();
                int? second = version >= 4 && r.ReadBool() ? r.ReadInt32() : null;
                Require(clip >= -1 && second is not < -1 && (!reload || (id == active && (clip >= 0 || second is >= 0))));
                entries[i] = entries[i] with { Clip1 = clip, Clip2 = second, IsReloading = reload };
            }
        }
        Require(active == Guid.Empty || ids.Contains(active));
        int reserves = r.ReadInt32();
        Require(reserves >= 0 && reserves <= r.Remaining / 5);
        var ammo = new Dictionary<string, int>();
        for (int i = 0; i < reserves; i++)
        {
            var key = r.ReadString();
            int amount = r.ReadInt32();
            Require(!string.IsNullOrEmpty(key) && amount >= 0 && ammo.TryAdd(key!, amount));
        }
        Require(r.Remaining == 0);
        return new InventorySnapshot(behaviour, capacity, active, Array.AsReadOnly(entries),
            new System.Collections.ObjectModel.ReadOnlyDictionary<string, int>(ammo));
    }

    /// <summary>Set on each eligible peer to reconstruct live items when that peer becomes host.</summary>
    public InventoryCatalog? MigrationCatalog { get; set; }
    private bool _restored, _restoring;
    private const int SaveLimit = 4 * 1024 * 1024;

    private static void ValidateCatalog(InventorySnapshot state, InventoryCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (state.MaxSlots is < 0 or > 4096 || state.Items.Count > 4096 || state.Ammo.Count > 4096)
            throw new InvalidOperationException("Inventory exceeds the supported save limits.");
        foreach (var item in state.Items)
        {
            if (item.Slot < 0 || item.Slot >= state.MaxSlots)
                throw new InvalidOperationException("Item slot outside inventory capacity.");
            if (string.IsNullOrWhiteSpace(item.ItemKey) ||
                !catalog.ItemFactories.TryGetValue(item.ItemKey, out var factory) || factory == null)
                throw new InvalidOperationException($"Missing inventory factory for '{item.ItemKey}'.");
        }
        var limits = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var type in catalog.AmmoTypes)
        {
            if (!IsInstanceValid(type) || (string.IsNullOrWhiteSpace(type.AmmoId) && string.IsNullOrEmpty(type.ResourcePath)) ||
                !limits.TryAdd(Key(type), type.MaxReserve))
                throw new InvalidOperationException("Ammo requires a unique stable ID or resource path.");
        }
        foreach (var (key, amount) in state.Ammo)
            if (!limits.TryGetValue(key, out int max) || amount < 0 || amount > max)
                throw new InvalidOperationException($"Unknown ammo or invalid reserve for '{key}'.");
    }

    /// <summary>Encode a portable snapshot. Throws if live items or reserves cannot be restored.</summary>
    public byte[] SaveInventory(InventoryCatalog catalog)
    {
        if (!Session.IsHost || IsReplica || _busy)
            throw new InvalidOperationException("Saving requires an idle authoritative inventory.");
        var state = Snapshot;
        ValidateCatalog(state, catalog);
        var bytes = EncodeInventory(state);
        if (bytes.Length > SaveLimit) throw new InvalidOperationException("Inventory save exceeds 4 MiB.");
        DecodeInventory(new Iron.Networking.NetReader(bytes));
        return bytes;
    }

    public bool TryRestoreInventory(byte[] data, InventoryCatalog catalog, out string error)
    {
        error = "Invalid inventory save.";
        if (IsReplica || !Session.IsHost || data == null || data.Length is 0 or > SaveLimit || data[0] is not (2 or 3 or 4)) return false;
        InventorySnapshot state;
        try { state = DecodeInventory(new Iron.Networking.NetReader(data)); }
        catch (Iron.Networking.NetReadException) { return false; }
        if (!data.AsSpan().SequenceEqual(EncodeInventory(state))) return false;
        return RestoreState(state, catalog, out error);
    }

    public bool TryPromoteReplica(InventoryCatalog catalog, out string error)
    {
        error = "Promotion requires a received snapshot and local host authority.";
        return Session.IsHost && _received is { } state && RestoreState(state, catalog, out error);
    }

    void Iron.Networking.INetworkListener.OnBecameHost(Iron.Networking.Connection previousHost)
    {
        if (MigrationCatalog is { } catalog && _received != null && !TryPromoteReplica(catalog, out string error))
            GD.PushWarning($"Cannot promote inventory: {error}");
    }

    private bool RestoreState(InventorySnapshot state, InventoryCatalog catalog, out string error)
    {
        error = "An active, idle inventory is required.";
        if (!Active || _busy || this.IsDestroyed) return false;
        _restoring = _busy = true;
        var roots = new HashSet<Node>();
        var staged = new List<BaseInventoryItem>();
        try
        {
            // Resolve all keys before calling game code. No item or resource paths are loaded from data.
            try
            {
                ValidateCatalog(state, catalog);
                foreach (var entry in state.Items)
                {
                    var root = catalog.ItemFactories[entry.ItemKey]();
                    if (!IsInstanceValid(root) || root.GetParent() != null || root.IsInsideTree() ||
                        root == GameObject || root.IsAncestorOf(GameObject) || !roots.Add(root))
                        throw new InvalidOperationException("Inventory factory must return a fresh detached root.");
                    if (!GameplayExtensions.IsObject(root) || root.GetComponent<BaseInventoryItem>(true) is not { } item ||
                        item is BaseAmmoPickup || !item.Enabled || item.Inventory != null || !CanAttach(item))
                        throw new InvalidOperationException("Expected one enabled inventory item per root.");
                    root.ProcessMode = ProcessModeEnum.Disabled;
                    item.ItemKey = entry.ItemKey;
                    item.ItemId = entry.Id;
                    item.DisplayName = entry.DisplayName;
                    item.SlotOrder = entry.SlotOrder;
                    item.Value = entry.Value;
                    item.CanBeDropped = entry.CanBeDropped;
                    if (item is BaseCombatWeapon gun && entry.Clip1 is int clip)
                        gun.RestoreWeapon(clip, entry.Clip2, entry.IsReloading);
                    else if (entry.Clip1.HasValue || item is BaseCombatWeapon)
                        throw new InvalidOperationException("Weapon factory does not match saved item.");
                    staged.Add(item);
                }
                foreach (var root in roots) root.SetParent(GameObject, false);
                if (!Active || staged.Any(i => !CanAttach(i) || i.GameObject.GetParent() != GameObject ||
                    i.Inventory != null || !i.Enabled))
                    throw new InvalidOperationException("Could not attach restored inventory roots.");
            }
            catch (Exception ex)
            {
                foreach (var root in roots)
                    if (IsInstanceValid(root) && !root.IsQueuedForDeletion()) root.Free();
                error = ex.Message;
                return false;
            }

            // Commit only after every factory and attachment has succeeded.
            Select(null);
            foreach (var old in _items.ToArray())
            {
                var root = Owns(old) ? old.GameObject : null;
                Detach(old, root == null);
                if (IsInstanceValid(root)) root!.Destroy();
            }
            _received = null;
            _restored = true;
            _lastDropped = null;
            _cooldown = _sweep = 0;
            Behaviour = state.Behaviour;
            MaxSlots = state.MaxSlots;
            _ammo.Clear();
            foreach (var (key, amount) in state.Ammo) _ammo.Add(key, amount);
            for (int i = 0; i < staged.Count; i++) Attach(staged[i], state.Items[i].Slot, null);
            Select(staged.FirstOrDefault(i => i.ItemId == state.ActiveId));
            error = "";
            return true;
        }
        finally { _restoring = _busy = false; }
    }

    /// <summary>Only the weapon ID crosses the network. The host resolves aim, hit, cooldown and ammo.</summary>
    [Iron.Networking.Rpc.Host(Iron.Networking.NetFlags.OwnerOnly | Iron.Networking.NetFlags.Reliable)]
    public void RequestFirePrimary(Guid itemId)
    {
        if (Session.IsHost && !IsReplica && ActiveItem is BaseCombatWeapon weapon && weapon.ItemId == itemId)
            weapon.QueuePrimary();
    }

    [Iron.Networking.Rpc.Host(Iron.Networking.NetFlags.OwnerOnly | Iron.Networking.NetFlags.Reliable)]
    public void RequestFireSecondary(Guid itemId)
    {
        if (Session.IsHost && !IsReplica && ActiveItem is BaseCombatWeapon weapon && weapon.ItemId == itemId)
            weapon.QueueSecondary();
    }

    [Iron.Networking.Rpc.Host(Iron.Networking.NetFlags.OwnerOnly | Iron.Networking.NetFlags.Reliable)]
    public void RequestReload(Guid itemId)
    {
        if (Session.IsHost && !IsReplica && ActiveItem is BaseCombatWeapon weapon && weapon.ItemId == itemId)
            weapon.QueueReload();
    }

    /// <summary>Request a selection on the host. An empty ID with allowHolster clears the selection.</summary>
    [Iron.Networking.Rpc.Host(Iron.Networking.NetFlags.OwnerOnly | Iron.Networking.NetFlags.Reliable)]
    public void RequestSwitch(Guid itemId, bool allowHolster)
    {
        if (!Session.IsHost || IsReplica) return;
        if (itemId == Guid.Empty && allowHolster) Switch(null, true);
        else if (Items.FirstOrDefault(i => i.ItemId == itemId) is { } item) Switch(item, allowHolster);
    }

    /// <summary>Reject stale requests if a different item now occupies the slot.</summary>
    [Iron.Networking.Rpc.Host(Iron.Networking.NetFlags.OwnerOnly | Iron.Networking.NetFlags.Reliable)]
    public void RequestMoveSlot(Guid itemId, int fromSlot, int toSlot)
    {
        if (Session.IsHost && !IsReplica && GetSlot(fromSlot)?.ItemId == itemId) MoveSlot(fromSlot, toSlot);
    }

    [Iron.Networking.Rpc.Host(Iron.Networking.NetFlags.OwnerOnly | Iron.Networking.NetFlags.Reliable)]
    public void RequestDrop(Guid itemId)
    {
        if (Session.IsHost && !IsReplica && Items.FirstOrDefault(i => i.ItemId == itemId) is { } item) Drop(item);
    }

    private readonly List<BaseInventoryItem> _items = new();
    private readonly Dictionary<string, int> _ammo = new();
    private BaseInventoryItem? _active;
    private BaseInventoryItem? _lastDropped;
    private double _cooldown, _sweep;
    private bool _busy;

    public event Action<BaseInventoryItem?, BaseInventoryItem?>? ActiveItemChanged;
    public BaseInventoryItem? ActiveItem => Owns(_active) ? _active : null;
    public IEnumerable<BaseInventoryItem> Items => _items.Where(Owns).OrderBy(i => i.Slot).ThenBy(i => i.SlotOrder).ToArray();
    private static bool Live(BaseInventoryItem? item) =>
        IsInstanceValid(item) && !item!.IsDestroyed && item.GameObject is { } root && !root.IsDestroyed;
    private bool Owns(BaseInventoryItem? item) => Live(item) && item!.Inventory == this &&
        item.RootNode == item.GameObject && item.GameObject.GetParent() == GameObject;
    private bool InRange(int slot) => slot >= 0 && slot < MaxSlots;
    public BaseInventoryItem? GetSlot(int slot) => InRange(slot) ? GetSlotItems(slot).FirstOrDefault() : null;
    public IEnumerable<BaseInventoryItem> GetSlotItems(int slot) => Items.Where(i => i.Slot == slot);
    public T? GetItem<T>() where T : class => Items.OfType<T>().FirstOrDefault();
    public bool HasItem<T>() => Items.OfType<T>().Any();

    public int FindEmptySlot()
    {
        var used = Items.Select(i => i.Slot).ToHashSet();
        for (int slot = 0; slot < MaxSlots; ++slot)
            if (!used.Contains(slot)) return slot;
        return -1;
    }

    private int ResolveSlot(BaseInventoryItem item, int slot)
    {
        if (MaxSlots <= 0) return -1;
        if (slot < 0)
        {
            if (Behaviour == InventoryBehaviour.Buckets) return Math.Clamp(item.PreferredSlot, 0, MaxSlots - 1);
            slot = InRange(item.PreferredSlot) && GetSlot(item.PreferredSlot) == null ? item.PreferredSlot : FindEmptySlot();
        }
        return InRange(slot) && (Behaviour == InventoryBehaviour.Buckets || GetSlot(slot) == null) ? slot : -1;
    }

    public virtual BaseInventoryItem? GetBestItem() => Items.Where(i => OnSwitching(i) && i.CanSwitchTo())
        .OrderBy(i => i.ShouldAvoid).ThenByDescending(i => i.Value).FirstOrDefault();

    private static string Key(BaseAmmoResource type) =>
        !string.IsNullOrEmpty(type.AmmoId) ? $"ammo:{type.AmmoId}" :
        string.IsNullOrEmpty(type.ResourcePath) ? $"instance:{type.GetInstanceId()}" : type.ResourcePath;
    public virtual int GetAmmo(BaseAmmoResource? type) =>
        IsInstanceValid(type) ? (_received?.Ammo ?? _ammo).GetValueOrDefault(Key(type!)) : 0;
    public bool HasAmmo(BaseAmmoResource? type, int amount = 1) => GetAmmo(type) >= amount;
    public void SetAmmo(BaseAmmoResource? type, int amount)
    {
        if (!_restoring && !IsReplica && IsInstanceValid(type)) _ammo[Key(type!)] = Math.Max(0, amount);
    }

    public int GiveAmmo(BaseAmmoResource? type, int amount)
    {
        if (_restoring || IsReplica || !IsInstanceValid(type) || amount <= 0) return 0;
        int have = GetAmmo(type);
        if (have >= type!.MaxReserve) return 0;
        int added = Math.Min(amount, type.MaxReserve - have);
        SetAmmo(type, have + added);
        return added;
    }

    public virtual int TakeAmmo(BaseAmmoResource? type, int amount)
    {
        if (_restoring || IsReplica || !IsInstanceValid(type) || amount <= 0) return 0;
        int have = GetAmmo(type);
        int taken = Math.Min(amount, have);
        SetAmmo(type, have - taken);
        return taken;
    }

    protected virtual bool OnAdding(BaseInventoryItem item, int slot) => true;
    protected virtual void OnItemAdded(BaseInventoryItem item) { }
    protected virtual bool OnRemoving(BaseInventoryItem item) => true;
    protected virtual bool OnDropping(BaseInventoryItem item) => true;
    protected virtual void OnItemDropped(BaseInventoryItem item) { }
    protected virtual bool OnSwitching(BaseInventoryItem? item) => true;
    protected virtual bool OnMovingSlot(int fromSlot, int toSlot) => true;

    private void Select(BaseInventoryItem? item)
    {
        var previous = _active;
        if (previous == item) return;
        _active = item;
        if (IsInstanceValid(previous)) previous!.Holster();
        if (Owns(item)) item!.Equip();
        ActiveItemChanged?.Invoke(previous, item);
    }

    public void Switch(BaseInventoryItem? item, bool allowHolster = false)
    {
        if (IsReplica || _busy || !Active || (item == null ? !allowHolster : !Owns(item))) return;
        _busy = true;
        try
        {
            if (!OnSwitching(item)) return;
            if (item == _active)
            {
                if (!allowHolster) return;
                item = null;
            }
            if (item != null && !item.CanSwitchTo()) return;
            if (ActiveItem is { } old && !old.Holstering(item)) return;
            if (item == null || Owns(item)) Select(item);
        }
        finally { _busy = false; }
    }

    public void ForceHolster()
    {
        if (IsReplica || _busy) return;
        _busy = true;
        try { Select(null); }
        finally { _busy = false; }
    }

    public void SwitchToBest()
    {
        if (GetBestItem() is { } best) Switch(best);
    }

    public void MoveSlot(int fromSlot, int toSlot)
    {
        if (IsReplica || _busy || !Active || !InRange(toSlot) || fromSlot == toSlot || GetSlot(fromSlot) is not { } item) return;
        _busy = true;
        try
        {
            if (!OnMovingSlot(fromSlot, toSlot)) return;
            if (Behaviour == InventoryBehaviour.Hotbar && GetSlot(toSlot) is { } other) other.Slot = fromSlot;
            item.Slot = toSlot;
        }
        finally { _busy = false; }
    }

    private bool CanAttach(BaseInventoryItem item) => Live(item) && item.GameObject != GameObject &&
        !item.GameObject.IsAncestorOf(GameObject) && item.GameObject != Scene?.CurrentScene &&
        item.GameObject != Scene?.Root && item.GameObject.GetComponents<BaseInventoryItem>(true).Count() == 1;

    private void Attach(BaseInventoryItem item, int slot, BaseInventoryComponent? from)
    {
        var root = item.GameObject;
        root.SetParent(GameObject, false);
        if (from == null) item.Capture();
        else from._items.Remove(item);
        item.Inventory = this;
        item.Slot = slot;
        _items.Add(item);
        item.SetHeldVisible(false);
        if (root is Node3D spatial) spatial.Transform = new Transform3D(Basis.FromScale(spatial.Scale), Vector3.Zero);
        if (from != null) item.Removed(from);
        item.Added(this);
        OnItemAdded(item);
    }

    public bool Add(BaseInventoryItem item, int slot = -1)
    {
        if (IsReplica || _busy || !Active || !CanAttach(item) || item.Inventory != null) return false;
        _busy = true;
        try
        {
            if (!item.Adding(this) || !Live(item) || item.Inventory != null) return false;
            slot = ResolveSlot(item, slot);
            if (slot < 0 || !OnAdding(item, slot) || !CanAttach(item) || item.Inventory != null) return false;
            Attach(item, slot, null);
            return Owns(item);
        }
        finally { _busy = false; }
    }

    public bool Transfer(BaseInventoryItem item, BaseInventoryComponent to, int slot = -1)
    {
        if (IsReplica || _busy || !Active || !Owns(item) || !IsInstanceValid(to) || to == this || !to.Active ||
            to.IsReplica || to._busy || to.IsDestroyed || !to.CanAttach(item)) return false;
        _busy = to._busy = true;
        try
        {
            slot = to.ResolveSlot(item, slot);
            if (slot < 0 || !OnRemoving(item) || !to.OnAdding(item, slot) || !item.Adding(to) || !Owns(item))
                return false;
            if (_active == item) Select(null);
            if (!Owns(item) || !to.CanAttach(item)) return false;
            to.Attach(item, slot, this);
        }
        finally { _busy = to._busy = false; }
        SwitchToBest();
        return true;
    }

    private void Detach(BaseInventoryItem item, bool restore)
    {
        if (_active == item) Select(null);
        _items.Remove(item);
        if (!IsInstanceValid(item)) return;
        item.Inventory = null;
        item.Slot = -1;
        if (restore) item.Restore();
        item.Removed(this);
    }

    public void Remove(BaseInventoryItem item)
    {
        if (IsReplica || _busy || !Active || !Owns(item)) return;
        _busy = true;
        try
        {
            if (!OnRemoving(item) || !Owns(item)) return;
            var root = item.GameObject;
            Detach(item, false);
            root.Destroy();
        }
        finally { _busy = false; }
        SwitchToBest();
    }

    public void Drop(BaseInventoryItem item)
    {
        if (IsReplica || _busy || !Active || !Owns(item) || !item.CanBeDropped || Scene?.CurrentScene == null) return;
        _busy = true;
        try
        {
            if (!OnDropping(item) || !item.Dropping() || !Owns(item)) return;
            var root = item.GameObject;
            if (_active == item) Select(null);
            root.SetParent(null);
            Detach(item, true);
            if (root is RigidBody3D { Freeze: false } rigid)
                rigid.LinearVelocity += -rigid.GlobalBasis.Z.Normalized() * 3.81f + Vector3.Up * 2.54f;
            _lastDropped = item;
            _cooldown = 2;
            OnItemDropped(item);
        }
        finally { _busy = false; }
        SwitchToBest();
    }

    private BaseInventoryItem? ReceiveClone(Node? clone, int slot)
    {
        if (clone == null) return null;
        var item = clone.GetComponent<BaseInventoryItem>(true);
        if (item != null && Add(item, slot)) return item;
        if (!clone.IsDestroyed) clone.Destroy();
        return null;
    }

    private CloneConfig SpawnConfig => new(Transform3D.Identity, GameObject, false);
    public BaseInventoryItem? Pickup(Node prefab, int slot = -1) =>
        Active && !IsReplica && !_busy && IsInstanceValid(prefab) ? ReceiveClone(prefab.Clone(SpawnConfig), slot) : null;
    public BaseInventoryItem? Pickup(PackedScene prefab, int slot = -1) =>
        Active && !IsReplica && !_busy && IsInstanceValid(prefab) && prefab.CanInstantiate() ? ReceiveClone(prefab.Clone(SpawnConfig), slot) : null;
    public BaseInventoryItem? Pickup(string prefabPath, int slot = -1) =>
        Active && !IsReplica && !_busy ? ReceiveClone(Iron.Gameplay.GameObject.Clone(prefabPath, SpawnConfig), slot) : null;

    public void GiveLoadout()
    {
        if (IsReplica || !Active || _busy) return;
        foreach (var prefab in StartingItems.ToArray()) Pickup(prefab);
        foreach (var scene in StartingScenes) Pickup(scene);
        foreach (var grant in StartingAmmo) GiveAmmo(grant.Type, grant.Amount);
        if (ActiveItem == null) SwitchToBest();
    }

    protected virtual bool ShouldAutoSwitchTo(BaseInventoryItem item) =>
        AutoSwitchOnPickup && !item.ShouldAvoid && ActiveItem is { } current && item.Value > current.Value;
    protected virtual bool CanPickupWorldItem(BaseInventoryItem item) =>
        item.Inventory == null && item.CanPickup(this) && (item != _lastDropped || _cooldown <= 0);
    internal bool Accepts(BaseInventoryItem item) => Active && !IsReplica && !_busy && Live(item) && CanPickupWorldItem(item);
    public virtual void PickupWorldItem(BaseInventoryItem item)
    {
        if (!Accepts(item) || !Add(item)) return;
        if (ActiveItem == null) SwitchToBest();
        else if (ShouldAutoSwitchTo(item)) Switch(item);
    }

    public void Pump()
    {
        if (!IsReplica && Active && ActiveItem is { Active: true } item) item.Control();
    }

    protected override void OnStart()
    {
        if (!_restored && UsesLoadout && GiveOnStart) GiveLoadout();
    }

    protected override void OnUpdate()
    {
        if (!ManualPumping) Pump();
    }

    protected override void OnFixedUpdate()
    {
        if (IsReplica) return;
        // A holder can lose an item through native deletion or outside reparenting.
        bool replace = _active != null && !Owns(_active);
        _busy = true;
        try
        {
            for (int i = _items.Count - 1; i >= 0; --i)
                if (!Owns(_items[i])) Detach(_items[i], true);
        }
        finally { _busy = false; }
        if (replace) SwitchToBest();
        if (AutoSwitchOnEmpty && ActiveItem is { ShouldAvoid: true } && GetBestItem() is { ShouldAvoid: false } best)
            Switch(best);

        _cooldown -= Delta;
        if (_cooldown <= 0) _lastDropped = null;
        if (PickupMode != PickupBehaviour.Touch || GameObject is not Node3D owner ||
            !(PickupRadius > 0) || !float.IsFinite(PickupRadius)) return;
        _sweep -= Delta;
        if (_sweep > 0) return;
        _sweep = 0.25;
        var at = owner.GlobalPosition;
        var hits = owner.GetWorld3D().Trace.Sphere(PickupRadius, at, at).HitTriggers().IgnoreGameObjectHierarchy(owner).RunAll();
        var seen = new HashSet<BaseInventoryItem>();
        foreach (var hit in hits)
            if (hit.GameObject?.GetComponentInParent<BaseInventoryItem>() is { } item && seen.Add(item))
                PickupWorldItem(item);
    }

    protected override void OnDisabled() => ForceHolster();

    protected override void OnDestroy()
    {
        _busy = true;
        foreach (var item in _items.ToArray()) Detach(item, true);
    }
}

/// <summary>
/// Inventory weapon with host-authoritative hitscan. Distances are metres, delays are game seconds.
/// Queue input through the inventory RPCs. FirePrimary runs synchronously during a physics tick.
/// </summary>
public partial class BaseCombatWeapon : BaseInventoryItem
{
    [Export] public bool UsesAmmo { get; set; } = true;
    [Export] public bool UsesClips { get; set; } = true;
    [Export] public int ClipMaxSize { get; set; } = 30;
    [Export] public int StartingAmmo { get; set; }
    [Export] public BaseAmmoResource? PrimaryAmmoType { get; set; }
    [Export] public int Clip1 { get; set; } = -1;
    public enum SecondaryMode { Disabled, Shared, Independent }
    [Export] public SecondaryMode SecondaryFire { get; set; }
    [Export] public BaseAmmoResource? SecondaryAmmoType { get; set; }
    [Export] public int SecondaryClipSize { get; set; } = -1;
    [Export] public int SecondaryDefaultClip { get; set; } = -1;
    [Export] public int Clip2 { get; set; } = -1;
    [Export] public float SecondaryDelay { get; set; } = 0.5f;
    [Export] public float SecondaryDamage { get; set; } = 12;
    [Export] public int Pellets { get; set; } = 1;
    [Export] public int SecondaryPellets { get; set; } = 1;
    [Export] public Vector2 Spread { get; set; }
    [Export] public Vector2 SecondarySpread { get; set; }
    [Export] public float PrimaryDelay { get; set; } = 0.1f;
    [Export] public float DeployTime { get; set; } = 0.5f;
    [Export] public float ReloadTime { get; set; } = 2;
    [Export] public bool IncrementalReloading { get; set; }
    [Export] public float ReloadStartTime { get; set; }
    [Export] public float FirstShellReloadTime { get; set; }
    [Export] public bool CanCancelReload { get; set; } = true;
    [Export] public bool AutoReload { get; set; } = true;
    [Export] public float Damage { get; set; } = 12;
    [Export] public float Range { get; set; } = 104;
    [Export] public float Radius { get; set; }
    [Export] public float Force { get; set; }
    [Export(PropertyHint.Layers3DPhysics)] public uint HitMask { get; set; } = uint.MaxValue;
    [Export] public Node3D? AimSource { get; set; }

    public int PrimaryClipSize => UsesAmmo && UsesClips ? Math.Max(0, ClipMaxSize) : -1;
    public bool UsesPrimaryClip => PrimaryClipSize >= 0;
    public int Ammo1 => PrimaryAmmoType == null ? int.MaxValue : Inventory?.GetAmmo(PrimaryAmmoType) ?? 0;
    public int MaxReserveAmmo => PrimaryAmmoType?.MaxReserve ?? 0;
    private bool Independent => SecondaryFire == SecondaryMode.Independent;
    public bool UsesSecondaryClip => Independent && UsesAmmo && SecondaryClipSize >= 0;
    public int Ammo2 => !Independent ? Ammo1 : SecondaryAmmoType == null ? int.MaxValue : Inventory?.GetAmmo(SecondaryAmmoType) ?? 0;
    internal int? SecondarySnapshot => Independent ? Clip2 : null;
    public override bool ShouldAvoid => UsesAmmo && !HasPrimaryAmmo() && Ammo1 <= 0 &&
        (!Independent || (!HasSecondaryAmmo() && Ammo2 <= 0));
    public bool IsReloading { get; private set; }
    public event Action<SceneTraceResult>? Shot;
    private bool _seeded, _firstShell, _pendingFire, _pendingSecondary, _pendingReload, _resumeReload, _firing;
    private double _fireDelay, _secondaryDelay, _reloadDelay;
    private bool ReadyToControl => Session.IsHost && Active && IsActive && !this.IsDestroyed &&
        Inventory is { Active: true, IsReplica: false } bag && !bag.IsDestroyed && bag.GameObject is Node3D;
    private static double Delay(float delay) => float.IsFinite(delay) ? Math.Max(0, delay) : 0;

    protected override void OnAdded(BaseInventoryComponent inventory)
    {
        Clip1 = Clip1 < 0 ? PrimaryClipSize : Math.Min(Clip1, PrimaryClipSize);
        if (UsesSecondaryClip && Clip2 < 0)
            Clip2 = SecondaryDefaultClip < 0 ? SecondaryClipSize : Math.Min(SecondaryDefaultClip, SecondaryClipSize);
        else Clip2 = UsesSecondaryClip ? Math.Min(Clip2, SecondaryClipSize) : -1;
        if (_seeded) return;
        _seeded = true;
        if (UsesAmmo && PrimaryAmmoType != null && StartingAmmo > 0 && !inventory.HasAmmo(PrimaryAmmoType))
            inventory.GiveAmmo(PrimaryAmmoType, StartingAmmo);
    }

    internal void RestoreWeapon(int clip, int? second, bool reload)
    {
        if (UsesPrimaryClip ? clip < 0 || clip > PrimaryClipSize : clip != -1)
            throw new InvalidOperationException("Saved magazine does not fit this weapon.");
        if (Independent != second.HasValue || (Independent &&
            (UsesSecondaryClip ? second is < 0 || second > SecondaryClipSize : second != -1)))
            throw new InvalidOperationException("Saved secondary magazine does not fit this weapon.");
        Clip2 = second ?? -1;
        Clip1 = clip;
        _seeded = true;
        _resumeReload = reload;
    }

    protected override void OnEquipped()
    {
        _fireDelay = Math.Max(_fireDelay, Delay(DeployTime));
        _secondaryDelay = Math.Max(_secondaryDelay, Delay(DeployTime));
        if (_resumeReload)
        {
            _resumeReload = false;
            Reload();
        }
    }

    protected override void OnDisabled()
    {
        _pendingFire = _pendingSecondary = _pendingReload = false;
        CancelReload();
    }

    public virtual bool HasPrimaryAmmo() => !UsesAmmo || (UsesPrimaryClip ? Clip1 > 0 : Ammo1 > 0);

    private int TakeReserve(int amount) =>
        PrimaryAmmoType == null ? amount : Inventory!.TakeAmmo(PrimaryAmmoType, amount);

    public bool TakePrimaryAmmo(int amount = 1)
    {
        if (!ReadyToControl || amount <= 0) return false;
        if (!UsesAmmo) return true;
        if (!UsesPrimaryClip) return Ammo1 >= amount && TakeReserve(amount) == amount;
        if (Clip1 < amount) return false;
        Clip1 -= amount;
        return true;
    }

    public virtual bool HasSecondaryAmmo() => SecondaryFire switch
    {
        SecondaryMode.Shared => HasPrimaryAmmo(),
        SecondaryMode.Independent => !UsesAmmo || (UsesSecondaryClip ? Clip2 > 0 : Ammo2 > 0),
        _ => false
    };

    private int TakeSecondaryReserve(int amount) =>
        SecondaryAmmoType == null ? amount : Inventory!.TakeAmmo(SecondaryAmmoType, amount);

    public bool TakeSecondaryAmmo(int amount = 1)
    {
        if (SecondaryFire == SecondaryMode.Shared) return TakePrimaryAmmo(amount);
        if (!Independent || !ReadyToControl || amount <= 0) return false;
        if (!UsesAmmo) return true;
        if (!UsesSecondaryClip) return Ammo2 >= amount && TakeSecondaryReserve(amount) == amount;
        if (Clip2 < amount) return false;
        Clip2 -= amount;
        return true;
    }

    private bool NeedsPrimary => UsesPrimaryClip && Clip1 >= 0 && Clip1 < PrimaryClipSize && Ammo1 > 0;
    private bool NeedsSecondary => UsesSecondaryClip && Clip2 >= 0 && Clip2 < SecondaryClipSize && Ammo2 > 0;
    public virtual bool CanReload() => ReadyToControl && !IsReloading && (NeedsPrimary || NeedsSecondary);

    public void Reload()
    {
        if (!ReadyToControl || !CanReload()) return;
        IsReloading = true;
        _firstShell = true;
        _reloadDelay = Delay(NeedsPrimary && IncrementalReloading && ReloadStartTime > 0 ? ReloadStartTime : ReloadTime);
        OnReloadStarted();
    }

    public void CancelReload()
    {
        if (!IsReloading) return;
        IsReloading = false;
        OnReloadCancelled();
    }

    protected virtual void OnReloadStarted() { }
    protected virtual void OnReloadInserted() { }
    protected virtual void OnReloadFinished() { }
    protected virtual void OnReloadCancelled() { }

    private void AdvanceReload()
    {
        if (!IsReloading || (_reloadDelay -= Delta) > 0) return;
        int needed = PrimaryClipSize - Clip1;
        if (NeedsPrimary)
        {
            int added = TakeReserve(IncrementalReloading ? 1 : needed);
            Clip1 += added;
            if (IncrementalReloading && added > 0)
            {
                _reloadDelay = Delay(ReloadTime) + (_firstShell ? Delay(FirstShellReloadTime) : 0);
                _firstShell = false;
                OnReloadInserted();
                if (!IsReloading || (Clip1 < PrimaryClipSize && Ammo1 > 0)) return;
            }
        }
        // Recheck the reserve after primary loading. The two magazines may share one ammo type.
        if (NeedsSecondary) Clip2 += TakeSecondaryReserve(SecondaryClipSize - Clip2);
        IsReloading = false;
        OnReloadFinished();
    }

    internal void QueuePrimary() { if (ReadyToControl) _pendingFire = true; }
    internal void QueueSecondary() { if (ReadyToControl && SecondaryFire != SecondaryMode.Disabled) _pendingSecondary = true; }
    internal void QueueReload() { if (ReadyToControl) _pendingReload = true; }

    protected override void OnFixedUpdate()
    {
        if (!ReadyToControl) return;
        _fireDelay = Math.Max(0, _fireDelay - Delta);
        _secondaryDelay = Math.Max(0, _secondaryDelay - Delta);
        AdvanceReload();
        bool reload = _pendingReload, fire = _pendingFire, secondary = _pendingSecondary;
        _pendingFire = _pendingSecondary = _pendingReload = false;
        if (reload) Reload();
        if (fire) FirePrimary();
        if (secondary) FireSecondary();
    }

    public virtual bool CanPrimaryAttack() => ReadyToControl && !_firing && _fireDelay <= 0 &&
        HasPrimaryAmmo() && (!IsReloading || CanCancelReload);

    public virtual bool CanSecondaryAttack() => ReadyToControl && !_firing && _secondaryDelay <= 0 &&
        HasSecondaryAmmo() && (!IsReloading || CanCancelReload);

    public virtual Transform3D AimTransform
    {
        get
        {
            if (IsInstanceValid(AimSource) && AimSource!.IsInsideTree()) return AimSource.GlobalTransform;
            var holder = (Node3D)Inventory!.GameObject;
            return holder.GetComponent<PlayerController>()?.EyeTransform ?? holder.GlobalTransform;
        }
    }

    public virtual void DryFire()
    {
        _fireDelay = 0.15;
        if (AutoReload) Reload();
    }

    public bool FirePrimary() => Fire(false);
    public bool FireSecondary() => Fire(true);

    private bool Fire(bool secondary)
    {
        if (!Engine.IsInPhysicsFrame() || !ReadyToControl || _firing ||
            (secondary ? SecondaryFire == SecondaryMode.Disabled || _secondaryDelay > 0 : _fireDelay > 0)) return false;
        if (!(secondary ? HasSecondaryAmmo() : HasPrimaryAmmo()))
        {
            if (IsReloading) return false;
            if (!secondary) DryFire();
            else
            {
                _secondaryDelay = 0.15;
                if (AutoReload) Reload();
            }
            return false;
        }
        int count = secondary ? SecondaryPellets : Pellets;
        var spread = secondary ? SecondarySpread : Spread;
        float damage = secondary ? SecondaryDamage : Damage;
        if (!(secondary ? CanSecondaryAttack() : CanPrimaryAttack()) || count is < 1 or > 128 ||
            !spread.IsFinite() || spread.X is < 0 or >= 90 || spread.Y is < 0 or >= 90 ||
            !float.IsFinite(Range) || Range <= 0 || !float.IsFinite(Radius) ||
            Radius < 0 || !float.IsFinite(damage) || damage < 0 || !float.IsFinite(Force)) return false;
        var aim = AimTransform;
        var forward = -aim.Basis.Z.Normalized();
        if (!(aim.Origin + forward * Range).IsFinite() || !forward.IsNormalized()) return false;
        var right = forward.Cross(aim.Basis.Y).Normalized();
        if (spread != Vector2.Zero && !right.IsNormalized()) return false;
        var up = right.Cross(forward);
        _firing = true;
        try
        {
            CancelReload();
            if (!(secondary ? TakeSecondaryAmmo() : TakePrimaryAmmo())) return false;
            if (secondary) _secondaryDelay = Delay(SecondaryDelay);
            else _fireDelay = Delay(PrimaryDelay);
            var holder = (Node3D)Inventory!.GameObject;
            var weapon = GameObject;
            var trace = holder.GetWorld3D().Trace.WithMask(HitMask).IgnoreGameObjectHierarchy(holder);
            // Resolve the entire volley against the same scene before damage hooks can move colliders.
            var hits = new SceneTraceResult[count];
            for (int i = 0; i < count; i++)
            {
                var direction = forward;
                if (spread != Vector2.Zero)
                {
                    float angle = GD.Randf() * Mathf.Tau;
                    float r = Mathf.Sqrt(GD.Randf());
                    float x = r * Mathf.Cos(angle) * Mathf.Tan(Mathf.DegToRad(spread.X));
                    float y = r * Mathf.Sin(angle) * Mathf.Tan(Mathf.DegToRad(spread.Y));
                    direction = (forward + right * x + up * y).Normalized();
                }
                var end = aim.Origin + direction * Range;
                hits[i] = (Radius > 0 ? trace.Sphere(Radius, aim.Origin, end) : trace.Ray(aim.Origin, end)).Run();
            }
            foreach (var hit in hits)
            {
                if (hit.Hit && hit.GameObject is { } target)
                {
                    var info = new DamageInfo(damage, holder, weapon, target)
                    {
                        Origin = aim.Origin, Position = hit.HitPosition, Normal = hit.Normal, Impulse = hit.Direction * Force
                    };
                    info.Tags.Add("bullet");
                    if (count > 1) info.Tags.Add("buckshot");
                    if (secondary) info.Tags.Add("secondary");
                    target.TraceAttack(info);
                }
                Shot?.Invoke(hit);
            }
            return true;
        }
        finally { _firing = false; }
    }
}
