using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task ShapeFilter2D()
	{
		const ulong high = 1UL << 60;
		var space = P2.SpaceCreate();
		var circle = P2.CircleShapeCreate();
		var body = P2.BodyCreate();
		var sensor = P2.AreaCreate();
		var mover = P2.BodyCreate();
		var target = new Transform2D(0, Vector2.Right * 80);
		var end = Vector2.Right * 120;
		try
		{
			P2.ShapeSetData(circle, 5f);
			P2.BodySetMode(body, P2.BodyMode.Static);
			P2.BodyAddShape(body, circle, new Transform2D(0, Vector2.Right * 30));
			P2.BodyAddShape(body, circle, target);
			var first = Box2D.BodyGetShapeInstance(body, 0);
			var second = Box2D.BodyGetShapeInstance(body, 1);
			Require(Box2D.TrySetShapeCollisionFilter(second, new(high, 2, -9)) &&
					Box2D.ObjectSetCollisionFilter(body, new(1, 0)) &&
					Box2D.TryGetShapeCollisionFilter(second, out var filter, out bool custom) && custom &&
					filter.CategoryBits == high && filter.MaskBits == 2 && filter.GroupIndex == -9 &&
					Box2D.TryGetShapeCollisionFilter(first, out filter, out custom) && !custom && filter.CategoryBits == 1,
					"Detached per-attachment filters or owner inheritance");
			P2.BodySetSpace(body, space);
			P2.AreaAddShape(sensor, circle, target);
			P2.AreaSetSpace(sensor, space);
			Require(Box2D.TryGetShapeReference(sensor, 0, out var area) &&
					Box2D.TrySetShapeCollisionFilter(area, new(2, high, -9)), "Area attachment override");
			P2.SpaceSetActive(space, true);
			await Frames(2);
			Require(Box2D.AreaGetShapeOverlaps(area).Length == 0, "Matching negative group collided");
			Require(Box2D.TrySetShapeCollisionFilter(area, new(2, high)), "Enable sensor mask");
			await Frames(2);
			var overlaps = Box2D.AreaGetShapeOverlaps(area);
			Require(overlaps.Length == 1 && overlaps[0].Visitor == (Box2DShapeReference)second,
					"High-bit area mask missed the visitor");
			Require(Box2D.SpaceIntersectRay(space, Vector2.Zero, end, out var hit, high) &&
					hit.ShapeGeneration == second.Generation &&
					Box2D.BodyTryCastRayAtPose(body, Transform2D.Identity, Vector2.Zero, end, out var ray, high) &&
					ray.Shape == second, "Ray mask tested the whole owner");
			using var probe = new CircleShape2D { Radius = 3 };
			Require(Box2D.BodyTryCastShapeAtPose(body, Transform2D.Identity, probe, Transform2D.Identity,
					end, out var swept, high) && swept.Shape == second &&
					Box2D.BodyOverlapsShapeAtPose(body, Transform2D.Identity, probe, target, high) &&
					!Box2D.BodyOverlapsShapeAtPose(body, Transform2D.Identity, probe, target, 1),
					"Pose sweep or overlap ignored attachment categories");

			P2.BodySetMode(mover, P2.BodyMode.Kinematic);
			P2.BodyAddShape(mover, circle);
			P2.BodySetSpace(mover, space);
			var source = Box2D.BodyGetShapeInstance(mover, 0);
			using var motion = new PhysicsTestMotionParameters2D { Motion = end, Margin = .08f };
			using var result = new PhysicsTestMotionResult2D();
			Require(Box2D.ObjectSetCollisionFilter(mover, new(4, 0)) &&
					Box2D.TrySetShapeCollisionFilter(source, new(4, high)) && P2.BodyTestMotion(mover, motion, result) &&
					result.GetColliderRid() == body && result.GetTravel().X > 60, "Moving attachment mask ignored");
			Require(Box2D.TryResetShapeCollisionFilter(source) && !P2.BodyTestMotion(mover, motion, result),
					"Motion mask reset failed");
			Require(Box2D.TrySetShapeDisabled(second, true) && Box2D.TrySetShapeDisabled(second, false),
					"Toggle filtered attachment");
			P2.BodySetSpace(body, default);
			P2.ShapeSetData(circle, 6f);
			P2.BodySetSpace(body, space);
			P2.BodyRemoveShape(body, 0);
			P2.BodySetCollisionLayer(body, 8);
			Require(!Box2D.TrySetShapeCollisionFilter(first, new(1, 1)) && !Box2D.TryResetShapeCollisionFilter(first) &&
					!Box2D.TryGetShapeCollisionFilter(first, out _, out _) &&
					Box2D.SpaceIntersectRay(space, Vector2.Zero, end, out hit, high) && hit.ShapeIndex == 0 &&
					Box2D.TryGetShapeCollisionFilter(second, out filter, out custom) && custom && filter.GroupIndex == -9,
					"Stale handle or rebuilt attachment");
			Require(Box2D.TryResetShapeCollisionFilter(second) &&
					Box2D.TryGetShapeCollisionFilter(second, out filter, out custom) && !custom &&
					filter.CategoryBits == 8 && filter.MaskBits == 0 &&
					!Box2D.SpaceIntersectRay(space, Vector2.Zero, end, out _, high) &&
					Box2D.SpaceIntersectRay(space, Vector2.Zero, end, out _, 8), "Reset did not inherit current owner");
		}
		finally
		{
			P2.FreeRid(mover);
			P2.FreeRid(sensor);
			P2.FreeRid(body);
			P2.FreeRid(circle);
			P2.FreeRid(space);
		}
	}
}
