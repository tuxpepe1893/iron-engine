using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task StaticOverlaps3D()
	{
		const ulong layer = 1UL << 58;
		var space = Space();
		var sphere = Sphere();
		var center = new Vector3(5, 3, 1);
		var body = Body(space, sphere, center + Vector3.Left * 6);
		P3.BodyAddShape(body, sphere, new Transform3D(Basis.Identity, Vector3.Right * 6));
		P3.BodyAttachObjectInstanceId(body, GetInstanceId());
		var instance = Box3D.BodyGetShapeInstance(body, 1);
		var moving = Body(space, sphere, center);
		P3.BodySetMode(moving, P3.BodyMode.Kinematic);
		var area = Own(P3.AreaCreate());
		P3.AreaAddShape(area, sphere);
		P3.AreaSetTransform(area, new Transform3D(Basis.Identity, center));
		P3.AreaSetSpace(area, space);
		foreach (var target in new[] { body, moving, area })
			Require(Box3D.ObjectSetCollisionFilter(target, new(layer, 0)), "Overlap layer");
		P3.SpaceSetActive(space, true);
		await Frames(2);

		using var probe = new SphereShape3D { Radius = .5f };
		var pose = new Transform3D(Basis.Identity, center);
		var bounds = new Aabb(center - Vector3.One * .25f, Vector3.One * .5f);
		var excluded = new Godot.Collections.Array<Rid> { body };
		void Check(Box3DQueryHit[] hits, string kind)
		{
			Require(hits.Length == 1 && hits[0].Collider == body && !hits[0].IsArea &&
				hits[0].ColliderId == GetInstanceId() && hits[0].ShapeIndex == 1 &&
				hits[0].ShapeGeneration == instance.Generation, $"Static {kind} attachment identity");
		}

		Require(Box3D.SpaceIntersectPoint(space, center, layer, collideWithAreas: true).Length == 3 &&
			Box3D.SpaceOverlapShape(space, probe, pose, layer, collideWithAreas: true).Length == 3,
			"Ordinary overlap skipped moving bodies or areas");
		Check(Box3D.SpaceIntersectStaticPoint(space, center, layer), "point");
		Check(Box3D.SpaceOverlapStaticShape(space, probe, pose, layer), "shape");
		Check(Box3D.SpaceOverlapStaticAabb(space, bounds, layer), "AABB");
		Require(Box3D.SpaceIntersectStaticPoint(space, center, layer, excluded).Length == 0 &&
			Box3D.SpaceOverlapStaticShape(space, probe, pose, layer, exclude: excluded).Length == 0 &&
			Box3D.SpaceOverlapStaticAabb(space, bounds, layer, excluded).Length == 0, "Static overlap exclusions");
		Require(Box3D.SpaceIntersectStaticPoint(space, center, 1).Length == 0 &&
			Box3D.SpaceOverlapStaticShape(space, probe, pose, 1).Length == 0 &&
			Box3D.SpaceOverlapStaticAabb(space, bounds, 1).Length == 0, "Static overlap mask");
		var wide = new Aabb(center - Vector3.One * 8, Vector3.One * 16);
		Require(Box3D.SpaceOverlapStaticAabb(space, wide, layer).Length == 2 &&
			Box3D.SpaceOverlapStaticAabb(space, wide, layer, maxResults: 1).Length == 1 &&
			Box3D.SpaceIntersectStaticPoint(space, center, layer, maxResults: 0).Length == 0, "Static overlap result caps");
		var offset = new Transform3D(Basis.Identity, center + Vector3.Up * 1.7f);
		Require(Box3D.SpaceOverlapStaticShape(space, probe, offset, layer).Length == 0, "Static overlap false positive");
		Check(Box3D.SpaceOverlapStaticShape(space, probe, offset, layer, margin: .3f), "margin");
		using var plane = new WorldBoundaryShape3D { Plane = new Plane(Vector3.Up, 0) };
		Require(Box3D.SpaceOverlapStaticShape(space, plane, pose, layer).Length == 2,
			"Boundary probe included moving candidates or skipped a static attachment");
		P3.BodySetMode(body, P3.BodyMode.Kinematic);
		await Frames(2);
		Require(Box3D.SpaceOverlapStaticAabb(space, wide, layer).Length == 0 &&
			Box3D.SpaceIntersectStaticPoint(space, center, layer).Length == 0 &&
			Box3D.SpaceOverlapStaticShape(space, probe, pose, layer).Length == 0, "Stale static tree entry");
	}
}
