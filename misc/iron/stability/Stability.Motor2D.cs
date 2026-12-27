using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task Motor2D()
	{
		var space = P2.SpaceCreate();
		var shape = P2.CircleShapeCreate();
		var body = P2.BodyCreate();
		var reference = P2.BodyCreate();
		var joint = P2.JointCreate();
		var origin = new Vector2(120, 50);
		var velocity = new Vector2(120, 90);
		const float angle = 0.35f;
		Box2DMotorDrive Read()
		{
			Require(Box2D.MotorJointTryGetDrive(joint, out var drive), "No motor drive telemetry");
			return drive;
		}

		try
		{
			P2.SpaceSetActive(space, true);
			Box2D.SpaceSetSubsteps(space, 4);
			P2.ShapeSetData(shape, 10f);
			P2.BodySetMode(body, P2.BodyMode.Rigid);
			P2.BodyAddShape(body, shape);
			P2.BodySetParam(body, P2.BodyParameter.GravityScale, 0f);
			P2.BodySetState(body, P2.BodyState.Transform, new Transform2D(angle, origin));
			P2.BodySetSpace(body, space);
			P2.BodySetState(body, P2.BodyState.CanSleep, false);
			await Frames(2);

			P2.JointSetParam(joint, P2.JointParam.MaxForce, 0);
			Require(Box2D.JointMakeMotor(joint, origin, body), "World motor setup");
			var initial = Read();
			Require(initial.Position.IsEqualApprox(origin) && initial.TargetPosition.IsEqualApprox(origin) &&
				Mathf.Abs(initial.TargetAngle - angle) < 0.01f && initial.MaxVelocityForce == 0 &&
				initial.MaxVelocityTorque == 0 && initial.MaxSpringForce == 0 && initial.MaxSpringTorque == 0,
				$"Motor defaults: {initial}");
			Require(Box2D.MotorJointSetVelocity(joint, velocity, -2, 6000, 1000), "Motor velocity setup");
			Require(!Box2D.JointMakeMotor(joint, origin, body, body) &&
				!Box2D.MotorJointSetVelocity(joint, Vector2.Zero, 1, 10, -1) &&
				!Box2D.MotorJointSetTarget(joint, Vector2.Zero, float.NaN) &&
				!Box2D.MotorJointSetSpring(joint, 2, 1, 10, 2, float.PositiveInfinity, 1) &&
				!Box2D.WeldJointSetTuning(joint, 1, 1, 1, 1), "Invalid motor operation accepted");
			await Frames(4);
			var turning = Read();
			Require(turning.LinearVelocity.IsEqualApprox(velocity) && turning.AngularVelocity == -2 &&
				Mathf.IsEqualApprox(turning.MaxVelocityForce, 6000) && Mathf.IsEqualApprox(turning.MaxVelocityTorque, 1000) &&
				turning.Position.IsEqualApprox(origin) && turning.Angle < angle - 0.01f &&
				turning.TargetPosition.IsEqualApprox(origin) && turning.LinearHertz == 0,
				$"Linear force cap or angular drive: {turning}");

			P2.JointSetParam(joint, P2.JointParam.MaxForce, float.MaxValue);
			await Frames(6);
			var moving = Read();
			Require(moving.Position.X > origin.X + 5 && moving.Position.Y > origin.Y + 4 &&
				P2.BodyGetState(body, P2.BodyState.LinearVelocity).AsVector2().DistanceTo(velocity) < 2 &&
				Mathf.Abs(P2.BodyGetState(body, P2.BodyState.AngularVelocity).AsSingle() + 2) < 0.05f,
				$"Velocity tracking: {moving}");

			var target = new Vector2(100, 60);
			Require(Box2D.MotorJointSetVelocity(joint, Vector2.Zero, 0, 0, 0) &&
				Box2D.MotorJointSetTarget(joint, target, 0.6f) &&
				Box2D.MotorJointSetSpring(joint, 5, 1, 15000, 4, 1, 30000), "Motor spring setup");
			await Frames(1);
			Require(Box2D.JointTryGetConstraintState(joint, out var state) && state.Force.X < 0 &&
				state.Force.Length() <= 15001 && state.Torque is > 0 and <= 30001, $"Motor reaction: {state}");
			await Frames(44);
			var settled = Read();
			Require(settled.TargetPosition.IsEqualApprox(target) && Mathf.Abs(settled.TargetAngle - 0.6f) < 0.01f &&
				settled.Position.DistanceTo(target) < 0.15f && Mathf.Abs(settled.Angle - 0.6f) < 0.01f &&
				settled.LinearHertz == 5 && settled.AngularHertz == 4 && settled.LinearDampingRatio == 1 &&
				settled.AngularDampingRatio == 1 && Mathf.IsEqualApprox(settled.MaxSpringForce, 15000) &&
				Mathf.IsEqualApprox(settled.MaxSpringTorque, 30000), $"Motor spring tracking: {settled}");

			// A target entered in world coordinates must subsequently follow the reference frame.
			P2.BodySetMode(reference, P2.BodyMode.Static);
			P2.BodySetState(reference, P2.BodyState.Transform, new Transform2D(-0.4f, target));
			P2.BodySetSpace(reference, space);
			var offset = new Vector2(20, 0);
			Require(Box2D.JointMakeMotor(joint, target, reference, body) &&
				Box2D.MotorJointSetTarget(joint, target + offset, 0.2f), "Two-body motor setup");
			P2.BodySetState(reference, P2.BodyState.Transform, new Transform2D(-0.15f, target));
			await Frames(2);
			var relative = Read();
			Require(relative.TargetPosition.DistanceTo(target + offset.Rotated(0.25f)) < 0.15f &&
				Mathf.Abs(relative.TargetAngle - 0.45f) < 0.01f, $"Motor reference frame: {relative}");
			P2.JointClear(joint);
			Require(!Box2D.MotorJointTryGetDrive(joint, out _) &&
				!Box2D.MotorJointSetTarget(joint, target, 0), "Cleared motor remained active");
		}
		finally
		{
			P2.FreeRid(joint);
			P2.FreeRid(reference);
			P2.FreeRid(body);
			P2.FreeRid(shape);
			P2.FreeRid(space);
		}
	}
}
