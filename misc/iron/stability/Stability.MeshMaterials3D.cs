using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task MeshMaterials3D()
	{
		const ulong ice = 0xFEDCBA9876543210UL;
		using var world = new World3D();
		var space = world.Space;
		var mesh = Own(P3.ConcavePolygonShapeCreate());
		var faces = new Vector3[] {
			new(-5, 0, -2), new(-1, 0, -2), new(-3, 0, 2),
			new(1, 0, -2), new(5, 0, -2), new(3, 0, 2)
		};
		void SetFaces(Vector3[] points)
		{
			using var data = new Godot.Collections.Dictionary { ["faces"] = points, ["backface_collision"] = true };
			P3.ShapeSetData(mesh, data);
		}
		SetFaces(faces);
		var floor = Body(space, mesh);
		var offset = Vector3.Back * 8;
		P3.BodyAddShape(floor, mesh, new Transform3D(Basis.Identity, offset));
		var plain = Box3D.BodyGetShapeInstance(floor, 0);
		var target = Box3D.BodyGetShapeInstance(floor, 1);
		var left = offset + Vector3.Left * 3;
		var right = offset + Vector3.Right * 3;
		var iceSurface = new Box3DSurfaceMaterial(.08f, UserMaterialId: ice);
		Require(Box3D.TrySetMeshMaterialSlots(target, new byte[] { 0, 2 }) &&
			!Box3D.TrySetMeshMaterialSlots(target, new byte[] { 1 }) &&
			!Box3D.TrySetMeshMaterial(target, 3, iceSurface) &&
			Box3D.TrySetMeshMaterial(target, 2, iceSurface) &&
			Box3D.TrySetShapeSurfaceMaterial(target, new(1, UserMaterialId: 9)) &&
			Box3D.TryGetMeshMaterial(target, 2, out var state) && state.Live && state.Overridden &&
			state.Material == iceSurface && Box3D.TryGetMeshMaterialSlots(target, out var slots) &&
			slots.Length == 2 && slots[1] == 2, "Mesh slot validation and native palette");
		P3.SpaceSetActive(space, true);
		await Frames(2);

		void Check(Box3DShapeInstance shape, Vector3 point, int slot, ulong material)
		{
			foreach (var direction in new[] { Vector3.Up, Vector3.Down })
			{
				Require(Box3D.TryCastShapeRay(shape, point + direction, point - direction, out var hit) &&
					hit.MaterialIndex == slot && hit.MaterialId == material, $"Mesh face at {point} expected slot {slot} from {direction}");
			}
			var ray = world.Trace.Ray(point + Vector3.Up, point + Vector3.Down).Run();
			var sweep = world.Trace.Sphere(.15f, point + Vector3.Up, point + Vector3.Down).Run();
			Require(ray.Hit && sweep.Hit && ray.MaterialId == material && sweep.MaterialId == material,
				$"Trace at {point} expected {material}, got ray {ray.MaterialId} and sweep {sweep.MaterialId}");
			var rays = Box3D.SpaceIntersectRayAll(space, point + Vector3.Up, point + Vector3.Down);
			Require(rays.Length == 1 && rays[0].ShapeGeneration == shape.Generation && rays[0].MaterialId == material,
				"World ray lost triangle material");
		}

		Check(plain, Vector3.Right * 3, 0, 0);
		Check(target, left, 0, 9);
		Check(target, right, 2, ice);
		using var probe = new SphereShape3D { Radius = .15f };
		var hits = Box3D.SpaceCastShapeAll(space, probe, new Transform3D(Basis.Identity, right + Vector3.Up), Vector3.Down * 2);
		Require(hits.Length == 1 && hits[0].MaterialId == ice, "World sweep lost triangle material");
		P3.BodyRemoveShape(floor, 0);
		Require(!Box3D.TrySetMeshMaterialSlots(plain, new byte[] { 0, 1 }) &&
			Box3D.TrySetShapeDisabled(target, true) && Box3D.TryGetMeshMaterial(target, 2, out state) &&
			!state.Live && state.Material == iceSurface && Box3D.TrySetShapeDisabled(target, false), "Mesh slot lifetime");
		P3.BodySetSpace(floor, default);
		P3.BodySetSpace(floor, space);
		SetFaces(faces);
		Check(target, right, 2, ice);
		var ball = Body(space, Sphere(.35f), right + Vector3.Up * .38f);
		P3.BodySetMode(ball, P3.BodyMode.Rigid);
		await Frames(24);
		var manifolds = Box3D.ShapeGetContactManifolds(target);
		Require(manifolds.Length > 0 && manifolds[0].Points.Length > 0 &&
			(manifolds[0].ShapeA == target ? manifolds[0].Points[0].MaterialIdA : manifolds[0].Points[0].MaterialIdB) == ice,
			"Mesh contact point lost triangle material");
		Release(ball);
		Require(Box3D.TryClearMeshMaterial(target, 2) &&
			Box3D.TrySetShapeSurfaceMaterial(target, new(.5f, UserMaterialId: 11)) &&
			Box3D.TryGetMeshMaterial(target, 2, out state) && !state.Overridden && state.Material.UserMaterialId == 11,
			"Mesh slot inheritance");
		Check(target, right, 2, 11);
		SetFaces(faces[..3]);
		Require(Box3D.TryGetMeshMaterialSlots(target, out slots) && slots.Length == 0 &&
			!Box3D.TryGetMeshMaterial(target, 2, out _), "Stale slot map after face count change");

		var grid = Own(P3.HeightmapShapeCreate());
		using var data = new Godot.Collections.Dictionary {
			["width"] = 3, ["depth"] = 2, ["heights"] = new[] { float.NaN, 0f, 0f, 0f, 0f, 0f }
		};
		P3.ShapeSetData(grid, data);
		var origin = Vector3.Right * 20;
		var terrain = Body(space, grid, origin);
		var ground = Box3D.BodyGetShapeInstance(terrain, 0);
		Require(Box3D.TrySetMeshMaterialSlots(ground, new byte[] { 1, 0, 2, 3 }) &&
			Box3D.TrySetMeshMaterial(ground, 2, iceSurface) &&
			Box3D.TrySetMeshMaterial(ground, 3, new(1, UserMaterialId: 33)), "Heightmap palette");
		Check(ground, origin + new Vector3(.2f, 0, -.3f), 2, ice);
		Check(ground, origin + new Vector3(.8f, 0, .3f), 3, 33);
		Require(Box3D.TrySetMeshMaterialSlots(ground, []) && !Box3D.TryGetMeshMaterial(ground, 2, out _), "Clear heightmap mapping");
		Check(ground, origin + new Vector3(.2f, 0, -.3f), 0, 0);
	}
}
