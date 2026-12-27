using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task HeightmapFaces3D()
	{
		var space = Space();
		var shape = Own(P3.HeightmapShapeCreate());
		void SetGrid(float first, float rest)
		{
			using var data = new Godot.Collections.Dictionary {
				["width"] = 3, ["depth"] = 2, ["heights"] = new[] { first, rest, rest, rest, rest, rest }
			};
			P3.ShapeSetData(shape, data);
		}
		SetGrid(float.NaN, 0);
		var terrain = Body(space, shape);
		var pose = new Transform3D(new Basis(Vector3.Right, .4f).Scaled(new Vector3(2, 1, 3)), Vector3.Right * 6);
		P3.BodyAddShape(terrain, shape, pose);
		P3.SpaceSetActive(space, true);
		await Frames(2);
		var direct = P3.SpaceGetDirectState(space);
		var hole = new Vector3(-.8f, 0, -.3f);
		var first = new Vector3(.2f, 0, -.3f);
		var second = new Vector3(.8f, 0, .3f);
		var probe = Sphere(.1f);
		void Check(Transform3D transform, Vector3 local, bool solid)
		{
			var point = transform * local;
			var normal = (transform.Basis.Inverse().Transposed() * Vector3.Up).Normalized();
			foreach (bool below in new[] { false, true })
			{
				var axis = below ? -normal : normal;
				using var ray = PhysicsRayQueryParameters3D.Create(point + axis, point - axis);
				ray.HitBackFaces = true;
				using var hit = direct.IntersectRay(ray);
				Require(solid ? hit.Count > 0 && hit["rid"].AsRid() == terrain && hit["face_index"].AsInt32() == -1 &&
					hit["position"].AsVector3().DistanceTo(point) < .001f && hit["normal"].AsVector3().Dot(axis) > .99f :
					hit.Count == 0, $"Heightmap ray at {point} below={below} solid={solid}");
				ray.HitBackFaces = false;
				using var front = direct.IntersectRay(ray);
				Require((front.Count > 0) == (solid && !below), "Heightmap front-only ray");
				using var query = new PhysicsShapeQueryParameters3D {
					ShapeRid = probe, Transform = new Transform3D(Basis.Identity, point + axis * .05f)
				};
				Require((direct.CollideShape(query).Count >= 2) == solid, "Heightmap contact disagreed with ray");
			}
		}
		foreach (var transform in new[] { Transform3D.Identity, pose })
		{
			Check(transform, hole, false);
			Check(transform, first, true);
			Check(transform, second, true);
		}
		SetGrid(float.NaN, float.NaN);
		Check(pose, second, false);
		SetGrid(.25f, .25f);
		Check(Transform3D.Identity, hole + Vector3.Up * .25f, true);
		Check(pose, hole + Vector3.Up * .25f, true);
	}
}
