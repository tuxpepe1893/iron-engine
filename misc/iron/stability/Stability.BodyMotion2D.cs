using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task BodyMotion2D()
	{
		var space = P2.SpaceCreate();
		var body = P2.BodyCreate();
		var circle = P2.CircleShapeCreate();
		var start = new Transform2D(Mathf.Pi / 2, new Vector2(100, 200));
		var target = new Transform2D(Mathf.Pi / 2 + .25f, start.Origin + Vector2.Right * 30);
		try
		{
			P2.ShapeSetData(circle, 10f);
			P2.BodyAddShape(body, circle);
			P2.BodySetMode(body, P2.BodyMode.Kinematic);
			P2.BodySetState(body, P2.BodyState.Transform, start);
			P2.BodySetSpace(body, space);
			P2.SpaceSetActive(space, true);
			Require(Box2D.BodyTrySetTargetTransform(body, target, .5f) &&
					Box2D.BodyTryGetMotionState(body, out var state) && state.Awake &&
					state.Transform.Origin.DistanceTo(start.Origin) < .01f &&
					state.LinearVelocity.DistanceTo(Vector2.Right * 60) < .01f &&
					Mathf.Abs(state.AngularVelocity - .5f) < .008f, "Kinematic target velocity or immediate teleport");
			var local = Vector2.Right * 10;
			Require(Box2D.BodyTryGetLocalPointVelocity(body, local, out var v) &&
					Box2D.BodyTryGetWorldPointVelocity(body, start * local, out var w) &&
					v.DistanceTo(w) < .02f && v.DistanceTo(Vector2.Right * 55) < .1f, "Rotating local point velocity");
			Require(!Box2D.BodyTrySetTargetTransform(body, target, 0) &&
					!Box2D.BodyTrySetTargetTransform(body, target, float.NaN) &&
					!Box2D.BodyTrySetTargetTransform(body, target.Scaled(Vector2.One * 2), 1) &&
					!Box2D.BodyTryGetWorldPointVelocity(body, new(float.NaN, 0), out _) &&
					!Box2D.BodyClearForces(body), "Invalid motion accepted");
			await Frames(2);
			Require(Box2D.BodyTryGetMotionState(body, out state) && state.Transform.Origin.X > 100 &&
					state.Transform.Rotation > start.Rotation, "Target did not drive the solver");

			P2.BodySetMode(body, P2.BodyMode.Rigid);
			P2.BodySetParam(body, P2.BodyParameter.GravityScale, 0f);
			P2.BodySetParam(body, P2.BodyParameter.Mass, 2f);
			P2.BodySetState(body, P2.BodyState.LinearVelocity, Vector2.Zero);
			P2.BodySetState(body, P2.BodyState.AngularVelocity, 0f);
			P2.BodySetState(body, P2.BodyState.CanSleep, true);
			P2.BodySetState(body, P2.BodyState.Sleeping, true);
			Require(!Box2D.BodyTrySetTargetTransform(body, target, .1f, false) &&
					Box2D.BodyTryGetMotionState(body, out state) && !state.Awake && state.SleepEnabled &&
					state.Mass == 2 && state.Inertia > 0 && state.GravityScale == 0 &&
					state.WorldCenter.DistanceTo(state.Transform * state.LocalCenter) < .01f, "Sleeping solver state");
			Require(Box2D.BodyTrySetTargetTransform(body, target, .1f) &&
					Box2D.BodyTryGetMotionState(body, out state) && state.Awake, "Target failed to wake dynamic body");
			P2.BodySetState(body, P2.BodyState.LinearVelocity, Vector2.Zero);
			P2.BodySetState(body, P2.BodyState.AngularVelocity, 0f);
			P2.BodyApplyCentralForce(body, Vector2.Right * 10000);
			P2.BodyApplyTorque(body, 1000);
			P2.BodySetConstantForce(body, Vector2.Down * 100);
			Require(Box2D.BodyClearForces(body), "Clear accumulated force");
			await Frames(2);
			Require(Box2D.BodyTryGetMotionState(body, out state) && Mathf.Abs(state.LinearVelocity.X) < .001f &&
					Mathf.Abs(state.AngularVelocity) < .001f && state.LinearVelocity.Y > 0, "Force clearing or persistent force");
			P2.BodySetMode(body, P2.BodyMode.RigidLinear);
			Require(Box2D.BodyTrySetTargetTransform(body, target, .1f) &&
					Box2D.BodyTryGetMotionState(body, out state) && state.FixedRotation && state.AngularVelocity == 0,
					"Fixed rotation target");
			P2.BodySetMode(body, P2.BodyMode.Static);
			Require(!Box2D.BodyTrySetTargetTransform(body, target, .1f), "Static target accepted");
			P2.BodySetSpace(body, default);
			Require(!Box2D.BodyTryGetMotionState(body, out _) && !Box2D.BodyTryGetLocalPointVelocity(body, local, out _) &&
					!Box2D.BodyTrySetTargetTransform(body, target, .1f) && !Box2D.BodyClearForces(body), "Detached body");
		}
		finally
		{
			P2.FreeRid(body);
			P2.FreeRid(circle);
			P2.FreeRid(space);
		}

		var platform = new AnimatableBody2D { SyncToPhysics = true };
		platform.AddChild(new CollisionShape2D { Shape = new CircleShape2D { Radius = 10 } });
		AddChild(platform);
		try
		{
			await Frames(2);
			platform.Rotation = .1f;
			Require(Box2D.BodyTryGetMotionState(platform.GetRid(), out var moving) && moving.AngularVelocity > 0,
					"Scene platform rotates away from target");
		}
		finally
		{
			platform.QueueFree();
		}
	}
}
