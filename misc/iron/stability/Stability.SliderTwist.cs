using Godot;
using System;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task SliderTwist()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		var reference = Body(space, Sphere(.1f));
		var rotor = Body(space, Sphere(.5f));
		P3.BodySetMode(rotor, P3.BodyMode.Rigid);
		P3.BodySetParam(rotor, P3.BodyParameter.GravityScale, 0f);
		P3.BodySetState(rotor, P3.BodyState.CanSleep, false);
		var joint = Own(P3.JointCreate());
		var frame = new Transform3D(new Basis(Vector3.Back, Mathf.Pi * .5f), Vector3.Zero);
		P3.JointMakeSlider(joint, reference, frame, rotor, frame);
		P3.JointDisableCollisionsBetweenBodies(joint, true);
		Transform3D Pose() => P3.BodyGetState(rotor, P3.BodyState.Transform).AsTransform3D();
		void Spin(Vector3 omega) => P3.BodySetState(rotor, P3.BodyState.AngularVelocity, omega);
		void SetLimits(float lower, float upper)
		{
			P3.SliderJointSetParam(joint, P3.SliderJointParam.AngularLimitLower, lower);
			P3.SliderJointSetParam(joint, P3.SliderJointParam.AngularLimitUpper, upper);
			Require(P3.SliderJointGetParam(joint, P3.SliderJointParam.AngularLimitLower) == lower &&
				P3.SliderJointGetParam(joint, P3.SliderJointParam.AngularLimitUpper) == upper, "Twist limit readback");
		}
		void Check(float angle)
		{
			var actual = Pose().Basis.GetRotationQuaternion();
			Require(actual.AngleTo(new Quaternion(Vector3.Up, angle)) < .025f, $"Expected twist {angle}, got {actual}");
		}
		Spin(Vector3.Up * 3);
		await Frames(8);
		Check(0);
		SetLimits(-.3f, .5f);
		Require(Box3D.SliderJointSetLimits(joint, true, -.4f, .75f) && Box3D.SliderJointSetMotor(joint, true, 2, 20),
			"Slider motor setup");
		Spin(new Vector3(2, 3, 1));
		await Frames(36);
		Check(.5f);
		Require(Pose().Origin.DistanceTo(Vector3.Up * .75f) < .02f, "Twist interfered with translation");
		P3.BodySetSpace(rotor, default);
		P3.BodySetSpace(rotor, space);
		Spin(Vector3.Down * 3);
		await Frames(30);
		Check(-.3f);
		SetLimits(.2f, .2f);
		await Frames(24);
		Check(.2f);
		SetLimits(1, -1);
		Spin(Vector3.Up * 3);
		await Frames(22);
		Require(Pose().Basis.GetEuler().Y > .9f, "Free slider twist stayed locked");
	}

	private async Task ContactAllowance()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		Require(Box3D.SpaceTrySetAllowedPenetration(space, .05f), "Could not set contact allowance");
		// Fill multiple SIMD batches and leave an odd number of contacts.
		var shape = Sphere(.5f);
		var bodies = new Rid[33];
		for (int i = 0; i < bodies.Length; ++i)
		{
			var center = Vector3.Right * (3 * i);
			Body(space, shape, center);
			var body = bodies[i] = Body(space, shape, center + Vector3.Up * .97f);
			P3.BodySetMode(body, P3.BodyMode.Rigid);
			P3.BodySetParam(body, P3.BodyParameter.GravityScale, 0f);
			P3.BodySetState(body, P3.BodyState.CanSleep, false);
		}
		float Height(Rid body) => P3.BodyGetState(body, P3.BodyState.Transform).AsTransform3D().Origin.Y;
		await Frames(8);
		foreach (var body in bodies)
			Require(Math.Abs(Height(body) - .97f) < .001f, $"Contact inside allowance was corrected to {Height(body)}");
		Require(Box3D.SpaceTrySetAllowedPenetration(space, 0), "Could not remove contact allowance");
		await Frames(16);
		foreach (var body in bodies)
			Require(Height(body) > .993f, $"Overlap remained after removing allowance: {Height(body)}");
	}
}
