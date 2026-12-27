using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task Prismatic2D()
	{
		var space = P2.SpaceCreate();
		var otherSpace = P2.SpaceCreate();
		var shape = P2.CircleShapeCreate();
		var body = P2.BodyCreate();
		var reference = P2.BodyCreate();
		var joint = P2.JointCreate();
		var origin = new Vector2(120, 50);
		const float angle = 0.35f;
		Transform2D Pose() => P2.BodyGetState(body, P2.BodyState.Transform).AsTransform2D();
		Box2DPrismaticDrive Read()
		{
			Require(Box2D.PrismaticJointTryGetDrive(joint, out var drive), "No prismatic telemetry");
			return drive;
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
			P2.BodySetMode(reference, P2.BodyMode.Static);
			P2.BodySetSpace(reference, otherSpace);
			await Frames(2);

			P2.JointSetParam(joint, P2.JointParam.MaxForce, 0);
			Require(Box2D.JointMakePrismatic(joint, origin, Vector2.Down * 7, body) &&
				Box2D.PrismaticJointSetLimits(joint, true, -12, 18) &&
				Box2D.PrismaticJointSetMotor(joint, true, 120, 6000), "World slide setup");
			Require(!Box2D.JointMakePrismatic(joint, origin, Vector2.Zero, body) &&
				!Box2D.JointMakePrismatic(joint, origin, Vector2.Right, body, body) &&
				!Box2D.JointMakePrismatic(joint, origin, Vector2.Right, reference, body) &&
				!Box2D.PrismaticJointSetMotor(joint, false, 1, -1) &&
				!Box2D.PrismaticJointSetLimits(joint, true, 4, -4) &&
				!Box2D.PrismaticJointSetSpring(joint, true, float.NaN, 2, 1) &&
				!Box2D.GrooveJointSetMotor(joint, true, 1, 2), "Invalid slide operation accepted");
			await Frames(3);
			var initial = Read();
			Require(initial.MotorEnabled && Mathf.IsEqualApprox(initial.MotorSpeed, 120) &&
				Mathf.IsEqualApprox(initial.MaxMotorForce, 6000) && initial.LimitsEnabled &&
				Mathf.IsEqualApprox(initial.LowerLimit, -12) && Mathf.IsEqualApprox(initial.UpperLimit, 18) &&
				!initial.SpringEnabled && Pose().Origin.IsEqualApprox(origin), $"Initial slide state: {initial}");

			P2.JointSetParam(joint, P2.JointParam.MaxForce, float.MaxValue);
			P2.BodySetState(body, P2.BodyState.AngularVelocity, 2f);
			await Frames(4);
			var moving = Read();
			Require(moving.Speed > 110 && moving.Translation > 2 &&
				Mathf.Abs(Pose().Origin.Y - origin.Y - moving.Translation) < 0.1f, $"Forward travel: {moving}");
			await Frames(12);
			var upper = Read();
			Require(Mathf.Abs(upper.Translation - 18) < 0.2f && upper.MotorForce > 0 &&
				upper.MotorForce <= 6001 && Mathf.Abs(Pose().Origin.X - origin.X) < 0.1f &&
				Mathf.Abs(Pose().Rotation - angle) < 0.01f, $"Upper stop: {upper}, {Pose()}");
			Require(Box2D.PrismaticJointSetMotor(joint, true, -120, 6000), "Reverse motor");
			await Frames(24);
			var lower = Read();
			Require(Mathf.Abs(lower.Translation + 12) < 0.2f && lower.MotorForce < 0, $"Lower stop: {lower}");

			Require(Box2D.PrismaticJointSetMotor(joint, false, 0, 0) &&
				Box2D.PrismaticJointSetLimits(joint, false, -12, 18) &&
				Box2D.PrismaticJointSetSpring(joint, true, 4, 5, 1), "Spring setup");
			await Frames(1);
			Require(Box2D.JointTryGetConstraintState(joint, out var state) && state.Force.Y > 1,
				$"Missing spring reaction: {state}");
			await Frames(30);
			var spring = Read();
			Require(!spring.LimitsEnabled && !spring.MotorEnabled && spring.SpringEnabled &&
				Mathf.IsEqualApprox(spring.TargetTranslation, 4) && spring.SpringHertz == 5 &&
				spring.SpringDampingRatio == 1 && Mathf.Abs(spring.Translation - 4) < 0.2f, $"Spring: {spring}");

			P2.BodySetSpace(reference, space);
			P2.BodySetState(reference, P2.BodyState.Transform, new Transform2D(-0.6f, origin));
			var start = Pose();
			Require(Box2D.JointMakePrismatic(joint, start.Origin, Vector2.Left, reference, body) &&
				Box2D.PrismaticJointSetMotor(joint, true, 90, 6000), "Two-body slide setup");
			await Frames(6);
			Require(Read().Translation > 3 && Pose().Origin.X < start.Origin.X - 3 &&
				Mathf.Abs(Pose().Origin.Y - start.Origin.Y) < 0.1f &&
				Mathf.Abs(Pose().Rotation - start.Rotation) < 0.01f, $"Rotated reference: {Pose()}");
			P2.JointClear(joint);
			Require(!Box2D.PrismaticJointTryGetDrive(joint, out _) &&
				!Box2D.PrismaticJointSetMotor(joint, true, 1, 2), "Cleared slide remained active");
		}
		finally
		{
			P2.FreeRid(joint);
			P2.FreeRid(reference);
			P2.FreeRid(body);
			P2.FreeRid(shape);
			P2.FreeRid(otherSpace);
			P2.FreeRid(space);
		}
	}
}
