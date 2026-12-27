using Godot;
using Iron.Gameplay;
using Iron.Networking;
using System;
using System.Linq;
using Gun = Iron.Gameplay.BaseCombatWeapon;
using Bag = Iron.Gameplay.BaseInventoryComponent;

public partial class SecondaryTest : Node
{
    private partial class Target : Component, Component.IDamageable
    {
        public int Hits;
        public DamageInfo Last;
        public void OnDamage(in DamageInfo damage) { Hits++; Last = damage; }
    }

    private readonly BaseAmmoResource _cells = new() { AmmoId = "cells" };
    private readonly BaseAmmoResource _shells = new() { AmmoId = "shells" };
    private readonly InventoryCatalog _catalog = new();
    private Target _target;
    private Gun _gun;
    private Bag _bag;
    private int _tick, _pellets;
    private bool _outside;

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private Node Factory()
    {
        var root = new Node3D();
        var gun = root.AddComponent<Gun>();
        gun.ItemKey = "dual";
        gun.PrimaryAmmoType = _cells;
        gun.SecondaryFire = Gun.SecondaryMode.Independent;
        gun.SecondaryAmmoType = _shells;
        gun.ClipMaxSize = 4;
        gun.SecondaryClipSize = 3;
        gun.SecondaryDefaultClip = 2;
        gun.DeployTime = 0;
        gun.ReloadTime = 0.04f;
        gun.PrimaryDelay = 0;
        gun.SecondaryDelay = 0.04f;
        gun.SecondaryDamage = 6;
        gun.SecondaryPellets = 5;
        gun.SecondarySpread = new Vector2(4, 0);
        gun.Pellets = 2;
        return root;
    }

    private Bag Holder()
    {
        var root = new Node3D();
        AddChild(root);
        return root.AddComponent<Bag>();
    }

    public override void _Ready()
    {
        var body = new StaticBody3D { Position = Vector3.Forward * 5 };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(4, 2, 1) } });
        AddChild(body);
        _target = body.AddComponent<Target>();
        _catalog.ItemFactories.Add("dual", Factory);
        _catalog.AmmoTypes.Add(_cells);
        _catalog.AmmoTypes.Add(_shells);
        _bag = Holder();
        _gun = Factory().GetComponent<Gun>(true);
        _bag.PickupWorldItem(_gun);
        _bag.SetAmmo(_cells, 1);
        _bag.SetAmmo(_shells, 2);
        _gun.Shot += hit =>
        {
            _pellets++;
            _outside |= !hit.Hit || Math.Abs(hit.Direction.Y) > 0.001f ||
                hit.Direction.AngleTo(Vector3.Forward) > Mathf.DegToRad(4.01f);
        };
    }

    private void Request(Guid id)
    {
        var rpc = NetworkTypeRegistry.FindRpc(typeof(Bag).GetMethod("RequestFireSecondary"));
        Check(rpc != null && rpc.Mode == RpcMode.Host && rpc.Flags.HasFlag(NetFlags.OwnerOnly) &&
            rpc.Flags.HasFlag(NetFlags.Reliable), "Secondary fire restricted to owner");
        var writer = new NetWriter();
        writer.WriteGuid(id);
        rpc.Invoke(_bag, new NetReader(writer.ToArray()));
    }

    private void Promote()
    {
        var peer = Holder();
        var member = NetworkTypeRegistry.GetSyncMembers(typeof(Bag)).Single(m => m.Name == "InventoryWire");
        var writer = new NetWriter();
        member.Write(_bag, writer);
        member.Read(peer, new NetReader(writer.ToArray()));
        var state = peer.Snapshot.Items.Single();
        Check(peer.IsReplica && state.Clip1 == 3 && state.Clip2 == 1 && !peer.Items.Any(), "Two replicated clips");
        peer.MigrationCatalog = _catalog;
        ((INetworkListener)peer).OnBecameHost(null!);
        var gun = (Gun)peer.ActiveItem;
        Check(!peer.IsReplica && gun.ItemId == _gun.ItemId && gun.Clip1 == 3 && gun.Clip2 == 1 &&
            gun.Ammo1 == 1 && gun.Ammo2 == 2, "Migration preserved both magazines and reserves");
        var save = peer.SaveInventory(_catalog);
        Check(gun.FireSecondary() && gun.Clip2 == 0 && gun.Clip1 == 3, "Successor fires remaining secondary round");
        Check(peer.TryRestoreInventory(save, _catalog, out var reason), reason);
        Check(((Gun)peer.ActiveItem).Clip2 == 1, "Secondary clip survives save and restore");
    }

    private void Exercise()
    {
        switch (++_tick)
        {
            case 2:
                Request(Guid.NewGuid());
                break;
            case 3:
                Check(_pellets == 0 && _gun.Clip2 == 2, "Ignore stale IDs");
                Request(_gun.ItemId);
                Request(_gun.ItemId);
                break;
            case 4:
                Check(_target.Hits == 5 && _pellets == 5 && !_outside && _target.Last.Damage == 6 &&
                    _target.Last.Tags.Has("buckshot") && _target.Last.Tags.Has("secondary"), "Bounded secondary volley");
                Check(!_gun.FireSecondary() && _gun.Clip2 == 1 && _gun.FirePrimary() && _gun.Clip1 == 3 &&
                    _target.Hits == 7 && _pellets == 7, "One round per volley with independent cooldowns");
                Promote();
                _gun.Reload();
                break;
            case 9:
                Check(!_gun.IsReloading && _gun.Clip1 == 4 && _gun.Clip2 == 3 &&
                    _gun.Ammo1 == 0 && _gun.Ammo2 == 0, "Reload both magazines");
                _gun.SecondaryFire = Gun.SecondaryMode.Shared;
                Check(_gun.FireSecondary() && _gun.Clip1 == 3, "Shared secondary uses primary magazine");
                _gun.SecondaryFire = Gun.SecondaryMode.Independent;
                _gun.SecondaryAmmoType = _cells;
                Check(_gun.TakeSecondaryAmmo(2), "Spend secondary rounds");
                _bag.SetAmmo(_cells, 2);
                _gun.Reload();
                break;
            case 14:
                Check(_gun.Clip1 == 4 && _gun.Clip2 == 2 && _gun.Ammo1 == 0 && _gun.Ammo2 == 0,
                    "Shared reserve is spent only once, primary first");
                _gun.SecondaryPellets = 129;
                Check(!_gun.FireSecondary() && _gun.Clip2 == 2, "Invalid volley cannot consume rounds");
                _gun.SecondaryClipSize = -1;
                _bag.SetAmmo(_cells, 1);
                Check(!_gun.TakeSecondaryAmmo(2) && _gun.TakeSecondaryAmmo() && _gun.Ammo1 == 0, "Direct reserve spend");
                GD.Print("IRON_GAMEPLAY_SECONDARY_PASS");
                GetTree().Quit();
                break;
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        try { Exercise(); }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
    }
}
