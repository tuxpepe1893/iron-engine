using Godot;
using Iron.Gameplay;
using Iron.Networking;
using System;
using System.Linq;
using Bag = Iron.Gameplay.BaseInventoryComponent;
using Item = Iron.Gameplay.BaseInventoryItem;

public partial class PersistenceTest : Node
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private static Node Factory()
    {
        var root = new Node3D();
        root.AddComponent<Item>();
        return root;
    }

    private Bag Holder()
    {
        var holder = new Node3D();
        AddChild(holder);
        return holder.AddComponent<Bag>();
    }

    public override async void _Ready()
    {
        try
        {
            var bag = Holder();
            bag.Behaviour = Bag.InventoryBehaviour.Buckets;
            bag.MaxSlots = 4;
            var ammo = new BaseAmmoResource { AmmoId = "cells", MaxReserve = 32 };
            var catalog = new InventoryCatalog();
            catalog.AmmoTypes.Add(new BaseAmmoResource { AmmoId = "cells", MaxReserve = 32 });
            catalog.ItemFactories.Add("lamp", Factory);
            catalog.ItemFactories.Add("medkit", Factory);
            var lamp = Factory().GetComponent<Item>(true);
            lamp.ItemKey = "lamp";
            lamp.DisplayName = "Lampe éclair";
            lamp.SlotOrder = -2;
            lamp.CanBeDropped = false;
            var kit = Factory().GetComponent<Item>(true);
            kit.ItemKey = "medkit";
            kit.Value = 5;
            Check(bag.Add(kit, 2) && bag.Add(lamp, 2), "Seed shared slot");
            bag.Switch(lamp);
            bag.SetAmmo(ammo, 17);
            var id = lamp.ItemId;
            byte[] save = bag.SaveInventory(catalog);
            bag.Switch(kit);
            bag.TakeAmmo(ammo, 4);

            void Reject(byte[] data)
            {
                Check(!bag.TryRestoreInventory(data, catalog, out var reason) && reason.Length > 0,
                    "Invalid save or catalog rejected");
                Check(bag.ActiveItem == kit && kit.Inventory == bag && bag.Items.Count() == 2 &&
                    bag.GetAmmo(ammo) == 13, "Failure preserved live items and ammo");
            }

            Reject(save[..^1]);
            Reject(save.Append((byte)0).ToArray());
            var invalid = save.ToArray();
            invalid[0] = 99;
            Reject(invalid);
            invalid = save.ToArray();
            invalid[1] = 0; // Shared slot is invalid in hotbar mode.
            Reject(invalid);
            invalid = save.ToArray();
            invalid[2] = 1; // Capacity below occupied slot.
            Reject(invalid);
            catalog.AmmoTypes[0].MaxReserve = 16;
            Reject(save);
            catalog.AmmoTypes[0].MaxReserve = 32;
            catalog.ItemFactories.Remove("medkit");
            Reject(save);
            Node staged = null;
            catalog.ItemFactories["lamp"] = () => staged = Factory();
            catalog.ItemFactories["medkit"] = () => throw new Exception("Scene unavailable");
            Reject(save);
            Check(!IsInstanceValid(staged), "Detached staged item freed on factory failure");
            catalog.ItemFactories["medkit"] = () => kit.GameObject;
            Reject(save);
            catalog.ItemFactories["medkit"] = Factory;
            catalog.ItemFactories["lamp"] = Factory;
            bag.UsesLoadout = true;
            bag.StartingAmmo.Add(new(ammo, 7));
            bag.ForceHolster();
            bag.MaxSlots = 6;
            bag.Behaviour = Bag.InventoryBehaviour.Hotbar;
            Check(bag.TryRestoreInventory(save, catalog, out var error), error);
            Check(bag.ActiveItem != lamp && bag.ActiveItem?.ItemId == id &&
                bag.ActiveItem.GameObject.GetParent() == bag.GameObject && bag.ActiveItem.Active &&
                bag.ActiveItem.DisplayName == "Lampe éclair" && !bag.ActiveItem.CanBeDropped &&
                bag.GetSlotItems(2).Last().Value == 5 && !bag.GetSlotItems(2).Last().Active &&
                bag.MaxSlots == 4 && bag.Behaviour == Bag.InventoryBehaviour.Buckets &&
                save.SequenceEqual(bag.SaveInventory(catalog)), "Restored ownership, equip state, IDs, metadata and ammo");

            var replica = Holder();
            var member = NetworkTypeRegistry.GetSyncMembers(typeof(Bag)).Single(m => m.Name == "InventoryWire");
            var writer = new NetWriter();
            member.Write(bag, writer);
            member.Read(replica, new NetReader(writer.ToArray()));
            Check(!replica.TryRestoreInventory(save, catalog, out _) &&
                !replica.TryPromoteReplica(new InventoryCatalog(), out _) && replica.IsReplica &&
                replica.Snapshot.ActiveId == id, "Unmapped replica remains readable");
            replica.MigrationCatalog = catalog;
            ((INetworkListener)replica).OnBecameHost(null!);
            Check(!replica.IsReplica && replica.ActiveItem?.ItemId == id &&
                replica.TakeAmmo(ammo, 2) == 2 && replica.GetAmmo(ammo) == 15, "Host promotion restores live controls");
            replica.ForceHolster();
            var holstered = replica.SaveInventory(catalog);
            replica.SwitchToBest();
            Check(replica.TryRestoreInventory(holstered, catalog, out error) && replica.ActiveItem == null,
                "Holstered selection preserved");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(!IsInstanceValid(lamp) && bag.GetAmmo(ammo) == 17, "Old roots freed and starting grants suppressed");
            GD.Print("IRON_GAMEPLAY_PERSISTENCE_PASS");
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
    }
}
