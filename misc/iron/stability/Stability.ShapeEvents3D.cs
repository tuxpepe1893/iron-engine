using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task ShapeEvents3D()
	{
		const float radius = 1f;
		var space = P3.SpaceCreate();
		var shape = P3.SphereShapeCreate();
		var wall = P3.BodyCreate();
		var sensor = P3.AreaCreate();
		var balls = new[] { P3.BodyCreate(), P3.BodyCreate() };
		var muted = new BoxShapeEvents(false, false, false);
		var impacts = new BoxShapeEvents(true, true, false);
		Transform3D Pose(float x, int lane) => new(Basis.Identity, (Vector3.Right * x + Vector3.Up * (lane * 6)) * radius);
		try
		{
			P3.ShapeSetData(shape, radius);
			P3.BodySetMode(wall, P3.BodyMode.Static);
			P3.BodyAddShape(wall, shape, Pose(0, 0));
			P3.BodyAddShape(wall, shape, Pose(0, 1));
			var quiet = Box3D.BodyGetShapeInstance(wall, 0);
			var loud = Box3D.BodyGetShapeInstance(wall, 1);
			Require(Box3D.TrySetShapeEvents(quiet, muted) && Box3D.TrySetShapeEvents(loud, impacts) &&
					Box3D.TryGetShapeEvents(loud, out var flags, out bool custom) && custom && flags == impacts,
					"Detached event settings");
			P3.BodySetSpace(wall, space);
			Require(Box3D.BodyEnableHitEvents(wall, true) && Box3D.BodyEnableHitEvents(wall, false) &&
					Box3D.TrySetShapeDisabled(loud, true) && Box3D.TrySetShapeDisabled(loud, false),
					"Body defaults or attachment rebuild");
			P3.AreaAddShape(sensor, shape, Pose(0, 1));
			P3.AreaSetSpace(sensor, space);
			Require(Box3D.TryGetShapeReference(sensor, 0, out var detector), "Sensor attachment");
			Box3D.SpaceSetHitEventThreshold(space, radius);
			for (int i = 0; i < balls.Length; ++i)
			{
				var ball = balls[i];
				P3.BodySetMode(ball, P3.BodyMode.Rigid);
				P3.BodySetParam(ball, P3.BodyParameter.GravityScale, 0f);
				P3.BodyAddShape(ball, shape);
				P3.BodySetState(ball, P3.BodyState.Transform, Pose(3, i));
				Require(Box3D.TrySetShapeEvents(Box3D.BodyGetShapeInstance(ball, 0), muted), "Mute visitor");
				P3.BodySetSpace(ball, space);
				P3.BodySetState(ball, P3.BodyState.LinearVelocity, Vector3.Left * (radius * 12));
			}
			P3.SpaceSetActive(space, true);
			bool contact = false, hit = false;
			for (int frame = 0; frame < 15; ++frame)
			{
				await Frames(1);
				foreach (var e in Box3D.SpaceGetContactEvents(space, wall))
				{
					Require(e.Pair.ShapeA == loud || e.Pair.ShapeB == loud, "Muted contact emitted an event");
					contact |= e.Began;
				}
				foreach (var e in Box3D.SpaceGetContactHitEvents(space))
				{
					Require(e.ShapeA == loud || e.ShapeB == loud, "Muted impact emitted an event");
					hit = true;
				}
			}
			Require(contact && hit && P3.BodyGetState(balls[0], P3.BodyState.Transform).AsTransform3D().Origin.X > radius,
					"Contact or hit requests changed physical blocking or missed impact");
			Require(Box3D.AreaGetShapeOverlaps(detector).Length == 0 && Box3D.TryResetShapeEvents(loud) &&
					Box3D.TryGetShapeEvents(loud, out flags, out custom) && !custom && flags == new BoxShapeEvents(true, false, true),
					"Reset did not inherit the current default");
			await Frames(2);
			var overlaps = Box3D.AreaGetShapeOverlaps(detector);
			Require(overlaps.Length == 1 && overlaps[0].Visitor == (Box3DShapeReference)loud, "Sensor entry after reset");
			Require(Box3D.TrySetShapeEvents(loud, muted), "Disable sensor detection");
			await Frames(2);
			Require(Box3D.AreaGetShapeOverlaps(detector).Length == 0, "Sensor ignored live opt-out");
			P3.BodyRemoveShape(wall, 0);
			Require(!Box3D.TryResetShapeEvents(quiet) && !Box3D.TryGetShapeEvents(quiet, out _, out _) &&
					Box3D.TryGetShapeEvents(loud, out flags, out custom) && custom && flags == muted, "Stale attachment");
		}
		finally
		{
			foreach (var ball in balls) P3.FreeRid(ball);
			P3.FreeRid(sensor);
			P3.FreeRid(wall);
			P3.FreeRid(shape);
			P3.FreeRid(space);
		}
	}
}
