// Additional s&box joint component mappings for the Box3D backend.
#nullable enable
using Godot;
using System;
using System.Text.Json;
using P3 = Godot.PhysicsServer3D;

namespace Iron.Gameplay;

public sealed partial class SboxScene
{
    // Box3D consumes the joint's source X/Y/Z columns, while imported transforms
    // use Godot's right/up/back convention for the local axes too.
    static readonly Basis JointAxes = new(Vector3.Forward, Vector3.Left, Vector3.Up);
    const float TorqueUnit = MetresPerInch * MetresPerInch;

    static Vector2 JointRange(JsonElement c, string key, float scale)
    {
        var pair = Values(Text(c, key, "0,0"), 2);
        return new Vector2(Math.Min(pair[0], pair[1]), Math.Max(pair[0], pair[1])) * scale;
    }

    static (float, float, float) ControlSpring(JsonElement c, string key, float unit)
    {
        if (!c.TryGetProperty(key, out var spring) || spring.ValueKind == JsonValueKind.Null) return default;
        if (spring.ValueKind != JsonValueKind.Object) throw new FormatException($"Invalid {key}");
        float maximum = Number(spring, "Maximum", -1);
        return (Math.Max(0, Number(spring, "Frequency")), Math.Max(0, Number(spring, "Damping")),
            maximum < 0 ? float.MaxValue : maximum * unit);
    }

    static void ConfigureAdvancedJoint(IronSceneImport joint, JsonElement c, bool manual,
        Transform3D poseA, Transform3D poseB, Transform3D worldA)
    {
        switch (joint.Kind)
        {
            case "Sandbox.UprightJoint":
                joint.FrameA = new Transform3D((manual ? joint.FrameA.Basis : poseA.Basis.Inverse()) * JointAxes, joint.FrameA.Origin);
                joint.FrameB = new Transform3D((manual ? joint.FrameB.Basis : poseB.Basis.Inverse()) * JointAxes, joint.FrameB.Origin);
                joint.Frequency = Math.Max(0, Number(c, "Hertz", 2));
                joint.Damping = Math.Max(0, Number(c, "DampingRatio", 0.7f));
                joint.MaxEffort = Math.Max(0, Number(c, "MaxTorque")) * TorqueUnit;
                break;
            case "Sandbox.ControlJoint":
                joint.ControlLinearVelocity = Position(c, "LinearVelocity");
                var spin = Values(Text(c, "AngularVelocity", "0,0,0"), 3);
                joint.ControlAngularVelocity = new Vector3(-spin[1], spin[2], -spin[0]);
                joint.ControlMaxForce = Math.Max(0, Number(c, "MaxVelocityForce")) * MetresPerInch;
                joint.ControlMaxTorque = Math.Max(0, Number(c, "MaxVelocityTorque")) * TorqueUnit;
                (joint.Frequency, joint.Damping, joint.ControlSpringForce) = ControlSpring(c, "LinearSpring", MetresPerInch);
                (joint.AngularFrequency, joint.AngularDamping, joint.ControlSpringTorque) = ControlSpring(c, "AngularSpring", TorqueUnit);
                break;
            case "Sandbox.WheelJoint":
                if (manual)
                {
                    var axes = new Transform3D(JointAxes, Vector3.Zero);
                    joint.FrameA *= axes;
                    joint.FrameB *= axes;
                }
                else
                {
                    // Auto: suspension along source left, axle along source forward.
                    var wheel = worldA * new Transform3D(new Basis(Vector3.Left, Vector3.Up, Vector3.Forward), Vector3.Zero);
                    joint.FrameA = poseA.Inverse() * wheel;
                    joint.FrameB = poseB.Inverse() * wheel;
                }
                joint.Suspension = Flag(c, "EnableSuspension");
                joint.Frequency = Math.Max(0, Number(c, "SuspensionHertz", 10));
                joint.Damping = Math.Max(0, Number(c, "SuspensionDampingRatio", 1));
                joint.Limits = !joint.Suspension || Flag(c, "EnableSuspensionLimit");
                var travel = joint.Suspension ? JointRange(c, "SuspensionLimits", MetresPerInch) : Vector2.Zero;
                joint.Minimum = travel.X;
                joint.Maximum = travel.Y;
                // Sandbox.Physics.WheelJoint scales both public torque caps by 40.
                const float wheelTorque = 40 * TorqueUnit;
                joint.Motor = Flag(c, "EnableSpinMotor");
                joint.Velocity = Mathf.DegToRad(Number(c, "SpinMotorSpeed"));
                joint.MaxEffort = Math.Max(0, Number(c, "MaxSpinTorque")) * wheelTorque;
                joint.Servo = Flag(c, "EnableSteering");
                joint.ServoTarget = Mathf.DegToRad(Number(c, "TargetSteeringAngle"));
                joint.ServoHertz = Math.Max(0, Number(c, "SteeringHertz", 10));
                joint.ServoDamping = Math.Max(0, Number(c, "SteeringDampingRatio", 1));
                joint.SteeringTorque = Math.Max(0, Number(c, "MaxSteeringTorque")) * wheelTorque;
                joint.LimitSteering = Flag(c, "EnableSteeringLimit");
                joint.SteeringRange = JointRange(c, "SteeringLimits", Mathf.Pi / 180);
                break;
        }
    }
}

