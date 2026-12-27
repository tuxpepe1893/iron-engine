using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task MaterialPairs2D()
	{
		const ulong low = 3, high = (1UL << 63) | low, wall = 9;
		var space = P2.SpaceCreate();
		var other = P2.SpaceCreate();
		var circle = P2.CircleShapeCreate();
		var bodies = new System.Collections.Generic.List<Rid>();
		try
		{
			P2.ShapeSetData(circle, 20f);
			Box2D.SpaceSetRestitutionThreshold(space, 0);
			Box2DMaterialPair pair = new(0.25f, 1);
			Require(Box2D.SpaceTrySetMaterialPair(space, high, wall, default) &&
					Box2D.SpaceTrySetMaterialPair(space, wall, high, pair) &&
					!Box2D.SpaceTrySetMaterialPair(space, high, wall, new(float.NaN, 0)) &&
					!Box2D.SpaceTrySetMaterialPair(space, high, wall, new(1, -1)) &&
					!Box2D.SpaceTrySetMaterialPair(default, high, wall, pair) &&
					Box2D.SpaceTryGetMaterialPair(space, high, wall, out var actual) && actual == pair &&
					!Box2D.SpaceTryGetMaterialPair(space, low, wall, out _) &&
					!Box2D.SpaceTryGetMaterialPair(other, high, wall, out _), "Material pair isolation or validation");

			Rid AddBody(bool moving, float y, ulong id)
			{
				var body = P2.BodyCreate();
				bodies.Add(body);
				P2.BodySetMode(body, moving ? P2.BodyMode.Rigid : P2.BodyMode.Static);
				P2.BodyAddShape(body, circle);
				P2.BodySetParam(body, P2.BodyParameter.GravityScale, 0f);
				P2.BodySetState(body, P2.BodyState.Transform, new Transform2D(0, new Vector2(moving ? 55 : 100, y)));
				P2.BodySetSpace(body, space);
				Require(Box2D.TrySetShapeMaterial(Box2D.BodyGetShapeInstance(body, 0), new(0, 0, MaterialId: id)),
						"Set pair surface");
				if (moving) P2.BodySetState(body, P2.BodyState.LinearVelocity, Vector2.Right * 240);
				return body;
			}
			static float Speed(Rid body) => P2.BodyGetState(body, P2.BodyState.LinearVelocity).AsVector2().X;

			AddBody(false, 0, wall);
			var bounce = AddBody(true, 0, high);
			AddBody(false, 200, wall);
			var stop = AddBody(true, 200, low);
			P2.SpaceSetActive(space, true);
			await Frames(7);
			Require(Speed(bounce) < -100 && Mathf.Abs(Speed(stop)) < 30, "Material pair did not control rebound");
			Require(Box2D.TryGetShapeMaterial(Box2D.BodyGetShapeInstance(bounce, 0), out var surface, out _) &&
					surface.MaterialId == high && surface.Restitution == 0 && surface.Friction == 0,
					"Mixing changed the attachment");
			Require(Box2D.SpaceClearMaterialPair(space, high, wall) && !Box2D.SpaceClearMaterialPair(space, wall, high) &&
					!Box2D.SpaceTryGetMaterialPair(space, wall, high, out _), "Clear material pair");
			AddBody(false, 400, wall);
			var restored = AddBody(true, 400, high);
			await Frames(7);
			Require(Mathf.Abs(Speed(restored)) < 30, "Material pair fallback did not restore project mixing");
		}
		finally
		{
			P2.SpaceSetActive(space, false);
			foreach (var body in bodies) P2.FreeRid(body);
			P2.FreeRid(circle);
			P2.FreeRid(space);
			P2.FreeRid(other);
		}
	}
}
