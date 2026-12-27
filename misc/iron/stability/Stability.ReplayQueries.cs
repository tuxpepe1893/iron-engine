using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task ReplayQueries()
	{
		const ulong layer = 1UL << 58, mask = layer | (1UL << 63);
		var from2 = new Vector2(100, 50);
		var delta2 = Vector2.Right * 200;
		var center2 = from2 + delta2 * .5f;
		var from3 = new Vector3(10, 5, -2);
		var delta3 = Vector3.Right * 10;
		var center3 = from3 + delta3 * .5f;
		var s2 = P2.SpaceCreate();
		var circle = P2.CircleShapeCreate();
		var body2 = P2.BodyCreate();
		var s3 = Space();
		var body3 = Body(s3, Sphere(), center3);

		void EmptyFrame()
		{
			Require(Box2D.SpaceTryGetRecordingInfo(s2, out var info2) && info2.Queries == 0 && !info2.Diverged &&
				!Box2D.SpaceTryGetReplayQuery(s2, 0, out _) && !Box2D.SpaceTryGetReplayQueryHit(s2, 0, 0, out _),
				$"2D stale query data {info2}");
			Require(Box3D.SpaceTryGetRecordingInfo(s3, out var info3) && info3.Queries == 0 && !info3.Diverged &&
				!Box3D.SpaceTryGetReplayQuery(s3, 0, out _) && !Box3D.SpaceTryGetReplayQueryHit(s3, 0, 0, out _),
				$"3D stale query data {info3}");
		}

		try
		{
			P2.ShapeSetData(circle, 20f);
			P2.BodySetMode(body2, P2.BodyMode.Static);
			P2.BodyAddShape(body2, circle);
			P2.BodySetState(body2, P2.BodyState.Transform, new Transform2D(0, center2));
			P2.BodySetSpace(body2, s2);
			// Direct-space queries filter by layer even when the shape itself scans nothing.
			Require(Box2D.ObjectSetCollisionFilter(body2, new(layer, 0)) &&
				Box3D.ObjectSetCollisionFilter(body3, new(layer, 0)), "Set zero response masks");
			P2.SpaceSetActive(s2, true);
			P3.SpaceSetActive(s3, true);
			Require(Box2D.SpaceStartRecording(s2) && Box3D.SpaceStartRecording(s3), "Start query captures");
			await Frames(4);
			Require(Box2D.SpaceTryGetRecordingInfo(s2, out var recording2) && recording2.Frames >= 2, "2D step count");
			Require(Box3D.SpaceTryGetRecordingInfo(s3, out var recording3) && recording3.Frames >= 2, "3D step count");

			// The native 2D player consumes queries trailing a step. The 3D player
			// consumes them as leading input to the following step.
			int frame2 = recording2.Frames;
			int frame3 = recording3.Frames + 1;
			var miss2 = from2 + Vector2.Up * 80;
			var miss3 = from3 + Vector3.Up * 4;
			Require(Box2D.SpaceIntersectRay(s2, from2, from2 + delta2, out var live2, mask) &&
				live2.Collider == body2 && Mathf.IsEqualApprox(live2.Fraction, .4f), "Live 2D hit");
			Require(Box3D.SpaceIntersectRay(s3, from3, from3 + delta3, out var live3, mask) &&
				live3.Collider == body3 && Mathf.IsEqualApprox(live3.Fraction, .4f), "Live 3D hit");
			Require(!Box2D.SpaceIntersectRay(s2, miss2, miss2 + delta2, out _, mask) &&
				!Box3D.SpaceIntersectRay(s3, miss3, miss3 + delta3, out _, mask), "Live misses");
			// Starting inside records a point overlap instead of a cast. Reused
			// scratch hit storage must not leak the previous ray's geometry.
			Require(Box2D.SpaceIntersectRay(s2, center2, center2 + delta2, out _, mask, hitFromInside: true) &&
				Box3D.SpaceIntersectRay(s3, center3, center3 + delta3, out _, mask, hitFromInside: true), "Live overlaps");
			Require(!Box2D.SpaceTryGetReplayQuery(s2, 0, out _) && !Box3D.SpaceTryGetReplayQuery(s3, 0, out _),
				"Read unfinalized query stream");
			await Frames(4);
			Require(Box2D.SpaceStopRecording(s2) && Box3D.SpaceStopRecording(s3), "Finalize query captures");
			P2.BodySetSpace(body2, default);
			P3.BodySetSpace(body3, default);
			EmptyFrame();

			for (int run = 0; run < 2; ++run)
			{
				Require(Box2D.SpaceReplaySeek(s2, frame2 - 1) && Box3D.SpaceReplaySeek(s3, frame3 - 1), "Seek before query");
				EmptyFrame();
				Require(Box2D.SpaceReplayStep(s2) && Box3D.SpaceReplayStep(s3), "Advance to query");
				Require(Box2D.SpaceTryGetRecordingInfo(s2, out var at2) && at2.Frame == frame2 && at2.Queries == 3 &&
					!at2.Diverged, $"2D query frame {at2}");
				Require(Box3D.SpaceTryGetRecordingInfo(s3, out var at3) && at3.Frame == frame3 && at3.Queries == 3 &&
					!at3.Diverged, $"3D query frame {at3}");
				Require(Box2D.SpaceTryGetReplayQuery(s2, 0, out var ray2) && ray2.Type == BoxReplayQueryType.CastRay &&
					ray2.HasHitGeometry && ray2.CategoryBits == ulong.MaxValue && ray2.MaskBits == mask && ray2.HitCount == 1 &&
					ray2.Origin.IsEqualApprox(from2) && ray2.Translation.IsEqualApprox(delta2), $"2D ray {ray2}");
				Require(Box3D.SpaceTryGetReplayQuery(s3, 0, out var ray3) && ray3.Type == BoxReplayQueryType.CastRay &&
					ray3.HasHitGeometry && ray3.CategoryBits == ulong.MaxValue && ray3.MaskBits == mask && ray3.HitCount == 1 &&
					ray3.Origin.IsEqualApprox(from3) && ray3.Translation.IsEqualApprox(delta3) &&
					ray3.Bounds.Position.IsEqualApprox(from3) && ray3.Bounds.Size.IsEqualApprox(delta3), $"3D ray {ray3}");
				Require(Box2D.SpaceTryGetReplayQueryHit(s2, 0, 0, out var hit2) && hit2.ShapeId != 0 &&
					hit2.Point.IsEqualApprox(live2.Position) && hit2.Normal.IsEqualApprox(Vector2.Left) &&
					Mathf.IsEqualApprox(hit2.Fraction, live2.Fraction), $"2D hit {hit2}");
				Require(Box3D.SpaceTryGetReplayQueryHit(s3, 0, 0, out var hit3) && hit3.ShapeId != 0 &&
					hit3.Point.IsEqualApprox(live3.Position) && hit3.Normal.IsEqualApprox(Vector3.Left) &&
					Mathf.IsEqualApprox(hit3.Fraction, live3.Fraction), $"3D hit {hit3}");
				Require(Box2D.SpaceTryGetReplayQuery(s2, 1, out var empty2) && empty2.Type == BoxReplayQueryType.CastRay &&
					empty2.Origin.IsEqualApprox(miss2) && empty2.HitCount == 0 && !Box2D.SpaceTryGetReplayQueryHit(s2, 1, 0, out _),
					$"2D miss {empty2}");
				Require(Box3D.SpaceTryGetReplayQuery(s3, 1, out var empty3) && empty3.Type == BoxReplayQueryType.CastRay &&
					empty3.Origin.IsEqualApprox(miss3) && empty3.HitCount == 0 && !Box3D.SpaceTryGetReplayQueryHit(s3, 1, 0, out _),
					$"3D miss {empty3}");
				Require(Box2D.SpaceTryGetReplayQuery(s2, 2, out var overlap2) && overlap2.Type == BoxReplayQueryType.OverlapShape &&
					!overlap2.HasHitGeometry && overlap2.HitCount == 1 && Box2D.SpaceTryGetReplayQueryHit(s2, 2, 0, out var id2) &&
					id2 == new Box2DReplayQueryHit(hit2.ShapeId, default, default, 0), $"2D identity-only hit {overlap2}");
				Require(Box3D.SpaceTryGetReplayQuery(s3, 2, out var overlap3) && overlap3.Type == BoxReplayQueryType.OverlapShape &&
					!overlap3.HasHitGeometry && overlap3.HitCount == 1 && Box3D.SpaceTryGetReplayQueryHit(s3, 2, 0, out var id3) &&
					id3 == new Box3DReplayQueryHit(hit3.ShapeId, default, default, 0), $"3D identity-only hit {overlap3}");
				foreach (int invalid in new[] { -1, 3, int.MaxValue })
				{
					Require(!Box2D.SpaceTryGetReplayQuery(s2, invalid, out _) && !Box3D.SpaceTryGetReplayQuery(s3, invalid, out _) &&
						!Box2D.SpaceTryGetReplayQueryHit(s2, invalid, 0, out _) && !Box3D.SpaceTryGetReplayQueryHit(s3, invalid, 0, out _),
						$"Invalid replay query {invalid}");
				}
				Require(!Box2D.SpaceTryGetReplayQueryHit(s2, 0, -1, out _) && !Box2D.SpaceTryGetReplayQueryHit(s2, 0, 1, out _) &&
					!Box3D.SpaceTryGetReplayQueryHit(s3, 0, -1, out _) && !Box3D.SpaceTryGetReplayQueryHit(s3, 0, 1, out _),
					"Invalid replay hit index");
				Require(Box2D.SpaceReplayStep(s2) && Box3D.SpaceReplayStep(s3), "Advance past queries");
				EmptyFrame();
				Require(Box2D.SpaceReplaySeek(s2, frame2) && Box3D.SpaceReplaySeek(s3, frame3) &&
					Box2D.SpaceTryGetReplayQueryHit(s2, 0, 0, out var again2) && again2 == hit2 &&
					Box3D.SpaceTryGetReplayQueryHit(s3, 0, 0, out var again3) && again3 == hit3, "Rewind must regenerate query hits");
				Require(Box2D.SpaceReplayRestart(s2) && Box3D.SpaceReplayRestart(s3), "Restart replay");
				EmptyFrame();
			}
			Require(Box2D.SpaceClearRecording(s2) && Box3D.SpaceClearRecording(s3), "Release query captures");
			EmptyFrame();
		}
		finally
		{
			P2.FreeRid(body2);
			P2.FreeRid(circle);
			P2.FreeRid(s2);
		}
	}
}
