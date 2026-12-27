using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task ShapeQueries3D()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		var center = Vector3.Right * 5;
		var sphere = Sphere();
		var body = Body(space, sphere, center);
		P3.BodyAddShape(body, sphere, new Transform3D(Basis.Identity, Vector3.Left * 3));
		var target = Box3D.BodyGetShapeInstance(body, 0);
		var other = Box3D.BodyGetShapeInstance(body, 1);
		Require(Box3D.TryGetShapeReference(body, 0, out var reference) && reference.Generation == target.Generation &&
				Box3D.TryGetShapeAabb(target, out var bounds) && bounds.HasPoint(center) && !bounds.HasPoint(Vector3.Zero), "shape bounds");
		Require(Box3D.TryCastShapeRay(target, Vector3.Zero, Vector3.Right * 10, out var hit) &&
				Mathf.Abs(hit.Fraction - .4f) < .001f && hit.Normal.X < -.99f &&
				hit.Position.DistanceTo(Vector3.Right * 4) < .001f, "direct ray hit nearer sibling");
		Require(!Box3D.TryCastShapeRay(target, center, center, out _) &&
				!Box3D.TryCastShapeRay(target, Vector3.Zero, Vector3.Up, out _), "invalid or missed ray");
		Require(Box3D.TryQueryShapePoint(target, center + Vector3.Up * .4f, out var inside) && inside.Inside &&
				inside.Distance == 0 && inside.ClosestPoint == center + Vector3.Up * .4f, "rounded interior witness");
		Require(Box3D.TryQueryShapePoint(target, center + Vector3.Up * 3, out var outside) && !outside.Inside &&
				Mathf.Abs(outside.Distance - 2) < .001f && outside.ClosestPoint.DistanceTo(center + Vector3.Up) < .001f,
				"external point witness");
		Require(Box3D.TrySetShapeDisabled(target, true) && !Box3D.TryGetShapeAabb(target, out _) &&
				!Box3D.TryQueryShapePoint(target, center, out _) && Box3D.TrySetShapeDisabled(target, false), "disabled query");

		var area = Own(P3.AreaCreate());
		P3.AreaAddShape(area, Sphere(1.1f));
		P3.AreaAddShape(area, sphere, new Transform3D(Basis.Identity, Vector3.Up * 8));
		P3.AreaSetTransform(area, new Transform3D(Basis.Identity, center));
		P3.AreaSetSpace(area, space);
		Require(Box3D.TryGetShapeReference(area, 0, out var sensor), "missing sensor");
		Require(Box3D.TryGetShapeReference(area, 1, out var distant), "missing second sensor");
		var mesh = Own(P3.ConcavePolygonShapeCreate());
		P3.ShapeSetData(mesh, new Godot.Collections.Dictionary { ["faces"] = new Vector3[] {
			new(-2, 0, -2), new(2, 0, -2), new(0, 0, 2) }, ["backface_collision"] = false });
		var floor = Body(space, mesh, center + Vector3.Down * .5f);
		var triangle = Box3D.BodyGetShapeInstance(floor, 0);
		Require(Box3D.TryQueryShapePoint(triangle, center + Vector3.Up, out var plane) && !plane.Inside &&
				Mathf.Abs(plane.Distance - 1.5f) < .001f, "transformed concave nearest point");
		await Frames();
		var visitors = Box3D.AreaGetShapeOverlaps(sensor);
		Require(visitors.Length == 2 && System.Array.Exists(visitors, v => !v.IsArea && v.Visitor == target && v.ShapeIndex == 0) &&
				System.Array.Exists(visitors, v => v.Visitor == triangle), "sensor omitted native or mesh visitor");
		Require(Box3D.AreaGetShapeOverlaps(distant).Length == 0 && Box3D.AreaGetShapeOverlaps(sensor, 1).Length == 1 &&
				Box3D.AreaGetShapeOverlaps(target).Length == 0, "sensor identity or result cap");
		P3.BodyRemoveShape(body, 0);
		Require(!Box3D.TryCastShapeRay(target, Vector3.Zero, center, out _) && Box3D.TryGetShapeAabb(other, out _) &&
				Box3D.AreaGetShapeOverlaps(sensor).Length == 1, "stale native visitor or shifted shape handle");
		P3.BodySetSpace(floor, default);
		Require(Box3D.AreaGetShapeOverlaps(sensor).Length == 0, "detached mesh visitor");
		P3.AreaRemoveShape(area, 0);
		Require(!Box3D.TryGetShapeAabb(sensor, out _) && Box3D.TryGetShapeAabb(distant, out _), "stale area attachment");

		// A singular local transform suppresses the native plane until the transform is repaired.
		var boundary = Own(P3.WorldBoundaryShapeCreate());
		P3.ShapeSetData(boundary, new Plane(Vector3.Up, 0));
		var ground = Own(P3.BodyCreate());
		P3.BodySetMode(ground, P3.BodyMode.Static);
		P3.BodySetSpace(ground, space);
		var singular = new Transform3D(new Basis(Vector3.Right, Vector3.Zero, Vector3.Back), Vector3.Zero);
		P3.BodyAddShape(ground, boundary, singular);
		var attachment = Box3D.BodyGetShapeInstance(ground, 0);
		var surface = new Box3DSurfaceMaterial(.7f, UserMaterialId: 23);
		Require(Box3D.TrySetShapeSurfaceMaterial(attachment, surface) &&
				Box3D.TryGetShapeSurfaceMaterial(attachment, out var cached) && !cached.Live &&
				!Box3D.TryQueryShapePoint(attachment, Vector3.Up, out _), "invalid boundary unexpectedly live");
		Require(Box3D.TrySetShapeTransform(attachment, Transform3D.Identity) &&
				Box3D.TryGetShapeSurfaceMaterial(attachment, out var restored) &&
				restored == new Box3DSurfaceState(surface, true, true) &&
				Box3D.TryQueryShapePoint(attachment, Vector3.Up, out var recovered) &&
				recovered.ClosestPoint.IsEqualApprox(Vector3.Zero), "transform repair lost boundary or material");
	}
}
