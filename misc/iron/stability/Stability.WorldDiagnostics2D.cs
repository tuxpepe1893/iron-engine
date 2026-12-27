using Godot;
using System;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task WorldDiagnostics2D()
	{
		var space = P2.SpaceCreate();
		var other = P2.SpaceCreate();
		var circle = P2.CircleShapeCreate();
		var ground = P2.BodyCreate();
		var body = P2.BodyCreate();
		try
		{
			int initial = Box2D.SpaceGetWorkerCount(other);
			Require(initial is >= 1 and <= 32 && Box2D.SpaceTrySetWorkerCount(space, 1) &&
					!Box2D.SpaceTrySetWorkerCount(space, 0) && !Box2D.SpaceTrySetWorkerCount(space, 33) &&
					Box2D.SpaceGetWorkerCount(space) == 1, "Worker limits or initial count");
			Require(!Box2D.SpaceTrySetWorkerCount(default, 2) && Box2D.SpaceGetWorkerCount(default) == 0 &&
					Box2D.SpaceGetCounters(default).ColorCounts.IsEmpty && Box2D.SpaceGetProfile(default).Step == 0 &&
					Box2D.SpaceGetMaxCapacity(default).ArenaByteCount == 0 && !Box2D.SpaceTryGetStateHash(default, out _),
					"Invalid space diagnostics");
			var baseline = Box2D.SpaceGetCounters(space);
			P2.ShapeSetData(circle, 20f);
			P2.BodySetMode(ground, P2.BodyMode.Static);
			P2.BodyAddShape(ground, circle);
			P2.BodySetSpace(ground, space);
			P2.BodySetMode(body, P2.BodyMode.Rigid);
			P2.BodyAddShape(body, circle);
			P2.BodySetParam(body, P2.BodyParameter.GravityScale, 0f);
			P2.BodySetState(body, P2.BodyState.Transform, new Transform2D(0, Vector2.Right * 39.99f));
			P2.BodySetSpace(body, space);
			P2.BodySetState(body, P2.BodyState.CanSleep, false);
			P2.SpaceSetActive(space, true);
			await Frames(4);
			var counters = Box2D.SpaceGetCounters(space);
			var capacity = Box2D.SpaceGetMaxCapacity(space);
			var profile = Box2D.SpaceGetProfile(space);
			Require(counters.BodyCount >= baseline.BodyCount + 2 && counters.ShapeCount == baseline.ShapeCount + 2 &&
					counters.AwakeBodyCount >= 1 && counters.AllocatedBytes > 0 && counters.ByteCount > 0 &&
					counters.ColorCounts.Length == 24 && counters.AwakeContactCount >= 1 &&
					counters.RecycledContactCount >= 0 && counters.EnqueueCount >= 0, "Live counters");
			Require(capacity.StaticBodyCount >= 1 && capacity.DynamicBodyCount >= 1 && capacity.StaticShapeCount >= 1 &&
					capacity.DynamicShapeCount >= 1 && capacity.ContactCount >= 1 && capacity.ArenaByteCount > 0,
					"Peak capacities");
			Require(float.IsFinite(profile.Step) && profile.Step >= 0 && profile.Collide >= 0 && profile.Solve >= 0,
					"Step timings");

			Exception failure = null;
			var worker = new System.Threading.Thread(() =>
			{
				try
				{
					Require(!Box2D.SpaceTrySetWorkerCount(space, 2) && Box2D.SpaceGetWorkerCount(space) == 0 &&
							Box2D.SpaceGetMaxCapacity(space).DynamicBodyCount == 0 && !Box2D.SpaceTryGetStateHash(space, out _),
							"Worker accessed diagnostics");
				}
				catch (Exception error) { failure = error; }
			});
			worker.Start();
			worker.Join();
			if (failure != null) throw failure;
			Require(Box2D.SpaceTryGetStateHash(space, out var before) && Box2D.SpaceTrySetWorkerCount(space, 2) &&
					Box2D.SpaceTryGetStateHash(space, out var after) && before == after, "Worker count changed simulation state");
			await Frames(2);
			Require(Box2D.SpaceGetWorkerCount(space) == 2 && Box2D.SpaceGetWorkerCount(other) == initial &&
					Box2D.SpaceGetCounters(space).ShapeCount == counters.ShapeCount, "Worker setting escaped space");
			Require(Box2D.SpaceTryGetStateHash(space, out before), "Missing state hash");
			P2.BodySetSpace(body, default);
			Require(Box2D.SpaceTryGetStateHash(space, out after) && before != after, "State unchanged after detachment");
			await Frames(2);
			var final = Box2D.SpaceGetCounters(space);
			Require(final.ShapeCount == counters.ShapeCount - 1 && final.AwakeContactCount == 0 &&
					final.RecycledContactCount == 0 && Box2D.SpaceGetMaxCapacity(space).DynamicShapeCount >= capacity.DynamicShapeCount &&
					Box2D.SpaceTrySetWorkerCount(space, 1), "Stale recycled contacts or lost peak counts");
		}
		finally
		{
			P2.FreeRid(body);
			P2.FreeRid(ground);
			P2.FreeRid(circle);
			P2.FreeRid(other);
			P2.FreeRid(space);
		}
	}
}
