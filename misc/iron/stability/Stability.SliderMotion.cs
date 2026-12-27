using Godot;
using System;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;
using SliderParam = Godot.PhysicsServer3D.SliderJointParam;

public partial class Stability
{
	private async Task SliderMotion()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		var chassis = Body(space, Sphere(.1f));
		var rotor = Body(space, Sphere(.5f));
		P3.BodySetMode(rotor, P3.BodyMode.Rigid);
		P3.BodySetParam(rotor, P3.BodyParameter.GravityScale, 0f);
		P3.BodySetParam(rotor, P3.BodyParameter.LinearDampMode, (int)P3.BodyDampMode.Replace);
		P3.BodySetParam(rotor, P3.BodyParameter.AngularDampMode, (int)P3.BodyDampMode.Replace);
		P3.BodySetParam(rotor, P3.BodyParameter.LinearDamp, 0f);
		P3.BodySetParam(rotor, P3.BodyParameter.AngularDamp, 0f);
		P3.BodySetState(rotor, P3.BodyState.CanSleep, false);
		var joint = Own(P3.JointCreate());
		P3.JointMakeSlider(joint, chassis, Transform3D.Identity, rotor, Transform3D.Identity);
		P3.JointDisableCollisionsBetweenBodies(joint, true);
		void Set(SliderParam param, float value)
		{
			P3.SliderJointSetParam(joint, param, value);
			Require(P3.SliderJointGetParam(joint, param) == value, $"Slider tuning readback failed for {param}");
		}
		void Launch(Transform3D pose, float speed)
		{
			P3.BodySetState(rotor, P3.BodyState.Transform, pose);
			P3.BodySetState(rotor, P3.BodyState.LinearVelocity, Vector3.Right * speed);
			P3.BodySetState(rotor, P3.BodyState.AngularVelocity, Vector3.Right * speed);
		}
		Vector2 Speed() => new(P3.BodyGetState(rotor, P3.BodyState.LinearVelocity).AsVector3().X,
			P3.BodyGetState(rotor, P3.BodyState.AngularVelocity).AsVector3().X);
		Vector2 Misalignment()
		{
			var pose = P3.BodyGetState(rotor, P3.BodyState.Transform).AsTransform3D();
			return new(pose.Origin.Y, pose.Basis.GetRotationQuaternion().GetAngle());
		}

		Set(SliderParam.LinearLimitLower, -10);
		Set(SliderParam.LinearLimitUpper, 10);
		Set(SliderParam.AngularLimitLower, 1);
		Set(SliderParam.AngularLimitUpper, -1);
		Set(SliderParam.LinearMotionDamping, 1);
		Set(SliderParam.AngularMotionDamping, 1);
		Set(SliderParam.LinearMotionSoftness, .25f);
		Set(SliderParam.AngularMotionSoftness, 1);
		Launch(Transform3D.Identity, 3);
		await Frames(30);
		// After half a second the expected relative speeds are 3 exp(-2) and 3 exp(-0.5).
		Require(Speed().DistanceTo(new Vector2(.41f, 1.82f)) < .12f, $"Wrong slider drag: {Speed()}");
		Require(Box3D.JointTryGetReaction(joint, out var reaction) && reaction.Force.X < 0 && reaction.Torque.X < 0,
			$"Drag must oppose translation and twist: {reaction}");

		P3.BodySetSpace(rotor, default);
		Set(SliderParam.LinearMotionSoftness, 1);
		Set(SliderParam.AngularMotionSoftness, .25f);
		P3.BodySetSpace(rotor, space);
		Launch(Transform3D.Identity, -3);
		await Frames(30);
		Require(Speed().DistanceTo(new Vector2(-1.82f, -.41f)) < .12f, $"Recreated slider lost drag: {Speed()}");

		var displaced = new Transform3D(new Basis(Vector3.Up, .5f), Vector3.Up * .5f);
		Set(SliderParam.LinearOrthogonalSoftness, .2f);
		Set(SliderParam.LinearOrthogonalRestitution, 1);
		Set(SliderParam.LinearOrthogonalDamping, 1);
		Set(SliderParam.AngularOrthogonalSoftness, 1);
		Set(SliderParam.AngularOrthogonalRestitution, 1);
		Set(SliderParam.AngularOrthogonalDamping, 0);
		Launch(displaced, 0);
		await Frames(3);
		var first = Misalignment();
		Set(SliderParam.LinearOrthogonalSoftness, 1);
		Set(SliderParam.LinearOrthogonalDamping, 0);
		Set(SliderParam.AngularOrthogonalRestitution, .2f);
		Set(SliderParam.AngularOrthogonalDamping, 1);
		Launch(displaced, 0);
		await Frames(3);
		var second = Misalignment();
		Require(first.X > first.Y + .15f && second.Y > second.X + .15f,
			$"Off-axis translation and swing correction must be independent: {first}, {second}");
	}
}
