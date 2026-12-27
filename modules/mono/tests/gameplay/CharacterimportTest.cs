using Godot;
using Iron.Gameplay;
using System;

public partial class CharacterimportTest : Node
{
    private CharacterController mover;
    private int tick;

    static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    public override void _Ready()
    {
        try
        {
            var ground = new StaticBody3D { Position = Vector3.Down * 0.5f };
            ground.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(12, 1, 12) } });
            AddChild(ground);
            var scene = SboxScene.Parse("""
                {"GameObjects":[{"Name":"Walker","Position":"0,0,1","Components":[
                    {"__type":"Sandbox.CharacterController","__guid":"78a20d46-59cb-4d0c-b319-ce9928e0024d",
                     "Acceleration":10,"Bounciness":0.3,"GroundAngle":45,"Height":64,"IgnoreLayers":"",
                     "Radius":16,"StepHeight":18,"UseCollisionRules":false}
                ]}]}
                """);
            AddChild(scene.Root);
            mover = (CharacterController)scene.Objects[Guid.Parse("78a20d46-59cb-4d0c-b319-ce9928e0024d")];
            Check(scene.Warnings.Count == 0 && mover.Body.Name == "Walker", "controller reference");
            Check(mover.BoundingBox.Size.IsEqualApprox(new Vector3(32, 64, 32) * 0.0254f)
                && Mathf.IsEqualApprox(mover.StepHeight, 0.4572f), "converted capsule");
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }

    public override void _PhysicsProcess(double delta)
    {
        try
        {
            ++tick;
            if (tick < 3) return;
            if (tick == 3) Check(mover.TraceDirection(Vector3.Down).Hit, "floor sweep");
            mover.Accelerate(Vector3.Right * 2);
            mover.Velocity += Vector3.Down * 10 * (float)delta;
            mover.Move();
            if (tick != 30) return;
            Check(mover.IsOnGround && mover.Body.GlobalPosition.X > 0.5f, "grounded movement");
            mover.ApplyFriction(1000);
            Check(mover.Velocity.IsZeroApprox(), "friction");
            var start = mover.Body.GlobalPosition;
            mover.Punch(Vector3.Up * 3);
            mover.Move();
            Check(!mover.IsOnGround && mover.Body.GlobalPosition.Y > start.Y, $"jump from {start} to {mover.Body.GlobalPosition}, velocity {mover.Velocity}, grounded {mover.IsOnGround}");
            var target = mover.Body.GlobalPosition + Vector3.Forward * 0.25f;
            mover.MoveTo(target, false);
            Check(mover.Body.GlobalPosition.DistanceTo(target) < 0.002f && mover.Velocity.Y > 2.9f, $"scripted move to {target} got {mover.Body.GlobalPosition} with {mover.Velocity}");
            GD.Print("IRON_GAMEPLAY_CHARACTERIMPORT_PASS");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
