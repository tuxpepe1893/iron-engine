using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task BodyMotion3D()
	{
		var space = Space();
		var body = Body(space, Sphere());
		var start = new Transform3D(new Basis(Vector3.Back, Mathf.Pi / 2), new Vector3(1, 2, 3));
		var target = new Transform3D(new Basis(Vector3.Back, Mathf.Pi / 2 + .25f), start.Origin + Vector3.Right * 3);
		Require(!Box3D.BodyTrySetTargetTransform(body, target, .5f), "Static target accepted");
		P3.BodySetMode(body, P3.BodyMode.Kinematic);
		P3.BodySetState(body, P3.BodyState.Transform, start);
		P3.SpaceSetActive(space, true);
		float spin = 4 * Mathf.Sin(.125f);
		Require(Box3D.BodyTrySetTargetTransform(body, target, .5f) &&
			Box3D.BodyTryGetMotionState(body, out var state) && state.Awake &&
			state.Transform.IsEqualApprox(start) && state.LinearVelocity.DistanceTo(Vector3.Right * 6) < .001f &&
			state.AngularVelocity.DistanceTo(Vector3.Back * spin) < .001f, "Velocity target teleported or rotated incorrectly");
		Require(Box3D.BodyTryGetLocalPointVelocity(body, Vector3.Right, out var v) &&
			Box3D.BodyTryGetWorldPointVelocity(body, start * Vector3.Right, out var w) &&
			v.DistanceTo(w) < .001f && v.DistanceTo(Vector3.Right * (6 - spin)) < .001f, "Point velocities");
		Require(!Box3D.BodyTrySetTargetTransform(body, target, float.NaN) &&
			!Box3D.BodyTrySetTargetTransform(body, target, float.Epsilon) &&
			!Box3D.BodyTrySetTargetTransform(body, target.Scaled(Vector3.One * 2), 1) &&
			!Box3D.BodyTryGetLocalPointVelocity(body, new(float.NaN, 0, 0), out _) &&
			!Box3D.BodyClearForces(body), "Invalid motion accepted");
		await Frames(2);
		Require(Box3D.BodyTryGetMotionState(body, out state) && state.Transform.Origin.X > start.Origin.X,
			"Target did not drive kinematic body");

		P3.BodySetMode(body, P3.BodyMode.Rigid);
		P3.BodySetParam(body, P3.BodyParameter.GravityScale, 0f);
		P3.BodySetParam(body, P3.BodyParameter.Mass, 2f);
		P3.BodySetState(body, P3.BodyState.CanSleep, true);
		P3.BodySetState(body, P3.BodyState.Sleeping, true);
		Require(!Box3D.BodyTrySetTargetTransform(body, target, .1f, false) &&
			Box3D.BodyTryGetMotionState(body, out state) && !state.Awake && state.SleepEnabled &&
			state.Mass == 2 && state.Inertia.X.X > 0 && state.GravityScale == 0 &&
			state.WorldCenter.IsEqualApprox(state.Transform * state.LocalCenter), "Sleeping solver state");
		Require(Box3D.BodyTrySetTargetTransform(body, target, .1f) &&
			Box3D.BodyTryGetMotionState(body, out state) && state.Awake, "Target failed to wake dynamic body");
		P3.BodySetState(body, P3.BodyState.LinearVelocity, Vector3.Zero);
		P3.BodySetState(body, P3.BodyState.AngularVelocity, Vector3.Zero);
		P3.BodyApplyCentralForce(body, Vector3.Right * 1000);
		P3.BodyApplyTorque(body, Vector3.Back * 100);
		P3.BodySetConstantForce(body, Vector3.Up * 10);
		P3.BodyApplyCentralImpulse(body, Vector3.Forward * 2);
		Require(Box3D.BodyClearForces(body), "Clear pending forces");
		await Frames(2);
		Require(Box3D.BodyTryGetMotionState(body, out state) && Mathf.Abs(state.LinearVelocity.X) < .001f &&
			state.AngularVelocity.Length() < .001f && state.LinearVelocity.Y > 0 && state.LinearVelocity.Z < 0,
			"Force clearing, persistent force or impulse");
		P3.BodySetMode(body, P3.BodyMode.RigidLinear);
		Require(Box3D.BodyTrySetTargetTransform(body, target, .1f) &&
			Box3D.BodyTryGetMotionState(body, out state) && state.FixedRotation && state.AngularVelocity == Vector3.Zero,
			"Fixed rotation target");
		P3.BodySetSpace(body, default);
		Require(!Box3D.BodyTryGetMotionState(body, out _) && !Box3D.BodyTryGetWorldPointVelocity(body, start.Origin, out _) &&
			!Box3D.BodyTrySetTargetTransform(body, target, 1) && !Box3D.BodyClearForces(body), "Detached motion");
	}
}
