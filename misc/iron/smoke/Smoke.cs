using Godot;
using System;

public partial class Smoke : Node
{
    private RigidBody2D _body2;
    private RigidBody3D _body3;
    private int _frames;

    public override void _Ready()
    {
        try
        {
            var version = Engine.GetVersionInfo();
            Require(version["string"].AsString() == "0.2.0 \"Jackboot\"", "Iron release version is incorrect");
            Require(version["iron_version"].AsString() == "0.2.0", "Iron numeric release is incorrect");
            Require(version["codename"].AsString() == "Jackboot", "Iron codename is incorrect");
            Require(version["major"].AsInt32() == 4 && version["minor"].AsInt32() == 8,
                "Upstream project/API compatibility changed");
            Require(!ClassDB.ClassExists("GDScript"), "GDScript is still registered");
            Require(ClassDB.ClassExists("CSharpScript"), "C# is unavailable");
            Require(PhysicsServer2D.Singleton.GetClass() == "Box2DPhysicsServer2D", "Box2D is not the default");
            Require(PhysicsServer3D.Singleton.GetClass() == "Box3DPhysicsServer3D", "Box3D is not the default");
            var floor2 = new StaticBody2D { Position = new Vector2(0, 200) };
            floor2.AddChild(new CollisionShape2D { Shape = new RectangleShape2D { Size = new Vector2(400, 20) }, OneWayCollision = true, OneWayCollisionDirection = Vector2.Down });
            AddChild(floor2);
            _body2 = new RigidBody2D { Position = Vector2.Zero };
            _body2.AddChild(new CollisionShape2D { Shape = new CircleShape2D { Radius = 10 } });
            AddChild(_body2);
            var floor3 = new StaticBody3D { Position = new Vector3(0, -1, 0) };
            floor3.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(20, 1, 20) } });
            AddChild(floor3);
            _body3 = new RigidBody3D { Position = new Vector3(0, 3, 0) };
            _body3.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.5f } });
            AddChild(_body3);
        }
        catch (Exception error) { Fail(error); }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (++_frames != 180) return;
        try
        {
            Require(_body2.Position.Y > 150 && _body2.Position.Y < 195, $"2D collision failed: {_body2.Position}");
            Require(Math.Abs(_body3.Position.Y) < 0.2, $"3D collision failed: {_body3.Position}");
            var ray2 = GetViewport().World2D.DirectSpaceState.IntersectRay(
                PhysicsRayQueryParameters2D.Create(new Vector2(100, 0), new Vector2(100, 300)));
            var ray3 = GetViewport().World3D.DirectSpaceState.IntersectRay(
                PhysicsRayQueryParameters3D.Create(new Vector3(5, 3, 0), new Vector3(5, -3, 0)));
            Require(ray2.Count > 0, "2D ray query failed");
            Require(ray3.Count > 0, "3D ray query failed");
            GD.Print("IRON_SMOKE_PASS: C#, no GDScript, default Box2D/Box3D, gravity, collisions, ray queries");
            GetTree().Quit();
        }
        catch (Exception error) { Fail(error); }
    }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
    private void Fail(Exception error)
    {
        GD.PrintErr("IRON_SMOKE_FAIL: " + error);
        SetPhysicsProcess(false);
        GetTree().Quit(1);
    }
}
