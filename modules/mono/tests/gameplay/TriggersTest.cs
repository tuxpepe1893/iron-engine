using Godot;
using Iron.Gameplay;
using System;
using System.Linq;
using System.Threading.Tasks;

public partial class TriggersTest : Node
{
    private partial class Listener : Component, Component.ITriggerListener
    {
        public int Entered, Exited;
        public Node Area, Other;

        public void OnTriggerEnter(Node self, Node other)
        {
            Area = self;
            Other = other;
            Entered++;
        }

        public void OnTriggerExit(Node other)
        {
            Other = other;
            Exited++;
        }
    }

    private partial class Victim : Component, Component.IDamageable
    {
        public int Calls;
        public bool DuplicateHit;
        public DamageInfo Last;
        private ulong _frame = ulong.MaxValue;

        public void OnDamage(in DamageInfo hit)
        {
            DuplicateHit |= _frame == Engine.GetPhysicsFrames();
            _frame = Engine.GetPhysicsFrames();
            Calls++;
            Last = hit;
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    private async Task Steps(int count)
    {
        while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
    }

    public override async void _Ready()
    {
        try
        {
            var flat = new Area2D { Position = new Vector2(20, 30) };
            flat.AddChild(new CollisionShape2D { Shape = new CircleShape2D { Radius = 10 } });
            var relay = new Node();
            flat.AddChild(relay);
            var enabled = relay.AddComponent<Listener>();
            var disabled = flat.AddComponent<Listener>(false);
            var trigger = flat.AddComponent<Trigger>();
            AddChild(flat);
            var body = new RigidBody2D { GravityScale = 0, Position = flat.Position };
            body.AddChild(new CollisionShape2D { Shape = new CircleShape2D { Radius = 2 } });
            AddChild(body);
            await Steps(5);
            Check(enabled.Entered == 1 && enabled.Area == flat && enabled.Other == body && disabled.Entered == 0 &&
                trigger.Touching.Single() == body, "2D body entry and descendant listeners");
            trigger.Enabled = false;
            Check(!trigger.Touching.Any(), "Clear contacts on disable");
            trigger.Enabled = true;
            Check(trigger.Touching.Single() == body && enabled.Entered == 1, "Restore contacts without duplicate events");
            body.GlobalPosition += Vector2.Right * 60;
            await Steps(5);
            Check(enabled.Exited == 1 && enabled.Other == body && !trigger.Touching.Any(), "2D body exit");

            var spatial = new Area3D { Position = new Vector3(3, 4, 5) };
            spatial.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 2 } });
            var listener = spatial.AddComponent<Listener>();
            var hurt = spatial.AddComponent<TriggerHurt>();
            hurt.Rate = 0;
            hurt.Damage = 7;
            hurt.DamageTags.Add("heat");
            hurt.Include.Add("player");
            hurt.Exclude.Add("safe");
            AddChild(spatial);

            var target = new Node();
            AddChild(target);
            var victim = target.AddComponent<Victim>();
            var collider = new RigidBody3D { GravityScale = 0, Position = spatial.Position };
            collider.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.25f } });
            target.AddChild(collider);
            var sensor = new Area3D { Position = spatial.Position + Vector3.Right };
            sensor.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.25f } });
            target.AddChild(sensor);
            await Steps(6);
            Check(hurt.Trigger.Touching.Count() == 2 && listener.Entered == 2 && victim.Calls == 0,
                $"3D body and area tracking with include filter: {listener.Entered} entries");
            target.Tags.Add("player", "safe");
            await Steps(3);
            Check(victim.Calls == 0, "Exclude takes precedence");
            target.Tags.Remove("safe");
            await Steps(4);
            Check(victim.Calls > 0 && !victim.DuplicateHit && victim.Last.Damage == 7 && victim.Last.Attacker == spatial &&
                victim.Last.Tags.Has("heat") && victim.Last.Origin == spatial.GlobalPosition,
                "Deduplicate damageable ancestors and propagate hit metadata");
            int previous = victim.Calls;
            hurt.Rate = 1;
            await Steps(3);
            Check(victim.Calls == previous, "Respect hit interval");
            collider.GlobalPosition += Vector3.Right * 10;
            sensor.GlobalPosition += Vector3.Right * 10;
            await Steps(6);
            Check(listener.Exited == 2 && !hurt.Trigger.Touching.Any(), "3D body and area exits");

            GD.Print("IRON_GAMEPLAY_TRIGGERS_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
