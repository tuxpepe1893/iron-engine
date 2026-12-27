using Godot;
using Iron.Gameplay;
using System;
using P3 = Godot.PhysicsServer3D;

public partial class JointadvancedTest : Node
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
                {"RootObject":{"Name":"Rig","Children":[
                    {"Name":"Wheel","Position":"0,10,0","Components":[
                        {"__type":"Sandbox.Rigidbody"},{"__type":"Sandbox.BoxCollider"},
                        {"__type":"Sandbox.WheelJoint","Body":{"go":"01000000-0000-0000-0000-000000000002"},
                         "EnableSuspension":true,"SuspensionLimits":"5,-3","EnableSuspensionLimit":true,
                         "SuspensionHertz":8,"SuspensionDampingRatio":0.6,"EnableSpinMotor":true,
                         "SpinMotorSpeed":180,"MaxSpinTorque":10,"EnableSteering":true,
                         "TargetSteeringAngle":15,"MaxSteeringTorque":20,"SteeringHertz":4,
                         "SteeringDampingRatio":0.8,"EnableSteeringLimit":true,"SteeringLimits":"-30,45"}]},
                    {"Name":"Chassis","__guid":"01000000-0000-0000-0000-000000000002",
                     "Components":[{"__type":"Sandbox.BoxCollider"}]},
                    {"Name":"FixedAxle","Components":[
                        {"__type":"Sandbox.Rigidbody"},{"__type":"Sandbox.BoxCollider"},
                        {"__type":"Sandbox.WheelJoint","Attachment":"LocalFrames","LocalFrame1":{"Position":"10,0,0"}}]},
                    {"Name":"Balance","Components":[
                        {"__type":"Sandbox.Rigidbody"},{"__type":"Sandbox.BoxCollider"},
                        {"__type":"Sandbox.UprightJoint","Hertz":3,"DampingRatio":0.5,"MaxTorque":1000}]},
                    {"Name":"Driven","Components":[
                        {"__type":"Sandbox.Rigidbody"},{"__type":"Sandbox.BoxCollider"},
                        {"__type":"Sandbox.ControlJoint","LinearVelocity":"100,0,10","AngularVelocity":"1,2,3",
                         "MaxVelocityForce":100,"MaxVelocityTorque":1000,
                         "LinearSpring":{"Frequency":6,"Damping":0.4,"Maximum":200},
                         "AngularSpring":{"Frequency":8,"Damping":0.5,"Maximum":2000}},
                        {"__type":"Sandbox.PhysicsFilter","Body":{"go":"01000000-0000-0000-0000-000000000002"}}]}
                ]}}
                """;
            var result = SboxScene.Parse(scene);
            Check(result.Warnings.Count == 0 && result.UnhandledComponents.Count == 0, "Advanced components resolved");
            var packed = new PackedScene();
            Check(packed.Pack(result.Root) == Error.Ok, "Pack joints");
            result.Root.Free();
            var copy = packed.Instantiate();
            AddChild(copy);
            var wheel = copy.GetNode<IronSceneImport>("Rig/Wheel/WheelJoint");
            var chassis = copy.GetNode<StaticBody3D>("Rig/Chassis");
            Check(Box3D.JointTryGetNativeState(wheel.JointRid, out var pair) &&
                pair.BodyA == chassis.GetRid() && pair.BodyB == copy.GetNode<RigidBody3D>("Rig/Wheel").GetRid() &&
                pair.FrameA.Origin.IsEqualApprox(Vector3.Left * 0.254f) &&
                pair.FrameB.Basis.X.IsEqualApprox(Vector3.Left) && pair.FrameB.Basis.Z.IsEqualApprox(Vector3.Forward),
                "Wheel chassis first and auto axes");
            Check(Box3D.WheelJointTryGetState(wheel.JointRid, out var w) && w.Live &&
                w.EnableSuspensionSpring && w.EnableSuspensionLimit && w.SuspensionHertz == 8 && w.SuspensionDampingRatio == 0.6f &&
                Mathf.IsEqualApprox(w.LowerSuspensionLimit, -0.0762f) && Mathf.IsEqualApprox(w.UpperSuspensionLimit, 0.127f) &&
                w.EnableSpinMotor && Mathf.IsEqualApprox(w.SpinSpeed, Mathf.Pi) && Mathf.IsEqualApprox(w.MaxSpinTorque, 0.258064f) &&
                w.EnableSteering && w.SteeringHertz == 4 && w.SteeringDampingRatio == 0.8f && w.EnableSteeringLimit &&
                Mathf.IsEqualApprox(w.TargetSteeringAngle, Mathf.Pi / 12) && Mathf.IsEqualApprox(w.MaxSteeringTorque, 0.516128f) &&
                Mathf.IsEqualApprox(w.LowerSteeringLimit, -Mathf.Pi / 6) && Mathf.IsEqualApprox(w.UpperSteeringLimit, Mathf.Pi / 4),
                "Suspension, spin and steering");
            var fixedAxle = copy.GetNode<IronSceneImport>("Rig/FixedAxle/WheelJoint");
            Check(Box3D.WheelJointTryGetState(fixedAxle.JointRid, out w) && w.Live && !w.EnableSuspensionSpring &&
                w.EnableSuspensionLimit && w.LowerSuspensionLimit == 0 && w.UpperSuspensionLimit == 0 &&
                Box3D.JointTryGetNativeState(fixedAxle.JointRid, out pair) && pair.BodyA.IsValid &&
                pair.FrameB.Origin.IsEqualApprox(Vector3.Forward * 0.254f) && pair.FrameB.Basis.Z.IsEqualApprox(Vector3.Up),
                "World chassis with locked travel and local frames");
            var balance = copy.GetNode<IronSceneImport>("Rig/Balance/UprightJoint");
            Check(Box3D.ParallelJointTryGetState(balance.JointRid, out var upright) && upright.Live &&
                upright.FrameA.Basis.Z.IsEqualApprox(Vector3.Up) && upright.Hertz == 3 && upright.DampingRatio == 0.5f &&
                Mathf.IsEqualApprox(upright.MaxTorque, 0.64516f), "Upright world alignment");
            var control = copy.GetNode<IronSceneImport>("Rig/Driven/ControlJoint");
            Check(Box3D.MotorJointTryGetState(control.JointRid, out var m) && m.Live &&
                m.LinearVelocity.IsEqualApprox(new Vector3(0, 0.254f, -2.54f)) &&
                m.AngularVelocity.IsEqualApprox(new Vector3(-2, 3, -1)) &&
                Mathf.IsEqualApprox(m.MaxVelocityForce, 2.54f) && Mathf.IsEqualApprox(m.MaxVelocityTorque, 0.64516f) &&
                m.LinearHertz == 6 && m.LinearDampingRatio == 0.4f && Mathf.IsEqualApprox(m.MaxSpringForce, 5.08f) &&
                m.AngularHertz == 8 && m.AngularDampingRatio == 0.5f && Mathf.IsEqualApprox(m.MaxSpringTorque, 1.29032f),
                "Independent velocity and spring controls");
            var filter = copy.GetNode<IronSceneImport>("Rig/Driven/PhysicsFilter");
            Check(P3.JointIsDisabledCollisionsBetweenBodies(filter.JointRid) &&
                filter.GetNode<StaticBody3D>(filter.BodyB) == chassis, "Collision filter");
            foreach (var axis in new[] { Vector3.Axis.X, Vector3.Axis.Y, Vector3.Axis.Z })
                Check(!P3.Generic6DofJointGetFlag(filter.JointRid, axis, P3.G6DofJointAxisFlag.EnableLinearLimit) &&
                    !P3.Generic6DofJointGetFlag(filter.JointRid, axis, P3.G6DofJointAxisFlag.EnableAngularLimit), "Filter imposes no limits");
            RemoveChild(copy);
            Check(!wheel.JointRid.IsValid && !fixedAxle.JointRid.IsValid && !control.JointRid.IsValid &&
                !filter.JointRid.IsValid && !balance.JointRid.IsValid, "Release on exit");
            AddChild(copy);
            Check(Box3D.WheelJointTryGetState(fixedAxle.JointRid, out w) && w.Live, "Rebind world wheel");
            chassis.Free();
            Check(!wheel.JointRid.IsValid && !filter.JointRid.IsValid, "Release on chassis removal");
            copy.Free();
            GD.Print("IRON_GAMEPLAY_JOINTADVANCED_PASS");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError(e.ToString());
            GetTree().Quit(1);
        }
    }
}
