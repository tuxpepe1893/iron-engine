using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task SensorEvents3D()
	{
		var space = Space();
		var sphere = Sphere();
		var area = Own(P3.AreaCreate());
		P3.AreaAddShape(area, sphere, new Transform3D(Basis.Identity, Vector3.Up * 10));
		P3.AreaAddShape(area, sphere);
		P3.AreaAttachObjectInstanceId(area, GetInstanceId());
		P3.AreaSetSpace(area, space);
		var visitor = Body(space, sphere);
		P3.BodyAttachObjectInstanceId(visitor, GetInstanceId());
		var distant = Body(space, sphere, Vector3.Right * 10);
		Require(Box3D.TryGetShapeReference(area, 1, out var sensor), "sensor reference");
		Box3DShapeReference original = Box3D.BodyGetShapeInstance(visitor, 0);
		Require(Box3D.SpaceGetSensorEvents(space).Length == 0, "unstepped sensor");
		P3.SpaceSetActive(space, true);

		async Task<Box3DSensorEvent[]> NextEvents(Rid filter)
		{
			for (int i = 0; i < 6; ++i)
			{
				await Frames(1);
				var events = Box3D.SpaceGetSensorEvents(space, filter);
				if (events.Length > 0) return events;
			}
			return [];
		}

		var first = await NextEvents(area);
		Require(first.Length == 1 && first[0].Began && first[0].Step > 0, "missing sensor entry");
		var pair = first[0].Pair;
		Require(pair == new Box3DSensorPair(space, first[0].Step, sensor, original, GetInstanceId(), GetInstanceId(), false),
				"entry lost owner or attachment identity");
		var repeat = Box3D.SpaceGetSensorEvents(space, visitor);
		Require(repeat.Length == 1 && repeat[0] == first[0] && Box3D.SpaceGetSensorEvents(space, distant).Length == 0,
				"non-consuming read or filter");
		P3.AreaRemoveShape(area, 0);
		await Frames(1);
		Require(Box3D.SpaceGetSensorEvents(space).Length == 0 && Box3D.TryGetShapeReference(area, 0, out var shifted) &&
				shifted == sensor, "reindex changed sensor identity");

		P3.BodyRemoveShape(visitor, 0);
		P3.BodyAddShape(visitor, sphere);
		Box3DShapeReference replacement = Box3D.BodyGetShapeInstance(visitor, 0);
		var changes = await NextEvents(visitor);
		Require(changes.Length == 2 && changes[0].Began && !changes[1].Began && changes[1].Pair == pair &&
				changes[0].Step == changes[1].Step && changes[0].Step > first[0].Step &&
				changes[0].Pair.Visitor == replacement && original != replacement, "reused shape aliased exit");
		Release(visitor);
		var exit = await NextEvents(visitor);
		Require(exit.Length == 1 && !exit[0].Began && exit[0].Pair == changes[0].Pair, "freed visitor lost exit");

		var mesh = Own(P3.ConcavePolygonShapeCreate());
		P3.ShapeSetData(mesh, new Godot.Collections.Dictionary { ["faces"] = new Vector3[] {
			new(-2, 0, -2), new(2, 0, -2), new(0, 0, 2) }, ["backface_collision"] = false });
		var floor = Body(space, mesh, Vector3.Down * .5f);
		var entry = await NextEvents(floor);
		Require(entry.Length == 1 && entry[0].Began && entry[0].Pair.Sensor == sensor &&
				entry[0].Pair.Visitor == Box3D.BodyGetShapeInstance(floor, 0), "concave sensor entry");
		Release(area);
		var ended = await NextEvents(area);
		Require(ended.Length == 1 && !ended[0].Began && ended[0].Pair == entry[0].Pair, "freed area lost mesh exit");
		await Frames(1);
		Require(Box3D.SpaceGetSensorEvents(space).Length == 0 && Box3D.SpaceGetSensorEvents(default).Length == 0,
				"duplicate or invalid sensor events");
	}
}
