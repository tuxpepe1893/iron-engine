using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task BodyEnabled2D()
	{
		var space = P2.SpaceCreate();
		var circle = P2.CircleShapeCreate();
		var body = P2.BodyCreate();
		var sensor = P2.AreaCreate();
		var joint = P2.JointCreate();
		var ground = P2.BodyCreate();
		var boundary = P2.WorldBoundaryShapeCreate();
		bool Hit() => Box2D.SpaceIntersectRay(space, Vector2.Left * 50, Vector2.Right * 50, out var hit) && hit.Collider == body;
		async Task<bool> SensorChanged(bool entered)
		{
			for (int i = 0; i < 6; ++i)
			{
				await Frames(1);
				foreach (var e in Box2D.SpaceGetSensorEvents(space, body))
					if (e.Began == entered) return true;
			}
			return false;
		}
		try
		{
			P2.ShapeSetData(circle, 20f);
			P2.AreaAddShape(sensor, circle);
			P2.AreaSetSpace(sensor, space);
			P2.BodySetMode(body, P2.BodyMode.Rigid);
			P2.BodySetParam(body, P2.BodyParameter.GravityScale, 0f);
			P2.BodyAddShape(body, circle);
			var shape = Box2D.BodyGetShapeInstance(body, 0);
			Require(!Box2D.BodyTrySetSimulationEnabled(default, false) && !Box2D.BodyTryGetSimulationEnabled(default, out _) &&
					Box2D.BodyTryGetSimulationEnabled(body, out bool enabled) && enabled &&
					Box2D.BodyTrySetSimulationEnabled(body, false), "Detached body enable flag");
			P2.BodySetSpace(body, space);
			P2.SpaceSetActive(space, true);
			await Frames(2);
			Require(!Hit() && !Box2D.TryGetShapeGeometry(shape, out _) &&
					Box2D.BodyTryGetSimulationEnabled(body, out enabled) && !enabled, "Disabled body entered spatial queries");
			Require(Box2D.BodyTrySetSimulationEnabled(body, true) && Hit() && await SensorChanged(true),
					"Enabling did not restore queries and sensor entry");
			P2.BodySetState(body, P2.BodyState.LinearVelocity, Vector2.Right * 100);
			P2.BodyApplyCentralForce(body, Vector2.Right * 10000);
			Require(Box2D.BodyTrySetSimulationEnabled(body, false) && Box2D.BodyTrySetSimulationEnabled(body, false) &&
					!Hit() && await SensorChanged(false), "Disable or sensor exit");
			Require(P2.BodyGetSpace(body) == space && Box2D.BodyGetShapeInstance(body, 0) == shape &&
					Box2D.BodyTryGetMotionState(body, out var state) && state.Transform.Origin.Length() < .01f,
					"Disabling lost body or attachment identity");
			Require(Box2D.BodyTrySetSimulationEnabled(body, true) && await SensorChanged(true) &&
					Box2D.BodyTryGetMotionState(body, out state) && state.LinearVelocity.Length() < .01f &&
					state.Transform.Origin.Length() < .01f, "Stale velocity or force resumed");
			P2.BodySetSpace(body, default);
			Require(Box2D.BodyTrySetSimulationEnabled(body, false), "Detached disable");
			P2.BodySetSpace(body, space);
			Require(!Hit() && Box2D.BodyTrySetSimulationEnabled(body, true) && Hit(), "Reattached enable state");
			P2.JointMakePin(joint, Vector2.Zero, body);
			Require(Box2D.BodyTrySetSimulationEnabled(body, false), "Disable joint endpoint");
			await Frames(2);
			Require(Box2D.BodyTrySetSimulationEnabled(body, true), "Restore joint endpoint");
			P2.BodyApplyCentralImpulse(body, Vector2.Right * 100);
			await Frames(5);
			var ids = Box2D.BodyGetNativeJoints(body);
			Require(ids.Length == 1 && ids[0] == joint && Box2D.BodyTryGetMotionState(body, out state) &&
					state.Transform.Origin.Length() < 2, "Pin did not resume");

			P2.ShapeSetData(boundary, new Godot.Collections.Array { Vector2.Up, 0f });
			P2.BodySetMode(ground, P2.BodyMode.Static);
			P2.BodyAddShape(ground, boundary);
			P2.BodySetSpace(ground, space);
			bool Floor() => Box2D.SpaceIntersectRay(space, new(100, -50), new(100, 50), out var hit, 4) && hit.Collider == ground;
			Require(Box2D.BodyTrySetSimulationEnabled(ground, false), "Disable boundary");
			P2.BodySetCollisionLayer(ground, 4);
			Require(!Floor() && Box2D.BodyTrySetSimulationEnabled(ground, true) && Floor(),
					"Refiltering leaked a disabled boundary");
		}
		finally
		{
			P2.FreeRid(joint);
			P2.FreeRid(ground);
			P2.FreeRid(body);
			P2.FreeRid(sensor);
			P2.FreeRid(boundary);
			P2.FreeRid(circle);
			P2.FreeRid(space);
		}
	}
}
