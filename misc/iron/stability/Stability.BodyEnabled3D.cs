using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task BodyEnabled3D()
	{
		var space = Space();
		var sphere = Sphere();
		var body = Own(P3.BodyCreate());
		var sensor = Own(P3.AreaCreate());
		bool Hit() => Box3D.SpaceIntersectRay(space, Vector3.Left * 50, Vector3.Right * 50, out var hit) && hit.Collider == body;
		async Task<bool> SensorChanged(bool entered)
		{
			for (int i = 0; i < 6; ++i)
			{
				await Frames(1);
				foreach (var e in Box3D.SpaceGetSensorEvents(space, body))
					if (e.Began == entered) return true;
			}
			return false;
		}
		P3.AreaAddShape(sensor, sphere);
		P3.AreaSetSpace(sensor, space);
		P3.BodySetMode(body, P3.BodyMode.Rigid);
		P3.BodySetParam(body, P3.BodyParameter.GravityScale, 0f);
		P3.BodyAddShape(body, sphere);
		var shape = Box3D.BodyGetShapeInstance(body, 0);
		Require(!Box3D.BodyTrySetSimulationEnabled(default, false) && !Box3D.BodyTryGetSimulationEnabled(default, out _) &&
				Box3D.BodyTryGetSimulationEnabled(body, out bool enabled) && enabled &&
				Box3D.BodyTrySetSimulationEnabled(body, false), "Detached body enable flag");
		P3.BodySetSpace(body, space);
		P3.SpaceSetActive(space, true);
		await Frames(2);
		Require(!Hit() &&
				Box3D.BodyTryGetSimulationEnabled(body, out enabled) && !enabled, "Disabled body entered spatial queries");
		Require(Box3D.BodyTrySetSimulationEnabled(body, true) && Hit() && await SensorChanged(true),
				"Enabling did not restore queries and sensor entry");
		P3.BodySetState(body, P3.BodyState.LinearVelocity, Vector3.Right * 100);
		P3.BodyApplyCentralForce(body, Vector3.Right * 10000);
		Require(Box3D.BodyTrySetSimulationEnabled(body, false) && Box3D.BodyTrySetSimulationEnabled(body, false) &&
				!Hit() && await SensorChanged(false), "Disable or sensor exit");
		Require(P3.BodyGetSpace(body) == space && Box3D.BodyGetShapeInstance(body, 0) == shape &&
				Box3D.BodyTryGetMotionState(body, out var state) && state.Transform.Origin.Length() < .01f,
				"Disabling lost body or attachment identity");
		Require(Box3D.BodyTrySetSimulationEnabled(body, true) && await SensorChanged(true) &&
				Box3D.BodyTryGetMotionState(body, out state) && state.LinearVelocity.Length() < .01f &&
				state.Transform.Origin.Length() < .01f, "Stale velocity or force resumed");
		P3.BodySetSpace(body, default);
		Require(Box3D.BodyTrySetSimulationEnabled(body, false), "Detached disable");
		P3.BodySetSpace(body, space);
		Require(!Hit() && Box3D.BodyTrySetSimulationEnabled(body, true) && Hit(), "Reattached enable state");
		var joint = Own(P3.JointCreate());
		P3.JointMakePin(joint, body, Vector3.Zero, default, Vector3.Zero);
		Require(Box3D.BodyTrySetSimulationEnabled(body, false), "Disable joint endpoint");
		await Frames(2);
		Require(Box3D.BodyTrySetSimulationEnabled(body, true), "Restore joint endpoint");
		P3.BodyApplyCentralImpulse(body, Vector3.Right * 2);
		await Frames(5);
		var ids = Box3D.BodyGetNativeJoints(body);
		Require(ids.Length == 1 && ids[0] == joint && Box3D.BodyTryGetMotionState(body, out state) &&
				state.Transform.Origin.Length() < .1f, "Pin did not resume");

		Release(joint);
		var anchor = Body(space, sphere, Vector3.Right * 5);
		var motor = Own(P3.JointCreate());
		P3.JointMakeGeneric6Dof(motor, anchor, new Transform3D(Basis.Identity, Vector3.Left * 5), body, Transform3D.Identity);
		P3.Generic6DofJointSetFlag(motor, Vector3.Axis.X, P3.G6DofJointAxisFlag.EnableLinearLimit, false);
		P3.Generic6DofJointSetFlag(motor, Vector3.Axis.X, P3.G6DofJointAxisFlag.EnableLinearMotor, true);
		P3.Generic6DofJointSetParam(motor, Vector3.Axis.X, P3.G6DofJointAxisParam.LinearMotorTargetVelocity, 2);
		P3.Generic6DofJointSetParam(motor, Vector3.Axis.X, P3.G6DofJointAxisParam.LinearDriveForceLimit, 20);
		P3.BodySetState(body, P3.BodyState.LinearVelocity, Vector3.Zero);
		Require(Box3D.BodyTrySetSimulationEnabled(anchor, false), "Disable 6DOF anchor");
		await Frames(3);
		Require(Box3D.BodyTryGetMotionState(body, out state) && Mathf.Abs(state.LinearVelocity.X) < .01f,
				"Disabled 6DOF anchor drove its peer");
		Require(Box3D.BodyTrySetSimulationEnabled(anchor, true), "Restore 6DOF anchor");
		await Frames(5);
		Require(Box3D.BodyTryGetMotionState(body, out state) && Mathf.Abs(state.LinearVelocity.X) > .1f,
				"6DOF motor did not resume");

		var boundary = Own(P3.WorldBoundaryShapeCreate());
		P3.ShapeSetData(boundary, new Plane(Vector3.Up, 0));
		var ground = Body(space, boundary);
		bool Floor() => Box3D.SpaceIntersectRay(space, new(10, 5, 0), new(10, -5, 0), out var hit, 4) && hit.Collider == ground;
		Require(Box3D.BodyTrySetSimulationEnabled(ground, false), "Disable boundary");
		P3.BodySetCollisionLayer(ground, 4);
		Require(!Floor() && Box3D.BodyTrySetSimulationEnabled(ground, true) && Floor(),
				"Refiltering leaked a disabled boundary");
	}
}
