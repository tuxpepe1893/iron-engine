using Godot;
using System;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task Box2DWheel()
	{
		var space = P2.SpaceCreate();
		var shape = P2.CircleShapeCreate();
		var chassis = P2.BodyCreate();
		var wheel = P2.BodyCreate();
		var joint = P2.JointCreate();
		try
		{
			P2.SpaceSetActive(space, true);
			P2.ShapeSetData(shape, 10.0f);
			P2.BodySetMode(chassis, P2.BodyMode.Static);
			P2.BodySetSpace(chassis, space);
			P2.BodySetMode(wheel, P2.BodyMode.Rigid);
			P2.BodyAddShape(wheel, shape);
			P2.BodySetState(wheel, P2.BodyState.Transform, new Transform2D(0, Vector2.Down * 40));
			P2.BodySetState(wheel, P2.BodyState.CanSleep, false);
			P2.BodySetSpace(wheel, space);
			P2.BodySetConstantForce(wheel, Vector2.Right * 300);
			Require(!Box2D.JointSetEventThresholds(joint, 0, 0), "Empty joint accepted monitoring");
			P2.JointDisableCollisionsBetweenBodies(joint, false);
			P2.JointMakeGroove(joint, Vector2.Zero, Vector2.Down * 100, Vector2.Down * 40, chassis, wheel);
			Require(!P2.JointIsDisabledCollisionsBetweenBodies(joint), "Joint creation lost collision setting");
			Require(Box2D.JointTryGetConstraintState(joint, out var aligned) &&
				Math.Abs(aligned.LinearSeparation) < 0.01f, "Vertical groove used the body's horizontal axis");
			await Frames(3);
			Require(Box2D.SpaceGetJointEvents(space).Length == 0, "Wheel monitoring enabled by default");
			Require(Box2D.JointSetEventThresholds(joint, 10, 2000) &&
				!Box2D.JointSetEventThresholds(joint, -1, 0) &&
				Box2D.JointTryGetEventThresholds(joint, out var thresholds) &&
				thresholds.IsEqualApprox(new Vector2(10, 2000)), "Joint threshold conversion");
			Require(Box2D.JointSetConstraintTuning(joint, 20, 1) &&
				!Box2D.JointSetConstraintTuning(joint, float.NaN, 0), "Constraint tuning");
			Require(Box2D.GrooveJointSetSpring(joint, true, 5, 0.8f) &&
				Box2D.GrooveJointSetMotor(joint, true, 4, 100000) &&
				!Box2D.GrooveJointSetMotor(joint, false, 0, -1), "Wheel settings");
			await Frames(40);
			Require(Box2D.GrooveJointTryGetDrive(joint, out var drive) && drive.MotorEnabled &&
				drive.MotorSpeed == 4 && Mathf.IsEqualApprox(drive.MaxMotorTorque, 100000) &&
				drive.SpringEnabled && drive.SpringHertz == 5 && drive.SpringDampingRatio == 0.8f,
				"Wheel drive readback");
			float speed = P2.BodyGetState(wheel, P2.BodyState.AngularVelocity).AsSingle();
			var origin = P2.BodyGetState(wheel, P2.BodyState.Transform).AsTransform2D().Origin;
			Require(Math.Abs(speed - 4) < 0.5f && Math.Abs(origin.X) < 1 && origin.Y < 20,
				$"Wheel did not spin and contract along the groove: {speed}, {origin}");
			var events = Box2D.SpaceGetJointEvents(space);
			Require(events.Length == 1 && events[0].Joint == joint && events[0].Force.Length() > 10,
				"Wheel force event");
			Require(Box2D.JointTryGetConstraintState(joint, out var state) && state.Hertz == 20 &&
				state.DampingRatio == 1 && state.Force.IsEqualApprox(events[0].Force), "Reaction readback");
			Require(Box2D.JointSetEventThresholds(joint, float.MaxValue, 2000), "Enable torque events");
			P2.BodySetConstantTorque(wheel, 10000);
			await Frames(5);
			var torques = Box2D.SpaceGetJointEvents(space);
			Require(torques.Length == 1 && torques[0].Torque < -9000 &&
				Box2D.GrooveJointTryGetDrive(joint, out drive) &&
				Mathf.IsEqualApprox(torques[0].Torque, drive.MotorTorque), "Signed wheel reaction torque");
			P2.BodySetConstantTorque(wheel, 0);
			P2.JointMakePin(joint, origin, chassis, wheel);
			Require(Box2D.SpaceGetJointEvents(space).Length == 0 && events[0].Joint == joint &&
				!Box2D.GrooveJointSetSpring(joint, true, 1, 1), "Replaced wheel retained stale events or drive");
			Require(Box2D.JointSetEventThresholds(joint, float.MaxValue, float.MaxValue), "Disable pin events");
			P2.PinJointSetParam(joint, P2.PinJointParam.MotorTargetVelocity, -4);
			P2.PinJointSetFlag(joint, P2.PinJointFlag.MotorEnabled, true);
			await Frames(3);
			Require(P2.PinJointGetParam(joint, P2.PinJointParam.MotorTargetVelocity) == -4 &&
				Math.Abs(P2.BodyGetState(wheel, P2.BodyState.AngularVelocity).AsSingle() + 4) < 0.5f,
				"Angular speed must not depend on pixels per metre");
			Require(Box2D.SpaceGetJointEvents(space).Length == 0, "Disabled pin emitted events");
			P2.JointClear(joint);
			Require(!Box2D.JointTryGetConstraintState(joint, out _), "Cleared joint returned constraint state");
		}
		finally
		{
			foreach (var rid in new[] { joint, wheel, chassis, shape, space }) P2.FreeRid(rid);
		}
	}
}
