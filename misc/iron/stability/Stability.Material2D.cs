using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task Material2D()
	{
		var space = P2.SpaceCreate();
		var platform = P2.BodyCreate();
		var segments = P2.ConcavePolygonShapeCreate();
		var box = P2.RectangleShapeCreate();
		var crates = new[] { P2.BodyCreate(), P2.BodyCreate() };
		var belt = new Box2DSurfaceMaterial(1, 0, 0.125f, 120, 0xFEDCBA9876543210UL, 0x54B02E);
		float Speed(Rid crate) => P2.BodyGetState(crate, P2.BodyState.LinearVelocity).AsVector2().X;

		try
		{
			P2.SpaceSetActive(space, true);
			P2.AreaSetParam(space, P2.AreaParameter.Gravity, 980f);
			P2.AreaSetParam(space, P2.AreaParameter.GravityVector, Vector2.Down);
			Box2D.SpaceSetSubsteps(space, 4);
			Box2D.SpaceSetHitEventThreshold(space, 10);
			P2.ShapeSetData(segments, new Vector2[]
			{
				new(-350, 0), new(-50, 0), new(50, 0), new(350, 0),
			});
			P2.BodySetMode(platform, P2.BodyMode.Static);
			P2.BodyAddShape(platform, segments, new Transform2D(0, Vector2.Down * 500));
			P2.BodyAddShape(platform, segments);
			var sibling = Box2D.BodyGetShapeInstance(platform, 0);
			var conveyor = Box2D.BodyGetShapeInstance(platform, 1);
			Require(Box2D.TrySetShapeMaterial(conveyor, belt), "Detached material setup");
			P2.BodySetSpace(platform, space);
			P2.BodySetParam(platform, P2.BodyParameter.Friction, 0.5f);
			P2.BodySetParam(platform, P2.BodyParameter.Bounce, 0.25f);
			Require(Box2D.TryGetShapeMaterial(sibling, out var other, out bool inheritedOverride) &&
				!inheritedOverride && other == new Box2DSurfaceMaterial(0.5f, 0.25f), "Shared resource material leaked");
			Require(!Box2D.TrySetShapeMaterial(conveyor, belt with { Friction = -1 }) &&
				!Box2D.TrySetShapeMaterial(conveyor, belt with { RollingResistance = float.NaN }) &&
				!Box2D.TrySetShapeConveyorSpeed(conveyor, float.PositiveInfinity), "Invalid material accepted");

			P2.BodyRemoveShape(platform, 0);
			Require(Box2D.TrySetShapeDisabled(conveyor, true) && Box2D.TrySetShapeDisabled(conveyor, false),
				"Conveyor disable and re-enable");
			P2.BodySetSpace(platform, default);
			P2.BodySetSpace(platform, space);
			Require(Box2D.TryGetShapeMaterial(conveyor, out var saved, out bool overridden) && overridden &&
				saved.MaterialId == belt.MaterialId && saved.CustomColor == belt.CustomColor &&
				saved.Friction == 1 && saved.Restitution == 0 && saved.RollingResistance == 0.125f &&
				Mathf.IsEqualApprox(saved.TangentSpeed, 120), $"Material lost on rebuild: {saved}");
			Require(!Box2D.TryResetShapeMaterial(sibling), "Removed attachment reset the conveyor");
			Require(Box2D.BodyEnableHitEvents(platform, true), "Platform hit events");
			P2.ShapeSetData(box, new Vector2(10, 10));
			for (int i = 0; i < crates.Length; ++i)
			{
				var crate = crates[i];
				P2.BodySetMode(crate, P2.BodyMode.RigidLinear);
				P2.BodySetState(crate, P2.BodyState.Transform, new Transform2D(0, new Vector2(i == 0 ? -180 : 180, -40)));
				P2.BodyAddShape(crate, box);
				P2.BodySetSpace(crate, space);
				Require(Box2D.BodyEnableHitEvents(crate, true), "Crate hit events");
			}

			bool left = false, right = false;
			for (int frame = 0; frame < 40; ++frame)
			{
				await Frames(1);
				foreach (var hit in Box2D.SpaceGetContactHitEvents(space))
				{
					if (hit.ShapeA != conveyor && hit.ShapeB != conveyor) continue;
					ulong id = hit.ShapeA == conveyor ? hit.MaterialIdA : hit.MaterialIdB;
					Require(id == belt.MaterialId, $"Truncated contact material ID: {id:X}");
					left |= hit.Point.X < 0;
					right |= hit.Point.X > 0;
				}
			}
			Require(left && right && Speed(crates[0]) < -90 && Speed(crates[1]) < -90,
				$"Compound conveyor: {left}, {right}, {Speed(crates[0])}, {Speed(crates[1])}");
			Require(Box2D.TrySetShapeConveyorSpeed(conveyor, -120), "Reverse conveyor");
			await Frames(40);
			Require(Speed(crates[0]) > 90 && Speed(crates[1]) > 90, "Live conveyor reversal failed");
			Require(Box2D.TryResetShapeMaterial(conveyor) &&
				Box2D.TryGetShapeMaterial(conveyor, out saved, out overridden) && !overridden && saved == other,
				"Reset did not restore current body defaults");
			await Frames(40);
			Require(Mathf.Abs(Speed(crates[0])) < 5 && Mathf.Abs(Speed(crates[1])) < 5, "Reset conveyor still moving");
			Require(Box2D.TrySetShapeConveyorSpeed(conveyor, 50), "Standalone conveyor speed");
			P2.BodySetParam(platform, P2.BodyParameter.Friction, 0.75f);
			Require(Box2D.TryGetShapeMaterial(conveyor, out saved, out overridden) && !overridden &&
				saved.Friction == 0.75f && Mathf.IsEqualApprox(saved.TangentSpeed, 50), "Speed blocked material inheritance");
		}
		finally
		{
			foreach (var crate in crates) P2.FreeRid(crate);
			P2.FreeRid(platform);
			P2.FreeRid(box);
			P2.FreeRid(segments);
			P2.FreeRid(space);
		}
	}
}
