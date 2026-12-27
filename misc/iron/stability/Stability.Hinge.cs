using Godot;
using System;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task HingeDrive()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		var chassis = Body(space, Sphere(.1f));
		var rotor = Body(space, Sphere(.5f));
		P3.BodySetMode(rotor, P3.BodyMode.Rigid);
		P3.BodySetParam(rotor, P3.BodyParameter.GravityScale, 0f);
		P3.BodySetParam(rotor, P3.BodyParameter.Mass, 1f);
		P3.BodySetConstantForce(rotor, Vector3.Up * 6);
		var joint = Own(P3.JointCreate());
		Box3DHingeDrive Drive()
		{
			Require(Box3D.HingeJointTryGetDrive(joint, out var drive), "Hinge drive unavailable");
			return drive;
		}
		Require(!Box3D.HingeJointSetMotor(joint, true, 1, 1) && !Box3D.JointTryGetReaction(joint, out _), "Unconfigured hinge accepted a motor or returned a reaction");
		// Orient the hinge along world X to test signed speed projection, independent of world Z.
		var frame = new Transform3D(new Basis(Vector3.Up, Mathf.Pi * .5f), Vector3.Zero);
		P3.JointMakeHinge(joint, chassis, frame, rotor, frame);
		P3.JointDisableCollisionsBetweenBodies(joint, true);
		Require(Drive() is { Live: true, MotorEnabled: false, SpringEnabled: false, LimitsEnabled: false }, "Wrong hinge defaults");
		P3.HingeJointSetParam(joint, P3.HingeJointParam.LimitLower, -.6f);
		P3.HingeJointSetParam(joint, P3.HingeJointParam.LimitUpper, .8f);
		P3.HingeJointSetFlag(joint, P3.HingeJointFlag.UseLimit, true);
		Require(Box3D.HingeJointSetMotor(joint, true, 2, 5), "Hinge motor setup failed");
		Require(!Box3D.HingeJointSetMotor(joint, false, float.NaN, 1) && !Box3D.HingeJointSetMotor(joint, false, 2, -1)
			&& !Box3D.HingeJointSetSpring(joint, true, 4, 2, 1) && !Box3D.HingeJointSetSpring(joint, true, 0, -1, 1)
			&& !Box3D.HingeJointSetSpring(joint, true, 0, 1, float.PositiveInfinity) && !Box3D.HingeJointSetSpring(joint, true, 0, 1, 1, -1),
			"Invalid hinge setting accepted");
		Require(P3.HingeJointGetFlag(joint, P3.HingeJointFlag.EnableMotor) && P3.HingeJointGetParam(joint, P3.HingeJointParam.MotorTargetVelocity) == 2,
			"Hinge settings disagree with standard API");
		await Frames(12);
		var moving = Drive();
		var velocity = P3.BodyGetState(rotor, P3.BodyState.AngularVelocity).AsVector3();
		Require(moving is { MotorEnabled: true, MotorSpeed: 2, MaxMotorTorque: 5, SpringEnabled: false, Angle: > .1f, Speed: > 1.8f }
			&& velocity.DistanceTo(Vector3.Right * moving.Speed) < .05f, $"Wrong hinge axis or speed: {moving}, {velocity}");
		Require(Box3D.JointTryGetReaction(joint, out var reaction) && reaction.Force.DistanceTo(Vector3.Down * 6) < .1f,
			$"Wrong world-space hinge reaction: {reaction}");
		await Frames(36);
		var stalled = Drive();
		Require(Math.Abs(stalled.Angle - .8f) < .02f && Math.Abs(stalled.MotorTorque - 5) < .1f, $"Wrong hinge stop: {stalled}");
		P3.BodySetSpace(rotor, default);
		Require(Drive() is { Live: false, MotorEnabled: true, MotorSpeed: 2, MaxMotorTorque: 5 } && !Box3D.JointTryGetReaction(joint, out _),
			"Detached hinge lost settings or retained reactions");
		Require(Box3D.HingeJointSetMotor(joint, false, 2, 5) && Box3D.HingeJointSetSpring(joint, true, -.25f, 4, 1, 1), "Detached spring edit failed");
		P3.BodySetSpace(rotor, space);
		Require(Drive() is { Live: true, MotorEnabled: false, MotorSpeed: 2, MaxMotorTorque: 5, SpringEnabled: true, TargetAngle: -.25f,
			SpringHertz: 4, SpringDampingRatio: 1, MaxSpringTorque: 1, LimitsEnabled: true, LowerLimit: -.6f, UpperLimit: .8f }, "Rebuilt hinge lost settings");
		await Frames(6);
		Require(Box3D.JointTryGetReaction(joint, out reaction) && reaction.Torque.DistanceTo(Vector3.Left) < .05f, $"Spring torque cap failed: {reaction}");
		Require(Box3D.HingeJointSetSpring(joint, true, -.25f, 4, 1, 50), "Live spring edit failed");
		await Frames(60);
		Require(Math.Abs(Drive().Angle + .25f) < .03f, "Hinge missed spring target");
		P3.HingeJointSetFlag(joint, P3.HingeJointFlag.UseLimit, false);
		Require(Box3D.HingeJointSetSpring(joint, true, 1.25f, 4, 1), "Spring retarget failed");
		await Frames(60);
		Require(Math.Abs(Drive().Angle - 1.25f) < .03f, "Hinge did not reach target after limits were disabled");
		P3.JointMakePin(joint, rotor, Vector3.Zero, default, Vector3.Zero);
		Require(!Box3D.HingeJointTryGetDrive(joint, out _) && !Box3D.HingeJointSetSpring(joint, true, 0, 1, 1), "Pin retained hinge settings");
		P3.JointClear(joint);
		Require(!Box3D.JointTryGetReaction(joint, out _), "Cleared joint returned a reaction");
	}
}
