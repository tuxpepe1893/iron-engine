using System;
using System.Linq;
using Godot;
using Iron.Gameplay;
using Iron.Networking;
using Peer = Iron.Networking.Connection;

public partial class InventoryNetTest : Node, INetworkListener
{
    private partial class Receiver : Component, Component.IDamageable
    {
        public int Hits;
        public DamageInfo? Last;
        public void OnDamage(in DamageInfo damage) { Hits++; Last = damage; }
    }

    private Receiver _target = null!;
    private string _role = "";
    private Peer? _owner;
    private InventoryHolder? _holder;
    private BaseInventoryItem? _first, _second;
    private readonly BaseAmmoResource _rounds = new() { AmmoId = "shells" };
    private readonly BaseAmmoResource _cells = new() { AmmoId = "cells" };
    private int _phase;
    private Guid _rifleId, _mapId;
    private bool _becameHost;
    private System.Threading.Tasks.Task? _leaving;
    private double _elapsed;
    private double _quitAt = -1;

    private static void Print(string text)
    {
        GD.Print(text);
        Console.Out.Flush();
    }

    private void Pass(string check) => Print($"NET_OK {_role} {check}");

    public override void _Ready()
    {
        // Each process owns a local target. The client must never apply damage before promotion.
        var body = new StaticBody3D { Position = Vector3.Forward * 5 };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D() });
        AddChild(body);
        _target = body.AddComponent<Receiver>();
        var args = OS.GetCmdlineUserArgs();
        _role = args.Single(a => a.StartsWith("--role="))[7..];
        int port = int.Parse(args.Single(a => a.StartsWith("--port="))[7..]);
        Networking.LocalName = _role;
        LanDiscovery.Port = port + 100;
        if (_role == "iclient") Networking.HostMigrationPort = port + 1;
        if (_role == "ihost")
        {
            Networking.CreateLobby(new LobbyConfig { Port = port, MaxPlayers = 2, Name = "inventory", Transport = NetworkTransportKind.ENet });
            Print("NET_LISTENING");
        }
        else Networking.Connect($"127.0.0.1:{port}");
    }

    public void OnActive(Peer connection)
    {
        if (_role == "ihost" && connection.Name == "iclient") _owner = connection;
    }

    private Node RifleFactory()
    {
        var node = new Node3D();
        var gun = node.AddComponent<BaseCombatWeapon>();
        gun.PrimaryAmmoType = _rounds;
        gun.ClipMaxSize = 2;
        gun.SecondaryFire = BaseCombatWeapon.SecondaryMode.Independent;
        gun.SecondaryAmmoType = _cells;
        gun.SecondaryClipSize = 3;
        gun.SecondaryDamage = 6;
        gun.SecondaryPellets = 3;
        gun.SecondarySpread = new Vector2(2, 2);
        gun.SecondaryDelay = 0.05f;
        gun.Damage = 17;
        gun.DeployTime = 0;
        gun.PrimaryDelay = 0.05f;
        gun.ReloadTime = 0.25f;
        return node;
    }

    private BaseInventoryItem NewItem(Node node, string name, int value)
    {
        AddChild(node);
        var item = node.GetComponent<BaseInventoryItem>(true)!;
        item.ItemKey = name;
        item.DisplayName = name;
        item.Value = value;
        return item;
    }

    private void CheckHits(int count, BaseCombatWeapon gun, bool secondary = false)
    {
        if (_target.Hits != count || _target.Last is not { } hit || hit.Damage != (secondary ? 6 : 17) ||
            hit.Tags.Has("secondary") != secondary || hit.Tags.Has("buckshot") != secondary ||
            hit.Attacker != _holder || hit.Weapon != gun.GameObject || !hit.Tags.Has("bullet"))
            throw new Exception($"Wrong host trace or damage count ({_target.Hits}, expected {count})");
    }

    public void OnBecameHost(Peer previousHost)
    {
        if (_role == "iclient" && previousHost.Name == "ihost") _becameHost = true;
    }

    private static Node Factory()
    {
        var node = new Node3D();
        node.AddComponent<BaseInventoryItem>();
        return node;
    }

    private void Host()
    {
        if (_leaving != null)
        {
            if (!_leaving.IsCompleted) return;
            _leaving.GetAwaiter().GetResult();
            Pass("handoff");
            Finish(0.5);
            return;
        }
        if (_owner == null) return;
        if (_holder == null)
        {
            _holder = new InventoryHolder { Name = "Player" };
            AddChild(_holder);
            _first = NewItem(RifleFactory(), "Rifle", 1);
            _second = NewItem(Factory(), "Map", 5);
            _holder.Bag.PickupWorldItem(_first);
            _holder.Bag.PickupWorldItem(_second);
            _holder.Bag.GiveAmmo(_rounds, 12);
            _holder.Bag.GiveAmmo(_cells, 4);
            if (!_holder.NetworkSpawn(_owner)) throw new Exception("Holder spawn failed");
            Pass("spawn");
            return;
        }
        var bag = _holder.Bag;
        var gun = (BaseCombatWeapon)_first!;
        switch (_phase)
        {
            case 0 when bag.ActiveItem == _first:
                if (bag.TakeAmmo(_rounds, 4) != 4 || bag.GetAmmo(_rounds) != 8) throw new Exception("Host ammo mismatch");
                Pass("switch");
                _phase++;
                break;
            case 1 when gun.Clip1 == 1:
                CheckHits(1, gun);
                Pass("fire");
                _phase++;
                break;
            case 2 when gun.Clip1 == 2 && !gun.IsReloading && gun.Ammo1 == 7:
                Pass("reload");
                _phase++;
                break;
            case 3 when gun.Clip1 == 1 && gun.Ammo1 == 7:
                CheckHits(2, gun);
                Pass("refire");
                _phase++;
                break;
            case 4 when gun.Clip2 == 2:
                CheckHits(5, gun, secondary: true);
                if (gun.Clip1 != 1 || gun.Ammo1 != 7 || gun.Ammo2 != 4)
                    throw new Exception("Secondary volley consumed the wrong ammo");
                Pass("secondary");
                _phase++;
                break;
            case 5 when bag.GetSlot(1) == _first && bag.GetSlot(0) == _second:
                Pass("move");
                _phase++;
                break;
            case 6 when _first!.Inventory == null && _first.GameObject.GetParent() == this && bag.ActiveItem == _second:
                Pass("drop");
                _phase++;
                break;
            case 7 when bag.ActiveItem == null && bag.Items.Single() == _second:
                Pass("holster");
                _phase++;
                break;
            case 8 when bag.ActiveItem == _second:
                // The owner saw the holster. Restore the dropped item in the retiring
                // host's final state, without waiting for another replication tick.
                if (!Networking.IsHostMigrationEnabled || !bag.Add(_first!, 1) || bag.TakeAmmo(_rounds, 6) != 6 || gun.Clip1 != 1)
                    throw new Exception("Could not prepare inventory handoff");
                bag.Switch(_first);
                if (bag.ActiveItem != _first) throw new Exception("Could not equip rifle before handoff");
                // Neither the final magazine spend nor the reserve change gets a separate replication tick.
                if (!gun.TakeSecondaryAmmo() || gun.Clip2 != 1 || bag.TakeAmmo(_cells, 2) != 2 || gun.Ammo2 != 2)
                    throw new Exception("Could not stage final secondary ammo");
                _leaving = Networking.DisconnectAsync();
                break;
        }
    }

    private void Client()
    {
        _holder ??= GetNodeOrNull<InventoryHolder>("Player");
        if (_holder == null || _holder.GetNetwork()?.IsOwner != true) return;
        var bag = _holder.Bag;
        if (_target.Hits != 0) throw new Exception("Replica applied damage before promotion");
        var state = bag.Snapshot;
        switch (_phase)
        {
            case 0 when state.Items.Count == 2 && state.Items[0].DisplayName == "Rifle" &&
                state.Items[1].DisplayName == "Map" && state.ActiveId == state.Items[1].Id && bag.GetAmmo(_rounds) == 12:
                _rifleId = state.Items[0].Id;
                _mapId = state.Items[1].Id;
                var catalog = new InventoryCatalog();
                catalog.ItemFactories.Add("Rifle", RifleFactory);
                catalog.ItemFactories.Add("Map", Factory);
                catalog.AmmoTypes.Add(_rounds);
                catalog.AmmoTypes.Add(_cells);
                bag.MigrationCatalog = catalog;
                Pass("snapshot");
                bag.SetAmmo(_rounds, 100);
                if (!bag.IsReplica || bag.TakeAmmo(_rounds, 1) != 0 || bag.GetAmmo(_rounds) != 12 || bag.Items.Any())
                    throw new Exception("Client obtained writable item state");
                Pass("readonly");
                bag.RequestSwitch(state.Items[0].Id, false);
                _phase++;
                break;
            case 1 when state.ActiveId == state.Items[0].Id && bag.GetAmmo(_rounds) == 8:
                if (state.Items[0].Clip1 != 2 || state.Items[0].Clip2 != 3 || bag.GetAmmo(_cells) != 4) throw new Exception("Missing initial clip");
                Pass("ammo");
                bag.RequestFirePrimary(_rifleId);
                _phase++;
                break;
            case 2 when state.Items[0].Clip1 == 1 && bag.GetAmmo(_rounds) == 8:
                Pass("fire");
                bag.RequestReload(_rifleId);
                _phase++;
                break;
            case 3 when state.Items[0].Clip1 == 2 && !state.Items[0].IsReloading && bag.GetAmmo(_rounds) == 7:
                Pass("reload");
                bag.RequestFirePrimary(_rifleId);
                _phase++;
                break;
            case 4 when state.Items[0].Clip1 == 1 && bag.GetAmmo(_rounds) == 7:
                Pass("refire");
                bag.RequestFireSecondary(_rifleId);
                _phase++;
                break;
            case 5 when state.Items[0].Clip2 == 2:
                if (state.Items[0].Clip1 != 1 || bag.GetAmmo(_rounds) != 7 || bag.GetAmmo(_cells) != 4)
                    throw new Exception("Replica lost primary or secondary ammo");
                Pass("secondary");
                bag.RequestMoveSlot(state.ActiveId, 0, 1);
                _phase++;
                break;
            case 6 when state.Items[0].DisplayName == "Map" && state.Items[1].Id == state.ActiveId:
                Pass("move");
                bag.RequestDrop(state.ActiveId);
                _phase++;
                break;
            case 7 when state.Items.Count == 1 && state.Items[0].DisplayName == "Map" && state.ActiveId == state.Items[0].Id:
                Pass("drop");
                bag.RequestSwitch(Guid.Empty, true);
                _phase++;
                break;
            case 8 when state.ActiveId == Guid.Empty:
                Pass("holster");
                bag.RequestSwitch(_mapId, false);
                _phase++;
                break;
        }
    }

    private void Promoted()
    {
        // Check after all listeners have run, without calling TryPromoteReplica ourselves.
        if (!Networking.IsActive || !Networking.IsHost || _holder?.GetNetwork()?.IsOwner != true)
            throw new Exception("Lost the owned holder during migration");
        var bag = _holder.Bag;
        var map = bag.GetSlot(0);
        if (bag.IsReplica || bag.Items.Count() != 2 || bag.GetSlot(1) is not BaseCombatWeapon rifle || map == null ||
            rifle.ItemId != _rifleId || map.ItemId != _mapId || rifle.Inventory != bag || map.Inventory != bag ||
            rifle.ItemKey != "Rifle" || map.ItemKey != "Map" || bag.ActiveItem != rifle || !rifle.Active || map.Active)
            throw new Exception("Final inventory snapshot was not promoted");
        switch (_phase)
        {
            case 9:
                Pass("became-host");
                if (_target.Hits != 0 || rifle.Clip1 != 1 || rifle.Ammo1 != 1 ||
                    rifle.Clip2 != 1 || rifle.Ammo2 != 2 || rifle.IsReloading)
                    throw new Exception("Wrong clip, reserve or damage at handoff");
                Pass("restored");
                bag.RequestFirePrimary(_rifleId);
                _phase++;
                break;
            case 10:
                if (rifle.Clip1 != 0) return;
                CheckHits(1, rifle);
                if (rifle.Ammo1 != 1) throw new Exception("Firing spent reserve ammo");
                Pass("promoted-fire");
                bag.RequestFireSecondary(_rifleId);
                _phase++;
                break;
            case 11:
                if (rifle.Clip2 != 0) return;
                CheckHits(4, rifle, secondary: true);
                if (rifle.Clip1 != 0 || rifle.Ammo1 != 1 || rifle.Ammo2 != 2)
                    throw new Exception("Promoted secondary fire spent the wrong ammo");
                Pass("promoted-secondary");
                bag.RequestReload(_rifleId);
                _phase++;
                break;
            case 12:
                if (rifle.IsReloading || rifle.Clip1 == 0) return;
                if (rifle.Clip1 != 1 || rifle.Ammo1 != 0 || rifle.CanReload() || rifle.Clip2 != 2 ||
                    rifle.Ammo2 != 0 || bag.Snapshot.Items[1] is not { Clip1: 1, Clip2: 2 })
                    throw new Exception("Promoted reload did not consume both remaining reserves");
                Pass("promoted-reload");
                bag.Switch(map);
                if (bag.ActiveItem != map || !map.Active || rifle.Active || bag.Snapshot.ActiveId != _mapId)
                    throw new Exception("Promoted inventory cannot switch live items");
                Pass("writable");
                Finish(0.1);
                break;
            default:
                throw new Exception($"Migrated out of sequence in phase {_phase}");
        }
    }

    private void Finish(double delay)
    {
        Print($"NET_DONE {_role}");
        _quitAt = _elapsed + delay;
    }

    public override void _Process(double delta)
    {
        _elapsed += delta;
        if (_quitAt >= 0)
        {
            if (_elapsed >= _quitAt) GetTree().Quit();
            return;
        }
        try
        {
            if (_elapsed > 60) throw new TimeoutException($"phase {_phase}");
            if (_role == "ihost") Host();
            else if (_becameHost) Promoted();
            else if (Networking.IsClient) Client();
        }
        catch (Exception error)
        {
            Print($"NET_FAIL {_role} {error}");
            GetTree().Quit(1);
        }
    }
}
