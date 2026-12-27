using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task ShapeFilter3D()
	{
		const ulong high = 1UL << 60;
		var space = P3.SpaceCreate();
		var sphere = P3.SphereShapeCreate();
		var body = P3.BodyCreate();
		var sensor = P3.AreaCreate();
		var mover = P3.BodyCreate();
		var target = new Transform3D(Basis.Identity, Vector3.Right * 80);
		var end = Vector3.Right * 120;
		try
		{
			P3.ShapeSetData(sphere, 5f);
			P3.BodySetMode(body, P3.BodyMode.Static);
			P3.BodyAddShape(body, sphere, new Transform3D(Basis.Identity, Vector3.Right * 30));
			P3.BodyAddShape(body, sphere, target);
			var first = Box3D.BodyGetShapeInstance(body, 0);
			var second = Box3D.BodyGetShapeInstance(body, 1);
			Require(Box3D.TrySetShapeCollisionFilter(second, new(high, 2, -9)) &&
					Box3D.ObjectSetCollisionFilter(body, new(1, 0)) &&
					Box3D.TryGetShapeCollisionFilter(second, out var filter, out bool custom) && custom &&
					filter.CategoryBits == high && filter.MaskBits == 2 && filter.GroupIndex == -9 &&
					Box3D.TryGetShapeCollisionFilter(first, out filter, out custom) && !custom && filter.CategoryBits == 1,
					"Detached per-attachment filters or owner inheritance");
			P3.BodySetSpace(body, space);
			P3.AreaAddShape(sensor, sphere, target);
			P3.AreaSetSpace(sensor, space);
			Require(Box3D.TryGetShapeReference(sensor, 0, out var area) &&
					Box3D.TrySetShapeCollisionFilter(area, new(2, high, -9)), "Area attachment override");
			P3.SpaceSetActive(space, true);
			await Frames(2);
			Require(Box3D.AreaGetShapeOverlaps(area).Length == 0, "Matching negative group collided");
			Require(Box3D.TrySetShapeCollisionFilter(area, new(2, high)), "Enable sensor mask");
			await Frames(2);
			var overlaps = Box3D.AreaGetShapeOverlaps(area);
			Require(overlaps.Length == 1 && overlaps[0].Visitor == (Box3DShapeReference)second,
					"High-bit area mask missed the visitor");
			async Task<bool> Transition(bool entering)
			{
				for (int i = 0; i < 6; ++i)
				{
					await Frames(1);
					foreach (var e in Box3D.SpaceGetSensorEvents(space, sensor))
						if (e.Began == entering && e.Pair.Sensor == area && e.Pair.Visitor == (Box3DShapeReference)second)
							return true;
				}
				return false;
			}
			// The visitor still scans category 2. Only the sensor's own mask changes.
			Require(Box3D.TrySetShapeCollisionFilter(area, new(2, 0)), "Mute sensor");
			Require(await Transition(false) && Box3D.AreaGetShapeOverlaps(area).Length == 0, "Reverse mask kept a sensor overlap alive");
			Require(Box3D.TrySetShapeCollisionFilter(area, new(2, high)), "Unmute sensor");
			Require(await Transition(true) && Box3D.AreaGetShapeOverlaps(area).Length == 1, "Sensor did not rediscover a stationary visitor");
			Require(Box3D.SpaceIntersectRay(space, Vector3.Zero, end, out var hit, high) &&
					hit.ShapeGeneration == second.Generation &&
					Box3D.BodyTryCastRayAtPose(body, Transform3D.Identity, Vector3.Zero, end, out var ray, high) &&
					ray.Shape == second, "Ray mask tested the whole owner");
			using var probe = new SphereShape3D { Radius = 3 };
			Require(Box3D.BodyTryCastShapeAtPose(body, Transform3D.Identity, probe, Transform3D.Identity,
					end, out var swept, high) && swept.Shape == second &&
					Box3D.BodyOverlapsShapeAtPose(body, Transform3D.Identity, probe, target, high) &&
					!Box3D.BodyOverlapsShapeAtPose(body, Transform3D.Identity, probe, target, 1),
					"Pose sweep or overlap ignored attachment categories");

			P3.BodySetMode(mover, P3.BodyMode.Kinematic);
			P3.BodyAddShape(mover, sphere);
			P3.BodySetSpace(mover, space);
			var source = Box3D.BodyGetShapeInstance(mover, 0);
			using var motion = new PhysicsTestMotionParameters3D { Motion = end, From = Transform3D.Identity, Margin = .08f };
			using var result = new PhysicsTestMotionResult3D();
			Require(Box3D.ObjectSetCollisionFilter(mover, new(4, 0)) &&
					Box3D.TrySetShapeCollisionFilter(source, new(4, high)) && P3.BodyTestMotion(mover, motion, result) &&
					result.GetColliderRid() == body && result.GetTravel().X > 60, "Moving attachment mask ignored");
			Require(Box3D.TryResetShapeCollisionFilter(source) && !P3.BodyTestMotion(mover, motion, result),
					"Motion mask reset failed");
			Require(Box3D.TrySetShapeDisabled(second, true) && Box3D.TrySetShapeDisabled(second, false),
					"Toggle filtered attachment");
			P3.BodySetSpace(body, default);
			P3.ShapeSetData(sphere, 6f);
			P3.BodySetSpace(body, space);
			P3.BodyRemoveShape(body, 0);
			P3.BodySetCollisionLayer(body, 8);
			Require(!Box3D.TrySetShapeCollisionFilter(first, new(1, 1)) && !Box3D.TryResetShapeCollisionFilter(first) &&
					!Box3D.TryGetShapeCollisionFilter(first, out _, out _) &&
					Box3D.SpaceIntersectRay(space, Vector3.Zero, end, out hit, high) && hit.ShapeIndex == 0 &&
					Box3D.TryGetShapeCollisionFilter(second, out filter, out custom) && custom && filter.GroupIndex == -9,
					"Stale handle or rebuilt attachment");
			Require(Box3D.TryResetShapeCollisionFilter(second) &&
					Box3D.TryGetShapeCollisionFilter(second, out filter, out custom) && !custom &&
					filter.CategoryBits == 8 && filter.MaskBits == 0 &&
					!Box3D.SpaceIntersectRay(space, Vector3.Zero, end, out _, high) &&
					Box3D.SpaceIntersectRay(space, Vector3.Zero, end, out _, 8), "Reset did not inherit current owner");
		}
		finally
		{
			P3.FreeRid(mover);
			P3.FreeRid(sensor);
			P3.FreeRid(body);
			P3.FreeRid(sphere);
			P3.FreeRid(space);
		}
	}
}
