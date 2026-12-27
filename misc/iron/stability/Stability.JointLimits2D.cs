using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task JointLimits2D()
	{
		var space = P2.SpaceCreate();
		var shape = P2.CircleShapeCreate();
		var body = P2.BodyCreate();
		var joint = P2.JointCreate();
		var pivot = new Vector2(0, 100);
		var displaced = new Vector2(100, 200);

		void Place(Vector2 position)
		{
			P2.BodySetState(body, P2.BodyState.Transform, new Transform2D(0, position));
			P2.BodySetState(body, P2.BodyState.LinearVelocity, Vector2.Zero);
			P2.BodySetState(body, P2.BodyState.AngularVelocity, 0f);
		}

		async Task<float> Drift(P2.JointType type, float bias, float speed, float force)
		{
			P2.JointClear(joint);
			Place(pivot);
			// Configure a placeholder first. Replacing it must apply the stored parameters.
			P2.JointSetParam(joint, P2.JointParam.Bias, bias);
			P2.JointSetParam(joint, P2.JointParam.MaxForce, force);
			switch (type)
			{
				case P2.JointType.Pin:
					P2.JointMakePin(joint, pivot, body);
					break;
				case P2.JointType.Groove:
					// Displace beyond the endpoint and across the groove to exercise both axes.
					P2.JointMakeGroove(joint, Vector2.Zero, pivot, pivot, default, body);
					break;
				case P2.JointType.DampedSpring:
					P2.JointMakeDampedSpring(joint, Vector2.Zero, pivot, default, body);
					break;
			}
			P2.JointSetParam(joint, P2.JointParam.MaxBias, speed);
			Require(P2.JointGetParam(joint, P2.JointParam.Bias) == bias &&
				P2.JointGetParam(joint, P2.JointParam.MaxForce) == force &&
				P2.JointGetParam(joint, P2.JointParam.MaxBias) == speed, $"{type} lost joint parameters");
			Place(displaced);
			await Frames(4);
			Require(Box2D.JointTryGetConstraintState(joint, out var state) && state.Force.Length() <= force + 0.1f,
				$"{type} exceeded force budget {force}: {state.Force}");
			return P2.BodyGetState(body, P2.BodyState.Transform).AsTransform2D().Origin.DistanceTo(displaced);
		}

		try
		{
			P2.SpaceSetActive(space, true);
			Box2D.SpaceSetSubsteps(space, 4);
			P2.ShapeSetData(shape, 10f);
			P2.BodySetMode(body, P2.BodyMode.Rigid);
			P2.BodyAddShape(body, shape);
			P2.BodySetParam(body, P2.BodyParameter.GravityScale, 0f);
			P2.BodySetSpace(body, space);
			P2.BodySetState(body, P2.BodyState.CanSleep, false);
			await Frames(2);
			foreach (var type in new[] { P2.JointType.Pin, P2.JointType.Groove, P2.JointType.DampedSpring })
			{
				const float unlimited = float.MaxValue;
				float normal = await Drift(type, 0, unlimited, unlimited);
				float soft = await Drift(type, 0.001f, unlimited, unlimited);
				Require(normal > 1 && soft > 0 && soft < normal * 0.6f, $"{type} bias: {normal}, {soft}");
				float capped = await Drift(type, 0.2f, 60, unlimited);
				Require(capped > 0.1f && capped <= 4.05f, $"{type} 60 px/s bias speed: {capped}");
				Require(await Drift(type, 0.2f, 0, unlimited) < 0.001f, $"{type} ignored zero bias speed");
				float limited = await Drift(type, 0.2f, unlimited, 50);
				Require(limited > 0.001f && limited < 0.18f, $"{type} limited drift: {limited}");

				// Tighten the cap without rebuilding the joint. No cached impulse may escape.
				P2.JointSetParam(joint, P2.JointParam.MaxForce, 0);
				Place(displaced);
				await Frames(3);
				Require(Box2D.JointTryGetConstraintState(joint, out var stopped) && stopped.Force.IsZeroApprox() &&
					P2.BodyGetState(body, P2.BodyState.Transform).AsTransform2D().Origin.IsEqualApprox(displaced),
					$"{type} ignored a live zero-force cap");
			}
		}
		finally
		{
			P2.FreeRid(joint);
			P2.FreeRid(body);
			P2.FreeRid(shape);
			P2.FreeRid(space);
		}
	}
}
