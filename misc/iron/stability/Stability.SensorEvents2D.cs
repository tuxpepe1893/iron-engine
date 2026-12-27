using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task SensorEvents2D()
	{
		var space = P2.SpaceCreate();
		var sensor = P2.AreaCreate();
		var visitor = P2.AreaCreate();
		var body = P2.BodyCreate();
		var circle = P2.CircleShapeCreate();
		var segments = P2.ConcavePolygonShapeCreate();
		try
		{
			P2.ShapeSetData(circle, 30f);
			P2.ShapeSetData(segments, new Vector2[] { new(-20, -10), new(20, -10), new(-20, 10), new(20, 10) });
			P2.AreaAddShape(sensor, circle, new Transform2D(0, Vector2.Right * 500));
			P2.AreaAddShape(sensor, circle);
			P2.AreaAttachObjectInstanceId(sensor, GetInstanceId());
			P2.AreaSetSpace(sensor, space);
			P2.BodySetMode(body, P2.BodyMode.Static);
			P2.BodyAttachObjectInstanceId(body, GetInstanceId());
			P2.BodyAddShape(body, segments);
			P2.BodySetSpace(body, space);
			Require(Box2D.TryGetShapeReference(sensor, 1, out var local), "sensor attachment");
			Box2DShapeReference original = Box2D.BodyGetShapeInstance(body, 0);
			Require(Box2D.SpaceGetSensorEvents(space).Length == 0, "unstepped sensor");
			P2.SpaceSetActive(space, true);

			async Task<Box2DSensorEvent[]> NextEvents(Rid filter)
			{
				for (int i = 0; i < 6; ++i)
				{
					await Frames(1);
					var events = Box2D.SpaceGetSensorEvents(space, filter);
					if (events.Length > 0) return events;
				}
				return [];
			}

			var first = await NextEvents(sensor);
			Require(first.Length == 1 && first[0].Began && first[0].Step > 0, "compound visitor entry");
			var pair = first[0].Pair;
			Require(pair == new Box2DSensorPair(space, first[0].Step, local, original, GetInstanceId(), GetInstanceId(), false),
					"sensor lost identity");
			var repeat = Box2D.SpaceGetSensorEvents(space, body);
			Require(repeat.Length == 1 && repeat[0] == first[0] && Box2D.SpaceGetSensorEvents(space, visitor).Length == 0,
					"non-consuming reads or filter");
			P2.AreaRemoveShape(sensor, 0);
			await Frames(1);
			Require(Box2D.SpaceGetSensorEvents(space).Length == 0 && Box2D.TryGetShapeReference(sensor, 0, out var shifted) &&
					shifted == local, "reindexed sensor produced spurious event");

			P2.BodyRemoveShape(body, 0);
			P2.BodyAddShape(body, circle);
			Box2DShapeReference replacement = Box2D.BodyGetShapeInstance(body, 0);
			var changed = await NextEvents(body);
			Require(changed.Length == 2 && changed[0].Began && !changed[1].Began && changed[1].Pair == pair &&
					changed[0].Pair.Visitor == replacement && replacement != original && changed[0].Step == changed[1].Step,
					"reused slot aliased compound visitor exit");
			var oldBody = body;
			P2.FreeRid(body);
			body = default;
			var exit = await NextEvents(oldBody);
			Require(exit.Length == 1 && !exit[0].Began && exit[0].Pair == changed[0].Pair, "freed visitor exit");

			P2.AreaSetMonitorable(sensor, false);
			P2.AreaSetMonitorable(visitor, false);
			P2.AreaAddShape(visitor, circle);
			P2.AreaSetSpace(visitor, space);
			await Frames(2);
			Require(Box2D.SpaceGetSensorEvents(space).Length == 0, "unmonitorable area entered");
			P2.AreaSetMonitorable(visitor, true);
			var visible = await NextEvents(sensor);
			Require(visible.Length == 1 && visible[0].Began && visible[0].Pair.VisitorIsArea &&
					visible[0].Pair.Visitor.Owner == visitor, "monitorable area entry");
			P2.AreaSetMonitorable(visitor, false);
			var hidden = await NextEvents(visitor);
			Require(hidden.Length == 1 && !hidden[0].Began && hidden[0].Pair == visible[0].Pair, "hidden area exit");
			P2.AreaSetMonitorable(visitor, true);
			var again = await NextEvents(sensor);
			Require(again.Length == 1 && again[0].Began && again[0].Pair.BeginStep > visible[0].Step, "monitorable reentry");
			var oldSensor = sensor;
			P2.FreeRid(sensor);
			sensor = default;
			var end = await NextEvents(oldSensor);
			Require(end.Length == 1 && !end[0].Began && end[0].Pair == again[0].Pair, "freed sensor exit");
			await Frames(1);
			Require(Box2D.SpaceGetSensorEvents(space).Length == 0 && Box2D.SpaceGetSensorEvents(default).Length == 0,
					"duplicate or invalid events");
		}
		finally
		{
			if (sensor.IsValid) P2.FreeRid(sensor);
			if (body.IsValid) P2.FreeRid(body);
			P2.FreeRid(visitor);
			P2.FreeRid(circle);
			P2.FreeRid(segments);
			P2.FreeRid(space);
		}
	}
}
