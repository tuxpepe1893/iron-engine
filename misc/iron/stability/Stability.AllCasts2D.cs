using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task AllCasts2D()
	{
		const ulong layer = 1UL << 58, material = 0xFEDCBA9876543210UL;
		var space = P2.SpaceCreate();
		var circle = P2.CircleShapeCreate();
		var body = P2.BodyCreate();
		var moving = P2.BodyCreate();
		var area = P2.AreaCreate();
		var start = new Vector2(100, 50);
		var motion = Vector2.Right * 400;
		var end = start + motion;
		Transform2D At(float x) => new(0, start + Vector2.Right * x);
		try
		{
			P2.ShapeSetData(circle, 20f);
			P2.BodySetMode(body, P2.BodyMode.Static);
			P2.BodyAddShape(body, circle, At(320));
			P2.BodyAddShape(body, circle, At(160));
			P2.BodyAttachObjectInstanceId(body, GetInstanceId());
			P2.BodySetSpace(body, space);
			var near = Box2D.BodyGetShapeInstance(body, 1);
			P2.BodySetMode(moving, P2.BodyMode.Kinematic);
			P2.BodyAddShape(moving, circle, At(80));
			P2.BodySetSpace(moving, space);
			P2.AreaAddShape(area, circle, At(240));
			P2.AreaSetSpace(area, space);
			foreach (var target in new[] { body, moving, area })
				Require(Box2D.ObjectSetCollisionFilter(target, new(layer, 0)), "Cast layer");
			Require(Box2D.TrySetShapeMaterial(near, new(1, 0, MaterialId: material)), "Cast material");
			P2.SpaceSetActive(space, true);
			await Frames(2);
			var ray = Box2D.SpaceIntersectRayAll(space, start, end, layer, collideWithAreas: true);
			Require(ray.Length == 4 && ray[0].Collider == moving && ray[1].Collider == body &&
					ray[1].ColliderId == GetInstanceId() && ray[1].ShapeGeneration == near.Generation &&
					ray[1].MaterialId == material && ray[1].Normal.X < -.99f &&
					ray[2].IsArea && ray[2].Collider == area && ray[3].ShapeIndex == 0,
					"Ray attachment ordering or identity");
			for (int i = 0; i < ray.Length; ++i)
				Require(Mathf.Abs(ray[i].Fraction - (60 + 80 * i) / 400f) < .001f, "Ray fraction");
			var exclude = new Godot.Collections.Array<Rid> { body };
			Require(Box2D.SpaceIntersectRayAll(space, start, end, layer, exclude: exclude).Length == 1 &&
					Box2D.SpaceIntersectRayAll(space, start, end, layer, false, true).Length == 1 &&
					Box2D.SpaceIntersectRayAll(space, start, end, 1).Length == 0 &&
					Box2D.SpaceIntersectRayAll(space, start, end, layer, maxResults: 0).Length == 0 &&
					Box2D.SpaceIntersectRayAll(space, start, start, layer).Length == 0, "Ray filters");
			using var probe = new CircleShape2D { Radius = 10 };
			var hits = Box2D.SpaceCastShapeAll(space, probe, At(0), motion, layer, 5, collideWithAreas: true);
			Require(hits.Length == 4 && hits[0].Collider == moving && hits[1].MaterialId == material &&
					hits[1].ShapeIndex == 1 && hits[2].IsArea && hits[3].Collider == body, "Shape hit ordering");
			for (int i = 0; i < hits.Length; ++i)
				Require(Mathf.Abs(hits[i].Fraction - (45 + 80 * i) / 400f) < .005f, "Shape margin or fraction");
			using var parameters = new PhysicsShapeQueryParameters2D { Shape = probe, Transform = At(0), Motion = motion };
			var limited = Box2D.SpaceCastShapeAll(space, parameters, layer, 2);
			Require(limited.Length == 2 && limited[0].Collider == moving && limited[1].ShapeIndex == 1,
					"Legacy sweep clipped before sorting");
			var fixedRay = Box2D.SpaceIntersectRayAll(space, start, end, layer, collideWithAreas: true, staticTreeOnly: true);
			var fixedSweep = Box2D.SpaceCastShapeAll(space, probe, At(0), motion, layer, maxResults: 1, staticTreeOnly: true);
			Require(fixedRay.Length == 2 && fixedRay[0].ShapeIndex == 1 && fixedSweep.Length == 1 &&
					fixedSweep[0].ShapeGeneration == near.Generation, "Static-only filter");
			var inside = Box2D.SpaceCastShapeAll(space, probe, At(160), motion, layer);
			Require(inside.Length == 1 && inside[0].ShapeIndex == 0, "Initial overlap hid another attachment");
			P2.BodyRemoveShape(body, 0);
			var shifted = Box2D.SpaceCastShapeAll(space, probe, At(0), motion, layer, staticTreeOnly: true);
			Require(shifted.Length == 1 && shifted[0].ShapeIndex == 0 && shifted[0].ShapeGeneration == near.Generation,
					"Shifted attachment identity");
		}
		finally
		{
			P2.FreeRid(area);
			P2.FreeRid(moving);
			P2.FreeRid(body);
			P2.FreeRid(circle);
			P2.FreeRid(space);
		}
	}
}
