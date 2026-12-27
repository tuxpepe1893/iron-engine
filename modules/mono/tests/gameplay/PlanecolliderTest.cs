using Godot;
using Iron.Gameplay;
using System;
using System.Threading.Tasks;

public partial class PlanecolliderTest : Node
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private async Task CheckPhysics(StaticBody3D floor, StaticBody3D wall, Area3D sensor)
    {
        var shape = floor.GetNode<CollisionShape3D>("Collider");
        var mesh = (ConcavePolygonShape3D)shape.Shape;
        Check(!mesh.BackfaceCollision && mesh.GetFaces().Length == 6, "Finite one-sided plane");
        var center = new Vector3(-5, 2, -10) * SboxScene.MetresPerInch;
        Check(shape.GlobalPosition.IsEqualApprox(center), "Plane center in source inches");
        var point = center + new Vector3(0.2f, 0, -1);
        var tile = Box3D.BodyGetShapeInstance(floor.GetRid(), 0);
        Check(Box3D.TryCastShapeRay(tile, point + Vector3.Up, point + Vector3.Down, out var hit) &&
            hit.Normal.IsEqualApprox(Vector3.Up) && hit.Position.IsEqualApprox(point), "Near-zero normal falls back to up");
        Check(!Box3D.TryCastShapeRay(tile, point + Vector3.Down, point + Vector3.Up, out _), "No backface hit");
        point = center + Vector3.Right * 0.6f;
        Check(!Box3D.TryCastShapeRay(tile, point + Vector3.Up, point + Vector3.Down, out _), "Outside short edge");

        // The plane's local normal is source +X. Its X and Y sizes still use the
        // first two source scale components, even though the vertices span Y/Z.
        var panel = Box3D.BodyGetShapeInstance(wall.GetRid(), 0);
        var origin = wall.GlobalPosition + new Vector3(-6, 12, -2) * SboxScene.MetresPerInch;
        point = origin + new Vector3(2.4f, 1.4f, 0);
        Check(Box3D.TryCastShapeRay(panel, point + Vector3.Forward, point + Vector3.Back, out hit) &&
            hit.Normal.IsEqualApprox(Vector3.Forward) && hit.Position.IsEqualApprox(point), "Nonuniform wall scaling");
        point = origin + Vector3.Right * 2.6f;
        Check(!Box3D.TryCastShapeRay(panel, point + Vector3.Forward, point + Vector3.Back, out _), "Wall width");
        point = origin + Vector3.Up * 1.6f;
        Check(!Box3D.TryCastShapeRay(panel, point + Vector3.Forward, point + Vector3.Back, out _), "Wall height");

        var ball = new RigidBody3D { Position = center + new Vector3(0.12f, 0.4f, 0) };
        ball.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.15f } });
        AddChild(ball);
        var visitor = new RigidBody3D { GravityScale = 0, Position = sensor.GlobalPosition + Vector3.Up * 0.05f };
        visitor.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.15f } });
        AddChild(visitor);
        for (int i = 0; i < 35; ++i) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        Check(Mathf.Abs(ball.GlobalPosition.Y - center.Y - 0.15f) < 0.02f &&
            Box3D.BodyGetContactManifolds(floor.GetRid()).Length > 0, "Sphere rests on plane");
        Check(Box3D.TryGetShapeReference(sensor.GetRid(), 0, out var detector) &&
            Array.Exists(Box3D.AreaGetShapeOverlaps(detector), v => v.Visitor.Owner == visitor.GetRid()),
            "Sloped plane trigger detects a sphere");
    }

    public override async void _Ready()
    {
        try
        {
            var scene = SboxScene.Parse("""
                {"GameObjects":[
                    {"Name":"Floor","Components":[{"__type":"Sandbox.PlaneCollider",
                        "__guid":"0f6cbee5-2c57-4735-b235-b97ab10a3521","Center":"10,5,2",
                        "Normal":"0,0,0","Scale":"100,40","Friction":0.35,"Static":true}]},
                    {"Name":"Wall","Position":"400,0,0","Scale":"2,3,4","Components":[
                        {"__type":"Sandbox.PlaneCollider","Normal":"3,0,0","Center":"1,2,3","Scale":"100,40"}]},
                    {"Name":"Zone","Position":"-400,0,0","Components":[
                        {"__type":"Sandbox.PlaneCollider","IsTrigger":true,"Normal":"0,1,1"}]}
                ]}
                """);
            Check(scene.Warnings.Count == 0 && scene.UnhandledComponents.Count == 0, string.Join(", ", scene.Warnings));
            var collider = scene.Root.GetNode<CollisionShape3D>("Floor/Collider");
            Check(scene.Objects[Guid.Parse("0f6cbee5-2c57-4735-b235-b97ab10a3521")] == collider, "Plane component identity");
            var attachment = Box3D.BodyGetShapeInstance(collider.GetParent<StaticBody3D>().GetRid(), 0);
            Check(Box3D.TryGetShapeSurfaceMaterial(attachment, out var surface) &&
                Mathf.IsEqualApprox(surface.Material.Friction, 0.35f), "Plane surface material");
            var packed = new PackedScene();
            Check(packed.Pack(scene.Root) == Error.Ok, "Pack planes");
            scene.Root.Free();
            var copy = packed.Instantiate();
            AddChild(copy);
            var sensor = copy.GetNode<Area3D>("Zone/Trigger");
            Check(sensor.IsInGroup("sbox_trigger"), "Trigger registration");
            await CheckPhysics(copy.GetNode<StaticBody3D>("Floor"), copy.GetNode<StaticBody3D>("Wall"), sensor);
            GD.Print("IRON_GAMEPLAY_PLANECOLLIDER_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
