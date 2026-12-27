using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task Manifolds3D()
	{
		const ulong material = 0xFEED0000ABCDEF12UL;
		var space = Space();
		P3.SpaceSetActive(space, true);
		Box3D.SpaceEnableSleeping(space, false);
		var slab = Own(P3.BoxShapeCreate());
		P3.ShapeSetData(slab, new Vector3(5, .5f, 2));
		var floor = Body(space, slab, Vector3.Down * .5f);
		P3.BodyAddShape(floor, slab, new Transform3D(Basis.Identity, Vector3.Down * 10));
		var ground = Box3D.BodyGetShapeInstance(floor, 0);
		var distant = Box3D.BodyGetShapeInstance(floor, 1);
		Require(Box3D.TrySetShapeSurfaceMaterial(ground, new(1, UserMaterialId: material)), "floor surface");
		var cube = Own(P3.BoxShapeCreate());
		P3.ShapeSetData(cube, Vector3.One * .5f);
		foreach (float x in new[] { -2f, 2f })
		{
			var crate = Body(space, cube, new Vector3(x, .55f, 0));
			P3.BodySetMode(crate, P3.BodyMode.RigidLinear);
		}
		P3.BodySetMaxContactsReported(floor, 0);
		Box3D.BodySetContactsReportedDepthThreshold(floor, 1f);

		// Both sloping triangles share one mesh attachment and one contact ID.
		var mesh = Own(P3.ConcavePolygonShapeCreate());
		P3.ShapeSetData(mesh, new Godot.Collections.Dictionary { ["faces"] = new Vector3[] {
			new(0, 0, -4), new(4, 4, 0), new(0, 0, 4),
			new(0, 0, -4), new(0, 0, 4), new(-4, 4, 0) }, ["backface_collision"] = false });
		var wedge = Body(space, mesh, Vector3.Right * 20);
		var orb = Body(space, Sphere(.5f), new Vector3(20, .71f, 0));
		P3.BodySetMode(orb, P3.BodyMode.Rigid);
		await Frames(24);

		var contacts = Box3D.ShapeGetContactManifolds(ground);
		Require(contacts.Length == 2 && contacts[0].ContactId != contacts[1].ContactId &&
				Box3D.BodyGetContactManifolds(floor).Length == 2 && Box3D.ShapeGetContactManifolds(distant).Length == 0 &&
				Box3D.ShapeGetContactManifolds(ground, 1).Length == 1 && Box3D.BodyGetContactManifolds(floor, 0).Length == 0 &&
				Box3D.BodyGetContactManifolds(floor, 4097).Length == 0, "contact filters and manifold limits");
		var slopes = Box3D.BodyGetContactManifolds(wedge);
		Require(slopes.Length == 2 && slopes[0].ContactId == slopes[1].ContactId &&
				slopes[0].ManifoldIndex != slopes[1].ManifoldIndex && slopes[0].Normal.X * slopes[1].Normal.X < -.4f &&
				slopes[0].Points[0].TriangleIndex >= 0 && slopes[1].Points[0].TriangleIndex >= 0 &&
				slopes[0].Points[0].TriangleIndex != slopes[1].Points[0].TriangleIndex &&
				Box3D.BodyGetContactManifolds(orb, 1).Length == 1, "mesh manifold grouping and triangle indices");

		await Frames(1);
		foreach (var contact in contacts)
		{
			bool floorFirst = contact.ShapeA == ground;
			var crate = floorFirst ? contact.ShapeB : contact.ShapeA;
			Require(contact.Space == space && (floorFirst || contact.ShapeB == ground) &&
					(floorFirst ? contact.MaterialIdA : contact.MaterialIdB) == material &&
					(floorFirst ? contact.Normal.Y : -contact.Normal.Y) > .99f, "oriented contact identity");
			var current = Box3D.BodyGetContactManifolds(crate.Body);
			Require(current.Length == 1 && current[0].ContactId == contact.ContactId &&
					current[0].Normal.IsEqualApprox(contact.Normal) && current[0].Points.Length == 4, "four-point resting manifold");
			float support = 0;
			bool persisted = false;
			foreach (var point in current[0].Points)
			{
				Require(Mathf.Abs(point.AnchorA.Y) < .03f && Mathf.Abs(point.AnchorB.Y) < .03f &&
						Mathf.Abs(point.Separation) < .03f && point.TriangleIndex == -1, "contact anchors and separation");
				support += point.TotalNormalImpulse;
				foreach (var old in contact.Points)
					persisted |= point.Persisted && point.Id == old.Id;
			}
			Require(support > 0 && persisted, "support impulse and point persistence");
		}
		P3.BodyRemoveShape(floor, 0);
		Require(Box3D.ShapeGetContactManifolds(ground).Length == 0 && Box3D.BodyGetContactManifolds(floor).Length == 0 &&
				contacts[0].Points.Length == 4, "removed shape invalidated previous snapshot or returned stale contact");
		Require(Box3D.TrySetShapeDisabled(Box3D.BodyGetShapeInstance(wedge, 0), true) &&
				Box3D.BodyGetContactManifolds(orb).Length == 0, "disabled mesh retained contacts");
	}
}
