using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task Distance3D()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		var fixedBody = Body(space, Sphere(.1f));
		var load = Body(space, Sphere(.5f), Vector3.Right * 2.5f);
		P3.BodySetMode(load, P3.BodyMode.Rigid);
		P3.BodySetParam(load, P3.BodyParameter.GravityScale, 0f);
		P3.BodySetParam(load, P3.BodyParameter.Mass, 1f);
		P3.BodySetParam(load, P3.BodyParameter.LinearDampMode, (int)P3.BodyDampMode.Replace);
		P3.BodySetParam(load, P3.BodyParameter.LinearDamp, 0f);
		P3.BodySetState(load, P3.BodyState.CanSleep, false);
		var offset = Vector3.Right * .5f;
		Require(!Box3D.DistanceJointCreate(load, offset, load, default, 2).IsValid &&
			!Box3D.DistanceJointCreate(fixedBody, offset, load, default, 0).IsValid, "Invalid distance joint accepted");
		var joint = Own(Box3D.DistanceJointCreate(fixedBody, offset, load, default, 2));
		Box3DDistanceDrive Read()
		{
			Require(Box3D.DistanceJointTryGetDrive(joint, out var drive), "Missing distance joint drive");
			return drive;
		}
		Require(joint.IsValid && Read() is { Live: true, SpringEnabled: false, Length: 2, CurrentLength: 2 },
			"Distance joint ignored local anchor or defaulted to spring mode");
		Require(!Box3D.DistanceJointMake(joint, load, default, load, default, 1) &&
			!Box3D.DistanceJointSetSpring(joint, true, float.NaN, 0) &&
			!Box3D.DistanceJointSetSpringForceRange(joint, 2, -2) &&
			!Box3D.DistanceJointSetMotor(joint, true, 1, -1) &&
			!Box3D.DistanceJointSetLimits(joint, true, 3, 1) &&
			!Box3D.DistanceJointSetLength(joint, -1) &&
			!Box3D.SliderJointSetMotor(joint, true, 1, 1) && Read().Length == 2, "Distance joint validation failed");

		// At zero spring frequency the motor can change the distance freely within the interval.
		Require(Box3D.DistanceJointSetSpring(joint, true, 0, 0) &&
			Box3D.DistanceJointSetLimits(joint, true, 1, 2.25f) &&
			Box3D.DistanceJointSetMotor(joint, true, 1, 10), "Distance motor setup failed");
		await Frames(3);
		var moving = Read();
		Require(moving is { Speed: > .1f, CurrentLength: > 2, MotorSpeed: 1, MaxMotorForce: 10 } &&
			Mathf.Abs(moving.MotorForce - 10) < .1f, $"Wrong separation speed or motor force: {moving}");
		await Frames(35);
		Require(Mathf.Abs(Read().CurrentLength - 2.25f) < .02f, $"Motor missed upper stop: {Read()}");

		Require(Box3D.DistanceJointSetMotor(joint, false, 1, 10) &&
			Box3D.DistanceJointSetLength(joint, 1.5f) &&
			Box3D.DistanceJointSetSpringForceRange(joint, -2, 2) &&
			Box3D.DistanceJointSetSpring(joint, true, 4, 1), "Distance spring setup failed");
		await Frames(6);
		Require(Box3D.JointTryGetReaction(joint, out var reaction) && reaction.Force.DistanceTo(Vector3.Left * 2) < .05f,
			$"Spring force cap failed: {reaction}");
		P3.BodySetSpace(load, default);
		Require(Read() is { Live: false, LowerSpringForce: -2, UpperSpringForce: 2, CurrentLength: 0, Speed: 0, MotorForce: 0 }
			&& Box3D.DistanceJointSetSpringForceRange(joint, -100, 100), "Detached distance settings lost");
		P3.BodySetSpace(load, space);
		Require(Read() is { Live: true, MotorEnabled: false, SpringEnabled: true, Length: 1.5f, SpringHertz: 4,
			SpringDampingRatio: 1, LowerSpringForce: -100, UpperSpringForce: 100, LimitsEnabled: true, LowerLimit: 1, UpperLimit: 2.25f },
			"Rebuilt distance joint lost settings");
		await Frames(60);
		Require(Mathf.Abs(Read().CurrentLength - 1.5f) < .02f, $"Spring missed rest length: {Read()}");

		P3.JointClear(joint);
		Require(!Box3D.DistanceJointTryGetDrive(joint, out _) &&
			Box3D.DistanceJointMake(joint, load, default, default, offset, 1.75f), "World anchor binding failed");
		await Frames(20);
		Require(Mathf.Abs(P3.BodyGetDirectState(load).Transform.Origin.X - 2.25f) < .02f, "Rigid joint ignored world anchor");
		Release(load);
		Require(!Box3D.DistanceJointTryGetDrive(joint, out _), "Freed endpoint left a valid distance drive");
	}
}
