using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task Lock2D()
	{
		var space = P2.SpaceCreate();
		var shape = P2.CircleShapeCreate();
		var body = P2.BodyCreate();
		var reference = P2.BodyCreate();
		var joint = P2.JointCreate();
		var origin = new Vector2(120, 50);
		const float angle = 0.35f;
		Transform2D Pose() => P2.BodyGetState(body, P2.BodyState.Transform).AsTransform2D();
		Box2DMotionLockState Read()
		{
			Require(Box2D.MotionLockJointTryGetState(joint, out var state), "No motion lock telemetry");
			return state;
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

			// Frame X points down, so locking it leaves horizontal motion and rotation free.
			Require(Box2D.JointMakeMotionLock(joint, origin, Vector2.Down * 3, body, default, true, false, false),
				"World lock setup");
			Require(!Box2D.JointMakeMotionLock(joint, origin, Vector2.Zero, body, default, false, true, true) &&
				!Box2D.JointMakeMotionLock(joint, origin, Vector2.Right, body, body, true, true, true) &&
				!Box2D.WeldJointSetTuning(joint, 1, 1, 1, 1), "Invalid lock operation accepted");
			P2.BodySetState(body, P2.BodyState.LinearVelocity, new Vector2(120, 150));
			P2.BodySetState(body, P2.BodyState.AngularVelocity, 2f);
			await Frames(6);
			var horizontal = Read();
			Require(horizontal.LockX && !horizontal.LockY && !horizontal.LockRotation &&
				horizontal.Axis.IsEqualApprox(Vector2.Down) && Mathf.Abs(horizontal.Translation.X) < 0.1f &&
				horizontal.Translation.Y < -5 && horizontal.Angle > 0.1f &&
				Pose().Origin.X > origin.X + 5 && Mathf.Abs(Pose().Origin.Y - origin.Y) < 0.1f,
				$"Rotated motion lock: {horizontal}");

			Require(Box2D.MotionLockJointSetLocks(joint, false, false, true), "Rotation-only setup");
			Require(Box2D.JointTryGetConstraintState(joint, out var error) && error.AngularSeparation > 0.1f &&
				Mathf.Abs(error.LinearSeparation) < 0.01f, $"Relative lock separation: {error}");
			P2.BodySetState(body, P2.BodyState.LinearVelocity, new Vector2(0, 120));
			await Frames(8);
			P2.BodyApplyTorque(body, 1000);
			await Frames(1);
			Require(Box2D.JointTryGetConstraintState(joint, out var reaction) && reaction.Torque < -900 &&
				reaction.Force.Length() < 0.1f, $"Independent angular reaction: {reaction}");
			await Frames(1);
			var angular = Read();
			Require(!angular.LockX && !angular.LockY && angular.LockRotation &&
				angular.Translation.X > 10 && angular.Translation.Y < -5 && Mathf.Abs(angular.Angle) < 0.01f &&
				Mathf.Abs(Pose().Rotation - angle) < 0.01f, $"Rotation-only lock: {angular}");

			Require(Box2D.MotionLockJointSetLocks(joint, false, true, true), "Y and rotation lock setup");
			P2.BodySetState(body, P2.BodyState.AngularVelocity, -3f);
			await Frames(10);
			var vertical = Read();
			Require(vertical.Translation.X > 25 && Mathf.Abs(vertical.Translation.Y) < 0.1f &&
				Mathf.Abs(vertical.Angle) < 0.01f, $"Y and rotation locks: {vertical}");
			Require(Box2D.MotionLockJointSetLocks(joint, true, true, false), "Point lock setup");
			P2.BodySetState(body, P2.BodyState.AngularVelocity, -3f);
			await Frames(15);
			Require(Pose().Origin.DistanceTo(origin) < 0.1f && Read().Angle < -0.3f,
				$"Both linear axes locked with free rotation: {Read()}");

			var start = Pose();
			P2.BodySetMode(reference, P2.BodyMode.Static);
			P2.BodySetState(reference, P2.BodyState.Transform, new Transform2D(-0.5f, origin));
			P2.BodySetSpace(reference, space);
			Require(Box2D.JointMakeMotionLock(joint, origin, Vector2.Right, reference, body, true, true, true),
				"Two-body motion lock setup");
			P2.BodySetState(reference, P2.BodyState.Transform, new Transform2D(-0.25f, origin + Vector2.One * 10));
			await Frames(10);
			Require(Read().Axis.DistanceTo(Vector2.Right.Rotated(0.25f)) < 0.01f &&
				Pose().Origin.DistanceTo(origin + Vector2.One * 10) < 0.1f &&
				Mathf.Abs(Pose().Rotation - start.Rotation - 0.25f) < 0.01f, $"Reference frame drift: {Pose()}");
			P2.JointClear(joint);
			Require(!Box2D.MotionLockJointTryGetState(joint, out _) &&
				!Box2D.MotionLockJointSetLocks(joint, true, true, true), "Cleared motion lock remained active");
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
