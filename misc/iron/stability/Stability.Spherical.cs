using Godot;
using System;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task SphericalDrive()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		var chassis = Body(space, Sphere(.1f));
		var rotor = Body(space, Sphere(.5f));
		P3.BodySetMode(rotor, P3.BodyMode.Rigid);
		P3.BodySetParam(rotor, P3.BodyParameter.GravityScale, 0f);
		P3.BodySetParam(rotor, P3.BodyParameter.Mass, 1f);
		var joint = Own(P3.JointCreate());
		Vector3 Velocity() => P3.BodyGetState(rotor, P3.BodyState.AngularVelocity).AsVector3();
		Box3DSphericalDrive Drive()
		{
			Require(Box3D.SphericalJointTryGetDrive(joint, out var drive), "Missing spherical drive");
			return drive;
		}
		P3.JointMakePin(joint, chassis, Vector3.Zero, rotor, Vector3.Zero);
		P3.JointDisableCollisionsBetweenBodies(joint, true);
		Require(Drive() is { Live: true, MotorEnabled: false, SpringEnabled: false }, "Pin drive enabled by default");
		P3.BodySetState(rotor, P3.BodyState.Sleeping, true);
		Require(Box3D.SphericalJointSetMotor(joint, true, Vector3.Back * 2, 5), "Pin motor setup failed");
		Require(!Box3D.SphericalJointSetMotor(joint, false, new Vector3(float.NaN, 0, 0), 1)
			&& !Box3D.SphericalJointSetFriction(joint, true, -1)
			&& !Box3D.SphericalJointSetSpring(joint, true, default, 4, 1)
			&& !Box3D.SphericalJointSetSpring(joint, true, Quaternion.Identity, -1, 1)
			&& !Box3D.SphericalJointSetSpring(joint, true, Quaternion.Identity, 4, float.NaN), "Invalid spherical settings accepted");
		await Frames(12);
		var moving = Drive();
		Require(moving is { MotorEnabled: true, MaxMotorTorque: 5, SpringEnabled: false, TwistAngle: > .1f }
			&& moving.MotorVelocity == Vector3.Back * 2 && Velocity().DistanceTo(moving.MotorVelocity) < .05f,
			$"Pin did not wake or follow its motor: {moving}, {Velocity()}");
		Require(Box3D.SphericalJointSetFriction(joint, true, .5f), "Pin friction setup failed");
		await Frames(3);
		var braking = Drive();
		Require(braking.MotorVelocity == Vector3.Zero && braking.MotorTorque.DistanceTo(Vector3.Forward * .5f) < .02f,
			$"Wrong pin braking torque: {braking}");
		await Frames(33);
		Require(Velocity().Length() < .05f, $"Friction did not stop the rotor: {Velocity()}");

		P3.BodySetSpace(rotor, default);
		Require(Drive() is { Live: false, MotorEnabled: true, MaxMotorTorque: .5f }, "Detached pin lost its drive");
		var target = new Quaternion(Vector3.Back, -.35f);
		Require(Box3D.SphericalJointSetFriction(joint, false, 0) && Box3D.SphericalJointSetSpring(joint, true, target, 4, 1),
			"Detached spring edit failed");
		P3.BodySetSpace(rotor, space);
		var restored = Drive();
		Require(restored is { Live: true, MotorEnabled: false, SpringEnabled: true, SpringHertz: 4, SpringDampingRatio: 1 }
			&& restored.TargetRotation.AngleTo(target) < .001f, "Rebuilt pin lost spring settings");
		await Frames(60);
		Require(Math.Abs(Drive().TwistAngle + .35f) < .03f, "Pin missed spring target");

		P3.JointClear(joint);
		P3.BodySetState(rotor, P3.BodyState.Transform, Transform3D.Identity);
		P3.BodySetState(rotor, P3.BodyState.AngularVelocity, Vector3.Zero);
		P3.JointMakeConeTwist(joint, chassis, Transform3D.Identity, rotor, Transform3D.Identity);
		P3.JointDisableCollisionsBetweenBodies(joint, true);
		P3.ConeTwistJointSetParam(joint, P3.ConeTwistJointParam.SwingSpan, .5f);
		P3.ConeTwistJointSetParam(joint, P3.ConeTwistJointParam.TwistSpan, .5f);
		Require(!Drive().SpringEnabled && Box3D.SphericalJointSetMotor(joint, true, Vector3.Right * 2, 5), "Cone motor setup failed");
		await Frames(12);
		var twisting = Drive();
		Require(twisting.TwistAngle > .1f && twisting.ConeAngle < .03f && Velocity().DistanceTo(Vector3.Right * 2) < .05f
			&& twisting.MotorVelocity.DistanceTo(Vector3.Right * 2) < .001f, $"Wrong cone motor axis: {twisting}, {Velocity()}");
		target = new Quaternion(Vector3.Right, -.3f);
		Require(Box3D.SphericalJointSetMotor(joint, false, Vector3.Zero, 0) && Box3D.SphericalJointSetSpring(joint, true, target, 4, 1),
			"Cone spring setup failed");
		await Frames(60);
		var settled = Drive();
		Require(Math.Abs(settled.TwistAngle + .3f) < .03f && settled.ConeAngle < .03f && settled.TargetRotation.AngleTo(target) < .001f,
			$"Cone spring missed local X target: {settled}");
		P3.JointMakeHinge(joint, chassis, Transform3D.Identity, rotor, Transform3D.Identity);
		Require(!Box3D.SphericalJointTryGetDrive(joint, out _) && !Box3D.SphericalJointSetFriction(joint, true, 1),
			"Hinge retained spherical settings");
	}
}
