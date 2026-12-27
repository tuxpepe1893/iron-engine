using Godot;
using Iron.Gameplay;
using System;
using System.Linq;
using Damageable = Iron.Gameplay.Component.IDamageable;

public partial class PropsTest : Node
{
    private partial class Observer : Component, Damageable.IEvents
    {
        public bool Spare;
        public int Deaths;
        public void OnDying(Damageable.DyingEvent e) => e.Cancelled = Spare;
        public void OnDied(Damageable.DeathEvent e) => Deaths++;
    }

    private int _tick;
    private Prop _crate, _barrel, _wood;
    private HealthPool _nearby;
    private int _breaks, _hits;

    private static void Check(bool value, string reason)
    {
        if (!value) throw new Exception(reason);
    }

    public override void _Ready()
    {
        try
        {
            var mesh = SboxModels.Parse("""
                { rootNode = { children = [
                    { _class = "RenderPrimitiveBox" dimensions = [20,20,20] }
                    { _class = "GameDataList" children = [
                      { _class = "GenericGameData" game_class = "prop_data" game_keys = {
                        health = 60.0 explosive = true explosive_damage = 50.0
                        explosive_radius = 200.0 explosive_force = 1.5
                      } }
                    ] }
                ] } }
                """);
            var scene = SboxScene.Parse("""
                {"GameObjects":[
                    {"Name":"Crate","Position":"0,400,0","Components":[
                        {"__type":"Sandbox.Prop","Model":"box","Health":12,"IsStatic":true}]},
                    {"Name":"Barrel","Components":[
                        {"__type":"Sandbox.Prop","Model":"drum"},
                        {"__type":"Sandbox.Rigidbody","Gravity":false}]},
                    {"Name":"Unbreakable","Position":"0,-400,0","Components":[
                        {"__type":"Sandbox.Prop","Model":"drum","Health":0,"IsStatic":true}]}
                ]}
                """, path => path == "drum" ? mesh : new BoxMesh());
            AddChild(scene.Root);
            _crate = scene.Root.GetNode("Crate").GetComponent<Prop>();
            _barrel = scene.Root.GetNode("Barrel").GetComponent<Prop>();
            Check(_crate.IsStatic && _crate.Health == 12 && !_barrel.IsStatic && _barrel.MaxHealth == 60 &&
                  _barrel.IsExplosive && _barrel.ExplosionDamage == 50 && _barrel.ExplosionForce == 1.5f &&
                  Mathf.IsEqualApprox(_barrel.ExplosionRadius, 5.08f), "Scene and model health, explosion units");
            Check(scene.Root.GetNode("Unbreakable").GetComponent<Prop>() == null, "Explicit zero health override");

            var near = new StaticBody3D { Position = Vector3.Right * 2 };
            near.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = .25f } });
            AddChild(near);
            _nearby = near.AddComponent<HealthPool>();
            _nearby.Armour = 8;
            Check(near.TakeDamage(new DamageInfo(13, this, null)) && _nearby.Armour == 0 &&
                  _nearby.Health == 95 && _nearby.Heal(20) == 5, "Armour then health and capped healing");

            var wood = new Node3D();
            AddChild(wood);
            _wood = wood.AddComponent<Prop>();
            _wood.Health = 10;
            _wood.IsFlammable = true;
            var knock = new DamageInfo(2, this, null);
            knock.Tags.Add("impact");
            _wood.OnDamage(knock);
            Check(!_wood.IsOnFire && _wood.Health == 8, "Light impact ignited wood");
            _wood.OnDamage(new DamageInfo(1, this, null));
            _wood.Ignite();
            Check(_wood.IsOnFire && wood.GetComponents<FireDamage>().Count() == 1, "Fire was missing or duplicated");

            _crate.OnPropTakeDamage = hit => _hits++;
            _crate.OnPropBreak = () => { _breaks++; _crate.Kill(); };
            var observer = this.AddComponent<Observer>();
            var collider = _crate.GameObject.GetNode("Collider");
            Check(collider.TraceAttack(new DamageInfo(4, this, null)) && _crate.Health == 8 &&
                _crate.LastAttacker == this && _hits == 1, "Trace routed to prop owner once");
            observer.Spare = true;
            Check(collider.TakeDamage(new DamageInfo(8, this, null)) && _crate.Health == 1 &&
                _breaks == 0 && observer.Deaths == 0, "Cancelled break");
            observer.Spare = false;
            Check(collider.TakeDamage(new DamageInfo(3, this, null)) && _crate.IsBroken &&
                _breaks == 1 && observer.Deaths == 1 && _hits == 3 &&
                ((StaticBody3D)_crate.GameObject).CollisionLayer == 0, "Settled death and immediate collision removal");
            Check(!collider.TakeDamage(new DamageInfo(1, this, null)) && _breaks == 1, "Hit queued prop");
        }
        catch (Exception ex) { GD.PushError(ex.ToString()); GetTree().Quit(1); }
    }

    public override void _PhysicsProcess(double delta)
    {
        try
        {
            if (++_tick == 2)
            {
                var impact = new DamageInfo(1, this, null);
                impact.Tags.Add("impact");
                _barrel.OnDamage(impact);
                Check(_barrel.IsBroken && _barrel.Health == 0, "Explosive survived impact");
            }
            if (_tick < 36) return;
            Check(!IsInstanceValid(_barrel) && !IsInstanceValid(_crate) && !IsInstanceValid(_wood), "Deferred deletion and fire");
            Check(_nearby.Health is > 60 and < 80 && _nearby.LastAttacker == this, "Single blast and attacker attribution");
            GD.Print("IRON_GAMEPLAY_PROPS_PASS");
            GetTree().Quit();
        }
        catch (Exception ex) { GD.PushError(ex.ToString()); GetTree().Quit(1); }
    }
}
