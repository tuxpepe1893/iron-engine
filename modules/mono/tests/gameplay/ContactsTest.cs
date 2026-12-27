using Godot;
using Iron.Gameplay;
using System;
using System.Linq;
using System.Threading.Tasks;

public partial class ContactsTest : Node
{
    private partial class Listener : Component, Component.ICollisionListener, Component.ITriggerListener
    {
        public int Starts, Updates, Stops, Entered, Stayed, Exited, ShapeEntries, ShapeStays, ShapeExits;
        public Collision Last;
        public CollisionStop Stop;
        public TriggerContact Pair;
        public Node Other;
        public void OnCollisionStart(Collision hit) { Starts++; Last = hit; }
        public void OnCollisionUpdate(Collision hit) { Updates++; Last = hit; }
        public void OnCollisionStop(CollisionStop hit) { Stops++; Stop = hit; }
        public void OnTriggerEnter(Node other) { Entered++; Other = other; }
        public void OnTriggerStay(Node other) => Stayed++;
        public void OnTriggerExit(Node other) => Exited++;
        public void OnTriggerEnter(TriggerContact pair) { ShapeEntries++; Pair = pair; }
        public void OnTriggerStay(TriggerContact pair) => ShapeStays++;
        public void OnTriggerExit(TriggerContact pair) { ShapeExits++; Pair = pair; }
    }

    private partial class ColliderListener : Component, Component.ITriggerListener
    {
        public int Entries;
        public void OnTriggerEnter(CollisionShape3D self, CollisionShape3D other) => Entries++;
    }

    private async Task Steps(int count)
    {
        while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    public override async void _Ready()
    {
        try
        {
            var scene = SboxScene.Parse("""
                {"RootObject":{"Name":"Room","Children":[
                    {"Name":"Floor","Position":"0,0,-5","Components":[
                        {"__type":"Sandbox.BoxCollider","Scale":"100,100,10"}]},
                    {"Name":"Ball","Position":"0,0,10","Components":[
                        {"__type":"Sandbox.Rigidbody"},{"__type":"Sandbox.SphereCollider","Radius":10}]},
                    {"Name":"Zone","Position":"1000,0,0","Components":[
                        {"__type":"Sandbox.BoxCollider","IsTrigger":true,"Scale":"80,80,80"}]},
                    {"Name":"Player","Position":"1000,0,0","Components":[
                        {"__type":"Sandbox.Rigidbody","Gravity":false},
                        {"__type":"Sandbox.SphereCollider","Radius":4,"Center":"0,8,0"},
                        {"__type":"Sandbox.SphereCollider","Radius":4,"Center":"0,-8,0"}]}
                ]}}
                """);
            var packed = new PackedScene();
            Check(packed.Pack(scene.Root) == Error.Ok, "Pack trigger group");
            scene.Root.Free();
            var copy = packed.Instantiate();
            var floor = copy.GetNode<StaticBody3D>("Room/Floor");
            var ball = copy.GetNode<RigidBody3D>("Room/Ball");
            var zone = copy.GetNode<Node3D>("Room/Zone");
            var player = copy.GetNode<RigidBody3D>("Room/Player");
            var relay = new Node();
            ball.AddChild(relay);
            var rolling = relay.AddComponent<Listener>();
            var ground = floor.AddComponent<Listener>();
            var sensor = zone.AddComponent<Listener>();
            var colliderListener = zone.AddComponent<ColliderListener>();
            var visitor = player.AddComponent<Listener>();
            var disabled = zone.AddComponent<Listener>(false);
            var area = zone.GetNode<Area3D>("Trigger");
            area.AddComponent<Trigger>();
            AddChild(copy);
            await Steps(12);
            Check(ground.Starts == 1 && rolling.Starts == 1 && ground.Updates > 0 && ground.Updates == rolling.Updates &&
                ground.Stops == 0 && !ball.ContactMonitor && ball.MaxContactsReported == 0,
                $"Contact sequence {ground.Starts}/{ground.Updates}/{ground.Stops}, {rolling.Starts}/{rolling.Updates}");
            Check(ground.Last.Self.Body == floor && ground.Last.Other.GameObject == ball &&
                ground.Last.Other.Collider == ball.GetNode<CollisionShape3D>("Collider") &&
                ground.Last.Other.Shape == rolling.Last.Self.Shape && !ground.Last.Other.IsTrigger &&
                ground.Last.Contact.Normal.IsEqualApprox(-rolling.Last.Contact.Normal) &&
                ground.Last.Contact.Normal.Y > 0.99f && ground.Last.Contact.Impulse > 0 &&
                Math.Abs(ground.Last.Contact.Point.Y) < 0.03f, $"Contact data {ground.Last}");
            Check(sensor.Entered == 1 && sensor.Other == player && sensor.ShapeEntries == 2 && colliderListener.Entries == 2 &&
                sensor.Stayed > 0 && sensor.ShapeStays == sensor.Stayed * 2 && visitor.Entered == 1 && visitor.Other == zone &&
                visitor.ShapeEntries == 2 && visitor.Pair.Other.IsTrigger && visitor.Pair.Other.Body == area &&
                disabled.Entered == 0, $"Trigger identities {sensor.Entered}/{sensor.ShapeEntries}/{sensor.Stayed}/{visitor.Entered}");
            disabled.Enabled = true;
            await Steps(2);
            Check(disabled.Entered == 1 && disabled.ShapeEntries == 2 && sensor.Entered == 1, "Late listener");
            var first = player.GetChildren().OfType<CollisionShape3D>().First();
            var id = first.GetInstanceId();
            first.Free();
            var ballId = ball.GetInstanceId();
            ball.Free();
            await Steps(4);
            Check(ground.Stops == 1 && ground.Stop.Other.BodyId == ballId && ground.Stop.Other.Body == null &&
                ground.Stop.Other.Shape == ground.Last.Other.Shape, "Historical solid identity");
            Check(sensor.Exited == 0 && sensor.ShapeExits == 1 && sensor.Pair.Other.ColliderId == id &&
                sensor.Pair.Other.Collider == null && sensor.ShapeEntries == 2, "Stable identity after sibling reindex");
            player.GlobalPosition += Vector3.Right * 10;
            await Steps(4);
            Check(sensor.Exited == 1 && visitor.Exited == 1 && sensor.ShapeExits == 2 && visitor.ShapeExits == 2,
                "Last collider exits both participants");
            copy.Free();
            GD.Print("IRON_GAMEPLAY_CONTACTS_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
