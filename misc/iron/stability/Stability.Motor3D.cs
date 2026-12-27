using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task Motor3D()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		var support = Body(space, Sphere(.1f));
		var load = Body(space, Sphere(.5f), Vector3.Right * 2.5f);
		P3.BodySetMode(load, P3.BodyMode.Rigid);
		P3.BodySetParam(load, P3.BodyParameter.GravityScale, 0f);
		P3.BodySetParam(load, P3.BodyParameter.Mass, 1f);
		P3.BodySetParam(load, P3.BodyParameter.LinearDampMode, (int)P3.BodyDampMode.Replace);
		P3.BodySetParam(load, P3.BodyParameter.AngularDampMode, (int)P3.BodyDampMode.Replace);
		P3.BodySetParam(load, P3.BodyParameter.LinearDamp, 0f);
		P3.BodySetParam(load, P3.BodyParameter.AngularDamp, 0f);
		P3.BodySetState(load, P3.BodyState.CanSleep, false);
		var target = new Transform3D(new Basis(Vector3.Up, .4f), Vector3.Zero);
		var local = Transform3D.Identity;
		Require(!Box3D.MotorJointCreate(load, target, load, local).IsValid, "Motor accepted identical endpoints");
		var joint = Own(Box3D.MotorJointCreate(support, target, load, local));
		Box3DMotorState Read()
		{
			Require(Box3D.MotorJointTryGetState(joint, out var state), "Missing motor state");
			return state;
		}
		Require(joint.IsValid && Read() is { Live: true, MaxVelocityForce: 0, MaxVelocityTorque: 0, MaxSpringForce: 0, MaxSpringTorque: 0 },
			"New motor should have all four drives off");
		Require(!Box3D.MotorJointMake(joint, support, local, support, target) &&
			!Box3D.MotorJointSetFrames(joint, local, target.Scaled(Vector3.One * 2)) &&
			!Box3D.MotorJointSetLinearVelocity(joint, new Vector3(float.NaN, 0, 0), 1) &&
			!Box3D.MotorJointSetAngularVelocity(joint, Vector3.Up, -1) &&
			!Box3D.MotorJointSetLinearSpring(joint, -1, 1, 1) &&
			!Box3D.MotorJointSetAngularSpring(joint, 1, 1, float.PositiveInfinity) &&
			!Box3D.WeldJointSetLinearSpring(joint, 1, 1) && Read().FrameA == target, "Invalid motor input changed the binding");

		// Target velocities are in world axes even though the reference frame is rotated.
		Require(Box3D.MotorJointSetLinearVelocity(joint, Vector3.Right * 2, 5) &&
			Box3D.MotorJointSetAngularVelocity(joint, Vector3.Up * 2, .5f), "Motor velocity setup failed");
		await Frames(5);
		Require(Box3D.JointTryGetReaction(joint, out var reaction) &&
			reaction.Force.DistanceTo(Vector3.Right * 5) < .05f && reaction.Torque.DistanceTo(Vector3.Up * .5f) < .05f,
			$"Velocity force or torque cap failed: {reaction}");
		await Frames(30);
		var moving = Read();
		Require(moving.ActualLinearVelocity.DistanceTo(Vector3.Right * 2) < .05f &&
			moving.ActualAngularVelocity.DistanceTo(Vector3.Up * 2) < .05f, $"Missed motor velocity targets: {moving}");

		target = new Transform3D(new Basis(Vector3.Up, -.4f), Vector3.Right * 1.5f);
		Require(Box3D.MotorJointSetFrames(joint, target, local) && Read().MaxVelocityForce == 5 &&
			Box3D.MotorJointSetLinearVelocity(joint, default, 0) && Box3D.MotorJointSetAngularVelocity(joint, default, 0) &&
			Box3D.MotorJointSetLinearSpring(joint, 4, 1, 3) && Box3D.MotorJointSetAngularSpring(joint, 4, 1, .3f),
			"Motor spring setup failed");
		await Frames(4);
		Require(Box3D.JointTryGetReaction(joint, out reaction) && reaction.Force.DistanceTo(Vector3.Left * 3) < .05f &&
			reaction.Torque.DistanceTo(Vector3.Down * .3f) < .05f, $"Spring caps failed: {reaction}");

		P3.BodySetSpace(load, default);
		Require(!Read().Live && Read().FrameA == target && Read().ActualLinearVelocity == Vector3.Zero &&
			Box3D.MotorJointSetLinearSpring(joint, 4, 1, 100) && Box3D.MotorJointSetAngularSpring(joint, 4, 1, 10),
			"Detached motor lost target or rejected tuning");
		P3.BodySetSpace(load, space);
		Require(Read() is { Live: true, LinearHertz: 4, LinearDampingRatio: 1, AngularHertz: 4, AngularDampingRatio: 1,
			MaxSpringForce: 100, MaxSpringTorque: 10 }, "Rebuilt motor lost spring settings");
		await Frames(60);
		var pose = P3.BodyGetDirectState(load).Transform;
		Require(pose.Origin.DistanceTo(target.Origin) < .02f && Mathf.Abs(pose.Basis.GetEuler().Y + .4f) < .02f,
			$"Rebuilt motor missed its frame: {pose}");

		P3.JointClear(joint);
		Require(!Box3D.MotorJointTryGetState(joint, out _) && Box3D.MotorJointMake(joint, load, local, default, target) &&
			Box3D.MotorJointSetLinearVelocity(joint, Vector3.Right, 100), "Motor world binding failed");
		await Frames(5);
		Require(P3.BodyGetDirectState(load).LinearVelocity.DistanceTo(Vector3.Left) < .05f,
			"World motor drove body A in the wrong direction");
		Release(load);
		Require(!Box3D.MotorJointTryGetState(joint, out _), "Freed endpoint left an active motor");
	}
}
