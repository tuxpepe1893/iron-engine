using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task CollisionTuning3D()
	{
		var space = Space();
		var rotor = Own(P3.BodyCreate());
		var defaults = new Box3DCollisionTuning();
		var tuning = new Box3DCollisionTuning(.125f, AllowFastRotation: true, EnableContactRecycling: false);
		Box3DCollisionState Read()
		{
			Require(Box3D.BodyTryGetCollisionTuning(rotor, out var state), "cannot read collision tuning");
			return state;
		}
		Require(Read() == new Box3DCollisionState(defaults, false, false), "detached native defaults");
		P3.BodySetMode(rotor, P3.BodyMode.Rigid);
		P3.BodySetEnableContinuousCollisionDetection(rotor, true);
		P3.BodySetParam(rotor, P3.BodyParameter.GravityScale, 0f);
		P3.BodySetParam(rotor, P3.BodyParameter.AngularDampMode, (int)P3.BodyDampMode.Replace);
		P3.BodySetParam(rotor, P3.BodyParameter.AngularDamp, 0f);
		Require(Box3D.BodyTrySetCollisionTuning(rotor, tuning) && Read() == new Box3DCollisionState(tuning, true, false),
				"detached options or bullet flag");
		P3.BodySetSpace(rotor, space);
		Require(!Box3D.BodyTryGetMotionBounds(rotor, out _), "empty motion bounds");
		P3.BodyAddShape(rotor, Sphere(.5f));
		P3.BodyAddShape(rotor, Sphere(.25f), new Transform3D(Basis.Identity, Vector3.Right * 2));
		Require(Box3D.BodyTryGetMotionBounds(rotor, out var bounds) && bounds.Bounds.HasPoint(Vector3.Right * 2) &&
				Mathf.IsEqualApprox(bounds.MinExtent, .25f) && bounds.MaxExtent.X > 1.9f &&
				bounds.WorldCenter.X > 0 && Mathf.IsEqualApprox(bounds.MaxExtentOrigin.X, 2.25f), "compound motion extents");
		P3.BodyRemoveShape(rotor, 1);
		Require(Box3D.BodyTryGetMotionBounds(rotor, out bounds) && Mathf.IsEqualApprox(bounds.MinExtent, .5f) &&
				bounds.WorldCenter.IsEqualApprox(Vector3.Zero) && !bounds.Bounds.HasPoint(Vector3.Right * 2), "stale extents after removal");
		Require(!Box3D.BodyTrySetCollisionTuning(rotor, new(-1)) && !Box3D.BodyTrySetCollisionTuning(rotor, new(float.NaN)) &&
				Read() == new Box3DCollisionState(tuning, true, true), "invalid tuning changed live options");
		P3.BodySetSpace(rotor, default);
		Require(Read() == new Box3DCollisionState(tuning, true, false) && !Box3D.BodyTryGetMotionBounds(rotor, out _),
				"detached body lost tuning or retained live extents");
		P3.BodySetSpace(rotor, space);
		Require(Read() == new Box3DCollisionState(tuning, true, true), "recreated native body lost options");

		// Box3D normally caps angular motion at pi/4 per tick. Use an isolated sphere to avoid
		// asymmetric inertia or contacts changing the requested spin.
		P3.SpaceSetActive(space, true);
		float speed = 3f * Engine.PhysicsTicksPerSecond;
		P3.BodySetState(rotor, P3.BodyState.AngularVelocity, Vector3.Up * speed);
		float Spin() => P3.BodyGetState(rotor, P3.BodyState.AngularVelocity).AsVector3().Y;
		await Frames(4);
		Require(Spin() > .9f * speed, "fast wheel was clamped");
		Require(Box3D.BodyTrySetCollisionTuning(rotor, defaults) && Read() == new Box3DCollisionState(defaults, true, true),
				"restoring tuning changed bullet flag");
		await Frames(4);
		Require(Spin() > 0 && Spin() < .5f * speed, "normal angular speed cap did not resume");
		Release(rotor);
		Require(!Box3D.BodyTryGetCollisionTuning(rotor, out _) && !Box3D.BodyTrySetCollisionTuning(rotor, tuning) &&
				!Box3D.BodyTryGetMotionBounds(rotor, out _), "released body accepted collision queries");
	}
}
