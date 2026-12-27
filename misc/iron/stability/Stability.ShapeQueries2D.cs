using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task ShapeQueries2D()
	{
		var space = P2.SpaceCreate();
		var circle = P2.CircleShapeCreate();
		var segments = P2.ConcavePolygonShapeCreate();
		var body = P2.BodyCreate();
		var origin = new Vector2(180, 100);
		var local = new Vector2(20, 0);
		var center = origin + Vector2.Down * 20;
		var from = center + Vector2.Left * 40;
		var to = center + Vector2.Right * 40;

		bool Rejected(Box2DShapeInstance handle) =>
			!Box2D.TryGetShapeGeometry(handle, out _) &&
			!Box2D.TryQueryShapePoint(handle, center, out _) &&
			!Box2D.TryCastShapeRay(handle, from, to, out _);

		try
		{
			P2.SpaceSetActive(space, true);
			P2.ShapeSetData(circle, 10f);
			P2.BodySetMode(body, P2.BodyMode.Static);
			P2.BodySetState(body, P2.BodyState.Transform, new Transform2D(Mathf.Pi / 2, origin));
			P2.BodyAddShape(body, circle, new Transform2D(0, local));
			P2.BodySetCollisionLayer(body, 0);
			P2.BodySetSpace(body, space);
			await Frames(2);

			var handle = Box2D.BodyGetShapeInstance(body, 0);
			Require(Box2D.TryGetShapeGeometry(handle, out var geometry) && geometry.PieceCount == 1 &&
				geometry.Bounds.GetCenter().DistanceTo(center) < 0.1f &&
				geometry.Bounds.Size.X is >= 19.99f and < 30 && geometry.Center.DistanceTo(local) < 0.01f &&
				geometry.Mass > 0 && Mathf.Abs(geometry.Inertia / geometry.Mass - 50) < 0.05f,
				$"Circle bounds and centered inertia: {geometry}");
			Require(Box2D.TryQueryShapePoint(handle, center + Vector2.Up * 5, out var inside) &&
				inside.Inside && inside.Distance == 0 && inside.ClosestPoint == center + Vector2.Up * 5,
				$"Interior shape point: {inside}");
			Require(Box2D.TryQueryShapePoint(handle, to, out var outside) && !outside.Inside &&
				outside.ClosestPoint.DistanceTo(center + Vector2.Right * 10) < 0.1f &&
				Mathf.Abs(outside.Distance - 30) < 0.1f, $"Closest shape point: {outside}");
			Require(Box2D.TryCastShapeRay(handle, from, to, out var hit) &&
				hit.Position.DistanceTo(center + Vector2.Left * 10) < 0.1f &&
				hit.Normal.DistanceTo(Vector2.Left) < 0.01f && Mathf.Abs(hit.Fraction - 0.375f) < 0.001f,
				$"Shape ray: {hit}");
			Require(!Box2D.TryCastShapeRay(handle, from, from, out _) &&
				!Box2D.TryCastShapeRay(handle, from, from + Vector2.Up * 40, out _) &&
				!Box2D.TryQueryShapePoint(handle, new Vector2(float.NaN, 0), out _), "Invalid shape queries");

			bool workerRejected = false;
			var worker = new System.Threading.Thread(() => workerRejected = Rejected(handle));
			worker.Start();
			worker.Join();
			Require(workerRejected, "Worker thread queried a live attachment");
			Require(Box2D.TrySetShapeDisabled(handle, true) && Rejected(handle), "Disabled shape queried");
			P2.BodyRemoveShape(body, 0);
			P2.BodySetState(body, P2.BodyState.Transform, Transform2D.Identity);
			// The farther piece comes first, so both point and ray queries must inspect all pieces.
			P2.ShapeSetData(segments, new Vector2[]
			{
				new(80, -10), new(80, 10), new(20, -10), new(20, 10),
			});
			P2.BodyAddShape(body, segments);
			await Frames(2);
			Require(Rejected(handle), "Stale shape generation survived replacement");
			var compound = Box2D.BodyGetShapeInstance(body, 0);
			Require(Box2D.TryGetShapeGeometry(compound, out geometry) && geometry.PieceCount == 2 &&
				geometry.Mass == 0 && geometry.Inertia == 0 && geometry.Bounds.GetCenter().DistanceTo(new Vector2(50, 0)) < 0.1f,
				$"Segment bounds: {geometry}");
			Require(Box2D.TryQueryShapePoint(compound, Vector2.Zero, out outside) && !outside.Inside &&
				outside.ClosestPoint.DistanceTo(new Vector2(20, 0)) < 0.1f &&
				Box2D.TryCastShapeRay(compound, Vector2.Zero, new Vector2(100, 0), out hit) &&
				Mathf.Abs(hit.Fraction - 0.2f) < 0.001f, $"Nearest compound piece: {outside}, {hit}");
			P2.BodySetSpace(body, default);
			Require(Rejected(compound), "Detached shape queried");
		}
		finally
		{
			P2.FreeRid(body);
			P2.FreeRid(segments);
			P2.FreeRid(circle);
			P2.FreeRid(space);
		}
	}
}
