using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;
using HingeParam = Godot.PhysicsServer3D.HingeJointParam;

public partial class Stability
{
	private async Task HingeTuning()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		var chassis = Body(space, Sphere(.1f));
		var rotor = Body(space, Sphere(.5f));
		P3.BodySetMode(rotor, P3.BodyMode.Rigid);
		P3.BodySetParam(rotor, P3.BodyParameter.GravityScale, 0f);
		P3.BodySetState(rotor, P3.BodyState.CanSleep, false);
		var joint = Own(P3.JointCreate());
		P3.JointMakeHinge(joint, chassis, Transform3D.Identity, rotor, Transform3D.Identity);
		P3.JointDisableCollisionsBetweenBodies(joint, true);

		void Set(HingeParam param, float value)
		{
			P3.HingeJointSetParam(joint, param, value);
			Require(P3.HingeJointGetParam(joint, param) == value, $"Hinge tuning readback failed for {param}");
		}
		async Task<Vector2> Recover(float sign)
		{
			// Displace the pivot and exceed the angular stop at the same time.
			var pose = new Transform3D(new Basis(Vector3.Back, sign * .9f), Vector3.Right * .9f);
			P3.BodySetState(rotor, P3.BodyState.Transform, pose);
			P3.BodySetState(rotor, P3.BodyState.LinearVelocity, Vector3.Zero);
			P3.BodySetState(rotor, P3.BodyState.AngularVelocity, Vector3.Zero);
			await Frames(3);
			pose = P3.BodyGetState(rotor, P3.BodyState.Transform).AsTransform3D();
			return new Vector2(pose.Origin.X, sign * pose.Basis.GetEuler().Z);
		}

		Set(HingeParam.LimitLower, -.5f);
		Set(HingeParam.LimitUpper, .5f);
		P3.HingeJointSetFlag(joint, P3.HingeJointFlag.UseLimit, true);
		await Frames(2);
		var baseline = await Recover(1);
		Require(baseline.X < .5f && baseline.Y > .48f && baseline.Y < .72f, $"Hinge defaults lost correction: {baseline}");

		Set(HingeParam.Bias, .03f);
		var frame = await Recover(1);
		Require(frame.X > baseline.X + .2f && Mathf.Abs(frame.Y - baseline.Y) < .04f,
			$"Hinge bias must affect frame alignment independently of angular limits: {baseline}, {frame}");

		P3.BodySetSpace(rotor, default);
		Set(HingeParam.Bias, .3f);
		Set(HingeParam.LimitBias, .03f);
		P3.BodySetSpace(rotor, space);
		var limit = await Recover(-1);
		Set(HingeParam.LimitBias, .3f);
		Set(HingeParam.LimitSoftness, .018f);
		var soft = await Recover(1);
		Set(HingeParam.LimitSoftness, .9f);
		Set(HingeParam.LimitRelaxation, .05f);
		var damped = await Recover(-1);
		foreach (var response in new[] { limit, soft, damped })
		{
			Require(Mathf.Abs(response.X - baseline.X) < .04f && response.Y > baseline.Y + .13f,
				$"Angular tuning changed frame alignment or failed to soften correction: {baseline}, {limit}, {soft}, {damped}");
		}
		Set(HingeParam.LimitRelaxation, 1);
		var restored = await Recover(-1);
		Require(restored.DistanceTo(baseline) < .04f, $"Restoring hinge defaults failed: {baseline}, {restored}");
	}
}
