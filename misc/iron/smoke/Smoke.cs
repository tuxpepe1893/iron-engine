using Godot;
using System;

public partial class Smoke : Node
{
    private RigidBody2D _body2;
    private RigidBody3D _body3;
    private int _frames;
    private TimeSince _sinceReady;
    private TimeUntil _countdown;
    private RealTimeSince _realElapsed;
    private RealTimeUntil _realDeadline;

    public override void _Ready()
    {
        try
        {
            _sinceReady = 0;
            _countdown = 0.25;
            _realElapsed = 0;
            _realDeadline = 0;
            Require(!_countdown && _countdown.Fraction == 0 && _realDeadline, "Initial countdown state");
            Require(((TimeUntil)0).Fraction == 1 && _realDeadline.Fraction == 1, "Instant countdown state");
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
            floor3.Tags.Add("floor");
            AddChild(floor3);
            var area = new Area3D { Position = new Vector3(0, 2, 0), CollisionLayer = 2 };
            area.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = Vector3.One } });
            area.Tags.Add("sensor");
            AddChild(area);
            Tags.Add("world");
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
            Require(_sinceReady > 0 && _countdown && _countdown.Fraction == 1, "Scene time did not advance");
            Require(_realElapsed > 0 && _realDeadline.Relative < 0, "Monotonic time did not advance");
            Require(_body2.Position.Y > 150 && _body2.Position.Y < 195, $"2D collision failed: {_body2.Position}");
            Require(Math.Abs(_body3.Position.Y) < 0.2, $"3D collision failed: {_body3.Position}");
            var ray2 = GetViewport().World2D.DirectSpaceState.IntersectRay(
                PhysicsRayQueryParameters2D.Create(new Vector2(100, 0), new Vector2(100, 300)));
            var ray3 = GetViewport().World3D.DirectSpaceState.IntersectRay(
                PhysicsRayQueryParameters3D.Create(new Vector3(5, 3, 0), new Vector3(5, -3, 0)));
            Require(ray2.Count > 0, "2D ray query failed");
            Require(ray3.Count > 0, "3D ray query failed");
            CheckSceneTrace();
            GD.Print("IRON_SMOKE_PASS: C#, no GDScript, default Box2D/Box3D, gravity, collisions, ray queries, tags, scene traces");
            GetTree().Quit();
        }
        catch (Exception error) { Fail(error); }
    }
    private void CheckSceneTrace()
    {
        var trace = GetViewport().World3D.Trace;
        var start = new Vector3(0, 4, 0);
        var end = new Vector3(0, -4, 0);
        var ray = trace.Ray(start, end);
        var all = ray.RunAll();
        Require(all.Length == 2 && all[0].GameObject == _body3 && all[1].HasTag("floor")
            && all[0].Fraction < all[1].Fraction, "Expected dynamic body then floor");
        var sensor = ray.HitTriggersOnly().WithMask(2).Run();
        Require(sensor.Hit && sensor.IsTrigger && sensor.HasTag("sensor") && sensor.Normal.Y > 0.9f,
            "Trigger trace failed");
        Require(ray.HitTriggers().WithoutTags("sensor").Run().GameObject == _body3, "Trigger exclusion");
        Require(ray.IgnoreGameObject(_body3).Run().HasTag("floor") &&
            !ray.IgnoreGameObjectHierarchy(this).Run().Hit, "Object and hierarchy exclusion");
        var floor = ray.WithAllTags("floor", "world").Run();
        Require(floor.Hit && !floor.StartedSolid && Math.Abs(floor.Distance - 4.5f) < 0.05f &&
            floor.ShapeIndex == 0 && floor.EndPosition.IsEqualApprox(floor.HitPosition), "Filtered ray");
        var miss = ray.IgnoreStatic().IgnoreDynamic().Run();
        Require(!miss.Hit && miss.Fraction == 1 && miss.EndPosition == end && !ray.WithMask(0).Run().Hit,
            "Miss trace state");
        var sphere = ray.Radius(0.25f).WithAnyTags("unused", "floor").Run();
        Require(sphere.Hit && sphere.Distance < floor.Distance && sphere.Normal.Y > 0.9f, "Sphere sweep");
        var box = trace.Box(Vector3.One, start, end).Rotated(new Quaternion(Vector3.Up, 0.4f)).Run();
        Require(box.GameObject == _body3 && !box.StartedSolid, "Rotated box sweep");
        Require(trace.Capsule(1, 0.25f, start, end).Run().Hit, "Capsule sweep");
        var inside = new Vector3(3, -1, 0);
        Require(trace.Ray(inside, end).Run().StartedSolid, "Ray starting inside");
        using var shape = new SphereShape3D { Radius = 0.1f };
        var overlap = trace.Shape(shape, inside, inside).Run();
        Require(overlap.StartedSolid && overlap.Distance == 0 && overlap.HasTag("floor") &&
            GodotObject.IsInstanceValid(shape), "Stationary overlap and shape ownership");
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
