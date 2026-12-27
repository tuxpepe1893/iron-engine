using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task MoverQueries2D()
	{
		var space = P2.SpaceCreate();
		var body = P2.BodyCreate();
		var area = P2.AreaCreate();
		var shape = P2.RectangleShapeCreate();
		var hull = P2.ConvexPolygonShapeCreate();
		try
		{
			P2.SpaceSetActive(space, true);
			P2.ShapeSetData(shape, Vector2.One * 50);
			P2.BodySetMode(body, P2.BodyMode.Static);
			P2.BodySetState(body, P2.BodyState.Transform, new Transform2D(0, new Vector2(1500, 200)));
			P2.BodyAddShape(body, shape);
			var points = new Vector2[12];
			for (int i = 0; i < points.Length; ++i)
				points[i] = Vector2.Right.Rotated(Mathf.Tau * i / points.Length) * 100;
			P2.ShapeSetData(hull, points);
			P2.BodyAddShape(body, hull, new Transform2D(0, new Vector2(1000, 0)));
			P2.BodySetSpace(body, space);
			P2.AreaSetTransform(area, new Transform2D(0, new Vector2(1200, 200)));
			P2.AreaAddShape(area, shape);
			P2.AreaSetSpace(area, space);
			const ulong layer = 1UL << 50;
			Require(Box2D.ObjectSetCollisionFilter(body, new(layer, 0)) &&
				Box2D.ObjectSetCollisionFilter(area, new(layer, 0)), "mover collision layers");
			await Frames(2);

			var mover = new Box2DMoverCapsule(new(1000, 200), new(0, -30), new(0, 30), 25);
			var travel = new Vector2(1000, 0);
			var excluded = new Godot.Collections.Array<Rid> { body };
			Require(Box2D.SpaceTryCastMover(space, mover, travel, out float f, layer) &&
				Mathf.Abs(f - 0.425f) < 0.01f, "capsule must pass the area and hit the wall");
			Require(Box2D.SpaceTryCastMover(space, mover, travel, out f, layer, excluded) && f == 1 &&
				Box2D.SpaceTryCastMover(space, mover, travel, out f, 1) && f == 1 &&
				!Box2D.SpaceTryCastMover(space, mover with { Radius = 0 }, travel, out _), "cast filters and radius");

			mover = mover with { Origin = new(1435, 200) };
			var planes = Box2D.SpaceCollideMover(space, mover, layer, maxResults: 1);
			Require(planes.Length == 1 && planes[0].Collider == body && planes[0].ShapeIndex == 0 &&
				planes[0].ShapeGeneration != 0 && planes[0].Normal.X < -0.99f &&
				Mathf.Abs(planes[0].Point.X - 1450) < 1 && Mathf.Abs(planes[0].Offset - 10) < 1, "wall plane");
			Require(Box2D.SpaceCollideMover(space, mover, layer, excluded).Length == 0 &&
				Box2D.SpaceCollideMover(space, mover, 1).Length == 0 &&
				Box2D.SpaceCollideMover(space, mover, layer, maxResults: 0).Length == 0, "plane filters");

			var delta = new Vector2(25, 50);
			var velocity = new Vector2(200, 300);
			Require(Box2D.TrySolveMoverPlanes(delta, velocity, planes, out var result) &&
				result.Delta.DistanceTo(new(-9.5f, 50)) < 1 && result.Velocity.DistanceTo(new(0, 300)) < 1 &&
				Mathf.Abs(result.Pushes[0] - 34.5f) < 1 && result.Iterations > 0, "slide along wall");
			planes[0] = planes[0] with { PushLimit = 5, ClipVelocity = false };
			Require(Box2D.TrySolveMoverPlanes(delta, velocity, planes, out result) &&
				result.Delta.DistanceTo(new(20, 50)) < 0.1f && result.Velocity.IsEqualApprox(velocity), "soft wall");
			planes[0] = planes[0] with { PushLimit = -1 };
			Require(!Box2D.TrySolveMoverPlanes(delta, velocity, planes, out _) &&
				Box2D.TrySolveMoverPlanes(delta, velocity, [], out result) &&
				result.Delta == delta && result.Velocity == velocity && result.Pushes.Length == 0, "invalid and empty planes");

			// Two fan triangles share the left vertex. Only one hull plane may push the mover.
			mover = mover with { Origin = new(2385, 200) };
			planes = Box2D.SpaceCollideMover(space, mover, layer);
			Require(planes.Length == 1 && planes[0].Collider == body && planes[0].ShapeIndex == 1 &&
				planes[0].Normal.X < -0.99f && planes[0].Point.DistanceTo(new(2400, 200)) < 1 &&
				Mathf.Abs(planes[0].Offset - 10) < 1, "one outer plane for a split convex attachment");
			planes[0] = planes[0] with { PushLimit = 5, ClipVelocity = false };
			Require(Box2D.TrySolveMoverPlanes(delta, velocity, planes, out result) &&
				result.Delta.DistanceTo(new(20, 50)) < 0.1f, "convex fan must not multiply the push limit");
		}
		finally
		{
			P2.FreeRid(area);
			P2.FreeRid(body);
			P2.FreeRid(shape);
			P2.FreeRid(hull);
			P2.FreeRid(space);
		}
	}
}
