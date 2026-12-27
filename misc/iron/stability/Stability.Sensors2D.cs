using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task Sensors2D()
	{
		var space = P2.SpaceCreate();
		var sensor = P2.AreaCreate();
		var visitor = P2.AreaCreate();
		var hidden = P2.AreaCreate();
		var body = P2.BodyCreate();
		var circle = P2.CircleShapeCreate();
		var segments = P2.ConcavePolygonShapeCreate();
		var center = new Vector2(160, 230);
		var pose = new Transform2D(0, center);
		try
		{
			P2.SpaceSetActive(space, true);
			P2.ShapeSetData(circle, 30f);
			P2.ShapeSetData(segments, new Vector2[] { new(-20, -10), new(20, -10), new(-20, 10), new(20, 10) });
			P2.AreaAddShape(sensor, circle, new Transform2D(0, Vector2.Right * 500));
			P2.AreaAddShape(sensor, circle);
			Require(Box2D.TryGetShapeReference(sensor, 0, out var distant), "Distant sensor");
			Require(Box2D.TryGetShapeReference(sensor, 1, out var active) &&
				!Box2D.TryGetShapeAabb(active, out _), "Detached sensor");
			int entries = 0, exits = 0;
			P2.AreaSetMonitorCallback(sensor, Callable.From<int, Rid, ulong, int, int>((status, rid, id, other, local) =>
			{
				if (rid != body || local != 1) return;
				if (status == (int)P2.AreaBodyStatus.Added) ++entries;
				if (status == (int)P2.AreaBodyStatus.Removed) ++exits;
			}));
			P2.AreaSetTransform(sensor, pose);
			P2.AreaSetSpace(sensor, space);

			P2.BodySetMode(body, P2.BodyMode.Static);
			P2.BodySetState(body, P2.BodyState.Transform, pose);
			P2.BodyAddShape(body, segments);
			P2.BodyAddShape(body, circle);
			P2.BodySetSpace(body, space);
			Box2DShapeReference compound = Box2D.BodyGetShapeInstance(body, 0);
			Require(Box2D.TryGetShapeReference(body, 1, out var sibling), "Second visitor attachment");
			foreach (var area in new[] { visitor, hidden })
			{
				P2.AreaSetMonitorable(area, area == visitor);
				P2.AreaAddShape(area, circle);
				P2.AreaSetTransform(area, pose);
				P2.AreaSetSpace(area, space);
			}
			Require(Box2D.TryGetShapeReference(visitor, 0, out var visible), "Monitorable visitor");
			await Frames(3);
			Require(Box2D.TryGetShapeAabb(active, out var bounds) && bounds.GetCenter().DistanceTo(center) < 0.1f &&
				Box2D.TryQueryShapePoint(active, center, out var point) && point.Inside &&
				Box2D.TryCastShapeRay(active, center + Vector2.Left * 60, center + Vector2.Right * 60, out var hit) &&
				Mathf.Abs(hit.Fraction - 0.25f) < 0.001f, "Sensor bounds, point and ray");
			var hits = Box2D.AreaGetShapeOverlaps(active);
			Require(hits.Length == 3 && System.Array.Exists(hits, h => h.IsArea && h.Visitor == visible) &&
				System.Array.Exists(hits, h => !h.IsArea && h.Visitor == compound && h.ShapeIndex == 0) &&
				System.Array.Exists(hits, h => !h.IsArea && h.Visitor == sibling && h.ShapeIndex == 1),
				$"Expected two body attachments and one monitorable area, got {hits.Length}");
			Require(Box2D.AreaGetShapeOverlaps(distant).Length == 0 && Box2D.AreaGetShapeOverlaps(sibling).Length == 0 &&
				Box2D.AreaGetShapeOverlaps(active, 1).Length == 1 && Box2D.AreaGetShapeOverlaps(active, 0).Length == 0 &&
				Box2D.AreaGetShapeOverlaps(active, 65537).Length == 0, "Sensor identity and limits");

			Require(entries == 2 && exits == 0, "Compound visitor should enter only once per attachment");
			P2.BodyRemoveShape(body, 0);
			P2.AreaSetSpace(visitor, default);
			hits = Box2D.AreaGetShapeOverlaps(active);
			Require(hits.Length == 1 && hits[0].Visitor == sibling && hits[0].ShapeIndex == 0 &&
				!Box2D.TryGetShapeAabb(compound, out _), "Removed visitors and shifted attachment index");
			await Frames(2);
			Require(entries == 2 && exits == 1, "Removing a compound visitor should emit one exit");
			P2.AreaSetShapeDisabled(sensor, 1, true);
			Require(Box2D.AreaGetShapeOverlaps(active).Length == 0 &&
				!Box2D.TryQueryShapePoint(active, center, out _), "Disabled sensor");
			P2.AreaSetShapeDisabled(sensor, 1, false);
			await Frames(2);
			Require(entries == 3 && exits == 2 && Box2D.AreaGetShapeOverlaps(active).Length == 1, "Rebuilt sensor");
			P2.AreaRemoveShape(sensor, 1);
			Require(Box2D.AreaGetShapeOverlaps(active).Length == 0 &&
				!Box2D.TryGetShapeAabb(active, out _), "Removed sensor");
		}
		finally
		{
			P2.FreeRid(sensor);
			P2.FreeRid(visitor);
			P2.FreeRid(hidden);
			P2.FreeRid(body);
			P2.FreeRid(circle);
			P2.FreeRid(segments);
			P2.FreeRid(space);
		}
	}
}
