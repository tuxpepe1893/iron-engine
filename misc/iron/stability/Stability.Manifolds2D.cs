using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task Manifolds2D()
	{
		var space = P2.SpaceCreate();
		var floor = P2.BodyCreate();
		var segments = P2.ConcavePolygonShapeCreate();
		var box = P2.RectangleShapeCreate();
		var crates = new[] { P2.BodyCreate(), P2.BodyCreate() };
		const ulong material = 0xFEED0000ABCDEF12UL;
		try
		{
			P2.SpaceSetActive(space, true);
			P2.AreaSetParam(space, P2.AreaParameter.Gravity, 980f);
			P2.AreaSetParam(space, P2.AreaParameter.GravityVector, Vector2.Down);
			Box2D.SpaceEnableSleeping(space, false);
			P2.ShapeSetData(segments, new Vector2[] { new(-300, 0), new(-50, 0), new(50, 0), new(300, 0) });
			P2.BodySetMode(floor, P2.BodyMode.Static);
			P2.BodyAddShape(floor, segments, new Transform2D(0, Vector2.Down * 400));
			P2.BodyAddShape(floor, segments);
			var distant = Box2D.BodyGetShapeInstance(floor, 0);
			var ground = Box2D.BodyGetShapeInstance(floor, 1);
			Require(Box2D.TrySetShapeMaterial(ground, new(0.5f, 0, MaterialId: material)), "Contact material");
			P2.BodySetSpace(floor, space);
			P2.ShapeSetData(box, Vector2.One * 10);
			for (int i = 0; i < crates.Length; ++i)
			{
				var crate = crates[i];
				P2.BodySetMode(crate, P2.BodyMode.RigidLinear);
				P2.BodySetState(crate, P2.BodyState.Transform, new Transform2D(0, new Vector2(i == 0 ? -150 : 150, -12)));
				P2.BodyAddShape(crate, box);
				P2.BodySetSpace(crate, space);
			}

			await Frames(18);
			var contacts = Box2D.ShapeGetContactManifolds(ground);
			Require(contacts.Length == 2 && contacts[0].ContactId != contacts[1].ContactId &&
				Box2D.BodyGetContactManifolds(floor).Length == 2 &&
				Box2D.ShapeGetContactManifolds(distant).Length == 0 &&
				Box2D.ShapeGetContactManifolds(ground, 1).Length == 1 &&
				Box2D.BodyGetContactManifolds(floor, 0).Length == 0 &&
				Box2D.BodyGetContactManifolds(floor, 4097).Length == 0, "Compound contact filtering");
			await Frames(1);
			foreach (var contact in contacts)
			{
				bool floorFirst = contact.ShapeA == ground;
				var crate = floorFirst ? contact.ShapeB : contact.ShapeA;
				Require((floorFirst || contact.ShapeB == ground) &&
					(floorFirst ? contact.MaterialIdA : contact.MaterialIdB) == material &&
					(floorFirst ? -contact.Normal.Y : contact.Normal.Y) > 0.99f, "Oriented manifold identity");
				var current = Box2D.BodyGetContactManifolds(crate.Body);
				Require(current.Length == 1 && current[0].ContactId == contact.ContactId &&
					current[0].Normal.IsEqualApprox(contact.Normal) && current[0].Points.Length is 1 or 2, "Stable contact ID");
				float impulse = 0;
				bool persisted = false;
				foreach (var point in current[0].Points)
				{
					Require(Mathf.Abs(Mathf.Abs(point.AnchorA.X) - 150) < 12 && Mathf.Abs(point.AnchorB.Y) < 3 &&
						Mathf.Abs(point.Separation) < 3, "Contact anchors and separation in pixels");
					impulse += point.TotalNormalImpulse;
					foreach (var previous in contact.Points)
						persisted |= point.Persisted && previous.Id == point.Id;
				}
				Require(impulse > 0 && persisted, "Resting contact persistence and support impulse");
			}

			P2.BodyRemoveShape(floor, 1);
			Require(Box2D.ShapeGetContactManifolds(ground).Length == 0 &&
				Box2D.BodyGetContactManifolds(floor).Length == 0, "Removed attachment returned stale contacts");
		}
		finally
		{
			foreach (var crate in crates) P2.FreeRid(crate);
			P2.FreeRid(floor);
			P2.FreeRid(box);
			P2.FreeRid(segments);
			P2.FreeRid(space);
		}
	}
}
