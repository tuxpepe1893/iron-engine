using Godot;
using System;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task WorldDiagnostics3D()
	{
		var space = Space();
		var other = Space();
		int initial = Box3D.SpaceGetWorkerCount(other);
		Require(initial is >= 1 and <= 32 && Box3D.SpaceTrySetWorkerCount(space, 1) &&
			!Box3D.SpaceTrySetWorkerCount(space, 0) && !Box3D.SpaceTrySetWorkerCount(space, 33) &&
			Box3D.SpaceGetWorkerCount(space) == 1, "Worker limits or initial count");
		Require(!Box3D.SpaceTrySetWorkerCount(default, 2) && Box3D.SpaceGetWorkerCount(default) == 0 &&
			Box3D.SpaceGetCounters(default).ColorCounts.IsEmpty && Box3D.SpaceGetMaxCapacity(default).ContactCount == 0 &&
			Box3D.SpaceGetProfile(default).Step == 0, "Unavailable space diagnostics");

		var baseline = Box3D.SpaceGetCounters(space);
		var sphere = Sphere();
		Body(space, sphere);
		var dynamicBody = Body(space, sphere, Vector3.Up * 3);
		P3.BodySetMode(dynamicBody, P3.BodyMode.Rigid);
		P3.BodySetState(dynamicBody, P3.BodyState.CanSleep, false);
		P3.SpaceSetActive(space, true);
		await Frames(3);
		var counters = Box3D.SpaceGetCounters(space);
		var capacity = Box3D.SpaceGetMaxCapacity(space);
		var profile = Box3D.SpaceGetProfile(space);
		Require(counters.BodyCount >= baseline.BodyCount + 2 && counters.ShapeCount == baseline.ShapeCount + 2 &&
			counters.AwakeBodyCount >= 1 && counters.ByteCount > 0 && counters.ColorCounts.Length == 24 &&
			counters.ManifoldCounts.Length == 8, "Live counters, graph or manifold histogram");
		Require(capacity.StaticBodyCount >= 1 && capacity.DynamicBodyCount >= 1 && capacity.StaticShapeCount >= 1 &&
			capacity.DynamicShapeCount >= 1, "Capacity peaks");
		Require(float.IsFinite(profile.Step) && profile.Step >= 0 && profile.Collide >= 0 && profile.Solve >= 0,
			"Invalid step timings");

		Exception failure = null;
		var worker = new System.Threading.Thread(() =>
		{
			try
			{
				Require(!Box3D.SpaceTrySetWorkerCount(space, 2) && Box3D.SpaceGetWorkerCount(space) == 0 &&
					Box3D.SpaceGetCounters(space).ColorCounts.IsEmpty && Box3D.SpaceGetMaxCapacity(space).DynamicBodyCount == 0 &&
					Box3D.SpaceGetProfile(space).Step == 0, "Cross-thread world access");
			}
			catch (Exception error) { failure = error; }
		});
		worker.Start();
		worker.Join();
		if (failure != null) throw failure;
		Require(Box3D.SpaceGetWorkerCount(space) == 1 && Box3D.SpaceTrySetWorkerCount(space, 2), "Parallel workers");
		await Frames(2);
		Require(Box3D.SpaceGetWorkerCount(space) == 2 && Box3D.SpaceGetWorkerCount(other) == initial &&
			Box3D.SpaceGetCounters(space).ShapeCount == counters.ShapeCount, "Worker change affected another space or fixtures");
		Release(dynamicBody);
		Require(Box3D.SpaceTrySetWorkerCount(space, 1), "Restore serial stepping");
		await Frames(2);
		Require(Box3D.SpaceGetWorkerCount(space) == 1 && Box3D.SpaceGetCounters(space).ShapeCount == counters.ShapeCount - 1 &&
			Box3D.SpaceGetMaxCapacity(space).DynamicShapeCount >= capacity.DynamicShapeCount, "Capacity lost on body removal");
	}
}
