using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task TerrainChain2D()
	{
		const ulong ice = 0xfedcba9876543210UL;
		var space = P2.SpaceCreate();
		var ground = P2.BodyCreate();
		var ball = P2.BodyCreate();
		var circle = P2.CircleShapeCreate();
		var path = new[] { Vector2.Left * 200, Vector2.Zero, Vector2.Right * 200 };
		var chain = Box2D.TerrainChainShapeCreate(path, ghosts: new[] { Vector2.Left * 400, Vector2.Right * 400 });
		var loop = Box2D.TerrainChainShapeCreate(new[] { Vector2.Zero, Vector2.Right * 100, Vector2.One * 100, Vector2.Down * 100 }, true);
		try
		{
			Require(chain.IsValid && loop.IsValid &&
				!Box2D.TerrainChainShapeCreate(new[] { Vector2.One, Vector2.One }).IsValid &&
				!Box2D.TerrainChainShapeCreate(new[] { Vector2.One, Vector2.Zero }, true).IsValid &&
				!Box2D.TerrainChainShapeCreate(path, ghosts: new[] { path[0], Vector2.Right * 300 }).IsValid,
				"Terrain validation");
			P2.ShapeSetData(circle, 10f);
			P2.BodySetMode(ground, P2.BodyMode.Static);
			P2.BodyAddShape(ground, circle, new Transform2D(0, Vector2.Left * 500));
			P2.BodyAddShape(ground, chain);
			var instance = Box2D.BodyGetShapeInstance(ground, 1);
			Require(Box2D.TrySetTerrainSegmentMaterial(instance, 1, new(0, 0, MaterialId: ice)) &&
				!Box2D.TrySetTerrainSegmentMaterial(instance, 2, new(1, 0)) &&
				!Box2D.TrySetTerrainSegmentMaterial(instance, -1, new(1, 0)), "Detached terrain edge overrides");
			P2.BodySetSpace(ground, space);
			P2.SpaceSetActive(space, true);
			P2.BodyAddShape(ground, loop, new Transform2D(0, Vector2.Right * 400));
			P2.BodyRemoveShape(ground, 0);
			P2.BodySetParam(ground, P2.BodyParameter.Friction, .7f);
			Require(Box2D.TrySetShapeMaterial(instance, new(0, 0, MaterialId: 7)) &&
				Box2D.TryGetTerrainSegmentMaterial(instance, 1, out var material, out var specific) &&
				specific && material.MaterialId == ice, "Terrain segment inheritance");
			var top = new Vector2(70, -40);
			var bottom = new Vector2(70, 40);
			void CheckHits()
			{
				var hits = Box2D.SpaceIntersectRayAll(space, top, bottom);
				Require(hits.Length == 1 && hits[0].ShapeGeneration == instance.Generation && hits[0].ShapeIndex == 0 &&
					hits[0].SegmentIndex == 1 && hits[0].MaterialId == ice && hits[0].Normal.Y < -.99f, "Terrain cast identity");
				Require(Box2D.SpaceIntersectRay(space, top + Vector2.Left * 140, bottom + Vector2.Left * 140, out var left) &&
					left.SegmentIndex == 0 && !Box2D.SpaceIntersectRay(space, bottom, top, out _), "One-sided terrain ray");
			}
			CheckHits();
			Require(Box2D.BodyTryCastRayAtPose(ground, Transform2D.Identity, top, bottom, out var pose) &&
				pose.SegmentIndex == 1 && pose.MaterialId == ice, "Terrain pose ray");
			Require(Box2D.SpaceIntersectRay(space, new(350, 50), new(450, 50), out var closing) &&
				closing.SegmentIndex == 3 && closing.ShapeIndex == 1, "Closing edge of a terrain loop");
			Require(Box2D.TrySetShapeDisabled(instance, true) && !Box2D.SpaceIntersectRay(space, top, bottom, out _) &&
				Box2D.TrySetShapeDisabled(instance, false), "Terrain disable and rebuild");
			P2.BodySetSpace(ground, default);
			P2.BodySetSpace(ground, space);
			CheckHits();
			Require(Box2D.TryResetTerrainSegmentMaterial(instance, 1) &&
				Box2D.TryGetTerrainSegmentMaterial(instance, 1, out material, out specific) &&
				!specific && material.MaterialId == 7, "Terrain edge reset");

			P2.BodySetMode(ball, P2.BodyMode.Rigid);
			P2.BodyAddShape(ball, circle);
			P2.BodySetParam(ball, P2.BodyParameter.Friction, 0f);
			P2.BodySetState(ball, P2.BodyState.Transform, new Transform2D(0, new Vector2(-60, -11)));
			P2.BodySetSpace(ball, space);
			P2.BodySetConstantForce(ball, Vector2.Down * 500);
			P2.BodySetState(ball, P2.BodyState.LinearVelocity, Vector2.Right * 180);
			await Frames(36);
			var center = P2.BodyGetState(ball, P2.BodyState.Transform).AsTransform2D().Origin;
			Require(center.X > 10 && Mathf.Abs(center.Y + 10) < 2, $"Ball failed to cross the terrain seam at {center}");
			P2.BodySetSpace(ball, default);
			P2.FreeRid(chain);
			chain = default;
			Require(!Box2D.IsShapeInstanceValid(instance) && P2.BodyGetShapeCount(ground) == 1 &&
				!Box2D.SpaceIntersectRay(space, top, bottom, out _) &&
				Box2D.SpaceIntersectRay(space, new(350, 50), new(450, 50), out closing) &&
				closing.SegmentIndex == 3 && closing.ShapeIndex == 0, "Terrain cleanup and adjacent chain reindex");
		}
		finally
		{
			foreach (var rid in new[] { ball, ground, circle, chain, loop, space }) if (rid.IsValid) P2.FreeRid(rid);
		}
	}
}
