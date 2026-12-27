using Godot;
using Iron.Gameplay;
using System;
using System.Threading.Tasks;

public partial class Contacts2DTest : Node
{
    private partial class Listener : Component, Component.ICollisionListener, Component.ITriggerListener
    {
        public int Starts, Updates, Stops, Enters, Stays, Exits, ShapeEnters, ShapeStays, ShapeExits;
        public Collision2D Last;
        public CollisionStop2D End;
        public TriggerContact2D Pair;
        public Node Other;
        public void OnCollisionStart(Collision2D collision) { Starts++; Last = collision; }
        public void OnCollisionUpdate(Collision2D collision) { Updates++; Last = collision; }
        public void OnCollisionStop(CollisionStop2D collision) { Stops++; End = collision; }
        public void OnTriggerEnter(Node other) { Enters++; Other = other; }
        public void OnTriggerStay(Node other) => Stays++;
        public void OnTriggerExit(Node other) => Exits++;
        public void OnTriggerEnter(TriggerContact2D contact) { ShapeEnters++; Pair = contact; }
        public void OnTriggerStay(TriggerContact2D contact) => ShapeStays++;
        public void OnTriggerExit(TriggerContact2D contact) { ShapeExits++; Pair = contact; }
    }

    private partial class ShapeListener : Component, Component.ITriggerListener
    {
        public int Entries;
        public void OnTriggerEnter(CollisionShape2D self, CollisionShape2D other) => Entries++;
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private async Task Steps(int count)
    {
        while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
    }

    public override async void _Ready()
    {
        try
        {
            const ulong surface = 0xFEED000012345678UL;
            var floor = new StaticBody2D { Position = Vector2.Down * 5 };
            var slab = new CollisionShape2D { Shape = new RectangleShape2D { Size = new(200, 10) } };
            floor.AddChild(slab);
            var ground = floor.AddComponent<Listener>();
            AddChild(floor);
            Check(Box2D.TrySetShapeMaterial(Box2D.BodyGetShapeInstance(floor.GetRid(), 0), new(0.5f, 0, MaterialId: surface)),
                "Assign floor material");
            var ball = new RigidBody2D { Position = Vector2.Up * 10 };
            var sphere = new CollisionShape2D { Shape = new CircleShape2D { Radius = 10 } };
            ball.AddChild(sphere);
            var rolling = sphere.AddComponent<Listener>();
            AddChild(ball);

            var area = new Area2D { Position = Vector2.Right * 400 };
            area.AddChild(new CollisionShape2D { Shape = new CircleShape2D { Radius = 40 } });
            area.AddComponent<Trigger>();
            var zone = area.AddComponent<Listener>();
            var disabled = area.AddComponent<Listener>(false);
            var shapes = area.AddComponent<ShapeListener>();
            AddChild(area);
            var body = new RigidBody2D { Position = area.Position, GravityScale = 0 };
            var first = new CollisionShape2D { Position = Vector2.Left * 10, Shape = new CircleShape2D { Radius = 5 } };
            var second = new CollisionShape2D { Position = Vector2.Right * 10, Shape = first.Shape };
            body.AddChild(first);
            body.AddChild(second);
            var visitor = body.AddComponent<Listener>();
            AddChild(body);

            await Steps(12);
            Check(ground.Starts == 1 && rolling.Starts == 1 && ground.Updates > 0 && rolling.Updates == ground.Updates &&
                ground.Stops == 0 && !ball.ContactMonitor && ball.MaxContactsReported == 0,
                $"Collision timeline {ground.Starts}/{ground.Updates}/{ground.Stops} and {rolling.Starts}/{rolling.Updates}");
            Check(ground.Last.Self.Collider == slab && ground.Last.Self.MaterialId == surface &&
                rolling.Last.Other.MaterialId == surface && rolling.Last.Self.Body == ball &&
                rolling.Last.Self.Shape == ground.Last.Other.Shape && ground.Last.Other.Collider == sphere &&
                ground.Last.Contact.Normal.IsEqualApprox(-rolling.Last.Contact.Normal) &&
                ground.Last.Contact.Normal.Y < -0.99f && ground.Last.Contact.Impulse > 0 && Math.Abs(ground.Last.Contact.Point.Y) < 2,
                $"Collision identity, material and impulse {ground.Last}");
            Check(zone.Enters == 1 && zone.Stays > 0 && zone.Other == body && zone.ShapeEnters == 2 &&
                zone.ShapeStays > 0 && shapes.Entries == 2 && disabled.ShapeEnters == 0 && visitor.Enters == 1 &&
                visitor.ShapeEnters == 2 && visitor.Stays > 0 && visitor.Other == area && visitor.Pair.Other.IsTrigger &&
                visitor.Pair.Other.GameObject == area && visitor.Pair.Self.Body == body,
                $"Trigger fanout {zone.Enters}/{zone.ShapeEnters}, visitor {visitor.Enters}/{visitor.ShapeEnters}");
            disabled.Enabled = true;
            await Steps(2);
            Check(disabled.ShapeEnters == 2 && zone.ShapeEnters == 2, "Late subscriber");
            ulong firstId = first.GetInstanceId();
            ulong ballId = ball.GetInstanceId();
            first.Free();
            ball.Free();
            await Steps(4);
            Check(ground.Stops == 1 && ground.End.Other.BodyId == ballId && ground.End.Other.Body == null &&
                ground.End.Other.Shape == ground.Last.Other.Shape, "Historical collision identity");
            Check(zone.ShapeExits == 1 && zone.Pair.Other.ColliderId == firstId && zone.Pair.Other.Collider == null &&
                zone.Exits == 0 && zone.ShapeEnters == 2 && visitor.Exits == 0, "Shape removal and surviving attachment");
            body.GlobalPosition += Vector2.Right * 200;
            await Steps(4);
            Check(zone.ShapeExits == 2 && zone.Exits == 1 && visitor.ShapeExits == 2 && visitor.Exits == 1,
                $"Last shape exited {zone.ShapeExits}/{zone.Exits}, visitor {visitor.ShapeExits}/{visitor.Exits}");
            GD.Print("IRON_GAMEPLAY_CONTACTS2D_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
