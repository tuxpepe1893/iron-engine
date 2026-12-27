using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task BodyQueries2D()
	{
		const ulong layer = 1UL << 51;
		const ulong material = 0xFEDCBA9876543210UL;
		var space = P2.SpaceCreate();
		var circle = P2.CircleShapeCreate();
		var body = P2.BodyCreate();
		try
		{
			P2.ShapeSetData(circle, 30f);
			P2.BodySetMode(body, P2.BodyMode.Static);
			P2.BodyAddShape(body, circle);
			P2.BodyAddShape(body, circle, new Transform2D(0, Vector2.Down * 60));
			P2.BodyAttachObjectInstanceId(body, GetInstanceId());
			P2.BodySetSpace(body, space);
			var near = Box2D.BodyGetShapeInstance(body, 1);
			Require(Box2D.ObjectSetCollisionFilter(body, new(layer, 0)) &&
					Box2D.TrySetShapeMaterial(near, new(1, 0, MaterialId: material)), "Body query setup");
			P2.SpaceSetActive(space, true);
			await Frames(2);

			// Rotate the local offset to the left. The live body remains at the origin.
			var pose = new Transform2D(Mathf.Pi / 2, new Vector2(300, 600));
			var start = new Transform2D(0, new Vector2(90, 600));
			var from = start.Origin;
			var motion = Vector2.Right * 360;
			var to = from + motion;
			Require(Box2D.BodyTryCastRayAtPose(body, pose, from, to, out var ray, layer) &&
					ray.Shape == near && ray.ShapeIndex == 1 && ray.MaterialId == material && ray.ColliderId == GetInstanceId() &&
					Mathf.Abs(ray.Fraction - 1f / 3) < .001f && ray.Position.DistanceTo(new(210, 600)) < .01f &&
					ray.Normal.X < -.99f, "Rotated body ray or attachment identity");
			Require(!Box2D.BodyTryCastRayAtPose(body, pose, from, to, out _, 1) &&
					!Box2D.BodyTryCastRayAtPose(body, pose, from, to, out _, layer, .25f) &&
					!Box2D.BodyTryCastRayAtPose(body, pose, from, from, out _) &&
					!Box2D.BodyTryCastRayAtPose(body, pose.Scaled(Vector2.One * 2), from, to, out _), "Ray validation");

			using var probe = new CircleShape2D { Radius = 15 };
			Require(Box2D.BodyTryCastShapeAtPose(body, pose, probe, start, motion, out var sweep, layer) &&
					sweep.Shape == near && sweep.MaterialId == material && sweep.Normal.X < -.99f &&
					Mathf.Abs(sweep.Fraction - 105f / 360) < .006f, "Shape sweep at offset pose");
			var gap = new Transform2D(0, new Vector2(192, 600));
			Require(!Box2D.BodyOverlapsShapeAtPose(body, pose, probe, gap, layer) &&
					Box2D.BodyOverlapsShapeAtPose(body, pose, probe, gap, layer, 6) &&
					!Box2D.BodyOverlapsShapeAtPose(body, pose, probe, gap, 1, 6), "Margin or 64-bit mask");
			using var boundary = new WorldBoundaryShape2D();
			Require(!Box2D.BodyTryCastShapeAtPose(body, pose, probe, start, motion, out _, layer, maxFraction: .25f, canEncroach: true) &&
					!Box2D.BodyTryCastShapeAtPose(body, pose, boundary, start, motion, out _) &&
					!Box2D.BodyOverlapsShapeAtPose(body, pose, probe, pose, margin: float.NaN), "Invalid cast or overlap");
			Require(P2.BodyGetState(body, P2.BodyState.Transform).AsTransform2D().IsEqualApprox(Transform2D.Identity) &&
					!Box2D.BodyTryCastRayAtPose(body, Transform2D.Identity, from, to, out _), "Query moved target");
			P2.BodyRemoveShape(body, 0);
			Require(Box2D.BodyTryCastRayAtPose(body, pose, from, to, out ray, layer) &&
					ray.Shape == near && ray.ShapeIndex == 0, "Shifted attachment index");
			P2.BodySetShapeDisabled(body, 0, true);
			Require(!Box2D.BodyTryCastRayAtPose(body, pose, from, to, out _), "Disabled attachment");
			P2.BodySetShapeDisabled(body, 0, false);
			P2.BodySetSpace(body, default);
			Require(!Box2D.BodyTryCastRayAtPose(body, pose, from, to, out _) &&
					!Box2D.BodyOverlapsShapeAtPose(body, pose, probe, pose), "Detached target");
		}
		finally
		{
			P2.FreeRid(body);
			P2.FreeRid(circle);
			P2.FreeRid(space);
		}
	}
}
