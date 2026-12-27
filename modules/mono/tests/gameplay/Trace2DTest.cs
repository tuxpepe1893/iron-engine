using System;
using System.Linq;
using Godot;

public partial class Trace2DTest : Node
{
    private readonly StaticBody2D _wall = new();
    private readonly RigidBody2D _dynamic = new() { GravityScale = 0 };
    private readonly CharacterBody2D _character = new();
    private readonly Area2D _sensor = new() { CollisionLayer = 2 };
    private const ulong HighLayer = 1UL << 45;
    private int _ticks;

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private void Place(CollisionObject2D body, float x, float y, string tag)
    {
        body.Position = new Vector2(x, y);
        body.AddChild(new CollisionShape2D { Shape = new RectangleShape2D { Size = new Vector2(20, 40) } });
        body.Tags.Add(tag);
        AddChild(body);
    }

    public override void _Ready()
    {
        Tags.Add("level");
        Place(_sensor, 50, 0, "sensor");
        Place(_wall, 100, 0, "wall");
        _wall.AddChild(new CollisionShape2D { Position = new Vector2(20, 0), Shape = new CircleShape2D { Radius = 5 } });
        Place(_dynamic, 180, 0, "crate");
        Place(_character, 260, 0, "player");
        for (int i = 0; i < 40; i++) Place(new StaticBody2D(), 100, 500, "crowd");
    }

    public override void _PhysicsProcess(double delta)
    {
        if (++_ticks != 3) return;
        try
        {
            CheckTraces();
            GD.Print("IRON_GAMEPLAY_TRACE2D_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void CheckTraces()
    {
        var trace = GetViewport().World2D.Trace;
        var from = Vector2.Zero;
        var to = new Vector2(320, 0);
        var ray = trace.Ray(from, to);
        var hits = ray.RunAll();
        Check(hits.Length == 3 && hits[0].GameObject == _wall && hits[1].GameObject == _dynamic
            && hits[2].GameObject == _character, "ray order and compound collider deduplication");
        var first = hits[0];
        Check(!first.StartedSolid && first.ShapeIndex == 0 && first.Normal.X < -0.99f
            && Math.Abs(first.Distance - 90) < 0.1 && first.HitPosition.IsEqualApprox(first.EndPosition),
            "ray hit geometry");
        Check(ray.HitTriggersOnly().WithMask(2).Run().GameObject == _sensor && ray.HitTriggers().Run().IsTrigger,
            "trigger-only and mixed casts");
        Check(ray.IgnoreStatic().IgnoreDynamic().Run().GameObject == _character, "keyframed body");
        Check(ray.IgnoreKeyframed().IgnoreGameObject(_wall).Run().GameObject == _dynamic, "dynamic body");
        Check(!ray.IgnoreGameObjectHierarchy(this).Run().Hit, "hierarchy exclusion");
        Check(ray.WithAllTags("LEVEL", "crate").Run().GameObject == _dynamic, "inherited tags");
        Check(ray.HitTriggers().WithoutTags("wall", "sensor").WithAnyTags("other", "player").Run().HasTag("player"),
            "combined filters");
        var miss = ray.WithMask(0).Run();
        Check(!miss.Hit && miss.EndPosition == to && miss.Fraction == 1 && miss.ShapeIndex == -1, "miss state");

        var circle = trace.Circle(10, from, to).RunAll();
        Check(circle.Length == 3 && circle[0].Distance < first.Distance && circle[0].Normal.X < -0.99f,
            "circle sweep and exclusion refresh");
        var rectangle = trace.Box(new Vector2(40, 8), from, to);
        Check(rectangle.Run().Distance < rectangle.Rotated(Mathf.Pi / 2).Run().Distance, "rotated box");
        Check(trace.Capsule(30, 5, from, to).WithTag("crate").Run().GameObject == _dynamic, "filtered capsule");
        var bounds = new Rect2(10, -5, 20, 10);
        var offset = trace.Box(bounds, from, to);
        var shifted = offset.Run();
        Check(shifted.GameObject == _wall && Math.Abs(shifted.Distance - 60) < 1 &&
            Math.Abs(shifted.HitPosition.X - 90) < 1 && shifted.StartPosition == from,
            "offset box reports travel of the origin and contact on the wall");
        Check(ray.Size(bounds.Position, bounds.End).Run().EndPosition.IsEqualApprox(shifted.EndPosition),
            "local box corner overload");
        var pivot = _wall.Position - Vector2.Down * 20;
        var rotated = offset.FromTo(pivot, pivot).Rotated(Mathf.Pi / 2).Run();
        Check(rotated.StartedSolid && rotated.EndPosition == pivot && rotated.GameObject == _wall,
            "offset box rotates about the trace origin");
        Check(offset.Radius(10).Run().EndPosition.IsEqualApprox(circle[0].EndPosition),
            "changing shape resets the box offset");
        var inside = _wall.Position;
        var exiting = trace.Ray(inside, to).RunAll();
        Check(exiting.Length == 3 && exiting[0].StartedSolid && exiting[0].Distance == 0
            && !exiting[1].StartedSolid, "initial overlaps precede subsequent ray hits");
        using var shape = new CircleShape2D { Radius = 2 };
        var overlap = trace.Shape(shape, inside, inside).Run();
        Check(overlap.StartedSolid && overlap.HasTag("wall") && GodotObject.IsInstanceValid(shape),
            "stationary shape and caller ownership");
        var crowd = new Vector2(100, 500);
        var many = trace.Shape(shape, crowd, crowd).RunAll();
        Check(many.Length == 40 && many.All(result => result.StartedSolid) &&
            many.Select(result => result.ColliderId).Distinct().Count() == 40, "paged overlaps");

        Check(Box2D.ObjectSetCollisionFilter(_wall.GetRid(), new BoxCollisionFilter(HighLayer, ulong.MaxValue)),
            "set 64-bit collision layer");
        Check(ray.WithMask(HighLayer).Run().GameObject == _wall && ray.WithMask(1).Run().GameObject == _dynamic,
            "64-bit ray filter");
        Check(ray.Radius(5).WithMask(HighLayer).Run().GameObject == _wall, "64-bit sweep filter");
    }
}
