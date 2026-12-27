using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task Lock3D()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		var load = Body(space, Sphere(.5f), new Vector3(1, 1, 0));
		P3.BodySetMode(load, P3.BodyMode.Rigid);
		P3.BodySetParam(load, P3.BodyParameter.GravityScale, 0f);
		P3.BodySetParam(load, P3.BodyParameter.Mass, 1f);
		P3.BodySetState(load, P3.BodyState.CanSleep, false);
		void Launch()
		{
			var pose = new Transform3D(new Basis(Vector3.Right, .55f), new Vector3(1, 1, 0));
			P3.BodySetState(load, P3.BodyState.Transform, pose);
			P3.BodySetState(load, P3.BodyState.LinearVelocity, Vector3.Right);
			P3.BodySetState(load, P3.BodyState.AngularVelocity, Vector3.Zero);
		}
		var frame = Transform3D.Identity;
		var rotated = new Transform3D(new Basis(Vector3.Back, Mathf.Pi * .5f), Vector3.Zero);
		Require(!Box3D.ParallelJointCreate(default, frame, default, frame).IsValid &&
			!Box3D.MotionLockJointCreate(load, frame, load, frame).IsValid, "Invalid axis joint accepted");
		var joint = Own(Box3D.MotionLockJointCreate(default, rotated, load, frame));
		Box3DMotionLockState Locks()
		{
			Require(Box3D.MotionLockJointTryGetState(joint, out var state), "Missing motion lock");
			return state;
		}
		Box3DParallelState Spring()
		{
			Require(Box3D.ParallelJointTryGetState(joint, out var state), "Missing parallel joint");
			return state;
		}

		Require(joint.IsValid && Locks() is { Live: true, LockLinearX: false, LockLinearY: false, LockLinearZ: false, LockAngularXY: false },
			"Unexpected motion lock defaults");
		Require(!Box3D.MotionLockJointSetLinearLock(joint, (Vector3.Axis)3, true) &&
			!Box3D.ParallelJointSetSpring(joint, 1, 1) &&
			!Box3D.MotionLockJointSetFrames(joint, frame.Scaled(Vector3.One * 2), frame),
			"Invalid motion lock edit accepted");
		// Frame A is rotated. Its X lock removes world Y displacement and permits world X motion.
		Require(Box3D.MotionLockJointSetLinearLock(joint, Vector3.Axis.X, true) &&
			Box3D.MotionLockJointSetAngularLock(joint, true), "Could not configure planar constraints");
		Launch();
		await Frames(25);
		var planar = Locks();
		Require(Mathf.Abs(planar.Offset.X) < .02f && planar.Offset.Y < -1.25f && planar.AxisAngle < .02f,
			$"Frame-relative locks failed: {planar}");
		P3.BodySetState(load, P3.BodyState.AngularVelocity, Vector3.Back * 2);
		await Frames(5);
		Require(P3.BodyGetDirectState(load).AngularVelocity.Z > 1.8f, "Angular lock stopped free twist");

		P3.BodySetSpace(load, default);
		Require(!Locks().Live && Box3D.MotionLockJointSetLinearLock(joint, Vector3.Axis.Y, true) &&
			Box3D.MotionLockJointSetLinearLock(joint, Vector3.Axis.Z, true) &&
			Box3D.MotionLockJointSetFrames(joint, frame, frame), "Detached motion lock edits failed");
		P3.BodySetSpace(load, space);
		Require(Locks() is { Live: true, LockLinearX: true, LockLinearY: true, LockLinearZ: true, LockAngularXY: true },
			"Motion lock settings lost during rebuild");
		Launch();
		await Frames(25);
		Require(Locks().Offset.Length() < .02f, "Three-axis lock left frame origins apart");

		var support = Body(space, Sphere(.1f));
		Require(Box3D.ParallelJointMake(joint, support, frame, load, frame) &&
			!Box3D.MotionLockJointTryGetState(joint, out _) && Spring() is { Live: true, Hertz: 1, DampingRatio: 1 },
			"Motion lock did not rebind as a parallel joint");
		Require(!Box3D.ParallelJointSetSpring(joint, 4, -1, 1) &&
			!Box3D.ParallelJointSetSpring(joint, float.NaN, 1, 1) &&
			Box3D.ParallelJointSetSpring(joint, 4, 1, .2f), "Invalid parallel spring behavior");
		Launch();
		await Frames(4);
		Require(Box3D.JointTryGetReaction(joint, out var reaction) && reaction.Torque.X < -.02f &&
			reaction.Torque.Length() <= .201f && Spring().AxisAngle > .45f, $"Parallel torque cap failed: {reaction}");
		P3.BodySetSpace(load, default);
		Require(!Spring().Live && Box3D.ParallelJointSetSpring(joint, 4, 1, 100) &&
			Box3D.ParallelJointSetFrames(joint, rotated, frame), "Detached parallel edits failed");
		P3.BodySetSpace(load, space);
		P3.BodySetState(load, P3.BodyState.LinearVelocity, Vector3.Right);
		await Frames(55);
		Require(Spring() is { Live: true, Hertz: 4, MaxTorque: 100, AxisAngle: < .02f } &&
			P3.BodyGetDirectState(load).Transform.Origin.X > 1.7f, "Parallel joint failed to align or blocked translation");

		Require(Box3D.MotionLockJointMake(joint, load, frame, default, frame) && !Box3D.ParallelJointTryGetState(joint, out _),
			"Could not rebind with a fixed second frame");
		Release(load);
		Require(!Box3D.MotionLockJointTryGetState(joint, out _), "Freed endpoint retained motion lock");
	}
}
