using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task Pogo2D()
	{
		var space = P2.SpaceCreate();
		var shape = P2.CircleShapeCreate();
		var body = P2.BodyCreate();
		var mover = P2.JointCreate();
		var pogo = P2.JointCreate();
		var origin = new Vector2(120, 50);
		var ground = origin + Vector2.Down * 20;
		var settings = new Box2DPogoSettings(45, 5, 1, 25000, 30000);
		const float angle = 0.35f;

		Box2DPogoDrive Spring()
		{
			Require(Box2D.PogoJointTryGetDrive(pogo, out var drive), "Pogo unavailable");
			return drive;
		}

		Box2DMoverDrive Motion()
		{
			Require(Box2D.MoverJointTryGetDrive(mover, out var drive), "Mover unavailable");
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
			await Frames(2);

			var command = new Vector2(60, 120);
			var caps = new Vector2(600, 0);
			Require(Box2D.JointMakeMover(mover, body) && Box2D.MoverJointSetVelocity(mover, command, caps),
				"Mover setup");
			Require(Box2D.JointMakePogo(pogo, default, body, ground, origin, Vector2.Up * 3,
				Vector2.Up * 2, settings, 0.5f, 1), "Pogo setup");
			var start = Spring();
			Require(Mathf.Abs(start.Length - 20) < 0.01f && start.Normal.IsEqualApprox(Vector2.Up) &&
				Mathf.IsEqualApprox(start.Settings.MaxCompressionForce, 30000) &&
				Mathf.IsEqualApprox(start.Settings.MaxTensionForce, 25000) &&
				Mathf.IsEqualApprox(start.Impulse, 0.5f) && Mathf.IsEqualApprox(start.Speed, 1),
				$"Pogo geometry and initial state: {start}");
			Require(!Box2D.JointMakePogo(pogo, default, body, ground, origin, Vector2.Zero, Vector2.Up, settings) &&
				!Box2D.JointMakePogo(pogo, default, body, ground, origin, Vector2.Up, Vector2.Zero, settings) &&
				!Box2D.JointMakePogo(pogo, body, body, ground, origin, Vector2.Up, Vector2.Up, settings) &&
				!Box2D.PogoJointSetSpring(pogo, -1, 5, 1) && !Box2D.PogoJointSetSpring(pogo, 2, 1, float.NaN) &&
				!Box2D.MoverJointSetVelocity(mover, Vector2.Zero, new Vector2(1, -1)) &&
				!Box2D.MoverJointTryGetDrive(pogo, out _) && !Box2D.PogoJointTryGetDrive(mover, out _),
				"Invalid character joint operation accepted");
			await Frames(1);
			var pushing = Spring();
			var moving = Motion();
			Require(pushing.Speed > 0 && pushing.Length > 20 && Mathf.IsEqualApprox(pushing.Settings.RestLength, 45) &&
				pushing.Settings.Hertz == 5 && pushing.Settings.DampingRatio == 1, $"Pogo recovery: {pushing}");
			Require(moving.Velocity.IsEqualApprox(command) && moving.MaxForce.IsEqualApprox(caps) &&
				Mathf.Abs(moving.Force.X - caps.X) < 0.1f && moving.Force.Y == 0, $"Mover axis caps: {moving}");
			Require(Box2D.JointTryGetConstraintState(mover, out var motion) && motion.Torque == 0 &&
				motion.Force.IsEqualApprox(moving.Force) && Box2D.JointTryGetConstraintState(pogo, out var spring) &&
				spring.Torque == 0 && spring.Force.IsEqualApprox(pushing.Force), "Character joint reactions");
			await Frames(39);
			var pose = P2.BodyGetState(body, P2.BodyState.Transform).AsTransform2D();
			Require(Mathf.Abs(Spring().Length - 45) < 0.3f && Mathf.Abs(Motion().CurrentVelocity.X - 60) < 1 &&
				pose.Origin.X > origin.X + 20 && Mathf.Abs(pose.Origin.Y - (ground.Y - 45)) < 0.3f &&
				Mathf.Abs(pose.Rotation - angle) < 0.01f, $"Independent horizontal and vertical motion: {pose}");

			Require(Box2D.PogoJointSetSpring(pogo, 15, 5, 1) &&
				Box2D.MoverJointSetVelocity(mover, Vector2.Zero, Vector2.Zero), "Pogo retune");
			await Frames(1);
			Require(Spring().Speed < 0, "Pogo did not pull toward shortened rest length");
			await Frames(39);
			Require(Mathf.Abs(Spring().Length - 15) < 0.3f, $"Pogo tension: {Spring()}");

			// Disable the drives while the mover has a cached reaction on both axes.
			Require(Box2D.PogoJointSetSpring(pogo, 15, 0, 1) &&
				Box2D.MoverJointSetVelocity(mover, new Vector2(200, 300), new Vector2(100, 200)), "Mover reactivation");
			await Frames(1);
			Require(Motion().Force.DistanceTo(new Vector2(100, 200)) < 0.1f, $"Mover per-axis reaction: {Motion()}");
			Require(Box2D.MoverJointSetVelocity(mover, Vector2.Zero, Vector2.Zero), "Mover disable");
			P2.BodySetState(body, P2.BodyState.LinearVelocity, Vector2.Zero);
			await Frames(1);
			Require(Motion().CurrentVelocity.IsZeroApprox() && Spring().Impulse == 0 && Spring().Speed == 0,
				$"Disabled drives retained an impulse: {Motion()}, {Spring()}");
			P2.JointClear(pogo);
			P2.JointClear(mover);
			Require(!Box2D.PogoJointTryGetDrive(pogo, out _) && !Box2D.MoverJointTryGetDrive(mover, out _),
				"Cleared character joints remained active");
		}
		finally
		{
			P2.FreeRid(pogo);
			P2.FreeRid(mover);
			P2.FreeRid(body);
			P2.FreeRid(shape);
			P2.FreeRid(space);
		}
	}
}
