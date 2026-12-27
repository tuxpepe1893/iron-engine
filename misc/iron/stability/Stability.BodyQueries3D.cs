using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task BodyQueries3D()
	{
		const ulong layer = 1UL << 51;
		const ulong material = 0xFEDCBA9876543210UL;
		var space = Space();
		var sphere = Sphere();
		var body = Body(space, sphere);
		P3.BodyAddShape(body, sphere, new Transform3D(Basis.Identity, Vector3.Up * 2));
		P3.BodyAttachObjectInstanceId(body, GetInstanceId());
		var near = Box3D.BodyGetShapeInstance(body, 1);
		Require(Box3D.ObjectSetCollisionFilter(body, new(layer, 0)) &&
			Box3D.TrySetShapeSurfaceMaterial(near, new(1, UserMaterialId: material)), "Body query setup");
		P3.SpaceSetActive(space, true);
		await Frames(2);

		// Rotate the offset sphere to x=8. Neither native sphere is actually near the ray.
		var pose = new Transform3D(new Basis(Vector3.Back, Mathf.Pi / 2), new Vector3(10, 20, 3));
		var start = new Transform3D(Basis.Identity, new Vector3(3, 20, 3));
		var from = start.Origin;
		var motion = Vector3.Right * 12;
		var to = from + motion;
		Require(Box3D.BodyTryCastRayAtPose(body, pose, from, to, out var ray, layer) &&
			ray.Shape == near && ray.ShapeIndex == 1 && ray.MaterialId == material && ray.ColliderId == GetInstanceId() &&
			Mathf.Abs(ray.Fraction - 1f / 3) < .001f && ray.Position.DistanceTo(new(7, 20, 3)) < .001f &&
			ray.Normal.X < -.99f, "Rotated body ray or attachment identity");
		Require(!Box3D.BodyTryCastRayAtPose(body, pose, from, to, out _, 1) &&
			!Box3D.BodyTryCastRayAtPose(body, pose, from, to, out _, layer, .25f) &&
			!Box3D.BodyTryCastRayAtPose(body, pose, from, from, out _) &&
			!Box3D.BodyTryCastRayAtPose(body, pose.Scaled(Vector3.One * 2), from, to, out _), "Ray validation");

		using var probe = new SphereShape3D { Radius = .5f };
		Require(Box3D.BodyTryCastShapeAtPose(body, pose, probe, start, motion, out var sweep, layer) &&
			sweep.Shape == near && sweep.MaterialId == material && sweep.Normal.X < -.99f &&
			Mathf.Abs(sweep.Fraction - 3.5f / 12) < .005f, "Shape sweep at offset pose");
		var gap = new Transform3D(Basis.Identity, new Vector3(6.4f, 20, 3));
		Require(!Box3D.BodyOverlapsShapeAtPose(body, pose, probe, gap, layer) &&
			Box3D.BodyOverlapsShapeAtPose(body, pose, probe, gap, layer, .2f) &&
			!Box3D.BodyOverlapsShapeAtPose(body, pose, probe, gap, 1, .2f), "Margin or 64-bit mask");
		using var plane = new WorldBoundaryShape3D();
		Require(!Box3D.BodyTryCastShapeAtPose(body, pose, probe, start, motion, out _, layer, maxFraction: .25f, canEncroach: true) &&
			!Box3D.BodyTryCastShapeAtPose(body, pose, plane, start, motion, out _) &&
			!Box3D.BodyOverlapsShapeAtPose(body, pose, probe, pose, margin: float.NaN), "Invalid shape cast or overlap");
		Require(P3.BodyGetState(body, P3.BodyState.Transform).AsTransform3D().IsEqualApprox(Transform3D.Identity) &&
			!Box3D.BodyTryCastRayAtPose(body, Transform3D.Identity, from, to, out _), "Query moved target");
		P3.BodyRemoveShape(body, 0);
		Require(Box3D.BodyTryCastRayAtPose(body, pose, from, to, out ray, layer) &&
			ray.Shape == near && ray.ShapeIndex == 0, "Shifted attachment index");
		P3.BodySetSpace(body, default);
		Require(!Box3D.BodyTryCastRayAtPose(body, pose, from, to, out _) &&
			!Box3D.BodyOverlapsShapeAtPose(body, pose, probe, pose), "Detached target");
	}
}
