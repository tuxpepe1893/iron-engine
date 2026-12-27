using Godot;
using Iron.Gameplay;
using Iron.Networking;
using System;
using System.Linq;
using Bag = Iron.Gameplay.BaseInventoryComponent;
using Item = Iron.Gameplay.BaseInventoryItem;

public partial class ReplicationTest : Node
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private T Spawn<T>() where T : Component, new()
    {
        var node = new Node3D();
        AddChild(node);
        return node.AddComponent<T>();
    }

    // Exercise the source generator's actual send and receive accessors in a single process.
    private static void Deliver(Bag host, Bag client, SyncMemberInfo member)
    {
        var writer = new NetWriter();
        member.Write(host, writer);
        var reader = new NetReader(writer.ToArray());
        member.Read(client, reader);
        Check(reader.Remaining == 0, "Snapshot consumed the slot exactly");
    }

    private static void Request(Bag host, string name, Guid itemId, params int[] slots)
    {
        var rpc = NetworkTypeRegistry.FindRpc(typeof(Bag).GetMethod(name));
        Check(rpc != null && rpc.Mode == RpcMode.Host && rpc.Flags.HasFlag(NetFlags.OwnerOnly) &&
            rpc.Flags.HasFlag(NetFlags.Reliable), "Host-only execution and reliable owner request");
        var writer = new NetWriter();
        writer.WriteGuid(itemId);
        if (name == "RequestSwitch") writer.WriteBool(true);
        foreach (int slot in slots) writer.WriteInt32(slot);
        var reader = new NetReader(writer.ToArray());
        rpc.Invoke(host, reader);
        Check(reader.Remaining == 0, "Read the full request");
    }

    public override void _Ready()
    {
        try
        {
            var member = NetworkTypeRegistry.GetSyncMembers(typeof(Bag)).Single(m => m.Name == "InventoryWire");
            Check(member.IsFromHost && member.ValueType == typeof(byte[]), "Host-authored inventory slot");
            var host = Spawn<Bag>();
            var client = Spawn<Bag>();
            int received = 0;
            client.SnapshotReceived += state => received++;
            var first = Spawn<Item>();
            first.DisplayName = "Épée";
            var second = Spawn<Item>();
            second.Value = 8;
            var ammo = new BaseAmmoResource { AmmoId = "shells" };
            var localAmmo = new BaseAmmoResource { AmmoId = "shells" };
            host.GiveAmmo(ammo, 10);
            host.PickupWorldItem(first);
            host.PickupWorldItem(second);
            Deliver(host, client, member);
            var initial = client.Snapshot;
            Check(client.IsReplica && received == 1 && initial.Items.Count == 2 &&
                initial.Items[0].DisplayName == "Épée" && initial.Items[1].Id == initial.ActiveId &&
                client.GetAmmo(localAmmo) == 10 && !client.Items.Any(), "Client receives metadata without creating scripts");
            client.SetAmmo(localAmmo, 50);
            Check(client.TakeAmmo(localAmmo, 2) == 0 && client.GetAmmo(localAmmo) == 10 &&
                !client.Add(Spawn<Item>()) && !host.Transfer(second, client), "No client writes or cross-authority transfer");

            Request(host, "RequestSwitch", first.ItemId);
            Request(host, "RequestMoveSlot", first.ItemId, 0, 1);
            Request(host, "RequestMoveSlot", first.ItemId, 0, 3);
            Request(host, "RequestSwitch", Guid.NewGuid());
            host.TakeAmmo(ammo, 3);
            Deliver(host, client, member);
            Check(client.Snapshot.ActiveId == first.ItemId && client.Snapshot.Items[0].Id == second.ItemId &&
                client.Snapshot.Items[1].Slot == 1 && client.GetAmmo(localAmmo) == 7, "Reject stale slot moves and foreign IDs");
            Check(initial.ActiveId == second.ItemId && initial.Items[0].Id == first.ItemId, "Old snapshot remains immutable");
            first.CanBeDropped = false;
            Request(host, "RequestDrop", first.ItemId);
            Check(host.ActiveItem == first, "Host drop policy still applies");
            first.CanBeDropped = true;
            Request(host, "RequestDrop", first.ItemId);
            Deliver(host, client, member);
            var late = Spawn<Bag>();
            Deliver(host, late, member);
            Check(late.Snapshot.Items.Single().Id == second.ItemId && late.Snapshot.ActiveId == second.ItemId &&
                late.GetAmmo(localAmmo) == 7 && client.Snapshot.Items.SequenceEqual(late.Snapshot.Items), "Late join matches existing peer");

            foreach (var invalid in new[] { new byte[] { 99 }, new byte[] { 1, 0 } })
            {
                var packet = new NetWriter();
                packet.WriteBytes(invalid);
                member.Read(client, new NetReader(packet.ToArray()));
            }
            Check(received == 3 && client.Snapshot.ActiveId == second.ItemId, "Unknown and truncated payloads leave state intact");
            GD.Print("IRON_GAMEPLAY_REPLICATION_PASS");
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
    }
}
