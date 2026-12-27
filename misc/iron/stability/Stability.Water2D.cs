using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task Water2D()
	{
		var space = P2.SpaceCreate();
		var shape = P2.CircleShapeCreate();
		var body = P2.BodyCreate();
		try
		{
			P2.SpaceSetActive(space, true);
			P2.AreaSetParam(space, P2.AreaParameter.Gravity, 980f);
			P2.AreaSetParam(space, P2.AreaParameter.GravityVector, Vector2.Down);
			P2.ShapeSetData(shape, 30f);
			P2.BodySetMode(body, P2.BodyMode.Rigid);
			P2.BodySetParam(body, P2.BodyParameter.GravityScale, 0f);
			P2.BodyAddShape(body, shape);
			P2.BodySetSpace(body, space);

			var instance = Box2D.BodyGetShapeInstance(body, 0);
			bool Wind() => Box2D.TryApplyWind(instance, Vector2.Right * 1000, 1f, 0f);
			bool Water(Vector2 surface) => Box2D.TryApplyBuoyancy(instance, Vector2.Up, surface, 10f, Vector2.Left * 100, 1f, 1f);
			Require(!Wind() && !Water(Vector2.Zero), "Box2D forces accepted before the first step");
			await Frames(3);
			Require(!Box2D.TryApplyWind(instance, Vector2.Right, -1f, 0f) &&
				!Box2D.TryApplyWind(instance, Vector2.Right, 1f, float.NaN) &&
				!Box2D.TryApplyBuoyancy(instance, Vector2.Up * 2, Vector2.Zero, 1f, Vector2.Zero, 0f, 0f) &&
				!Box2D.TryApplyBuoyancy(instance, Vector2.Up, Vector2.Zero, 1f, Vector2.Zero, -1f, 0f),
				"Box2D accepted invalid wind or buoyancy input");

			var state = P2.BodyGetDirectState(body);
			Require(Wind(), "Box2D rejected wind");
			await Frames(3);
			Require(state.LinearVelocity.X > 0, $"Box2D wind did not move the body: {state.LinearVelocity}");
			state.LinearVelocity = Vector2.Zero;
			Require(Water(Vector2.Down * 100), "Box2D rejected an above-water body");
			await Frames(3);
			Require(state.LinearVelocity.IsZeroApprox(), $"Box2D buoyancy acted above water: {state.LinearVelocity}");
			Require(Water(Vector2.Up * 100), "Box2D rejected a submerged body");
			await Frames(3);
			Require(state.LinearVelocity.Y < 0 && state.LinearVelocity.X < 0,
				$"Box2D buoyancy or current did not move the body: {state.LinearVelocity}");

			Require(Box2D.TrySetShapeDisabled(instance, true) && !Wind() && !Water(Vector2.Zero),
				"Box2D disabled attachment accepted a force");
			P2.BodyRemoveShape(body, 0);
			P2.BodyAddShape(body, shape);
			Require(!Wind() && !Water(Vector2.Zero), "Box2D stale attachment accepted a force");
			instance = Box2D.BodyGetShapeInstance(body, 0);
			P2.BodySetMode(body, P2.BodyMode.Static);
			Require(!Wind() && !Water(Vector2.Zero), "Box2D static body accepted a force");
		}
		finally { P2.FreeRid(body); P2.FreeRid(shape); P2.FreeRid(space); }
	}
}
