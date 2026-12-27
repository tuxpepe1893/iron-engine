using Godot;
using Iron.Gameplay;
using System;

public partial class JointsimportTest : Node
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public override void _Ready()
    {
        try
        {
            const string scene = """
                {"RootObject":{"Name":"Chain","Children":[
                    {"Name":"Link","Components":[
                        {"__type":"Sandbox.Rigidbody","Gravity":false},
                        {"__type":"Sandbox.BoxCollider","Scale":"5,5,5"},
                        {"__type":"Sandbox.SpringJoint","__guid":"02000000-0000-0000-0000-000000000001",
                         "Body":{"_type":"gameobject","go":"01000000-0000-0000-0000-000000000002"},
                         "Attachment":"Auto","MinLength":0,"MaxLength":50,"Frequency":5,"Damping":0.7},
                        {"__type":"Sandbox.BallJoint","Body":{"go":"01000000-0000-0000-0000-000000000099"}}]},
                    {"Name":"Pivot","Position":"50,0,0","__guid":"01000000-0000-0000-0000-000000000002",
                     "Components":[{"__type":"Sandbox.BoxCollider","Scale":"5,5,5"}]},
                    {"Name":"Door","Components":[
                        {"__type":"Sandbox.Rigidbody","__guid":"01000000-0000-0000-0000-000000000003"},
                        {"__type":"Sandbox.BoxCollider"}],
                     "Children":[{"Name":"Edge","Position":"0,12,0","Components":[
                        {"__type":"Sandbox.HingeJoint","Body":null,"LimitEnabled":true,"MinAngle":-30,"MaxAngle":60,
                         "Motor":"TargetAngle","TargetAngle":25,"Frequency":4,"DampingRatio":0.6}]}]},
                    {"Name":"Latch","Components":[
                        {"__type":"Sandbox.Rigidbody"},{"__type":"Sandbox.BoxCollider"},
                        {"__type":"Sandbox.FixedJoint","Body":{"component_id":"01000000-0000-0000-0000-000000000003"},
                         "Attachment":"LocalFrames","LocalFrame1":{"Position":"0,10,0"},"LocalFrame2":{"Position":"0,0,2"}}]},
                    {"Name":"Rail","Components":[{"__type":"Sandbox.Rigidbody"},{"__type":"Sandbox.BoxCollider"},
                        {"__type":"Sandbox.SliderJoint","MinLength":-5,"MaxLength":15,"EnableCollision":true,
                         "Motor":"TargetPosition","TargetPosition":7,"Frequency":3,"DampingRatio":0.8}]},
                    {"Name":"Socket","Components":[{"__type":"Sandbox.Rigidbody"},{"__type":"Sandbox.BoxCollider"},
                        {"__type":"Sandbox.BallJoint","SwingLimitEnabled":true,"SwingLimit":"0,45",
                         "TwistLimitEnabled":true,"TwistLimit":"-10,30","Motor":"TargetRotation",
                         "TargetRotation":"0,0,0.17364818,0.98480775","Frequency":6,"DampingRatio":0.7}]},
                    {"Name":"Spinner","Components":[{"__type":"Sandbox.Rigidbody"},{"__type":"Sandbox.BoxCollider"},
                        {"__type":"Sandbox.BallJoint","Motor":"TargetVelocity","TargetVelocity":"0,0,3","MaxTorque":1000}]},
                    {"Name":"Ball","Components":[{"__type":"Sandbox.Rigidbody"},{"__type":"Sandbox.BoxCollider"},
                        {"__type":"Sandbox.BallJoint","StartBroken":true}]}
                ]}}
                """;
            var result = SboxScene.Parse(scene);
            var root = result.Root;
            Check(result.Warnings.Count == 1 && result.UnhandledComponents.Count == 1, "Missing target diagnostic");
            var spring = (IronSceneImport)result.Objects[Guid.Parse("02000000-0000-0000-0000-000000000001")];
            Check(!spring.JointRid.IsValid, "No allocation before tree entry");
            var packed = new PackedScene();
            Check(packed.Pack(root) == Error.Ok, "Pack imported joints");
            root.Free();
            var copy = packed.Instantiate();
            AddChild(copy);
            spring = copy.GetNode<IronSceneImport>("Chain/Link/SpringJoint");
            var a = copy.GetNode<RigidBody3D>("Chain/Link");
            var b = copy.GetNode<StaticBody3D>("Chain/Pivot");
            Check(Box3D.JointTryGetNativeState(spring.JointRid, out var state) &&
                state.BodyA == a.GetRid() && state.BodyB == b.GetRid() && !state.CollideConnected, "Forward body reference");
            Check(Box3D.DistanceJointTryGetDrive(spring.JointRid, out var drive) &&
                drive.Live && drive.SpringEnabled && drive.LimitsEnabled && drive.SpringHertz == 5 &&
                Mathf.IsEqualApprox(drive.SpringDampingRatio, 0.7f) && Mathf.IsEqualApprox(drive.UpperLimit, 1.27f) &&
                Mathf.IsEqualApprox(drive.Length, 1.27f), "Benchmark spring settings");
            var hinge = copy.GetNode<IronSceneImport>("Chain/Door/Edge/HingeJoint");
            Check(Box3D.JointTryGetNativeState(hinge.JointRid, out state) && !state.BodyB.IsValid &&
                state.FrameA.Origin.IsEqualApprox(Vector3.Left * 0.3048f) &&
                Mathf.IsEqualApprox(hinge.Maximum, Mathf.Pi / 3), "Parent body and world hinge");
            Check(Box3D.HingeJointTryGetDrive(hinge.JointRid, out var hingeDrive) && hingeDrive.SpringEnabled &&
                Mathf.IsEqualApprox(hingeDrive.TargetAngle, Mathf.DegToRad(25)) && hingeDrive.SpringHertz == 4 &&
                Mathf.IsEqualApprox(hingeDrive.SpringDampingRatio, 0.6f), "Hinge target angle and tuning");
            var weld = copy.GetNode<IronSceneImport>("Chain/Latch/FixedJoint");
            Check(Box3D.JointTryGetNativeState(weld.JointRid, out state) &&
                state.BodyB == copy.GetNode<RigidBody3D>("Chain/Door").GetRid() &&
                state.FrameA.Origin.IsEqualApprox(Vector3.Left * 0.254f) &&
                state.FrameB.Origin.IsEqualApprox(Vector3.Up * 0.0508f), "Component target and independent local frames");
            var rail = copy.GetNode<IronSceneImport>("Chain/Rail/SliderJoint");
            Check(Box3D.SliderJointTryGetDrive(rail.JointRid, out var slide) && slide.Live && slide.LimitsEnabled &&
                Mathf.IsEqualApprox(slide.UpperLimit, 0.381f), "Slider stops");
            Check(slide.SpringEnabled && Mathf.IsEqualApprox(slide.TargetTranslation, 7 * 0.0254f) &&
                slide.SpringHertz == 3 && Mathf.IsEqualApprox(slide.SpringDampingRatio, 0.8f), "Slider target and tuning");
            var socket = copy.GetNode<IronSceneImport>("Chain/Socket/BallJoint").JointRid;
            Check(Mathf.IsEqualApprox(PhysicsServer3D.ConeTwistJointGetParam(socket,
                PhysicsServer3D.ConeTwistJointParam.SwingSpan), Mathf.Pi / 4) &&
                Mathf.IsEqualApprox(PhysicsServer3D.ConeTwistJointGetParam(socket,
                PhysicsServer3D.ConeTwistJointParam.TwistSpan), Mathf.DegToRad(20)), "Ball swing and twist span");
            Check(Box3D.SphericalJointTryGetDrive(socket, out var ball) && ball.Live && ball.SpringEnabled &&
                ball.SpringHertz == 6 && Mathf.IsEqualApprox(ball.SpringDampingRatio, 0.7f) &&
                ball.TargetRotation.AngleTo(new Quaternion(Vector3.Right, Mathf.DegToRad(10))) < 0.001f,
                "Ball target accounts for asymmetric twist midpoint");
            var spinner = copy.GetNode<IronSceneImport>("Chain/Spinner/BallJoint").JointRid;
            Check(Box3D.SphericalJointTryGetDrive(spinner, out var spin) && spin.Live && spin.MotorEnabled &&
                spin.MotorVelocity.IsEqualApprox(Vector3.Right * 3) &&
                Mathf.IsEqualApprox(spin.MaxMotorTorque, 1000 * 0.0254f * 0.0254f), "Ball motor axis and torque");
            Check(!copy.GetNode<IronSceneImport>("Chain/Ball/BallJoint").JointRid.IsValid, "Start broken");
            RemoveChild(copy);
            Check(!spring.JointRid.IsValid && !weld.JointRid.IsValid, "Release on exit");
            AddChild(copy);
            Check(Box3D.DistanceJointTryGetDrive(spring.JointRid, out drive) && drive.Live, "Rebind on re-entry");
            b.Free();
            Check(!spring.JointRid.IsValid, "Endpoint cleanup");
            GD.Print("IRON_GAMEPLAY_JOINTSIMPORT_PASS");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError(e.ToString());
            GetTree().Quit(1);
        }
    }
}
