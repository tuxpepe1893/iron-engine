using Godot;
using Iron.Gameplay;
using Iron.Gameplay.Benchmarks;
using System;
using System.Threading.Tasks;

public partial class MotionbenchTest : Node
{
    private async Task Steps(int count)
    {
        while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public override async void _Ready()
    {
        try
        {
            var scene = SboxScene.Parse("""
                {"GameObjects":[
                    {"Name":"Platform","Position":"100,0,0","Components":[
                        {"__type":"ProceduralMove","MoveVector":"0,0,100","Speed":0,"RotationSpeed":"0,90,0"}]},
                    {"Name":"Floor","Position":"0,0,-5","Components":[
                        {"__type":"Sandbox.BoxCollider","Scale":"100,100,10"}]},
                    {"Name":"Ball","Position":"0,0,10","Components":[
                        {"__type":"Sandbox.Rigidbody","CollisionEventsEnabled":false},
                        {"__type":"Sandbox.SphereCollider","Radius":10},
                        {"__type":"CollisionEventsTest","UpdateEvents":false,"DisableSleep":true},
                        {"__type":"CollisionListenerTest"}]},
                    {"Name":"Zone","Position":"1000,0,0","Components":[
                        {"__type":"Sandbox.BoxCollider","IsTrigger":true,"Scale":"80,80,80"},
                        {"__type":"TriggerListenerTest"}]},
                    {"Name":"Player","Position":"1000,0,0","Components":[
                        {"__type":"Sandbox.Rigidbody","Gravity":false},
                        {"__type":"Sandbox.SphereCollider","Radius":4,"Center":"0,8,0"},
                        {"__type":"Sandbox.SphereCollider","Radius":4,"Center":"0,-8,0"}]},
                    {"Name":"Count","Components":[{"__type":"Sandbox.TextRenderer"},{"__type":"RigidBodyText"}]}
                ]}
                """);
            Check(scene.BindComponents(BenchmarkComponents.CreateRegistry()) == 5 && scene.Warnings.Count == 0,
                "Bind benchmark components " + string.Join(", ", scene.Warnings));
            var ball = scene.Root.GetNode<RigidBody3D>("Ball");
            Check(!ball.CollisionEventsEnabled, "Import event flags");
            AddChild(scene.Root);
            await Steps(12);
            var platform = scene.Root.GetNode<Node3D>("Platform");
            Check(platform.GlobalPosition.IsEqualApprox(new Vector3(0, 1.27f, -2.54f)) && platform.Quaternion.Y > 0,
                $"Movement {platform.GlobalTransform}");
            Check(scene.Root.GetNode<Label3D>("Count/Text").Text == "2 RigidBodies", "Body count");
            Check(ball.CollisionEventsEnabled && !ball.CollisionUpdateEventsEnabled && !ball.CanSleep &&
                CollisionListenerTest.StartCount == 1 && CollisionListenerTest.UpdateCount == 0, "Starts without updates");
            Check(TriggerListenerTest.ColliderEnterCount == 2 && TriggerListenerTest.ObjectEnterCount == 1, "Trigger pairs");
            ball.CollisionUpdateEventsEnabled = true;
            scene.Root.GetNode<RigidBody3D>("Player").QueueFree();
            await Steps(5);
            Check(CollisionListenerTest.UpdateCount > 0 && TriggerListenerTest.ColliderExitCount == 2, "Updates and exits");
            ball.CollisionEventsEnabled = false;
            await Steps(3);
            Check(CollisionListenerTest.StopCount == 1, "Stop on disable");
            GD.Print("IRON_GAMEPLAY_MOTIONBENCH_PASS");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
