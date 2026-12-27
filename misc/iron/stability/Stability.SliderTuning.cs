using Godot;
using System;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;
using SliderParam = Godot.PhysicsServer3D.SliderJointParam;

public partial class Stability
{
	private async Task SliderTuning()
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
		void Launch(float position, float speed)
		{
			var pose = new Transform3D(new Basis(Vector3.Right, position), Vector3.Right * position);
			P3.BodySetState(rotor, P3.BodyState.Transform, pose);
			P3.BodySetState(rotor, P3.BodyState.LinearVelocity, Vector3.Right * speed);
			P3.BodySetState(rotor, P3.BodyState.AngularVelocity, Vector3.Right * speed);
		}
		Vector2 Speed() => new(P3.BodyGetState(rotor, P3.BodyState.LinearVelocity).AsVector3().X,
			P3.BodyGetState(rotor, P3.BodyState.AngularVelocity).AsVector3().X);
		Vector2 Position()
		{
			var pose = P3.BodyGetState(rotor, P3.BodyState.Transform).AsTransform3D();
			return new(pose.Origin.X, pose.Basis.GetEuler().X);
		}
		Set(SliderParam.LinearLimitLower, -.5f);
		Set(SliderParam.LinearLimitUpper, .5f);
		Set(SliderParam.AngularLimitLower, -.5f);
		Set(SliderParam.AngularLimitUpper, .5f);
		Set(SliderParam.LinearLimitRestitution, .8f);
		Set(SliderParam.AngularLimitRestitution, .8f);
		Set(SliderParam.LinearLimitDamping, 0);
		Set(SliderParam.AngularLimitDamping, 3);
		Launch(0, 3);
		await Frames(15);
		Require(Speed().DistanceTo(new Vector2(-2.4f, -.6f)) < .12f, $"Wrong upper stop response: {Speed()}");

		// Configure while detached to exercise the cached settings during recreation.
		P3.BodySetSpace(rotor, default);
		Set(SliderParam.LinearLimitDamping, 3);
		Set(SliderParam.AngularLimitDamping, 0);
		P3.BodySetSpace(rotor, space);
		Launch(0, -3);
		await Frames(15);
		Require(Speed().DistanceTo(new Vector2(.6f, 2.4f)) < .12f, $"Wrong lower stop response: {Speed()}");

		Set(SliderParam.LinearLimitRestitution, 0);
		Set(SliderParam.AngularLimitRestitution, 0);
		Set(SliderParam.LinearLimitDamping, 0);
		Set(SliderParam.LinearLimitSoftness, .1f);
		Set(SliderParam.AngularLimitSoftness, 1);
		Launch(.9f, 0);
		await Frames(3);
		var first = Position();
		Set(SliderParam.LinearLimitSoftness, 1);
		Set(SliderParam.AngularLimitSoftness, .1f);
		Launch(.9f, 0);
		await Frames(3);
		var second = Position();
		Require(first.X > first.Y + .15f && second.Y > second.X + .15f,
			$"Linear and twist correction must be independent: {first}, {second}");
	}
}
