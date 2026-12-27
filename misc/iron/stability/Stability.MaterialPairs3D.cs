using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task MaterialPairs3D()
	{
		const ulong low = 3, high = (1UL << 63) | low, wall = 9;
		var space = Space();
		var other = Space();
		var sphere = Sphere();
		Box3D.SpaceSetRestitutionThreshold(space, 0);
		Box3DMaterialPair pair = new(.25f, 1);
		Require(Box3D.SpaceTrySetMaterialPair(space, high, wall, default) &&
			Box3D.SpaceTrySetMaterialPair(space, wall, high, pair) &&
			!Box3D.SpaceTrySetMaterialPair(space, high, wall, new(float.NaN, 0)) &&
			!Box3D.SpaceTrySetMaterialPair(space, high, wall, new(1, -1)) &&
			!Box3D.SpaceTrySetMaterialPair(default, high, wall, pair) &&
			Box3D.SpaceTryGetMaterialPair(space, high, wall, out var actual) && actual == pair &&
			!Box3D.SpaceTryGetMaterialPair(space, low, wall, out _) &&
			!Box3D.SpaceTryGetMaterialPair(other, high, wall, out _), "Pair symmetry, validation or isolation");
		Require(Box3D.SpaceTrySetMaterialPair(space, 0, 0, default) &&
			Box3D.SpaceTryGetMaterialPair(space, 0, 0, out actual) && actual == default &&
			Box3D.SpaceClearMaterialPair(space, 0, 0), "Zero-ID override");

		Rid Launch(float y, ulong id)
		{
			var fixedBody = Body(space, sphere, new Vector3(0, y, 0));
			var body = Body(space, sphere, new Vector3(-2.25f, y, 0));
			P3.BodySetMode(body, P3.BodyMode.Rigid);
			P3.BodySetParam(body, P3.BodyParameter.GravityScale, 0f);
			P3.BodySetState(body, P3.BodyState.CanSleep, false);
			Require(Box3D.TrySetShapeSurfaceMaterial(Box3D.BodyGetShapeInstance(fixedBody, 0), new(0, UserMaterialId: wall)) &&
				Box3D.TrySetShapeSurfaceMaterial(Box3D.BodyGetShapeInstance(body, 0), new(0, UserMaterialId: id)), "Set surfaces");
			P3.BodySetState(body, P3.BodyState.LinearVelocity, Vector3.Right * 8);
			return body;
		}
		static float Speed(Rid body) => P3.BodyGetState(body, P3.BodyState.LinearVelocity).AsVector3().X;
		var bounce = Launch(0, high);
		var stop = Launch(6, low);
		P3.SpaceSetActive(space, true);
		await Frames(7);
		Require(Speed(bounce) < -4 && Mathf.Abs(Speed(stop)) < 1, "Mixed rebound or high-bit aliasing");
		Require(Box3D.TryGetShapeSurfaceMaterial(Box3D.BodyGetShapeInstance(bounce, 0), out var surface) &&
			surface.Material.UserMaterialId == high && surface.Material.Restitution == 0 && surface.Material.Friction == 0,
			"Pair changed the attachment");
		Require(Box3D.SpaceClearMaterialPair(space, high, wall) && !Box3D.SpaceClearMaterialPair(space, wall, high) &&
			!Box3D.SpaceTryGetMaterialPair(space, wall, high, out _), "Clear pair");
		// Establish a stationary, reusable contact before changing its coefficients.
		P3.BodySetState(stop, P3.BodyState.Transform, new Transform3D(Basis.Identity, new Vector3(-2, 6, 0)));
		P3.BodySetState(stop, P3.BodyState.LinearVelocity, Vector3.Zero);
		await Frames(4);
		Require(Box3D.SpaceTrySetMaterialPair(space, low, wall, pair), "Override existing contact");
		P3.BodySetState(stop, P3.BodyState.LinearVelocity, Vector3.Right * 8);
		await Frames(2);
		Require(Speed(stop) < -4, "Recycled contact retained old coefficients");
		Require(Box3D.SpaceClearMaterialPair(space, wall, low), "Clear updated contact");
		var restored = Launch(12, high);
		await Frames(7);
		Require(Mathf.Abs(Speed(restored)) < 1, "Default mixing after clear");
	}
}
