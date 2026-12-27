using Godot;
using Iron.Gameplay;
using Iron.Networking;
using System;
using System.Linq;

public partial class WeaponsTest : Node
{
    private partial class Receiver : Component, Component.IDamageable
    {
        public int Hits, Traces;
        public DamageInfo Last;
        public bool OnTraceAttack(in DamageInfo hit) { Traces++; return false; }
        public void OnDamage(in DamageInfo damage) { Hits++; Last = damage; }
    }

    private int _tick;
    private BaseInventoryComponent _bag;
    private BaseCombatWeapon _gun;
    private Receiver _target, _self;
    private readonly BaseAmmoResource _ammo = new() { AmmoId = "rounds" };
    private readonly InventoryCatalog _catalog = new();

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private Node Factory()
    {
        var root = new Node3D();
        var weapon = root.AddComponent<BaseCombatWeapon>();
        weapon.ItemKey = "tool";
        weapon.PrimaryAmmoType = _ammo;
        weapon.StartingAmmo = 4;
        weapon.ClipMaxSize = 2;
        weapon.DeployTime = 0;
        weapon.ReloadTime = 0.04f;
        weapon.PrimaryDelay = 0.04f;
        weapon.Damage = 17;
        return root;
    }

    private static Receiver Target(Node parent, float distance)
    {
        var body = new StaticBody3D { Position = Vector3.Forward * distance };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D() });
        parent.AddChild(body);
        return body.AddComponent<Receiver>();
    }

    public override void _Ready()
    {
        var holder = new Node3D();
        AddChild(holder);
        _bag = holder.AddComponent<BaseInventoryComponent>();
        _self = Target(holder, 2);
        _target = Target(this, 5);
        _catalog.ItemFactories.Add("tool", Factory);
        _catalog.AmmoTypes.Add(_ammo);
        _gun = Factory().GetComponent<BaseCombatWeapon>(true);
        _bag.PickupWorldItem(_gun);
    }

    private void Request(string name, Guid id)
    {
        var rpc = NetworkTypeRegistry.FindRpc(typeof(BaseInventoryComponent).GetMethod(name));
        Check(rpc != null && rpc.Mode == RpcMode.Host && rpc.Flags.HasFlag(NetFlags.OwnerOnly) &&
            rpc.Flags.HasFlag(NetFlags.Reliable), "Owner-only host request");
        var writer = new NetWriter();
        writer.WriteGuid(id);
        rpc.Invoke(_bag, new NetReader(writer.ToArray()));
    }

    private void Exercise()
    {
        switch (++_tick)
        {
            case 2:
                Check(_gun.Clip1 == 2 && _gun.Ammo1 == 4 && _gun.IsActive, "Initial magazine and reserve");
                Request("RequestFirePrimary", Guid.NewGuid());
                break;
            case 3:
                Check(_target.Hits == 0 && _gun.Clip1 == 2, "Ignore stale item ID");
                Request("RequestFirePrimary", _gun.ItemId);
                Request("RequestFirePrimary", _gun.ItemId);
                break;
            case 4:
                Check(_target.Hits == 1 && _target.Traces == 1 && _self.Hits == 0 && _gun.Clip1 == 1 &&
                    !_gun.FirePrimary(), "One shot per tick, ignore holder, enforce cooldown");
                Check(_target.Last.Attacker == _bag.GameObject && _target.Last.Weapon == _gun.GameObject &&
                    _target.Last.Tags.Has("bullet") && _target.Last.Damage == 17, "Host hit metadata");
                break;
            case 8:
                Check(_gun.FirePrimary() && _gun.Clip1 == 0 && _target.Hits == 2, "Second round fired");
                Request("RequestReload", _gun.ItemId);
                break;
            case 9:
                Check(_gun.IsReloading && _gun.Clip1 == 0 && _gun.Ammo1 == 4, "No spend before insertion");
                _bag.ForceHolster();
                Check(!_gun.IsReloading && !_gun.FirePrimary(), "Holster cancels");
                _bag.Switch(_gun);
                _gun.Reload();
                break;
            case 15:
                Check(!_gun.IsReloading && _gun.Clip1 == 2 && _gun.Ammo1 == 2, "Magazine reload");
                _gun.IncrementalReloading = true;
                _gun.PrimaryDelay = 0;
                Check(_gun.TakePrimaryAmmo(2) && !_gun.TakePrimaryAmmo(-1), "No negative spend");
                _gun.Reload();
                break;
            case 19:
                Check(_gun.IsReloading && _gun.Clip1 == 1 && _gun.Ammo1 == 1, "One shell inserted");
                _gun.CanCancelReload = false;
                Check(!_gun.FirePrimary(), "Uninterruptible reload");
                _gun.CanCancelReload = true;
                Check(_gun.FirePrimary() && !_gun.IsReloading && _gun.Ammo1 == 1, "Fire interrupts incremental reload");
                Check(!_gun.FirePrimary() && _gun.IsReloading, "Dry fire starts automatic reload");
                break;
            case 25:
                Check(_gun.Clip1 == 1 && _gun.Ammo1 == 0 && !_gun.IsReloading, "Partial reload exhausts reserve");
                var save = _bag.SaveInventory(_catalog);
                var id = _gun.ItemId;
                Check(_bag.TryRestoreInventory(save, _catalog, out var reason), reason);
                _gun = (BaseCombatWeapon)_bag.ActiveItem;
                Check(_gun.ItemId == id && _gun.Clip1 == 1 && _gun.Ammo1 == 0 &&
                    _bag.Snapshot.Items.Single().Clip1 == 1, "Restore magazine without reseeding");
                Check(_gun.FirePrimary() && _gun.ShouldAvoid && !_gun.CanReload(), "No reserve available");
                _gun.UsesClips = false;
                _bag.SetAmmo(_ammo, 1);
                Check(!_gun.TakePrimaryAmmo(2) && _gun.Ammo1 == 1, "Refuse partial direct spends");
                GD.Print("IRON_GAMEPLAY_WEAPONS_PASS");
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
