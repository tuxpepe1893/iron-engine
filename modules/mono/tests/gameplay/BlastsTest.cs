using Godot;
using Iron.Gameplay;
using System;

public partial class BlastsTest : Node
{
    private partial class Receiver : Component, Component.IDamageable
    {
        public int Hits;
        public DamageInfo Last;
        public void OnDamage(in DamageInfo damage)
        {
            Hits++;
            Last = damage;
        }
    }

    private int _tick;
    private Receiver _compound, _hidden, _ignored, _burning;
    private FireDamage _fire;
    private RadiusDamage _blast;
    private RigidBody3D _crate;

    private static void Check(bool result, string reason)
    {
        if (!result) throw new Exception(reason);
    }

    private static StaticBody3D Block(Node parent, Vector3 at)
    {
        var body = new StaticBody3D { Position = at };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = Vector3.One * 0.5f } });
        parent.AddChild(body);
        return body;
    }

    public override void _Ready()
    {
        var origin = new Node3D();
        AddChild(origin);
        var actor = new Node3D { Position = Vector3.Right * 3 };
        AddChild(actor);
        _compound = actor.AddComponent<Receiver>();
        Block(actor, Vector3.Forward * 0.2f);
        Block(actor, Vector3.Back * 0.2f);
        Block(this, Vector3.Left * 1.5f);
        _hidden = Block(this, Vector3.Left * 3).AddComponent<Receiver>();
        _ignored = Block(this, Vector3.Back * 3).AddComponent<Receiver>();
        _crate = new RigidBody3D { Position = Vector3.Forward * 3, GravityScale = 0, Mass = 75 };
        _crate.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.25f } });
        AddChild(_crate);

        _blast = origin.AddComponent<RadiusDamage>(false);
        _blast.DamageAmount = 80;
        _blast.DamageTags.Add("explosion");
        _blast.Attacker = actor;
        _blast.Ignore = _ignored.GameObject;
        _blast.Radius = 6;

        var target = new Node3D { Position = Vector3.Up * 10 };
        AddChild(target);
        _burning = target.AddComponent<Receiver>();
        var flame = new Node3D { Position = Vector3.Up };
        target.AddChild(flame);
        _fire = flame.AddComponent<FireDamage>();
        _fire.DamagePerSecond = 25;
    }

    public override void _PhysicsProcess(double delta)
    {
        try
        {
            switch (++_tick)
            {
                case 3:
                    _blast.Enabled = true;
                    break;
                case 10:
                    Check(_compound.Hits == 1 && Mathf.IsEqualApprox(_compound.Last.Damage, 40), "Deduplication and linear falloff");
                    Check(_compound.Last.Tags.Has("explosion") && _compound.Last.Attacker == _compound.GameObject &&
                        _compound.Last.Weapon == _blast.GameObject && _compound.Last.Impulse?.X > 0, "Source, tags and impulse");
                    Check(_hidden.Hits == 0 && _ignored.Hits == 0, "Wall and ignored subtree");
                    Check(_crate.LinearVelocity.Z < -0.5f, "Impulse on a body with no damage receiver");
                    Check(_burning.Hits == 1 && _burning.Last.Damage == 5 && _burning.Last.Tags.Has("burn") &&
                        _burning.Last.Tags.Has("fire") && _burning.Last.Origin == Vector3.Up * 11, "Fire reaches nearest ancestor");
                    var hit = new DamageInfo { Damage = 60, Position = Vector3.Up, Impulse = Vector3.Right };
                    hit.Tags.Add("blast");
                    RadiusDamage.ApplyDamage(_crate.GetWorld3D(), Vector3.Zero, 6, hit, 0, _ignored.GameObject, false);
                    Check(_hidden.Hits == 1 && _hidden.Last.Damage == 30 && _hidden.Last.Impulse == Vector3.Zero &&
                        _compound.Hits == 2 && _ignored.Hits == 0, "Unobstructed mode and zero force");
                    _compound.Last.Tags.Remove("blast");
                    Check(hit.Tags.Has("blast") && _hidden.Last.Tags.Has("blast") && hit.Position == Vector3.Up &&
                        hit.Damage == 60 && hit.Impulse == Vector3.Right, "Independent damage payloads");
                    _blast.Enabled = false;
                    _blast.DamageOnEnabled = false;
                    _blast.Enabled = true;
                    break;
                case 22:
                    Check(_compound.Hits == 2 && _burning.Hits == 2, "One-shot blast and repeating fire");
                    _fire.Enabled = false;
                    _blast.Apply();
                    Check(_compound.Hits == 3 && _hidden.Hits == 1, "Manual blast");
                    break;
                case 40:
                    Check(_burning.Hits == 2 && _compound.Hits == 3, "Disable stops fire");
                    GD.Print("IRON_GAMEPLAY_BLASTS_PASS");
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
