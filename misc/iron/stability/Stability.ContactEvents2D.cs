using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task ContactEvents2D()
	{
		const ulong material = 0xFEED0000ABCDEF12UL;
		var space = P2.SpaceCreate();
		var circle = P2.CircleShapeCreate();
		var support = P2.BodyCreate();
		var other = P2.BodyCreate();
		var ball = P2.BodyCreate();
		var sensor = P2.AreaCreate();
		bool released = false;
		var start = new Transform2D(0, Vector2.Up * 199.8f);
		try
		{
			P2.ShapeSetData(circle, 100f);
			P2.BodySetMode(support, P2.BodyMode.Static);
			P2.BodyAddShape(support, circle);
			P2.BodySetSpace(support, space);
			P2.BodySetMode(other, P2.BodyMode.Static);
			P2.BodySetState(other, P2.BodyState.Transform, new Transform2D(0, Vector2.Right * 1000));
			P2.BodyAddShape(other, circle);
			P2.BodySetSpace(other, space);
			P2.AreaAddShape(sensor, circle);
			P2.AreaSetSpace(sensor, space);
			P2.BodySetMode(ball, P2.BodyMode.Rigid);
			P2.BodySetState(ball, P2.BodyState.Transform, start);
			P2.BodyAddShape(ball, circle);
			P2.BodySetSpace(ball, space);
			P2.BodySetParam(ball, P2.BodyParameter.GravityScale, 0f);
			P2.BodyAttachObjectInstanceId(ball, GetInstanceId());
			var original = Box2D.BodyGetShapeInstance(ball, 0);
			Require(Box2D.TrySetShapeMaterial(original, new(1, 0, MaterialId: material)), "contact surface");
			Require(Box2D.SpaceGetContactEvents(space).Length == 0 && Box2D.SpaceGetTouchingPairs(space).Length == 0,
					"unstepped space reported contact");
			P2.SpaceSetActive(space, true);

			async Task<Box2DContactEvent[]> NextEvents()
			{
				for (int i = 0; i < 6; ++i)
				{
					await Frames(1);
					var changes = Box2D.SpaceGetContactEvents(space, ball);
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
			var repeated = Box2D.SpaceGetContactEvents(space, support);
			var manifolds = Box2D.BodyGetContactManifolds(ball);
			Require(repeated.Length == 1 && repeated[0] == first[0] && manifolds.Length == 1 &&
					manifolds[0].ContactId == pair.ContactId && Box2D.SpaceGetContactEvents(space, other).Length == 0 &&
					Box2D.SpaceGetTouchingPairs(space, other).Length == 0, "event filters, repeat reads or contact ID mismatch");
			await Frames(1);
			var active = Box2D.SpaceGetTouchingPairs(space);
			Require(active.Length == 1 && active[0] == pair && Box2D.SpaceGetContactEvents(space).Length == 0,
					"steady contact emitted a duplicate transition");

			// Reuse the slot before stepping. The end must still refer to the first attachment.
			P2.BodyRemoveShape(ball, 0);
			P2.BodySetState(ball, P2.BodyState.Transform, start);
			P2.BodySetState(ball, P2.BodyState.LinearVelocity, Vector2.Zero);
			P2.BodyAddShape(ball, circle);
			var replacement = Box2D.BodyGetShapeInstance(ball, 0);
			var changes = await NextEvents();
			Require(changes.Length == 2 && !changes[0].Began && changes[0].Pair == pair && changes[1].Began &&
					changes[1].Step == changes[0].Step && changes[1].Step > first[0].Step &&
					changes[1].Pair.ContactId != pair.ContactId && replacement != original &&
					(changes[1].Pair.ShapeA == replacement || changes[1].Pair.ShapeB == replacement), "replacement aliased old contact");
			P2.FreeRid(ball);
			released = true;
			Require(Box2D.SpaceGetTouchingPairs(space, ball).Length == 1, "Between-step free changed the previous snapshot");
			var ended = await NextEvents();
			Require(ended.Length == 1 && !ended[0].Began && ended[0].Pair == changes[1].Pair &&
					Box2D.SpaceGetTouchingPairs(space).Length == 0, "released body lost its final exit");
			await Frames(1);
			Require(Box2D.SpaceGetContactEvents(space).Length == 0 && Box2D.SpaceGetContactEvents(default).Length == 0 &&
					Box2D.SpaceGetTouchingPairs(default).Length == 0, "stale events or invalid space");
		}
		finally
		{
			if (!released) P2.FreeRid(ball);
			P2.FreeRid(other);
			P2.FreeRid(support);
			P2.FreeRid(sensor);
			P2.FreeRid(circle);
			P2.FreeRid(space);
		}
	}
}
