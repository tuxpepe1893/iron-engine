using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task ContactEvents3D()
	{
		const ulong material = 0xFEED0000ABCDEF12UL;
		var space = Space();
		var sphere = Sphere();
		var support = Body(space, sphere);
		var other = Body(space, sphere, Vector3.Right * 10);
		var start = new Transform3D(Basis.Identity, Vector3.Up * 1.998f);
		var ball = Body(space, sphere, start.Origin);
		P3.BodySetMode(ball, P3.BodyMode.Rigid);
		P3.BodySetParam(ball, P3.BodyParameter.GravityScale, 0f);
		P3.BodyAttachObjectInstanceId(ball, GetInstanceId());
		var original = Box3D.BodyGetShapeInstance(ball, 0);
		Require(Box3D.TrySetShapeSurfaceMaterial(original, new(1, UserMaterialId: material)), "contact surface");
		Require(Box3D.SpaceGetContactEvents(space).Length == 0 && Box3D.SpaceGetTouchingPairs(space).Length == 0,
				"unstepped space reported contact");
		P3.SpaceSetActive(space, true);

		async Task<Box3DContactEvent[]> NextEvents()
		{
			for (int i = 0; i < 6; ++i)
			{
				await Frames(1);
				var changes = Box3D.SpaceGetContactEvents(space, ball);
				if (changes.Length > 0) return changes;
			}
			return [];
		}

		var first = await NextEvents();
		Require(first.Length == 1 && first[0].Began, "missing begin without hit or reported contact events");
		var pair = first[0].Pair;
		bool ballFirst = pair.ShapeA == original;
		Require(pair.Space == space && pair.ContactId != 0 && pair.BeginStep == first[0].Step &&
				(ballFirst || pair.ShapeB == original) && (ballFirst ? pair.InstanceIdA : pair.InstanceIdB) == GetInstanceId() &&
				(ballFirst ? pair.MaterialIdA : pair.MaterialIdB) == material, "begin lost shape, instance or material");
		var repeated = Box3D.SpaceGetContactEvents(space, support);
		var manifolds = Box3D.BodyGetContactManifolds(ball);
		Require(repeated.Length == 1 && repeated[0] == first[0] && manifolds.Length == 1 &&
				manifolds[0].ContactId == pair.ContactId && Box3D.SpaceGetContactEvents(space, other).Length == 0 &&
				Box3D.SpaceGetTouchingPairs(space, other).Length == 0, "event filters, repeat reads or contact ID mismatch");
		await Frames(1);
		var active = Box3D.SpaceGetTouchingPairs(space);
		Require(active.Length == 1 && active[0] == pair && Box3D.SpaceGetContactEvents(space).Length == 0,
				"steady contact emitted a duplicate transition");

		// Reuse the slot before stepping. The end must still refer to the first attachment.
		P3.BodyRemoveShape(ball, 0);
		P3.BodySetState(ball, P3.BodyState.Transform, start);
		P3.BodySetState(ball, P3.BodyState.LinearVelocity, Vector3.Zero);
		P3.BodyAddShape(ball, sphere);
		var replacement = Box3D.BodyGetShapeInstance(ball, 0);
		var changes = await NextEvents();
		Require(changes.Length == 2 && !changes[0].Began && changes[0].Pair == pair && changes[1].Began &&
				changes[1].Step == changes[0].Step && changes[1].Step > first[0].Step &&
				changes[1].Pair.ContactId != pair.ContactId && replacement != original &&
				(changes[1].Pair.ShapeA == replacement || changes[1].Pair.ShapeB == replacement), "replacement aliased old contact");
		Release(ball);
		var ended = await NextEvents();
		Require(ended.Length == 1 && !ended[0].Began && ended[0].Pair == changes[1].Pair &&
				Box3D.SpaceGetTouchingPairs(space).Length == 0, "released body lost its final exit");
		await Frames(1);
		Require(Box3D.SpaceGetContactEvents(space).Length == 0 && Box3D.SpaceGetContactEvents(default).Length == 0 &&
				Box3D.SpaceGetTouchingPairs(default).Length == 0, "stale events or invalid space");
	}
}
