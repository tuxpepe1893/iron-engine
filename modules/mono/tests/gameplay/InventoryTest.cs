using Godot;
using Iron.Gameplay;
using System;
using System.Linq;
using Bag = Iron.Gameplay.BaseInventoryComponent;
using Item = Iron.Gameplay.BaseInventoryItem;

public partial class InventoryTest : Node
{
    private partial class Tool : BaseInventoryItem
    {
        public bool Locked, Empty, BlockDrop;
        public int Equips, Stows, AddedCount, RemovedCount, Controls;
        public override bool ShouldAvoid => Empty;
        protected override bool OnHolstering(Item next) => !Locked;
        protected override bool OnDrop() => !BlockDrop;
        protected override void OnAdded(Bag owner) => AddedCount++;
        protected override void OnRemoved(Bag owner) => RemovedCount++;
        protected override void OnEquipped() => Equips++;
        protected override void OnHolstered() => Stows++;
        protected override void OnControl() => Controls++;
    }

    private int _tick;
    private Bag _hotbar, _touch, _loadout;
    private Tool _weak, _strong, _near;
    private BaseAmmoResource _type;

    private T Spawn<T>(float x = 20) where T : Component, new()
    {
        var node = new Node3D { Position = Vector3.Right * x };
        AddChild(node);
        return node.AddComponent<T>();
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public override void _Ready()
    {
        _type = new BaseAmmoResource { MaxReserve = 10 };
        _loadout = Spawn<Bag>();
        _loadout.UsesLoadout = true;
        _loadout.StartingItems.Add(Spawn<Tool>().GameObject);
        _loadout.StartingAmmo.Add(new Bag.AmmoGrant(_type, 6));
        _hotbar = Spawn<Bag>();
        _hotbar.MaxSlots = 2;
        _hotbar.ManualPumping = true;
        _hotbar.PickupMode = Bag.PickupBehaviour.Use;
        _touch = Spawn<Bag>(0);
        _touch.PickupMode = Bag.PickupBehaviour.Touch;
        var pickup = new StaticBody3D { Position = Vector3.Right * 0.5f, CollisionLayer = 4, CollisionMask = 8 };
        pickup.AddChild(new CollisionShape3D { Shape = new BoxShape3D() });
        AddChild(pickup);
        _near = pickup.AddComponent<Tool>();
        _weak = Spawn<Tool>();
        _weak.PreferredSlot = 1;
        _strong = Spawn<Tool>();
        _strong.PreferredSlot = 1;
        _strong.Value = 10;
    }

    private void Exercise()
    {
        Check(_loadout.ActiveItem is Tool && _loadout.GetAmmo(_type) == 6 &&
            _loadout.ActiveItem.GameObject != _loadout.StartingItems[0], "Loadout clones items and grants ammo on start");
        var source = _hotbar.GameObject.AddComponent<PressController>();
        source.Automatic = false;
        int changes = 0;
        _hotbar.ActiveItemChanged += (old, next) => changes++;
        Check(source.StartPressing(_weak) && source.Pressed == null && _weak.IsActive && _weak.Slot == 1, "One-shot use pickup");
        _hotbar.PickupWorldItem(_strong);
        Check(changes == 2 && _weak.Stows == 1 && !_weak.Active && _strong.IsActive &&
            _strong.Slot == 0 && _hotbar.GetItem<Tool>() == _strong && _hotbar.FindEmptySlot() == -1, "Hotbar fallback and best selection");
        Check(!_hotbar.Add(_strong) && !_touch.Add(_weak) && !_hotbar.Add(Spawn<Tool>()), "Reject duplicate, foreign and full");
        _hotbar.MoveSlot(0, 1);
        Check(_weak.Slot == 0 && _strong.Slot == 1 && _hotbar.GetSlot(1) == _strong, "Swap slots");
        _strong.Locked = true;
        _hotbar.Switch(_weak);
        _hotbar.Pump();
        Check(_strong.Controls == 1 && _weak.Controls == 0 && _strong.IsActive, "Holster veto and active control");
        _hotbar.ForceHolster();
        Check(_hotbar.ActiveItem == null && !_strong.Active, "Forced holster bypasses veto");
        _strong.Locked = false;
        _hotbar.SwitchToBest();
        var target = Spawn<Bag>();
        target.MaxSlots = 1;
        var first = Spawn<Tool>();
        first.SlotOrder = 5;
        Check(target.Add(first) && !_hotbar.Transfer(_strong, target) && _strong.IsActive, "Failed transfer leaves owner intact");
        target.Behaviour = Bag.InventoryBehaviour.Buckets;
        Check(_hotbar.Transfer(_strong, target) && _strong.Inventory == target && _strong.AddedCount == 2 &&
            _strong.RemovedCount == 1 && _weak.IsActive && !_strong.Active, "Transfer lifecycle");
        Check(target.GetSlotItems(0).SequenceEqual(new Item[] { _strong, first }), "Ordered bucket");
        target.SwitchToBest();
        _strong.BlockDrop = true;
        target.Drop(_strong);
        Check(_strong.IsActive && _strong.Inventory == target, "Refused drop");
        _strong.BlockDrop = false;
        target.Drop(_strong);
        target.PickupWorldItem(_strong);
        Check(_strong.Inventory == null && _strong.Slot == -1 && _strong.Active && _strong.GameObject.GetParent() == this &&
            first.IsActive, "Drop restores world state and starts cooldown");
        target.Remove(first);
        Check(!target.Items.Any() && first.GameObject.IsDestroyed && target.ActiveItem == null, "Remove destroys item");

        _hotbar.PickupWorldItem(_strong);
        var ammo = Spawn<BaseAmmoPickup>();
        ammo.AmmoType = _type;
        ammo.Amount = 20;
        Check(source.StartPressing(ammo) && ammo.GameObject.IsDestroyed && _hotbar.GetAmmo(_type) == 10 &&
            _hotbar.Items.Count() == 2, "Ammo consumes no slot");
        Check(_hotbar.GiveAmmo(_type, 1) == 0 && _hotbar.TakeAmmo(_type, 4) == 4 &&
            _hotbar.GiveAmmo(_type, int.MaxValue) == 4 && _hotbar.TakeAmmo(_type, 100) == 10, "Reserve clamps");
        _hotbar.SetAmmo(_type, -10);
        Check(!_hotbar.HasAmmo(_type), "No negative reserves");
        _hotbar.AutoSwitchOnEmpty = true;
        _strong.Empty = true;

        var collider = (StaticBody3D)_near.GameObject;
        Check(_near.Inventory == _touch && collider.CollisionLayer == 0 && collider.CollisionMask == 0, "Touch pickup mutes collisions");
        _touch.Drop(_near);
        Check(collider.CollisionLayer == 4 && collider.CollisionMask == 8, "Restore world collisions");
    }

    public override void _PhysicsProcess(double delta)
    {
        try
        {
            switch (++_tick)
            {
                case 21:
                    Exercise();
                    break;
                case 24:
                    Check(_weak.IsActive && !_strong.IsActive, "Avoid empty items");
                    _weak.GameObject.QueueFree();
                    break;
                case 28:
                    Check(_strong.IsActive && _hotbar.Items.Single() == _strong, "Recover from external deletion");
                    _hotbar.Enabled = false;
                    Check(!_strong.Active && _hotbar.ActiveItem == null, "Disabling holsters the selection");
                    _hotbar.Enabled = true;
                    _hotbar.SwitchToBest();
                    Check(_strong.IsActive, "Inventory survives disable");
                    GD.Print("IRON_GAMEPLAY_INVENTORY_PASS");
                    GetTree().Quit();
                    break;
            }
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
    }
}
