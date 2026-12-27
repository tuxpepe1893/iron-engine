using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task ShapeEvents2D()
	{
		const float radius = 20f;
		var space = P2.SpaceCreate();
		var shape = P2.CircleShapeCreate();
		var wall = P2.BodyCreate();
		var sensor = P2.AreaCreate();
		var balls = new[] { P2.BodyCreate(), P2.BodyCreate() };
		var muted = new BoxShapeEvents(false, false, false);
		var impacts = new BoxShapeEvents(true, true, false);
		Transform2D Pose(float x, int lane) => new(0, (Vector2.Right * x + Vector2.Up * (lane * 6)) * radius);
		try
		{
			P2.ShapeSetData(shape, radius);
			P2.BodySetMode(wall, P2.BodyMode.Static);
			P2.BodyAddShape(wall, shape, Pose(0, 0));
			P2.BodyAddShape(wall, shape, Pose(0, 1));
			var quiet = Box2D.BodyGetShapeInstance(wall, 0);
			var loud = Box2D.BodyGetShapeInstance(wall, 1);
			Require(Box2D.TrySetShapeEvents(quiet, muted) && Box2D.TrySetShapeEvents(loud, impacts) &&
					Box2D.TryGetShapeEvents(loud, out var flags, out bool custom) && custom && flags == impacts,
					"Detached event settings");
			P2.BodySetSpace(wall, space);
			Require(Box2D.BodyEnableHitEvents(wall, true) && Box2D.BodyEnableHitEvents(wall, false) &&
					Box2D.TrySetShapeDisabled(loud, true) && Box2D.TrySetShapeDisabled(loud, false),
					"Body defaults or attachment rebuild");
			P2.AreaAddShape(sensor, shape, Pose(0, 1));
			P2.AreaSetSpace(sensor, space);
			Require(Box2D.TryGetShapeReference(sensor, 0, out var detector), "Sensor attachment");
			Box2D.SpaceSetHitEventThreshold(space, radius);
			for (int i = 0; i < balls.Length; ++i)
			{
				var ball = balls[i];
				P2.BodySetMode(ball, P2.BodyMode.Rigid);
				P2.BodySetParam(ball, P2.BodyParameter.GravityScale, 0f);
				P2.BodyAddShape(ball, shape);
				P2.BodySetState(ball, P2.BodyState.Transform, Pose(3, i));
				Require(Box2D.TrySetShapeEvents(Box2D.BodyGetShapeInstance(ball, 0), muted), "Mute visitor");
				P2.BodySetSpace(ball, space);
				P2.BodySetState(ball, P2.BodyState.LinearVelocity, Vector2.Left * (radius * 12));
			}
			P2.SpaceSetActive(space, true);
			bool contact = false, hit = false;
			for (int frame = 0; frame < 15; ++frame)
			{
				await Frames(1);
				foreach (var e in Box2D.SpaceGetContactEvents(space, wall))
				{
					Require(e.Pair.ShapeA == loud || e.Pair.ShapeB == loud, "Muted contact emitted an event");
					contact |= e.Began;
				}
				foreach (var e in Box2D.SpaceGetContactHitEvents(space))
				{
					Require(e.ShapeA == loud || e.ShapeB == loud, "Muted impact emitted an event");
					hit = true;
				}
			}
			Require(contact && hit && P2.BodyGetState(balls[0], P2.BodyState.Transform).AsTransform2D().Origin.X > radius,
					"Contact or hit requests changed physical blocking or missed impact");
			Require(Box2D.AreaGetShapeOverlaps(detector).Length == 0 && Box2D.TryResetShapeEvents(loud) &&
					Box2D.TryGetShapeEvents(loud, out flags, out custom) && !custom && flags == new BoxShapeEvents(true, false, true),
					"Reset did not inherit the current default");
			await Frames(2);
			var overlaps = Box2D.AreaGetShapeOverlaps(detector);
			Require(overlaps.Length == 1 && overlaps[0].Visitor == (Box2DShapeReference)loud, "Sensor entry after reset");
			Require(Box2D.TrySetShapeEvents(loud, muted), "Disable sensor detection");
			await Frames(2);
			Require(Box2D.AreaGetShapeOverlaps(detector).Length == 0, "Sensor ignored live opt-out");
			P2.BodyRemoveShape(wall, 0);
			Require(!Box2D.TryResetShapeEvents(quiet) && !Box2D.TryGetShapeEvents(quiet, out _, out _) &&
					Box2D.TryGetShapeEvents(loud, out flags, out custom) && custom && flags == muted, "Stale attachment");
		}
		finally
		{
			foreach (var ball in balls) P2.FreeRid(ball);
			P2.FreeRid(sensor);
			P2.FreeRid(wall);
			P2.FreeRid(shape);
			P2.FreeRid(space);
		}
	}
}
