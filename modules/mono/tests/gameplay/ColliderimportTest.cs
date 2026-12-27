using Godot;
using Iron.Gameplay;
using System;

public partial class ColliderimportTest : Node
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public override void _Ready()
    {
        try
        {
            const string scene = """
                {"GameObjects":[
                    {"Name":"Pawn","Components":[
                        {"__type":"Sandbox.Rigidbody","Locking":{"X":true,"Y":true,"Yaw":true,"Roll":true},
                         "GravityScale":0.5,"EnhancedCcd":true},
                        {"__type":"Sandbox.CapsuleCollider","Start":"10,0,0","End":"30,0,0","Radius":5,
                         "__guid":"38eb0100-1e20-41e1-8601-fddcc3181f7f"},
                        {"__type":"Sandbox.CapsuleCollider","Start":"1,0,0","End":"1,0,0","IsTrigger":true}
                    ]},
                    {"Name":"Floor","Components":[{"__type":"Sandbox.ModelCollider"},
                        {"__type":"Sandbox.ModelRenderer","Model":"floor.vmdl"}]},
                    {"Name":"Dynamic","Components":[{"__type":"Sandbox.Rigidbody"},
                        {"__type":"Sandbox.ModelCollider","Model":"floor.vmdl"}]},
                    {"Name":"Missing","Components":[{"__type":"Sandbox.ModelCollider","Model":"missing.vmdl"}]},
                    {"Name":"Cone","Components":[{"__type":"Sandbox.HullCollider","Type":"Cone",
                        "Center":"0,0,10","Slices":8,"Radius":10,"Height":20}]},
                    {"Name":"Hull","Components":[{"__type":"Sandbox.HullCollider","Type":"Points",
                        "Points":["0,0,0","10,0,0","0,10,0","0,0,10"],"IsTrigger":true}]},
                    {"Name":"Beam","Components":[{"__type":"Sandbox.SpotLight","Radius":100,"ConeOuter":30,
                        "ConeInner":20,"Attenuation":2,"LightColor":"2,1,0,1","Intensity":3,"Shadows":true}]}
                ]}
                """;
            var result = SboxScene.Parse(scene, path => path == "floor.vmdl" ? new BoxMesh() : null);
            var root = result.Root;
            var body = root.GetNode<RigidBody3D>("Pawn");
            Check(body.AxisLockLinearX && !body.AxisLockLinearY && body.AxisLockLinearZ &&
                !body.AxisLockAngularX && body.AxisLockAngularY && body.AxisLockAngularZ &&
                body.GravityScale == 0.5f && body.ContinuousCd, "Rigid body coordinate mapping");
            var capsule = (CollisionShape3D)result.Objects[Guid.Parse("38eb0100-1e20-41e1-8601-fddcc3181f7f")];
            var shape = (CapsuleShape3D)capsule.Shape;
            Check(Mathf.IsEqualApprox(shape.Height, 0.762f) && Mathf.IsEqualApprox(shape.Radius, 0.127f) &&
                capsule.Position.IsEqualApprox(Vector3.Forward * 0.508f) &&
                capsule.Basis.Y.IsEqualApprox(Vector3.Forward), "Endpoint capsule");
            Check(body.GetNode<CollisionShape3D>("Trigger/Collider").Shape is SphereShape3D, "Zero segment trigger");
            Check(root.GetNode("Floor") is StaticBody3D &&
                root.GetNode<CollisionShape3D>("Floor/Collider").Shape is ConcavePolygonShape3D &&
                root.GetNode<CollisionShape3D>("Dynamic/Collider").Shape is ConvexPolygonShape3D, "Resolved mesh fallback");
            Check(result.Warnings.Count == 1 && !root.HasNode("Missing/Collider"), "Missing mesh diagnostic");
            var cone = root.GetNode<CollisionShape3D>("Cone/Collider");
            Check(cone.Shape is ConvexPolygonShape3D { Points.Length: 9 } &&
                cone.Position.IsEqualApprox(Vector3.Up * 0.254f), "Cone points and center");
            var hull = (ConvexPolygonShape3D)root.GetNode<CollisionShape3D>("Hull/Trigger/Collider").Shape;
            Check(hull.Points.Length == 4 && hull.Points[1].IsEqualApprox(Vector3.Forward * 0.254f), "Local hull coordinates");
            var spot = root.GetNode<SpotLight3D>("Beam/Light");
            Check(Mathf.IsEqualApprox(spot.SpotRange, 2.54f) && spot.SpotAngle == 30 &&
                spot.SpotAttenuation == 2 && spot.SpotAngleAttenuation > 1 &&
                spot.LightEnergy == 6 && spot.ShadowEnabled, "Spot cone and energy");
            var packed = new PackedScene();
            Check(packed.Pack(root) == Error.Ok, "Pack imported components");
            var copy = packed.Instantiate();
            Check(copy.HasNode("Pawn/Trigger/Collider") && copy.HasNode("Beam/Light"), "Persistent nodes");
            copy.Free();
            root.Free();
            GD.Print("IRON_GAMEPLAY_COLLIDERIMPORT_PASS");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError(e.ToString());
            GetTree().Quit(1);
        }
    }
}
