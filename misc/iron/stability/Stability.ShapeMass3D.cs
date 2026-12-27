using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task ShapeMass3D()
	{
		var space = Space();
		var sphere = Sphere();
		var body = Body(space, sphere);
		P3.BodySetMode(body, P3.BodyMode.Rigid);
		P3.BodySetParam(body, P3.BodyParameter.Mass, 8f);
		P3.BodySetParam(body, P3.BodyParameter.GravityScale, 0f);
		var offset = Vector3.Right * 4;
		P3.BodyAddShape(body, sphere, new Transform3D(Basis.Identity, offset));
		var left = Box3D.BodyGetShapeInstance(body, 0);
		var right = Box3D.BodyGetShapeInstance(body, 1);
		Require(Box3D.TrySetShapeDensity(right, 3) &&
			Box3D.TryGetShapeMassData(right, out var shape) && shape.Live && shape.Density == 3 &&
			Mathf.IsEqualApprox(shape.Mass, 4 * Mathf.Pi) && shape.Center.IsEqualApprox(offset) &&
			Mathf.IsEqualApprox(shape.Inertia.X.X, .4f * shape.Mass) &&
			Box3D.TryGetShapeMassData(left, out var other) && other.Density == 1, "Shared sphere mass data");
		P3.SpaceSetActive(space, true);
		await Frames(2);
		Require(Box3D.BodyTryGetMotionState(body, out var state) && state.Mass == 8 &&
			state.LocalCenter.IsEqualApprox(Vector3.Right * 3) && Mathf.IsEqualApprox(state.Inertia.Y.Y, 27.2f),
			"Explicit body mass or compound inertia");
		Require(!Box3D.TrySetShapeDensity(right, -1) && !Box3D.TrySetShapeDensity(right, float.NaN) &&
			!Box3D.TrySetShapeDensity(right, float.MaxValue) &&
			Box3D.TryGetShapeMassData(right, out shape) && shape.Density == 3, "Invalid density changed attachment");
		P3.BodySetParam(body, P3.BodyParameter.CenterOfMass, Vector3.Up);
		P3.BodySetParam(body, P3.BodyParameter.Inertia, new Vector3(4, 5, 6));
		Require(Box3D.TrySetShapeDensity(right, 0) && Box3D.TryGetShapeMassData(right, out shape) && shape.Mass == 0 &&
			Box3D.BodyTryGetMotionState(body, out state) && state.LocalCenter == Vector3.Up && state.Inertia.Y.Y == 5,
			"Custom mass overrides");
		P3.BodyResetMassProperties(body);
		Require(Box3D.BodyTryGetMotionState(body, out state) && state.LocalCenter.IsZeroApprox() && state.Mass == 8,
			"Zero density or reset");
		P3.BodySetShapeDisabled(body, 1, true);
		Require(Box3D.TrySetShapeDensity(right, 2) && Box3D.TryGetShapeMassData(right, out shape) &&
			!shape.Live && shape.Density == 2 && shape.Mass == 0, "Disabled attachment");
		P3.BodySetShapeDisabled(body, 1, false);
		P3.ShapeSetData(sphere, .5f);
		Require(Box3D.TryGetShapeMassData(right, out shape) && shape.Live && shape.Density == 2 &&
			Mathf.IsEqualApprox(shape.Mass, Mathf.Pi / 3), "Density after shared geometry rebuild");
		P3.BodySetSpace(body, default);
		Require(Box3D.TryGetShapeMassData(right, out shape) && !shape.Live && shape.Density == 2 &&
			Box3D.TrySetShapeDensity(right, 4), "Detached density");
		P3.BodySetSpace(body, space);
		P3.BodyRemoveShape(body, 0);
		Require(!Box3D.TrySetShapeDensity(left, 1) && !Box3D.TryGetShapeMassData(left, out _) &&
			Box3D.TryGetShapeMassData(right, out shape) && shape.Live && shape.Density == 4 &&
			Mathf.IsEqualApprox(shape.Mass, 2 * Mathf.Pi / 3), "Expired or shifted attachment");
	}
}
