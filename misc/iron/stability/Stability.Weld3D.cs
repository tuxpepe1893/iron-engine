using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task Weld3D()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		var support = Body(space, Sphere(.1f));
		var load = Body(space, Sphere(.5f), Vector3.Right * 1.5f);
		P3.BodySetMode(load, P3.BodyMode.Rigid);
		P3.BodySetParam(load, P3.BodyParameter.GravityScale, 0f);
		P3.BodySetState(load, P3.BodyState.CanSleep, false);
		var target = new Transform3D(new Basis(Vector3.Up, .4f), Vector3.Right);
		var local = Transform3D.Identity;
		Require(!Box3D.WeldJointCreate(load, target, load, local).IsValid &&
			!Box3D.WeldJointCreate(support, target.Scaled(Vector3.One * 2), load, local).IsValid,
			"Weld accepted identical endpoints or a scaled frame");
		var joint = Own(Box3D.WeldJointCreate(support, target, load, local));
		Box3DWeldState Read()
		{
			Require(Box3D.WeldJointTryGetState(joint, out var state), "Missing weld state");
			return state;
		}
		void Displace()
		{
			var pose = new Transform3D(new Basis(Vector3.Up, .9f), Vector3.Right * 1.5f);
			P3.BodySetState(load, P3.BodyState.Transform, pose);
			P3.BodySetState(load, P3.BodyState.LinearVelocity, Vector3.Zero);
			P3.BodySetState(load, P3.BodyState.AngularVelocity, Vector3.Zero);
		}

		Require(joint.IsValid && Read() is { Live: true, LinearHertz: 0, AngularHertz: 0 }, "New weld must be rigid");
		Require(!Box3D.WeldJointMake(joint, support, local, support, target) &&
			!Box3D.WeldJointSetLinearSpring(joint, -1, 1) && !Box3D.WeldJointSetAngularSpring(joint, 1, float.NaN) &&
			!Box3D.DistanceJointSetLength(joint, 1), "Invalid weld control accepted");

		Require(Box3D.WeldJointSetLinearSpring(joint, 1, 1), "Could not soften weld translation");
		Displace();
		await Frames(6);
		var linear = Read();
		Require(linear is { LinearHertz: 1, LinearDampingRatio: 1, LinearSeparation: > .30f, AngularSeparation: < .14f },
			$"Weld did not keep rigid rotation: {linear}");

		P3.BodySetSpace(load, default);
		Require(Read() is { Live: false, LinearHertz: 1, LinearSeparation: 0, AngularSeparation: 0 } &&
			Box3D.WeldJointSetLinearSpring(joint, 0, 0) && Box3D.WeldJointSetAngularSpring(joint, 1, 1),
			"Detached weld lost settings or rejected edits");
		P3.BodySetSpace(load, space);
		Displace();
		await Frames(6);
		var angular = Read();
		Require(angular is { Live: true, AngularHertz: 1, AngularDampingRatio: 1, AngularSeparation: > .30f, LinearSeparation: < .14f },
			$"Rebuilt weld did not keep rigid translation: {angular}");

		Require(Box3D.WeldJointSetAngularSpring(joint, 0, 0), "Could not restore rigid weld");
		Displace();
		await Frames(20);
		Require(Read() is { LinearSeparation: < .01f, AngularSeparation: < .01f }, "Rigid weld missed its local frames");

		P3.JointClear(joint);
		target.Origin = Vector3.Right * 2;
		Require(!Box3D.WeldJointTryGetState(joint, out _) && Box3D.WeldJointMake(joint, load, local, default, target),
			"World weld rebinding failed");
		await Frames(20);
		var actual = P3.BodyGetDirectState(load).Transform;
		Require(actual.Origin.DistanceTo(target.Origin) < .01f && Mathf.Abs(actual.Basis.GetEuler().Y - .4f) < .01f,
			$"World weld missed its target: {actual}");
		Release(load);
		Require(!Box3D.WeldJointTryGetState(joint, out _), "Freed body left a weld active");
	}
}
