using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task CollisionTuning2D()
	{
		var space = P2.SpaceCreate();
		var rotor = P2.BodyCreate();
		var hub = P2.CircleShapeCreate();
		var weight = P2.CircleShapeCreate();
		var defaults = new Box2DCollisionTuning();
		var tuning = new Box2DCollisionTuning(.125f, AllowFastRotation: true, EnableContactRecycling: false);
		Box2DCollisionState Read()
		{
			Require(Box2D.BodyTryGetCollisionTuning(rotor, out var state), "Read 2D collision tuning");
			return state;
		}
		try
		{
			Require(Read() == new Box2DCollisionState(defaults, false, false), "Detached native defaults");
			P2.BodySetMode(rotor, P2.BodyMode.Rigid);
			P2.BodySetContinuousCollisionDetectionMode(rotor, P2.CcdMode.CastRay);
			P2.BodySetParam(rotor, P2.BodyParameter.GravityScale, 0f);
			P2.BodySetParam(rotor, P2.BodyParameter.AngularDampMode, (int)P2.BodyDampMode.Replace);
			P2.BodySetParam(rotor, P2.BodyParameter.AngularDamp, 0f);
			Require(Box2D.BodyTrySetCollisionTuning(rotor, tuning) && Read() == new Box2DCollisionState(tuning, true, false),
				"Detached tuning or bullet flag");
			P2.BodySetSpace(rotor, space);
			Require(!Box2D.BodyTryGetMotionBounds(rotor, out _), "Empty body returned extents");
			P2.ShapeSetData(hub, 50f);
			P2.ShapeSetData(weight, 25f);
			P2.BodyAddShape(rotor, hub);
			P2.BodyAddShape(rotor, weight, new Transform2D(0, Vector2.Right * 200));
			Require(Box2D.BodyTryGetMotionBounds(rotor, out var bounds) &&
				bounds.Bounds.HasPoint(Vector2.Right * 200) && Mathf.IsEqualApprox(bounds.MinExtent, 25) &&
				Mathf.IsEqualApprox(bounds.MaxExtent, 185) && Mathf.IsEqualApprox(bounds.WorldCenter.X, 40) &&
				Mathf.IsEqualApprox(bounds.MaxExtentOrigin, 225), "Compound motion extents in pixels");
			P2.BodySetMode(rotor, P2.BodyMode.Kinematic);
			Require(Box2D.BodyTryGetMotionBounds(rotor, out bounds) && Mathf.IsEqualApprox(bounds.MaxExtent, 225),
				"Kinematic extents");
			P2.BodyRemoveShape(rotor, 1);
			Require(Box2D.BodyTryGetMotionBounds(rotor, out bounds) && Mathf.IsEqualApprox(bounds.MaxExtent, 50) &&
				!bounds.Bounds.HasPoint(Vector2.Right * 200), "Stale kinematic extent after removal");
			P2.BodySetMode(rotor, P2.BodyMode.Static);
			Require(!Box2D.BodyTryGetMotionBounds(rotor, out _), "Static body returned extents");
			P2.BodySetMode(rotor, P2.BodyMode.Rigid);
			Require(!Box2D.BodyTrySetCollisionTuning(rotor, new(-1)) &&
				!Box2D.BodyTrySetCollisionTuning(rotor, new(float.NaN)) &&
				Read() == new Box2DCollisionState(tuning, true, true), "Invalid tuning changed live options");
			P2.BodySetSpace(rotor, default);
			Require(Read() == new Box2DCollisionState(tuning, true, false) && !Box2D.BodyTryGetMotionBounds(rotor, out _),
				"Detached body lost tuning or retained live extents");
			P2.BodySetSpace(rotor, space);
			Require(Read() == new Box2DCollisionState(tuning, true, true) &&
				P2.BodyGetContinuousCollisionDetectionMode(rotor) == P2.CcdMode.CastRay, "Recreated body lost options");

			P2.SpaceSetActive(space, true);
			float speed = 3f * Engine.PhysicsTicksPerSecond;
			float Spin() => P2.BodyGetState(rotor, P2.BodyState.AngularVelocity).AsSingle();
			P2.BodySetState(rotor, P2.BodyState.AngularVelocity, speed);
			await Frames(4);
			Require(Spin() > .9f * speed, "Fast wheel was clamped");
			Require(Box2D.BodyTrySetCollisionTuning(rotor, defaults) && Read() == new Box2DCollisionState(defaults, true, true),
				"Restoring tuning changed bullet flag");
			await Frames(4);
			Require(Spin() > 0 && Spin() < .5f * speed, "Normal angular speed cap did not resume");
		}
		finally
		{
			P2.FreeRid(rotor);
			P2.FreeRid(hub);
			P2.FreeRid(weight);
			P2.FreeRid(space);
		}
	}
}
