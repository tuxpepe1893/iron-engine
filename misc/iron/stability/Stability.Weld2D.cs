using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task Weld2D()
	{
		var space = P2.SpaceCreate();
		var shape = P2.CircleShapeCreate();
		var body = P2.BodyCreate();
		var reference = P2.BodyCreate();
		var joint = P2.JointCreate();
		var origin = new Vector2(80, 60);
		const float angle = 0.35f;
		Transform2D Pose() => P2.BodyGetState(body, P2.BodyState.Transform).AsTransform2D();
		void Displace()
		{
			P2.BodySetState(body, P2.BodyState.Transform, new Transform2D(angle + 0.4f, origin + new Vector2(12, 16)));
			P2.BodySetState(body, P2.BodyState.LinearVelocity, Vector2.Zero);
			P2.BodySetState(body, P2.BodyState.AngularVelocity, 0f);
		}

		try
		{
			P2.SpaceSetActive(space, true);
			Box2D.SpaceSetSubsteps(space, 4);
			P2.ShapeSetData(shape, 10f);
			P2.BodySetMode(body, P2.BodyMode.Rigid);
			P2.BodyAddShape(body, shape);
			P2.BodySetParam(body, P2.BodyParameter.GravityScale, 0f);
			P2.BodySetState(body, P2.BodyState.Transform, new Transform2D(angle, origin));
			P2.BodySetSpace(body, space);
			P2.BodySetState(body, P2.BodyState.CanSleep, false);
			await Frames(2);

			P2.JointSetParam(joint, P2.JointParam.MaxForce, 0);
			Require(Box2D.JointMakeWeld(joint, origin, body) &&
				Box2D.WeldJointTryGetTuning(joint, out var rigid) && rigid == default, "World weld setup");
			Displace();
			await Frames(8);
			Require(Mathf.Abs(Pose().Origin.DistanceTo(origin) - 20) < 0.1f &&
				Mathf.Abs(Pose().Rotation - angle) < 0.01f, $"Weld force cap also limited torque: {Pose()}");
			P2.JointSetParam(joint, P2.JointParam.MaxForce, float.MaxValue);
			await Frames(8);
			Require(Pose().Origin.DistanceTo(origin) < 0.1f, $"Rigid weld drift: {Pose()}");

			Require(Box2D.WeldJointSetTuning(joint, 2, 1, 4, 0.8f), "Flexible weld setup");
			Require(!Box2D.JointMakeWeld(joint, origin, body, body) &&
				!Box2D.JointMakeWeld(joint, origin, body, reference) &&
				!Box2D.JointMakeWeld(joint, new Vector2(float.NaN, 1), body) &&
				!Box2D.WeldJointSetTuning(joint, 7, 2, 5, -1) &&
				!Box2D.WeldJointSetTuning(joint, 7, 2, float.PositiveInfinity, 1) &&
				!Box2D.PrismaticJointSetMotor(joint, true, 4, 5) &&
				Box2D.WeldJointTryGetTuning(joint, out var soft) && soft == new Box2DWeldTuning(2, 1, 4, 0.8f),
				"Invalid operation changed weld settings");
			Displace();
			await Frames(1);
			Require(Box2D.JointTryGetConstraintState(joint, out var reaction) &&
				reaction.Force.X < 0 && reaction.Force.Y < 0 && reaction.Torque < 0,
				$"Missing weld reaction: {reaction}");
			await Frames(4);
			Require(Pose().Origin.DistanceTo(origin) is > 5 and < 19 &&
				Mathf.Abs(Pose().Rotation - angle) < 0.2f, $"Independent weld springs: {Pose()}");
			Require(Box2D.WeldJointSetTuning(joint, 0, 0, 0, 0), "Restore rigid weld");
			await Frames(8);
			Require(Pose().Origin.DistanceTo(origin) < 0.1f &&
				Mathf.Abs(Pose().Rotation - angle) < 0.01f, $"Rigid weld restore: {Pose()}");

			var offset = new Vector2(30, 0);
			P2.BodySetMode(reference, P2.BodyMode.Static);
			P2.BodySetState(reference, P2.BodyState.Transform, new Transform2D(-0.6f, origin - offset));
			P2.BodySetSpace(reference, space);
			Require(Box2D.JointMakeWeld(joint, origin, reference, body), "Two-body weld setup");
			P2.BodySetState(reference, P2.BodyState.Transform, new Transform2D(-0.35f, origin - offset));
			await Frames(10);
			Require(Pose().Origin.DistanceTo(origin - offset + offset.Rotated(0.25f)) < 0.2f &&
				Mathf.Abs(Pose().Rotation - angle - 0.25f) < 0.01f, $"Weld relative pose: {Pose()}");

			P2.JointClear(joint);
			Require(!Box2D.WeldJointTryGetTuning(joint, out _) &&
				!Box2D.WeldJointSetTuning(joint, 2, 1, 4, 1), "Cleared weld remained active");
		}
		finally
		{
			P2.FreeRid(joint);
			P2.FreeRid(reference);
			P2.FreeRid(body);
			P2.FreeRid(shape);
			P2.FreeRid(space);
		}
	}
}