public partial class IronSceneImport
{
    [Export] public Vector3 ControlLinearVelocity { get; set; }
    [Export] public Vector3 ControlAngularVelocity { get; set; }
    [Export] public float ControlMaxForce { get; set; }
    [Export] public float ControlMaxTorque { get; set; }
    [Export] public float ControlSpringForce { get; set; }
    [Export] public float ControlSpringTorque { get; set; }
    [Export] public bool Suspension { get; set; }
    [Export] public float SteeringTorque { get; set; }
    [Export] public bool LimitSteering { get; set; }
    [Export] public Vector2 SteeringRange { get; set; }

    private Rid _wheelWorld;

    private void ReleaseJointAnchor()
    {
        if (_wheelWorld.IsValid) P3.FreeRid(_wheelWorld);
        _wheelWorld = default;
    }

    private bool ConfigureAdvancedJoint(Rid a, Rid b, Transform3D frameB)
    {
        var joint = JointRid;
        switch (Kind)
        {
            case "Sandbox.PhysicsFilter":
                // Box3D backs unconstrained 6DOF with a native filter joint.
                P3.JointMakeGeneric6Dof(joint, a, FrameA, b, frameB);
                foreach (var axis in new[] { Vector3.Axis.X, Vector3.Axis.Y, Vector3.Axis.Z })
                {
                    P3.Generic6DofJointSetFlag(joint, axis, P3.G6DofJointAxisFlag.EnableLinearLimit, false);
                    P3.Generic6DofJointSetFlag(joint, axis, P3.G6DofJointAxisFlag.EnableAngularLimit, false);
                }
                return true;
            case "Sandbox.UprightJoint":
                return Box3D.ParallelJointMake(joint, a, FrameA, b, frameB) &&
                    Box3D.ParallelJointSetSpring(joint, Frequency, Damping, MaxEffort);
            case "Sandbox.ControlJoint":
                return Box3D.MotorJointMake(joint, a, FrameA, b, frameB) &&
                    Box3D.MotorJointSetLinearVelocity(joint, ControlLinearVelocity, ControlMaxForce) &&
                    Box3D.MotorJointSetAngularVelocity(joint, ControlAngularVelocity, ControlMaxTorque) &&
                    Box3D.MotorJointSetLinearSpring(joint, Frequency, Damping, ControlSpringForce) &&
                    Box3D.MotorJointSetAngularSpring(joint, AngularFrequency, AngularDamping, ControlSpringTorque);
            case "Sandbox.WheelJoint":
                // The owner is the wheel. Box3D requires an explicit first body for the chassis.
                if (!b.IsValid)
                {
                    _wheelWorld = b = P3.BodyCreate();
                    P3.BodySetMode(b, P3.BodyMode.Static);
                    P3.BodySetSpace(b, _a!.GetWorld3D().Space);
                }
                return Box3D.WheelJointMake(joint, b, frameB, a, FrameA) &&
                    Box3D.WheelJointSetSuspension(joint, Suspension, Frequency, Damping) &&
                    Box3D.WheelJointSetSuspensionLimits(joint, Limits, Minimum, Maximum) &&
                    Box3D.WheelJointSetSpinMotor(joint, Motor, Velocity, MaxEffort) &&
                    Box3D.WheelJointSetSteering(joint, Servo, ServoTarget, ServoHertz, ServoDamping, SteeringTorque) &&
                    Box3D.WheelJointSetSteeringLimits(joint, LimitSteering, SteeringRange.X, SteeringRange.Y);
            default:
                return false;
        }
    }
}
