using Godot;
using System;
using P2 = Godot.PhysicsServer2D;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private static void CheckBox2DWorkerAccess(Rid space)
	{
		var server = P2.Singleton;
		Box2D.SpaceSetSubsteps(space, 3);
		Box2D.SpaceSetMaximumLinearSpeed(space, 1000f);
		Box2D.SpaceEnableContinuous(space, true);
		using var profile = server.Call("space_get_profile", space).AsGodotDictionary();
		using var counters = server.Call("space_get_counters", space).AsGodotDictionary();
		Require(profile.Count > 0 && counters.Count > 0, "Main-thread Box2D statistics unavailable");

		Exception failure = null;
		var worker = new System.Threading.Thread(() =>
		{
			try
			{
				Box2D.SpaceSetSubsteps(space, 8);
				Box2D.SpaceSetMaximumLinearSpeed(space, 2000f);
				Box2D.SpaceEnableContinuous(space, false);
				using var workerProfile = server.Call("space_get_profile", space).AsGodotDictionary();
				using var workerCounters = server.Call("space_get_counters", space).AsGodotDictionary();
				Require(workerProfile.Count == 0 && workerCounters.Count == 0, "Worker read Box2D statistics");
				Require(Box2D.SpaceGetProfile(space).Step == 0 && Box2D.SpaceGetCounters(space).ColorCounts.IsEmpty,
					"Worker received non-default managed Box2D statistics");
				Require(!Box2D.SpaceIsMutable(space) && Box2D.SpaceGetSubsteps(space) == 0 &&
					Box2D.SpaceGetMaximumLinearSpeed(space) == 0 && !Box2D.SpaceIsContinuousEnabled(space),
					"Worker read Box2D settings");
			}
			catch (Exception error) { failure = error; }
		});
		worker.Start();
		worker.Join();
		if (failure != null) throw new InvalidOperationException("Box2D worker access", failure);
		Require(Box2D.SpaceGetSubsteps(space) == 3 && Mathf.IsEqualApprox(Box2D.SpaceGetMaximumLinearSpeed(space), 1000f) &&
			Box2D.SpaceIsContinuousEnabled(space), "Worker mutated Box2D settings");
	}

	private void WorldControls()
	{
		var space2 = P2.SpaceCreate();
		var circle = P2.CircleShapeCreate();
		var body2 = P2.BodyCreate();
		var space3 = Space();
		try
		{
			CheckBox2DWorkerAccess(space2);
			Require(Box2D.SpaceTryGetBounds(space2, out var rect) && rect == default &&
				Box3D.SpaceTryGetBounds(space3, out var box) && box == default, "Empty space bounds");
			foreach (int n in new[] { 0, 1, 4, 63 })
			{
				Require(Box2D.SpaceTrySetRestitutionIterations(space2, n) &&
					Box3D.SpaceTrySetRestitutionIterations(space3, n), "Valid iterations rejected");
				Require(!Box2D.SpaceTrySetRestitutionIterations(space2, -1) &&
					!Box3D.SpaceTrySetRestitutionIterations(space3, -1) &&
					!Box2D.SpaceTrySetRestitutionIterations(space2, 64) &&
					!Box3D.SpaceTrySetRestitutionIterations(space3, 64), "Invalid iteration count accepted");
				Require(Box2D.SpaceTryGetRestitutionIterations(space2, out int count2) && count2 == n &&
					Box3D.SpaceTryGetRestitutionIterations(space3, out int count3) && count3 == n,
					"Restitution iteration count did not persist");
			}
			foreach (bool enabled in new[] { true, false })
			{
				Require(Box2D.SpaceEnableRestitutionPropagation(space2, enabled) &&
					Box3D.SpaceEnableRestitutionPropagation(space3, enabled) &&
					Box2D.SpaceIsRestitutionPropagationEnabled(space2) == enabled &&
					Box3D.SpaceIsRestitutionPropagationEnabled(space3) == enabled, "Restitution propagation");
			}
			Require(Box3D.SpaceTrySetIsotropicInertiaTolerance(space3, 0.3f) &&
				!Box3D.SpaceTrySetIsotropicInertiaTolerance(space3, float.NaN) &&
				!Box3D.SpaceTrySetIsotropicInertiaTolerance(space3, 1.1f) &&
				Box3D.SpaceTryGetIsotropicInertiaTolerance(space3, out float tolerance) && tolerance == 0.3f,
				"Isotropic inertia tolerance");
			var center2 = new Vector2(520, -300);
			P2.ShapeSetData(circle, 20f);
			P2.BodySetMode(body2, P2.BodyMode.Static);
			P2.BodyAddShape(body2, circle);
			P2.BodySetState(body2, P2.BodyState.Transform, new Transform2D(0, center2));
			P2.BodySetSpace(body2, space2);
			Require(Box2D.SpaceTryGetBounds(space2, out rect) && rect.HasPoint(center2 + Vector2.Right * 19) &&
				rect.HasPoint(center2 - Vector2.Down * 19) && !rect.HasPoint(Vector2.Zero), $"Pixel bounds: {rect}");
			var center3 = new Vector3(-10, 4, 2);
			var body3 = Body(space3, Sphere(), center3);
			Require(Box3D.SpaceTryGetBounds(space3, out var bounds) && bounds.HasPoint(center3 + Vector3.Left * 0.9f) &&
				bounds.HasPoint(center3 + Vector3.Forward * 0.9f) && !bounds.HasPoint(Vector3.Zero), $"3D bounds: {bounds}");
			P2.BodySetSpace(body2, default);
			P3.BodySetSpace(body3, default);
			Require(Box2D.SpaceTryGetBounds(space2, out rect) && rect == default &&
				Box3D.SpaceTryGetBounds(space3, out bounds) && bounds == default, "Stale proxy after detach");
			Require(!Box2D.SpaceTryGetBounds(default, out _) && !Box3D.SpaceTryGetBounds(default, out _) &&
				!Box2D.SpaceTryGetRestitutionIterations(default, out _) &&
				!Box3D.SpaceTryGetIsotropicInertiaTolerance(default, out _), "Invalid spaces accepted");
		}
		finally
		{
			P2.FreeRid(body2);
			P2.FreeRid(circle);
			P2.FreeRid(space2);
		}
	}
}
