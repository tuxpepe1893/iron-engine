using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task Trajectory2D()
	{
		const float dt = 1f / 60;
		const ulong wallMaterial = 0xfedcba9876543210UL;
		var space = P2.SpaceCreate();
		var circle = P2.CircleShapeCreate();
		var wall = P2.BodyCreate();
		var ball = P2.BodyCreate();
		try
		{
			P2.ShapeSetData(circle, 10f);
			P2.BodySetMode(wall, P2.BodyMode.Static);
			P2.BodyAddShape(wall, circle);
			P2.BodySetState(wall, P2.BodyState.Transform, new Transform2D(0, Vector2.Right * 100));
			P2.BodySetSpace(wall, space);
			P2.BodySetMode(ball, P2.BodyMode.Rigid);
			P2.BodyAddShape(ball, circle);
			P2.BodySetParam(ball, P2.BodyParameter.GravityScale, 0f);
			P2.BodySetParam(ball, P2.BodyParameter.Mass, 2f);
			P2.BodySetParam(ball, P2.BodyParameter.LinearDampMode, (int)P2.BodyDampMode.Replace);
			P2.BodySetParam(ball, P2.BodyParameter.LinearDamp, 0f);
			P2.BodySetSpace(ball, space);
			P2.SpaceSetActive(space, true);
			var obstacle = Box2D.BodyGetShapeInstance(wall, 0);
			var projectile = Box2D.BodyGetShapeInstance(ball, 0);
			Require(Box2D.TrySetShapeMaterial(obstacle, new(.4f, 0, MaterialId: wallMaterial)), "Trajectory material");
			await Frames(2);

			var kick = Vector2.Right * 600;
			Require(Box2D.SpaceTryGetStateHash(space, out var before), "Trajectory state checksum");
			var path = Box2D.BodyPredictTrajectory(ball, 36, dt, kick, stopOnContact: true);
			Require(path.Length >= 15 && path.Length <= 19 && path[0].Contact == null &&
				Mathf.Abs(path[0].Transform.Origin.X - 5) < .01f &&
				Mathf.Abs(path[0].LinearVelocity.X - 300) < .01f, $"Unexpected travel before impact ({path.Length})");
			var last = path[^1];
			Require(last.Contact is { } hit && hit.Shape == projectile && hit.Collider == obstacle &&
				hit.MaterialId == wallMaterial && hit.Normal.X < -.99f && Mathf.Abs(hit.Point.X - 90) < 2 &&
				Mathf.Abs(last.Time - dt * path.Length) < .001f, "Trajectory contact identity or units");
			var full = Box2D.BodyPredictTrajectory(ball, 36, dt, kick);
			Require(full.Length == 36 && full[path.Length - 1] == last &&
				Mathf.Abs(full[^1].Transform.Origin.X - 80) < 2, "Repeated snapshot or continuation");
			var spin = Box2D.BodyPredictTrajectory(ball, 1, dt, kick, Vector2.Down * 5);
			Require(spin.Length == 1 && spin[0].AngularVelocity < -1, "Offset impulse did not spin prediction");
			Require(Box2D.SpaceTryGetStateHash(space, out var after) && after == before &&
				Box2D.SpaceGetContactEvents(space).Length == 0 && Box2D.BodyGetContactManifolds(ball).Length == 0 &&
				Box2D.BodyTryGetMotionState(ball, out var live) && live.Transform.Origin.IsZeroApprox() &&
				live.LinearVelocity.IsZeroApprox(), "Preview modified live simulation");

			P2.BodyAddCollisionException(wall, ball);
			var pass = Box2D.BodyPredictTrajectory(ball, 36, dt, kick, stopOnContact: true);
			Require(pass.Length == 36 && pass[^1].Transform.Origin.X > 175, "Prediction ignored collision exception");
			P2.BodyRemoveCollisionException(wall, ball);
			P2.BodySetConstantForce(ball, Vector2.Down * 120);
			var load = Box2D.BodyPredictTrajectory(ball, 6, dt);
			Require(load.Length == 6 && Mathf.Abs(load[^1].LinearVelocity.Y - 6) < .02f, "Constant force prediction");
			P2.BodySetConstantForce(ball, Vector2.Zero);
			Require(Box2D.BodyPredictTrajectory(ball, 601, dt).Length == 0 &&
				Box2D.BodyPredictTrajectory(ball, 1, float.NaN).Length == 0 &&
				Box2D.BodyPredictTrajectory(wall, 1, dt).Length == 0 &&
				Box2D.BodyTrySetSimulationEnabled(ball, false) && Box2D.BodyPredictTrajectory(ball, 1, dt).Length == 0 &&
				Box2D.BodyTrySetSimulationEnabled(ball, true), "Trajectory input restrictions");
			P2.BodyApplyCentralImpulse(ball, kick);
			await Frames(36);
			var actual = P2.BodyGetState(ball, P2.BodyState.Transform).AsTransform2D().Origin;
			Require(actual.DistanceTo(full[^1].Transform.Origin) < 1, $"Live motion differed from preview at {actual}");
		}
		finally
		{
			foreach (var rid in new[] { ball, wall, circle, space }) P2.FreeRid(rid);
		}
	}
}
