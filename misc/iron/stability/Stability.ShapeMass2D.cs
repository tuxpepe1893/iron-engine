using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task ShapeMass2D()
	{
		var space = P2.SpaceCreate();
		var circle = P2.CircleShapeCreate();
		var segment = P2.SegmentShapeCreate();
		var body = P2.BodyCreate();
		try
		{
			P2.ShapeSetData(circle, 10f);
			P2.BodySetMode(body, P2.BodyMode.Rigid);
			P2.BodySetParam(body, P2.BodyParameter.Mass, 8f);
			P2.BodySetParam(body, P2.BodyParameter.GravityScale, 0f);
			P2.BodyAddShape(body, circle);
			var offset = Vector2.Right * 40;
			P2.BodyAddShape(body, circle, new Transform2D(0, offset));
			var left = Box2D.BodyGetShapeInstance(body, 0);
			var right = Box2D.BodyGetShapeInstance(body, 1);
			Require(Box2D.TrySetShapeDensity(right, 3) && Box2D.TryGetShapeMassData(right, out var shape) &&
					!shape.Live && shape.Density == 3 && shape.Mass == 0, "Detached attachment density");
			P2.BodySetSpace(body, space);
			P2.SpaceSetActive(space, true);
			await Frames(2);
			Require(Box2D.TryGetShapeMassData(left, out var other) && other.Live && other.Density == 1 &&
					other.Mass > 0 && Box2D.TryGetShapeMassData(right, out shape) && shape.Live &&
					Mathf.IsEqualApprox(shape.Mass, 3 * other.Mass) && shape.Center.DistanceTo(offset) < .01f &&
					Mathf.IsEqualApprox(shape.Inertia, 50 * shape.Mass), "Shared circle mass data");
			// Two disks with scaled masses 2 and 6. I = 8*50 + 2*30² + 6*10².
			Require(Box2D.BodyTryGetMotionState(body, out var state) && state.Mass == 8 &&
					state.LocalCenter.DistanceTo(Vector2.Right * 30) < .01f && Mathf.Abs(state.Inertia - 2800) < .1f,
					"Compound mass distribution");
			Require(!Box2D.TrySetShapeDensity(right, -1) && !Box2D.TrySetShapeDensity(right, float.NaN) &&
					!Box2D.TrySetShapeDensity(right, float.MaxValue) && !Box2D.TrySetShapeDensity(right, 1e-12f) &&
					Box2D.TryGetShapeMassData(right, out shape) && shape.Density == 3, "Invalid density changed attachment");
			P2.BodySetState(body, P2.BodyState.Sleeping, true);
			Require(Box2D.TrySetShapeDensity(right, 0) && Box2D.TryGetShapeMassData(right, out shape) &&
					shape.Live && shape.Mass == 0 && Box2D.BodyTryGetMotionState(body, out state) && state.Awake &&
					state.LocalCenter.IsZeroApprox() && Mathf.Abs(state.Inertia - 400) < .1f && state.Mass == 8,
					"Zero-density shape or sleeping body");
			P2.BodyApplyTorqueImpulse(body, 400);
			Require(Box2D.BodyTryGetMotionState(body, out state) && Mathf.Abs(state.AngularVelocity - 1) < .01f,
					"Impulse ignored the new inertia");
			P2.BodySetState(body, P2.BodyState.AngularVelocity, 0f);
			P2.BodySetParam(body, P2.BodyParameter.CenterOfMass, Vector2.Up * 10);
			P2.BodySetParam(body, P2.BodyParameter.Inertia, 500f);
			Require(Box2D.TrySetShapeDensity(right, 1) && Box2D.BodyTryGetMotionState(body, out state) &&
					state.LocalCenter.DistanceTo(Vector2.Up * 10) < .01f && Mathf.Abs(state.Inertia - 500) < .1f,
					"Explicit mass properties changed");
			P2.BodyResetMassProperties(body);
			Require(Box2D.BodyTryGetMotionState(body, out state) && state.LocalCenter.DistanceTo(offset / 2) < .01f &&
					Mathf.Abs(state.Inertia - 3600) < .1f, "Automatic mass reset");
			Require(Box2D.TrySetShapeDisabled(right, true) && Box2D.TrySetShapeDensity(right, 2) &&
					Box2D.TryGetShapeMassData(right, out shape) && !shape.Live && shape.Density == 2 &&
					Box2D.TrySetShapeDisabled(right, false), "Disabled attachment density");
			P2.ShapeSetData(circle, 5f);
			P2.BodySetSpace(body, default);
			P2.BodySetSpace(body, space);
			P2.BodyRemoveShape(body, 0);
			Require(!Box2D.TrySetShapeDensity(left, 4) && !Box2D.TryGetShapeMassData(left, out _) &&
					Box2D.TryGetShapeMassData(right, out shape) && shape.Live && shape.Density == 2 &&
					Mathf.IsEqualApprox(shape.Mass, other.Mass / 2), "Rebuilt, expired or shifted attachment");
			P2.ShapeSetData(segment, new Rect2(Vector2.Zero, Vector2.Right * 10));
			P2.BodyAddShape(body, segment);
			var edge = Box2D.BodyGetShapeInstance(body, 1);
			Require(!Box2D.TrySetShapeDensity(edge, 1) && !Box2D.TryGetShapeMassData(edge, out _),
					"Massless segment accepted density");
		}
		finally
		{
			P2.FreeRid(body);
			P2.FreeRid(circle);
			P2.FreeRid(segment);
			P2.FreeRid(space);
		}
	}
}
