using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task MeshFaces3D()
	{
		var space = Space();
		var mesh = Own(P3.ConcavePolygonShapeCreate());
		var faces = new Vector3[] {
			new(-2, 2, -2), new(0, 2, 2), new(2, 2, -2),
			new(-2, 0, -2), new(2, 0, -2), new(0, 0, 2)
		};
		void SetFaces(bool enabled)
		{
			using var data = new Godot.Collections.Dictionary { ["faces"] = faces, ["backface_collision"] = enabled };
			P3.ShapeSetData(mesh, data);
			using var stored = P3.ShapeGetData(mesh).AsGodotDictionary();
			Require(stored["backface_collision"].AsBool() == enabled &&
				stored["faces"].AsVector3Array().Length == faces.Length, "Mesh data round-trip");
		}
		SetFaces(false);
		var floor = Body(space, mesh);
		var offset = Vector3.Right * 8;
		P3.BodyAddShape(floor, mesh, new Transform3D(Basis.Identity, offset));
		P3.SpaceSetActive(space, true);
		await Frames(2);
		void Check(Vector3 origin, bool backFaces, int face, int shape)
		{
			using var query = PhysicsRayQueryParameters3D.Create(origin + Vector3.Down, origin + Vector3.Up * 4);
			query.HitBackFaces = backFaces;
			using var hit = P3.SpaceGetDirectState(space).IntersectRay(query);
			Require(hit.Count > 0 && hit["rid"].AsRid() == floor && hit["shape"].AsInt32() == shape &&
				hit["face_index"].AsInt32() == face && hit["normal"].AsVector3().Y < -.99f &&
				Mathf.Abs(hit["position"].AsVector3().Y - (face == 1 ? 0 : 2)) < .001f,
				$"Ray backFaces={backFaces} expected face {face} on attachment {shape}");
		}
		Check(Vector3.Zero, true, 0, 0);
		SetFaces(true);
		Check(Vector3.Zero, true, 1, 0);
		Check(Vector3.Zero, false, 0, 0);
		Check(offset, true, 1, 1);
		Check(offset, false, 0, 1);
		var ball = Body(space, Sphere(.25f), Vector3.Down);
		P3.BodySetMode(ball, P3.BodyMode.Rigid);
		P3.BodySetParam(ball, P3.BodyParameter.GravityScale, 0f);
		P3.BodySetState(ball, P3.BodyState.LinearVelocity, Vector3.Up * 5);
		await Frames(24);
		float y = P3.BodyGetState(ball, P3.BodyState.Transform).AsTransform3D().Origin.Y;
		Require(y > -.4f && y < -.2f, "Back face failed to stop a moving sphere");
		Release(ball);
		SetFaces(false);
		Check(offset, true, 0, 1);
	}
}
