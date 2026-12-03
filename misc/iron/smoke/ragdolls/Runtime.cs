using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using IronRagdollSmoke;

public partial class Runtime : Node
{
    private async Task Frames(int count) { for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame); }
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    public override async void _Ready()
    {
        try
        {
            Check(PhysicsServer2D.Singleton.GetClass() == "Box2DPhysicsServer2D", "Wrong 2D backend");
            Check(PhysicsServer3D.Singleton.GetClass() == "Box3DPhysicsServer3D", "Wrong 3D backend");
            await Test2D(); await Test3D(); await TestDenseMesh();
            GD.Print("IRON_RAGDOLLS_PASS"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
    private async Task TestDenseMesh()
    {
        var root = new Node3D { Position = new(100, 0, 100) }; AddChild(root);
        var faces = new System.Collections.Generic.List<Vector3>();
        const int cells = 64;
        for (int z = 0; z < cells; z++) for (int x = 0; x < cells; x++)
        {
            var a = new Vector3(-1 + x * 2f / cells, 0, -1 + z * 2f / cells);
            var b = a + new Vector3(2f / cells, 0, 0); var c = b + new Vector3(0, 0, 2f / cells); var d = a + new Vector3(0, 0, 2f / cells);
            faces.AddRange(new[] { a, b, c, a, c, d });
        }
        var floor = new StaticBody3D(); floor.AddChild(new CollisionShape3D { Shape = new ConcavePolygonShape3D { Data = faces.ToArray() } }); root.AddChild(floor);
        var body = new RigidBody3D { Position = new(0, 1, 0), Mass = 1 }; body.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = .4f } }); root.AddChild(body);
        await Frames(180);
        Check(body.Position.IsFinite() && body.Position.Y > .35f && body.Position.Y < .6f && body.LinearVelocity.Length() < .1f, "Dense mesh lost supporting contacts");
        GD.Print("IRON_DENSE_MESH_PASS triangles=8192"); root.QueueFree(); await Frames(2);
    }
    private async Task Test2D()
    {
        var root = new Node2D(); AddChild(root);
        var floor = new StaticBody2D { Position = new(0, 360), CollisionMask = 2 };
        floor.AddChild(new CollisionShape2D { Shape = new RectangleShape2D { Size = new(2000, 40) } }); root.AddChild(floor);
        var skeleton = new Skeleton2D(); root.AddChild(skeleton);
        var bones = new Bone2D[3];
        for (int i = 0; i < 3; i++)
        {
            bones[i] = new Bone2D { Name = "Bone" + i, Position = new(0, i == 0 ? 80 : 40), Rest = new Transform2D(0, new Vector2(0, i == 0 ? 80 : 40)) };
            bones[i].SetAutocalculateLengthAndAngle(false); bones[i].SetLength(40);
            if (i == 0) skeleton.AddChild(bones[i]); else bones[i - 1].AddChild(bones[i]);
        }
        await Frames(2);
        var bodies = new PhysicalBone2D[3];
        for (int i = 0; i < 3; i++)
        {
            bodies[i] = new PhysicalBone2D { Name = "Body" + i,  CollisionLayer = 2, CollisionMask = 1, Mass = 2, AngularDamp = 1 };
            bodies[i].Set("bone2d_index", i);
            bodies[i].AddChild(new CollisionShape2D { Position = new(0, 18), Shape = new CapsuleShape2D { Radius = 7, Height = 36 } });
            if (i > 0) bodies[i].AddChild(new PinJoint2D { AngularLimitEnabled = true, AngularLimitLower = -.7f, AngularLimitUpper = .7f });
            if (i == 0) skeleton.AddChild(bodies[i]); else bodies[i - 1].AddChild(bodies[i]);
            bodies[i].SimulatePhysics = true;
        }
        PhysicsServer2D.BodySetContinuousCollisionDetectionMode(bodies[2].GetRid(), PhysicsServer2D.CcdMode.CastShape);
        Check(PhysicsServer2D.BodyGetContinuousCollisionDetectionMode(bodies[2].GetRid()) == PhysicsServer2D.CcdMode.CastShape, "CCD mode readback inverted");
        PhysicsServer2D.BodySetContinuousCollisionDetectionMode(bodies[2].GetRid(), PhysicsServer2D.CcdMode.Disabled);
        Check(PhysicsServer2D.BodyGetContinuousCollisionDetectionMode(bodies[2].GetRid()) == PhysicsServer2D.CcdMode.Disabled, "Disabled CCD mode readback inverted");
        bodies[2].ApplyCentralImpulse(new(30, 0));
        await Frames(180);
        GD.Print("2D body positions: " + string.Join("; ", bodies.Select(b => b.GlobalPosition.ToString() + " velocity=" + b.LinearVelocity)));
        Check(bodies.All(b => b.IsSimulatingPhysics() && b.GlobalPosition.IsFinite() && b.GlobalPosition.Y < 345), "2D ragdoll invalid or fell through floor");
        Check(bodies[0].GlobalPosition.Y > 180, "2D ragdoll did not fall");
        for (int i = 1; i < 3; i++) Check(Math.Abs(bodies[i].GlobalPosition.DistanceTo(bodies[i-1].GlobalPosition) - 40) < 8, "2D ragdoll joint collapsed or separated");
        foreach (var body in bodies) body.SimulatePhysics = false;
        await Frames(2); Check(bodies.All(b => !b.IsSimulatingPhysics()), "2D ragdoll did not stop");
        foreach (var body in bodies) body.SimulatePhysics = true;
        await Frames(60); Check(bodies[0].GlobalPosition.Y > 100, "2D ragdoll did not restart");
        GD.Print("IRON_RAGDOLL_2D_PASS"); root.QueueFree(); await Frames(2);
    }
    private async Task Test3D()
    {
        var root = new Node3D(); AddChild(root);
        var floor = new StaticBody3D(); floor.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new(30, 1, 30) } }); root.AddChild(floor);
        var rig = new Skeleton3D { Position = new(0, 4, 0) }; root.AddChild(rig);
        rig.AddBone("Hips"); rig.SetBoneRest(0, new Transform3D(Basis.Identity, Vector3.Zero));
        rig.AddBone("Spine"); rig.SetBoneParent(1, 0); rig.SetBoneRest(1, new Transform3D(Basis.Identity, new Vector3(0, .3f, 0))); rig.ResetBonePoses();
        var simulator = RagdollRig.Build(rig); await Frames(2);
        var bodies = RagdollRig.Bodies(simulator);
        bodies[1].JointType = PhysicalBone3D.JointTypeEnum.Slider;
        bodies[1].Set("joint_constraints/linear_limit_restitution", .2f);
        bodies[1].Set("joint_constraints/linear_limit_damping", .75f);
        // Recreate the joint; this exercises _reload_joint, not just setters.
        simulator.RemoveChild(bodies[1]); simulator.AddChild(bodies[1]);
        var damping = PhysicsServer3D.SliderJointGetParam(bodies[1].GetJointRid(), PhysicsServer3D.SliderJointParam.LinearLimitDamping);
        Check(Math.Abs(damping - .75) < .001, "Physical-bone slider damping overwritten during joint reload: " + damping);
        bodies[1].JointType = PhysicalBone3D.JointTypeEnum.Cone;
        simulator.Active = true; simulator.PhysicalBonesStartSimulation(); bodies[1].ApplyCentralImpulse(Vector3.Right * 4);
        await Frames(180);
        Check(bodies.All(b => b.IsSimulatingPhysics() && b.GlobalPosition.IsFinite() && b.GlobalPosition.Y > .45f), "3D ragdoll invalid or fell through floor");
        Check(bodies[0].GlobalPosition.Y < 2 && bodies[0].GlobalPosition.DistanceTo(bodies[1].GlobalPosition) < .7f, "3D ragdoll failed gravity or joint constraint");
        simulator.PhysicalBonesStopSimulation(); simulator.Active = false; await Frames(2);
        Check(bodies.All(b => !b.IsSimulatingPhysics()), "3D ragdoll did not stop");
        GD.Print("IRON_RAGDOLL_3D_PASS"); root.QueueFree(); await Frames(2);
    }
}
